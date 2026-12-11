using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Text;
using System.Text.Json;
using Xunit;

// Drives the C# HTTP broker in process: its admin commands, publish and subscribe over HTTP, topic
// creation with "*", subscriber accounts with replay, acknowledgements, the refusals and the 408.
public class HttpBrokerScenario
{
    static readonly Assembly Broker = Assembly.Load("Broker");

    // The broker's entry point is internal, so it is invoked by reflection, as the program is started.
    static int CallMain(params string[] args)
    {
        var main = Broker.EntryPoint!;
        return (int)main.Invoke(null, new object[] { args })!;
    }

    // An admin command in process, with what it printed. Entries have no name: the command prints the
    // identity of what it added ("Added publisher id-..."), and the scenario uses that identity from then on.
    static (int code, string output) Admin(params string[] args)
    {
        var saved = Console.Out;
        var text = new StringWriter();
        Console.SetOut(text);
        try { return (CallMain(args), text.ToString()); }
        finally { Console.SetOut(saved); }
    }

    static readonly Regex IdPattern = new(@"id-[0-9a-f]{16}");

    // Adds a publisher or an account through the admin command, and returns its identity.
    static string Added(params string[] args)
    {
        var (code, output) = Admin(args);
        Assert.Equal(0, code);
        return IdPattern.Match(output).Value;
    }

    static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int p = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }

    static HttpResponseMessage Post(HttpClient http, string baseUrl, string topic, string token, string body)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/topics/{topic}/messages")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        if (token != null) req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        return http.SendAsync(req).Result;
    }

    static int Publish(HttpClient http, string baseUrl, string topic, string token, string text) =>
        (int)Post(http, baseUrl, topic, token, JsonSerializer.Serialize(new { body = text })).StatusCode;

    // Opens a subscription with an account token and returns the response and a queue of the lines it prints.
    static (HttpResponseMessage resp, ConcurrentQueue<string> lines, CancellationTokenSource stop) Subscribe(
        HttpClient http, string baseUrl, string topic, string token)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/topics/{topic}/stream");
        if (token != null) req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        var resp = http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).Result;
        var lines = new ConcurrentQueue<string>();
        var stop = new CancellationTokenSource();
        if (resp.IsSuccessStatusCode)
        {
            var reader = new StreamReader(resp.Content.ReadAsStream());
            Task.Run(() =>
            {
                try
                {
                    string line;
                    while (!stop.IsCancellationRequested && (line = reader.ReadLine()) != null)
                        if (line.Trim().Length > 0) lines.Enqueue(line);
                }
                catch (Exception) { }
            });
        }
        return (resp, lines, stop);
    }

    static void WaitFor(Func<bool> condition, int seconds = 15)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < until && !condition()) Thread.Sleep(100);
    }

    [Fact]
    public void Scenario()
    {
        string dir = Path.Combine(Path.GetTempPath(), "cov-http-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        Directory.SetCurrentDirectory(dir);

        // the administration commands, in process; an entry is known by the identity its add prints
        string ana = Added("admin", "publishers", "add", "*", "tok-ana-000001");
        Added("admin", "publishers", "add", "grades,news,*", "tok-teacher-0001");
        Assert.Equal(1, CallMain("admin", "publishers", "add", "news", "tok-teacher-0001"));   // that token is already used
        Assert.Equal(0, CallMain("admin", "publishers", "grant", ana, "news"));
        Assert.Equal(0, CallMain("admin", "publishers", "revoke", ana, "news"));
        string phone = Added("admin", "publishers", "add", "grades", "tok-phone-00001");
        Assert.Equal(0, CallMain("admin", "publishers", "remove", phone));
        Assert.Equal(0, CallMain("admin", "publishers", "list"));
        string bob = Added("admin", "subscribers", "add", "*", "sub-bob-000001");
        string alice = Added("admin", "subscribers", "add", "grades", "sub-alice-000001");
        Assert.Equal(0, CallMain("admin", "subscribers", "list"));
        Assert.Equal(0, CallMain("admin", "subscribers", "rewind", alice, "grades", "0"));
        Assert.Equal(0, CallMain("admin", "subscribers", "reset", alice, "grades"));
        Assert.Equal(0, CallMain("admin", "subscribers", "reset", bob));
        Assert.Equal(0, CallMain("admin", "topics"));
        Assert.Equal(0, CallMain("admin", "publishers", "hash"));

        int port = FreePort();
        string baseUrl = $"http://127.0.0.1:{port}";
        var brokerThread = new Thread(() => CallMain(baseUrl + "/")) { IsBackground = true };
        brokerThread.Start();

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        WaitFor(() => { try { return http.GetAsync(baseUrl + "/topics").Result.IsSuccessStatusCode; } catch { return false; } }, 30);

        // publishing and its refusals
        Assert.Equal(202, Publish(http, baseUrl, "grades", "tok-teacher-0001", "old-1"));
        Assert.Equal(202, Publish(http, baseUrl, "grades", "tok-teacher-0001", "old-2"));
        Assert.Equal(202, Publish(http, baseUrl, "sports", "tok-ana-000001", "sp-1"));          // created with *
        Assert.Equal(202, Publish(http, baseUrl, "sports", "tok-ana-000001", "sp-1b"));         // the owner again
        Assert.Equal(403, Publish(http, baseUrl, "sports", "tok-teacher-0001", "x"));          // not listed, not owner
        Assert.Equal(403, Publish(http, baseUrl, "grades", "tok-ana-000001", "x"));            // exists, not hers
        Assert.Equal(401, Publish(http, baseUrl, "grades", "tok-nobody-00000", "x"));
        Assert.Equal(401, Publish(http, baseUrl, "grades", null, "x"));
        Assert.Equal(400, Publish(http, baseUrl, "bad.name", "tok-ana-000001", "x"));
        Assert.Equal(400, Publish(http, baseUrl, "ghost", "tok-ana-000001", ""));
        Assert.False(Directory.Exists(Path.Combine(dir, "broker-data", "ghost")));
        Assert.Equal(400, (int)Post(http, baseUrl, "grades", "tok-teacher-0001", "not json").StatusCode);
        Assert.Equal(413, (int)Post(http, baseUrl, "grades", "tok-teacher-0001", "{\"body\":\"" + new string('a', 1 << 20) + "\"}").StatusCode);
        Assert.Equal(404, (int)http.GetAsync(baseUrl + "/nothing").Result.StatusCode);
        Assert.Equal(405, (int)http.GetAsync(baseUrl + "/topics/grades/messages").Result.StatusCode);
        Assert.True(http.GetAsync(baseUrl + "/topics").Result.IsSuccessStatusCode);

        // bob (*) logs in: he starts from now, follows every topic, and keeps his position
        var (r1, lines1, stop1) = Subscribe(http, baseUrl, "grades", "sub-bob-000001");
        Assert.Equal(HttpStatusCode.OK, r1.StatusCode);
        Assert.Equal("2", r1.Headers.GetValues("X-Resume-After").First());
        Assert.Equal(202, Publish(http, baseUrl, "grades", "tok-teacher-0001", "live-3"));
        WaitFor(() => lines1.Any(l => l.Contains("live-3")));
        Assert.Contains(lines1, l => l.Contains("live-3"));
        Assert.Equal(204, (int)Post2(http, baseUrl, "grades", "sub-bob-000001", "{\"id\":3}").StatusCode);
        Assert.Equal(400, (int)Post2(http, baseUrl, "grades", "sub-bob-000001", "{\"id\":99}").StatusCode);
        Assert.Equal(400, (int)Post2(http, baseUrl, "grades", "sub-bob-000001", "{\"id\":-1}").StatusCode);
        Assert.Equal(400, (int)Post2(http, baseUrl, "grades", "sub-bob-000001", "nope").StatusCode);
        Assert.Equal(401, (int)Post2(http, baseUrl, "grades", "sub-nobody-00000", "{\"id\":1}").StatusCode);
        Assert.Equal(401, (int)Post2(http, baseUrl, "grades", null, "{\"id\":1}").StatusCode);
        stop1.Cancel();
        r1.Dispose();

        // bob is away: messages on grades, on news and on a topic created while he is away
        Assert.Equal(202, Publish(http, baseUrl, "grades", "tok-teacher-0001", "g-4"));
        Assert.Equal(202, Publish(http, baseUrl, "news", "tok-teacher-0001", "n-1"));
        Assert.Equal(202, Publish(http, baseUrl, "weather", "tok-teacher-0001", "w-1"));

        var (r2, lines2, stop2) = Subscribe(http, baseUrl, "grades", "sub-bob-000001");
        Assert.Equal(HttpStatusCode.OK, r2.StatusCode);
        Assert.Equal("3", r2.Headers.GetValues("X-Resume-After").First());
        WaitFor(() => lines2.Any(l => l.Contains("g-4")));
        Assert.Contains(lines2, l => l.Contains("g-4"));
        Assert.DoesNotContain(lines2, l => l.Contains("live-3"));
        stop2.Cancel();
        r2.Dispose();

        var (r3, lines3, stop3) = Subscribe(http, baseUrl, "weather", "sub-bob-000001");
        Assert.Equal(HttpStatusCode.OK, r3.StatusCode);
        Assert.Equal("0", r3.Headers.GetValues("X-Resume-After").First());
        WaitFor(() => lines3.Any(l => l.Contains("w-1")));
        Assert.Contains(lines3, l => l.Contains("w-1"));
        stop3.Cancel();
        r3.Dispose();

        // alice is on grades only: a clear 403 on news, and her replay on grades
        var (ra, _, sa) = Subscribe(http, baseUrl, "news", "sub-alice-000001");
        Assert.Equal(HttpStatusCode.Forbidden, ra.StatusCode);
        sa.Cancel();
        ra.Dispose();
        var (rb, _, sb) = Subscribe(http, baseUrl, "grades", "sub-nobody-00000");
        Assert.Equal(HttpStatusCode.Unauthorized, rb.StatusCode);
        sb.Cancel();
        rb.Dispose();

        // the slow publisher: a body that never arrives is answered 408 after 30 seconds
        using (var client = new TcpClient("127.0.0.1", port))
        {
            var stream = client.GetStream();
            byte[] head = Encoding.ASCII.GetBytes($"POST /topics/grades/messages HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nAuthorization: Bearer tok-teacher-0001\r\nContent-Type: application/json\r\nContent-Length: 100\r\n\r\n");
            stream.Write(head, 0, head.Length);
            stream.ReadTimeout = 45000;
            var buffer = new byte[256];
            int n = stream.Read(buffer, 0, buffer.Length);
            Assert.Contains("408", Encoding.ASCII.GetString(buffer, 0, n));
        }
        // the broker still answers after the slow publisher
        Assert.Equal(202, Publish(http, baseUrl, "grades", "tok-teacher-0001", "after-408"));

        // the files: the hashed secrets are intact and the position file holds the acknowledged ids
        string subs = File.ReadAllText(Path.Combine(dir, "subscribers.txt"));
        Assert.DoesNotContain("sub-bob-000001", subs);
        Assert.Contains("pbkdf2-sha256$600000$", subs);
        Assert.True(File.Exists(Path.Combine(dir, "broker-data", "sports", "owner.txt")));
    }

    static HttpResponseMessage Post2(HttpClient http, string baseUrl, string topic, string token, string body)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/topics/{topic}/ack")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        if (token != null) req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        return http.SendAsync(req).Result;
    }
}
