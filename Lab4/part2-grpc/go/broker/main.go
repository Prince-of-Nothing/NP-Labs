package main

import (
	"bytes"
	"context"
	"encoding/json"
	"flag"
	"fmt"
	"io"
	"log"
	"net"
	"os"
	"path/filepath"
	"regexp"
	"strings"
	"sync"
	"time"

	"golang.org/x/time/rate"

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
	mu     sync.Mutex
	queue  []*pb.Message
	wake   chan struct{} // holds at most one signal: the queue is not empty
}

// push appends a message to the queue. It never blocks.
func (s *subscriber) push(m *pb.Message) {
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
	loadErr   error // set when messages.json could not be read; publishes are refused
	journaled int   // messages in the journal not yet folded into messages.json
	mu        sync.Mutex
	pubMu     sync.Mutex
}

type Broker struct {
	pb.UnimplementedBrokerServer
<<<<<<< Updated upstream
	dataDir    string
	tokensFile string
	mu         sync.Mutex // protects topics
	topics     map[string]*Topic
=======
	dataDir          string
	tokensFile       string
	subsFile         string     // subscriber accounts (optional extension, see accounts.go)
	mu               sync.Mutex // protects topics
	topics           map[string]*Topic
>>>>>>> Stashed changes

	// Published messages waiting for delivery, in publish order. A publish waits
	// here only when the deliveries are far behind (backpressure).
	deliver chan MessageRec

<<<<<<< Updated upstream
	// tokens remembers the last state of the tokens file written to the log.
	tokens tokenCache
=======
	// tokens and accounts remember the last state of the tokens file and of the
	// subscribers file written to the log.
	tokens       credCache
	accounts     credCache
	createMu     sync.Mutex // one topic is created at a time (ownership.go)
	pos          *posStore  // positions of the subscriber accounts
	openReg      bool       // enable interactive endpoints
	regLimiters  map[string]*rate.Limiter
	regLimiterMu sync.Mutex
>>>>>>> Stashed changes
}

// validTopic: letters, digits, '-' and '_', 1 to 64 characters. A topic name is
// used as a directory name, so nothing else is allowed.
var validTopic = regexp.MustCompile(`^[A-Za-z0-9_-]{1,64}$`)

func newTopic(name string) *Topic {
	return &Topic{Name: name, NextID: 1, Subs: map[*subscriber]struct{}{}}
}

<<<<<<< Updated upstream
func NewBroker(dataDir, tokensFile string) *Broker {
	b := &Broker{
		dataDir:    dataDir,
		tokensFile: tokensFile,
		topics:     map[string]*Topic{},
		deliver:    make(chan MessageRec, 1024),
=======
func NewBroker(dataDir, tokensFile, subsFile string, openReg bool) *Broker {
	b := &Broker{
		dataDir:     dataDir,
		tokensFile:  tokensFile,
		subsFile:    subsFile,
		topics:      map[string]*Topic{},
		deliver:     make(chan MessageRec, 1024),
		pos:         newPosStore(dataDir),
		openReg:     openReg,
		regLimiters: make(map[string]*rate.Limiter),
>>>>>>> Stashed changes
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
<<<<<<< Updated upstream
=======
		if _, err := loadOwner(b.dataDir, name); err != nil && t.loadErr == nil {
			t.loadErr = err
			log.Printf("ERROR topic=%s: %v; publishes to this topic are refused until the file is repaired", name, err)
		}
>>>>>>> Stashed changes
		b.replayJournal(t)
		b.topics[name] = t
	}
}

func (b *Broker) topic(name string) *Topic {
	b.mu.Lock()
	defer b.mu.Unlock()
	t, ok := b.topics[name]
	if !ok {
		t = newTopic(name)
		b.topics[name] = t
		os.MkdirAll(filepath.Join(b.dataDir, name), 0755)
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

// authorize requires the token in the "authorization" metadata on every publish and
// returns the token's publisher. With no tokens file no token can match, so every
// publish is refused (fail closed).
func (b *Broker) authorize(ctx context.Context, topic string) (string, error) {
	md, _ := metadata.FromIncomingContext(ctx)
	vals := md.Get("authorization")
	if len(vals) == 0 || strings.TrimSpace(vals[0]) == "" {
		return "", status.Error(codes.Unauthenticated, "missing token")
	}
	tok := strings.TrimSpace(vals[0])
	if strings.HasPrefix(strings.ToLower(tok), "bearer ") {
		tok = strings.TrimSpace(tok[7:])
	}
	ti, readable := b.lookupToken(tok)
	if !readable {
		return "", status.Error(codes.Unauthenticated, "tokens file unreadable")
	}
	if ti == nil {
		return "", status.Error(codes.Unauthenticated, "unknown token")
	}
	if !ti.Topics[topic] {
		return "", status.Error(codes.PermissionDenied, "topic not allowed")
	}
	return ti.Publisher, nil
}

func (b *Broker) Publish(ctx context.Context, req *pb.PublishRequest) (*pb.PublishReply, error) {
	client := peerAddr(ctx)
	owner, err := b.authorize(ctx, req.Topic)
	if err != nil {
		log.Printf("Publish rejected topic=%s from %s: %v", req.Topic, client, err)
		return nil, err
	}
<<<<<<< Updated upstream
=======
	owner := ti.Identity
>>>>>>> Stashed changes
	if !validTopic.MatchString(req.Topic) {
		log.Printf("Publish rejected: invalid topic name %q from %s", req.Topic, client)
		return nil, status.Error(codes.InvalidArgument, "invalid topic name")
	}
<<<<<<< Updated upstream
=======
	if strings.TrimSpace(req.Body) == "" {
		log.Printf("Publish rejected topic=%s from %s: message without a body", req.Topic, client)
		return nil, status.Error(codes.InvalidArgument, "message without a body")
	}

	// For existing topics, check if publisher has entered the topic (unless they own it or have it in token list)
	if acc == accessAllowed {
		owner, exists := b.ownerOf(req.Topic)
		hasInToken := ti.Topics[req.Topic]
		if !(hasInToken || (exists && owner == ti.Identity)) {
			// Must have entered the topic
			if !b.hasEnteredTopic(ti.Identity, req.Topic) {
				log.Printf("Publish forbidden %s topic=%s publisher=%s: publisher has not entered this topic (use EnterTopic RPC)", client, req.Topic, ti.Identity)
				return nil, status.Error(codes.PermissionDenied, "topic not allowed")
			}
		}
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
>>>>>>> Stashed changes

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

	log.Printf("Publish id=%d topic=%s from %s", msg.ID, msg.Topic, client)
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
	t := b.topic(req.Topic)
	s := &subscriber{client: client, wake: make(chan struct{}, 1)}
	t.mu.Lock()
	t.Subs[s] = struct{}{}
	t.mu.Unlock()
	log.Printf("Subscriber added topic=%s %s", req.Topic, client)
	defer func() {
		t.mu.Lock()
		delete(t.Subs, s)
		t.mu.Unlock()
		log.Printf("Subscriber gone topic=%s %s", req.Topic, client)
	}()

	// send the headers now, so the subscriber knows the stream is open before the first message
	if err := stream.SendHeader(metadata.MD{}); err != nil {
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
			log.Printf("Delivered id=%d topic=%s to %s", m.Id, m.Topic, client)
		}
	}
}

<<<<<<< Updated upstream
func (b *Broker) ListTopics(ctx context.Context, req *pb.ListTopicsRequest) (*pb.ListTopicsReply, error) {
	client := peerAddr(ctx)
	reply := &pb.ListTopicsReply{}
	b.mu.Lock()
	for name, t := range b.topics {
		t.mu.Lock()
		reply.Topics = append(reply.Topics, &pb.TopicInfo{Name: name, Size: int32(len(t.Messages))})
		t.mu.Unlock()
=======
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

// --- Interactive endpoints (require -open-registration) ---

func (b *Broker) checkOpenReg() error {
	if !b.openReg {
		return status.Error(codes.Unimplemented, "interactive endpoints not enabled (use -open-registration)")
>>>>>>> Stashed changes
	}
	return nil
}

// getRegLimiter returns a rate limiter for the given IP (5 requests per second burst, 1/s sustained)
func (b *Broker) getRegLimiter(ip string) *rate.Limiter {
	b.regLimiterMu.Lock()
	defer b.regLimiterMu.Unlock()
	limiter, ok := b.regLimiters[ip]
	if !ok {
		limiter = rate.NewLimiter(rate.Every(time.Second), 5)
		b.regLimiters[ip] = limiter
	}
	return limiter
}

func (b *Broker) Register(ctx context.Context, req *pb.RegisterRequest) (*pb.RegisterReply, error) {
	if err := b.checkOpenReg(); err != nil {
		return nil, err
	}
	client := peerAddr(ctx)

	// Rate limiting per IP (5 req/s burst, 1/s sustained)
	ip := strings.Split(client, ":")[0]
	if !b.getRegLimiter(ip).Allow() {
		log.Printf("Register rate limited from %s", client)
		return nil, status.Error(codes.ResourceExhausted, "rate limit exceeded")
	}

	isSub := !req.IsPublisher

	// Validate password
	if strings.TrimSpace(req.Password) == "" {
		return nil, status.Error(codes.InvalidArgument, "password required")
	}
	if len(req.Password) < 8 || len(req.Password) > 128 {
		return nil, status.Error(codes.InvalidArgument, "password must be 8-128 characters")
	}

	// Parse topics
	topicsStr := strings.TrimSpace(req.Topics)
	var topics []string
	var err error
	if isSub {
		if topicsStr == "" || topicsStr == "*" {
			topics = nil // wildcard
		} else {
			topics, err = parseTopicList(topicsStr, true)
			if err != nil {
				return nil, status.Error(codes.InvalidArgument, err.Error())
			}
		}
	} else {
		if topicsStr == "" {
			return nil, status.Error(codes.InvalidArgument, "publisher requires at least one topic")
		}
		topics, err = parseTopicList(topicsStr, false)
		if err != nil {
			return nil, status.Error(codes.InvalidArgument, err.Error())
		}
	}

	// Generate token
	label := defaultLabel(topicsStr, isSub)
	token := newToken(label)
	stored, err := storeToken(token)
	if err != nil {
		return nil, status.Error(codes.Internal, "could not hash token")
	}

	// Check for duplicate
	tokenFile := b.tokensFile
	if isSub {
		tokenFile = b.subsFile
	}
	data, err := os.ReadFile(tokenFile)
	if err != nil && !os.IsNotExist(err) {
		return nil, status.Error(codes.Internal, "could not read token file")
	}
	existingLines, _ := parseLines(decodeTokens(data), isSub)
	for _, l := range existingLines {
		if secretMatches(l.secret, token) {
			return nil, status.Error(codes.AlreadyExists, "token already exists")
		}
	}

	// Write token to file (format: identity stored_secret topic1 topic2...)
	identity := identityOf(stored)
	var topicText string
	if isSub && topics == nil {
		topicText = "*"
	} else if len(topics) > 0 {
		topicText = strings.Join(topics, " ")
	}
	var line string
	if topicText != "" {
		line = identity + " " + stored + " " + topicText + "\n"
	} else {
		line = identity + " " + stored + "\n"
	}

	tmp := tokenFile + ".tmp"
	fileData, _ := os.ReadFile(tokenFile)
	if err := os.WriteFile(tmp, append(fileData, []byte(line)...), 0644); err != nil {
		return nil, status.Error(codes.Internal, "could not write token file")
	}
	if err := os.Rename(tmp, tokenFile); err != nil {
		return nil, status.Error(codes.Internal, "could not save token file")
	}

	kind := "subscriber"
	if !isSub {
		kind = "publisher"
	}
	log.Printf("Registered %s %s from %s (topics: %s)", kind, identity, client, topicText)
	return &pb.RegisterReply{Token: token, Identity: identity}, nil
}

func (b *Broker) Login(ctx context.Context, req *pb.LoginRequest) (*pb.LoginReply, error) {
	if err := b.checkOpenReg(); err != nil {
		return nil, err
	}
	token := strings.TrimSpace(req.Token)
	if token == "" {
		return nil, status.Error(codes.InvalidArgument, "token required")
	}

	// Try subscriber file first
	ti, readable := b.lookupAccount(token)
	if readable && ti != nil {
		topics := ""
		if ti.Topics != nil {
			var names []string
			for t := range ti.Topics {
				names = append(names, t)
			}
			sort.Strings(names)
			topics = strings.Join(names, ",")
		} else {
			topics = "*"
		}
		return &pb.LoginReply{Type: "subscriber", Identity: ti.Identity, Topics: topics, CanCreate: false}, nil
	}

	// Try publisher file
	ti, readable = b.lookupToken(token)
	if readable && ti != nil {
		topics := ""
		if ti.Topics != nil {
			var names []string
			for t := range ti.Topics {
				names = append(names, t)
			}
			sort.Strings(names)
			topics = strings.Join(names, ",")
		}
		return &pb.LoginReply{Type: "publisher", Identity: ti.Identity, Topics: topics, CanCreate: ti.Create}, nil
	}

	return nil, status.Error(codes.Unauthenticated, "unknown token")
}

func (b *Broker) Sub(ctx context.Context, req *pb.SubRequest) (*pb.SubReply, error) {
	if err := b.checkOpenReg(); err != nil {
		return nil, err
	}
	topic := strings.TrimSpace(req.Topic)
	if !validTopic.MatchString(topic) {
		return nil, status.Error(codes.InvalidArgument, "invalid topic name")
	}

	// Get account from metadata
	md, _ := metadata.FromIncomingContext(ctx)
	vals := md.Get("authorization")
	if len(vals) == 0 {
		return nil, status.Error(codes.Unauthenticated, "missing token")
	}
	tok, ok := bearerToken(vals[0])
	if !ok {
		return nil, status.Error(codes.Unauthenticated, "malformed token")
	}

	account, err := b.authAccount(tok, topic)
	switch err {
	case nil:
	case errTopicNotAllowed:
		return nil, status.Error(codes.PermissionDenied, "topic not allowed for this account")
	default:
		return nil, status.Error(codes.Unauthenticated, err.Error())
	}

	// Subscribe account to topic
	if err := b.subscribeAccount(account, topic); err != nil {
		if errors.Is(err, errTopicNotAllowed) {
			return nil, status.Error(codes.PermissionDenied, "topic not allowed for this account")
		}
		if errors.Is(err, os.ErrNotExist) {
			return nil, status.Error(codes.NotFound, "account not found")
		}
		return nil, status.Error(codes.Internal, err.Error())
	}

	return &pb.SubReply{Status: "subscribed", Topic: topic}, nil
}

func (b *Broker) Unsub(ctx context.Context, req *pb.UnsubRequest) (*pb.UnsubReply, error) {
	if err := b.checkOpenReg(); err != nil {
		return nil, err
	}
	topic := strings.TrimSpace(req.Topic)
	if !validTopic.MatchString(topic) {
		return nil, status.Error(codes.InvalidArgument, "invalid topic name")
	}

	// Get account from metadata
	md, _ := metadata.FromIncomingContext(ctx)
	vals := md.Get("authorization")
	if len(vals) == 0 {
		return nil, status.Error(codes.Unauthenticated, "missing token")
	}
	tok, ok := bearerToken(vals[0])
	if !ok {
		return nil, status.Error(codes.Unauthenticated, "malformed token")
	}

	account, err := b.authAccount(tok, topic)
	switch err {
	case nil:
	case errTopicNotAllowed:
		return nil, status.Error(codes.PermissionDenied, "topic not allowed for this account")
	default:
		return nil, status.Error(codes.Unauthenticated, err.Error())
	}

	// Unsubscribe account from topic
	if err := b.unsubscribeAccount(account, topic); err != nil {
		if errors.Is(err, os.ErrNotExist) {
			return nil, status.Error(codes.NotFound, "subscription not found")
		}
		return nil, status.Error(codes.Internal, err.Error())
	}

	return &pb.UnsubReply{Status: "unsubscribed", Topic: topic}, nil
}

func (b *Broker) ListSubscriptions(ctx context.Context, req *pb.ListSubscriptionsRequest) (*pb.ListSubscriptionsReply, error) {
	if err := b.checkOpenReg(); err != nil {
		return nil, err
	}

	// Get account from metadata
	md, _ := metadata.FromIncomingContext(ctx)
	vals := md.Get("authorization")
	if len(vals) == 0 {
		return nil, status.Error(codes.Unauthenticated, "missing token")
	}
	tok, ok := bearerToken(vals[0])
	if !ok {
		return nil, status.Error(codes.Unauthenticated, "malformed token")
	}

	// Try subscriber account
	account, err := b.authAccount(tok, "")
	if err != nil {
		// Try publisher token
		ti, readable := b.lookupToken(tok)
		if readable && ti != nil {
			topics, err := b.listEnteredTopics(ti.Identity)
			if err != nil {
				return nil, status.Error(codes.Internal, err.Error())
			}
			return &pb.ListSubscriptionsReply{Topics: topics, Identity: ti.Identity}, nil
		}
		return nil, status.Error(codes.Unauthenticated, "unknown token")
	}

	topics, err := b.listSubscriptions(account)
	if err != nil {
		return nil, status.Error(codes.Internal, err.Error())
	}
	return &pb.ListSubscriptionsReply{Topics: topics, Identity: account}, nil
}

func (b *Broker) EnterTopic(ctx context.Context, req *pb.EnterTopicRequest) (*pb.EnterTopicReply, error) {
	if err := b.checkOpenReg(); err != nil {
		return nil, err
	}
	topic := strings.TrimSpace(req.Topic)
	if !validTopic.MatchString(topic) {
		return nil, status.Error(codes.InvalidArgument, "invalid topic name")
	}

	// Get publisher from metadata
	md, _ := metadata.FromIncomingContext(ctx)
	vals := md.Get("authorization")
	if len(vals) == 0 {
		return nil, status.Error(codes.Unauthenticated, "missing token")
	}
	tok, ok := bearerToken(vals[0])
	if !ok {
		return nil, status.Error(codes.Unauthenticated, "malformed token")
	}

	ti, readable := b.lookupToken(tok)
	if !readable || ti == nil {
		return nil, status.Error(codes.Unauthenticated, "unknown publisher token")
	}

	// Enter topic
	if err := b.enterTopic(ti.Identity, topic); err != nil {
		if errors.Is(err, errTopicNotAllowed) {
			return nil, status.Error(codes.PermissionDenied, "topic not allowed for this publisher")
		}
		if errors.Is(err, os.ErrNotExist) {
			return nil, status.Error(codes.NotFound, "publisher not found")
		}
		return nil, status.Error(codes.Internal, err.Error())
	}

	return &pb.EnterTopicReply{Status: "entered", Topic: topic}, nil
}

func (b *Broker) LeaveTopic(ctx context.Context, req *pb.LeaveTopicRequest) (*pb.LeaveTopicReply, error) {
	if err := b.checkOpenReg(); err != nil {
		return nil, err
	}
	topic := strings.TrimSpace(req.Topic)
	if !validTopic.MatchString(topic) {
		return nil, status.Error(codes.InvalidArgument, "invalid topic name")
	}

	// Get publisher from metadata
	md, _ := metadata.FromIncomingContext(ctx)
	vals := md.Get("authorization")
	if len(vals) == 0 {
		return nil, status.Error(codes.Unauthenticated, "missing token")
	}
	tok, ok := bearerToken(vals[0])
	if !ok {
		return nil, status.Error(codes.Unauthenticated, "malformed token")
	}

	ti, readable := b.lookupToken(tok)
	if !readable || ti == nil {
		return nil, status.Error(codes.Unauthenticated, "unknown publisher token")
	}

	// Leave topic
	if err := b.leaveTopic(ti.Identity, topic); err != nil {
		if errors.Is(err, os.ErrNotExist) {
			return nil, status.Error(codes.NotFound, "topic not entered")
		}
		return nil, status.Error(codes.Internal, err.Error())
	}

	return &pb.LeaveTopicReply{Status: "left", Topic: topic}, nil
}

// joinTopics converts a topic map to a comma-separated string
func joinTopics(topics map[string]bool, create bool) string {
	if len(topics) == 0 && !create {
		return ""
	}
	var out []string
	for t := range topics {
		out = append(out, t)
	}
	sort.Strings(out)
	if create {
		out = append(out, "*")
	}
	return strings.Join(out, ",")
}

func main() {
	addr := flag.String("addr", ":5000", "listen address")
	dataDir := flag.String("data", "broker-data", "data directory")
	tokens := flag.String("tokens", "tokens.txt", "tokens file")
<<<<<<< Updated upstream
	flag.Parse()

	b := NewBroker(*dataDir, *tokens)
=======
	subs := flag.String("subscribers", "subscribers.txt", "subscriber accounts file (optional)")
	openReg := flag.Bool("open-registration", false, "enable interactive registration and topic management endpoints")
	flag.Parse()

	b := NewBroker(*dataDir, *tokens, *subs, *openReg)
>>>>>>> Stashed changes
	abs, _ := filepath.Abs(*tokens)
	log.Printf("Tokens file: %s (read on every publish)", abs)
	if *openReg {
		log.Printf("Self-service registration ENABLED")
	}
	lis, err := net.Listen("tcp", *addr)
	if err != nil {
		log.Fatalf("listen: %v", err)
	}
	srv := grpc.NewServer(grpc.KeepaliveParams(keepalive.ServerParameters{
		Time:    30 * time.Second, // ping a silent client every 30 s
		Timeout: 10 * time.Second, // close the connection if the ping is not answered
	}))
	pb.RegisterBrokerServer(srv, b)
	log.Printf("gRPC broker listening on %s", *addr)
	if err := srv.Serve(lis); err != nil {
		log.Fatalf("serve: %v", err)
	}
}
