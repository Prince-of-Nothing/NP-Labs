// Subscriber accounts and administration: optional extensions beyond the assignment.
// This file is the same in both C# brokers (part1-http and part2-grpc).
//
// A plain subscriber needs no account and gets the messages published after it subscribes.
// A subscriber that presents an account token gets, in addition, the messages it missed:
// the broker keeps, per account and topic, the id of the last message the subscriber
// acknowledged, and sends every later message first when the account subscribes again.
// The position lives on the broker (broker-data/.positions/<account>.json), so the
// subscriber needs no file and can continue from another computer.
//
// The accounts are listed in a file like the tokens file, one line per account:
//     <token> <account> <topic1,topic2>      (or * for every topic)
// The file is read again at every use, so an account can be added or removed while the
// broker runs. "broker admin ..." (AdminCli below) edits the tokens file, the subscribers
// file and the positions; it needs no network interface.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

static class Lab4Names
{
    // letters, digits, '-' and '_', 1 to 64 characters; a topic name is used as a folder name
    public static bool ValidTopic(string name) =>
        name.Length is >= 1 and <= 64 && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_' || c == '-');
    public static readonly Regex Name = new("^[A-Za-z0-9_-]{1,32}$");
    public static readonly Regex Token = new("^[A-Za-z0-9._~+/=-]{8,128}$");
}

class AccountInfo
{
    public string Name;
    public HashSet<string> Topics; // null: every topic
}

static class Accounts
{
    static readonly object stateLock = new();
    static string lastState = "";

    // Reads the subscribers file on every call and returns the account of the token (null when
    // the token is not in the file). readable is false when the file cannot be read. A change of
    // the file is logged once.
    public static AccountInfo Lookup(string file, string token, out bool readable, Action<string> log)
    {
        string abs = Path.GetFullPath(file);
        string text;
        try { text = File.ReadAllText(file); }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            readable = false;
            string state = "unreadable:" + e.Message;
            lock (stateLock)
            {
                if (state != lastState)
                {
                    lastState = state;
                    if (e is FileNotFoundException || e is DirectoryNotFoundException)
                        log($"Subscribers file {abs} does not exist: subscriber accounts are off until it is created");
                    else
                        log($"Subscribers file cannot be read: {abs} ({e.Message})");
                }
            }
            return null;
        }
        readable = true;
        var seen = new HashSet<string>();
        AccountInfo found = null;
        int entries = 0, skipped = 0;
        foreach (var line in text.Split('\n'))
        {
            var p = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (p.Length == 0) continue;
            if (p.Length < 2 || p[0].StartsWith("#")) { skipped++; continue; }
            if (!seen.Add(p[0])) continue; // the first line that names a token wins
            entries++;
            if (p[0] != token) continue;
            found = new AccountInfo { Name = p[1] };
            if (p.Length >= 3 && p[2] != "*") found.Topics = new HashSet<string>(p[2].Split(','));
        }
        lock (stateLock)
        {
            string state = "loaded:" + text;
            if (state != lastState)
            {
                lastState = state;
                log($"Subscribers file loaded: {abs} ({entries} accounts, {skipped} lines skipped)");
            }
        }
        return found;
    }

    // The token of an "Authorization: Bearer <token>" value, or null.
    public static string BearerToken(string value)
    {
        if (value == null) return null;
        value = value.Trim();
        if (value.Length < 7 || !value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return null;
        string tok = value.Substring(7).Trim();
        return tok.Length == 0 ? null : tok;
    }
}

// The positions of the accounts: for each account a small JSON file with the id of the last
// acknowledged message per topic. Every write goes through a temporary file.
static class Positions
{
    static readonly object posLock = new();
    static string Dir(string dataDir) => Path.Combine(dataDir, ".positions"); // a dot: never taken for a topic folder
    static string PathOf(string dataDir, string account) => Path.Combine(Dir(dataDir), account + ".json");

    static Dictionary<string, long> Load(string dataDir, string account)
    {
        string path = PathOf(dataDir, account);
        if (!File.Exists(path)) return new Dictionary<string, long>();
        try { return JsonSerializer.Deserialize<Dictionary<string, long>>(File.ReadAllText(path)) ?? new Dictionary<string, long>(); }
        catch (JsonException e) { throw new IOException($"{path} is damaged: {e.Message}"); }
    }

    static void Save(string dataDir, string account, Dictionary<string, long> m)
    {
        Directory.CreateDirectory(Dir(dataDir));
        string path = PathOf(dataDir, account);
        string tmp = path + ".tmp";
        byte[] data = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(m));
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            fs.Write(data, 0, data.Length);
            fs.Flush(true);
        }
        File.Move(tmp, path, overwrite: true);
    }

    public static Dictionary<string, long> All(string dataDir, string account)
    {
        lock (posLock) return Load(dataDir, account);
    }

    public static bool TryGet(string dataDir, string account, string topic, out long id)
    {
        lock (posLock) return Load(dataDir, account).TryGetValue(topic, out id);
    }

    // With onlyForward the position never moves back, so an acknowledgement that arrives
    // late cannot undo a newer one.
    public static void Set(string dataDir, string account, string topic, long id, bool onlyForward)
    {
        lock (posLock)
        {
            var m = Load(dataDir, account);
            if (onlyForward && m.TryGetValue(topic, out long old) && old >= id) return;
            m[topic] = id;
            Save(dataDir, account, m);
        }
    }

    // Removes the position of one topic, or all of them when topic is empty.
    public static void Forget(string dataDir, string account, string topic)
    {
        lock (posLock)
        {
            if (topic == "")
            {
                if (File.Exists(PathOf(dataDir, account))) File.Delete(PathOf(dataDir, account));
                return;
            }
            var m = Load(dataDir, account);
            if (m.Remove(topic)) Save(dataDir, account, m);
        }
    }

    // What the data folder says about each topic, read without changing any file, so it is
    // safe while a broker runs: the snapshot messages.json and the journal are read, and a last
    // journal line that is not complete yet is ignored.
    public static Dictionary<string, (int Messages, long Newest)> ScanTopics(string dataDir)
    {
        var result = new Dictionary<string, (int, long)>();
        if (!Directory.Exists(dataDir)) return result;
        foreach (var dir in Directory.GetDirectories(dataDir))
        {
            string name = Path.GetFileName(dir);
            if (!Lab4Names.ValidTopic(name)) continue;
            var ids = new HashSet<long>();
            long newest = 0;
            void Note(JsonElement e)
            {
                if (e.ValueKind != JsonValueKind.Object) return;
                foreach (var prop in e.EnumerateObject())
                    if (prop.Name.Equals("id", StringComparison.OrdinalIgnoreCase) && prop.Value.TryGetInt64(out long id) && id > 0)
                    {
                        ids.Add(id);
                        if (id > newest) newest = id;
                    }
            }
            try
            {
                string snap = Path.Combine(dir, "messages.json");
                if (File.Exists(snap))
                    using (var doc = JsonDocument.Parse(File.ReadAllText(snap)))
                        if (doc.RootElement.ValueKind == JsonValueKind.Array)
                            foreach (var e in doc.RootElement.EnumerateArray()) Note(e);
            }
            catch (Exception e) when (e is JsonException || e is IOException) { }
            try
            {
                string jr = Path.Combine(dir, "messages.journal");
                if (File.Exists(jr))
                {
                    byte[] data;
                    using (var fs = new FileStream(jr, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var ms = new MemoryStream()) { fs.CopyTo(ms); data = ms.ToArray(); }
                    int pos = 0;
                    while (true)
                    {
                        int nl = Array.IndexOf(data, (byte)'\n', pos);
                        if (nl < 0) break;
                        try { using var doc = JsonDocument.Parse(new ReadOnlyMemory<byte>(data, pos, nl - pos)); Note(doc.RootElement); }
                        catch (JsonException) { }
                        pos = nl + 1;
                    }
                }
            }
            catch (IOException) { }
            result[name] = (ids.Count, newest);
        }
        return result;
    }
}

static class AdminCli
{
    const string Usage = @"Administration (edits the files the broker reads; works while the broker runs)

  broker admin [--tokens FILE] [--subscribers FILE] [--data DIR] <group> <command> [arguments]

  publishers list [--full]
  publishers add <name> <topic1,topic2> [token]   a random token is made when none is given
  publishers remove <name>
  publishers grant <name> <topics>                allow more topics
  publishers revoke <name> <topics>               allow fewer topics
  publishers rotate <name>                        a new token; the old one stops working

  subscribers list [--full]                       accounts, topics and stored positions
  subscribers add <name> [<topics>|*] [token]     an account: its position is kept by the broker
  subscribers remove <name>                       also forgets its positions
  subscribers grant|revoke|rotate <name> ...      as for publishers
  subscribers rewind <name> <topic> <id>          the next subscribe sends the messages after <id>
  subscribers reset <name> [topic]                forget the position: the next subscribe starts from now

  topics                                          the topics on disk: messages and newest id

Defaults: --tokens tokens.txt (or the TOKENS_FILE variable), --subscribers subscribers.txt
(or SUBSCRIBERS_FILE), --data broker-data";

    class AdminError : Exception { public AdminError(string m) : base(m) { } }

    // A file with one entry per line. Lines that are not entries (comments, blank lines) are
    // kept as they are when the file is written again.
    class LineFile
    {
        public string Path;
        public List<string> Lines = new();
        public bool Crlf;

        public static LineFile Open(string path)
        {
            var lf = new LineFile { Path = path };
            if (!File.Exists(path)) return lf;
            string text = File.ReadAllText(path); // detects UTF-8 and UTF-16 marks, like the broker
            lf.Crlf = text.Contains("\r\n");
            text = text.Replace("\r\n", "\n");
            if (text.EndsWith("\n")) text = text.Substring(0, text.Length - 1);
            if (text != "") lf.Lines = text.Split('\n').ToList();
            return lf;
        }

        // Writes through a temporary file; always UTF-8 without a mark.
        public void Save()
        {
            string eol = Crlf ? "\r\n" : "\n";
            string text = Lines.Count > 0 ? string.Join(eol, Lines) + eol : "";
            string tmp = Path + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                byte[] data = new UTF8Encoding(false).GetBytes(text);
                fs.Write(data, 0, data.Length);
                fs.Flush(true);
            }
            File.Move(tmp, Path, overwrite: true);
        }

        public List<Entry> Entries(int minFields)
        {
            var list = new List<Entry>();
            for (int i = 0; i < Lines.Count; i++)
            {
                var p = Lines[i].Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length < minFields || p[0].StartsWith("#")) continue;
                var e = new Entry { Line = i, Token = p[0], Name = p[1] };
                if (p.Length >= 3 && p[2] != "*") e.Topics = p[2].Split(',').ToList();
                list.Add(e);
            }
            return list;
        }

        public List<Entry> Find(int minFields, string name) => Entries(minFields).Where(e => e.Name == name).ToList();
    }

    class Entry
    {
        public int Line;
        public string Token, Name;
        public List<string> Topics; // null: every topic
        public string TopicText => Topics == null ? "*" : string.Join(",", Topics);
        public string LineText => $"{Token} {Name} {TopicText}";
    }

    static string NewToken(string prefix)
    {
        return prefix + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
    }

    static string Mask(string token, bool full) => full || token.Length <= 8 ? token : token.Substring(0, 8) + "...";

    // "grades,news" checked and without duplicates; null for * when it is allowed
    static List<string> ParseTopics(string s, bool allowStar)
    {
        if (s == "*" && allowStar) return null;
        var list = new List<string>();
        foreach (var raw in s.Split(','))
        {
            string t = raw.Trim();
            if (!Lab4Names.ValidTopic(t))
                throw new AdminError($"\"{t}\" is not a topic name (letters, digits, '-' and '_', 1 to 64 characters)");
            if (!list.Contains(t)) list.Add(t);
        }
        if (list.Count == 0) throw new AdminError("no topics given");
        return list;
    }

    // Prints rows in columns, two spaces between them; the last column is not padded.
    static void Table(List<string[]> rows)
    {
        int cols = rows[0].Length;
        var w = new int[cols];
        foreach (var r in rows) for (int c = 0; c < cols - 1; c++) w[c] = Math.Max(w[c], r[c].Length);
        foreach (var r in rows)
        {
            var sb = new StringBuilder();
            for (int c = 0; c < cols; c++) sb.Append(c < cols - 1 ? r[c].PadRight(w[c] + 2) : r[c]);
            Console.WriteLine(sb.ToString());
        }
    }

    public static int Run(string[] args)
    {
        string tokensFile = Environment.GetEnvironmentVariable("TOKENS_FILE") ?? "tokens.txt";
        string subsFile = Environment.GetEnvironmentVariable("SUBSCRIBERS_FILE") ?? "subscribers.txt";
        string dataDir = "broker-data";
        int i = 0;
        while (i < args.Length && args[i].StartsWith("-"))
        {
            string opt = args[i].TrimStart('-');
            if (i + 1 >= args.Length || (opt != "tokens" && opt != "subscribers" && opt != "data"))
            {
                Console.WriteLine(Usage);
                return 2;
            }
            string value = args[i + 1];
            if (opt == "tokens") tokensFile = value;
            else if (opt == "subscribers") subsFile = value;
            else dataDir = value;
            i += 2;
        }
        var rest = args.Skip(i).ToArray();
        if (rest.Length == 0) { Console.WriteLine(Usage); return 2; }
        try
        {
            if (rest[0] == "topics")
            {
                var stats = Positions.ScanTopics(dataDir);
                var rows = new List<string[]> { new[] { "TOPIC", "MESSAGES", "NEWEST ID" } };
                foreach (var name in stats.Keys.OrderBy(n => n, StringComparer.Ordinal))
                    rows.Add(new[] { name, stats[name].Messages.ToString(), stats[name].Newest.ToString() });
                Table(rows);
                return 0;
            }
            if ((rest[0] != "publishers" && rest[0] != "subscribers") || rest.Length < 2)
            {
                Console.WriteLine(Usage);
                return 2;
            }
            bool isSub = rest[0] == "subscribers";
            string path = isSub ? subsFile : tokensFile;
            int minFields = isSub ? 2 : 3;
            string prefix = isSub ? "sub-" : "tok-";
            var lf = LineFile.Open(path);
            string cmd = rest[1];
            var a = rest.Skip(2).ToArray();
            switch (cmd)
            {
                case "list": return List(lf, minFields, isSub, a.Length > 0 && a[0] == "--full", dataDir);
                case "add": Add(lf, minFields, isSub, prefix, a); break;
                case "remove": Remove(lf, minFields, isSub, dataDir, a); break;
                case "grant":
                case "revoke": Topics(lf, minFields, isSub, cmd, a); break;
                case "rotate": Rotate(lf, minFields, prefix, a); break;
                case "rewind": Rewind(lf, minFields, isSub, dataDir, a); break;
                case "reset": Reset(lf, minFields, isSub, dataDir, a); break;
                default: Console.WriteLine(Usage); return 2;
            }
            return 0;
        }
        catch (Exception e) when (e is AdminError || e is IOException || e is UnauthorizedAccessException)
        {
            Console.WriteLine("error: " + e.Message);
            return 1;
        }
    }

    static int List(LineFile lf, int minFields, bool isSub, bool full, string dataDir)
    {
        var entries = lf.Entries(minFields);
        var stats = Positions.ScanTopics(dataDir);
        var rows = new List<string[]>();
        rows.Add(isSub ? new[] { "ACCOUNT", "TOPICS", "TOKEN", "POSITIONS" } : new[] { "PUBLISHER", "TOPICS", "TOKEN" });
        foreach (var e in entries)
        {
            if (!isSub) { rows.Add(new[] { e.Name, e.TopicText, Mask(e.Token, full) }); continue; }
            string text = "-";
            try
            {
                var m = Positions.All(dataDir, e.Name);
                if (m.Count > 0)
                {
                    var parts = new List<string>();
                    foreach (var t in m.Keys.OrderBy(k => k, StringComparer.Ordinal))
                    {
                        string s = $"{t}:{m[t]}";
                        if (stats.TryGetValue(t, out var st) && st.Newest > m[t]) s += $" ({st.Newest - m[t]} behind)";
                        parts.Add(s);
                    }
                    text = string.Join("  ", parts);
                }
            }
            catch (IOException) { text = "unreadable"; }
            rows.Add(new[] { e.Name, e.TopicText, Mask(e.Token, full), text });
        }
        Table(rows);
        if (entries.Count == 0) Console.WriteLine("(none)");
        return 0;
    }

    static void Add(LineFile lf, int minFields, bool isSub, string prefix, string[] a)
    {
        string kind = isSub ? "account" : "publisher";
        if (a.Length < 1 || (!isSub && a.Length < 2) || a.Length > 3)
            throw new AdminError(isSub ? "usage: subscribers add <name> [<topics>|*] [token]" : "usage: publishers add <name> <topic1,topic2> [token]");
        string name = a[0];
        if (!Lab4Names.Name.IsMatch(name))
            throw new AdminError($"\"{name}\" is not a name (letters, digits, '-' and '_', 1 to 32 characters)");
        var topics = ParseTopics(a.Length >= 2 ? a[1] : "*", isSub);
        string token = null;
        if (a.Length == 3)
        {
            token = a[2];
            if (!Lab4Names.Token.IsMatch(token))
                throw new AdminError("the token must be 8 to 128 characters: letters, digits and . _ ~ + / = -");
        }
        token ??= NewToken(prefix);
        foreach (var e in lf.Entries(minFields))
        {
            if (e.Name == name) throw new AdminError($"{kind} \"{name}\" already exists (use grant, revoke or rotate)");
            if (e.Token == token) throw new AdminError($"that token is already used by \"{e.Name}\"");
        }
        var entry = new Entry { Token = token, Name = name, Topics = topics };
        lf.Lines.Add(entry.LineText);
        lf.Save();
        Console.WriteLine($"Added {kind} {name}, topics {entry.TopicText}\nToken: {token}");
    }

    static void Remove(LineFile lf, int minFields, bool isSub, string dataDir, string[] a)
    {
        if (a.Length != 1) throw new AdminError("usage: remove <name>");
        var found = lf.Find(minFields, a[0]);
        if (found.Count == 0) throw new AdminError($"no such name: \"{a[0]}\"");
        var drop = new HashSet<int>(found.Select(e => e.Line));
        lf.Lines = lf.Lines.Where((l, idx) => !drop.Contains(idx)).ToList();
        lf.Save();
        if (isSub) Positions.Forget(dataDir, a[0], "");
        Console.WriteLine($"Removed {a[0]} ({found.Count} line(s))");
    }

    static void Topics(LineFile lf, int minFields, bool isSub, string cmd, string[] a)
    {
        if (a.Length != 2) throw new AdminError($"usage: {cmd} <name> <topics>");
        var found = lf.Find(minFields, a[0]);
        if (found.Count == 0) throw new AdminError($"no such name: \"{a[0]}\"");
        var topics = ParseTopics(a[1], isSub);
        string summary = "";
        foreach (var e in found)
        {
            List<string> now = null;
            if (cmd == "grant")
            {
                if (topics != null && e.Topics != null) // an explicit list added to an explicit list
                {
                    now = new List<string>(e.Topics);
                    foreach (var t in topics) if (!now.Contains(t)) now.Add(t);
                } // otherwise the result is every topic (null)
            }
            else
            {
                if (e.Topics == null || topics == null)
                    throw new AdminError($"{e.Name} has every topic (*): grant an explicit list first, or remove it");
                now = e.Topics.Where(t => !topics.Contains(t)).ToList();
                if (now.Count == 0) throw new AdminError($"that would leave {e.Name} without topics: use remove");
            }
            e.Topics = now;
            lf.Lines[e.Line] = e.LineText;
            summary = e.TopicText;
        }
        lf.Save();
        Console.WriteLine($"{a[0]} now has topics {summary}");
    }

    static void Rotate(LineFile lf, int minFields, string prefix, string[] a)
    {
        if (a.Length != 1) throw new AdminError("usage: rotate <name>");
        var found = lf.Find(minFields, a[0]);
        if (found.Count == 0) throw new AdminError($"no such name: \"{a[0]}\"");
        var e = found[0];
        e.Token = NewToken(prefix);
        lf.Lines[e.Line] = e.LineText;
        lf.Save();
        Console.WriteLine($"New token for {e.Name}: {e.Token}\n(the old token no longer works)");
    }

    static void Rewind(LineFile lf, int minFields, bool isSub, string dataDir, string[] a)
    {
        if (!isSub || a.Length != 3) throw new AdminError("usage: subscribers rewind <name> <topic> <id>");
        if (lf.Find(minFields, a[0]).Count == 0) throw new AdminError($"no such account: \"{a[0]}\"");
        if (!long.TryParse(a[2], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long id))
            throw new AdminError("the id must be a number, 0 or more");
        if (!Lab4Names.ValidTopic(a[1])) throw new AdminError($"\"{a[1]}\" is not a topic name");
        long newest = Positions.ScanTopics(dataDir).TryGetValue(a[1], out var st) ? st.Newest : 0;
        if (id > newest) throw new AdminError($"topic {a[1]} only has ids up to {newest}");
        Positions.Set(dataDir, a[0], a[1], id, false);
        Console.WriteLine($"{a[0]} will receive the messages of {a[1]} after id {id} at its next subscribe");
    }

    static void Reset(LineFile lf, int minFields, bool isSub, string dataDir, string[] a)
    {
        if (!isSub || a.Length < 1 || a.Length > 2) throw new AdminError("usage: subscribers reset <name> [topic]");
        if (lf.Find(minFields, a[0]).Count == 0) throw new AdminError($"no such account: \"{a[0]}\"");
        Positions.Forget(dataDir, a[0], a.Length == 2 ? a[1] : "");
        Console.WriteLine($"{a[0]}: position forgotten; the next subscribe starts from the newest message");
    }
}
