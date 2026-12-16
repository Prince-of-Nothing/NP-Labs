using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

// Accounts of the interactive clients (an extension beyond the lab; the lab's endpoints do not use them).
// A publisher or a subscriber registers once with a name and a password. Names are unique across both
// roles. Passwords and topic passwords are stored as PBKDF2 hashes in the shared database (Db.cs), so both
// brokers of the data folder know the same accounts. A login gives a session token, kept in memory: after a
// broker restart the client logs in again by itself. A subscriber's position per topic (the newest id it has
// acknowledged) and a publisher's authenticated topics are stored in the database too. This file is the same
// in both brokers.
static class Users
{
    public const string Publisher = "publisher";
    public const string Subscriber = "subscriber";

    public enum Result { Ok, Exists, NotFound, Wrong, Failed }

    public class Session
    {
        public string Name = "";
        public string Role = "";
    }

    // accounts.json as earlier versions wrote it. It is read once, to import it into the database.
    class LegacyStore
    {
        public Dictionary<string, LegacyAccount> Accounts { get; set; } = new();
        public Dictionary<string, LegacySecret> Topics { get; set; } = new();
    }
    class LegacyAccount
    {
        public string Role { get; set; } = "";
        public string Salt { get; set; } = "";
        public string Hash { get; set; } = "";
        public Dictionary<string, long> Subscriptions { get; set; } = new();
        public List<string> Authenticated { get; set; } = new();
    }
    class LegacySecret
    {
        public string Salt { get; set; } = "";
        public string Hash { get; set; } = "";
    }

    const int Iterations = 100_000;
    // the session tokens of this broker; guarded by Db.Gate
    static readonly Dictionary<string, Session> sessions = new();

    // Opens the shared database in the data folder. When the database has no accounts yet and the folder holds an
    // accounts.json from before it, that file is imported (once). Throws when the database or the file cannot be
    // read: the broker must not start then. Returns true when accounts.json was imported.
    public static bool Init(string dataDir)
    {
        Db.Open(dataDir);
        string legacyPath = Path.Combine(dataDir, "accounts.json");
        // Once the database has accounts, accounts.json is not read at all (a damaged leftover does no harm then).
        if (!File.Exists(legacyPath) || Db.CountAccounts() > 0) return false;
        var legacy = JsonSerializer.Deserialize<LegacyStore>(File.ReadAllText(legacyPath)) ?? new LegacyStore();
        lock (Db.Gate)
        {
            bool imported = false;
            bool ok = Db.InTransaction(() =>
            {
                using (var count = Db.Cmd("SELECT COUNT(*) FROM accounts"))
                    if (Convert.ToInt64(count.ExecuteScalar()) > 0) return true;
                foreach (var (name, account) in legacy.Accounts)
                {
                    Exec("INSERT OR IGNORE INTO accounts (name, role, salt, hash) VALUES ($name, $role, $salt, $hash)",
                        ("$name", name), ("$role", account.Role), ("$salt", account.Salt), ("$hash", account.Hash));
                    foreach (var (topic, position) in account.Subscriptions)
                        Exec("INSERT OR IGNORE INTO subscriptions (account, topic, position) VALUES ($account, $topic, $position)",
                            ("$account", name), ("$topic", topic), ("$position", position));
                    foreach (string topic in account.Authenticated)
                        Exec("INSERT OR IGNORE INTO authenticated (account, topic) VALUES ($account, $topic)",
                            ("$account", name), ("$topic", topic));
                }
                foreach (var (topic, secret) in legacy.Topics)
                    Exec("INSERT OR IGNORE INTO topic_secrets (topic, salt, hash) VALUES ($topic, $salt, $hash)",
                        ("$topic", topic), ("$salt", secret.Salt), ("$hash", secret.Hash));
                imported = true;
                return true;
            });
            if (!ok) throw new IOException("accounts.json could not be imported into " + Db.FileName);
            return imported;
        }
    }

    public static bool ValidName(string name) =>
        name.Length is >= 1 and <= 32 && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_' || c == '-');

    public static bool ValidPassword(string password) => password.Length is >= 1 and <= 200;

    static int Exec(string sql, params (string Name, object Value)[] args)
    {
        using var cmd = Db.Cmd(sql, args);
        return cmd.ExecuteNonQuery();
    }

    static object Scalar(string sql, params (string Name, object Value)[] args)
    {
        using var cmd = Db.Cmd(sql, args);
        return cmd.ExecuteScalar();
    }

    static string NewSalt() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));

    static string HashOf(string password, string salt) =>
        Convert.ToBase64String(Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromBase64String(salt), Iterations, HashAlgorithmName.SHA256, 32));

    static bool Matches(string password, string salt, string hash) =>
        CryptographicOperations.FixedTimeEquals(Convert.FromBase64String(HashOf(password, salt)), Convert.FromBase64String(hash));

    // The caller holds Db.Gate.
    static string OpenSession(string name, string role)
    {
        string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        sessions[token] = new Session { Name = name, Role = role };
        return token;
    }

    public static Result Register(string name, string password, string role, out string token)
    {
        token = null;
        lock (Db.Gate)
        {
            try
            {
                string salt = NewSalt();
                // INSERT OR IGNORE: a name that is taken, also by the other broker just now, changes nothing
                if (Exec("INSERT OR IGNORE INTO accounts (name, role, salt, hash) VALUES ($name, $role, $salt, $hash)",
                        ("$name", name), ("$role", role), ("$salt", salt), ("$hash", HashOf(password, salt))) == 0)
                    return Result.Exists;
                token = OpenSession(name, role);
                return Result.Ok;
            }
            catch (SqliteException) { return Result.Failed; }
        }
    }

    public static Result Login(string name, string password, out string token, out string role)
    {
        token = null;
        role = null;
        lock (Db.Gate)
        {
            try
            {
                string storedRole, salt, hash;
                using (var cmd = Db.Cmd("SELECT role, salt, hash FROM accounts WHERE name = $name", ("$name", name)))
                using (var reader = cmd.ExecuteReader())
                {
                    if (!reader.Read()) return Result.Wrong;
                    storedRole = reader.GetString(0);
                    salt = reader.GetString(1);
                    hash = reader.GetString(2);
                }
                if (!Matches(password, salt, hash)) return Result.Wrong;
                role = storedRole;
                token = OpenSession(name, role);
                return Result.Ok;
            }
            catch (SqliteException) { return Result.Failed; }
        }
    }

    public static Session SessionOf(string token)
    {
        if (string.IsNullOrEmpty(token)) return null;
        lock (Db.Gate) return sessions.TryGetValue(token, out var session) ? session : null;
    }

    // Records the password of a new topic. Exists when the topic already has one.
    public static Result AddTopic(string topic, string password)
    {
        lock (Db.Gate)
        {
            try
            {
                string salt = NewSalt();
                return Exec("INSERT OR IGNORE INTO topic_secrets (topic, salt, hash) VALUES ($topic, $salt, $hash)",
                        ("$topic", topic), ("$salt", salt), ("$hash", HashOf(password, salt))) == 0
                    ? Result.Exists
                    : Result.Ok;
            }
            catch (SqliteException) { return Result.Failed; }
        }
    }

    // Undoes AddTopic when the topic could not be made.
    public static void RemoveTopic(string topic)
    {
        lock (Db.Gate)
        {
            try { Exec("DELETE FROM topic_secrets WHERE topic = $topic", ("$topic", topic)); }
            catch (SqliteException) { }
        }
    }

    // A publisher may publish to a topic once it has given the topic's password (its creator has it already).
    // The authenticated topics are stored, so they survive a broker restart.
    public static Result Authenticate(Session session, string topic, string password)
    {
        lock (Db.Gate)
        {
            try
            {
                string salt, hash;
                using (var cmd = Db.Cmd("SELECT salt, hash FROM topic_secrets WHERE topic = $topic", ("$topic", topic)))
                using (var reader = cmd.ExecuteReader())
                {
                    if (!reader.Read()) return Result.NotFound;
                    salt = reader.GetString(0);
                    hash = reader.GetString(1);
                }
                if (!Matches(password, salt, hash)) return Result.Wrong;
                return Grant(session, topic);
            }
            catch (SqliteException) { return Result.Failed; }
        }
    }

    public static Result Authorize(Session session, string topic)
    {
        lock (Db.Gate) return Grant(session, topic);
    }

    public static bool IsAuthorized(Session session, string topic)
    {
        lock (Db.Gate)
            return Convert.ToInt64(Scalar("SELECT COUNT(*) FROM authenticated WHERE account = $account AND topic = $topic",
                ("$account", session.Name), ("$topic", topic))) > 0;
    }

    // The caller holds Db.Gate.
    static Result Grant(Session session, string topic)
    {
        try
        {
            Exec("INSERT OR IGNORE INTO authenticated (account, topic) VALUES ($account, $topic)",
                ("$account", session.Name), ("$topic", topic));
            return Result.Ok;
        }
        catch (SqliteException) { return Result.Failed; }
    }

    // Starts following a topic. The position is the newest id at that moment, so the subscriber gets the
    // messages published from now on. Following a topic that is already followed changes nothing.
    public static Result Follow(string name, string topic, long newest)
    {
        lock (Db.Gate)
        {
            try
            {
                Exec("INSERT OR IGNORE INTO subscriptions (account, topic, position) VALUES ($account, $topic, $position)",
                    ("$account", name), ("$topic", topic), ("$position", newest));
                return Result.Ok;
            }
            catch (SqliteException) { return Result.Failed; }
        }
    }

    public static Result Unfollow(string name, string topic)
    {
        lock (Db.Gate)
        {
            try
            {
                return Exec("DELETE FROM subscriptions WHERE account = $account AND topic = $topic",
                    ("$account", name), ("$topic", topic)) == 0 ? Result.NotFound : Result.Ok;
            }
            catch (SqliteException) { return Result.Failed; }
        }
    }

    // The topics an account follows, with the id it has acknowledged on each, by topic name.
    public static List<KeyValuePair<string, long>> Following(string name)
    {
        lock (Db.Gate)
        {
            var list = new List<KeyValuePair<string, long>>();
            using var cmd = Db.Cmd("SELECT topic, position FROM subscriptions WHERE account = $account ORDER BY topic", ("$account", name));
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) list.Add(new KeyValuePair<string, long>(reader.GetString(0), reader.GetInt64(1)));
            return list;
        }
    }

    // The position only moves forward; an id that is not larger changes nothing.
    public static Result Acknowledge(string name, string topic, long id)
    {
        lock (Db.Gate)
        {
            try
            {
                if (Exec("UPDATE subscriptions SET position = $id WHERE account = $account AND topic = $topic AND position < $id",
                        ("$id", id), ("$account", name), ("$topic", topic)) > 0)
                    return Result.Ok;
                bool followed = Convert.ToInt64(Scalar("SELECT COUNT(*) FROM subscriptions WHERE account = $account AND topic = $topic",
                    ("$account", name), ("$topic", topic))) > 0;
                return followed ? Result.Ok : Result.NotFound;
            }
            catch (SqliteException) { return Result.Failed; }
        }
    }
}
