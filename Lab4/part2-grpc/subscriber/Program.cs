using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Grpc.Core;
using Grpc.Net.Client;
using Broker;

class Program
{
    static readonly object outLock = new();
<<<<<<< Updated upstream
=======
    const string Usage = "Usage: Subscriber <brokerUrl> <topic>[,<topic>...|*] [name] [token] [-interactive]\n" +
        "  \"*\" follows every topic of the broker, including the topics created later (it checks the\n" +
        "  topic list every two seconds). With an account token it is the usual \"every topic\" login.\n" +
        "  With a name, the subscriber remembers the last message it saw on each topic\n" +
        "  (file subscriber-<name>.state) and, when started again with the same name,\n" +
        "  also receives the messages published while it was away.\n" +
        "  With a subscriber token (an account made by \"Broker admin subscribers add\"), the broker\n" +
        "  keeps the position instead, so no file is needed. The name may then be - (none).\n" +
        "  With -interactive: starts in interactive mode with login/register prompts.";
>>>>>>> Stashed changes

    // Writes one line at a time, so the streams of several topics do not mix their output.
    static void Say(string line)
    {
        lock (outLock) Console.WriteLine(line);
    }

    static void Main(string[] args)
    {
<<<<<<< Updated upstream
        if (args.Length < 2) { Console.WriteLine("Usage: Subscriber <brokerUrl> <topic>[,<topic>...]"); return; }
=======
        bool interactive = false;
        var filteredArgs = new List<string>();
        foreach (var arg in args)
        {
            if (arg == "-interactive") interactive = true;
            else filteredArgs.Add(arg);
        }
        args = filteredArgs.ToArray();

        if (interactive)
        {
            if (args.Length < 1) { Console.WriteLine("Usage: Subscriber <brokerUrl> -interactive"); return; }
            RunInteractive(args);
            return;
        }

        if (args.Length < 2) { Console.WriteLine(Usage); return; }
>>>>>>> Stashed changes
        string broker = args[0];
        string[] topics = args[1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
<<<<<<< Updated upstream
        if (topics.Length == 0) { Console.WriteLine("Usage: Subscriber <brokerUrl> <topic>[,<topic>...]"); return; }
        using var channel = GrpcChannel.ForAddress(broker);
        var client = new Broker.Broker.BrokerClient(channel);
        // one stream per topic, all on the same channel, in parallel; the program ends when every stream has ended
        var tasks = topics.Select(topic => Task.Run(() => Follow(client, broker, topic))).ToArray();
        Task.WaitAll(tasks);
    }

    // prints the messages of one topic until its stream ends
    static void Follow(Broker.Broker.BrokerClient client, string broker, string topic)
    {
=======
        if (topics.Length == 0) { Console.WriteLine(Usage); return; }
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
        if (topics.Length == 1 && topics[0] == "*")
        {
            FollowAll(client, broker, state, name, token);
            return;
        }
        var tasks = topics.Select(topic => Task.Run(() => Follow(client, broker, topic, state, name, token))).ToArray();
        Task.WaitAll(tasks);
    }

    static void RunInteractive(string[] args)
    {
        if (args.Length < 1) { Console.WriteLine("Usage: Subscriber <brokerUrl> -interactive"); return; }
        string broker = args[0];

        Console.WriteLine("1) Log in");
        Console.WriteLine("2) Create account");
        Console.Write("Choose: ");
        string choice = Console.ReadLine()?.Trim();

        string token = null;
        string name = null;
        ResumeState state = null;

        using var channel = GrpcChannel.ForAddress(broker);
        var client = new Broker.Broker.BrokerClient(channel);

        if (choice == "1")
        {
            Console.Write("Token: ");
            token = Console.ReadLine()?.Trim();
            if (string.IsNullOrEmpty(token))
            {
                Console.WriteLine("Token required.");
                return;
            }
            // Verify token with Login RPC
            var loginReply = client.Login(new LoginRequest { Token = token });
            Console.WriteLine($"Logged in as {loginReply.Type} ({loginReply.Identity})");
            Console.WriteLine($"Topics: {loginReply.Topics}");
        }
        else if (choice == "2")
        {
            Console.Write("Name: ");
            string accName = Console.ReadLine()?.Trim();
            Console.Write("Password: ");
            string password = Console.ReadLine()?.Trim();
            Console.Write("Topics (comma-separated, * for all): ");
            string topics = Console.ReadLine()?.Trim();

            if (string.IsNullOrEmpty(accName) || string.IsNullOrEmpty(password))
            {
                Console.WriteLine("Name and password required.");
                return;
            }

            var regReply = client.Register(new RegisterRequest
            {
                Password = password,
                Topics = topics,
                IsPublisher = false
            });
            token = regReply.Token;
            Console.WriteLine($"Account created. Token (save it): {token}");
            Console.WriteLine($"Identity: {regReply.Identity}");
        }
        else
        {
            Console.WriteLine("Invalid choice.");
            return;
        }

        // Ask for name for local state (optional)
        Console.Write("Subscriber name for local resume file (optional, - for none): ");
        name = Console.ReadLine()?.Trim();
        if (name == "-") name = null;
        if (name != null && name != "")
        {
            if (!ResumeState.ValidName.IsMatch(name))
            {
                Console.WriteLine("The name may use letters, digits, '-' and '_' (1 to 32 characters).");
                return;
            }
            try { state = new ResumeState(name, broker); }
            catch (Exception e) { Console.WriteLine("Cannot read the state file: " + e.Message); return; }
            if (state.Note != "") Console.WriteLine(state.Note);
        }

        Console.WriteLine("\nInteractive subscriber started. Commands:");
        Console.WriteLine("  /sub <topic>     - subscribe to topic");
        Console.WriteLine("  /unsub <topic>   - unsubscribe from topic");
        Console.WriteLine("  /topics          - list current subscriptions");
        Console.WriteLine("  /quit            - exit");
        Console.WriteLine();

        RunInteractiveLoop(client, broker, state, name, token);
    }

    static void RunInteractiveLoop(Broker.Broker.BrokerClient client, string broker, ResumeState state, string name, string token)
    {
        var md = new Metadata();
        if (token != null) md.Add("authorization", $"Bearer {token}");

        // Current subscription state
        string currentTopic = null;
        CancellationTokenSource streamCts = null;
        Task streamTask = null;

        while (true)
        {
            Console.Write("> ");
            string line = Console.ReadLine();
            if (line == null) break;
            line = line.Trim();
            if (line.Length == 0) continue;

            if (line.StartsWith("/"))
            {
                var parts = line.Split(new[] { ' ' }, 2, StringSplitOptions.RemoveEmptyEntries);
                string cmd = parts[0].ToLower();
                string arg = parts.Length > 1 ? parts[1].Trim() : "";

                switch (cmd)
                {
                    case "/sub":
                        if (string.IsNullOrEmpty(arg))
                        {
                            Console.WriteLine("Usage: /sub <topic>");
                            break;
                        }
                        // Cancel current stream if any
                        if (streamCts != null)
                        {
                            streamCts.Cancel();
                            try { streamTask?.Wait(1000); } catch { }
                            streamCts.Dispose();
                            streamCts = null;
                            streamTask = null;
                        }
                        currentTopic = arg;
                        // Get position from broker via Sub RPC
                        var subReply = client.Sub(new SubRequest { Topic = currentTopic }, md);
                        Console.WriteLine($"Subscribed: {subReply.Status} (topic={subReply.Topic})");
                        // Start new stream with after_id from broker position
                        streamCts = new CancellationTokenSource();
                        streamTask = Task.Run(() => FollowInteractive(client, broker, currentTopic, state, name, token, streamCts.Token));
                        break;

                    case "/unsub":
                        if (string.IsNullOrEmpty(arg))
                        {
                            Console.WriteLine("Usage: /unsub <topic>");
                            break;
                        }
                        var unsubReply = client.Unsub(new UnsubRequest { Topic = arg }, md);
                        Console.WriteLine($"Unsubscribed: {unsubReply.Status} (topic={unsubReply.Topic})");
                        // If we're currently streaming that topic, cancel it
                        if (currentTopic == arg && streamCts != null)
                        {
                            streamCts.Cancel();
                            try { streamTask?.Wait(1000); } catch { }
                            streamCts.Dispose();
                            streamCts = null;
                            streamTask = null;
                            currentTopic = null;
                        }
                        break;

                    case "/topics":
                        var listReply = client.ListSubscriptions(new ListSubscriptionsRequest(), md);
                        Console.WriteLine($"Subscriptions ({listReply.Identity}):");
                        foreach (var t in listReply.Topics)
                            Console.WriteLine($"  {t}");
                        break;

                    case "/quit":
                        if (streamCts != null)
                        {
                            streamCts.Cancel();
                            try { streamTask?.Wait(1000); } catch { }
                            streamCts.Dispose();
                        }
                        return;

                    default:
                        Console.WriteLine("Unknown command. Use /sub, /unsub, /topics, /quit");
                        break;
                }
            }
            else
            {
                Console.WriteLine("Not a command. Use /sub, /unsub, /topics, /quit");
            }
        }

        if (streamCts != null)
        {
            streamCts.Cancel();
            try { streamTask?.Wait(1000); } catch { }
            streamCts.Dispose();
        }
    }

    static void FollowInteractive(Broker.Broker.BrokerClient client, string broker, string topic, ResumeState state, string name, string token, CancellationToken ct)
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
        var md = new Metadata();
        if (token != null) md.Add("authorization", $"Bearer {token}");

        try
        {
            using var call = client.Subscribe(req, md, cancellationToken: ct);
            if (token != null)
            {
                var headers = call.ResponseHeadersAsync.Result;
                long.TryParse(headers.GetValue("last-id"), out long head);
                long.TryParse(headers.GetValue("resume-after"), out long from);
                string account = headers.GetValue("account");
                if (!string.IsNullOrEmpty(account))
                    Say($"Account \"{account}\" on topic={topic}: resuming after id {from}, {Math.Max(head - from, 0)} missed message(s) first");
            }
            if (state != null)
            {
                var headers = call.ResponseHeadersAsync.Result;
                long head = 0;
                string v = headers.GetValue("last-id");
                if (v != null) long.TryParse(v, out head);
                if (!resuming)
                {
                    state.Set(topic, head);
                    Say($"First start of \"{name}\" on topic={topic}: following from id {head}");
                }
                else if (head < after)
                    Say($"Resuming topic={topic}: the broker's newest id {head} is below the saved id {after}, so its data was reset; receiving everything it has");
                else
                    Say($"Resuming topic={topic} after id {after}: {head - after} missed message(s) first");
            }
            while (call.ResponseStream.MoveNext(ct).Result)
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
                    try { client.Ack(new AckRequest { Topic = topic, Id = m.Id }, md, deadline: DateTime.UtcNow.AddSeconds(10)); }
                    catch (Exception e) { Say($"warning (topic={topic}): cannot acknowledge id {m.Id}: {e.GetBaseException().Message}"); }
                }
            }
            Say($"Stream ended: topic={topic}");
        }
        catch (OperationCanceledException)
        {
            // Expected on cancel
        }
        catch (Exception e)
        {
            var rpc = e.GetBaseException() as RpcException;
            if (token != null && rpc != null && rpc.StatusCode == StatusCode.Unauthenticated)
            {
                Say("Login refused: the broker does not know this account token (Unauthenticated).");
                Say("Check the token in subscribers.txt, or make the account with: broker admin subscribers add <topics|*>");
                Environment.Exit(1);
            }
            if (token != null && rpc != null && rpc.StatusCode == StatusCode.PermissionDenied)
            {
                Say($"This account may not read topic={topic} (PermissionDenied): ask the admin to grant the topic");
                return;
            }
            Say($"Stream error (topic={topic}): {e.GetBaseException().Message}");
        }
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
        Say("Check the token in subscribers.txt, or make the account with: broker admin subscribers add <topics|*>");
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
>>>>>>> Stashed changes
        Say($"Subscribing to {broker} topic={topic}");
        try
        {
            using var call = client.Subscribe(new SubscribeRequest { Topic = topic });
            while (call.ResponseStream.MoveNext(CancellationToken.None).Result)
            {
                var m = call.ResponseStream.Current;
                Say($"[{m.Topic}] {m.Sender}: {m.Body}");
            }
            Say($"Stream ended: topic={topic}");
        }
        catch (Exception e)
        {
            // for example, the broker is not running: show the reason instead of a stack trace
            Say($"Stream error (topic={topic}): {e.GetBaseException().Message}");
        }
    }
}