using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

class Program
{
    static readonly object outLock = new();

    static void Say(string line)
    {
        lock (outLock) Console.WriteLine(line);
    }

    static void Main(string[] args)
    {
<<<<<<< Updated upstream
        if (args.Length < 2) { Console.WriteLine("Usage: Subscriber <brokerUrl> <topic>[,<topic>...]"); return; }
        string broker = args[0].TrimEnd('/');
        // one topic, or several separated by commas, for example grades,news
        string[] topics = args[1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (topics.Length == 0) { Console.WriteLine("Usage: Subscriber <brokerUrl> <topic>[,<topic>...]"); return; }
        var http = new HttpClient();
        http.Timeout = TimeSpan.FromHours(24);
        // one stream per topic, all in parallel; the program ends when every stream has ended
        var tasks = topics.Select(topic => Task.Run(() => Follow(http, broker, topic))).ToArray();
        Task.WaitAll(tasks);
    }

    // prints the messages of one topic until its stream ends
    static void Follow(HttpClient http, string broker, string topic)
    {
        Say($"Subscribing to {broker} topic={topic}");
        try
        {
            var resp = http.GetAsync($"{broker}/topics/{topic}/stream", HttpCompletionOption.ResponseHeadersRead).Result;
            if (!resp.IsSuccessStatusCode)
            {
                // for example, 400 for an invalid topic name, or 404 for a wrong address
                Say($"{(int)resp.StatusCode} {resp.ReasonPhrase} (topic={topic})");
                return;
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
        if (filteredArgs.Count < 2) { Console.WriteLine(Usage); return; }
        string broker = filteredArgs[0].TrimEnd('/');
        string[] topics = filteredArgs[1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (topics.Length == 0) { Console.WriteLine(Usage); return; }

        string name = null;
        string token = null;
        ResumeState state = null;
        if (filteredArgs.Count >= 3 && filteredArgs[2] != "-")
        {
            name = filteredArgs[2];
            if (!ResumeState.ValidName.IsMatch(name))
            {
                Console.WriteLine("The name may use letters, digits, '-' and '_' (1 to 32 characters).");
                return;
            }
        }
        if (filteredArgs.Count >= 4) token = filteredArgs[3];
        if (name != null && token == null)
        {
            try { state = new ResumeState(name, broker); }
            catch (Exception e) { Console.WriteLine("Cannot read the state file: " + e.Message); return; }
            if (state.Note != "") Console.WriteLine(state.Note);
        }

        var http = new HttpClient();
        http.Timeout = TimeSpan.FromHours(24);

        if (topics.Length == 1 && topics[0] == "*")
        {
            FollowAll(http, broker, state, name, token);
            return;
        }

        var tasks = topics.Select(topic => Task.Run(() => Follow(http, broker, topic, state, name, token))).ToArray();
        Task.WaitAll(tasks);
    }

    // --- Interactive Mode ---

    static void RunInteractive(string[] args)
    {
        if (args.Length < 1)
        {
            Console.WriteLine("Usage: subscriber -interactive <brokerUrl>");
            return;
        }
        string broker = args[0].TrimEnd('/');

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
                    acc = InteractiveLogin(broker, true);
                    break;
                case "2":
                    acc = InteractiveRegister(broker, true);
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
        RunSubscriberLoop(broker, acc);
    }

    static AccountInfo InteractiveLogin(string broker, bool isSubscriber)
    {
        Console.Write("Token: ");
        string token = Console.ReadLine()?.Trim() ?? "";

        using var http = new HttpClient();
        var content = new StringContent($"{{\"token\":{JsonSerializer.Serialize(token)}}}", System.Text.Encoding.UTF8, "application/json");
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
        var content = new StringContent($"{{\"password\":{JsonSerializer.Serialize(password)}}}", System.Text.Encoding.UTF8, "application/json");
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

    static void RunSubscriberLoop(string broker, AccountInfo acc)
    {
        var subscriptions = new Dictionary<string, SubscriptionState>();
        var subLock = new object();

        Console.WriteLine("Commands: /sub <topic>  /unsub <topic>  /topics  /quit");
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
                    case "/sub":
                        if (fields.Length != 2)
                        {
                            Console.WriteLine("Usage: /sub <topic>");
                            break;
                        }
                        string subTopic = fields[1];
                        try
                        {
                            DoSubscribe(broker, acc.Token, subTopic).Wait();
                        }
                        catch (Exception e)
                        {
                            Console.WriteLine("Error: " + e.GetBaseException().Message);
                            break;
                        }
                        lock (subLock)
                        {
                            if (!subscriptions.ContainsKey(subTopic))
                                subscriptions[subTopic] = new SubscriptionState(subTopic, acc.Token);
                            subscriptions[subTopic].RestartStream(broker, subLock);
                        }
                        Console.WriteLine($"Subscribed to {subTopic}");
                        break;

                    case "/unsub":
                        if (fields.Length != 2)
                        {
                            Console.WriteLine("Usage: /unsub <topic>");
                            break;
                        }
                        string unsubTopic = fields[1];
                        try
                        {
                            DoUnsubscribe(broker, acc.Token, unsubTopic).Wait();
                        }
                        catch (Exception e)
                        {
                            Console.WriteLine("Error: " + e.GetBaseException().Message);
                            break;
                        }
                        lock (subLock)
                        {
                            if (subscriptions.TryGetValue(unsubTopic, out var s))
                            {
                                s.Stop();
                                subscriptions.Remove(unsubTopic);
                            }
                        }
                        Console.WriteLine($"Unsubscribed from {unsubTopic}");
                        break;

                    case "/topics":
                        try
                        {
                            ListSubscriptions(broker, acc.Token).Wait();
                        }
                        catch (Exception e)
                        {
                            Console.WriteLine("Error: " + e.GetBaseException().Message);
                        }
                        break;

                    case "/quit":
                        lock (subLock)
                        {
                            foreach (var s in subscriptions.Values)
                                s.Stop();
                        }
                        Console.WriteLine("Goodbye!");
                        return;

                    default:
                        Console.WriteLine("Unknown command. Commands: /sub <topic>  /unsub <topic>  /topics  /quit");
                        break;
                }
            }
            else
            {
                Console.WriteLine("Unknown command. Commands: /sub <topic>  /unsub <topic>  /topics  /quit");
            }
            Console.Write("> ");
        }
    }

    // --- Subscription State Management ---

    class SubscriptionState
    {
        public string Topic { get; }
        public string Token { get; }
        public long LastID { get; set; }
        CancellationTokenSource cts;
        Task streamTask;

        public SubscriptionState(string topic, string token)
        {
            Topic = topic;
            Token = token;
            LastID = 0;
        }

        public void RestartStream(string broker, object subLock)
        {
            Stop();

            cts = new CancellationTokenSource();
            streamTask = Task.Run(() => FollowInteractive(broker, Topic, Token, cts.Token, this), cts.Token);
        }

        public void Stop()
        {
            if (cts != null)
            {
                cts.Cancel();
                try { streamTask?.Wait(cts.Token); } catch { }
                cts.Dispose();
                cts = null;
                streamTask = null;
            }
        }
    }

    static async Task FollowInteractive(string broker, string topic, string token, CancellationToken ct, SubscriptionState state)
    {
        string endpoint = $"{broker}/topics/{topic}/stream";
        var query = new List<string> { "client=interactive" };
        if (state.LastID > 0) query.Add("after=" + state.LastID);
        if (query.Count > 0) endpoint += "?" + string.Join("&", query);

        using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        HttpResponseMessage resp;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromHours(24) };
            resp = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (OperationCanceledException)
        {
            return; // intentional stop
        }
        catch (Exception e)
        {
            if (!ct.IsCancellationRequested)
                Say($"error (topic={topic}): {e.GetBaseException().Message}");
            return;
        }

        using (resp)
        {
            if (!resp.IsSuccessStatusCode)
            {
                if (!ct.IsCancellationRequested)
                {
                    string body = await resp.Content.ReadAsStringAsync();
                    Say($"{resp.StatusCode} (topic={topic}): {body.Trim()}");
                }
                return;
            }

            // Update LastID from headers
            if (resp.Headers.TryGetValues("X-Last-Id", out var hv))
            {
                if (long.TryParse(hv.FirstOrDefault(), out long head) && head > state.LastID)
                    state.LastID = head;
            }

            using var stream = await resp.Content.ReadAsStreamAsync();
            using var reader = new StreamReader(stream);

            string line;
            while ((line = await reader.ReadLineAsync()) != null)
            {
                if (ct.IsCancellationRequested) return;
                if (string.IsNullOrWhiteSpace(line)) continue;

                long id = -1;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var r = doc.RootElement;
                    id = r.GetProperty("id").GetInt64();
                    Say($"[{r.GetProperty("topic").GetString()}] {r.GetProperty("sender").GetString()}: {r.GetProperty("body").GetString()}");
                }
                catch { Say(line); }

                if (id >= 0 && id > state.LastID)
                    state.LastID = id;

                // Acknowledge
                if (id >= 0)
                {
                    try { await Ack(broker, topic, token, id); }
                    catch (Exception e) { Say($"warning (topic={topic}): cannot acknowledge id {id}: {e.GetBaseException().Message}"); }
                }
            }
            Say($"Stream ended: topic={topic}");
        }
    }

    // --- HTTP API Calls ---

    static async Task DoSubscribe(string broker, string token, string topic)
    {
        using var http = new HttpClient();
        var request = new HttpRequestMessage(HttpMethod.Put, $"{broker}/subscriptions/{topic}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var resp = await http.SendAsync(request);
        if (!resp.IsSuccessStatusCode && resp.StatusCode != System.Net.HttpStatusCode.OK)
        {
            string body = await resp.Content.ReadAsStringAsync();
            throw new Exception($"{resp.StatusCode}: {body.Trim()}");
        }
    }

    static async Task DoUnsubscribe(string broker, string token, string topic)
    {
        using var http = new HttpClient();
        var request = new HttpRequestMessage(HttpMethod.Delete, $"{broker}/subscriptions/{topic}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var resp = await http.SendAsync(request);
        if (!resp.IsSuccessStatusCode)
        {
            string body = await resp.Content.ReadAsStringAsync();
            throw new Exception($"{resp.StatusCode}: {body.Trim()}");
        }
    }

    static async Task ListSubscriptions(string broker, string token)
    {
        using var http = new HttpClient();
        var request = new HttpRequestMessage(HttpMethod.Get, $"{broker}/subscriptions");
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
            Console.WriteLine("Subscribed topics:");
            foreach (var t in topics.EnumerateArray())
                Console.WriteLine("  " + t.GetString());
        }
    }

    static readonly HttpClient ackHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

    static async Task Ack(string broker, string topic, string token, long id)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"{broker}/topics/{topic}/ack")
        {
            Content = new StringContent($"{{\"id\":{id}}}", System.Text.Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var resp = await ackHttp.SendAsync(request);
        if (resp.StatusCode != System.Net.HttpStatusCode.NoContent)
            throw new Exception($"the broker answered {(int)resp.StatusCode} {resp.ReasonPhrase}");
    }

    // Overload for non-interactive mode (uses passed HttpClient)
    static void Ack(HttpClient http, string broker, string topic, string token, long id)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"{broker}/topics/{topic}/ack")
        {
            Content = new StringContent($"{{\"id\":{id}}}", System.Text.Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var resp = ackHttp.SendAsync(request).Result;
        if (resp.StatusCode != System.Net.HttpStatusCode.NoContent)
            throw new Exception($"the broker answered {(int)resp.StatusCode} {resp.ReasonPhrase}");
    }

    // --- Non-interactive Functions (Original Behavior) ---

    static void FollowAll(HttpClient http, string broker, ResumeState state, string name, string token)
    {
        Say($"Following every topic (*) of {broker}: new topics are picked up every 2 seconds. Stop with Ctrl+C.");
        var running = new Dictionary<string, bool>();
        while (true)
        {
            try
            {
                foreach (var topic in ListTopics(http, broker))
                {
                    lock (running)
                    {
                        if (running.TryGetValue(topic, out bool busy) && busy) continue;
                        running[topic] = true;
                    }
                    string t = topic;
                    Task.Run(() =>
                    {
                        bool refused = Follow(http, broker, t, state, name, token);
                        lock (running) running[t] = refused;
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

    static List<string> ListTopics(HttpClient http, string broker)
    {
        var resp = http.GetAsync($"{broker}/topics").Result;
        if (!resp.IsSuccessStatusCode) throw new Exception($"the broker answered {(int)resp.StatusCode}");
        using var doc = JsonDocument.Parse(resp.Content.ReadAsStringAsync().Result);
        var names = new List<string>();
        foreach (var e in doc.RootElement.EnumerateArray()) names.Add(e.GetProperty("topic").GetString());
        return names;
    }

    static void LoginRefused()
    {
        Say("Login refused: the broker does not know this account token (401).");
        Say("Check the token in subscribers.txt, or make the account with: broker admin subscribers add <topics|*>");
        Environment.Exit(1);
    }

    static bool Follow(HttpClient http, string broker, string topic, ResumeState state, string name, string token)
    {
        string url = $"{broker}/topics/{topic}/stream";
        var query = new List<string>();
        long after = 0;
        bool resuming = false;
        if (name != null) query.Add("client=" + Uri.EscapeDataString(name));
        if (state != null && (resuming = state.TryGet(topic, out after))) query.Add("after=" + after);
        if (query.Count > 0) url += "?" + string.Join("&", query);
        Say($"Subscribing to {broker} topic={topic}");
        try
        {
            var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (token != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var resp = http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead).Result;
            if (!resp.IsSuccessStatusCode)
            {
                if (token != null && (int)resp.StatusCode == 401) LoginRefused();
                if (token != null && (int)resp.StatusCode == 403)
                {
                    Say($"This account may not read topic={topic} (403): ask the admin to grant the topic");
                    return true;
                }
                Say($"{(int)resp.StatusCode} {resp.ReasonPhrase} (topic={topic})");
                return true;
            }
            if (token != null)
            {
                string account = resp.Headers.TryGetValues("X-Account", out var av) ? av.FirstOrDefault() : null;
                long head = 0, from = 0;
                if (resp.Headers.TryGetValues("X-Last-Id", out var hv)) long.TryParse(hv.FirstOrDefault(), out head);
                if (resp.Headers.TryGetValues("X-Resume-After", out var fv)) long.TryParse(fv.FirstOrDefault(), out from);
                if (string.IsNullOrEmpty(account))
                    Say($"warning (topic={topic}): the broker did not confirm an account, so it will not keep your position");
                else
                    Say($"Account \"{account}\" on topic={topic}: resuming after id {from}, {Math.Max(head - from, 0)} missed message(s) first");
            }
            if (state != null)
            {
                long head = 0;
                if (resp.Headers.TryGetValues("X-Last-Id", out var v)) long.TryParse(v.FirstOrDefault(), out head);
                if (!resuming)
                {
                    state.Set(topic, head);
                    Say($"First start of \"{name}\" on topic={topic}: following from id {head}");
                }
                else if (head < after)
                    Say($"Resuming topic={topic}: the broker's newest id {head} is below the saved id {after}, so its data was reset; receiving everything it has");
                else
                    Say($"Resuming topic={topic} after id {after}: {head - after} missed message(s) first");
>>>>>>> Stashed changes
            }
            using var stream = resp.Content.ReadAsStream();
            using var reader = new StreamReader(stream);
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var r = doc.RootElement;
                    Say($"[{r.GetProperty("topic").GetString()}] {r.GetProperty("sender").GetString()}: {r.GetProperty("body").GetString()}");
                }
                catch { Say(line); }
<<<<<<< Updated upstream
=======
                if (state != null && id >= 0)
                {
                    try { state.Set(topic, id); }
                    catch (Exception e) { Say($"warning (topic={topic}): cannot save the state file: {e.Message}"); }
                }
                if (token != null && id >= 0)
                {
                    try { Ack(http, broker, topic, token, id); }
                    catch (Exception e) { Say($"warning (topic={topic}): cannot acknowledge id {id}: {e.GetBaseException().Message}"); }
                }
>>>>>>> Stashed changes
            }
            Say($"Stream ended: topic={topic}");
        }
        catch (Exception e)
        {
            Say($"Stream error (topic={topic}): {e.GetBaseException().Message}");
        }
<<<<<<< Updated upstream
=======
        return false;
>>>>>>> Stashed changes
    }
}

class AccountInfo
{
    public string Identity { get; set; }
    public string Topics { get; set; }
    public string Token { get; set; }
}