using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Grpc.Core;
using Broker;

// The account API of the interactive clients (an extension beyond the lab, see Users.cs). It follows the
// same rules as Program.Users.cs of the HTTP broker. The session token travels as "authorization: Bearer <token>".
public partial class BrokerService
{
    static Users.Session SessionOf(ServerCallContext context)
    {
        string header = context.RequestHeaders.GetValue("authorization");
        if (string.IsNullOrWhiteSpace(header)) return null;
        header = header.Trim();
        if (header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) header = header.Substring(7).Trim();
        return Users.SessionOf(header);
    }

    // Logs a refused account request and returns the error to send back.
    static RpcException Reject(StatusCode code, string detail)
    {
        Log($"Account request refused: {code} {detail}");
        return new RpcException(new Status(code, detail));
    }

    // The session of the call, with the role it needs (null: any role).
    static Users.Session RequireSession(ServerCallContext context, string role)
    {
        Users.Session session = SessionOf(context);
        if (session == null) throw Reject(StatusCode.Unauthenticated, "log in first");
        if (role != null && session.Role != role)
            throw Reject(StatusCode.PermissionDenied, role == Users.Publisher ? "only a publisher can do that" : "only a subscriber can do that");
        return session;
    }

    static bool AccountTopicExists(string topicName)
    {
        lock (TopicsLock)
            if (Topics.ContainsKey(topicName)) return true;
        return Ownership.FolderExists(dataDir, topicName);
    }

    // The id of the newest message on a topic, or 0 when it has none.
    static long NewestIdOf(string topicName)
    {
        SyncMessages();
        Topic topic;
        lock (TopicsLock) Topics.TryGetValue(topicName, out topic);
        if (topic == null) return 0;
        lock (topic.Lock) return topic.NextId - 1;
    }

    public override Task<SessionReply> Register(RegisterRequest request, ServerCallContext context)
    {
        if (!Users.ValidName(request.Name) || !Users.ValidPassword(request.Password)
            || (request.Role != Users.Publisher && request.Role != Users.Subscriber))
        {
            throw Reject(StatusCode.InvalidArgument, "name, password and role (publisher or subscriber) are needed; the name: letters, digits, _ or - (1-32)");
        }
        Users.Result result = Users.Register(request.Name, request.Password, request.Role, out string token);
        if (result == Users.Result.Exists) throw Reject(StatusCode.AlreadyExists, "that name is taken");
        if (result != Users.Result.Ok) throw Reject(StatusCode.Internal, "the database could not be written");
        Log($"Account registered: {request.Name} ({request.Role}) from {context.Peer}");
        return Task.FromResult(new SessionReply { Token = token, Name = request.Name, Role = request.Role });
    }

    public override Task<SessionReply> Login(LoginRequest request, ServerCallContext context)
    {
        Users.Result result = Users.Login(request.Name, request.Password, out string token, out string role);
        if (result == Users.Result.Failed) throw Reject(StatusCode.Internal, "the database could not be read");
        if (result != Users.Result.Ok) throw Reject(StatusCode.Unauthenticated, "wrong name or password");
        Log($"Login: {request.Name} ({role}) from {context.Peer}");
        return Task.FromResult(new SessionReply { Token = token, Name = request.Name, Role = role });
    }

    public override Task<CreateTopicReply> CreateTopic(CreateTopicRequest request, ServerCallContext context)
    {
        Users.Session session = RequireSession(context, Users.Publisher);
        if (!ValidTopic(request.Topic) || !Users.ValidPassword(request.Password))
            throw Reject(StatusCode.InvalidArgument, "topic and password are needed; the topic name: letters, digits, _ or - (1-64)");
        Users.Result added = Users.AddTopic(request.Topic, request.Password);
        if (added == Users.Result.Exists) throw Reject(StatusCode.AlreadyExists, "the topic exists");
        if (added != Users.Result.Ok) throw Reject(StatusCode.Internal, "the database could not be written");
        CreateResult created = CreateTopic(request.Topic, session.Name);
        if (created != CreateResult.Created)
        {
            Users.RemoveTopic(request.Topic);
            if (created == CreateResult.Taken || created == CreateResult.SameOwner) throw Reject(StatusCode.AlreadyExists, "the topic exists");
            throw Reject(StatusCode.Internal, "the topic could not be created");
        }
        if (Users.Authorize(session, request.Topic) != Users.Result.Ok)
            throw Reject(StatusCode.Internal, "the database could not be written");
        Log($"Topic created topic={request.Topic} owner={session.Name} from {context.Peer}");
        return Task.FromResult(new CreateTopicReply { Topic = request.Topic, Owner = session.Name });
    }

    public override Task<AuthenticateReply> Authenticate(AuthenticateRequest request, ServerCallContext context)
    {
        Users.Session session = RequireSession(context, Users.Publisher);
        if (!ValidTopic(request.Topic)) throw Reject(StatusCode.InvalidArgument, "invalid topic name");
        Users.Result result = Users.Authenticate(session, request.Topic, request.Password);
        if (result == Users.Result.NotFound) throw Reject(StatusCode.NotFound, "no such topic");
        if (result == Users.Result.Wrong) throw Reject(StatusCode.PermissionDenied, "wrong topic password");
        if (result != Users.Result.Ok) throw Reject(StatusCode.Internal, "the database could not be written");
        Log($"Topic authenticated topic={request.Topic} publisher={session.Name} from {context.Peer}");
        return Task.FromResult(new AuthenticateReply { Topic = request.Topic });
    }

    public override Task<PublishReply> SendMessage(SendMessageRequest request, ServerCallContext context)
    {
        Users.Session session = RequireSession(context, Users.Publisher);
        if (!ValidTopic(request.Topic)) throw Reject(StatusCode.InvalidArgument, "invalid topic name");
        if (!Users.IsAuthorized(session, request.Topic)) throw Reject(StatusCode.PermissionDenied, "authenticate the topic first");
        if (string.IsNullOrWhiteSpace(request.Body)) throw Reject(StatusCode.InvalidArgument, "the message is empty");
        MessageRec msg = StoreMessage(request.Topic, session.Name, request.Body, out string error);
        if (msg == null) throw Reject(StatusCode.Internal, error);
        Log($"Publish accepted id={msg.Id} topic={request.Topic} publisher={msg.Sender} from {context.Peer}");
        return Task.FromResult(new PublishReply
        {
            Id = msg.Id,
            Topic = msg.Topic,
            Sender = msg.Sender,
            Body = msg.Body,
            Time = Google.Protobuf.WellKnownTypes.Timestamp.FromDateTime(msg.Time.ToUniversalTime())
        });
    }

    public override Task<FollowReply> Follow(FollowRequest request, ServerCallContext context)
    {
        Users.Session session = RequireSession(context, Users.Subscriber);
        if (!ValidTopic(request.Topic)) throw Reject(StatusCode.InvalidArgument, "invalid topic name");
        if (request.Follow)
        {
            if (!AccountTopicExists(request.Topic)) throw Reject(StatusCode.NotFound, "no such topic");
            if (Users.Follow(session.Name, request.Topic, NewestIdOf(request.Topic)) != Users.Result.Ok)
                throw Reject(StatusCode.Internal, "the database could not be written");
            Log($"Subscribed {session.Name} to {request.Topic} from {context.Peer}");
            return Task.FromResult(new FollowReply { Topic = request.Topic, Subscribed = true });
        }
        Users.Result result = Users.Unfollow(session.Name, request.Topic);
        if (result == Users.Result.NotFound) throw Reject(StatusCode.NotFound, "you do not follow that topic");
        if (result != Users.Result.Ok) throw Reject(StatusCode.Internal, "the database could not be written");
        Log($"Unsubscribed {session.Name} from {request.Topic} from {context.Peer}");
        return Task.FromResult(new FollowReply { Topic = request.Topic, Subscribed = false });
    }

    public override Task<FetchReply> Fetch(FetchRequest request, ServerCallContext context)
    {
        Users.Session session = RequireSession(context, Users.Subscriber);
        SyncMessages();
        var reply = new FetchReply();
        foreach (var follow in Users.Following(session.Name))
        {
            Topic topic;
            lock (TopicsLock) Topics.TryGetValue(follow.Key, out topic);
            if (topic == null) continue;
            lock (topic.Lock)
            {
                foreach (MessageRec m in topic.Messages.Where(m => m.Id > follow.Value).Take(100))
                    reply.Messages.Add(ToProto(m));
            }
        }
        return Task.FromResult(reply);
    }

    public override Task<AcknowledgeReply> Acknowledge(AcknowledgeRequest request, ServerCallContext context)
    {
        Users.Session session = RequireSession(context, Users.Subscriber);
        Users.Result result = Users.Acknowledge(session.Name, request.Topic, request.Id);
        if (result == Users.Result.NotFound) throw Reject(StatusCode.NotFound, "you do not follow that topic");
        if (result != Users.Result.Ok) throw Reject(StatusCode.Internal, "the database could not be written");
        return Task.FromResult(new AcknowledgeReply { Topic = request.Topic, Id = request.Id });
    }
}
