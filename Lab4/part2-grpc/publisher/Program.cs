using System;
using System.Text.RegularExpressions;
using System.Threading;
using Grpc.Net.Client;
using Grpc.Core;
using Broker;

class Program
{
    const string Help =
        "Commands (they are not sent as messages):\n" +
        "  /login <token>   use another token\n" +
        "  /topic <name>    publish to another topic (legacy, same as /use)\n" +
        "  /use <topic>     set default topic for plain text lines\n" +
        "  /enter <topic>   enter a topic (subscribe to publish)\n" +
        "  /leave <topic>   leave a topic\n" +
        "  /topics          - list entered topics\n" +
        "  /quit            leave\n" +
        "Start a line with // to send a message that begins with /.";

    static void Main(string[] args)
    {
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
            if (args.Length < 2) { Console.WriteLine("Usage: Publisher <brokerUrl> <sender> -interactive"); return; }
            RunInteractive(args);
            return;
        }

        if (args.Length < 3) { Console.WriteLine("Usage: Publisher <brokerUrl> <topic> <sender> [token] [-interactive]\n       Publisher <brokerUrl> <sender> -interactive"); return; }
        string broker = args[0];
        string topic = args[1];
        string sender = args[2];
        string? token = args.Length >= 4 ? args[3] : null;

        using var channel = GrpcChannel.ForAddress(broker);
        var client = new Broker.Broker.BrokerClient(channel);
        Console.WriteLine($"Publishing to {broker} topic={topic} as {sender}. Type lines (/help for commands):");
        var md = new Grpc.Core.Metadata();
        if (token != null) md.Add("authorization", $"Bearer {token}");
        var topicNameRegex = new Regex("^[A-Za-z0-9_-]{1,64}$");
        while (true)
        {
            string? line = Console.ReadLine();
            if (line == null) break;
            if (line.Trim().Length == 0) continue;
            // a line that starts with "/" is a command and is never sent; "//" sends one "/"
            string typed = line.Trim();
            if (typed.StartsWith("//")) line = typed.Substring(1);
            else if (typed.StartsWith("/"))
            {
                var word = typed.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                if (word[0] == "/quit") break;
                if (word[0] == "/login" && word.Length == 2)
                {
                    token = word[1];
                    md = new Grpc.Core.Metadata { { "authorization", $"Bearer {token}" } };
                    Console.WriteLine("Token changed. The next message uses it.");
                }
                else if ((word[0] == "/topic" || word[0] == "/use") && word.Length == 2 && topicNameRegex.IsMatch(word[1]))
                {
                    topic = word[1];
                    Console.WriteLine($"Now publishing to topic={topic}.");
                }
                else Console.WriteLine(Help);
                continue;
            }
            try
            {
                var reply = client.Publish(new PublishRequest { Topic = topic, Sender = sender, Body = line }, md);
                Console.WriteLine($"Published id={reply.Id}");
            }
            catch (Grpc.Core.RpcException e)
            {
                Console.WriteLine($"RPC error: {e.Status.StatusCode} {e.Status.Detail}");
                if (e.StatusCode == Grpc.Core.StatusCode.Unauthenticated) Console.WriteLine("The broker does not know this token. Type /login <token>, then send the message again.");
                if (e.StatusCode == Grpc.Core.StatusCode.PermissionDenied) Console.WriteLine($"This token may not publish to topic {topic}. Type /topic <name> or /login <token>, then send again.");
            }
            catch (Exception e) { Console.WriteLine($"error: {e.Message}"); }
        }
    }

    static void RunInteractive(string[] args)
    {
        if (args.Length < 2) { Console.WriteLine("Usage: Publisher <brokerUrl> <sender> -interactive"); return; }
        string broker = args[0];
        string sender = args[1];

        Console.WriteLine("1) Log in");
        Console.WriteLine("2) Create account");
        Console.Write("Choose: ");
        string choice = Console.ReadLine()?.Trim();

        string token = null;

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
            if (loginReply.CanCreate) Console.WriteLine("Can create topics: yes");
        }
        else if (choice == "2")
        {
            Console.Write("Name: ");
            string accName = Console.ReadLine()?.Trim();
            Console.Write("Password: ");
            string password = Console.ReadLine()?.Trim();
            Console.Write("Topics (comma-separated, * for create any): ");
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
                IsPublisher = true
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

        Console.WriteLine("\nInteractive publisher started. Commands:");
        Console.WriteLine("  /enter <topic>   - enter topic (subscribe to publish)");
        Console.WriteLine("  /leave <topic>   - leave topic");
        Console.WriteLine("  /use <topic>     - set default topic for plain text lines");
        Console.WriteLine("  /topics          - list entered topics");
        Console.WriteLine("  /login <token>   - change token");
        Console.WriteLine("  /quit            - exit");
        Console.WriteLine("  plain text       - publish to current /use topic");
        Console.WriteLine();

        RunInteractiveLoop(client, sender, token);
    }

    static void RunInteractiveLoop(Broker.Broker.BrokerClient client, string sender, string token)
    {
        var md = new Metadata();
        if (token != null) md.Add("authorization", $"Bearer {token}");

        string currentTopic = null;
        var enteredTopics = new System.Collections.Generic.HashSet<string>();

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
                    case "/enter":
                        if (string.IsNullOrEmpty(arg))
                        {
                            Console.WriteLine("Usage: /enter <topic>");
                            break;
                        }
                        var enterReply = client.EnterTopic(new EnterTopicRequest { Topic = arg }, md);
                        Console.WriteLine($"Enter: {enterReply.Status} (topic={enterReply.Topic})");
                        if (enterReply.Status == "entered" || enterReply.Status == "already entered")
                            enteredTopics.Add(arg);
                        break;

                    case "/leave":
                        if (string.IsNullOrEmpty(arg))
                        {
                            Console.WriteLine("Usage: /leave <topic>");
                            break;
                        }
                        var leaveReply = client.LeaveTopic(new LeaveTopicRequest { Topic = arg }, md);
                        Console.WriteLine($"Leave: {leaveReply.Status} (topic={leaveReply.Topic})");
                        enteredTopics.Remove(arg);
                        if (currentTopic == arg)
                            currentTopic = null;
                        break;

                    case "/use":
                        if (string.IsNullOrEmpty(arg))
                        {
                            Console.WriteLine("Usage: /use <topic>");
                            break;
                        }
                        if (!Regex.IsMatch(arg, "^[A-Za-z0-9_-]{1,64}$"))
                        {
                            Console.WriteLine("Invalid topic name. Use letters, digits, '-' and '_' (1-64 chars).");
                            break;
                        }
                        currentTopic = arg;
                        Console.WriteLine($"Now publishing to topic={currentTopic}.");
                        break;

                    case "/topics":
                        Console.WriteLine("Entered topics:");
                        foreach (var t in enteredTopics.OrderBy(x => x))
                            Console.WriteLine($"  {t}");
                        if (currentTopic != null && !enteredTopics.Contains(currentTopic))
                            Console.WriteLine($"  {currentTopic} (current, not entered)");
                        break;

                    case "/login":
                        if (string.IsNullOrEmpty(arg))
                        {
                            Console.WriteLine("Usage: /login <token>");
                            break;
                        }
                        token = arg;
                        md = new Metadata { { "authorization", $"Bearer {token}" } };
                        Console.WriteLine("Token changed. The next message uses it.");
                        break;

                    case "/quit":
                        return;

                    default:
                        Console.WriteLine(Help);
                        break;
                }
            }
            else
            {
                // Plain text message - publish to current topic
                if (currentTopic == null)
                {
                    Console.WriteLine("No topic selected. Use /use <topic> or /enter <topic> first.");
                    continue;
                }
                try
                {
                    var reply = client.Publish(new PublishRequest { Topic = currentTopic, Sender = sender, Body = line }, md,
                        deadline: DateTime.UtcNow.AddSeconds(15));
                    Console.WriteLine($"Published id={reply.Id}");
                }
                catch (Grpc.Core.RpcException e)
                {
                    Console.WriteLine($"RPC error: {e.Status.StatusCode} {e.Status.Detail}");
                    if (e.StatusCode == Grpc.Core.StatusCode.Unauthenticated) Console.WriteLine("The broker does not know this token. Type /login <token>, then send the message again.");
                    if (e.StatusCode == Grpc.Core.StatusCode.PermissionDenied) Console.WriteLine($"This token may not publish to topic {currentTopic}. Type /enter <topic> or /login <token>, then send again.");
                }
                catch (Exception e) { Console.WriteLine($"error: {e.Message}"); }
            }
        }
    }
}