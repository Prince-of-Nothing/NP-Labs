// Publisher tokens, subscriber accounts, topic ownership and administration: optional
// extensions beyond the assignment. This file is the same in both C# brokers (part1-http
// and part2-grpc).
//
// Tokens and accounts are listed in two files, one entry per line, with no name:
//     <secret> <topic1,topic2>                    the tokens file (publishers)
//     <secret> <topic1,topic2>                    the subscribers file (accounts; * for every topic)
// The holder is known by an identity derived from the stored secret (Secrets.IdentityOf): the owner
// of the topics it creates, the key of an account's positions and the sender of its messages. An
// older line, <secret> <name> <topics>, still works: its name is the identity.
// A token has the form <label>_<secret>, for example grades_9f2c1d7a0b6e4f83. The label says what it is
// for and is not secret; the file keeps it in front of a salted PBKDF2-HMAC-SHA256 hash of the whole
// token, never the token itself:
//     grades_pbkdf2-sha256$600000$<salt, base64>$<key, base64>
// A token without a label, and a line without a label, work as before. A plain-text token from an older
// file keeps working; "broker admin publishers hash" converts it.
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
    public static readonly Regex Label = new("^[A-Za-z0-9-]{1,32}$");
    public static readonly Regex Token = new("^(?:[A-Za-z0-9-]{1,32}_)?[A-Za-z0-9._~+/=-]{8,128}$");
}

// The stored form of a secret (see the comment at the top of this file).
static class Secrets
{
    public const string Prefix = "pbkdf2-sha256$";
    public const int Iterations = 600000; // the OWASP 2023 figure for PBKDF2-HMAC-SHA256
    const int SaltBytes = 16;
    const int KeyBytes = 32;

    // A label before the first underscore names what the secret is for ("grades_..."). It is not secret.
    // Label is "" when there is none, and Rest is the whole string.
    public static (string Label, string Remainder) Split(string stored)
    {
        int i = stored.IndexOf('_');
        if (i > 0 && Lab4Names.Label.IsMatch(stored.Substring(0, i)))
            return (stored.Substring(0, i), stored.Substring(i + 1));
        return ("", stored);
    }

    public static bool IsHashed(string stored) => Split(stored).Remainder.StartsWith(Prefix, StringComparison.Ordinal);

    // The stored form of a token: its hash, with the label in front when it has one. The hash is over the
    // whole token, label included.
    public static string Store(string token)
    {
        string label = Split(token).Label;
        string hash = Hash(token);
        return label == "" ? hash : label + "_" + hash;
    }

    // The identity of a line of the current format: "id-" and 16 hex digits of a SHA-256 over the
    // stored secret. It does not reveal the token, and it changes only when the secret does.
    public static string IdentityOf(string secret) =>
        "id-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("lab4-identity\n" + secret)), 0, 8).ToLowerInvariant();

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
        string rest = Split(stored).Remainder;
        if (!rest.StartsWith(Prefix, StringComparison.Ordinal))
            return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(stored), given);
        string[] parts = rest.Split('$');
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

// One entry of the tokens file or of the subscribers file. Name is the identity (Secrets.IdentityOf),
// or the name of an entry in the older format.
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
            string name, topicList;
            if (p.Length == 2) { name = Secrets.IdentityOf(p[0]); topicList = p[1]; }
            else if (p.Length == 3) { name = p[1]; topicList = p[2]; }
            else { skipped++; continue; }
            var c = new CredLine { Secret = p[0], Name = name };
            if (accounts)
            {
                if (topicList != "*") c.Topics = new HashSet<string>(topicList.Split(','));
            }
            else
            {
                c.Topics = new HashSet<string>();
                foreach (var t in topicList.Split(','))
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

    // OpenRegistration flag: when true, interactive endpoints are enabled.
    public static bool OpenRegistration { get; set; }

    // --- Interactive account registration & login (opt-in via -open-registration) ---

    // Registers a new subscriber account. Returns (token, identity).
    // The token is the plain token (label_secret) shown once; the file stores the hashed form.
    public static (string token, string identity) RegisterSubscriber(
        string subsFile, string password, List<string> topics, Action<string> log)
    {
        if (string.IsNullOrWhiteSpace(password))
            throw new ArgumentException("password required");
        var topicList = topics ?? new List<string>();
        string label = "sub";
        if (topicList.Count > 0 && topicList[0] != "*")
            label = topicList[0];
        else if (topicList.Count > 0 && topicList[0] == "*")
            label = "all";
        string token = label + "_" + password;
        string stored = Secrets.Store(token);
        string identity = Secrets.IdentityOf(stored);

        string topicText = topicList.Count == 0 ? "" : (topicList.Count == 1 && topicList[0] == "*" ? "*" : string.Join(",", topicList));
        string line = stored + " " + topicText + "\n";

        string tmp = subsFile + ".tmp";
        byte[] existing = File.Exists(subsFile) ? File.ReadAllBytes(subsFile) : Array.Empty<byte>();
        byte[] lineBytes = Encoding.UTF8.GetBytes(line);
        byte[] all = new byte[existing.Length + lineBytes.Length];
        Buffer.BlockCopy(existing, 0, all, 0, existing.Length);
        Buffer.BlockCopy(lineBytes, 0, all, existing.Length, lineBytes.Length);
        File.WriteAllBytes(tmp, all);
        File.Move(tmp, subsFile, overwrite: true);

        log($"Registered subscriber identity={identity}");
        return (token, identity);
    }

    // Registers a new publisher token. Returns (token, identity).
    public static (string token, string identity) RegisterPublisher(
        string tokensFile, string password, List<string> topics, Action<string> log)
    {
        if (string.IsNullOrWhiteSpace(password))
            throw new ArgumentException("password required");
        var topicList = topics ?? new List<string>();
        string label = "pub";
        if (topicList.Count > 0 && topicList[0] != "*")
            label = topicList[0];
        else if (topicList.Count > 0 && topicList[0] == "*")
            label = "any";
        string token = label + "_" + password;
        string stored = Secrets.Store(token);
        string identity = Secrets.IdentityOf(stored);

        string topicText = topicList.Count == 0 ? "" : string.Join(",", topicList);
        string line = stored + " " + topicText + "\n";

        string tmp = tokensFile + ".tmp";
        byte[] existing = File.Exists(tokensFile) ? File.ReadAllBytes(tokensFile) : Array.Empty<byte>();
        byte[] lineBytes = Encoding.UTF8.GetBytes(line);
        byte[] all = new byte[existing.Length + lineBytes.Length];
        Buffer.BlockCopy(existing, 0, all, 0, existing.Length);
        Buffer.BlockCopy(lineBytes, 0, all, existing.Length, lineBytes.Length);
        File.WriteAllBytes(tmp, all);
        File.Move(tmp, tokensFile, overwrite: true);

        log($"Registered publisher identity={identity}");
        return (token, identity);
    }

    // Login for a subscriber token. Returns (identity, name, topics, canCreate).
    // topics is a comma-separated string, or null for wildcard (*), canCreate is always false for subscribers.
    public static (string identity, string name, string topics, bool canCreate) LoginSubscriber(
        string subsFile, string token, out bool readable, Action<string> log)
    {
        CredLine info = Lookup(subsFile, token, out readable, log);
        if (!readable || info == null)
            return (null, null, null, false);
        string topics = info.Topics == null ? "*" : string.Join(",", info.Topics.OrderBy(t => t, StringComparer.Ordinal));
        return (info.Name, info.Name, topics, false);
    }

    // Login for a publisher token. Returns (identity, name, topics, canCreate).
    // topics is a comma-separated string (includes "*" if canCreate).
    public static (string identity, string name, string topics, bool canCreate) LoginPublisher(
        string tokensFile, string token, out bool readable, Action<string> log)
    {
        CredLine info = Publishers.Lookup(tokensFile, token, out readable, log);
        if (!readable || info == null)
            return (null, null, null, false);
        var topicList = new List<string>(info.Topics);
        topicList.Sort(StringComparer.Ordinal);
        if (info.Create) topicList.Add("*");
        string topics = string.Join(",", topicList);
        return (info.Name, info.Name, topics, info.Create);
    }

    // --- Subscription management (subscriber side) ---

    // Path for the active subscriptions file of an account.
    public static string SubscriptionsFile(string dataDir, string identity) =>
        Path.Combine(dataDir, ".positions", "subscriptions_" + identity + ".txt");

    // Path for the entered topics file of a publisher.
    public static string EnteredTopicsFile(string dataDir, string identity) =>
        Path.Combine(dataDir, ".positions", "entered_" + identity + ".txt");

    // Lists active subscriptions for an account.
    public static List<string> ListSubscriptions(string dataDir, string identity)
    {
        string file = SubscriptionsFile(dataDir, identity);
        var subs = new List<string>();
        if (File.Exists(file))
        {
            foreach (var line in File.ReadAllLines(file))
            {
                string t = line.Trim();
                if (!string.IsNullOrEmpty(t)) subs.Add(t);
            }
        }
        subs.Sort(StringComparer.Ordinal);
        return subs;
    }

    // Subscribes an account to a topic. Returns true if newly subscribed, false if already.
    public static bool SubscribeAccount(string dataDir, string identity, string topic)
    {
        if (!Lab4Names.ValidTopic(topic))
            throw new ArgumentException("invalid topic name");
        string file = SubscriptionsFile(dataDir, identity);
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        var subs = new HashSet<string>();
        if (File.Exists(file))
        {
            foreach (var line in File.ReadAllLines(file))
            {
                string t = line.Trim();
                if (!string.IsNullOrEmpty(t)) subs.Add(t);
            }
        }
        if (subs.Contains(topic)) return false;
        subs.Add(topic);
        File.WriteAllLines(file, subs.OrderBy(t => t));
        return true;
    }

    // Unsubscribes an account from a topic. Returns true if was subscribed, false if not.
    public static bool UnsubscribeAccount(string dataDir, string identity, string topic)
    {
        string file = SubscriptionsFile(dataDir, identity);
        if (!File.Exists(file)) return false;
        var subs = new HashSet<string>();
        foreach (var line in File.ReadAllLines(file))
        {
            string t = line.Trim();
            if (!string.IsNullOrEmpty(t)) subs.Add(t);
        }
        if (!subs.Contains(topic)) return false;
        subs.Remove(topic);
        File.WriteAllLines(file, subs.OrderBy(t => t));
        return true;
    }

    // --- Publisher topic entry management ---

    // Lists entered topics for a publisher.
    public static List<string> ListEnteredTopics(string dataDir, string identity)
    {
        string file = EnteredTopicsFile(dataDir, identity);
        var entered = new List<string>();
        if (File.Exists(file))
        {
            foreach (var line in File.ReadAllLines(file))
            {
                string t = line.Trim();
                if (!string.IsNullOrEmpty(t)) entered.Add(t);
            }
        }
        entered.Sort(StringComparer.Ordinal);
        return entered;
    }

    // Enters a topic for a publisher. Returns true if newly entered, false if already.
    public static bool EnterTopic(string dataDir, string identity, string topic)
    {
        if (!Lab4Names.ValidTopic(topic))
            throw new ArgumentException("invalid topic name");
        string file = EnteredTopicsFile(dataDir, identity);
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        var entered = new HashSet<string>();
        if (File.Exists(file))
        {
            foreach (var line in File.ReadAllLines(file))
            {
                string t = line.Trim();
                if (!string.IsNullOrEmpty(t)) entered.Add(t);
            }
        }
        if (entered.Contains(topic)) return false;
        entered.Add(topic);
        File.WriteAllLines(file, entered.OrderBy(t => t));
        return true;
    }

    // Leaves a topic for a publisher. Returns true if was entered, false if not.
    public static bool LeaveTopic(string dataDir, string identity, string topic)
    {
        string file = EnteredTopicsFile(dataDir, identity);
        if (!File.Exists(file)) return false;
        var entered = new HashSet<string>();
        foreach (var line in File.ReadAllLines(file))
        {
            string t = line.Trim();
            if (!string.IsNullOrEmpty(t)) entered.Add(t);
        }
        if (!entered.Contains(topic)) return false;
        entered.Remove(topic);
        File.WriteAllLines(file, entered.OrderBy(t => t));
        return true;
    }

    // Checks if a publisher has entered a topic.
    public static bool HasEnteredTopic(string dataDir, string identity, string topic)
    {
        string file = EnteredTopicsFile(dataDir, identity);
        if (!File.Exists(file)) return false;
        foreach (var line in File.ReadAllLines(file))
        {
            if (line.Trim() == topic) return true;
        }
        return false;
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

    // The owner as the folder holds it now: "" when there is none or the file cannot be read. It is
    // read on every use, so an admin change applies at the next publish.
    public static string OwnerOnDisk(string dataDir, string topic)
    {
        try { return LoadOwner(dataDir, topic); }
        catch (IOException) { return ""; }
    }

    // Moves what the broker keeps under one identity to another: the owner of each topic (its owner
    // file) and, for an account, its positions. The admin commands call it when a line gets a new
    // secret (rotate, hash), because the identity is derived from the secret.
    public static void Carry(string dataDir, string from, string to, bool account)
    {
        if (from == to) return;
        if (Directory.Exists(dataDir))
        {
            foreach (string dir in Directory.GetDirectories(dataDir))
            {
                if (!Lab4Names.ValidTopic(Path.GetFileName(dir))) continue;
                string path = Path.Combine(dir, FileName);
                if (!File.Exists(path) || File.ReadAllText(path).Trim() != from) continue;
                string tmp = path + ".tmp";
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    byte[] data = new UTF8Encoding(false).GetBytes(to + "\n");
                    fs.Write(data, 0, data.Length);
                    fs.Flush(true);
                }
                File.Move(tmp, path, overwrite: true);
            }
        }
        if (account) Positions.Move(dataDir, from, to);
    }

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

    // Renames the positions file of an account. Nothing is overwritten: positions that are already
    // kept under the new identity are an error.
    public static void Move(string dataDir, string from, string to)
    {
        lock (posLock)
        {
            if (!File.Exists(PathOf(dataDir, from))) return;
            if (File.Exists(PathOf(dataDir, to))) throw new IOException($"positions for {to} already exist");
            File.Move(PathOf(dataDir, from), PathOf(dataDir, to));
        }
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
  publishers add <topic1,topic2|*> [token]        a random token is made when none is given;
                                                  ""*"" lets the publisher create new topics
  publishers remove <id>                          <id> as list shows it
  publishers grant <id> <topics>                  allow more topics
  publishers revoke <id> <topics>                 allow fewer topics
  publishers rotate <id>                          a new token; the old one stops working
  publishers hash                                 store every plain-text token as a hash, drop names

  Tokens are stored as salted PBKDF2-SHA256 hashes. The token is printed once, when it is made.
  The lines hold no name: the broker knows a holder by an id derived from its stored secret
  (id-...). rotate and hash give it a new id; the topics it owns and its positions move with it.

  subscribers list [--full]                       accounts, topics and stored positions
  subscribers add [<topic1,topic2>|*] [token]     an account (no name); its position is kept by the broker
  subscribers remove <id>                         also forgets its positions
  subscribers grant|revoke|rotate <id> ...        as for publishers
  subscribers rewind <id> <topic> <message-id>    the next subscribe sends the messages after that id
  subscribers reset <id> [topic]                  forget the position: the next subscribe starts from now
  subscribers hash                                store every plain-text secret as a hash, drop names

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

        // The entries: not comments, not blank, with two fields (or three in the older format).
        public List<Entry> Entries(bool isSub)
        {
            var list = new List<Entry>();
            for (int i = 0; i < Lines.Count; i++)
            {
                var p = Lines[i].Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length == 0 || p[0].StartsWith("#")) continue;
                var e = new Entry { Line = i, Token = p[0] };
                string topicField;
                if (p.Length == 2) { topicField = p[1]; e.Identity = Secrets.IdentityOf(e.Token); }
                else if (p.Length == 3) { e.Legacy = true; e.Identity = p[1]; topicField = p[2]; }
                else continue;
                if (!isSub || topicField != "*") e.Topics = topicField.Split(',').ToList();
                list.Add(e);
            }
            return list;
        }

        public List<Entry> Find(bool isSub, string identity) => Entries(isSub).Where(e => e.Identity == identity).ToList();
    }

    class Entry
    {
        public int Line;
        public string Token;    // the stored secret: a hash, or a plain-text token from an older file
        public string Identity; // how the broker knows the holder (Secrets.IdentityOf); the name of an older line
        public bool Legacy;     // the line still has a name (the older format)
        public List<string> Topics; // null: every topic (accounts only)
        public string TopicText => Topics == null ? "*" : string.Join(",", Topics);

        // An older line keeps its name, so its identity does not change when only its topics do.
        public string LineText => Legacy ? $"{Token} {Identity} {TopicText}" : $"{Token} {TopicText}";
    }

    // A random token with the given label: "<label>_" and 32 hex digits.
    static string NewToken(string label)
    {
        return label + "_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
    }

    // The label of a new token: the first topic it is for, or "any" (a publisher) or "all" (an account)
    // when the list starts with "*". Any other character becomes "-".
    static string DefaultLabel(string topicArg, bool isSub)
    {
        string first = topicArg.Split(',')[0].Trim();
        if (first == "" || first == "*") return isSub ? "all" : "any";
        var sb = new StringBuilder();
        foreach (char c in first)
        {
            if (sb.Length == 32) break;
            sb.Append(char.IsAsciiLetterOrDigit(c) || c == '-' ? c : '-');
        }
        return sb.ToString();
    }

    // What the list shows of a stored secret: a hash is "hashed"; a plain-text token is masked.
    static string ShownToken(string stored, bool full)
    {
        if (Secrets.IsHashed(stored))
        {
            string label = Secrets.Split(stored).Label;
            return label == "" ? "hashed" : label + "_hashed";
        }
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
            var lf = LineFile.Open(path);
            string cmd = rest[1];
            var a = rest.Skip(2).ToArray();
            switch (cmd)
            {
                case "list": return List(lf, isSub, a.Length > 0 && a[0] == "--full", dataDir);
                case "add": Add(lf, isSub, a); break;
                case "remove": Remove(lf, isSub, dataDir, a); break;
                case "grant":
                case "revoke": Topics(lf, isSub, cmd, a); break;
                case "rotate": Rotate(lf, isSub, dataDir, a); break;
                case "hash": Hash(lf, isSub, dataDir); break;
                case "rewind": Rewind(lf, isSub, dataDir, a); break;
                case "reset": Reset(lf, isSub, dataDir, a); break;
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

    static int List(LineFile lf, bool isSub, bool full, string dataDir)
    {
        var entries = lf.Entries(isSub);
        var stats = Positions.ScanTopics(dataDir);
        var rows = new List<string[]>();
        rows.Add(isSub ? new[] { "ACCOUNT", "TOPICS", "TOKEN", "POSITIONS" } : new[] { "PUBLISHER", "TOPICS", "TOKEN" });
        foreach (var e in entries)
        {
            if (!isSub) { rows.Add(new[] { e.Identity, e.TopicText, ShownToken(e.Token, full) }); continue; }
            string text = "-";
            try
            {
                var m = Positions.All(dataDir, e.Identity);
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
            rows.Add(new[] { e.Identity, e.TopicText, ShownToken(e.Token, full), text });
        }
        Table(rows);
        if (entries.Count == 0) Console.WriteLine("(none)");
        int legacy = entries.Count(e => e.Legacy);
        if (legacy > 0)
            Console.WriteLine($"{legacy} line(s) still hold a name (the older format). \"broker admin {(isSub ? "subscribers" : "publishers")} hash\" moves them to the current format.");
        return 0;
    }

    static void Add(LineFile lf, bool isSub, string[] a)
    {
        string kind = isSub ? "account" : "publisher";
        string usage = isSub ? "usage: subscribers add [<topic1,topic2>|*] [token]" : "usage: publishers add <topic1,topic2|*> [token]";
        if (a.Length > 2 || (!isSub && a.Length < 1)) throw new AdminError(usage);
        var topics = ParseTopics(a.Length >= 1 ? a[0] : "*", isSub);
        string token = null;
        if (a.Length == 2)
        {
            token = a[1];
            if (!Lab4Names.Token.IsMatch(token))
                throw new AdminError("the token is <label>_<secret> or <secret>: the label is 1 to 32 letters, digits or -; the secret is 8 to 128 characters of letters, digits and . ~ + / = -");
        }
        token ??= NewToken(DefaultLabel(a.Length >= 1 ? a[0] : "*", isSub));
        foreach (var e in lf.Entries(isSub))
            if (Secrets.Matches(e.Token, token)) throw new AdminError($"that token is already used by {e.Identity}");
        string stored = Secrets.Store(token);
        var entry = new Entry { Token = stored, Topics = topics };
        lf.Lines.Add(entry.LineText);
        lf.Save();
        Console.WriteLine($"Added {kind} {Secrets.IdentityOf(stored)}, topics {entry.TopicText}\nToken: {token}\n(the token is stored as a hash; it is shown only now)");
    }

    static void Remove(LineFile lf, bool isSub, string dataDir, string[] a)
    {
        if (a.Length != 1) throw new AdminError("usage: remove <id>");
        var found = lf.Find(isSub, a[0]);
        if (found.Count == 0) throw new AdminError($"no such id: \"{a[0]}\" (see list)");
        var drop = new HashSet<int>(found.Select(e => e.Line));
        lf.Lines = lf.Lines.Where((l, idx) => !drop.Contains(idx)).ToList();
        lf.Save();
        if (isSub) Positions.Forget(dataDir, a[0], "");
        Console.WriteLine($"Removed {a[0]} ({found.Count} line(s))");
    }

    static void Topics(LineFile lf, bool isSub, string cmd, string[] a)
    {
        if (a.Length != 2) throw new AdminError($"usage: {cmd} <id> <topics>");
        var found = lf.Find(isSub, a[0]);
        if (found.Count == 0) throw new AdminError($"no such id: \"{a[0]}\" (see list)");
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
                    throw new AdminError($"{e.Identity} has every topic (*): grant an explicit list first, or remove it");
                now = e.Topics.Where(t => !topics.Contains(t)).ToList();
                if (now.Count == 0) throw new AdminError($"that would leave {e.Identity} without topics: use remove");
            }
            e.Topics = now;
            lf.Lines[e.Line] = e.LineText;
            summary = e.TopicText;
        }
        lf.Save();
        Console.WriteLine($"{a[0]} now has topics {summary}");
    }

    // A new token gives the line a new identity, so the topics it owns and the positions of an
    // account move to it (Ownership.Carry in Accounts.cs).
    static void Rotate(LineFile lf, bool isSub, string dataDir, string[] a)
    {
        if (a.Length != 1) throw new AdminError("usage: rotate <id>");
        var found = lf.Find(isSub, a[0]);
        if (found.Count == 0) throw new AdminError($"no such id: \"{a[0]}\" (see list)");
        var e = found[0];
        string from = e.Identity;
        // a new token keeps the label of the old one
        string label = Secrets.Split(e.Token).Label;
        if (label == "") label = DefaultLabel(e.TopicText, isSub);
        string token = NewToken(label);
        e.Token = Secrets.Store(token);
        e.Legacy = false;
        lf.Lines[e.Line] = e.LineText;
        lf.Save();
        string to = Secrets.IdentityOf(e.Token);
        Ownership.Carry(dataDir, from, to, isSub);
        Console.WriteLine($"New token. The identity is now {to} (topics and positions moved with it)\nToken: {token}\n(the token is stored as a hash; the old token no longer works)");
    }

    // Stores every plain-text secret as a hash and drops the names of lines in the older format.
    // The token itself does not change, so clients keep working. The identity follows the secret,
    // so what the broker keeps under the old identity moves to the new one.
    static void Hash(LineFile lf, bool isSub, string dataDir)
    {
        int converted = 0, renamed = 0;
        var moves = new List<(string From, string To)>();
        foreach (var e in lf.Entries(isSub))
        {
            if (Secrets.IsHashed(e.Token) && !e.Legacy) continue;
            string from = e.Identity;
            if (!Secrets.IsHashed(e.Token)) { e.Token = Secrets.Store(e.Token); converted++; }
            if (e.Legacy) renamed++;
            e.Legacy = false;
            lf.Lines[e.Line] = e.LineText;
            string to = Secrets.IdentityOf(e.Token);
            if (to != from) moves.Add((from, to));
        }
        if (converted == 0 && renamed == 0) { Console.WriteLine("nothing to convert"); return; }
        lf.Save();
        foreach (var m in moves) Ownership.Carry(dataDir, m.From, m.To, isSub);
        Console.WriteLine($"{converted} {(isSub ? "subscriber secret(s)" : "publisher token(s)")} stored as hashes; {renamed} name(s) removed from the lines");
        foreach (var m in moves) Console.WriteLine($"  {m.From} is now {m.To}");
    }

    static void Rewind(LineFile lf, bool isSub, string dataDir, string[] a)
    {
        if (!isSub || a.Length != 3) throw new AdminError("usage: subscribers rewind <id> <topic> <message-id>");
        if (lf.Find(isSub, a[0]).Count == 0) throw new AdminError($"no such account: \"{a[0]}\" (see list)");
        if (!long.TryParse(a[2], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long id) || id < 0)
            throw new AdminError("the message id must be a number, 0 or more");
        if (!Lab4Names.ValidTopic(a[1])) throw new AdminError($"\"{a[1]}\" is not a topic name");
        long newest = Positions.ScanTopics(dataDir).TryGetValue(a[1], out var st) ? st.Newest : 0;
        if (id > newest) throw new AdminError($"topic {a[1]} only has ids up to {newest}");
        Positions.Set(dataDir, a[0], a[1], id, false);
        Console.WriteLine($"{a[0]} will receive the messages of {a[1]} after id {id} at its next subscribe");
    }

    static void Reset(LineFile lf, bool isSub, string dataDir, string[] a)
    {
        if (!isSub || a.Length < 1 || a.Length > 2) throw new AdminError("usage: subscribers reset <id> [topic]");
        if (lf.Find(isSub, a[0]).Count == 0) throw new AdminError($"no such account: \"{a[0]}\" (see list)");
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
