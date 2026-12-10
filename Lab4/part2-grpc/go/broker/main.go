package main

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"flag"
	"fmt"
	"io"
	"log"
	"net"
	"os"
	"os/signal"
	"path/filepath"
	"regexp"
	"sort"
	"strconv"
	"strings"
	"sync"
	"syscall"
	"time"

	"google.golang.org/grpc"
	"google.golang.org/grpc/codes"
	"google.golang.org/grpc/keepalive"
	"google.golang.org/grpc/metadata"
	"google.golang.org/grpc/peer"
	"google.golang.org/grpc/status"
	"google.golang.org/protobuf/types/known/timestamppb"

	pb "nplabs/lab4grpc/pb"
)

type MessageRec struct {
	ID     int64     `json:"id"`
	Topic  string    `json:"topic"`
	Sender string    `json:"sender"`
	Body   string    `json:"body"`
	Time   time.Time `json:"time"`
}

// subscriber is one open Subscribe stream. Deliveries are appended to its queue
// without blocking, so a slow subscriber never holds up the others. Its handler
// sends the queue out in order, and the stream is removed only when a send fails
// (the client is gone or the connection is dead).
type subscriber struct {
	client string
	// skip is the newest id the topic had when this subscriber subscribed. A message
	// with an id up to skip is not queued by push: it was either sent in the resume
	// replay already or was published before the subscription.
	skip  int64
	mu    sync.Mutex
	queue []*pb.Message
	wake  chan struct{} // holds at most one signal: the queue is not empty
}

// push appends a message to the queue. It never blocks.
func (s *subscriber) push(m *pb.Message) {
	if m.Id <= s.skip {
		return
	}
	s.mu.Lock()
	s.queue = append(s.queue, m)
	s.mu.Unlock()
	select {
	case s.wake <- struct{}{}:
	default: // a signal is already waiting
	}
}

// take removes and returns everything queued so far.
func (s *subscriber) take() []*pb.Message {
	s.mu.Lock()
	defer s.mu.Unlock()
	batch := s.queue
	s.queue = nil
	return batch
}

// journalName is the append-only file of one topic. Every accepted message is
// appended to it and flushed to disk before the publish is answered.
const journalName = "messages.journal"

// compactEvery is how many messages the journal collects before the snapshot
// (messages.json) is rewritten and the journal is emptied.
const compactEvery = 100

// Topic holds the messages of one topic. mu protects its fields. pubMu makes one
// publish at a time: take the id, store the message, write the file and queue the
// delivery all happen under it, so the ids, the file and the delivery order agree.
type Topic struct {
	Name      string
	NextID    int64
	Messages  []MessageRec
	Subs      map[*subscriber]struct{}
	loadErr   error  // set when messages.json could not be read; publishes are refused
	journaled int    // messages in the journal not yet folded into messages.json
	Owner     string // the publisher that created the topic with "*", or "" (ownership.go)
	mu        sync.Mutex
	pubMu     sync.Mutex
}

type Broker struct {
	pb.UnimplementedBrokerServer
	dataDir    string
	tokensFile string
	subsFile   string     // subscriber accounts (optional extension, see accounts.go)
	mu         sync.Mutex // protects topics
	topics     map[string]*Topic

	// Published messages waiting for delivery, in publish order. A publish waits
	// here only when the deliveries are far behind (backpressure).
	deliver chan MessageRec

	// tokens and accounts remember the last state of the tokens file and of the
	// subscribers file written to the log.
	tokens   credCache
	accounts credCache
	createMu sync.Mutex // one topic is created at a time (ownership.go)
	pos      *posStore  // positions of the subscriber accounts
}

// validTopic: letters, digits, '-' and '_', 1 to 64 characters. A topic name is
// used as a directory name, so nothing else is allowed.
var validTopic = regexp.MustCompile(`^[A-Za-z0-9_-]{1,64}$`)

func newTopic(name string) *Topic {
	return &Topic{Name: name, NextID: 1, Subs: map[*subscriber]struct{}{}}
}

func NewBroker(dataDir, tokensFile, subsFile string) *Broker {
	b := &Broker{
		dataDir:    dataDir,
		tokensFile: tokensFile,
		subsFile:   subsFile,
		topics:     map[string]*Topic{},
		deliver:    make(chan MessageRec, 1024),
		pos:        newPosStore(dataDir),
	}
	os.MkdirAll(dataDir, 0755)
	b.load()
	go b.deliveryLoop()
	return b
}

func (b *Broker) load() {
	entries, _ := os.ReadDir(b.dataDir)
	for _, e := range entries {
		name := e.Name()
		if !e.IsDir() || !validTopic.MatchString(name) {
			continue
		}
		t := newTopic(name)
		path := filepath.Join(b.dataDir, name, "messages.json")
		if data, err := os.ReadFile(path); err == nil {
			var msgs []MessageRec
			if err := json.Unmarshal(data, &msgs); err != nil {
				// Keep the unreadable file as it is: refuse publishes rather than
				// overwrite it with a new file that starts again at id 1.
				t.loadErr = err
				log.Printf("ERROR topic=%s: cannot read %s (%v); publishes to this topic are refused until the file is repaired or removed", name, path, err)
			} else {
				t.Messages = msgs
				for _, m := range msgs {
					if m.ID >= t.NextID {
						t.NextID = m.ID + 1
					}
				}
			}
		}
		owner, err := loadOwner(b.dataDir, name)
		if err != nil && t.loadErr == nil {
			t.loadErr = err
			log.Printf("ERROR topic=%s: %v; publishes to this topic are refused until the file is repaired", name, err)
		}
		t.Owner = owner
		b.replayJournal(t)
		b.topics[name] = t
	}
}

func (b *Broker) topic(name string) *Topic {
	b.mu.Lock()
	defer b.mu.Unlock()
	t, ok := b.topics[name]
	if !ok {
		// the topic's folder is created when its first message is saved
		t = newTopic(name)
		b.topics[name] = t
	}
	return t
}

// writeSnapshot writes the topic's messages to messages.json through a temporary
// file, so a crash in the middle of a write leaves the old file in place. The caller
// holds t.mu, so the file always holds the latest state and two writes for one
// topic never overlap.
func (b *Broker) writeSnapshot(t *Topic) error {
	data, err := json.Marshal(t.Messages)
	if err != nil {
		return err
	}
	if err := os.MkdirAll(filepath.Join(b.dataDir, t.Name), 0755); err != nil {
		return err
	}
	path := filepath.Join(b.dataDir, t.Name, "messages.json")
	tmp := path + ".tmp"
	f, err := os.Create(tmp)
	if err != nil {
		return err
	}
	if _, err := f.Write(data); err != nil {
		f.Close()
		return err
	}
	if err := f.Sync(); err != nil {
		f.Close()
		return err
	}
	if err := f.Close(); err != nil {
		return err
	}
	return os.Rename(tmp, path) // replaces the old file on Linux and on Windows
}

func toProto(m MessageRec) *pb.Message {
	return &pb.Message{
		Id: m.ID, Topic: m.Topic, Sender: m.Sender, Body: m.Body,
		Time: timestamppb.New(m.Time),
	}
}

// appendJournal adds one message to the end of the topic's journal and flushes it
// to disk before returning. The caller holds t.pubMu and t.mu. If the write fails,
// the journal is cut back to its old length, so a refused message never comes back.
func (b *Broker) appendJournal(t *Topic, m MessageRec) error {
	line, err := json.Marshal(m)
	if err != nil {
		return err
	}
	line = append(line, '\n')
	if err := os.MkdirAll(filepath.Join(b.dataDir, t.Name), 0755); err != nil {
		return err
	}
	f, err := os.OpenFile(filepath.Join(b.dataDir, t.Name, journalName), os.O_WRONLY|os.O_CREATE|os.O_APPEND, 0644)
	if err != nil {
		return err
	}
	defer f.Close()
	start, err := f.Seek(0, io.SeekEnd)
	if err != nil {
		return err
	}
	if _, err := f.Write(line); err != nil {
		f.Truncate(start)
		return err
	}
	if err := f.Sync(); err != nil {
		f.Truncate(start)
		return err
	}
	return nil
}

// compact folds the journal into the snapshot. The whole topic is written to
// messages.json through a temporary file, and only then is the journal emptied.
// A crash between the two steps is harmless: replayJournal skips the journal lines
// that the snapshot already holds.
func (b *Broker) compact(t *Topic) error {
	if err := b.writeSnapshot(t); err != nil {
		return err
	}
	err := os.Truncate(filepath.Join(b.dataDir, t.Name, journalName), 0)
	if err != nil && !os.IsNotExist(err) {
		return err
	}
	t.journaled = 0
	return nil
}

// replayJournal adds the journal's messages that the snapshot does not hold yet.
// A last line cut short by a crash is dropped, and the file is cut back to the last
// complete line, so the next append starts on a line of its own. Any other damage
// sets loadErr, which refuses publishes to the topic, and the file is left as it is.
func (b *Broker) replayJournal(t *Topic) {
	if t.loadErr != nil {
		return // the snapshot is unreadable; leave the journal alone
	}
	path := filepath.Join(b.dataDir, t.Name, journalName)
	data, err := os.ReadFile(path)
	if err != nil {
		return // no journal yet
	}
	good := 0 // bytes up to and including the last complete line
	added := 0
	for len(data) > 0 {
		i := bytes.IndexByte(data, '\n')
		if i < 0 {
			log.Printf("WARN topic=%s: dropping an unfinished journal line; the broker stopped during a write", t.Name)
			if err := os.Truncate(path, int64(good)); err != nil {
				t.loadErr = err
				log.Printf("ERROR topic=%s: cannot cut the journal back: %v", t.Name, err)
			}
			break
		}
		var m MessageRec
		if err := json.Unmarshal(data[:i], &m); err != nil {
			t.loadErr = fmt.Errorf("journal line %d is damaged: %v", t.journaled+1, err)
			log.Printf("ERROR topic=%s: %v; publishes to this topic are refused until the files are repaired", t.Name, t.loadErr)
			return
		}
		data = data[i+1:]
		good += i + 1
		t.journaled++
		if m.ID < t.NextID {
			continue // the snapshot already holds this message
		}
		if m.ID != t.NextID {
			t.loadErr = fmt.Errorf("journal has id %d where %d was expected", m.ID, t.NextID)
			log.Printf("ERROR topic=%s: %v; publishes to this topic are refused until the files are repaired", t.Name, t.loadErr)
			return
		}
		t.Messages = append(t.Messages, m)
		t.NextID = m.ID + 1
		added++
	}
	if added > 0 {
		log.Printf("topic=%s: %d messages restored from the journal", t.Name, added)
	}
}

// deliveryLoop takes the published messages, in publish order, and queues each one
// for every subscriber of its topic. Queuing never blocks, so the order is kept and
// no subscriber can hold up the others. Each Subscribe handler sends its own queue.
func (b *Broker) deliveryLoop() {
	for msg := range b.deliver {
		b.mu.Lock()
		t := b.topics[msg.Topic]
		b.mu.Unlock()
		if t == nil {
			continue
		}
		t.mu.Lock()
		subs := make([]*subscriber, 0, len(t.Subs))
		for s := range t.Subs {
			subs = append(subs, s)
		}
		t.mu.Unlock()
		pm := toProto(msg)
		for _, s := range subs {
			s.push(pm)
		}
	}
}

// peerAddr returns the caller's address for the logs.
func peerAddr(ctx context.Context) string {
	if p, ok := peer.FromContext(ctx); ok {
		return p.Addr.String()
	}
	return "unknown"
}

// authorize requires the token in the "authorization" metadata on every publish. It returns
// the token's entry and what the token may do with the topic (ownership.go). An unknown
// token is Unauthenticated; a topic the token may not use is PermissionDenied. With no tokens
// file no token can match, so every publish is refused (fail closed).
func (b *Broker) authorize(ctx context.Context, topic string) (*TokenInfo, access, error) {
	md, _ := metadata.FromIncomingContext(ctx)
	vals := md.Get("authorization")
	if len(vals) == 0 || strings.TrimSpace(vals[0]) == "" {
		return nil, accessDenied, status.Error(codes.Unauthenticated, "missing token")
	}
	tok := strings.TrimSpace(vals[0])
	if strings.HasPrefix(strings.ToLower(tok), "bearer ") {
		tok = strings.TrimSpace(tok[7:])
	}
	ti, readable := b.lookupToken(tok)
	if !readable {
		return nil, accessDenied, status.Error(codes.Unauthenticated, "tokens file unreadable")
	}
	if ti == nil {
		return nil, accessDenied, status.Error(codes.Unauthenticated, "unknown token")
	}
	acc := b.accessTo(ti, topic)
	if acc == accessDenied {
		return nil, accessDenied, status.Error(codes.PermissionDenied, "topic not allowed")
	}
	return ti, acc, nil
}

func (b *Broker) Publish(ctx context.Context, req *pb.PublishRequest) (*pb.PublishReply, error) {
	client := peerAddr(ctx)
	ti, acc, err := b.authorize(ctx, req.Topic)
	if err != nil {
		log.Printf("Publish rejected topic=%s from %s: %v", req.Topic, client, err)
		return nil, err
	}
	owner := ti.Publisher
	if !validTopic.MatchString(req.Topic) {
		log.Printf("Publish rejected: invalid topic name %q from %s", req.Topic, client)
		return nil, status.Error(codes.InvalidArgument, "invalid topic name")
	}
	if strings.TrimSpace(req.Body) == "" {
		log.Printf("Publish rejected topic=%s from %s: message without a body", req.Topic, client)
		return nil, status.Error(codes.InvalidArgument, "message without a body")
	}

	if acc == accessCreate {
		// the publisher may create topics and this name is free: it becomes the topic's owner
		if err := b.createTopic(req.Topic, owner); err != nil {
			if errors.Is(err, errTopicTaken) {
				log.Printf("Publish rejected topic=%s from %s: the topic belongs to another publisher", req.Topic, client)
				return nil, status.Error(codes.PermissionDenied, "topic not allowed")
			}
			log.Printf("Publish failed (topic not created) topic=%s from %s: %v", req.Topic, client, err)
			return nil, status.Error(codes.Internal, "could not create the topic")
		}
		log.Printf("Topic created topic=%s owner=%s from %s", req.Topic, owner, client)
	}

	t := b.topic(req.Topic)
	if t.loadErr != nil {
		log.Printf("Publish refused topic=%s from %s: messages.json is unreadable (%v)", req.Topic, client, t.loadErr)
		return nil, status.Error(codes.Internal, "topic unavailable: stored messages cannot be read")
	}
	t.pubMu.Lock() // one publish at a time per topic: ids, the file and the delivery order agree
	t.mu.Lock()
	// The sender is the token's publisher; the sender field of the request is ignored.
	msg := MessageRec{
		ID: t.NextID, Topic: req.Topic, Sender: owner, Body: req.Body, Time: time.Now().UTC(),
	}
	t.Messages = append(t.Messages, msg)
	if err := b.appendJournal(t, msg); err != nil {
		// not saved, so not accepted: take the message back out
		t.Messages = t.Messages[:len(t.Messages)-1]
		t.mu.Unlock()
		t.pubMu.Unlock()
		log.Printf("Publish failed (not saved) topic=%s from %s: %v", req.Topic, client, err)
		return nil, status.Error(codes.Internal, "could not save the message")
	}
	t.NextID++
	t.journaled++
	if t.journaled >= compactEvery {
		if err := b.compact(t); err != nil {
			// not fatal: every message is already in the journal
			log.Printf("WARN topic=%s: snapshot not updated, journal kept: %v", req.Topic, err)
		}
	}
	t.mu.Unlock()
	b.deliver <- msg // waits here only when the deliveries are far behind
	t.pubMu.Unlock()

	log.Printf("Publish id=%d topic=%s publisher=%s from %s: ok", msg.ID, msg.Topic, msg.Sender, client)
	return &pb.PublishReply{
		Id: msg.ID, Topic: msg.Topic, Sender: msg.Sender, Body: msg.Body,
		Time: timestamppb.New(msg.Time),
	}, nil
}

func (b *Broker) Subscribe(req *pb.SubscribeRequest, stream grpc.ServerStreamingServer[pb.Message]) error {
	client := peerAddr(stream.Context())
	if !validTopic.MatchString(req.Topic) {
		log.Printf("Subscribe rejected: invalid topic name %q from %s", req.Topic, client)
		return status.Error(codes.InvalidArgument, "invalid topic name")
	}
	if req.AfterId != nil && req.GetAfterId() < 0 {
		log.Printf("Subscribe rejected: negative after_id %d from %s", req.GetAfterId(), client)
		return status.Error(codes.InvalidArgument, "after_id must not be negative")
	}
	name := req.Client
	if len(name) > 64 {
		name = name[:64]
	}
	// Optional extension: with a subscriber token in the metadata the broker knows the
	// subscriber's position, so after_id is not needed. A token that is not valid is refused.
	account, err := b.accountOf(stream.Context(), req.Topic)
	if err != nil {
		log.Printf("Subscribe rejected topic=%s from %s: %v", req.Topic, client, err)
		return err
	}
	t := b.topic(req.Topic)
	hasAfter, after := req.AfterId != nil, req.GetAfterId()
	if account != "" {
		pos, have, err := b.pos.get(account, req.Topic)
		if err == nil && !have {
			// first start of the account on this topic: it follows from the newest message
			// and the broker remembers that, so what is published before its first
			// acknowledgement is not lost either
			t.mu.Lock()
			pos = t.NextID - 1
			t.mu.Unlock()
			err = b.pos.set(account, req.Topic, pos, false)
		}
		if err != nil {
			log.Printf("Subscribe failed topic=%s from %s: cannot read or write the position of %s: %v", req.Topic, client, account, err)
			return status.Error(codes.Internal, "position unavailable")
		}
		hasAfter, after = true, pos
	}
	s := &subscriber{client: client, wake: make(chan struct{}, 1)}

	// Subscribing and taking the replay happen under one lock, so no message falls
	// between the replay and the live messages: everything with an id up to head is
	// in the replay (or is deliberately skipped), everything after it is queued by
	// the delivery loop because the subscriber is already registered.
	t.mu.Lock()
	head := t.NextID - 1
	var replay []*pb.Message
	resume := "no"
	if hasAfter {
		if after > head {
			log.Printf("WARN topic=%s: resume point %d is ahead of the newest id %d (the broker data was probably reset); sending everything", req.Topic, after, head)
			after = 0
		}
		i := sort.Search(len(t.Messages), func(i int) bool { return t.Messages[i].ID > after })
		for _, m := range t.Messages[i:] {
			replay = append(replay, toProto(m))
		}
		resume = fmt.Sprintf("after id %d, %d missed messages", after, len(replay))
	}
	s.skip = head
	s.queue = replay
	t.Subs[s] = struct{}{}
	t.mu.Unlock()
	log.Printf("Subscriber added topic=%s %s client=%q account=%q resume=%s", req.Topic, client, name, account, resume)
	defer func() {
		t.mu.Lock()
		delete(t.Subs, s)
		t.mu.Unlock()
		log.Printf("Subscriber gone topic=%s %s client=%q", req.Topic, client, name)
	}()

	// send the headers now, so the subscriber knows the stream is open before the first
	// message. last-id is the newest id of the topic when the subscription started.
	hdr := metadata.Pairs("last-id", strconv.FormatInt(head, 10))
	if account != "" {
		// where the account continues: the messages after this id come first
		hdr.Set("account", account)
		hdr.Set("resume-after", strconv.FormatInt(after, 10))
	}
	if err := stream.SendHeader(hdr); err != nil {
		return err
	}
	for {
		batch := s.take()
		if len(batch) == 0 {
			select {
			case <-s.wake:
				continue
			case <-stream.Context().Done():
				return nil
			}
		}
		for _, m := range batch {
			// A send fails only when the client has gone or its connection is dead.
			// Keepalive (see main) closes dead connections, so the stream is removed then.
			if err := stream.Send(m); err != nil {
				log.Printf("Subscriber dropped topic=%s %s: send failed: %v", req.Topic, client, err)
				return err
			}
			log.Printf("Delivered id=%d topic=%s to %s: ok", m.Id, m.Topic, client)
		}
	}
}

// accountOf returns the account of the subscriber token in the "authorization" metadata,
// or "" when the call has none (a plain subscriber). A token that is not good is an error:
// Unauthenticated for an unknown token, PermissionDenied for a topic the account may not read.
func (b *Broker) accountOf(ctx context.Context, topic string) (string, error) {
	md, _ := metadata.FromIncomingContext(ctx)
	vals := md.Get("authorization")
	if len(vals) == 0 || strings.TrimSpace(vals[0]) == "" {
		return "", nil
	}
	tok, ok := bearerToken(vals[0])
	if !ok {
		return "", status.Error(codes.Unauthenticated, "malformed token")
	}
	account, err := b.authAccount(tok, topic)
	switch err {
	case nil:
		return account, nil
	case errTopicNotAllowed:
		return "", status.Error(codes.PermissionDenied, "topic not allowed")
	}
	return "", status.Error(codes.Unauthenticated, err.Error())
}

// Ack: the account has received every message of the topic up to id, so the broker
// stores id as its position. The position never moves back.
func (b *Broker) Ack(ctx context.Context, req *pb.AckRequest) (*pb.AckReply, error) {
	client := peerAddr(ctx)
	account, err := b.accountOf(ctx, req.Topic)
	if err == nil && account == "" {
		err = status.Error(codes.Unauthenticated, "missing token")
	}
	if err != nil {
		log.Printf("Ack rejected topic=%s from %s: %v", req.Topic, client, err)
		return nil, err
	}
	if !validTopic.MatchString(req.Topic) || req.Id < 0 {
		log.Printf("Ack rejected topic=%q id=%d account=%s from %s: invalid", req.Topic, req.Id, account, client)
		return nil, status.Error(codes.InvalidArgument, "invalid topic or id")
	}
	var newest int64
	b.mu.Lock()
	t := b.topics[req.Topic]
	b.mu.Unlock()
	if t != nil {
		t.mu.Lock()
		newest = t.NextID - 1
		t.mu.Unlock()
	}
	if req.Id > newest {
		log.Printf("Ack rejected: id=%d, but topic=%s only has ids up to %d (account=%s from %s)", req.Id, req.Topic, newest, account, client)
		return nil, status.Error(codes.InvalidArgument, "id is higher than the newest message")
	}
	if err := b.pos.set(account, req.Topic, req.Id, true); err != nil {
		log.Printf("Ack failed topic=%s account=%s: %v", req.Topic, account, err)
		return nil, status.Error(codes.Internal, "could not store the position")
	}
	log.Printf("Ack id=%d topic=%s account=%s from %s: ok", req.Id, req.Topic, account, client)
	return &pb.AckReply{}, nil
}

func (b *Broker) ListTopics(ctx context.Context, req *pb.ListTopicsRequest) (*pb.ListTopicsReply, error) {
	client := peerAddr(ctx)
	reply := &pb.ListTopicsReply{}
	b.mu.Lock()
	for name, t := range b.topics {
		t.mu.Lock()
		reply.Topics = append(reply.Topics, &pb.TopicInfo{Name: name, Size: int32(len(t.Messages))})
		t.mu.Unlock()
	}
	b.mu.Unlock()
	log.Printf("ListTopics from %s: %d topics", client, len(reply.Topics))
	return reply, nil
}

func main() {
	// "broker admin ..." edits the tokens and accounts files and ends (see admin.go)
	if len(os.Args) > 1 && os.Args[1] == "admin" {
		os.Exit(adminMain(os.Args[2:]))
	}
	addr := flag.String("addr", ":5000", "listen address")
	dataDir := flag.String("data", "broker-data", "data directory")
	tokens := flag.String("tokens", "tokens.txt", "tokens file")
	subs := flag.String("subscribers", "subscribers.txt", "subscriber accounts file (optional)")
	flag.Parse()

	b := NewBroker(*dataDir, *tokens, *subs)
	abs, _ := filepath.Abs(*tokens)
	log.Printf("Tokens file: %s (read on every publish)", abs)
	lis, err := net.Listen("tcp", *addr)
	if err != nil {
		log.Fatalf("ERROR cannot listen on %s: %v (is another broker already using this port?)", *addr, err)
	}
	srv := grpc.NewServer(grpc.KeepaliveParams(keepalive.ServerParameters{
		Time:    30 * time.Second, // ping a silent client every 30 s
		Timeout: 10 * time.Second, // close the connection if the ping is not answered
	}))
	pb.RegisterBrokerServer(srv, b)
	// Ctrl+C or a stop signal: say so and leave. Every accepted message is already on disk.
	go func() {
		sig := make(chan os.Signal, 1)
		signal.Notify(sig, os.Interrupt, syscall.SIGTERM)
		<-sig
		log.Printf("Broker stopping (signal); every accepted message is already on disk")
		srv.Stop()
	}()
	log.Printf("gRPC broker listening on %s", *addr)
	if err := srv.Serve(lis); err != nil {
		log.Fatalf("serve: %v", err)
	}
}
