using System.Text;
using System.Text.RegularExpressions;

// A subscriber that is given a name remembers, for every topic, the id of the last
// message it has printed. It keeps this in the file subscriber-<name>.state in the
// working directory, one line per topic:
//
//     broker <address>
//     grades 12
//     news 3
//
// When it starts again with the same name, it asks the broker for the messages with
// a higher id, so nothing published while it was away is lost. Without a name there
// is no file and no replay: the subscriber gets only the messages published after it
// subscribed, as the assignment says.
class ResumeState
{
    public static readonly Regex ValidName = new("^[A-Za-z0-9_-]{1,32}$");

    readonly object gate = new();
    readonly string path;
    readonly string broker;
    readonly Dictionary<string, long> last = new();

    // Set when the state file was written for another broker and is ignored.
    public string Note = "";

    // Reads subscriber-<name>.state. A missing file means a first start. A file written
    // for another broker is ignored (its ids mean nothing here).
    public ResumeState(string name, string broker)
    {
        this.broker = broker;
        path = "subscriber-" + name + ".state";
        if (!File.Exists(path)) return;
        var saved = new Dictionary<string, long>();
        string savedBroker = "";
        foreach (var line in File.ReadAllLines(path))
        {
            var f = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (f.Length != 2) continue;
            if (f[0] == "broker") { savedBroker = f[1]; continue; }
            if (long.TryParse(f[1], out long id) && id >= 0) saved[f[0]] = id;
        }
        if (savedBroker != broker)
        {
            Note = $"{path} was written for broker \"{savedBroker}\", not \"{broker}\": ignoring it and starting from new messages";
            return;
        }
        last = saved;
    }

    // The last id seen on the topic, or false if there is none yet.
    public bool TryGet(string topic, out long id)
    {
        lock (gate) return last.TryGetValue(topic, out id);
    }

    // Records the last id seen on the topic and rewrites the file through a temporary
    // file, so a crash never leaves a half-written state file.
    public void Set(string topic, long id)
    {
        lock (gate)
        {
            last[topic] = id;
            var sb = new StringBuilder();
            sb.Append("broker ").Append(broker).Append('\n');
            foreach (var kv in last) sb.Append(kv.Key).Append(' ').Append(kv.Value).Append('\n');
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, sb.ToString());
            File.Move(tmp, path, true);
        }
    }
}
