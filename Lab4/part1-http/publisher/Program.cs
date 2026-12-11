using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;

class Program
{
    const string Help =
        "Commands (they are not sent as messages):\n" +
        "  /login <token>   use another token\n" +
        "  /topic <name>    publish to another topic\n" +
        "  /quit            leave\n" +
        "Start a line with // to send a message that begins with /.";

    const string InteractiveHelp = @"Commands:
  /enter <topic>   enter a topic (start publishing to it)
  /leave <topic>   leave a topic
  /use <topic>     set default topic for plain text lines
  /topic <topic>   publish to a topic (enters if needed)
  /topics          list entered topics
  /quit            exit
Plain text lines are published to the current /use topic.";

    static readonly Regex TopicName = new("^[A-Za-z0-9_-]{1,64}$");

    static void Main(string[] args)
    {
<<<<<<< Updated upstream
        if (args.Length < 3) { Console.WriteLine("Usage: Publisher <brokerUrl> <topic> <sender> [token]"); return; }
        string broker = args[0].TrimEnd('/');
        string topic = args[1];
        string sender = args[2];
        string? token = args.Length >= 4 ? args[3] : null;

        var http = new HttpClient();
        Console.WriteLine($"Publishing to {broker} topic={topic} as {sender}. Type lines:");
=======
        bool interactive = false;
        var filteredArgs = new List<string>();

        foreach (var arg in args)
        {
            if (arg == "-interactive")
                interactive = true;
            else
                filteredArgs.Add(arg);
        }

        if (interactive)
        {
            RunInteractive(filteredArgs.ToArray());
            return;
        }

        // Non-interactive mode (original behavior)
        if (filteredArgs.Count < 3) { Console.WriteLine("Usage: Publisher <brokerUrl> <topic> <sender> [token]"); return; }
        string broker = filteredArgs[0].TrimEnd('/');
        string topic = filteredArgs[1];
        string sender = filteredArgs[2];
        string token = filteredArgs.Count >= 4 ? filteredArgs[3] : null;

        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        Console.WriteLine($"Publishing to {broker} topic={topic} as {sender}. Type lines (/help for commands):");

>>>>>>> Stashed changes
        while (true)
        {
            string? line = Console.ReadLine();
            if (line == null) break;
            if (string.IsNullOrWhiteSpace(line)) continue;

            string typed = line.Trim();
            if (typed.StartsWith("//"))
            {
                line = typed.Substring(1);
            }
            else if (typed.StartsWith("/"))
            {
                var word = typed.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                if (word[0] == "/quit") break;
                if (word[0] == "/login" && word.Length == 2)
                {
                    token = word[1];
                    Console.WriteLine("Token changed. The next message uses it.");
                }
                else if (word[0] == "/topic" && word.Length == 2 && TopicName.IsMatch(word[1]))
                {
                    topic = word[1];
                    Console.WriteLine($"Now publishing to topic={topic}.");
                }
                else Console.WriteLine(Help);
                continue;
            }

            var payload = new { sender = sender, body = line };
            var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            if (token != null) http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            try
            {
                var resp = http.PostAsync($"{broker}/topics/{topic}/messages", content).Result;
                string respBody = resp.Content.ReadAsStringAsync().Result;
                Console.WriteLine($"{(int)resp.StatusCode} {resp.ReasonPhrase}: {respBody}");
                if ((int)resp.StatusCode == 401) Console.WriteLine("The broker does not know this token. Type /login <token>, then send the message again.");
                if ((int)resp.StatusCode == 403) Console.WriteLine($"This token may not publish to topic {topic}. Type /topic <name> or /login <token>, then send again.");
            }
            catch (Exception e) { Console.WriteLine($"error: {e.Message}"); }
            if (token != null) http.DefaultRequestHeaders.Authorization = null;
        }
    }

    // --- Interactive Mode ---

    static void RunInteractive(string[] args)
    {
        if (args.Length < 2)
        {
            Console.WriteLine("Usage: publisher -interactive <brokerUrl> <sender>");
            return;
        }
        string broker = args[0].TrimEnd('/');
        string sender = args[1];

        // Interactive startup flow
        Console.WriteLine("1) Log in");
        Console.WriteLine("2) Create account");
        Console.Write("Choice: ");
        string choice = Console.ReadLine()?.Trim() ?? "";

        AccountInfo acc;
        try
        {
            switch (choice)
            {
                case "1":
                    acc = InteractiveLogin(broker, false);
                    break;
                case "2":
                    acc = InteractiveRegister(broker, false);
                    break;
                default:
                    Console.WriteLine("Invalid choice");
                    return;
            }
        }
        catch (Exception e)
        {
            Console.WriteLine("Error: " + e.Message);
            return;
        }

        Console.WriteLine($"Logged in as {acc.Identity} (topics: {acc.Topics})");

        // Main interactive loop
        RunPublisherLoop(broker, sender, acc);
    }

    static AccountInfo InteractiveLogin(string broker, bool isSubscriber)
    {
        Console.Write("Token: ");
        string token = Console.ReadLine()?.Trim() ?? "";

        using var http = new HttpClient();
        var content = new StringContent($"{{\"token\":{JsonSerializer.Serialize(token)}}}", Encoding.UTF8, "application/json");
        var resp = http.PostAsync($"{broker}/accounts/login", content).Result;

        if (!resp.IsSuccessStatusCode)
        {
            string body = resp.Content.ReadAsStringAsync().Result;
            throw new Exception($"login failed: {body.Trim()}");
        }

        using var doc = JsonDocument.Parse(resp.Content.ReadAsStringAsync().Result);
        var root = doc.RootElement;
        string expectedType = isSubscriber ? "subscriber" : "publisher";
        if (root.GetProperty("type").GetString() != expectedType)
            throw new Exception($"token is for a {root.GetProperty("type").GetString()}, not a {expectedType}");

        return new AccountInfo
        {
            Identity = root.GetProperty("identity").GetString() ?? "",
            Topics = root.GetProperty("topics").GetString() ?? "",
            Token = token
        };
    }

    static AccountInfo InteractiveRegister(string broker, bool isSubscriber)
    {
        Console.Write("Name: ");
        string name = Console.ReadLine()?.Trim() ?? "";

        Console.Write("Password: ");
        string password = Console.ReadLine()?.Trim() ?? "";

        string endpoint = isSubscriber ? "/accounts/subscribers" : "/accounts/publishers";

        using var http = new HttpClient();
        var content = new StringContent($"{{\"password\":{JsonSerializer.Serialize(password)}}}", Encoding.UTF8, "application/json");
        var resp = http.PostAsync($"{broker}{endpoint}", content).Result;

        if (!resp.IsSuccessStatusCode)
        {
            string body = resp.Content.ReadAsStringAsync().Result;
            throw new Exception($"registration failed: {body.Trim()}");
        }

        using var doc = JsonDocument.Parse(resp.Content.ReadAsStringAsync().Result);
        var root = doc.RootElement;

        return new AccountInfo
        {
            Identity = root.GetProperty("identity").GetString() ?? "",
            Topics = "",
            Token = root.GetProperty("token").GetString() ?? ""
        };
    }

    static void RunPublisherLoop(string broker, string sender, AccountInfo acc)
    {
        var enteredTopics = new HashSet<string>();
        string currentTopic = "";

        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };

        Console.WriteLine(InteractiveHelp);
        Console.Write("> ");

        while (true)
        {
            string line = Console.ReadLine();
            if (line == null) break;
            line = line.Trim();
            if (line == "")
            {
                Console.Write("> ");
                continue;
            }

            if (line.StartsWith("/"))
            {
                var fields = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                string cmd = fields[0];

                switch (cmd)
                {
                    case "/topic":
                        if (fields.Length != 2)
                        {
                            Console.WriteLine("Usage: /topic <name>");
                            break;
                        }
                        string topic = fields[1];
                        if (!TopicName.IsMatch(topic))
                        {
                            Console.WriteLine("Invalid topic name");
                            break;
                        }
                        if (!enteredTopics.Contains(topic))
                        {
                            try { DoEnterTopic(broker, acc.Token, topic).Wait(); }
                            catch (Exception e) { Console.WriteLine("Error: " + e.GetBaseException().Message); break; }
                            enteredTopics.Add(topic);
                        }
                        currentTopic = topic;
                        Console.WriteLine("Now publishing to topic=" + topic + ".");
                        break;

                    case "/enter":
                        if (fields.Length != 2)
                        {
                            Console.WriteLine("Usage: /enter <topic>");
                            break;
                        }
                        string enterTopic = fields[1];
                        if (!TopicName.IsMatch(enterTopic))
                        {
                            Console.WriteLine("Invalid topic name");
                            break;
                        }
                        try { DoEnterTopic(broker, acc.Token, enterTopic).Wait(); }
                        catch (Exception e) { Console.WriteLine("Error: " + e.GetBaseException().Message); break; }
                        enteredTopics.Add(enterTopic);
                        if (currentTopic == "") currentTopic = enterTopic;
                        Console.WriteLine($"Entered topic {enterTopic}");
                        break;

                    case "/leave":
                        if (fields.Length != 2)
                        {
                            Console.WriteLine("Usage: /leave <topic>");
                            break;
                        }
                        string leaveTopic = fields[1];
                        try { DoLeaveTopic(broker, acc.Token, leaveTopic).Wait(); }
                        catch (Exception e) { Console.WriteLine("Error: " + e.GetBaseException().Message); break; }
                        enteredTopics.Remove(leaveTopic);
                        if (currentTopic == leaveTopic)
                        {
                            currentTopic = "";
                            foreach (var t in enteredTopics) { currentTopic = t; break; }
                        }
                        Console.WriteLine($"Left topic {leaveTopic}");
                        break;

                    case "/use":
                        if (fields.Length != 2)
                        {
                            Console.WriteLine("Usage: /use <topic>");
                            break;
                        }
                        string useTopic = fields[1];
                        if (!enteredTopics.Contains(useTopic))
                        {
                            Console.WriteLine($"Not entered in topic {useTopic}. Use /enter first.");
                            break;
                        }
                        currentTopic = useTopic;
                        Console.WriteLine($"Now using topic {useTopic}");
                        break;

                    case "/topics":
                        try { ListEnteredTopics(broker, acc.Token, currentTopic).Wait(); }
                        catch (Exception e) { Console.WriteLine("Error: " + e.GetBaseException().Message); }
                        break;

                    case "/quit":
                        Console.WriteLine("Goodbye!");
                        return;

                    default:
                        Console.WriteLine("Unknown command. Commands: /enter <topic>  /leave <topic>  /use <topic>  /topic <topic>  /topics  /quit");
                        break;
                }
            }
            else
            {
                // Plain text - publish to current topic
                if (currentTopic == "")
                {
                    Console.WriteLine("No topic selected. Use /enter <topic> then /use <topic>");
                    Console.Write("> ");
                    continue;
                }
                var payload = new { sender = sender, body = line };
                var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
                using var request = new HttpRequestMessage(HttpMethod.Post, $"{broker}/topics/{currentTopic}/messages")
                {
                    Content = content
                };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", acc.Token);
                try
                {
                    var resp = http.SendAsync(request).Result;
                    string respBody = resp.Content.ReadAsStringAsync().Result;
                    Console.WriteLine($"{resp.StatusCode}: {respBody.Trim()}");
                    if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                        Console.WriteLine("The broker does not know this token. Use /enter with a valid token.");
                    else if (resp.StatusCode == System.Net.HttpStatusCode.Forbidden)
                        Console.WriteLine($"This token may not publish to topic {currentTopic}. Use /enter <topic> or /login <token>, then send again.");
                }
                catch (Exception e) { Console.WriteLine($"error: {e.Message}"); }
            }
            Console.Write("> ");
        }
    }

    // --- HTTP API Calls ---

    static async Task DoEnterTopic(string broker, string token, string topic)
    {
        using var http = new HttpClient();
        var request = new HttpRequestMessage(HttpMethod.Post, $"{broker}/publishers/topics/{topic}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var resp = await http.SendAsync(request);
        if (resp.StatusCode != System.Net.HttpStatusCode.Created && resp.StatusCode != System.Net.HttpStatusCode.OK)
        {
            string body = await resp.Content.ReadAsStringAsync();
            throw new Exception($"{resp.StatusCode}: {body.Trim()}");
        }
    }

    static async Task DoLeaveTopic(string broker, string token, string topic)
    {
        using var http = new HttpClient();
        var request = new HttpRequestMessage(HttpMethod.Delete, $"{broker}/publishers/topics/{topic}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var resp = await http.SendAsync(request);
        if (resp.StatusCode != System.Net.HttpStatusCode.OK)
        {
            string body = await resp.Content.ReadAsStringAsync();
            throw new Exception($"{resp.StatusCode}: {body.Trim()}");
        }
    }

    static async Task ListEnteredTopics(string broker, string token, string currentTopic)
    {
        using var http = new HttpClient();
        var request = new HttpRequestMessage(HttpMethod.Get, $"{broker}/publishers/topics");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var resp = await http.SendAsync(request);
        if (!resp.IsSuccessStatusCode)
        {
            string body = await resp.Content.ReadAsStringAsync();
            Console.WriteLine("Error: " + body.Trim());
            return;
        }
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        if (root.TryGetProperty("topics", out var topics) && topics.ValueKind == JsonValueKind.Array)
        {
            Console.WriteLine("Entered topics:");
            foreach (var t in topics.EnumerateArray())
            {
                string topicName = t.GetString();
                string marker = topicName == currentTopic ? " (current)" : "";
                Console.WriteLine($"  {topicName}{marker}");
            }
        }
    }
}

class AccountInfo
{
    public string Identity { get; set; }
    public string Topics { get; set; }
    public string Token { get; set; }
}