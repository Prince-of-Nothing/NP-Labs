using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Grpc.Net.Client;
using Broker;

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
        string broker = args[0];
        // one topic, or several separated by commas, for example grades,news
        string[] topics = args[1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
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
