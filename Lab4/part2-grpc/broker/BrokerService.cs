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

public partial class BrokerService : Broker.Broker.BrokerBase
{
    // the data folder: the BROKER_DATA environment variable (set from -data), otherwise broker-data
    static string dataDir = Environment.GetEnvironmentVariable("BROKER_DATA") ?? "broker-data";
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
    // The files that earlier versions kept per topic. They are read once, to import their messages into lab4.db (Db.cs).
    const string JournalName = "messages.journal";
    // How often the messages that the other broker wrote to lab4.db are looked for (SyncLoop).
    static readonly TimeSpan SyncInterval = TimeSpan.FromMilliseconds(200);
    // Held while messages are read from lab4.db into memory: each message is queued once, in order.
    static readonly object SyncGate = new();
    static long syncedSeq; // guarded by SyncGate: the newest message seq that is in memory

    static BrokerService()
    {
        Directory.CreateDirectory(dataDir);
        // lab4.db (Db.cs, Users.cs): a database or an accounts.json that cannot be read stops the broker here
        if (Users.Init(dataDir)) Log("accounts.json imported into lab4.db");
        LoadTopics();
        _ = Task.Run(DeliveryLoop);
        _ = Task.Run(SyncLoop);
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
        public int Journaled; // lines of the old journal read at start (ReplayJournal)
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

    // Loads the topics when the broker starts. Each folder of the data folder is a topic; its messages come from
    // lab4.db. A topic that has no messages in the database yet gets the messages of its folder from before the
    // database (messages.json and the journal) once.
    static void LoadTopics()
    {
        foreach (var dir in Directory.GetDirectories(dataDir))
        {
            string name = Path.GetFileName(dir);
            if (!ValidTopic(name)) continue;
            var topic = new Topic { Name = name };
            if (!Db.HasMessages(name)) ImportLegacy(topic);
            lock (TopicsLock) Topics[name] = topic;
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
                var msgs = JsonSerializer.Deserialize<List<MessageRec>>(File.ReadAllText(file), FileJson);
                if (msgs != null) { old.Messages = msgs; old.NextId = msgs.Select(m => m.Id).DefaultIfEmpty(0).Max() + 1; }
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
            if (ValidTopic(name)) GetOrCreate(name);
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
                    var msg = new MessageRec { Id = row.Id, Topic = row.Topic, Sender = row.Sender, Body = row.Body, Time = row.Time };
                    Topic topic = GetOrCreate(msg.Topic);
                    lock (topic.Lock)
                    {
                        topic.Messages.Add(msg);
                        if (msg.Id >= topic.NextId) topic.NextId = msg.Id + 1;
                    }
                    // unbounded channel: TryWrite always succeeds
                    if (deliver) DeliveryQueue.Writer.TryWrite(new DeliveryItem { Msg = msg });
                    syncedSeq = row.Seq;
                }
            }
        }
    }

    // Looks for the messages of the other broker every SyncInterval, for the life of the broker.
    static async Task SyncLoop()
    {
        string lastError = null;
        while (true)
        {
            await Task.Delay(SyncInterval);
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

    // Stores a message of a topic in lab4.db with the next id of the topic. The sync then puts it in memory and
    // queues it for the subscribers of this broker (the other broker's subscribers get it from the database).
    // Null, with the reason in error, when the message could not be stored.
    static MessageRec StoreMessage(string topicName, string sender, string body, out string error)
    {
        error = null;
        Topic topic = GetOrCreate(topicName);
        if (topic.LoadError != null)
        {
            error = "topic unavailable: stored messages cannot be read";
            return null;
        }
        Db.Row row = Db.Insert(topicName, sender, body, DateTime.UtcNow);
        if (row == null)
        {
            error = "could not save the message";
            return null;
        }
        // The message is stored, so it is accepted even when this sync fails: the sync loop delivers it.
        try { SyncMessages(); }
        catch (Exception e) { Log($"Sync error: {e.Message}; the message is stored and the sync loop delivers it"); }
        return new MessageRec { Id = row.Id, Topic = topicName, Sender = sender, Body = body, Time = row.Time };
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

        MessageRec msg = StoreMessage(topicName, ti.Name, request.Body, out string storeError);
        if (msg == null)
        {
            Log($"Publish refused topic={topicName} from {peer}: {storeError}");
            throw new RpcException(new Status(StatusCode.Internal, storeError));
        }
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
        SyncMessages();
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
        SyncMessages();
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
        SyncMessages();
        AddTopicsFromFolders();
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
            GetOrCreate(topicName);
            return CreateResult.Created;
        }
    }
}
