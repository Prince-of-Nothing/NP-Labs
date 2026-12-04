using System;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;

class Program
{
    static void Main(string[] args)
    {
        if (args.Length < 2) { Console.WriteLine("Usage: Subscriber <brokerUrl> <topic>"); return; }
        string broker = args[0].TrimEnd('/');
        string topic = args[1];
        var http = new HttpClient();
        http.Timeout = TimeSpan.FromHours(24);
        Console.WriteLine($"Subscribing to {broker} topic={topic}");
        try
        {
            var resp = http.GetAsync($"{broker}/topics/{topic}/stream", HttpCompletionOption.ResponseHeadersRead).Result;
            if (!resp.IsSuccessStatusCode)
            {
                // for example, 400 for an invalid topic name, or 404 for a wrong address
                Console.WriteLine($"{(int)resp.StatusCode} {resp.ReasonPhrase}");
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
                    Console.WriteLine($"[{r.GetProperty("topic").GetString()}] {r.GetProperty("sender").GetString()}: {r.GetProperty("body").GetString()}");
                }
                catch { Console.WriteLine(line); }
            }
            Console.WriteLine("Stream ended");
        }
        catch (Exception e)
        {
            // for example, the broker is not running: show the reason instead of a stack trace
            Console.WriteLine($"Stream error: {e.GetBaseException().Message}");
        }
    }
}
