using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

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
        string broker = args[0].TrimEnd('/');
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
        var http = new HttpClient();
        http.Timeout = TimeSpan.FromHours(24);
        // one stream per topic, all in parallel; the program ends when every stream has ended
        if (topics.Length == 1 && topics[0] == "*")
        {
            FollowAll(http, broker, state, name, token); // runs until Ctrl+C
            return;
        }
        var tasks = topics.Select(topic => Task.Run(() => Follow(http, broker, topic, state, name, token))).ToArray();
        Task.WaitAll(tasks);
    }

    // Follows every topic of the broker. The topic list is read every two seconds, and a follower starts
    // for each topic not yet followed, so a topic created later is followed too. A stream that ends is
    // started again at the next look (with an account token: it logs in again and receives what it missed).
    // A topic the account may not read (403) is not tried again.
    static void FollowAll(HttpClient http, string broker, ResumeState state, string name, string token)
    {
        Say($"Following every topic (*) of {broker}: new topics are picked up every 2 seconds. Stop with Ctrl+C.");
        var running = new System.Collections.Generic.Dictionary<string, bool>();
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

    // The names of the topics of the broker (GET /topics).
    static System.Collections.Generic.List<string> ListTopics(HttpClient http, string broker)
    {
        var resp = http.GetAsync($"{broker}/topics").Result;
        if (!resp.IsSuccessStatusCode) throw new Exception($"the broker answered {(int)resp.StatusCode}");
        using var doc = JsonDocument.Parse(resp.Content.ReadAsStringAsync().Result);
        var names = new System.Collections.Generic.List<string>();
        foreach (var e in doc.RootElement.EnumerateArray()) names.Add(e.GetProperty("topic").GetString());
        return names;
    }

    // Ends the program with a message: the broker does not know the account token.
    static void LoginRefused()
    {
        Say("Login refused: the broker does not know this account token (401).");
        Say("Check the token in subscribers.txt, or make the account with: broker admin subscribers add <name> <topics|*>");
        Environment.Exit(1);
    }

    // Prints the messages of one topic until its stream ends. With a state, it asks for
    // the messages after the last one it saw, and records each message after printing it.
    // A crash between the two repeats one message and never loses one.
    // It returns true when the broker refused the topic for this account (403), so it is not tried again.
    static bool Follow(HttpClient http, string broker, string topic, ResumeState state, string name, string token)
    {
        string url = $"{broker}/topics/{topic}/stream";
        var query = new System.Collections.Generic.List<string>();
        long after = 0;
        bool resuming = false;
        if (name != null) query.Add("client=" + Uri.EscapeDataString(name));
        if (state != null && (resuming = state.TryGet(topic, out after))) query.Add("after=" + after);
        if (query.Count > 0) url += "?" + string.Join("&", query);
        Say($"Subscribing to {broker} topic={topic}");
        try
        {
            var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (token != null) request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            var resp = http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead).Result;
            if (!resp.IsSuccessStatusCode)
            {
                if (token != null && (int)resp.StatusCode == 401) LoginRefused();
                if (token != null && (int)resp.StatusCode == 403)
                {
                    Say($"This account may not read topic={topic} (403): ask the admin to grant the topic");
                    return true;
                }
                // for example, 400 for an invalid topic name, or 404 for a wrong address
                Say($"{(int)resp.StatusCode} {resp.ReasonPhrase} (topic={topic})");
                return true;
            }
            if (token != null)
            {
                // the broker keeps the position of the account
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
                    // first start with this name: remember where the topic is now
                    state.Set(topic, head);
                    Say($"First start of \"{name}\" on topic={topic}: following from id {head}");
                }
                else if (head < after)
                    Say($"Resuming topic={topic}: the broker's newest id {head} is below the saved id {after}, so its data was reset; receiving everything it has");
                else
                    Say($"Resuming topic={topic} after id {after}: {head - after} missed message(s) first");
            }
            using var stream = resp.Content.ReadAsStream();
            using var reader = new StreamReader(stream);
            string line;
            while ((line = reader.ReadLine()) != null)
            {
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
                if (state != null && id >= 0)
                {
                    try { state.Set(topic, id); }
                    catch (Exception e) { Say($"warning (topic={topic}): cannot save the state file: {e.Message}"); }
                }
                if (token != null && id >= 0)
                {
                    // tell the broker the message arrived; a crash before this repeats one message
                    try { Ack(http, broker, topic, token, id); }
                    catch (Exception e) { Say($"warning (topic={topic}): cannot acknowledge id {id}: {e.GetBaseException().Message}"); }
                }
            }
            Say($"Stream ended: topic={topic}");
        }
        catch (Exception e)
        {
            // for example, the broker is not running: show the reason instead of a stack trace
            Say($"Stream error (topic={topic}): {e.GetBaseException().Message}");
        }
        return false;
    }

    // POST /topics/<topic>/ack {"id": id}: the account has received every message up to id.
    static readonly HttpClient ackHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
    static void Ack(HttpClient unused, string broker, string topic, string token, long id)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"{broker}/topics/{topic}/ack")
        {
            Content = new StringContent($"{{\"id\":{id}}}", System.Text.Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        using var resp = ackHttp.SendAsync(request).Result;
        if (resp.StatusCode != System.Net.HttpStatusCode.NoContent)
            throw new Exception($"the broker answered {(int)resp.StatusCode} {resp.ReasonPhrase}");
    }
}
