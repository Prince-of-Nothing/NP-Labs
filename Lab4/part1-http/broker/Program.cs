using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Linq;
using System.Threading;

partial class Program
{
    static string dataDir = "broker-data";
    static readonly JsonSerializerOptions FileJson = new() { IncludeFields = true };
    static string tokensFile = "tokens.txt";
    // subscriber accounts (optional extension, see Accounts.cs)
    static string subsFile = Environment.GetEnvironmentVariable("SUBSCRIBERS_FILE") ?? "subscribers.txt";
    static readonly object TopicsLock = new();
    static readonly Dictionary<string, Topic> Topics = new();
    static readonly BlockingCollection<DeliveryItem> DeliveryQueue = new();
    static HttpListener listener;
    static readonly byte[] Newline = Encoding.UTF8.GetBytes("\n");
    static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(5);
    const int MaxBody = 1024 * 1024;
    // The files that earlier versions kept per topic. They are read once, to import their messages into lab4.db (Db.cs).
    const string JournalName = "messages.journal";
    // How often the messages that the other broker wrote to lab4.db are looked for (SyncLoop).
    static readonly TimeSpan SyncInterval = TimeSpan.FromMilliseconds(200);
    // Held while messages are read from lab4.db into memory: each message is queued once, in order.
    static readonly object SyncGate = new();
    static long syncedSeq; // guarded by SyncGate: the newest message seq that is in memory

    class Message
    {
        public long Id;
        public string Topic;
        public string Sender;
        public string Body;
        public DateTime Time;
    }
    class Topic
    {
        public string Name;
        public long NextId = 1;
        public List<Message> Messages = new();
        public List<Subscriber> Subscribers = new();
        public string LoadError; // set when messages.json could not be read; publishes are refused
        public int Journaled; // lines of the old journal read at start (ReplayJournal)
        public object Lock = new();
    }
    // One open answer of GET /topics/{topic}/stream. Deliveries are queued without
    // blocking; the subscriber's own thread (HandleSubscribe) writes the queue out.
    class Subscriber
    {
        public string Topic;
        public string Client = "?";
        // The newest id the topic had when this subscriber subscribed. The delivery loop
        // does not queue a message with an id up to Skip: it was sent in the resume replay
        // already, or it was published before the subscription.
        public long Skip;
        public volatile bool Alive = true;
        public BlockingCollection<Outgoing> Queue = new(new ConcurrentQueue<Outgoing>());
    }
    class Outgoing { public long Id; public byte[] Data; }
    class DeliveryItem { public Message Msg; }

    static void Log(string msg) { Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {msg}"); }

    // -addr host:port as an HttpListener prefix: no host, 0.0.0.0 and :: mean every address (http://+:port/).
    static string PrefixOf(string addr)
    {
        int i = addr.LastIndexOf(':');
        if (i < 0) return "http://" + addr + "/";
        string host = addr.Substring(0, i), port = addr.Substring(i + 1);
        if (host == "" || host == "0.0.0.0" || host == "::" || host == "[::]" || host == "*") host = "+";
        return $"http://{host}:{port}/";
    }

    static int Main(string[] args)
    {
        // "Broker admin ..." edits the tokens and accounts files and ends (see Accounts.cs)
        if (args.Length >= 1 && args[0] == "admin") return AdminCli.Run(args.Skip(1).ToArray());
        // Options: -addr host:port, -data folder, -tokens file, -subscribers file. The old form
        // still works: <prefix> [tokens file] [subscribers file], for example http://localhost:8080/
        string prefix = "http://localhost:8080/";
        var positional = new List<string>();
        for (int a = 0; a < args.Length; a++)
        {
            string opt = args[a].TrimStart('-');
            if (args[a].StartsWith("-") && args[a].Length > 1)
            {
                if (a + 1 >= args.Length || (opt != "addr" && opt != "data" && opt != "tokens" && opt != "subscribers"))
                {
                    Log("usage: Broker [-addr host:port] [-data folder] [-tokens file] [-subscribers file]   |   Broker <prefix> [tokens file] [subscribers file]   |   Broker admin ...");
                    return 2;
                }
                string value = args[++a];
                if (opt == "addr") prefix = PrefixOf(value);
                else if (opt == "data") dataDir = value;
                else if (opt == "tokens") tokensFile = value;
                else subsFile = value;
            }
            else positional.Add(args[a]);
        }
        if (positional.Count >= 1) prefix = positional[0];
        if (positional.Count >= 2) tokensFile = positional[1]; // optional: the tokens file to use
        if (positional.Count >= 3) subsFile = positional[2];   // optional: the subscriber accounts file
        if (!prefix.EndsWith("/")) prefix += "/";
        Log($"Tokens file: {Path.GetFullPath(tokensFile)} (read on every publish)");

        // Start listening before anything else runs, so a wrong or busy address ends the
        // program with a clear message instead of a stack trace. This must come before the data
        // folder is loaded: loading replays the journals (and cuts back a damaged last line),
        // which a second broker started by mistake must never do to a folder that a running
        // broker uses. Requests that arrive meanwhile wait: they are accepted only below.
        listener = new HttpListener();
        try
        {
            listener.Prefixes.Add(prefix);
            listener.Start();
        }
        catch (ArgumentException e)
        {
            Log($"ERROR \"{prefix}\" is not a valid address ({e.Message}). Use a form like http://localhost:8080/ or http://+:8080/");
            return 1;
        }
        catch (HttpListenerException e) when (e.ErrorCode == 5 && prefix.Contains("//+:"))
        {
            // Windows: listening on every address needs Administrator rights or a URL reservation
            // (enable-lan-http.ps1). Without them the broker still starts, for this computer only.
            string loopback = "http://127.0.0.1:" + prefix.Split(':')[2];
            Log($"WARN cannot listen on {prefix}: access denied. Listening on {loopback} instead: only this computer can connect. For other computers run enable-lan-http.ps1 once as Administrator.");
            listener = new HttpListener();
            try
            {
                listener.Prefixes.Add(loopback);
                listener.Start();
                prefix = loopback;
            }
            catch (HttpListenerException e2)
            {
                Log($"ERROR cannot listen on {loopback}: {e2.Message}. Is another broker (or another program) already using this port?");
                return 1;
            }
        }
        catch (HttpListenerException e)
        {
            // 5 = access denied (Windows: a prefix other than localhost needs a URL reservation),
            // 32 and 183 = the address is in use
            string hint = e.ErrorCode == 5
                ? " On Windows only localhost works without Administrator rights: start with http://localhost:8080/, or run enable-lan-http.ps1 once as Administrator."
                : " Is another broker (or another program) already using this port?";
            Log($"ERROR cannot listen on {prefix}: {e.Message}.{hint}");
            return 1;
        }

        try
        {
            Directory.CreateDirectory(dataDir);
            // lab4.db (Db.cs, Users.cs): a database or an accounts.json that cannot be read stops the broker here
            if (Users.Init(dataDir)) Log("accounts.json imported into lab4.db");
            LoadTopics();
        }
        catch (Exception e)
        {
            Log($"ERROR cannot use the data folder {Path.GetFullPath(dataDir)}: {e.Message}");
            return 1;
        }

        // background delivery
        new Thread(DeliveryLoop) { IsBackground = true }.Start();
        new Thread(SyncLoop) { IsBackground = true }.Start();
        // Ctrl+C: stop accepting and leave normally. Nothing is lost: each accepted message
        // was flushed to its journal before the publish was answered.
        Console.CancelKeyPress += (s, e) =>
        {
            e.Cancel = true;
            Log("Broker stopping (Ctrl+C); every accepted message is already on disk");
            // leave at once: HttpListener.Stop can wait on a connection that is still sending a body
            Environment.Exit(0);
        };
        Log($"Broker listening on {prefix}");

        while (listener.IsListening)
        {
            try
            {
                var ctx = listener.GetContext();
                new Thread(() => RunHandler(ctx)) { IsBackground = true }.Start();
            }
            catch (Exception e)
            {
                if (!listener.IsListening) break; // stopped on purpose
                Log($"Accept error: {e.Message}");
            }
        }
        return 0;
    }

    // Loads the topics when the broker starts. Each folder of the data folder is a topic; its messages come from
    // lab4.db. A topic that has no messages in the database yet gets the messages of its folder from before the
    // database (messages.json and the journal) once.
    static void LoadTopics()
    {
        foreach (var dir in Directory.GetDirectories(dataDir))
        {
            string topicName = Path.GetFileName(dir);
            if (!ValidTopic(topicName)) continue;
            var topic = new Topic { Name = topicName };
            if (!Db.HasMessages(topicName)) ImportLegacy(topic);
            lock (TopicsLock) Topics[topicName] = topic;
        }
        SyncMessages(deliver: false);
    }

    // The messages a topic had in its folder before lab4.db: messages.json and the journal. Unreadable files set
    // LoadError, which refuses publishes to the topic; the files are left as they are.
    static void ImportLegacy(Topic topic)
    {
        var old = new Topic { Name = topic.Name };
        string file = Path.Combine(dataDir, topic.Name, "messages.json");
        if (File.Exists(file))
        {
            try
            {
                string json = File.ReadAllText(file);
                var msgs = JsonSerializer.Deserialize<List<Message>>(json, FileJson);
                if (msgs != null)
                {
                    old.Messages = msgs;
                    long maxId = 0;
                    foreach (var m in msgs) if (m.Id > maxId) maxId = m.Id;
                    old.NextId = maxId + 1;
                }
            }
            catch (Exception e)
            {
                // Keep the unreadable file as it is: refuse publishes rather than start the topic again at id 1.
                old.LoadError = e.Message;
                Log($"ERROR topic={topic.Name}: cannot read {file} ({e.Message}); publishes to this topic are refused until the file is repaired or removed");
            }
        }
        if (old.LoadError == null) ReplayJournal(old);
        if (old.LoadError != null)
        {
            topic.LoadError = old.LoadError;
            return;
        }
        if (old.Messages.Count == 0) return;
        var rows = old.Messages.Select(m => new Db.Row { Topic = topic.Name, Id = m.Id, Sender = m.Sender, Body = m.Body, Time = m.Time });
        if (!Db.ImportMessages(topic.Name, rows))
        {
            topic.LoadError = $"the messages could not be imported into {Db.FileName}";
            Log($"ERROR topic={topic.Name}: {topic.LoadError}; publishes to this topic are refused");
            return;
        }
        Log($"topic={topic.Name}: {old.Messages.Count} messages imported from the folder into {Db.FileName}");
    }

    // Adds the topics that another broker made in the data folder since this one started.
    static void AddTopicsFromFolders()
    {
        foreach (var dir in Directory.GetDirectories(dataDir))
        {
            string name = Path.GetFileName(dir);
            if (ValidTopic(name)) GetOrCreateTopic(name);
        }
    }

    // Brings the messages of lab4.db into memory, in the order they were written. The messages this broker
    // stored are in memory already; the others were written by the other broker. With deliver, each new message
    // is also queued for the subscribers of its topic. Called after a store, before a subscription or a listing,
    // and by SyncLoop.
    static void SyncMessages(bool deliver = true)
    {
        lock (SyncGate)
        {
            while (true)
            {
                List<Db.Row> rows = Db.ReadAfter(syncedSeq, 500);
                if (rows.Count == 0) return;
                foreach (var row in rows)
                {
                    var msg = new Message { Id = row.Id, Topic = row.Topic, Sender = row.Sender, Body = row.Body, Time = row.Time };
                    Topic topic = GetOrCreateTopic(msg.Topic);
                    lock (topic.Lock)
                    {
                        topic.Messages.Add(msg);
                        if (msg.Id >= topic.NextId) topic.NextId = msg.Id + 1;
                    }
                    if (deliver) DeliveryQueue.Add(new DeliveryItem { Msg = msg });
                    syncedSeq = row.Seq;
                }
            }
        }
    }

    // Looks for the messages of the other broker every SyncInterval, for the life of the broker.
    static void SyncLoop()
    {
        string lastError = null;
        while (true)
        {
            Thread.Sleep(SyncInterval);
            try
            {
                SyncMessages();
                lastError = null;
            }
            catch (Exception e)
            {
                if (e.Message != lastError) Log($"Sync error: {e.Message}");
                lastError = e.Message;
            }
        }
    }

    // Topic names become directory names, so only letters, digits, '-' and '_' are allowed
    // (the same rule as in the Go brokers): no path separators, no dots, nothing that a
    // file system treats in a special way.
    static bool ValidTopic(string name) =>
        name.Length is >= 1 and <= 64 &&
        name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_' || c == '-');

    static Topic GetOrCreateTopic(string name)
    {
        lock (TopicsLock)
        {
            if (!Topics.TryGetValue(name, out var t))
            {
                // the topic's folder is created when its first message is saved
                t = new Topic { Name = name };
                Topics[name] = t;
            }
            return t;
        }
    }

    // Matches /topics/{topic}{suffix} and gives the topic. A path too short to hold
    // both parts does not match, so it falls through to 404 instead of an exception.
    static bool TopicRoute(string path, string suffix, out string topic)
    {
        const string prefix = "/topics/";
        topic = "";
        if (!path.StartsWith(prefix, StringComparison.Ordinal) || !path.EndsWith(suffix, StringComparison.Ordinal)) return false;
        int length = path.Length - prefix.Length - suffix.Length;
        if (length < 0) return false;
        topic = path.Substring(prefix.Length, length);
        return true;
    }

    // The entry point of every request thread. Nothing that happens to one request, not even
    // an exception outside HandleContext's own try block, may end the broker.
    static void RunHandler(HttpListenerContext ctx)
    {
        try { HandleContext(ctx); }
        catch (Exception e)
        {
            Log($"Handler error: {e.GetType().Name}: {e.Message}");
            try { ctx.Response.Abort(); } catch { }
        }
    }

    // The address of the client. A client that has already gone can make the lookup throw.
    static string ClientOf(HttpListenerRequest req)
    {
        try { return req.RemoteEndPoint?.ToString() ?? "?"; }
        catch { return "?"; }
    }

    static void HandleContext(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        string client = ClientOf(req);
        try
        {
            Log($"{req.HttpMethod} {req.Url.AbsolutePath} from {client}");
            string path = req.Url.AbsolutePath.TrimEnd('/');
            // the account API of the interactive clients (Program.Users.cs)
            if (req.HttpMethod == "POST" && path == "/users") { HandleRegister(ctx, client); return; }
            if (req.HttpMethod == "POST" && path == "/sessions") { HandleLogin(ctx, client); return; }
            if (req.HttpMethod == "POST" && path == "/topics") { HandleCreateTopic(ctx, client); return; }
            if (req.HttpMethod == "POST" && path == "/me/subscribe") { HandleFollow(ctx, true, client); return; }
            if (req.HttpMethod == "POST" && path == "/me/unsubscribe") { HandleFollow(ctx, false, client); return; }
            if (req.HttpMethod == "POST" && path == "/me/ack") { HandleAcknowledge(ctx, client); return; }
            if (req.HttpMethod == "GET" && path == "/me/messages") { HandleFetch(ctx, client); return; }
            if (req.HttpMethod == "POST" && TopicRoute(path, "/authenticate", out string authTopic))
            {
                HandleAuthenticate(ctx, authTopic, client);
                return;
            }
            bool isList = path == "/topics";
            bool isPublish = TopicRoute(path, "/messages", out string postTopic);
            bool isStream = TopicRoute(path, "/stream", out string streamTopic);
            bool isAck = TopicRoute(path, "/ack", out string ackTopic);
            // GET /topics
            if (req.HttpMethod == "GET" && isList)
            {
                SyncMessages();
                AddTopicsFromFolders();
                var list = new List<object>();
                lock (TopicsLock)
                {
                    foreach (var kv in Topics)
                    {
                        lock (kv.Value.Lock) list.Add(new { topic = kv.Key, size = kv.Value.Messages.Count });
                    }
                }
                WriteJson(res, 200, list);
                Log($"200 GET /topics from {client}: {list.Count} topics");
                return;
            }
            // POST /topics/{topic}/messages
            if (req.HttpMethod == "POST" && isPublish)
            {
                HandlePublish(ctx, postTopic, client);
                return;
            }
            // GET /topics/{topic}/stream
            if (req.HttpMethod == "GET" && isStream)
            {
                HandleSubscribe(ctx, streamTopic, client);
                return;
            }
            // POST /topics/{topic}/ack (optional extension: subscriber accounts)
            if (req.HttpMethod == "POST" && isAck)
            {
                HandleAck(ctx, ackTopic, client);
                return;
            }
            if (isList || isPublish || isStream || isAck)
            {
                // the path exists, but not for this method
                Log($"405 {req.HttpMethod} {req.Url.AbsolutePath} from {client}");
                res.StatusCode = 405;
                res.Headers["Allow"] = isPublish || isAck ? "POST" : "GET";
                res.Close();
                return;
            }
            Log($"404 {req.HttpMethod} {req.Url.AbsolutePath} from {client}");
            res.StatusCode = 404;
            res.Close();
        }
        catch (Exception e)
        {
            Log($"Handler error: {e.Message}");
            try { ctx.Response.StatusCode = 500; ctx.Response.Close(); } catch { }
        }
    }

    static void HandlePublish(HttpListenerContext ctx, string topicName, string client)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        if (!ValidTopic(topicName))
        {
            Log($"400 invalid topic name from {client}");
            res.StatusCode = 400; WriteText(res, ""); return;
        }
        // Task3: token auth. A token from the tokens file is always required. With no
        // readable tokens file every publish is refused (fail closed).
        string auth = req.Headers["Authorization"];
        if (string.IsNullOrEmpty(auth) || !auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            res.StatusCode = 401;
            res.Headers["WWW-Authenticate"] = "Bearer";
            WriteText(res, "");
            Log($"Publish unauthorized (no token) {client} topic={topicName}");
            return;
        }
        string tok = auth.Substring("Bearer ".Length).Trim();
        // a session of the interactive clients publishes with its own token (Program.Users.cs)
        Users.Session session = Users.SessionOf(tok);
        if (session != null)
        {
            HandleSessionPublish(ctx, topicName, session, client);
            return;
        }
        CredLine tokenInfo = Publishers.Lookup(tokensFile, tok, out bool tokensReadable, Log);
        if (!tokensReadable)
        {
            res.StatusCode = 401;
            res.Headers["WWW-Authenticate"] = "Bearer";
            WriteText(res, "");
            Log($"Publish unauthorized (tokens file unreadable) {client} topic={topicName}");
            return;
        }
        if (tokenInfo == null)
        {
            res.StatusCode = 401;
            res.Headers["WWW-Authenticate"] = "Bearer";
            WriteText(res, "");
            Log($"Publish unauthorized (unknown token) {client} topic={topicName}");
            return;
        }
        Access access = AccessTo(tokenInfo, topicName);
        if (access == Access.Denied)
        {
            res.StatusCode = 403;
            WriteText(res, "");
            Log($"Publish forbidden {client} topic={topicName} publisher={tokenInfo.Name}");
            return;
        }
        if (req.ContentLength64 > MaxBody)
        {
            res.StatusCode = 413;
            WriteText(res, "");
            Log($"413 body too large topic={topicName} from {client}");
            return;
        }

        // read body: at most MaxBody bytes, also when the request has no Content-Length (chunked)
        byte[] raw = ReadBodyWithTimeout(req, MaxBody, out bool timedOut);
        if (timedOut)
        {
            // the client stopped sending: 408, and the connection is closed after the reply
            res.StatusCode = 408;
            res.KeepAlive = false;
            WriteText(res, "");
            Log($"408 body not received in time topic={topicName} from {client}");
            return;
        }
        if (raw == null)
        {
            res.StatusCode = 413;
            WriteText(res, "");
            Log($"413 body too large topic={topicName} from {client}");
            return;
        }
        string bodyStr;
        using (var sr = new StreamReader(new MemoryStream(raw), req.ContentEncoding ?? Encoding.UTF8))
            bodyStr = sr.ReadToEnd();
        JsonDocument doc;
        try { doc = JsonDocument.Parse(bodyStr); }
        catch
        {
            Log($"400 invalid json from {client} topic={topicName}");
            res.StatusCode = 400; WriteText(res, ""); return;
        }
        using (doc)
        {
            var root = doc.RootElement;
            string body = "";
            try
            {
                if (root.ValueKind != JsonValueKind.Object) throw new InvalidOperationException();
                // GetString throws unless the field is a string (or null)
                if (root.TryGetProperty("sender", out var s)) _ = s.GetString();
                if (root.TryGetProperty("body", out var b)) body = b.GetString() ?? "";
            }
            catch (InvalidOperationException)
            {
                Log($"400 malformed message from {client} topic={topicName}");
                res.StatusCode = 400; WriteText(res, ""); return;
            }
            if (string.IsNullOrWhiteSpace(body))
            {
                Log($"400 message without a body from {client} topic={topicName}");
                res.StatusCode = 400; WriteText(res, ""); return;
            }
            if (access == Access.Create)
            {
                // the publisher may create topics and this name is free: it becomes the owner
                CreateResult created = CreateTopic(topicName, tokenInfo.Name);
                if (created == CreateResult.Taken)
                {
                    res.StatusCode = 403;
                    WriteText(res, "");
                    Log($"Publish forbidden {client} topic={topicName} publisher={tokenInfo.Name}: the topic belongs to another publisher");
                    return;
                }
                if (created == CreateResult.Failed)
                {
                    res.StatusCode = 500;
                    WriteText(res, "");
                    Log($"Publish failed (topic not created) topic={topicName} from {client}");
                    return;
                }
                if (created == CreateResult.Created) Log($"Topic created topic={topicName} owner={tokenInfo.Name} from {client}");
            }

            // The sender is the token's publisher, not a client-supplied claim.
            string sender = tokenInfo.Name;
            Message msg = StoreMessage(topicName, sender, body, out string storeError);
            if (msg == null)
            {
                res.StatusCode = 500;
                WriteText(res, "");
                Log($"Publish failed ({storeError}) topic={topicName} from {client}");
                return;
            }
            // respond 202
            var respObj = new { id = msg.Id, topic = msg.Topic, sender = msg.Sender, body = msg.Body, time = msg.Time };
            res.StatusCode = 202;
            WriteJsonRaw(res, respObj);
            Log($"Publish accepted id={msg.Id} topic={topicName} publisher={msg.Sender} from {client}");
        }
    }

    // Checks the subscriber token in an Authorization header for a topic and returns the
    // account's name. When the token is not good it answers the request (401 or 403) and
    // returns null.
    // The position an account continues from on a topic (Positions.ContinueFrom in Accounts.cs), for the
    // topics this broker has.
    static long AccountPosition(string account, string topicName)
    {
        List<string> names;
        lock (TopicsLock) names = Topics.Keys.ToList();
        return Positions.ContinueFrom(dataDir, account, topicName, names, NewestOf);
    }

    static long NewestOf(string name)
    {
        Topic t;
        lock (TopicsLock) { if (!Topics.TryGetValue(name, out t)) return 0; }
        lock (t.Lock) return t.NextId - 1;
    }

    static string AccountOf(HttpListenerResponse res, string auth, string topicName, string client)
    {
        string tok = Accounts.BearerToken(auth);
        CredLine info = tok == null ? null : Accounts.Lookup(subsFile, tok, out _, Log);
        if (info == null)
        {
            res.StatusCode = 401;
            res.Headers["WWW-Authenticate"] = "Bearer";
            WriteText(res, "");
            Log($"401 subscriber token missing, unknown or unusable topic={topicName} from {client}");
            return null;
        }
        if (info.Topics != null && !info.Topics.Contains(topicName))
        {
            res.StatusCode = 403;
            WriteText(res, "");
            Log($"403 account {info.Name} may not read topic={topicName} from {client}");
            return null;
        }
        return info.Name;
    }

    // POST /topics/{topic}/ack with {"id": N} and a subscriber token: the account has received
    // every message of the topic up to N, so the broker stores N as its position. The position
    // never moves back.
    static void HandleAck(HttpListenerContext ctx, string topicName, string client)
    {
        var res = ctx.Response;
        if (!ValidTopic(topicName))
        {
            Log($"400 invalid topic name from {client}");
            res.StatusCode = 400; WriteText(res, ""); return;
        }
        string account = AccountOf(res, ctx.Request.Headers["Authorization"], topicName, client);
        if (account == null) return;
        long id = -1;
        bool good = false;
        byte[] raw = ReadBody(ctx.Request.InputStream, 4096);
        if (raw != null)
        {
            try
            {
                using var doc = JsonDocument.Parse(raw);
                good = doc.RootElement.ValueKind == JsonValueKind.Object
                    && doc.RootElement.TryGetProperty("id", out var v) && v.TryGetInt64(out id) && id >= 0;
            }
            catch (JsonException) { }
        }
        if (!good)
        {
            Log($"400 bad acknowledgement account={account} topic={topicName} from {client}");
            res.StatusCode = 400; WriteText(res, ""); return;
        }
        long newest = 0;
        Topic t;
        lock (TopicsLock) Topics.TryGetValue(topicName, out t);
        if (t != null) lock (t.Lock) newest = t.NextId - 1;
        if (id > newest)
        {
            Log($"400 acknowledgement of id={id}, but topic={topicName} only has ids up to {newest} (account={account} from {client})");
            res.StatusCode = 400; WriteText(res, ""); return;
        }
        try { Positions.Set(dataDir, account, topicName, id, true); }
        catch (IOException e)
        {
            Log($"500 cannot store the position of {account} on topic={topicName}: {e.Message}");
            res.StatusCode = 500; WriteText(res, ""); return;
        }
        res.StatusCode = 204;
        res.Close();
        Log($"Ack id={id} topic={topicName} account={account} from {client}: ok");
    }

    // Reads the request body, at most limit bytes. Returns null when the body is longer.
    // A publisher may take this long to send the body of a request (as in the Go broker).
    static readonly TimeSpan BodyTimeout = TimeSpan.FromSeconds(30);

    // Reads the body like ReadBody, but gives up after BodyTimeout: timedOut is then true, and
    // the reader thread ends when the connection is closed.
    static byte[] ReadBodyWithTimeout(HttpListenerRequest req, int limit, out bool timedOut)
    {
        var read = System.Threading.Tasks.Task.Run(() => ReadBody(req.InputStream, limit));
        try
        {
            if (!read.Wait(BodyTimeout)) { timedOut = true; return null; }
        }
        catch (AggregateException e) when (e.InnerException != null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
        }
        timedOut = false;
        return read.Result;
    }

    // What the token may do with the topic (Ownership in Accounts.cs). The owner is read from the topic's folder,
    // which both brokers share. A topic whose owner file cannot be read is refused.
    static Access AccessTo(CredLine token, string topicName)
    {
        string owner;
        try { owner = Ownership.LoadOwner(dataDir, topicName); }
        catch (IOException) { return Access.Denied; }
        bool exists = owner != "" || Ownership.FolderExists(dataDir, topicName);
        return Ownership.Decide(token, topicName, owner, exists);
    }

    enum CreateResult { Created, SameOwner, Taken, Failed }
    static readonly object CreateLock = new();

    // Makes a new topic owned by the publisher. Taken: another publisher has the name already.
    static CreateResult CreateTopic(string topicName, string publisher)
    {
        lock (CreateLock)
        {
            string owner;
            try { owner = Ownership.LoadOwner(dataDir, topicName); }
            catch (IOException e)
            {
                Log($"Cannot create topic {topicName}: {e.Message}");
                return CreateResult.Failed;
            }
            if (owner != "" || Ownership.FolderExists(dataDir, topicName))
                return owner == publisher ? CreateResult.SameOwner : CreateResult.Taken;
            try { Ownership.Create(dataDir, topicName, publisher); }
            catch (TopicTakenException) { return CreateResult.Taken; }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Log($"Cannot create topic {topicName}: {e.Message}");
                return CreateResult.Failed;
            }
            GetOrCreateTopic(topicName);
            return CreateResult.Created;
        }
    }

    static byte[] ReadBody(Stream input, int limit)
    {
        using var ms = new MemoryStream();
        var buf = new byte[8192];
        int n;
        while ((n = input.Read(buf, 0, buf.Length)) > 0)
        {
            if (ms.Length + n > limit) return null;
            ms.Write(buf, 0, n);
        }
        return ms.ToArray();
    }

    // One subscriber: this thread writes the subscriber's queue to the client, in order.
    // An empty line is sent when nothing has arrived for a while (a heartbeat). A failed
    // write means the client has gone, and the subscriber is removed.
    static void HandleSubscribe(HttpListenerContext ctx, string topicName, string client)
    {
        var res = ctx.Response;
        if (!ValidTopic(topicName))
        {
            Log($"400 invalid topic name from {client}");
            res.StatusCode = 400; WriteText(res, ""); return;
        }
        // Optional ?after=<id>: the id of the last message the subscriber has seen. The
        // broker then sends the messages with a higher id first. Optional ?client=<name>
        // is only used in the log.
        string afterText = ctx.Request.QueryString["after"];
        bool hasAfter = afterText != null;
        long after = 0;
        if (hasAfter && (!long.TryParse(afterText, NumberStyles.None, CultureInfo.InvariantCulture, out after) || after < 0))
        {
            Log($"400 invalid after={afterText} topic={topicName} from {client}");
            res.StatusCode = 400; WriteText(res, ""); return;
        }
        string name = ctx.Request.QueryString["client"] ?? "";
        if (name.Length > 64) name = name.Substring(0, 64);
        // Optional extension: with a subscriber token the broker knows the subscriber's
        // position, so ?after is not needed. A token that is not valid is refused.
        string account = null;
        string authHeader = ctx.Request.Headers["Authorization"];
        if (!string.IsNullOrEmpty(authHeader))
        {
            account = AccountOf(res, authHeader, topicName, client);
            if (account == null) return;
        }
        SyncMessages();
        var topic = GetOrCreateTopic(topicName);
        if (account != null)
        {
            try { after = AccountPosition(account, topicName); } // see Positions.ContinueFrom in Accounts.cs
            catch (IOException e)
            {
                Log($"500 cannot read or write the position of {account} on topic={topicName}: {e.Message}");
                res.StatusCode = 500; WriteText(res, ""); return;
            }
            hasAfter = true;
        }
        var sub = new Subscriber { Topic = topicName, Client = client };
        long head;
        string resume = "no";
        // Subscribing and taking the replay happen under one lock, so no message falls
        // between the replay and the live messages: everything with an id up to head is
        // in the replay (or is deliberately skipped), everything after it is queued by
        // the delivery loop because the subscriber is already registered.
        lock (topic.Lock)
        {
            head = topic.NextId - 1;
            if (hasAfter)
            {
                if (after > head)
                {
                    Log($"WARN topic={topicName}: resume point {after} is ahead of the newest id {head} (the broker data was probably reset); sending everything");
                    after = 0;
                }
                int first = topic.Messages.FindIndex(m => m.Id > after);
                int count = 0;
                if (first >= 0)
                    for (int i = first; i < topic.Messages.Count; i++) { sub.Queue.Add(ToOutgoing(topic.Messages[i])); count++; }
                resume = $"after id {after}, {count} missed messages";
            }
            sub.Skip = head;
            topic.Subscribers.Add(sub);
        }
        Log($"Subscriber added topic={topicName} {client} client=\"{name}\" account=\"{account}\" resume={resume}");
        res.StatusCode = 200;
        res.ContentType = "application/x-ndjson";
        // X-Last-Id is the newest id of the topic when the subscription started.
        res.Headers["X-Last-Id"] = head.ToString(CultureInfo.InvariantCulture);
        if (account != null)
        {
            // where the account continues: the messages after this id come first
            res.Headers["X-Account"] = account;
            res.Headers["X-Resume-After"] = after.ToString(CultureInfo.InvariantCulture);
        }
        res.SendChunked = true;
        var stream = res.OutputStream;
        try
        {
            // Send the status and headers now, so the subscriber knows it is subscribed. An
            // empty line goes first, because HttpListener on Linux holds the headers back
            // until the first byte of the body. Subscribers skip empty lines (as for the heartbeat).
            stream.Write(Newline, 0, Newline.Length);
            stream.Flush();
            while (sub.Alive)
            {
                if (sub.Queue.TryTake(out var item, (int)HeartbeatInterval.TotalMilliseconds))
                {
                    stream.Write(item.Data, 0, item.Data.Length);
                    stream.Flush();
                    Log($"Delivered id={item.Id} topic={topicName} to {client}: ok");
                }
                else
                {
                    stream.Write(Newline, 0, Newline.Length);
                    stream.Flush();
                }
            }
        }
        catch (Exception e)
        {
            Log($"Subscriber dropped topic={topicName} {client}: write failed: {e.Message}");
        }
        finally
        {
            sub.Alive = false;
            lock (topic.Lock) topic.Subscribers.Remove(sub);
            try { stream.Close(); } catch { }
            try { res.Close(); } catch { }
            Log($"Subscriber gone topic={topicName} {client}");
        }
    }

    // One JSON line for a message, as it goes to a subscriber.
    static Outgoing ToOutgoing(Message msg)
    {
        string line = JsonSerializer.Serialize(new { id = msg.Id, topic = msg.Topic, sender = msg.Sender, body = msg.Body, time = msg.Time }) + "\n";
        return new Outgoing { Id = msg.Id, Data = Encoding.UTF8.GetBytes(line) };
    }

    // Takes the published messages in id order and queues each one for every subscriber
    // of its topic. Queuing never blocks, so no subscriber can hold up the others.
    static void DeliveryLoop()
    {
        foreach (var item in DeliveryQueue.GetConsumingEnumerable())
        {
            try
            {
                var msg = item.Msg;
                Topic topic;
                lock (TopicsLock) Topics.TryGetValue(msg.Topic, out topic);
                if (topic == null) continue;
                List<Subscriber> subs;
                lock (topic.Lock) subs = new List<Subscriber>(topic.Subscribers);
                // one JSON line per message, shared by every subscriber of the topic
                var outgoing = ToOutgoing(msg);
                foreach (var sub in subs)
                {
                    if (sub.Alive && msg.Id > sub.Skip) sub.Queue.Add(outgoing);
                }
                lock (topic.Lock) topic.Subscribers.RemoveAll(s => !s.Alive);
            }
            catch (Exception e)
            {
                // keep the delivery thread running: one bad message must not stop the others
                Log($"Delivery error: {e.Message}");
            }
        }
    }

    // Adds the journal's messages that the snapshot does not hold yet. A last line cut short
    // by a crash is dropped and the file is cut back to the last complete line, so the next
    // append starts on a line of its own. Any other damage sets LoadError, which refuses
    // publishes to the topic, and the file is left as it is.
    static void ReplayJournal(Topic topic)
    {
        string path = Path.Combine(dataDir, topic.Name, JournalName);
        if (!File.Exists(path)) return;
        byte[] data = File.ReadAllBytes(path);
        int pos = 0;   // start of the next line
        int good = 0;  // bytes up to and including the last complete line
        int added = 0;
        while (pos < data.Length)
        {
            int nl = Array.IndexOf(data, (byte)'\n', pos);
            if (nl < 0)
            {
                Log($"WARN topic={topic.Name}: dropping an unfinished journal line; the broker stopped during a write");
                try
                {
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
                    {
                        fs.SetLength(good);
                    }
                }
                catch (Exception e)
                {
                    topic.LoadError = e.Message;
                    Log($"ERROR topic={topic.Name}: cannot cut the journal back: {e.Message}");
                }
                break;
            }
            string line = Encoding.UTF8.GetString(data, pos, nl - pos);
            pos = nl + 1;
            Message m = null;
            try
            {
                m = JsonSerializer.Deserialize<Message>(line, FileJson);
            }
            catch (JsonException)
            {
                m = null;
            }
            if (m == null)
            {
                topic.LoadError = $"journal line {topic.Journaled + 1} is damaged";
                Log($"ERROR topic={topic.Name}: {topic.LoadError}; publishes to this topic are refused until the files are repaired");
                return;
            }
            good = pos;
            topic.Journaled++;
            if (m.Id < topic.NextId) continue; // the snapshot already holds this message
            if (m.Id != topic.NextId)
            {
                topic.LoadError = $"journal has id {m.Id} where {topic.NextId} was expected";
                Log($"ERROR topic={topic.Name}: {topic.LoadError}; publishes to this topic are refused until the files are repaired");
                return;
            }
            topic.Messages.Add(m);
            topic.NextId = m.Id + 1;
            added++;
        }
        if (added > 0) Log($"topic={topic.Name}: {added} messages restored from the journal");
    }


    static void WriteJson(HttpListenerResponse res, int status, object obj)
    {
        res.StatusCode = status;
        res.ContentType = "application/json";
        string json = JsonSerializer.Serialize(obj);
        byte[] data = Encoding.UTF8.GetBytes(json);
        res.ContentLength64 = data.Length;
        res.OutputStream.Write(data, 0, data.Length);
        res.OutputStream.Close();
    }
    static void WriteJsonRaw(HttpListenerResponse res, object obj)
    {
        res.ContentType = "application/json";
        string json = JsonSerializer.Serialize(obj);
        byte[] data = Encoding.UTF8.GetBytes(json);
        res.ContentLength64 = data.Length;
        res.OutputStream.Write(data, 0, data.Length);
        res.OutputStream.Close();
    }
    static void WriteText(HttpListenerResponse res, string text)
    {
        byte[] data = Encoding.UTF8.GetBytes(text);
        res.ContentLength64 = data.Length;
        res.OutputStream.Write(data, 0, data.Length);
        res.OutputStream.Close();
    }
}
