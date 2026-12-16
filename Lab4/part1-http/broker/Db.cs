using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;

// The knowledge base that the HTTP and the gRPC broker share (an extension beyond the lab). Both brokers of
// one data folder open the same file, lab4.db: accounts, topic passwords, subscriptions and every message.
// SQLite lets one writer at a time, and a write takes its id inside an IMMEDIATE transaction, so the ids of
// a topic stay in order even when both brokers publish at once. Each broker reads the messages the other
// one wrote (Program.SyncMessages) and delivers them to its own subscribers. This file is the same in both
// brokers, like Users.cs.
static class Db
{
    public const string FileName = "lab4.db";

    // Every use of the connection holds this lock: the threads of one broker share one connection.
    public static readonly object Gate = new();
    static SqliteConnection conn;

    // One stored message. Seq orders the messages of the whole database; ids are kept per topic.
    public class Row
    {
        public long Seq;
        public string Topic = "";
        public long Id;
        public string Sender = "";
        public string Body = "";
        public DateTime Time;
    }

    const string Schema = @"
        CREATE TABLE IF NOT EXISTS accounts (
            name TEXT PRIMARY KEY, role TEXT NOT NULL, salt TEXT NOT NULL, hash TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS topic_secrets (
            topic TEXT PRIMARY KEY, salt TEXT NOT NULL, hash TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS authenticated (
            account TEXT NOT NULL, topic TEXT NOT NULL, PRIMARY KEY (account, topic));
        CREATE TABLE IF NOT EXISTS subscriptions (
            account TEXT NOT NULL, topic TEXT NOT NULL, position INTEGER NOT NULL, PRIMARY KEY (account, topic));
        CREATE TABLE IF NOT EXISTS messages (
            seq INTEGER PRIMARY KEY AUTOINCREMENT, topic TEXT NOT NULL, id INTEGER NOT NULL,
            sender TEXT NOT NULL, body TEXT NOT NULL, time TEXT NOT NULL, UNIQUE (topic, id));";

    // Opens lab4.db in the data folder and creates the tables that are missing. Throws when the file cannot
    // be opened or is not a SQLite database: the broker must not start then.
    public static void Open(string dataDir)
    {
        Directory.CreateDirectory(dataDir);
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(dataDir, FileName),
            Mode = SqliteOpenMode.ReadWriteCreate,
        };
        conn = new SqliteConnection(builder.ConnectionString);
        conn.Open();
        // WAL: readers do not block the writer, and the other broker's commits are seen at once.
        // FULL: a message is answered only after it is on disk.
        Run("PRAGMA busy_timeout = 10000");
        Run("PRAGMA journal_mode = WAL");
        Run("PRAGMA synchronous = FULL");
        Run(Schema);
    }

    // A command on the connection. The caller holds Gate and disposes the command.
    public static SqliteCommand Cmd(string sql, params (string Name, object Value)[] args)
    {
        var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    static void Run(string sql)
    {
        lock (Gate)
        {
            using var cmd = Cmd(sql);
            cmd.ExecuteNonQuery();
        }
    }

    // Runs the work in one IMMEDIATE transaction, so no other writer (in this broker or the other one) runs
    // in between. The work returns true to commit. The result is true when the work committed. A database
    // error undoes the work and gives false. The caller holds Gate.
    public static bool InTransaction(Func<bool> work)
    {
        try
        {
            Cmd("BEGIN IMMEDIATE").ExecuteNonQuery();
        }
        catch (SqliteException)
        {
            return false;
        }
        try
        {
            bool commit = work();
            Cmd(commit ? "COMMIT" : "ROLLBACK").ExecuteNonQuery();
            return commit;
        }
        catch (SqliteException)
        {
            try { Cmd("ROLLBACK").ExecuteNonQuery(); } catch (SqliteException) { }
            return false;
        }
    }

    // Stores a message with the next id of its topic. Null when the database refuses the write: nothing is stored.
    public static Row Insert(string topic, string sender, string body, DateTime time)
    {
        lock (Gate)
        {
            Row row = null;
            bool stored = InTransaction(() =>
            {
                long id;
                using (var next = Cmd("SELECT COALESCE(MAX(id), 0) + 1 FROM messages WHERE topic = $topic", ("$topic", topic)))
                    id = Convert.ToInt64(next.ExecuteScalar());
                using (var insert = InsertCommand(topic, id, sender, body, time)) insert.ExecuteNonQuery();
                long seq;
                using (var last = Cmd("SELECT last_insert_rowid()")) seq = Convert.ToInt64(last.ExecuteScalar());
                row = new Row { Seq = seq, Topic = topic, Id = id, Sender = sender, Body = body, Time = time };
                return true;
            });
            return stored ? row : null;
        }
    }

    // The messages with a seq after the given one, oldest first, at most limit of them.
    public static List<Row> ReadAfter(long seq, int limit)
    {
        lock (Gate)
        {
            var rows = new List<Row>();
            using var cmd = Cmd("SELECT seq, topic, id, sender, body, time FROM messages WHERE seq > $seq ORDER BY seq LIMIT $limit",
                ("$seq", seq), ("$limit", limit));
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                rows.Add(new Row
                {
                    Seq = reader.GetInt64(0),
                    Topic = reader.GetString(1),
                    Id = reader.GetInt64(2),
                    Sender = reader.GetString(3),
                    Body = reader.GetString(4),
                    Time = DateTime.Parse(reader.GetString(5), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                });
            }
            return rows;
        }
    }

    public static long CountAccounts()
    {
        lock (Gate)
        {
            using var cmd = Cmd("SELECT COUNT(*) FROM accounts");
            return Convert.ToInt64(cmd.ExecuteScalar());
        }
    }

    public static bool HasMessages(string topic)
    {
        lock (Gate)
        {
            using var cmd = Cmd("SELECT EXISTS (SELECT 1 FROM messages WHERE topic = $topic)", ("$topic", topic));
            return Convert.ToInt64(cmd.ExecuteScalar()) == 1;
        }
    }

    // Stores the messages a topic had in its folder before the database (messages.json and the journal), with
    // their ids. Nothing is stored when the database holds messages of the topic already: then the other broker,
    // or an earlier start, has imported them. Returns false when the import failed.
    public static bool ImportMessages(string topic, IEnumerable<Row> rows)
    {
        var list = rows.ToList();
        lock (Gate)
        {
            return InTransaction(() =>
            {
                using (var exists = Cmd("SELECT EXISTS (SELECT 1 FROM messages WHERE topic = $topic)", ("$topic", topic)))
                    if (Convert.ToInt64(exists.ExecuteScalar()) == 1) return true;
                foreach (var r in list)
                    using (var insert = InsertCommand(r.Topic, r.Id, r.Sender, r.Body, r.Time)) insert.ExecuteNonQuery();
                return true;
            });
        }
    }

    static SqliteCommand InsertCommand(string topic, long id, string sender, string body, DateTime time) =>
        Cmd("INSERT INTO messages (topic, id, sender, body, time) VALUES ($topic, $id, $sender, $body, $time)",
            ("$topic", topic), ("$id", id), ("$sender", sender), ("$body", body),
            ("$time", time.ToString("O", CultureInfo.InvariantCulture)));
}
