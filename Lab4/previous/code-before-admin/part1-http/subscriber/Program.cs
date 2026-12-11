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
    const string Usage = "Usage: Subscriber <brokerUrl> <topic>[,<topic>...] [name]\n" +
        "  With a name, the subscriber remembers the last message it saw on each topic\n" +
        "  (file subscriber-<name>.state) and, when started again with the same name,\n" +
        "  also receives the messages published while it was away.";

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
        // An optional third argument names the subscriber and turns on the resume file.
        string name = null;
        ResumeState state = null;
        if (args.Length >= 3)
        {
            name = args[2];
            if (!ResumeState.ValidName.IsMatch(name))
            {
                Console.WriteLine("The name may use letters, digits, '-' and '_' (1 to 32 characters).");
                return;
            }
            try { state = new ResumeState(name, broker); }
            catch (Exception e) { Console.WriteLine("Cannot read the state file: " + e.Message); return; }
            if (state.Note != "") Console.WriteLine(state.Note);
        }
        var http = new HttpClient();
        http.Timeout = TimeSpan.FromHours(24);
        // one stream per topic, all in parallel; the program ends when every stream has ended
        var tasks = topics.Select(topic => Task.Run(() => Follow(http, broker, topic, state, name))).ToArray();
        Task.WaitAll(tasks);
    }

    // Prints the messages of one topic until its stream ends. With a state, it asks for
    // the messages after the last one it saw, and records each message after printing it.
    // A crash between the two repeats one message and never loses one.
    static void Follow(HttpClient http, string broker, string topic, ResumeState state, string name)
    {
        string url = $"{broker}/topics/{topic}/stream";
        long after = 0;
        bool resuming = false;
        if (state != null)
        {
            url += "?client=" + Uri.EscapeDataString(name);
            resuming = state.TryGet(topic, out after);
            if (resuming) url += "&after=" + after;
        }
        Say($"Subscribing to {broker} topic={topic}");
        try
        {
            var resp = http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).Result;
            if (!resp.IsSuccessStatusCode)
            {
                // for example, 400 for an invalid topic name, or 404 for a wrong address
                Say($"{(int)resp.StatusCode} {resp.ReasonPhrase} (topic={topic})");
                return;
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
