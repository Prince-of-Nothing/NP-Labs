using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Linq;
using System.Threading;

class SimpleRateLimiter
{
    private readonly int _maxTokens;
    private readonly TimeSpan _replenishInterval;
    private int _tokens;
    private DateTime _lastReplenish;
    private readonly object _lock = new();

    public SimpleRateLimiter(int maxTokens, TimeSpan replenishInterval)
    {
        _maxTokens = maxTokens;
        _replenishInterval = replenishInterval;
        _tokens = maxTokens;
        _lastReplenish = DateTime.UtcNow;
    }

    public bool TryAcquire(int tokens = 1)
    {
        lock (_lock)
        {
            Replenish();
            if (_tokens >= tokens)
            {
                _tokens -= tokens;
                return true;
            }
            return false;
        }
    }

    private void Replenish()
    {
        var now = DateTime.UtcNow;
        var elapsed = now - _lastReplenish;
        if (elapsed >= _replenishInterval)
        {
            int periods = (int)(elapsed.TotalMilliseconds / _replenishInterval.TotalMilliseconds);
            _tokens = Math.Min(_maxTokens, _tokens + periods * _maxTokens);
            _lastReplenish = now;
        }
    }
}

class Program
{
    static string dataDir = "broker-data";
    static readonly JsonSerializerOptions FileJson = new() { IncludeFields = true };
    static string tokensFile = "tokens.txt";
<<<<<<< Updated upstream
=======
    // subscriber accounts (optional extension, see Accounts.cs)
    static string subsFile = Environment.GetEnvironmentVariable("SUBSCRIBERS_FILE") ?? "subscribers.txt";
    static bool openRegistration = false; // opt-in self-service registration
>>>>>>> Stashed changes
    static readonly object TopicsLock = new();
    static readonly Dictionary<string, Topic> Topics = new();
    static readonly BlockingCollection<DeliveryItem> DeliveryQueue = new();
    static HttpListener listener;
    static readonly byte[] Newline = Encoding.UTF8.GetBytes("\n");
    static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(5);
    const int MaxBody = 1024 * 1024;
    // messages.journal: append-only, one JSON line per accepted message, flushed per publish
    const string JournalName = "messages.journal";
    // how many journal lines build up before messages.json is rewritten and the journal emptied
    const int CompactEvery = 100;
    // rate limiter for registration: 5 requests/second burst
    static readonly SimpleRateLimiter RegLimiter = new(5, TimeSpan.FromSeconds(1));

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
        public int Journaled; // lines in the journal not yet folded into messages.json
        public object Lock = new();
    }
    // One open answer of GET /topics/{topic}/stream. Deliveries are queued without
    // blocking; the subscriber's own thread (HandleSubscribe) writes the queue out.
    class Subscriber
    {
        public string Topic;
        public string Client = "?";
        public volatile bool Alive = true;
        public BlockingCollection<Outgoing> Queue = new(new ConcurrentQueue<Outgoing>());
    }
    class Outgoing { public long Id; public byte[] Data; }
    class DeliveryItem { public Message Msg; }

    static void Log(string msg) { Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {msg}"); }

    static void Main(string[] args)
    {
<<<<<<< Updated upstream
        string prefix = args.Length >= 1 ? args[0] : "http://localhost:8080/";
        if (args.Length >= 2) tokensFile = args[1]; // optional: the tokens file to use
=======
        // "Broker admin ..." edits the tokens and accounts files and ends (see Accounts.cs)
        if (args.Length >= 1 && args[0] == "admin") return AdminCli.Run(args.Skip(1).ToArray());
        
        // Parse flags
        string prefix = "http://localhost:8080/";
        int argIndex = 0;
        for (; argIndex < args.Length; argIndex++)
        {
            if (args[argIndex] == "-open-registration")
            {
                openRegistration = true;
            }
            else if (!args[argIndex].StartsWith("-"))
            {
                break;
            }
        }
        
        if (argIndex < args.Length) prefix = args[argIndex];
        if (argIndex + 1 < args.Length) tokensFile = args[argIndex + 1];
        if (argIndex + 2 < args.Length) subsFile = args[argIndex + 2];
        
>>>>>>> Stashed changes
        if (!prefix.EndsWith("/")) prefix += "/";
        Directory.CreateDirectory(dataDir);
        LoadTopics();
        Log($"Tokens file: {Path.GetFullPath(tokensFile)} (read on every publish)");
        if (openRegistration) Log("Self-service registration ENABLED");

        // background delivery
        new Thread(DeliveryLoop) { IsBackground = true }.Start();

        listener = new HttpListener();
        listener.Prefixes.Add(prefix);
        listener.Start();
        Log($"Broker listening on {prefix}");

        while (true)
        {
            try
            {
                var ctx = listener.GetContext();
                new Thread(() => HandleContext(ctx)) { IsBackground = true }.Start();
            }
            catch (Exception e) { Log($"Accept error: {e.Message}"); }
        }
    }

    static void LoadTopics()
    {
        foreach (var dir in Directory.GetDirectories(dataDir))
        {
            string topicName = Path.GetFileName(dir);
            if (!ValidTopic(topicName)) continue;
            string file = Path.Combine(dir, "messages.json");
            var topic = new Topic { Name = topicName };
            if (File.Exists(file))
            {
                try
                {
                    string json = File.ReadAllText(file);
                    var msgs = JsonSerializer.Deserialize<List<Message>>(json, FileJson);
                    if (msgs != null)
                    {
                        topic.Messages = msgs;
                        long maxId = 0;
                        foreach (var m in msgs) if (m.Id > maxId) maxId = m.Id;
                        topic.NextId = maxId + 1;
                    }
                }
                catch (Exception e)
                {
                    // Keep the unreadable file as it is: refuse publishes rather than
                    // overwrite it with a new file that starts again at id 1.
                    topic.LoadError = e.Message;
                    Log($"ERROR topic={topicName}: cannot read {file} ({e.Message}); publishes to this topic are refused until the file is repaired or removed");
                }
            }
<<<<<<< Updated upstream
=======
            try { Ownership.LoadOwner(dataDir, topicName); }
            catch (IOException e)
            {
                topic.LoadError ??= e.Message;
                Log($"ERROR topic={topicName}: {e.Message}; publishes to this topic are refused until the file is repaired");
            }
>>>>>>> Stashed changes
            if (topic.LoadError == null) ReplayJournal(topic);
            lock (TopicsLock) Topics[topicName] = topic;
        }
    }

    // Topic names become directory names, so reject anything that could escape broker-data.
    static bool ValidTopic(string name) =>
        name.Length is >= 1 and <= 64 && name != "." && name != ".." &&
        name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_' || c == '-' || c == '.');

    static Topic GetOrCreateTopic(string name)
    {
        lock (TopicsLock)
        {
            if (!Topics.TryGetValue(name, out var t))
            {
                t = new Topic { Name = name };
                Topics[name] = t;
                Directory.CreateDirectory(Path.Combine(dataDir, name));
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

    static void HandleContext(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        string client = req.RemoteEndPoint?.ToString() ?? "?";
        try
        {
            Log($"{req.HttpMethod} {req.Url.AbsolutePath} from {client}");
            string path = req.Url.AbsolutePath.TrimEnd('/');
<<<<<<< Updated upstream
=======

            // New interactive endpoints (opt-in via -open-registration)
            if (openRegistration && path.StartsWith("/accounts/", StringComparison.Ordinal))
            {
                HandleAccounts(ctx, path);
                return;
            }

            // Subscription management endpoints (require account token, opt-in)
            if (openRegistration && path.StartsWith("/subscriptions", StringComparison.Ordinal))
            {
                HandleSubscriptions(ctx, path);
                return;
            }

            // Publisher topic entry endpoints (require publisher token, opt-in)
            if (openRegistration && (path == "/publishers/topics" || path.StartsWith("/publishers/topics/", StringComparison.Ordinal)))
            {
                HandlePublisherTopics(ctx, path);
                return;
            }

            bool isList = path == "/topics";
            bool isPublish = TopicRoute(path, "/messages", out string postTopic);
            bool isStream = TopicRoute(path, "/stream", out string streamTopic);
            bool isAck = TopicRoute(path, "/ack", out string ackTopic);
>>>>>>> Stashed changes
            // GET /topics
            if (req.HttpMethod == "GET" && path == "/topics")
            {
                var list = new List<object>();
                lock (TopicsLock)
                {
                    foreach (var kv in Topics)
                    {
                        lock (kv.Value.Lock) list.Add(new { topic = kv.Key, size = kv.Value.Messages.Count });
                    }
                }
                WriteJson(res, 200, list);
                return;
            }
            // POST /topics/{topic}/messages
            if (req.HttpMethod == "POST" && TopicRoute(path, "/messages", out string postTopic))
            {
                HandlePublish(ctx, postTopic, client);
                return;
            }
            // GET /topics/{topic}/stream
            if (req.HttpMethod == "GET" && TopicRoute(path, "/stream", out string streamTopic))
            {
                HandleSubscribe(ctx, streamTopic, client);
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
        string? auth = req.Headers["Authorization"];
        if (string.IsNullOrEmpty(auth) || !auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            res.StatusCode = 401;
            res.Headers["WWW-Authenticate"] = "Bearer";
            WriteText(res, "");
            Log($"Publish unauthorized (no token) {client} topic={topicName}");
            return;
        }
        string tok = auth.Substring("Bearer ".Length).Trim();
        TokenInfo? tokenInfo = LookupToken(tok, out bool tokensReadable);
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
        if (!tokenInfo.Topics.Contains(topicName))
        {
            res.StatusCode = 403;
            WriteText(res, "");
            Log($"Publish forbidden {client} topic={topicName}");
            return;
        }
        if (req.ContentLength64 > MaxBody)
        {
            res.StatusCode = 413;
            WriteText(res, "");
            Log($"413 body too large topic={topicName} from {client}");
            return;
        }

        // read body
        string bodyStr;
        using (var sr = new StreamReader(req.InputStream, req.ContentEncoding ?? Encoding.UTF8))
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
            string sender, body;
            try
            {
                if (root.ValueKind != JsonValueKind.Object) throw new InvalidOperationException();
                sender = root.TryGetProperty("sender", out var s) ? s.GetString() ?? "" : "";
                body = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
            }
            catch (InvalidOperationException)
            {
                Log($"400 malformed message from {client} topic={topicName}");
                res.StatusCode = 400; WriteText(res, ""); return;
            }
<<<<<<< Updated upstream
            // The sender is the token's owner, not a client-supplied claim.
            sender = tokenInfo.Publisher;
=======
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
            else
            {
                // For existing topics, check if publisher has entered the topic (unless they own it or have it in token list)
                string owner = Ownership.OwnerOnDisk(dataDir, topicName);
                bool exists = owner != "" || Ownership.FolderExists(dataDir, topicName);
                bool hasInToken = tokenInfo.Topics.Contains(topicName);
                if (!(hasInToken || (exists && owner == tokenInfo.Name)))
                {
                    // Must have entered the topic
                    if (!Accounts.HasEnteredTopic(dataDir, tokenInfo.Name, topicName))
                    {
                        res.StatusCode = 403;
                        WriteText(res, "");
                        Log($"Publish forbidden {client} topic={topicName} publisher={tokenInfo.Name}: publisher has not entered this topic (use POST /publishers/topics/{topicName})");
                        return;
                    }
                }
            }

            // The sender is the token's publisher, not a client-supplied claim.
            string sender = tokenInfo.Name;
>>>>>>> Stashed changes

            var topic = GetOrCreateTopic(topicName);
            if (topic.LoadError != null)
            {
                res.StatusCode = 500;
                WriteText(res, "");
                Log($"Publish refused topic={topicName} from {client}: messages.json is unreadable ({topic.LoadError})");
                return;
            }
            Message msg;
            bool saved;
            lock (topic.Lock)
            {
                msg = new Message
                {
                    Id = topic.NextId,
                    Topic = topicName,
                    Sender = sender,
                    Body = body,
                    Time = DateTime.UtcNow
                };
                topic.Messages.Add(msg);
                // saved under the topic lock, so the file always holds the latest state
                saved = AppendJournal(topic, msg);
                if (saved)
                {
                    topic.NextId++;
                    topic.Journaled++;
                    if (topic.Journaled >= CompactEvery && !CompactTopic(topic))
                        Log($"WARN topic={topicName}: snapshot not updated, journal kept");
                    // queued under the same lock, so delivery order matches id order
                    DeliveryQueue.Add(new DeliveryItem { Msg = msg });
                }
                else
                {
                    // not saved, so not accepted: take the message back out
                    topic.Messages.RemoveAt(topic.Messages.Count - 1);
                }
            }
            if (!saved)
            {
                res.StatusCode = 500;
                WriteText(res, "");
                Log($"Publish failed (not saved) topic={topicName} from {client}");
                return;
            }
            // respond 202
            var respObj = new { id = msg.Id, topic = msg.Topic, sender = msg.Sender, body = msg.Body, time = msg.Time };
            res.StatusCode = 202;
            WriteJsonRaw(res, respObj);
            Log($"Publish accepted id={msg.Id} topic={topicName} from {client}");
        }
    }

<<<<<<< Updated upstream
=======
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

    // What the token may do with the topic (Ownership in Accounts.cs). The owner is read from the topic's folder;
    // a topic exists when it has an owner or a folder.
    static Access AccessTo(CredLine token, string topicName)
    {
        string owner = Ownership.OwnerOnDisk(dataDir, topicName);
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
            string owner = Ownership.OwnerOnDisk(dataDir, topicName);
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

>>>>>>> Stashed changes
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
        var topic = GetOrCreateTopic(topicName);
        res.StatusCode = 200;
        res.ContentType = "application/x-ndjson";
        res.SendChunked = true;
        var stream = res.OutputStream;
        var sub = new Subscriber { Topic = topicName, Client = client };
        lock (topic.Lock) topic.Subscribers.Add(sub);
        Log($"Subscriber added topic={topicName} {client}");
        try
        {
            // send the status and headers now, so the subscriber knows it is subscribed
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
                string line = JsonSerializer.Serialize(new { id = msg.Id, topic = msg.Topic, sender = msg.Sender, body = msg.Body, time = msg.Time }) + "\n";
                var outgoing = new Outgoing { Id = msg.Id, Data = Encoding.UTF8.GetBytes(line) };
                foreach (var sub in subs)
                {
                    if (sub.Alive) sub.Queue.Add(outgoing);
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

    // Writes the topic's messages through a temporary file. The caller holds topic.Lock,
    // so the file always holds the latest state and two writes for one topic never overlap.
    // Returns false (and logs why) when the file could not be written.
    static bool SaveTopic(Topic topic)
    {
        try
        {
            string dir = Path.Combine(dataDir, topic.Name);
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "messages.json");
            string tmp = file + ".tmp";
            string json = JsonSerializer.Serialize(topic.Messages, FileJson);
            File.WriteAllText(tmp, json);
            File.Move(tmp, file, overwrite: true);
            return true;
        }
        catch (Exception e)
        {
            Log($"Persist error: {e.Message}");
            return false;
        }
    }

    // Appends one message to the topic's journal and flushes it to disk before returning.
    // The caller holds topic.Lock. A failed write cuts the journal back to its old length,
    // so a refused message never comes back.
    static bool AppendJournal(Topic topic, Message msg)
    {
        try
        {
            string dir = Path.Combine(dataDir, topic.Name);
            Directory.CreateDirectory(dir);
            byte[] data = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(msg, FileJson) + "\n");
            using (var fs = new FileStream(Path.Combine(dir, JournalName), FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read))
            {
                long start = fs.Seek(0, SeekOrigin.End);
                try
                {
                    fs.Write(data, 0, data.Length);
                    fs.Flush(true);
                }
                catch
                {
                    fs.SetLength(start);
                    throw;
                }
            }
            return true;
        }
        catch (Exception e)
        {
            Log($"Persist error topic={topic.Name}: {e.Message}");
            return false;
        }
    }

    // Folds the journal into messages.json and then empties the journal. A crash between
    // the two steps is harmless: ReplayJournal skips the journal lines the snapshot holds.
    static bool CompactTopic(Topic topic)
    {
        if (!SaveTopic(topic)) return false;
        try
        {
            File.WriteAllBytes(Path.Combine(dataDir, topic.Name, JournalName), Array.Empty<byte>());
            topic.Journaled = 0;
            return true;
        }
        catch (Exception e)
        {
            Log($"Persist error topic={topic.Name}: cannot empty the journal: {e.Message}");
            return false;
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

    static readonly object tokenLock = new();
    static string lastTokenState = "";

    // Reads the tokens file on every call, so an edit takes effect at the next publish.
    // Returns the token's entry, or null when the token is not in the file. readable is
    // false when the file cannot be read at all. A change of the file, or of whether it
    // can be read, is written to the log once.
    static TokenInfo? LookupToken(string token, out bool readable)
    {
        string abs = Path.GetFullPath(tokensFile);
        string text;
        try
        {
            // File.ReadAllText detects the UTF-8 and UTF-16 byte order marks that Windows tools write
            text = File.ReadAllText(tokensFile);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            readable = false;
            string unreadable = "unreadable:" + e.Message;
            lock (tokenLock)
            {
                if (unreadable != lastTokenState)
                {
                    lastTokenState = unreadable;
                    Log($"Tokens file cannot be read: {abs} ({e.Message}). Publishes are refused until it can be read.");
                }
            }
            return null;
        }
        readable = true;
        // one entry per line: <token> <publisher> <topic1,topic2>; any white space separates the fields
        var seen = new HashSet<string>();
        TokenInfo? found = null;
        int entries = 0, skipped = 0;
        foreach (var line in text.Split('\n'))
        {
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;
            if (parts.Length < 3) { skipped++; continue; }
            if (!seen.Add(parts[0])) continue; // the first line that names a token wins
            entries++;
            if (parts[0] == token)
                found = new TokenInfo { Publisher = parts[1], Topics = new List<string>(parts[2].Split(',')) };
        }
        string loaded = "loaded:" + text;
        lock (tokenLock)
        {
            if (loaded != lastTokenState)
            {
                lastTokenState = loaded;
                Log($"Tokens file loaded: {abs} ({entries} tokens, {skipped} lines skipped)");
            }
        }
        return found;
    }

    class TokenInfo { public string Publisher; public List<string> Topics; }

    // --- Account registration and login (opt-in via -open-registration) ---

static void HandleAccounts(HttpListenerContext ctx, string path)
{
    var req = ctx.Request;
    var res = ctx.Response;
    string client = ClientOf(req);

    // Rate limiting
    if (!RegLimiter.TryAcquire(1))
    {
        res.StatusCode = 429;
        res.Headers["Retry-After"] = "1";
        WriteText(res, "");
        Log($"429 registration rate limited from {client}");
        return;
    }

    string rest = path.Substring("/accounts/".Length);
    if (req.HttpMethod == "POST" && rest == "subscribers")
    {
        RegisterAccount(ctx, true);
    }
    else if (req.HttpMethod == "POST" && rest == "publishers")
    {
        RegisterAccount(ctx, false);
    }
    else if (req.HttpMethod == "POST" && rest == "login")
    {
        LoginAccount(ctx); // Unified login for both subscriber and publisher tokens
    }
    else if (req.HttpMethod == "POST" && rest == "subscribers/login")
    {
        LoginSubscriber(ctx);
    }
    else if (req.HttpMethod == "POST" && rest == "publishers/login")
    {
        LoginPublisher(ctx);
    }
    else
    {
        res.StatusCode = 404;
        WriteText(res, "");
    }
}

static void RegisterAccount(HttpListenerContext ctx, bool isSubscriber)
{
    var req = ctx.Request;
    var res = ctx.Response;
    string client = ClientOf(req);

    string bodyStr;
    using (var sr = new StreamReader(req.InputStream, req.ContentEncoding ?? Encoding.UTF8))
        bodyStr = sr.ReadToEnd();

    JsonDocument doc;
    try { doc = JsonDocument.Parse(bodyStr); }
    catch
    {
        res.StatusCode = 400; WriteText(res, ""); return;
    }

    if (!doc.RootElement.TryGetProperty("password", out var pwdProp) || pwdProp.ValueKind != JsonValueKind.String)
    {
        res.StatusCode = 400; WriteText(res, ""); return;
    }
    string password = pwdProp.GetString() ?? "";
    if (string.IsNullOrWhiteSpace(password))
    {
        res.StatusCode = 400; WriteText(res, ""); return;
    }

    var topics = new List<string>();
    if (doc.RootElement.TryGetProperty("topics", out var tp) && tp.ValueKind == JsonValueKind.String)
    {
        string topicsStr = tp.GetString() ?? "";
        if (!string.IsNullOrWhiteSpace(topicsStr))
        {
            foreach (var t in topicsStr.Split(','))
            {
                string topic = t.Trim();
                if (topic == "*")
                {
                    if (isSubscriber)
                    {
                        topics.Add("*"); // wildcard for subscriber
                    }
                    else
                    {
                        topics.Add("*"); // for publishers, * means can create
                    }
                    continue;
                }
                if (!ValidTopic(topic))
                {
                    res.StatusCode = 400; WriteText(res, ""); return;
                }
                topics.Add(topic);
            }
        }
    }

    try
    {
        string token, identity;
        if (isSubscriber)
        {
            (token, identity) = Accounts.RegisterSubscriber(subsFile, password, topics, Log);
        }
        else
        {
            (token, identity) = Accounts.RegisterPublisher(tokensFile, password, topics, Log);
        }
        WriteJson(res, 201, new { token, identity });
        Log($"Registered {(isSubscriber ? "subscriber" : "publisher")} identity={identity} from {client}");
    }
    catch (Exception e)
    {
        Log($"Registration error: {e.Message}");
        res.StatusCode = 500; WriteText(res, "");
    }
}

static void LoginSubscriber(HttpListenerContext ctx)
{
    var req = ctx.Request;
    var res = ctx.Response;
    string client = ClientOf(req);

    string bodyStr;
    using (var sr = new StreamReader(req.InputStream, req.ContentEncoding ?? Encoding.UTF8))
        bodyStr = sr.ReadToEnd();

    JsonDocument doc;
    try { doc = JsonDocument.Parse(bodyStr); }
    catch
    {
        res.StatusCode = 400; WriteText(res, ""); return;
    }

    if (!doc.RootElement.TryGetProperty("token", out var tokProp) || tokProp.ValueKind != JsonValueKind.String)
    {
        res.StatusCode = 400; WriteText(res, ""); return;
    }
    string tok = tokProp.GetString() ?? "";
    tok = tok.Trim();
    if (string.IsNullOrEmpty(tok))
    {
        res.StatusCode = 400; WriteText(res, ""); return;
    }

    var (identity, name, topics, _) = Accounts.LoginSubscriber(subsFile, tok, out bool readable, Log);
    if (!readable)
    {
        res.StatusCode = 401;
        res.Headers["WWW-Authenticate"] = "Bearer";
        WriteText(res, ""); return;
    }
    if (identity == null)
    {
        res.StatusCode = 401;
        res.Headers["WWW-Authenticate"] = "Bearer";
        WriteText(res, ""); return;
    }

    WriteJson(res, 200, new
    {
        type = "subscriber",
        identity = identity,
        name = name,
        topics = topics,
        canCreate = false
    });
}

static void LoginPublisher(HttpListenerContext ctx)
{
    var req = ctx.Request;
    var res = ctx.Response;
    string client = ClientOf(req);

    string bodyStr;
    using (var sr = new StreamReader(req.InputStream, req.ContentEncoding ?? Encoding.UTF8))
        bodyStr = sr.ReadToEnd();

    JsonDocument doc;
    try { doc = JsonDocument.Parse(bodyStr); }
    catch
    {
        res.StatusCode = 400; WriteText(res, ""); return;
    }

    if (!doc.RootElement.TryGetProperty("token", out var tokProp) || tokProp.ValueKind != JsonValueKind.String)
    {
        res.StatusCode = 400; WriteText(res, ""); return;
    }
    string tok = tokProp.GetString() ?? "";
    tok = tok.Trim();
    if (string.IsNullOrEmpty(tok))
    {
        res.StatusCode = 400; WriteText(res, ""); return;
    }

    var (identity, name, topics, canCreate) = Accounts.LoginPublisher(tokensFile, tok, out bool readable, Log);
    if (!readable)
    {
        res.StatusCode = 401;
        res.Headers["WWW-Authenticate"] = "Bearer";
        WriteText(res, ""); return;
    }
    if (identity == null)
    {
        res.StatusCode = 401;
        res.Headers["WWW-Authenticate"] = "Bearer";
        WriteText(res, ""); return;
    }

    WriteJson(res, 200, new
    {
        type = "publisher",
        identity = identity,
        name = name,
        topics = topics,
        canCreate = canCreate
    });
}

static void LoginAccount(HttpListenerContext ctx)
{
    var req = ctx.Request;
    var res = ctx.Response;
    string client = ClientOf(req);

    string bodyStr;
    using (var sr = new StreamReader(req.InputStream, req.ContentEncoding ?? Encoding.UTF8))
        bodyStr = sr.ReadToEnd();

    JsonDocument doc;
    try { doc = JsonDocument.Parse(bodyStr); }
    catch
    {
        res.StatusCode = 400; WriteText(res, ""); return;
    }

    if (!doc.RootElement.TryGetProperty("token", out var tokProp) || tokProp.ValueKind != JsonValueKind.String)
    {
        res.StatusCode = 400; WriteText(res, ""); return;
    }
    string tok = tokProp.GetString() ?? "";
    tok = tok.Trim();
    if (string.IsNullOrEmpty(tok))
    {
        res.StatusCode = 400; WriteText(res, ""); return;
    }

    // Try as publisher token first
    var (pubIdentity, pubName, pubTopics, pubCanCreate) = Accounts.LoginPublisher(tokensFile, tok, out bool readable, Log);
    if (readable && pubIdentity != null)
    {
        WriteJson(res, 200, new
        {
            type = "publisher",
            identity = pubIdentity,
            name = pubName,
            topics = pubTopics,
            canCreate = pubCanCreate
        });
        return;
    }

    // Try as subscriber account
    var (subIdentity, subName, subTopics, _) = Accounts.LoginSubscriber(subsFile, tok, out readable, Log);
    if (!readable)
    {
        res.StatusCode = 401;
        res.Headers["WWW-Authenticate"] = "Bearer";
        WriteText(res, ""); return;
    }
    if (subIdentity == null)
    {
        res.StatusCode = 401;
        res.Headers["WWW-Authenticate"] = "Bearer";
        WriteText(res, ""); return;
    }

    WriteJson(res, 200, new
    {
        type = "subscriber",
        identity = subIdentity,
        name = subName,
        topics = subTopics,
        canCreate = false
    });
}

// --- Subscription management (subscriber side) ---

static void HandleSubscriptions(HttpListenerContext ctx, string path)
{
    var req = ctx.Request;
    var res = ctx.Response;
    string client = ClientOf(req);

    string auth = req.Headers["Authorization"];
    if (string.IsNullOrEmpty(auth) || !auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
    {
        res.StatusCode = 401;
        res.Headers["WWW-Authenticate"] = "Bearer";
        WriteText(res, ""); return;
    }
    string tok = auth.Substring("Bearer ".Length).Trim();

    // Verify account token
    var (identity, name, grantedTopicsStr, _) = Accounts.LoginSubscriber(subsFile, tok, out bool readable, Log);
    if (!readable)
    {
        res.StatusCode = 401;
        res.Headers["WWW-Authenticate"] = "Bearer";
        WriteText(res, ""); return;
    }
    if (identity == null)
    {
        res.StatusCode = 401;
        res.Headers["WWW-Authenticate"] = "Bearer";
        WriteText(res, ""); return;
    }
    string account = identity;

    // Parse granted topics string: "*" means wildcard (null), otherwise comma-separated list
    List<string> grantedTopics = null;
    if (grantedTopicsStr != "*" && !string.IsNullOrEmpty(grantedTopicsStr))
    {
        grantedTopics = grantedTopicsStr.Split(',').ToList();
    }

    string rest = path.Substring("/subscriptions".Length);
    if (req.HttpMethod == "GET" && (rest == "" || rest == "/"))
    {
        ListSubscriptions(res, account, grantedTopics);
    }
    else if (req.HttpMethod == "PUT" && rest.StartsWith("/"))
    {
        string topic = rest.Substring(1);
        if (!ValidTopic(topic)) { res.StatusCode = 400; WriteText(res, ""); return; }
        SubscribeAccount(res, account, topic, grantedTopics);
    }
    else if (req.HttpMethod == "DELETE" && rest.StartsWith("/"))
    {
        string topic = rest.Substring(1);
        if (!ValidTopic(topic)) { res.StatusCode = 400; WriteText(res, ""); return; }
        UnsubscribeAccount(res, account, topic);
    }
    else
    {
        res.StatusCode = 404; WriteText(res, "");
    }
}

static void ListSubscriptions(HttpListenerResponse res, string account, List<string> grantedTopics)
{
    var topics = Accounts.ListSubscriptions(dataDir, account);
    if (topics.Count == 0)
    {
        // If no explicit subscriptions yet, check if account has wildcard access
        if (grantedTopics == null)
        {
            // Wildcard account - list all broker topics
            lock (TopicsLock) foreach (var name in Topics.Keys) topics.Add(name);
        }
        else
        {
            // Limited account with no explicit subscriptions - return empty list
            // (could also return granted topics as available to subscribe)
        }
    }
    topics.Sort(StringComparer.Ordinal);
    WriteJson(res, 200, new { topics, identity = account });
}

static void SubscribeAccount(HttpListenerResponse res, string account, string topic, List<string> grantedTopics)
{
    // Check if topic is in granted topics (or wildcard)
    if (grantedTopics != null && !grantedTopics.Contains(topic))
    {
        res.StatusCode = 403; WriteText(res, "");
        Log($"403 account {account} may not subscribe to topic={topic} (not in grant list)");
        return;
    }

    // Add to account's active subscriptions
    bool added = Accounts.SubscribeAccount(dataDir, account, topic);
    if (!added)
    {
        WriteJson(res, 200, new { status = "already subscribed", topic }); return;
    }

    WriteJson(res, 201, new { status = "subscribed", topic });
    Log($"Account {account} subscribed to topic={topic}");
}

static void UnsubscribeAccount(HttpListenerResponse res, string account, string topic)
{
    bool removed = Accounts.UnsubscribeAccount(dataDir, account, topic);
    if (!removed)
    {
        res.StatusCode = 404; WriteText(res, ""); return;
    }

    WriteJson(res, 200, new { status = "unsubscribed", topic });
    Log($"Account {account} unsubscribed from topic={topic} (position kept)");
}

// --- Publisher topic entry management ---

static void HandlePublisherTopics(HttpListenerContext ctx, string path)
{
    var req = ctx.Request;
    var res = ctx.Response;
    string client = ClientOf(req);

    string auth = req.Headers["Authorization"];
    if (string.IsNullOrEmpty(auth) || !auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
    {
        res.StatusCode = 401;
        res.Headers["WWW-Authenticate"] = "Bearer";
        WriteText(res, ""); return;
    }
    string tok = auth.Substring("Bearer ".Length).Trim();

    var (identity, name, grantedTopicsStr, canCreate) = Accounts.LoginPublisher(tokensFile, tok, out bool readable, Log);
    if (!readable)
    {
        res.StatusCode = 401;
        res.Headers["WWW-Authenticate"] = "Bearer";
        WriteText(res, ""); return;
    }
    if (identity == null)
    {
        res.StatusCode = 401;
        res.Headers["WWW-Authenticate"] = "Bearer";
        WriteText(res, ""); return;
    }

    // Parse granted topics string: comma-separated list (may include "*")
    List<string> grantedTopics = new List<string>();
    if (!string.IsNullOrEmpty(grantedTopicsStr))
    {
        grantedTopics = grantedTopicsStr.Split(',').ToList();
    }

    string rest;
    string topic;
    if (path == "/publishers/topics")
    {
        rest = "";
        topic = "";
    }
    else
    {
        rest = path.Substring("/publishers/topics/".Length);
        topic = rest;
    }

    if (req.HttpMethod == "POST" && !string.IsNullOrEmpty(topic))
    {
        if (!ValidTopic(topic)) { res.StatusCode = 400; WriteText(res, ""); return; }
        EnterTopic(res, identity, name, topic, grantedTopics, canCreate);
    }
    else if (req.HttpMethod == "DELETE" && !string.IsNullOrEmpty(topic))
    {
        if (!ValidTopic(topic)) { res.StatusCode = 400; WriteText(res, ""); return; }
        LeaveTopic(res, identity, name, topic);
    }
    else if (req.HttpMethod == "GET" && (rest == "" || rest == "/"))
    {
        ListEnteredTopics(res, identity);
    }
    else
    {
        res.StatusCode = 405; WriteText(res, "");
    }
}

static void ListEnteredTopics(HttpListenerResponse res, string identity)
{
    var topics = Accounts.ListEnteredTopics(dataDir, identity);
    WriteJson(res, 200, new { topics, identity });
}

static void EnterTopic(HttpListenerResponse res, string identity, string name, string topic, List<string> grantedTopics, bool canCreate)
{
    // Check if publisher is allowed: topic in token's list, or *, or owns it
    bool allowed = grantedTopics.Contains(topic) || canCreate;
    if (!allowed)
    {
        string owner = Ownership.OwnerOnDisk(dataDir, topic);
        bool exists = owner != "" || Ownership.FolderExists(dataDir, topic);
        if (exists && owner == name) allowed = true;
    }
    if (!allowed)
    {
        res.StatusCode = 403; WriteText(res, "");
        Log($"403 publisher {name} may not enter topic={topic}");
        return;
    }

    // Track entered topics
    bool added = Accounts.EnterTopic(dataDir, identity, topic);
    if (!added)
    {
        WriteJson(res, 200, new { status = "already entered", topic }); return;
    }

    // If this is a new topic (doesn't exist), the publisher becomes the owner on first publish
    // The ownership is created in HandlePublish when Access.Create is returned
    WriteJson(res, 201, new { status = "entered", topic });
    Log($"Publisher {name} entered topic={topic}");
}

static void LeaveTopic(HttpListenerResponse res, string identity, string name, string topic)
{
    bool removed = Accounts.LeaveTopic(dataDir, identity, topic);
    if (!removed)
    {
        res.StatusCode = 404; WriteText(res, ""); return;
    }

    WriteJson(res, 200, new { status = "left", topic });
    Log($"Publisher {name} left topic={topic}");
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
