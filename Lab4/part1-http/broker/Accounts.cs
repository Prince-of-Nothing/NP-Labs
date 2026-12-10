// Publisher tokens, subscriber accounts, topic ownership and administration: optional
// extensions beyond the assignment. This file is the same in both C# brokers (part1-http
// and part2-grpc).
//
// Tokens and accounts are listed in two files, one entry per line:
//     <secret> <publisher> <topic1,topic2>        the tokens file (publishers)
//     <secret> <account> <topic1,topic2>          the subscribers file (accounts; * for every topic)
// The secret is stored as a salted PBKDF2-HMAC-SHA256 hash, never as the token itself:
//     pbkdf2-sha256$600000$<salt, base64>$<key, base64>
// A plain-text token from an older file keeps working; "broker admin publishers hash" converts it.
// In a publisher's list "*" means: may create topics that do not exist yet (see Ownership).
// The files are read again at every use, so an edit takes effect without a restart.
//
// A subscriber that presents an account token gets, in addition, the messages it missed: the
// broker keeps, per account and topic, the id of the last message the subscriber acknowledged,
// and sends every later message first when the account subscribes again. The position lives on
// the broker (broker-data/.positions/<account>.json), so the subscriber needs no file.
//
// "broker admin ..." (AdminCli below) edits the tokens file, the subscribers file and the
// positions; it needs no network interface.

using System;
using System.Collections.Generic;
using System.Globalization;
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

// The stored form of a secret (see the comment at the top of this file).
static class Secrets
{
    public const string Prefix = "pbkdf2-sha256$";
    public const int Iterations = 600000; // the OWASP 2023 figure for PBKDF2-HMAC-SHA256
    const int SaltBytes = 16;
    const int KeyBytes = 32;

    public static bool IsHashed(string stored) => stored.StartsWith(Prefix, StringComparison.Ordinal);

    // A new random salt, then PBKDF2.
    public static string Hash(string secret)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(SaltBytes);
        byte[] key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(secret), salt, Iterations, HashAlgorithmName.SHA256, KeyBytes);
        return $"{Prefix}{Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(key)}";
    }

    // A plain-text secret is compared as it is. A hash is derived again from the presented token
    // with the stored salt and iteration count; the keys are compared in constant time. A malformed
    // hash never matches.
    public static bool Matches(string stored, string presented)
    {
        byte[] given = Encoding.UTF8.GetBytes(presented);
        if (!IsHashed(stored))
            return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(stored), given);
        string[] parts = stored.Split('$');
        if (parts.Length != 4) return false;
        if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int iter) || iter < 1000 || iter > 10000000)
            return false;
        try
        {
            byte[] salt = Convert.FromBase64String(parts[2]);
            byte[] want = Convert.FromBase64String(parts[3]);
            if (salt.Length == 0 || want.Length == 0) return false;
            byte[] key = Rfc2898DeriveBytes.Pbkdf2(given, salt, iter, HashAlgorithmName.SHA256, want.Length);
            return CryptographicOperations.FixedTimeEquals(key, want);
        }
        catch (FormatException) { return false; }
    }
}

// One entry of the tokens file (Name = the publisher) or of the subscribers file (Name = the account).
class CredLine
{
    public string Secret;
    public string Name;
    public HashSet<string> Topics; // topics by name; for an account null means every topic
    public bool Create;            // a publisher whose list has "*": may create topics
}

// Remembers which entry each presented token matched in one version of a file. Hashing takes
// about 70 ms, so each token is hashed once per version; the cache is emptied as soon as the file
// changes, so an edit, a rotation or a removal takes effect at the next use.
class CredCache
{
    public readonly object Lock = new();
    public string State = "";
    public Dictionary<string, CredLine> Verified = new();
}

static class CredFiles
{
    // Reads the text of one file. Returns the entries in file order and the number of malformed lines.
    public static List<CredLine> Parse(string text, bool accounts, out int skipped)
    {
        var list = new List<CredLine>();
        skipped = 0;
        foreach (var line in text.Split('\n'))
        {
            var p = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (p.Length == 0 || p[0].StartsWith("#")) continue; // blank lines and comments
            if (p.Length < (accounts ? 2 : 3)) { skipped++; continue; }
            var c = new CredLine { Secret = p[0], Name = p[1] };
            if (accounts)
            {
                if (p.Length >= 3 && p[2] != "*") c.Topics = new HashSet<string>(p[2].Split(','));
            }
            else
            {
                c.Topics = new HashSet<string>();
                foreach (var t in p[2].Split(','))
                {
                    if (t == "*") c.Create = true;
                    else if (t.Length > 0) c.Topics.Add(t);
                }
            }
            list.Add(c);
        }
        return list;
    }

    // Finds the entry of a token in a file. readable is false when the file cannot be read at all.
    // A change of the file, or of whether it can be read, is written to the log once.
    public static CredLine Lookup(string file, bool accounts, CredCache cache, string token, out bool readable, Action<string> log)
    {
        string abs = Path.GetFullPath(file);
        string label = accounts ? "Subscribers file" : "Tokens file";
        string text;
        try { text = File.ReadAllText(file); }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            readable = false;
            string unreadable = "unreadable:" + e.Message;
            lock (cache.Lock)
            {
                if (unreadable != cache.State)
                {
                    cache.State = unreadable;
                    cache.Verified = new Dictionary<string, CredLine>();
                    if (accounts && (e is FileNotFoundException || e is DirectoryNotFoundException))
                        log($"Subscribers file {abs} does not exist: subscriber accounts are off until it is created");
                    else
                        log($"{label} cannot be read: {abs} ({e.Message}). Publishes are refused until it can be read.");
                }
            }
            return null;
        }
        readable = true;
        var lines = Parse(text, accounts, out int skipped);
        int plain = lines.Count(l => !Secrets.IsHashed(l.Secret));
        string state = "loaded:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        lock (cache.Lock)
        {
            if (state != cache.State)
            {
                cache.State = state;
                cache.Verified = new Dictionary<string, CredLine>();
                log($"{label} loaded: {abs} ({lines.Count} entries, {plain} in plain text, {skipped} lines skipped)");
                if (plain > 0)
                    log($"WARN {plain} plain-text token(s) in {abs}: run \"broker admin {(accounts ? "subscribers" : "publishers")} hash\" to store them hashed");
            }
            if (cache.Verified.TryGetValue(key, out var known)) return known;
        }
        foreach (var l in lines)
        {
            if (!Secrets.Matches(l.Secret, token)) continue;
            lock (cache.Lock)
                if (cache.State == state) cache.Verified[key] = l;
            return l;
        }
        return null;
    }
}

static class Publishers
{
    static readonly CredCache cache = new();

    // The publisher of a token in the tokens file (null when the token is not in the file).
    public static CredLine Lookup(string tokensFile, string token, out bool readable, Action<string> log) =>
        CredFiles.Lookup(tokensFile, false, cache, token, out readable, log);
}

static class Accounts
{
    static readonly CredCache cache = new();

    // The account of a token in the subscribers file (null when the token is not in the file).
    public static CredLine Lookup(string subsFile, string token, out bool readable, Action<string> log) =>
        CredFiles.Lookup(subsFile, true, cache, token, out readable, log);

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

// What a token may do with a topic.
enum Access { Denied, Allowed, Create }

// Topic creation and ownership: a topic is created by its first publish. Its name may be
// listed in the publisher's line, in which case it has no owner (as in the assignment). Or the
// publisher's line lists "*": the topic may be any new name, and the publisher that creates it
// becomes its owner. The owner is written to broker-data/<topic>/owner.txt, so it survives a
// restart. For a topic that exists, the token must be listed for it or belong to its owner.
static class Ownership
{
    public const string FileName = "owner.txt";

    // The decision. It changes nothing: owner is the topic's owner ("" for none) and exists
    // tells whether the topic exists (it has an owner or a folder).
    public static Access Decide(CredLine token, string topic, string owner, bool exists)
    {
        if (!Lab4Names.ValidTopic(topic)) return Access.Denied;
        if (exists)
            return token.Topics.Contains(topic) || (owner != "" && owner == token.Name) ? Access.Allowed : Access.Denied;
        if (token.Topics.Contains(topic)) return Access.Allowed;
        return token.Create ? Access.Create : Access.Denied;
    }

    public static bool FolderExists(string dataDir, string topic) => Directory.Exists(Path.Combine(dataDir, topic));

    // The owner of a topic from its folder: "" when there is none. Throws IOException when the file is
    // unreadable or does not hold a publisher name.
    public static string LoadOwner(string dataDir, string topic)
    {
        string path = Path.Combine(dataDir, topic, FileName);
        if (!File.Exists(path)) return "";
        string owner = File.ReadAllText(path).Trim();
        if (!Lab4Names.Name.IsMatch(owner)) throw new IOException($"{FileName} holds \"{owner}\", which is not a publisher name");
        return owner;
    }

    // Makes the folder and the owner file. Throws TopicTakenException when the folder already exists.
    // Nothing is left behind when the owner file cannot be written.
    public static void Create(string dataDir, string topic, string publisher)
    {
        string dir = Path.Combine(dataDir, topic);
        Directory.CreateDirectory(dataDir);
        if (Directory.Exists(dir)) throw new TopicTakenException();
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, FileName);
            string tmp = path + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                byte[] data = new UTF8Encoding(false).GetBytes(publisher + "\n");
                fs.Write(data, 0, data.Length);
                fs.Flush(true);
            }
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception)
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
            throw;
        }
    }
}

class TopicTakenException : Exception { public TopicTakenException() : base("the topic belongs to another publisher") { } }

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

    // The position an account continues from on a topic, stored (see the Go broker's continueFrom).
    // The first login of an account (no positions file yet) starts every topic that exists at that
    // moment from its newest id. A topic with no position for an account that has logged in before
    // (created while the account was away, or granted later) is read from its first message, id 0.
    public static long ContinueFrom(string dataDir, string account, string topic, IEnumerable<string> topics, Func<string, long> newestOf)
    {
        lock (posLock)
        {
            var m = Load(dataDir, account);
            if (m.TryGetValue(topic, out long have)) return have;
            if (!File.Exists(PathOf(dataDir, account)))
            {
                foreach (var t in topics) m[t] = newestOf(t);
                if (!m.ContainsKey(topic)) m[topic] = newestOf(topic);
            }
            else m[topic] = 0;
            Save(dataDir, account, m);
            return m[topic];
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
    public static Dictionary<string, (int Messages, long Newest, string Owner)> ScanTopics(string dataDir)
    {
        var result = new Dictionary<string, (int Messages, long Newest, string Owner)>();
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
            string owner = "";
            try
            {
                owner = Ownership.LoadOwner(dataDir, name);
            }
            catch (IOException) { }
            result[name] = (ids.Count, newest, owner);
        }
        return result;
    }
}

static class AdminCli
{
    const string Usage = @"Administration (edits the files the broker reads; works while the broker runs)

  broker admin [--tokens FILE] [--subscribers FILE] [--data DIR] <group> <command> [arguments]

  publishers list [--full]
  publishers add <name> <topic1,topic2|*> [token] a random token is made when none is given;
                                                  ""*"" lets the publisher create new topics
  publishers remove <name>
  publishers grant <name> <topics>                allow more topics
  publishers revoke <name> <topics>               allow fewer topics
  publishers rotate <name>                        a new token; the old one stops working
  publishers hash                                 store every plain-text token as a hash

  Tokens are stored as salted PBKDF2-SHA256 hashes. The token is printed once, when it is made.

  subscribers list [--full]                       accounts, topics and stored positions
  subscribers add <name> [<topics>|*] [token]     an account: its position is kept by the broker
  subscribers remove <name>                       also forgets its positions
  subscribers grant|revoke|rotate <name> ...      as for publishers
  subscribers rewind <name> <topic> <id>          the next subscribe sends the messages after <id>
  subscribers reset <name> [topic]                forget the position: the next subscribe starts from now
  subscribers hash                                store every plain-text secret as a hash

  topics                                          the topics on disk: messages, newest id and owner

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

        // minFields is 3 for publishers (a list that may hold "*") and 2 for accounts (a lone "*" is every topic).
        public List<Entry> Entries(int minFields)
        {
            var list = new List<Entry>();
            for (int i = 0; i < Lines.Count; i++)
            {
                var p = Lines[i].Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length < minFields || p[0].StartsWith("#")) continue;
                var e = new Entry { Line = i, Token = p[0], Name = p[1] };
                if (p.Length >= 3 && (minFields == 3 || p[2] != "*")) e.Topics = p[2].Split(',').ToList();
                list.Add(e);
            }
            return list;
        }

        public List<Entry> Find(int minFields, string name) => Entries(minFields).Where(e => e.Name == name).ToList();
    }

    class Entry
    {
        public int Line;
        public string Token, Name; // Token is the stored secret: a hash, or a plain-text token from an older file
        public List<string> Topics; // null: every topic (accounts only)
        public string TopicText => Topics == null ? "*" : string.Join(",", Topics);
        public string LineText => $"{Token} {Name} {TopicText}";
    }

    static string NewToken(string prefix)
    {
        return prefix + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
    }

    // What the list shows of a stored secret: a hash is "hashed"; a plain-text token is masked.
    static string ShownToken(string stored, bool full)
    {
        if (Secrets.IsHashed(stored)) return "hashed";
        return (full || stored.Length <= 8 ? stored : stored.Substring(0, 8) + "...") + " (plain text)";
    }

    // "grades,news" checked and without duplicates. For an account (isSub) a lone "*" is every topic,
    // which is returned as null. For a publisher "*" may be one of the items: it lets it create topics.
    static List<string> ParseTopics(string s, bool isSub)
    {
        if (s == "*" && isSub) return null;
        var list = new List<string>();
        foreach (var raw in s.Split(','))
        {
            string t = raw.Trim();
            if (t == "*" && !isSub)
            {
                if (!list.Contains(t)) list.Add(t);
                continue;
            }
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
                var rows = new List<string[]> { new[] { "TOPIC", "MESSAGES", "NEWEST ID", "OWNER" } };
                foreach (var name in stats.Keys.OrderBy(n => n, StringComparer.Ordinal))
                    rows.Add(new[] { name, stats[name].Messages.ToString(), stats[name].Newest.ToString(),
                                     stats[name].Owner == "" ? "-" : stats[name].Owner });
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
                case "hash": Hash(lf, minFields, isSub); break;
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
            if (!isSub) { rows.Add(new[] { e.Name, e.TopicText, ShownToken(e.Token, full) }); continue; }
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
            rows.Add(new[] { e.Name, e.TopicText, ShownToken(e.Token, full), text });
        }
        Table(rows);
        if (entries.Count == 0) Console.WriteLine("(none)");
        return 0;
    }

    static void Add(LineFile lf, int minFields, bool isSub, string prefix, string[] a)
    {
        string kind = isSub ? "account" : "publisher";
        if (a.Length < 1 || (!isSub && a.Length < 2) || a.Length > 3)
            throw new AdminError(isSub ? "usage: subscribers add <name> [<topics>|*] [token]" : "usage: publishers add <name> <topic1,topic2|*> [token]");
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
            if (Secrets.Matches(e.Token, token)) throw new AdminError($"that token is already used by \"{e.Name}\"");
        }
        var entry = new Entry { Token = Secrets.Hash(token), Name = name, Topics = topics };
        lf.Lines.Add(entry.LineText);
        lf.Save();
        Console.WriteLine($"Added {kind} {name}, topics {entry.TopicText}\nToken: {token}\n(the token is stored as a hash; it is shown only now)");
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
        string token = NewToken(prefix);
        e.Token = Secrets.Hash(token);
        lf.Lines[e.Line] = e.LineText;
        lf.Save();
        Console.WriteLine($"New token for {e.Name}: {token}\n(the token is stored as a hash; the old token no longer works)");
    }

    // Stores every plain-text secret of the file as a hash. The token itself does not change, so
    // clients keep working.
    static void Hash(LineFile lf, int minFields, bool isSub)
    {
        int n = 0;
        foreach (var e in lf.Entries(minFields))
        {
            if (Secrets.IsHashed(e.Token)) continue;
            e.Token = Secrets.Hash(e.Token);
            lf.Lines[e.Line] = e.LineText;
            n++;
        }
        if (n > 0) lf.Save();
        Console.WriteLine($"{n} {(isSub ? "subscriber secret(s)" : "publisher token(s)")} stored as hashes");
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
        if (a.Length == 1)
        {
            // every position is forgotten: the next login starts every topic from its newest message
            Positions.Forget(dataDir, a[0], "");
            Console.WriteLine($"{a[0]}: positions forgotten; the next login starts every topic from its newest message");
            return;
        }
        // one topic: its position moves to the newest message now
        if (!Lab4Names.ValidTopic(a[1])) throw new AdminError($"\"{a[1]}\" is not a topic name");
        long newest = Positions.ScanTopics(dataDir).TryGetValue(a[1], out var st) ? st.Newest : 0;
        Positions.Set(dataDir, a[0], a[1], newest, false);
        Console.WriteLine($"{a[0]}: {a[1]} starts after id {newest} at the next subscribe (the newest message now)");
    }
}
