package lab

import (
	"context"
	"fmt"
	"strings"
	"time"

	pb "nplabs/lab4grpc/pb"

	"google.golang.org/grpc"
	"google.golang.org/grpc/codes"
	"google.golang.org/grpc/credentials/insecure"
	"google.golang.org/grpc/metadata"
	"google.golang.org/grpc/status"
)

// GRPC is the broker's gRPC interface: the account calls of the interactive clients (see
// BrokerService.Users.cs). The session token goes in the "authorization" metadata as "Bearer <token>".
type GRPC struct {
	target string
	client pb.BrokerClient
}

// NewGRPC makes a client for a broker given as host:port. The connection is made by the first call, so
// a broker that is not running is reported by that call.
func NewGRPC(broker string) (*GRPC, error) {
	target := strings.TrimSuffix(strings.TrimPrefix(broker, "grpc://"), "/")
	conn, err := grpc.NewClient(target, grpc.WithTransportCredentials(insecure.NewCredentials()))
	if err != nil {
		return nil, err
	}
	return &GRPC{target: target, client: pb.NewBrokerClient(conn)}, nil
}

// call makes a context for one call, with the token when there is one.
func call(token string) (context.Context, context.CancelFunc) {
	ctx, cancel := context.WithTimeout(context.Background(), 15*time.Second)
	if token != "" {
		ctx = metadata.AppendToOutgoingContext(ctx, "authorization", "Bearer "+token)
	}
	return ctx, cancel
}

// refusal turns a gRPC error into the *Error of the shell, with the HTTP status that matches its code.
func (g *GRPC) refusal(err error) error {
	if err == nil {
		return nil
	}
	s, ok := status.FromError(err)
	if !ok {
		return err
	}
	code := 500
	switch s.Code() {
	case codes.InvalidArgument:
		code = 400
	case codes.Unauthenticated:
		code = 401
	case codes.PermissionDenied:
		code = 403
	case codes.NotFound:
		code = 404
	case codes.AlreadyExists:
		code = 409
	case codes.Unavailable:
		return fmt.Errorf("the broker at %s cannot be reached: %s", g.target, s.Message())
	}
	return &Error{Code: code, Text: s.Message()}
}

func session(reply *pb.SessionReply) Session {
	return Session{Token: reply.GetToken(), Name: reply.GetName(), Role: reply.GetRole()}
}

func (g *GRPC) Register(name, password, role string) (Session, error) {
	ctx, cancel := call("")
	defer cancel()
	reply, err := g.client.Register(ctx, &pb.RegisterRequest{Name: name, Password: password, Role: role})
	if err != nil {
		return Session{}, g.refusal(err)
	}
	return session(reply), nil
}

func (g *GRPC) Login(name, password string) (Session, error) {
	ctx, cancel := call("")
	defer cancel()
	reply, err := g.client.Login(ctx, &pb.LoginRequest{Name: name, Password: password})
	if err != nil {
		return Session{}, g.refusal(err)
	}
	return session(reply), nil
}

func (g *GRPC) CreateTopic(token, topic, password string) error {
	ctx, cancel := call(token)
	defer cancel()
	_, err := g.client.CreateTopic(ctx, &pb.CreateTopicRequest{Topic: topic, Password: password})
	return g.refusal(err)
}

func (g *GRPC) Authenticate(token, topic, password string) error {
	ctx, cancel := call(token)
	defer cancel()
	_, err := g.client.Authenticate(ctx, &pb.AuthenticateRequest{Topic: topic, Password: password})
	return g.refusal(err)
}

func (g *GRPC) Publish(token, topic, body string) (Message, error) {
	ctx, cancel := call(token)
	defer cancel()
	reply, err := g.client.SendMessage(ctx, &pb.SendMessageRequest{Topic: topic, Body: body})
	if err != nil {
		return Message{}, g.refusal(err)
	}
	return Message{ID: reply.GetId(), Topic: reply.GetTopic(), Sender: reply.GetSender(), Body: reply.GetBody(),
		Time: reply.GetTime().AsTime()}, nil
}

func (g *GRPC) Follow(token, topic string) error {
	ctx, cancel := call(token)
	defer cancel()
	_, err := g.client.Follow(ctx, &pb.FollowRequest{Topic: topic, Follow: true})
	return g.refusal(err)
}

func (g *GRPC) Unfollow(token, topic string) error {
	ctx, cancel := call(token)
	defer cancel()
	_, err := g.client.Follow(ctx, &pb.FollowRequest{Topic: topic, Follow: false})
	return g.refusal(err)
}

func (g *GRPC) Fetch(token string) ([]Message, error) {
	ctx, cancel := call(token)
	defer cancel()
	reply, err := g.client.Fetch(ctx, &pb.FetchRequest{})
	if err != nil {
		return nil, g.refusal(err)
	}
	list := make([]Message, 0, len(reply.GetMessages()))
	for _, m := range reply.GetMessages() {
		list = append(list, Message{ID: m.GetId(), Topic: m.GetTopic(), Sender: m.GetSender(), Body: m.GetBody(),
			Time: m.GetTime().AsTime()})
	}
	return list, nil
}

func (g *GRPC) Acknowledge(token, topic string, id int64) error {
	ctx, cancel := call(token)
	defer cancel()
	_, err := g.client.Acknowledge(ctx, &pb.AcknowledgeRequest{Topic: topic, Id: id})
	return g.refusal(err)
}
