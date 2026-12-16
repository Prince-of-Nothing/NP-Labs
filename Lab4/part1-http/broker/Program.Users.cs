using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json;

// The account API of the interactive clients (an extension beyond the lab, see Users.cs). The lab's own
// endpoints are unchanged.
//   POST /users                         {name, password, role}       -> 201 {token, name, role}
//   POST /sessions                      {name, password}             -> 200 {token, name, role}
//   POST /topics                        {topic, password} (publisher) -> 201 {topic, owner}
//   POST /topics/{topic}/authenticate   {password} (publisher)       -> 200 {topic}
//   POST /topics/{topic}/messages       {body}, Bearer session token  -> 202 message
//   POST /me/subscribe, /me/unsubscribe {topic} (subscriber)         -> 200
//   GET  /me/messages                   messages after the acknowledged ids -> 200 {messages}
//   POST /me/ack                        {topic, id} (subscriber)     -> 200
// The session token travels as "Authorization: Bearer <token>".
partial class Program
{
    static Users.Session SessionFrom(HttpListenerRequest req)
    {
        string auth = req.Headers["Authorization"];
        if (string.IsNullOrEmpty(auth) || !auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return null;
        return Users.SessionOf(auth.Substring("Bearer ".Length).Trim());
    }

    static void Fail(HttpListenerResponse res, int status, string message)
    {
        WriteJson(res, status, new { error = message });
    }

    // The JSON object of a request body. Null, with the status to answer with, when there is none.
    static JsonDocument ReadObject(HttpListenerContext ctx, out int status)
    {
        status = 400;
        byte[] raw = ReadBodyWithTimeout(ctx.Request, MaxBody, out bool timedOut);
        if (timedOut) { status = 408; return null; }
        if (raw == null) { status = 413; return null; }
        try
        {
            var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind == JsonValueKind.Object) return doc;
            doc.Dispose();
        }
        catch (JsonException) { }
        return null;
    }

    static string Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    // POST /users
    static void HandleRegister(HttpListenerContext ctx, string client)
    {
        var res = ctx.Response;
        using var doc = ReadObject(ctx, out int bad);
        if (doc == null) { Fail(res, bad, "the body must be a JSON object"); return; }
        var root = doc.RootElement;
        string name = Text(root, "name"), password = Text(root, "password"), role = Text(root, "role");
        if (name == null || password == null || role == null || !Users.ValidName(name) || !Users.ValidPassword(password)
            || (role != Users.Publisher && role != Users.Subscriber))
        {
            Fail(res, 400, "name, password and role (publisher or subscriber) are needed; the name: letters, digits, _ or - (1-32)");
            return;
        }
        Users.Result result = Users.Register(name, password, role, out string token);
        if (result == Users.Result.Exists) { Fail(res, 409, "that name is taken"); return; }
        if (result != Users.Result.Ok) { Fail(res, 500, "the database could not be written"); return; }
        Log($"Account registered: {name} ({role}) from {client}");
        WriteJson(res, 201, new { token, name, role });
    }

    // POST /sessions
    static void HandleLogin(HttpListenerContext ctx, string client)
    {
        var res = ctx.Response;
        using var doc = ReadObject(ctx, out int bad);
        if (doc == null) { Fail(res, bad, "the body must be a JSON object"); return; }
        string name = Text(doc.RootElement, "name"), password = Text(doc.RootElement, "password");
        if (name == null || password == null) { Fail(res, 400, "name and password are needed"); return; }
        Users.Result result = Users.Login(name, password, out string token, out string role);
        if (result == Users.Result.Failed) { Fail(res, 500, "the database could not be read"); return; }
        if (result != Users.Result.Ok) { Fail(res, 401, "wrong name or password"); return; }
        Log($"Login: {name} ({role}) from {client}");
        WriteJson(res, 200, new { token, name, role });
    }

    // POST /topics: a publisher creates a topic with a password. Topics cannot be deleted.
    static void HandleCreateTopic(HttpListenerContext ctx, string client)
    {
        var res = ctx.Response;
        Users.Session session = SessionFrom(ctx.Request);
        if (session == null) { Fail(res, 401, "log in first"); return; }
        if (session.Role != Users.Publisher) { Fail(res, 403, "only a publisher creates topics"); return; }
        using var doc = ReadObject(ctx, out int bad);
        if (doc == null) { Fail(res, bad, "the body must be a JSON object"); return; }
        string topic = Text(doc.RootElement, "topic"), password = Text(doc.RootElement, "password");
        if (topic == null || password == null || !ValidTopic(topic) || !Users.ValidPassword(password))
        {
            Fail(res, 400, "topic and password are needed; the topic name: letters, digits, _ or - (1-64)");
            return;
        }
        Users.Result added = Users.AddTopic(topic, password);
        if (added == Users.Result.Exists) { Fail(res, 409, "the topic exists"); return; }
        if (added != Users.Result.Ok) { Fail(res, 500, "the database could not be written"); return; }
        CreateResult created = CreateTopic(topic, session.Name);
        if (created != CreateResult.Created)
        {
            Users.RemoveTopic(topic);
            if (created == CreateResult.Taken || created == CreateResult.SameOwner) Fail(res, 409, "the topic exists");
            else Fail(res, 500, "the topic could not be created");
            return;
        }
        if (Users.Authorize(session, topic) != Users.Result.Ok) { Fail(res, 500, "the database could not be written"); return; }
        Log($"Topic created topic={topic} owner={session.Name} from {client}");
        WriteJson(res, 201, new { topic, owner = session.Name });
    }

    // POST /topics/{topic}/authenticate
    static void HandleAuthenticate(HttpListenerContext ctx, string topic, string client)
    {
        var res = ctx.Response;
        Users.Session session = SessionFrom(ctx.Request);
        if (session == null) { Fail(res, 401, "log in first"); return; }
        if (session.Role != Users.Publisher) { Fail(res, 403, "only a publisher authenticates a topic"); return; }
        if (!ValidTopic(topic)) { Fail(res, 400, "invalid topic name"); return; }
        using var doc = ReadObject(ctx, out int bad);
        if (doc == null) { Fail(res, bad, "the body must be a JSON object"); return; }
        string password = Text(doc.RootElement, "password");
        if (password == null) { Fail(res, 400, "password is needed"); return; }
        Users.Result result = Users.Authenticate(session, topic, password);
        if (result == Users.Result.NotFound) { Fail(res, 404, "no such topic"); return; }
        if (result == Users.Result.Wrong) { Fail(res, 403, "wrong topic password"); return; }
        if (result != Users.Result.Ok) { Fail(res, 500, "the database could not be written"); return; }
        Log($"Topic authenticated topic={topic} publisher={session.Name} from {client}");
        WriteJson(res, 200, new { topic });
    }

    // POST /topics/{topic}/messages with a session token (the lab's token path is in HandlePublish)
    static void HandleSessionPublish(HttpListenerContext ctx, string topic, Users.Session session, string client)
    {
        var res = ctx.Response;
        if (session.Role != Users.Publisher) { Fail(res, 403, "only a publisher publishes"); return; }
        if (!Users.IsAuthorized(session, topic)) { Fail(res, 403, "authenticate the topic first"); return; }
        using var doc = ReadObject(ctx, out int bad);
        if (doc == null) { Fail(res, bad, "the body must be a JSON object with body"); return; }
        string body = Text(doc.RootElement, "body");
        if (string.IsNullOrWhiteSpace(body)) { Fail(res, 400, "the message is empty"); return; }
        Message msg = StoreMessage(topic, session.Name, body, out string error);
        if (msg == null) { Fail(res, 500, error); return; }
        Log($"Publish accepted id={msg.Id} topic={topic} publisher={msg.Sender} from {client}");
        WriteJson(res, 202, new { id = msg.Id, topic = msg.Topic, sender = msg.Sender, body = msg.Body, time = msg.Time });
    }

    // Stores a message of a topic in lab4.db with the next id of the topic. The sync then puts it in memory and
    // queues it for the subscribers of this broker (the other broker's subscribers get it from the database).
    // Null, with the reason in error, when the message could not be stored.
    static Message StoreMessage(string topicName, string sender, string body, out string error)
    {
        error = null;
        Topic topic = GetOrCreateTopic(topicName);
        if (topic.LoadError != null)
        {
            error = "messages.json is unreadable";
            return null;
        }
        Db.Row row = Db.Insert(topicName, sender, body, DateTime.UtcNow);
        if (row == null)
        {
            error = "the message could not be saved";
            return null;
        }
        // The message is stored, so it is answered as accepted even when this sync fails: the sync loop delivers it.
        try { SyncMessages(); }
        catch (Exception e) { Log($"Sync error: {e.Message}; the message is stored and the sync loop delivers it"); }
        return new Message { Id = row.Id, Topic = topicName, Sender = sender, Body = body, Time = row.Time };
    }

    static bool TopicExists(string topicName)
    {
        lock (TopicsLock)
            if (Topics.ContainsKey(topicName)) return true;
        return Ownership.FolderExists(dataDir, topicName);
    }

    // The id of the newest message on a topic, or 0 when it has none.
    static long NewestId(string topicName)
    {
        SyncMessages();
        Topic topic;
        lock (TopicsLock) Topics.TryGetValue(topicName, out topic);
        if (topic == null) return 0;
        lock (topic.Lock) return topic.NextId - 1;
    }

    // POST /me/subscribe and POST /me/unsubscribe
    static void HandleFollow(HttpListenerContext ctx, bool follow, string client)
    {
        var res = ctx.Response;
        Users.Session session = SessionFrom(ctx.Request);
        if (session == null) { Fail(res, 401, "log in first"); return; }
        if (session.Role != Users.Subscriber) { Fail(res, 403, "only a subscriber follows topics"); return; }
        using var doc = ReadObject(ctx, out int bad);
        if (doc == null) { Fail(res, bad, "the body must be a JSON object with topic"); return; }
        string topic = Text(doc.RootElement, "topic");
        if (topic == null || !ValidTopic(topic)) { Fail(res, 400, "invalid topic name"); return; }
        if (follow)
        {
            if (!TopicExists(topic)) { Fail(res, 404, "no such topic"); return; }
            if (Users.Follow(session.Name, topic, NewestId(topic)) != Users.Result.Ok)
            {
                Fail(res, 500, "the database could not be written");
                return;
            }
            Log($"Subscribed {session.Name} to {topic} from {client}");
            WriteJson(res, 200, new { topic, subscribed = true });
            return;
        }
        Users.Result result = Users.Unfollow(session.Name, topic);
        if (result == Users.Result.NotFound) { Fail(res, 404, "you do not follow that topic"); return; }
        if (result != Users.Result.Ok) { Fail(res, 500, "the database could not be written"); return; }
        Log($"Unsubscribed {session.Name} from {topic} from {client}");
        WriteJson(res, 200, new { topic, subscribed = false });
    }

    // GET /me/messages: for each followed topic, the messages after the acknowledged id (at most 100 each)
    static void HandleFetch(HttpListenerContext ctx, string client)
    {
        var res = ctx.Response;
        Users.Session session = SessionFrom(ctx.Request);
        if (session == null) { Fail(res, 401, "log in first"); return; }
        if (session.Role != Users.Subscriber) { Fail(res, 403, "only a subscriber receives messages"); return; }
        SyncMessages();
        var list = new List<object>();
        foreach (var follow in Users.Following(session.Name))
        {
            Topic topic;
            lock (TopicsLock) Topics.TryGetValue(follow.Key, out topic);
            if (topic == null) continue;
            lock (topic.Lock)
            {
                foreach (Message m in topic.Messages.Where(m => m.Id > follow.Value).Take(100))
                    list.Add(new { id = m.Id, topic = m.Topic, sender = m.Sender, body = m.Body, time = m.Time });
            }
        }
        WriteJson(res, 200, new { messages = list });
    }

    // POST /me/ack {topic, id}
    static void HandleAcknowledge(HttpListenerContext ctx, string client)
    {
        var res = ctx.Response;
        Users.Session session = SessionFrom(ctx.Request);
        if (session == null) { Fail(res, 401, "log in first"); return; }
        if (session.Role != Users.Subscriber) { Fail(res, 403, "only a subscriber acknowledges messages"); return; }
        using var doc = ReadObject(ctx, out int bad);
        if (doc == null) { Fail(res, bad, "the body must be a JSON object with topic and id"); return; }
        string topic = Text(doc.RootElement, "topic");
        if (topic == null || !doc.RootElement.TryGetProperty("id", out var idElement)
            || idElement.ValueKind != JsonValueKind.Number || !idElement.TryGetInt64(out long id))
        {
            Fail(res, 400, "topic and a whole number id are needed");
            return;
        }
        Users.Result result = Users.Acknowledge(session.Name, topic, id);
        if (result == Users.Result.NotFound) { Fail(res, 404, "you do not follow that topic"); return; }
        if (result != Users.Result.Ok) { Fail(res, 500, "the database could not be written"); return; }
        WriteJson(res, 200, new { topic, id });
    }
}
