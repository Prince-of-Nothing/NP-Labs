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

    // Writes one line at a time, so the streams of several topics do not mix their output.
    static void Say(string line)
    {
        lock (outLock) Console.WriteLine(line);
    }

    static void Main(string[] args)
    {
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
