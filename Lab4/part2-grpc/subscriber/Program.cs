using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Grpc.Net.Client;
using Broker;

class Program
{
    static readonly object outLock = new();
    const string Usage = "Usage: Subscriber <brokerUrl> <topic>[,<topic>...|*] [name] [token]\n" +
        "  \"*\" follows every topic of the broker, including the topics created later (it checks the\n" +
        "  topic list every two seconds). With an account token it is the usual \"every topic\" login.\n" +
        "  With a name, the subscriber remembers the last message it saw on each topic\n" +
        "  (file subscriber-<name>.state) and, when started again with the same name,\n" +
        "  also receives the messages published while it was away.\n" +
        "  With a subscriber token (an account made by \"Broker admin subscribers add\"), the broker\n" +
        "  keeps the position instead, so no file is needed. The name may then be - (none).";

    // Writes one line at a time, so the streams of several topics do not mix their output.
    static void Say(string line)
    {
        lock (outLock) Console.WriteLine(line);
    }

    static void Main(string[] args)
    {
        if (args.Length < 2) { Console.WriteLine(Usage); return; }
        string broker = args[0];
        // one topic, or several separated by commas, for example grades,news
        string[] topics = args[1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (topics.Length == 0) { Console.WriteLine(Usage); return; }
        // An optional third argument names the subscriber and turns on the resume file. An
        // optional fourth argument is a subscriber token: then the broker keeps the position
        // and the file is not used.
        string name = null;
        string token = null;
        ResumeState state = null;
        if (args.Length >= 3 && args[2] != "-")
        {
            name = args[2];
            if (!ResumeState.ValidName.IsMatch(name))
            {
                Console.WriteLine("The name may use letters, digits, '-' and '_' (1 to 32 characters).");
                return;
            }
        }
        if (args.Length >= 4) token = args[3];
        if (name != null && token == null)
        {
            try { state = new ResumeState(name, broker); }
            catch (Exception e) { Console.WriteLine("Cannot read the state file: " + e.Message); return; }
            if (state.Note != "") Console.WriteLine(state.Note);
        }
        using var channel = GrpcChannel.ForAddress(broker);
        var client = new Broker.Broker.BrokerClient(channel);
        // one stream per topic, all on the same channel, in parallel; the program ends when every stream has ended
        if (topics.Length == 1 && topics[0] == "*")
        {
            FollowAll(client, broker, state, name, token); // runs until Ctrl+C
            return;
        }
        var tasks = topics.Select(topic => Task.Run(() => Follow(client, broker, topic, state, name, token))).ToArray();
        Task.WaitAll(tasks);
    }

    // Follows every topic of the broker. The topic list is read every two seconds, and a follower starts
    // for each topic not yet followed, so a topic created later is followed too. A stream that ends is
    // started again at the next look (with an account token: it logs in again and receives what it missed).
    // A topic the account may not read (PermissionDenied) is not tried again.
    static void FollowAll(Broker.Broker.BrokerClient client, string broker, ResumeState state, string name, string token)
    {
        Say($"Following every topic (*) of {broker}: new topics are picked up every 2 seconds. Stop with Ctrl+C.");
        var running = new System.Collections.Generic.Dictionary<string, bool>();
        while (true)
        {
            try
            {
                var reply = client.ListTopics(new ListTopicsRequest(), deadline: DateTime.UtcNow.AddSeconds(10));
                foreach (var info in reply.Topics)
                {
                    string topic = info.Name;
                    lock (running)
                    {
                        if (running.TryGetValue(topic, out bool busy) && busy) continue;
                        running[topic] = true;
                    }
                    Task.Run(() =>
                    {
                        bool refused = Follow(client, broker, topic, state, name, token);
                        lock (running) running[topic] = refused;
                    });
                }
            }
            catch (Exception e)
            {
                Say($"cannot read the topic list of {broker} ({e.GetBaseException().Message}); trying again");
            }
            Thread.Sleep(2000);
        }
    }

    // Ends the program with a message: the broker does not know the account token.
    static void LoginRefused()
    {
        Say("Login refused: the broker does not know this account token (Unauthenticated).");
        Say("Check the token in subscribers.txt, or make the account with: broker admin subscribers add <name> <topics|*>");
        Environment.Exit(1);
    }

    // Prints the messages of one topic until its stream ends. With a state, it asks for
    // the messages after the last one it saw, and records each message after printing it.
    // A crash between the two repeats one message and never loses one.
    // It returns true when the broker refused the topic for this account (PermissionDenied), so it is not
    // tried again.
    static bool Follow(Broker.Broker.BrokerClient client, string broker, string topic, ResumeState state, string name, string token)
    {
        var req = new SubscribeRequest { Topic = topic };
        long after = 0;
        bool resuming = false;
        if (name != null) req.Client = name;
        if (state != null)
        {
            resuming = state.TryGet(topic, out after);
            if (resuming) req.AfterId = after;
        }
        var md = new Grpc.Core.Metadata();
        if (token != null) md.Add("authorization", $"Bearer {token}");
        Say($"Subscribing to {broker} topic={topic}");
        try
        {
            using var call = client.Subscribe(req, md);
            if (token != null)
            {
                // the broker keeps the position of the account
                var headers = call.ResponseHeadersAsync.Result;
                long.TryParse(headers.GetValue("last-id"), out long head);
                long.TryParse(headers.GetValue("resume-after"), out long from);
                string account = headers.GetValue("account");
                // a refused stream sends no account header: its refusal is reported by the first receive
                if (!string.IsNullOrEmpty(account))
                    Say($"Account \"{account}\" on topic={topic}: resuming after id {from}, {Math.Max(head - from, 0)} missed message(s) first");
            }
            if (state != null)
            {
                // the broker sends its headers as soon as the subscription is made
                var headers = call.ResponseHeadersAsync.Result;
                long head = 0;
                string v = headers.GetValue("last-id");
                if (v != null) long.TryParse(v, out head);
                if (!resuming)
                {
                    // first start with this name: remember where the topic is now
                    state.Set(topic, head);
                    Say($"First start of \"{name}\" on topic={topic}: following from id {head}");
                }
                else if (head < after)
                    Say($"Resuming topic={topic}: the broker's newest id {head} is below the saved id {after}, so its data was reset; receiving everything it has");
                else
                    Say($"Resuming topic={topic} after id {after}: {head - after} missed message(s) first");
            }
            while (call.ResponseStream.MoveNext(CancellationToken.None).Result)
            {
                var m = call.ResponseStream.Current;
                Say($"[{m.Topic}] {m.Sender}: {m.Body}");
                if (state != null)
                {
                    try { state.Set(topic, m.Id); }
                    catch (Exception e) { Say($"warning (topic={topic}): cannot save the state file: {e.Message}"); }
                }
                if (token != null)
                {
                    // tell the broker the message arrived; a crash before this repeats one message
                    try { client.Ack(new AckRequest { Topic = topic, Id = m.Id }, md, deadline: DateTime.UtcNow.AddSeconds(10)); }
                    catch (Exception e) { Say($"warning (topic={topic}): cannot acknowledge id {m.Id}: {e.GetBaseException().Message}"); }
                }
            }
            Say($"Stream ended: topic={topic}");
            return false;
        }
        catch (Exception e)
        {
            var rpc = e.GetBaseException() as Grpc.Core.RpcException;
            if (token != null && rpc != null && rpc.StatusCode == Grpc.Core.StatusCode.Unauthenticated) LoginRefused();
            if (token != null && rpc != null && rpc.StatusCode == Grpc.Core.StatusCode.PermissionDenied)
            {
                Say($"This account may not read topic={topic} (PermissionDenied): ask the admin to grant the topic");
                return true;
            }
            // for example, the broker is not running: show the reason instead of a stack trace
            Say($"Stream error (topic={topic}): {e.GetBaseException().Message}");
            return false;
        }
    }
}
