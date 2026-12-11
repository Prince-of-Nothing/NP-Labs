using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text.RegularExpressions;
using BrokerClientTests;
using Grpc.Core;
using Grpc.Net.Client;
using Xunit;

// Drives the C# gRPC broker in process: its admin commands, Publish, Subscribe with an account and replay,
// Ack, ListTopics, topic creation with "*", and the refusals with their status codes.
public class GrpcBrokerScenario
{
    static readonly Assembly BrokerAssembly = Assembly.Load("Broker");

    // The broker's entry point is internal, so it is invoked by reflection, as the program is started.
    static int CallMain(params string[] args) => (int)BrokerAssembly.EntryPoint!.Invoke(null, new object[] { args })!;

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

    static Metadata Auth(string token) => token == null ? new Metadata() : new Metadata { { "authorization", "Bearer " + token } };

    static StatusCode Publish(BrokerClientTests.Broker.BrokerClient client, string topic, string token, string body, out long id)
    {
        id = 0;
        try
        {
            var reply = client.Publish(new PublishRequest { Topic = topic, Body = body }, Auth(token));
            id = reply.Id;
            return StatusCode.OK;
        }
        catch (RpcException e) { return e.StatusCode; }
    }

    // A subscription with a token: the stream's lines are collected in a queue, and the headers are returned.
    static (Metadata headers, ConcurrentQueue<Message> messages, CancellationTokenSource stop) Subscribe(
        BrokerClientTests.Broker.BrokerClient client, string topic, string token)
    {
        var stop = new CancellationTokenSource();
        var call = client.Subscribe(new SubscribeRequest { Topic = topic, Client = "cov" }, Auth(token), cancellationToken: stop.Token);
        var headers = call.ResponseHeadersAsync.Result;
        var messages = new ConcurrentQueue<Message>();
        Task.Run(async () =>
        {
            try
            {
                while (await call.ResponseStream.MoveNext(stop.Token)) messages.Enqueue(call.ResponseStream.Current);
            }
            catch (Exception) { }
        });
        return (headers, messages, stop);
    }

    static RpcException FirstError(BrokerClientTests.Broker.BrokerClient client, string topic, string token)
    {
        var call = client.Subscribe(new SubscribeRequest { Topic = topic, Client = "cov" }, Auth(token));
        try
        {
            call.ResponseStream.MoveNext(CancellationToken.None).GetAwaiter().GetResult();
            return null;
        }
        catch (RpcException e) { return e; }
        finally { call.Dispose(); }
    }

    static void WaitFor(Func<bool> condition, int seconds = 15)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < until && !condition()) Thread.Sleep(100);
    }

    [Fact]
    public void Scenario()
    {
        string dir = Path.Combine(Path.GetTempPath(), "cov-grpc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        Directory.SetCurrentDirectory(dir);

        // an entry is known by the identity its add prints (the lines hold no names)
        Added("admin", "publishers", "add", "*", "tok-ana-000001");
        string teacher = Added("admin", "publishers", "add", "grades,news,*", "tok-teacher-0001");
        Assert.Equal(0, CallMain("admin", "publishers", "grant", teacher, "sports"));
        Assert.Equal(0, CallMain("admin", "publishers", "revoke", teacher, "sports"));
        string dan = Added("admin", "publishers", "add", "*", "tok-dan-0000001");
        Assert.Equal(0, CallMain("admin", "publishers", "rotate", dan));
        string bob = Added("admin", "subscribers", "add", "*", "sub-bob-000001");
        string alice = Added("admin", "subscribers", "add", "grades", "sub-alice-000001");
        Assert.Equal(0, CallMain("admin", "subscribers", "rewind", alice, "grades", "0"));
        Assert.Equal(0, CallMain("admin", "subscribers", "reset", alice, "grades"));
        Assert.Equal(0, CallMain("admin", "subscribers", "list"));
        Assert.Equal(0, CallMain("admin", "topics"));
        Assert.Equal(0, CallMain("admin", "subscribers", "hash"));

        int port = FreePort();
        var brokerThread = new Thread(() => CallMain(port.ToString())) { IsBackground = true };
        brokerThread.Start();

        using var channel = GrpcChannel.ForAddress($"http://127.0.0.1:{port}");
        var client = new BrokerClientTests.Broker.BrokerClient(channel);
        WaitFor(() => { try { client.ListTopics(new ListTopicsRequest()); return true; } catch { return false; } }, 30);

        Assert.Equal(StatusCode.OK, Publish(client, "grades", "tok-teacher-0001", "old-1", out long id1));
        Assert.Equal(1, id1);
        Assert.Equal(StatusCode.OK, Publish(client, "grades", "tok-teacher-0001", "old-2", out _));
        Assert.Equal(StatusCode.OK, Publish(client, "sports", "tok-ana-000001", "sp-1", out _));     // created with *
        Assert.Equal(StatusCode.PermissionDenied, Publish(client, "sports", "tok-teacher-0001", "x", out _));
        Assert.Equal(StatusCode.PermissionDenied, Publish(client, "grades", "tok-ana-000001", "x", out _));
        Assert.Equal(StatusCode.Unauthenticated, Publish(client, "grades", "tok-nobody-00000", "x", out _));
        Assert.Equal(StatusCode.Unauthenticated, Publish(client, "grades", null, "x", out _));
        Assert.Equal(StatusCode.InvalidArgument, Publish(client, "grades", "tok-teacher-0001", "  ", out _));
        Assert.Equal(StatusCode.PermissionDenied, Publish(client, "bad.name", "tok-teacher-0001", "x", out _));
        Assert.False(Directory.Exists(Path.Combine(dir, "broker-data", "ghost")));

        var list = client.ListTopics(new ListTopicsRequest());
        Assert.Contains(list.Topics, t => t.Name == "grades");
        Assert.Contains(list.Topics, t => t.Name == "sports");

        // bob (*) logs in: he starts from now, and acknowledges what he prints
        var (h1, m1, s1) = Subscribe(client, "grades", "sub-bob-000001");
        Assert.Equal("2", h1.GetValue("resume-after"));
        Assert.Equal(bob, h1.GetValue("account"));
        Assert.Equal(StatusCode.OK, Publish(client, "grades", "tok-teacher-0001", "live-3", out _));
        WaitFor(() => m1.Any(m => m.Body == "live-3"));
        Assert.Contains(m1, m => m.Body == "live-3");
        client.Ack(new AckRequest { Topic = "grades", Id = 3 }, Auth("sub-bob-000001"));
        Assert.Throws<RpcException>(() => client.Ack(new AckRequest { Topic = "grades", Id = 99 }, Auth("sub-bob-000001")));
        Assert.Throws<RpcException>(() => client.Ack(new AckRequest { Topic = "grades", Id = 1 }, Auth("sub-nobody-00000")));
        Assert.Throws<RpcException>(() => client.Ack(new AckRequest { Topic = "grades", Id = 1 }, null));
        s1.Cancel();

        // bob is away: grades, news and a topic created while he is away
        Assert.Equal(StatusCode.OK, Publish(client, "grades", "tok-teacher-0001", "g-4", out _));
        Assert.Equal(StatusCode.OK, Publish(client, "news", "tok-teacher-0001", "n-1", out _));
        Assert.Equal(StatusCode.OK, Publish(client, "weather", "tok-teacher-0001", "w-1", out _));
        var (h2, m2, s2) = Subscribe(client, "grades", "sub-bob-000001");
        Assert.Equal("3", h2.GetValue("resume-after"));
        WaitFor(() => m2.Any(m => m.Body == "g-4"));
        Assert.Contains(m2, m => m.Body == "g-4");
        Assert.DoesNotContain(m2, m => m.Body == "live-3");
        s2.Cancel();
        var (h3, m3, s3) = Subscribe(client, "weather", "sub-bob-000001");
        Assert.Equal("0", h3.GetValue("resume-after"));
        WaitFor(() => m3.Any(m => m.Body == "w-1"));
        Assert.Contains(m3, m => m.Body == "w-1");
        s3.Cancel();

        // refusals: an unknown token, and a topic alice may not read
        // a refused stream returns its headers at once; the refusal is the first error of the stream
        var unknown = FirstError(client, "grades", "sub-nobody-00000");
        Assert.NotNull(unknown);
        Assert.Equal(StatusCode.Unauthenticated, unknown.StatusCode);
        var refused = FirstError(client, "news", "sub-alice-000001");
        Assert.NotNull(refused);
        Assert.Equal(StatusCode.PermissionDenied, refused.StatusCode);

        // a plain subscriber (no token) gets only the live messages, and a plain Subscribe with after_id
        var plain = client.Subscribe(new SubscribeRequest { Topic = "grades", Client = "plain" });
        var plainHeaders = plain.ResponseHeadersAsync.Result;
        Assert.Equal("", plainHeaders.GetValue("account") ?? "");
        plain.Dispose();
        var resume = client.Subscribe(new SubscribeRequest { Topic = "grades", Client = "resume", AfterId = 2 });
        resume.ResponseHeadersAsync.Wait();
        resume.Dispose();

        // the position file holds bob's acknowledged ids
        string positions = File.ReadAllText(Path.Combine(dir, "broker-data", ".positions", bob + ".json"));
        Assert.Contains("\"grades\"", positions);
        string subs = File.ReadAllText(Path.Combine(dir, "subscribers.txt"));
        Assert.DoesNotContain("sub-bob-000001", subs);
        Assert.Contains("pbkdf2-sha256$600000$", subs);
    }
}
