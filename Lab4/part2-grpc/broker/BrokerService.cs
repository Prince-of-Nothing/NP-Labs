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
    // subscriber accounts (optional extension, see Accounts.cs)
    static readonly string subsFile = Environment.GetEnvironmentVariable("SUBSCRIBERS_FILE") ?? "subscribers.txt";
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
        public List<Sub> Subscribers = new();
        public string LoadError; // set when messages.json could not be read; publishes are refused
        public string Owner = ""; // the publisher that created the topic with "*", or "" (Accounts.cs)
        public int Journaled; // lines in the journal not yet folded into messages.json
        public object Lock = new();
    }
    // One open Subscribe call. Deliveries are queued without blocking; the call's own
    // handler writes the queue to its client, so a slow client only slows itself.
    class Sub
    {
        public string Client = "?";
        // The newest id the topic had when this subscriber subscribed. The delivery loop
        // does not queue a message with an id up to Skip: it was sent in the resume replay
        // already, or it was published before the subscription.
        public long Skip;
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
            try { topic.Owner = Ownership.LoadOwner(dataDir, name); }
            catch (IOException e)
            {
                topic.LoadError ??= e.Message;
                Log($"ERROR topic={name}: {e.Message}; publishes to this topic are refused until the file is repaired");
            }
            if (topic.LoadError == null) ReplayJournal(topic);
            lock (TopicsLock) Topics[name] = topic;
        }
    }

    // Topic names become directory names, so only letters, digits, '-' and '_' are allowed
    // (the same rule as in the Go brokers): no path separators, no dots, nothing that a
    // file system treats in a special way.
    static bool ValidTopic(string name) =>
        name.Length is >= 1 and <= 64 &&
        name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_' || c == '-');

    static Topic GetOrCreate(string name)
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
        CredLine ti = Publishers.Lookup(tokensFile, token, out bool tokensReadable, Log);
        if (!tokensReadable) throw Refuse(StatusCode.Unauthenticated, "tokens file unreadable", topicName, peer);
        if (ti == null) throw Refuse(StatusCode.Unauthenticated, "unknown token", topicName, peer);
        Access access = AccessTo(ti, topicName);
        if (access == Access.Denied) throw Refuse(StatusCode.PermissionDenied, "topic not allowed", topicName, peer);
        if (!ValidTopic(topicName)) throw Refuse(StatusCode.InvalidArgument, "invalid topic name", topicName, peer);
        if (string.IsNullOrWhiteSpace(request.Body)) throw Refuse(StatusCode.InvalidArgument, "message without a body", topicName, peer);

        if (access == Access.Create)
        {
            // the publisher may create topics and this name is free: it becomes the owner
            CreateResult created = CreateTopic(topicName, ti.Name);
            if (created == CreateResult.Taken) throw Refuse(StatusCode.PermissionDenied, "topic not allowed", topicName, peer);
            if (created == CreateResult.Failed) throw Refuse(StatusCode.Internal, "could not create the topic", topicName, peer);
            if (created == CreateResult.Created) Log($"Topic created topic={topicName} owner={ti.Name} from {peer}");
        }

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
            msg = new MessageRec { Id = topic.NextId, Topic = topicName, Sender = ti.Name, Body = request.Body, Time = DateTime.UtcNow };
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
        Log($"Publish id={msg.Id} topic={topicName} publisher={msg.Sender} from {peer}: ok");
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
        if (request.HasAfterId && request.AfterId < 0)
        {
            Log($"Subscribe rejected: negative after_id {request.AfterId} from {peer}");
            throw new RpcException(new Status(StatusCode.InvalidArgument, "after_id must not be negative"));
        }
        string name = request.Client ?? "";
        if (name.Length > 64) name = name.Substring(0, 64);
        // Optional extension: with a subscriber token in the metadata the broker knows the
        // subscriber's position, so after_id is not needed. A token that is not valid is refused.
        string account = AccountOf(context, request.Topic, peer, "Subscribe");
        var topic = GetOrCreate(request.Topic);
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
        var me = new Sub { Client = peer };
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
        try
        {
            // send the headers now, so the subscriber knows the stream is open before the first message
            // last-id is the newest id of the topic when the subscription started.
            var headers = new Metadata { { "last-id", head.ToString(System.Globalization.CultureInfo.InvariantCulture) } };
            if (account != null)
            {
                // where the account continues: the messages after this id come first
                headers.Add("account", account);
                headers.Add("resume-after", afterId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            await context.WriteResponseHeadersAsync(headers);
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

    // The account of the subscriber token in the "authorization" metadata, or null when the call
    // has none (a plain subscriber). A token that is not good is an error: Unauthenticated for
    // an unknown token, PermissionDenied for a topic the account may not read.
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

    static string AccountOf(ServerCallContext context, string topic, string peer, string what)
    {
        string header = context.RequestHeaders.GetValue("authorization");
        if (string.IsNullOrWhiteSpace(header)) return null;
        string tok = Accounts.BearerToken(header);
        CredLine info = tok == null ? null : Accounts.Lookup(subsFile, tok, out _, Log);
        if (info == null)
        {
            Log($"{what} rejected topic={topic} from {peer}: Unauthenticated (subscriber token malformed, unknown or unusable)");
            throw new RpcException(new Status(StatusCode.Unauthenticated, "login refused: unknown account token"));
        }
        if (info.Topics != null && !info.Topics.Contains(topic))
        {
            Log($"{what} rejected topic={topic} from {peer}: PermissionDenied (account {info.Name} may not read it)");
            throw new RpcException(new Status(StatusCode.PermissionDenied, "topic not allowed"));
        }
        return info.Name;
    }

    // Ack: the account has received every message of the topic up to id, so the broker stores id
    // as its position. The position never moves back.
    public override Task<AckReply> Ack(AckRequest request, ServerCallContext context)
    {
        string peer = context.Peer;
        string account = AccountOf(context, request.Topic, peer, "Ack");
        if (account == null)
        {
            Log($"Ack rejected topic={request.Topic} from {peer}: Unauthenticated (missing token)");
            throw new RpcException(new Status(StatusCode.Unauthenticated, "missing token"));
        }
        if (!ValidTopic(request.Topic) || request.Id < 0)
        {
            Log($"Ack rejected topic={request.Topic} id={request.Id} account={account} from {peer}: invalid");
            throw new RpcException(new Status(StatusCode.InvalidArgument, "invalid topic or id"));
        }
        long newest = 0;
        Topic t;
        lock (TopicsLock) Topics.TryGetValue(request.Topic, out t);
        if (t != null) lock (t.Lock) newest = t.NextId - 1;
        if (request.Id > newest)
        {
            Log($"Ack rejected: id={request.Id}, but topic={request.Topic} only has ids up to {newest} (account={account} from {peer})");
            throw new RpcException(new Status(StatusCode.InvalidArgument, "id is higher than the newest message"));
        }
        try { Positions.Set(dataDir, account, request.Topic, request.Id, true); }
        catch (IOException e)
        {
            Log($"Ack failed topic={request.Topic} account={account}: {e.Message}");
            throw new RpcException(new Status(StatusCode.Internal, "could not store the position"));
        }
        Log($"Ack id={request.Id} topic={request.Topic} account={account} from {peer}: ok");
        return Task.FromResult(new AckReply());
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

    static Broker.Message ToProto(MessageRec msg) =>
        new Broker.Message { Id = msg.Id, Topic = msg.Topic, Sender = msg.Sender, Body = msg.Body, Time = Google.Protobuf.WellKnownTypes.Timestamp.FromDateTime(msg.Time.ToUniversalTime()) };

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
                List<Sub> subs;
                lock (topic.Lock) subs = new List<Sub>(topic.Subscribers);
                var m = ToProto(msg);
                foreach (var sub in subs) if (msg.Id > sub.Skip) sub.Queue.Writer.TryWrite(m);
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
            byte[] data = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(topic.Messages, FileJson));
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                fs.Write(data, 0, data.Length);
                fs.Flush(true); // on disk before it replaces the old file
            }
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

    // What the token may do with the topic (Ownership in Accounts.cs). The owner is read from memory;
    // a topic exists when it has an owner or a folder.
    static Access AccessTo(CredLine token, string topicName)
    {
        string owner = "";
        lock (TopicsLock)
            if (Topics.TryGetValue(topicName, out var t)) owner = t.Owner;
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
            string owner = "";
            lock (TopicsLock)
                if (Topics.TryGetValue(topicName, out var known)) owner = known.Owner;
            if (owner != "" || Ownership.FolderExists(dataDir, topicName))
                return owner == publisher ? CreateResult.SameOwner : CreateResult.Taken;
            try { Ownership.Create(dataDir, topicName, publisher); }
            catch (TopicTakenException) { return CreateResult.Taken; }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Log($"Cannot create topic {topicName}: {e.Message}");
                return CreateResult.Failed;
            }
            Topic t = GetOrCreate(topicName);
            lock (TopicsLock) t.Owner = publisher;
            return CreateResult.Created;
        }
    }
}
