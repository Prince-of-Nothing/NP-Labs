using Grpc.Core;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Broker;

public class BrokerService : Broker.Broker.BrokerBase
{
    static string dataDir = "broker-data";
    static readonly JsonSerializerOptions FileJson = new() { IncludeFields = true };
    static readonly object TopicsLock = new();
    static readonly Dictionary<string, Topic> Topics = new();
    static readonly Channel<DeliveryItem> DeliveryQueue = Channel.CreateUnbounded<DeliveryItem>();
    // The tokens file: the TOKENS_FILE environment variable if set, otherwise tokens.txt
    // in the folder the broker is started from.
    static readonly string tokensFile = Environment.GetEnvironmentVariable("TOKENS_FILE") ?? "tokens.txt";
    public static string TokensPath => tokensFile; // for the startup log in Program.cs
    // messages.journal: append-only, one JSON line per accepted message, flushed per publish
    const string JournalName = "messages.journal";
    // how many journal lines build up before messages.json is rewritten and the journal emptied
    const int CompactEvery = 100;

    static BrokerService()
    {
        Directory.CreateDirectory(dataDir);
        LoadTopics();
        _ = Task.Run(DeliveryLoop);
    }

    public BrokerService() { }

    public class MessageRec { public long Id; public string Topic; public string Sender; public string Body; public DateTime Time; }
    class Topic
    {
        public string Name;
        public long NextId = 1;
        public List<MessageRec> Messages = new();
        public List<Subscriber> Subscribers = new();
        public string LoadError; // set when messages.json could not be read; publishes are refused
        public int Journaled; // lines in the journal not yet folded into messages.json
        public object Lock = new();
    }
    // One open Subscribe call. Deliveries are queued without blocking; the call's own
    // handler writes the queue to its client, so a slow client only slows itself.
    class Subscriber
    {
        public string Client = "?";
        public Channel<Broker.Message> Queue = Channel.CreateUnbounded<Broker.Message>();
    }
    class DeliveryItem { public MessageRec Msg = null!; }

    static void Log(string text) { Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {text}"); }

    static void LoadTopics()
    {
        foreach (var dir in Directory.GetDirectories(dataDir))
        {
            string name = Path.GetFileName(dir);
            if (!ValidTopic(name)) continue;
            string file = Path.Combine(dir, "messages.json");
            var topic = new Topic { Name = name };
            if (File.Exists(file))
            {
                try
                {
                    var msgs = JsonSerializer.Deserialize<List<MessageRec>>(File.ReadAllText(file), FileJson);
                    if (msgs != null) { topic.Messages = msgs; topic.NextId = msgs.Select(m => m.Id).DefaultIfEmpty(0).Max() + 1; }
                }
                catch (Exception e)
                {
                    // Keep the unreadable file as it is: refuse publishes rather than
                    // overwrite it with a new file that starts again at id 1.
                    topic.LoadError = e.Message;
                    Log($"ERROR topic={name}: cannot read {file} ({e.Message}); publishes to this topic are refused until the file is repaired or removed");
                }
            }
<<<<<<< Updated upstream
=======
            try { Ownership.LoadOwner(dataDir, name); }
            catch (IOException e)
            {
                topic.LoadError ??= e.Message;
                Log($"ERROR topic={name}: {e.Message}; publishes to this topic are refused until the file is repaired");
            }
>>>>>>> Stashed changes
            if (topic.LoadError == null) ReplayJournal(topic);
            lock (TopicsLock) Topics[name] = topic;
        }
    }

    // Topic names become directory names, so reject anything that could escape broker-data.
    static bool ValidTopic(string name) =>
        name.Length is >= 1 and <= 64 && name != "." && name != ".." &&
        name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_' || c == '-' || c == '.');

    static Topic GetOrCreate(string name)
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

    // Logs a refused publish and returns the error to send back to the client.
    static RpcException Refuse(StatusCode code, string detail, string topic, string peer)
    {
        Log($"Publish rejected topic={topic} from {peer}: {code} {detail}");
        return new RpcException(new Status(code, detail));
    }

    public override Task<PublishReply> Publish(PublishRequest request, ServerCallContext context)
    {
        string topicName = request.Topic;
        string peer = context.Peer;
        // auth: the token comes only from the "authorization" metadata ("Bearer <token>").
        // Without a readable tokens file every publish is refused (fail closed).
        string token = context.RequestHeaders.GetValue("authorization");
        if (string.IsNullOrWhiteSpace(token)) throw Refuse(StatusCode.Unauthenticated, "missing token", topicName, peer);
        token = token.Trim();
        if (token.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) token = token.Substring(7).Trim();
        TokenInfo ti = LookupToken(token, out bool tokensReadable);
        if (!tokensReadable) throw Refuse(StatusCode.Unauthenticated, "tokens file unreadable", topicName, peer);
        if (ti == null) throw Refuse(StatusCode.Unauthenticated, "unknown token", topicName, peer);
        if (!ti.Topics.Contains(topicName)) throw Refuse(StatusCode.PermissionDenied, "topic not allowed", topicName, peer);
        if (!ValidTopic(topicName)) throw Refuse(StatusCode.InvalidArgument, "invalid topic name", topicName, peer);

        var topic = GetOrCreate(topicName);
        if (topic.LoadError != null)
        {
            Log($"Publish refused topic={topicName} from {peer}: messages.json is unreadable ({topic.LoadError})");
            throw new RpcException(new Status(StatusCode.Internal, "topic unavailable: stored messages cannot be read"));
        }
        MessageRec msg;
        bool saved;
        lock (topic.Lock)
        {
            // the sender is the token's owner, not a client-supplied claim
            msg = new MessageRec { Id = topic.NextId, Topic = topicName, Sender = ti.Publisher, Body = request.Body, Time = DateTime.UtcNow };
            topic.Messages.Add(msg);
            // saved under the topic lock, so the file always holds the latest state
            saved = AppendJournal(topic, msg);
            if (saved)
            {
                topic.NextId++;
                topic.Journaled++;
                if (topic.Journaled >= CompactEvery && !CompactTopic(topic))
                    Log($"WARN topic={topicName}: snapshot not updated, journal kept");
                // unbounded channel: TryWrite always succeeds; doing it under the lock keeps delivery in id order
                DeliveryQueue.Writer.TryWrite(new DeliveryItem { Msg = msg });
            }
            else
            {
                // not saved, so not accepted: take the message back out
                topic.Messages.RemoveAt(topic.Messages.Count - 1);
            }
        }
        if (!saved) throw new RpcException(new Status(StatusCode.Internal, "could not save the message"));
        Log($"Publish id={msg.Id} topic={topicName} from {peer}: ok");
        return Task.FromResult(new PublishReply { Id = msg.Id, Topic = msg.Topic, Sender = msg.Sender, Body = msg.Body, Time = Google.Protobuf.WellKnownTypes.Timestamp.FromDateTime(msg.Time.ToUniversalTime()) });
    }

    public override async Task Subscribe(SubscribeRequest request, IServerStreamWriter<Broker.Message> responseStream, ServerCallContext context)
    {
        string peer = context.Peer;
        if (!ValidTopic(request.Topic))
        {
            Log($"Subscribe rejected: invalid topic name \"{request.Topic}\" from {peer}");
            throw new RpcException(new Status(StatusCode.InvalidArgument, "invalid topic name"));
        }
        var topic = GetOrCreate(request.Topic);
<<<<<<< Updated upstream
        var me = new Sub { Client = peer };
        lock (topic.Lock) topic.Subscribers.Add(me);
        Log($"Subscriber added topic={request.Topic} {peer}");
=======
        bool hasAfter = request.HasAfterId;
        long afterId = request.AfterId;
        if (account != null)
        {
            try { afterId = AccountPosition(account, request.Topic); } // see Positions.ContinueFrom in Accounts.cs
            catch (IOException e)
            {
                Log($"Subscribe failed topic={request.Topic} from {peer}: cannot read or write the position of {account}: {e.Message}");
                throw new RpcException(new Status(StatusCode.Internal, "position unavailable"));
            }
            hasAfter = true;
        }
        var me = new Subscriber { Client = peer };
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
                long after = afterId;
                if (after > head)
                {
                    Log($"WARN topic={request.Topic}: resume point {after} is ahead of the newest id {head} (the broker data was probably reset); sending everything");
                    after = 0;
                }
                int first = topic.Messages.FindIndex(m => m.Id > after);
                int count = 0;
                if (first >= 0)
                    for (int i = first; i < topic.Messages.Count; i++) { me.Queue.Writer.TryWrite(ToProto(topic.Messages[i])); count++; }
                resume = $"after id {after}, {count} missed messages";
                afterId = after; // the position that was used, for the header
            }
            me.Skip = head;
            topic.Subscribers.Add(me);
        }
        Log($"Subscriber added topic={request.Topic} {peer} client=\"{name}\" account=\"{account}\" resume={resume}");
>>>>>>> Stashed changes
        try
        {
            // send the headers now, so the subscriber knows the stream is open before the first message
            await context.WriteResponseHeadersAsync(new Metadata());
            // Messages are written in queue order. The loop ends when the call is cancelled
            // (the client went away) or when a write fails.
            await foreach (var m in me.Queue.Reader.ReadAllAsync(context.CancellationToken))
            {
                await responseStream.WriteAsync(m);
                Log($"Delivered id={m.Id} topic={request.Topic} to {peer}: ok");
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            Log($"Subscriber dropped topic={request.Topic} {peer}: write failed: {e.Message}");
        }
        finally
        {
            lock (topic.Lock) topic.Subscribers.Remove(me);
            Log($"Subscriber gone topic={request.Topic} {peer}");
        }
    }

    public override Task<ListTopicsReply> ListTopics(ListTopicsRequest request, ServerCallContext context)
    {
        var reply = new ListTopicsReply();
        lock (TopicsLock)
        {
            foreach (var kv in Topics)
            {
                lock (kv.Value.Lock) reply.Topics.Add(new TopicInfo { Name = kv.Key, Size = kv.Value.Messages.Count });
            }
        }
        Log($"ListTopics from {context.Peer}: {reply.Topics.Count} topics");
        return Task.FromResult(reply);
    }

    // Takes the published messages in id order and queues each one for every subscriber of
    // its topic. Queuing never blocks, so one slow client cannot hold up the others.
    static async Task DeliveryLoop()
    {
        Log("DeliveryLoop started");
        await foreach (var item in DeliveryQueue.Reader.ReadAllAsync())
        {
            try
            {
                var msg = item.Msg;
                Topic topic;
                lock (TopicsLock) Topics.TryGetValue(msg.Topic, out topic);
                if (topic == null) continue;
<<<<<<< Updated upstream
                List<Sub> subs;
                lock (topic.Lock) subs = new List<Sub>(topic.Subscribers);
                var m = new Broker.Message { Id = msg.Id, Topic = msg.Topic, Sender = msg.Sender, Body = msg.Body, Time = Google.Protobuf.WellKnownTypes.Timestamp.FromDateTime(msg.Time.ToUniversalTime()) };
                foreach (var sub in subs) sub.Queue.Writer.TryWrite(m);
=======
                List<Subscriber> subs;
                lock (topic.Lock) subs = new List<Subscriber>(topic.Subscribers);
                var m = ToProto(msg);
                foreach (var sub in subs) if (msg.Id > sub.Skip) sub.Queue.Writer.TryWrite(m);
>>>>>>> Stashed changes
            }
            catch (Exception e)
            {
                // keep the delivery loop running: one bad message must not stop the others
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
            File.WriteAllText(tmp, JsonSerializer.Serialize(topic.Messages, FileJson));
            File.Move(tmp, file, overwrite: true);
            return true;
        }
        catch (Exception e)
        {
            Log($"Persist error topic={topic.Name}: {e.Message}");
            return false;
        }
    }

    // Appends one message to the topic's journal and flushes it to disk before returning.
    // The caller holds topic.Lock. A failed write cuts the journal back to its old length,
    // so a refused message never comes back.
    static bool AppendJournal(Topic topic, MessageRec msg)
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
            MessageRec m = null;
            try
            {
                m = JsonSerializer.Deserialize<MessageRec>(line, FileJson);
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

<<<<<<< Updated upstream
    static readonly object tokenLock = new();
    static string lastTokenState = "";
=======
    // What the token may do with the topic (Ownership in Accounts.cs). The owner is read from the topic's folder;
    // a topic exists when it has an owner or a folder.
    static Access AccessTo(CredLine token, string topicName)
    {
        string owner = Ownership.OwnerOnDisk(dataDir, topicName);
        bool exists = owner != "" || Ownership.FolderExists(dataDir, topicName);
        return Ownership.Decide(token, topicName, owner, exists);
    }
>>>>>>> Stashed changes

    // Reads the tokens file on every call, so an edit takes effect at the next publish.
    // Returns the token's entry, or null when the token is not in the file. readable is
    // false when the file cannot be read at all. A change of the file, or of whether it
    // can be read, is written to the log once.
    static TokenInfo LookupToken(string token, out bool readable)
    {
        string abs = Path.GetFullPath(tokensFile);
        string text;
        try
        {
<<<<<<< Updated upstream
            // File.ReadAllText detects the UTF-8 and UTF-16 byte order marks that Windows tools write
            text = File.ReadAllText(tokensFile);
=======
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
            GetOrCreate(topicName);
            return CreateResult.Created;
>>>>>>> Stashed changes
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
<<<<<<< Updated upstream
    class TokenInfo { public string Publisher; public List<string> Topics; }
=======

    // --- Interactive accounts & topics (opt-in via -open-registration) ---

    // Checks if open registration is enabled. Returns error status if not.
    static RpcException CheckOpenReg()
    {
        if (!Accounts.OpenRegistration)
            return new RpcException(new Status(StatusCode.Unimplemented, "interactive endpoints not enabled (use -open-registration)"));
        return null;
    }

    // Extracts bearer token from metadata. Returns null if missing or malformed.
    static string GetBearerToken(ServerCallContext context)
    {
        string auth = context.RequestHeaders.GetValue("authorization");
        if (string.IsNullOrWhiteSpace(auth)) return null;
        return Accounts.BearerToken(auth);
    }

    // Validates topic name format.
    static bool ValidTopicName(string topic, out RpcException error)
    {
        if (!ValidTopic(topic))
        {
            error = new RpcException(new Status(StatusCode.InvalidArgument, "invalid topic name"));
            return false;
        }
        error = null;
        return true;
    }

    public override Task<RegisterReply> Register(RegisterRequest request, ServerCallContext context)
    {
        var err = CheckOpenReg();
        if (err != null) throw err;

        string client = context.Peer;
        string password = request.Password?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(password))
            throw new RpcException(new Status(StatusCode.InvalidArgument, "password required"));

        bool isPublisher = request.IsPublisher;
        string topicsStr = request.Topics?.Trim() ?? "";
        var topics = new List<string>();

        if (isPublisher)
        {
            if (string.IsNullOrWhiteSpace(topicsStr))
                throw new RpcException(new Status(StatusCode.InvalidArgument, "publisher requires at least one topic"));
            foreach (var t in topicsStr.Split(','))
            {
                string topic = t.Trim();
                if (topic == "*") { topics.Add("*"); continue; }
                if (!ValidTopic(topic))
                    throw new RpcException(new Status(StatusCode.InvalidArgument, $"invalid topic name: {topic}"));
                topics.Add(topic);
            }
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(topicsStr) && topicsStr != "*")
            {
                foreach (var t in topicsStr.Split(','))
                {
                    string topic = t.Trim();
                    if (!ValidTopic(topic))
                        throw new RpcException(new Status(StatusCode.InvalidArgument, $"invalid topic name: {topic}"));
                    topics.Add(topic);
                }
            }
        }

        string label = isPublisher ? "pub" : "sub";
        if (topics.Count > 0 && topics[0] != "*")
            label = topics[0];
        else if (topics.Count > 0 && topics[0] == "*")
            label = isPublisher ? "any" : "all";

        string token = label + "_" + password;
        string stored = Secrets.Store(token);
        string identity = Secrets.IdentityOf(stored);

        // Check for duplicate token
        string file = isPublisher ? tokensFile : subsFile;
        if (File.Exists(file))
        {
            foreach (var existingLine in File.ReadAllLines(file))
            {
                var parts = existingLine.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 1 && Secrets.Matches(parts[0], token))
                    throw new RpcException(new Status(StatusCode.AlreadyExists, "token already exists"));
            }
        }

        // Write token to file
        string topicText = isPublisher
            ? (topics.Count == 0 ? "" : string.Join(",", topics))
            : (topics.Count == 0 || (topics.Count == 1 && topics[0] == "*") ? "*" : string.Join(",", topics));
        string newLine = stored + " " + topicText + "\n";

        string tmp = file + ".tmp";
        byte[] existing = File.Exists(file) ? File.ReadAllBytes(file) : Array.Empty<byte>();
        byte[] lineBytes = Encoding.UTF8.GetBytes(newLine);
        byte[] all = new byte[existing.Length + lineBytes.Length];
        Buffer.BlockCopy(existing, 0, all, 0, existing.Length);
        Buffer.BlockCopy(lineBytes, 0, all, existing.Length, lineBytes.Length);
        File.WriteAllBytes(tmp, all);
        File.Move(tmp, file, overwrite: true);

        Log($"Registered {(isPublisher ? "publisher" : "subscriber")} identity={identity} from {client}");
        return Task.FromResult(new RegisterReply { Token = token, Identity = identity });
    }

    public override Task<LoginReply> Login(LoginRequest request, ServerCallContext context)
    {
        var err = CheckOpenReg();
        if (err != null) throw err;

        string token = request.Token?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(token))
            throw new RpcException(new Status(StatusCode.InvalidArgument, "token required"));

        // Try subscriber file first
        var (subIdentity, subName, subTopics, _) = Accounts.LoginSubscriber(subsFile, token, out bool subReadable, Log);
        if (subReadable && subIdentity != null)
        {
            string topicsStr = subTopics == null ? "*" : string.Join(",", subTopics);
            return Task.FromResult(new LoginReply { Type = "subscriber", Identity = subIdentity, Topics = topicsStr, CanCreate = false });
        }

        // Try publisher file
        var (pubIdentity, pubName, pubTopics, canCreate) = Accounts.LoginPublisher(tokensFile, token, out bool pubReadable, Log);
        if (pubReadable && pubIdentity != null)
        {
            string topicsStr = string.Join(",", pubTopics);
            return Task.FromResult(new LoginReply { Type = "publisher", Identity = pubIdentity, Topics = topicsStr, CanCreate = canCreate });
        }

        throw new RpcException(new Status(StatusCode.Unauthenticated, "unknown token"));
    }

    // Validates subscriber token and returns account identity. Throws RpcException on failure.
    static string ValidateSubscriberToken(ServerCallContext context, string topic, out CredLine info)
    {
        string token = GetBearerToken(context);
        if (token == null) throw new RpcException(new Status(StatusCode.Unauthenticated, "missing token"));

        info = Accounts.Lookup(subsFile, token, out bool readable, Log);
        if (!readable) throw new RpcException(new Status(StatusCode.Unauthenticated, "subscribers file unreadable"));
        if (info == null) throw new RpcException(new Status(StatusCode.Unauthenticated, "unknown account token"));
        if (info.Topics != null && !info.Topics.Contains(topic) && !info.Topics.Contains("*"))
            throw new RpcException(new Status(StatusCode.PermissionDenied, "topic not allowed for this account"));

        return info.Name;
    }

    public override Task<SubReply> Sub(SubRequest request, ServerCallContext context)
    {
        var err = CheckOpenReg();
        if (err != null) throw err;

        string topic = request.Topic?.Trim() ?? "";
        if (!ValidTopicName(topic, out var topicErr)) throw topicErr;

        string account = ValidateSubscriberToken(context, topic, out _);

        bool added = Accounts.SubscribeAccount(dataDir, account, topic);
        string status = added ? "subscribed" : "already subscribed";

        Log($"Account {account} {status} to topic={topic}");
        return Task.FromResult(new SubReply { Status = status, Topic = topic });
    }

    public override Task<UnsubReply> Unsub(UnsubRequest request, ServerCallContext context)
    {
        var err = CheckOpenReg();
        if (err != null) throw err;

        string topic = request.Topic?.Trim() ?? "";
        if (!ValidTopicName(topic, out var topicErr)) throw topicErr;

        string account = ValidateSubscriberToken(context, topic, out _);

        bool removed = Accounts.UnsubscribeAccount(dataDir, account, topic);
        if (!removed)
            throw new RpcException(new Status(StatusCode.NotFound, "subscription not found"));

        Log($"Account {account} unsubscribed from topic={topic} (position kept)");
        return Task.FromResult(new UnsubReply { Status = "unsubscribed", Topic = topic });
    }

    public override Task<ListSubscriptionsReply> ListSubscriptions(ListSubscriptionsRequest request, ServerCallContext context)
    {
        var err = CheckOpenReg();
        if (err != null) throw err;

        string token = GetBearerToken(context);
        if (token == null) throw new RpcException(new Status(StatusCode.Unauthenticated, "missing token"));

        // Try subscriber account first
        var (subIdentity, _, subGranted, _) = Accounts.LoginSubscriber(subsFile, token, out bool subReadable, Log);
        if (subReadable && subIdentity != null)
        {
            var topics = Accounts.ListSubscriptions(dataDir, subIdentity);
            if (topics.Count == 0 && subGranted == null)
            {
                // Wildcard account - list all broker topics
                lock (TopicsLock) foreach (var name in Topics.Keys) topics.Add(name);
            }
            topics.Sort(StringComparer.Ordinal);
            return Task.FromResult(new ListSubscriptionsReply { Topics = { topics }, Identity = subIdentity });
        }

        // Try publisher token
        var (pubIdentity, _, _, _) = Accounts.LoginPublisher(tokensFile, token, out bool pubReadable, Log);
        if (pubReadable && pubIdentity != null)
        {
            var topics = Accounts.ListEnteredTopics(dataDir, pubIdentity);
            return Task.FromResult(new ListSubscriptionsReply { Topics = { topics }, Identity = pubIdentity });
        }

        throw new RpcException(new Status(StatusCode.Unauthenticated, "unknown token"));
    }

    // Validates publisher token and returns publisher identity. Throws RpcException on failure.
    static string ValidatePublisherToken(ServerCallContext context, string topic, out CredLine info, out bool canCreate)
    {
        string token = GetBearerToken(context);
        if (token == null) throw new RpcException(new Status(StatusCode.Unauthenticated, "missing token"));

        info = Publishers.Lookup(tokensFile, token, out bool readable, Log);
        if (!readable) throw new RpcException(new Status(StatusCode.Unauthenticated, "tokens file unreadable"));
        if (info == null) throw new RpcException(new Status(StatusCode.Unauthenticated, "unknown publisher token"));

        canCreate = info.Create;
        bool allowed = info.Topics.Contains(topic) || canCreate;
        if (!allowed)
        {
            string owner = Ownership.OwnerOnDisk(dataDir, topic);
            bool exists = owner != "" || Ownership.FolderExists(dataDir, topic);
            if (exists && owner == info.Name) allowed = true;
        }
        if (!allowed) throw new RpcException(new Status(StatusCode.PermissionDenied, "topic not allowed for this publisher"));

        return info.Name;
    }

    public override Task<EnterTopicReply> EnterTopic(EnterTopicRequest request, ServerCallContext context)
    {
        var err = CheckOpenReg();
        if (err != null) throw err;

        string topic = request.Topic?.Trim() ?? "";
        if (!ValidTopicName(topic, out var topicErr)) throw topicErr;

        string publisher = ValidatePublisherToken(context, topic, out _, out _);

        bool added = Accounts.EnterTopic(dataDir, publisher, topic);
        string status = added ? "entered" : "already entered";

        Log($"Publisher {publisher} {status} topic={topic}");
        return Task.FromResult(new EnterTopicReply { Status = status, Topic = topic });
    }

    public override Task<LeaveTopicReply> LeaveTopic(LeaveTopicRequest request, ServerCallContext context)
    {
        var err = CheckOpenReg();
        if (err != null) throw err;

        string topic = request.Topic?.Trim() ?? "";
        if (!ValidTopicName(topic, out var topicErr)) throw topicErr;

        string publisher = ValidatePublisherToken(context, topic, out _, out _);

        bool removed = Accounts.LeaveTopic(dataDir, publisher, topic);
        if (!removed)
            throw new RpcException(new Status(StatusCode.NotFound, "topic not entered"));

        Log($"Publisher {publisher} left topic={topic}");
        return Task.FromResult(new LeaveTopicReply { Status = "left", Topic = topic });
    }
>>>>>>> Stashed changes
}
