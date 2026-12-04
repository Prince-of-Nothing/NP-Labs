package main

import (
	"encoding/json"
	"flag"
	"io"
	"log"
	"net/http"
	"os"
	"path/filepath"
	"regexp"
	"strings"
	"sync"
	"time"
)

type Message struct {
	ID     int64     `json:"id"`
	Topic  string    `json:"topic"`
	Sender string    `json:"sender"`
	Body   string    `json:"body"`
	Time   time.Time `json:"time"`
}

// maxBody limits one publish request. A larger body is refused with 413.
const maxBody = 1 << 20

// writeTimeout is how long one write to a subscriber may stall before the
// broker decides that subscriber can no longer receive, and removes it.
const writeTimeout = 30 * time.Second

// subscriber is one open answer of GET /topics/{topic}/stream. Deliveries are
// appended to its queue without blocking, so a slow subscriber never holds up
// the others. Its stream handler writes the queue out in order.
type subscriber struct {
	client string
	mu     sync.Mutex
	queue  []Message
	wake   chan struct{} // holds at most one signal: the queue is not empty
}

// push appends a message to the queue. It never blocks.
func (s *subscriber) push(m Message) {
	s.mu.Lock()
	s.queue = append(s.queue, m)
	s.mu.Unlock()
	select {
	case s.wake <- struct{}{}:
	default: // a signal is already waiting
	}
}

// take removes and returns everything queued so far.
func (s *subscriber) take() []Message {
	s.mu.Lock()
	defer s.mu.Unlock()
	batch := s.queue
	s.queue = nil
	return batch
}

// Topic holds the messages of one topic. mu protects its fields. pubMu makes one
// publish at a time: take the id, store the message, write the file and queue the
// delivery all happen under it, so the ids, the file and the delivery order agree.
type Topic struct {
	Name        string
	NextID      int64
	Messages    []Message
	Subscribers map[*subscriber]struct{}
	loadErr     error // set when messages.json could not be read; publishes are refused
	mu          sync.Mutex
	pubMu       sync.Mutex
}

type Broker struct {
	dataDir    string
	tokensFile string
	mu         sync.Mutex // protects topics
	topics     map[string]*Topic

	// Published messages waiting for delivery, in publish order. A publish waits
	// here only when the deliveries are far behind (backpressure).
	deliver chan Message
}

// validTopic: letters, digits, '-' and '_', 1 to 64 characters. A topic name is
// used as a directory name, so nothing else is allowed.
var validTopic = regexp.MustCompile(`^[A-Za-z0-9_-]{1,64}$`)

func newTopic(name string) *Topic {
	return &Topic{Name: name, NextID: 1, Subscribers: map[*subscriber]struct{}{}}
}

func NewBroker(dataDir, tokensFile string) *Broker {
	b := &Broker{
		dataDir:    dataDir,
		tokensFile: tokensFile,
		topics:     map[string]*Topic{},
		deliver:    make(chan Message, 1024),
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
			var msgs []Message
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

// persist writes the topic's messages to messages.json through a temporary file,
// so a crash in the middle of a write leaves the old file in place. The caller
// holds t.mu, so the file always holds the latest state and two writes for one
// topic never overlap.
func (b *Broker) persist(t *Topic) error {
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

// deliveryLoop takes the published messages, in publish order, and queues each one
// for every subscriber of its topic. Queuing never blocks, so the order is kept and
// no subscriber can hold up the others. Each stream handler writes its own queue.
func (b *Broker) deliveryLoop() {
	for msg := range b.deliver {
		b.mu.Lock()
		t := b.topics[msg.Topic]
		b.mu.Unlock()
		if t == nil {
			continue
		}
		t.mu.Lock()
		subs := make([]*subscriber, 0, len(t.Subscribers))
		for s := range t.Subscribers {
			subs = append(subs, s)
		}
		t.mu.Unlock()
		for _, s := range subs {
			s.push(msg)
		}
	}
}

type TokenInfo struct {
	Publisher string
	Topics    map[string]bool
}

func (b *Broker) token(tok string) *TokenInfo {
	data, err := os.ReadFile(b.tokensFile)
	if err != nil {
		return nil
	}
	for _, line := range strings.Split(string(data), "\n") {
		// tolerate a UTF-8 BOM written by Windows editors (Notepad, PowerShell)
		line = strings.TrimPrefix(line, "\uFEFF")
		parts := strings.Fields(line)
		if len(parts) < 3 {
			continue
		}
		if parts[0] == tok {
			ti := &TokenInfo{Publisher: parts[1], Topics: map[string]bool{}}
			for _, t := range strings.Split(parts[2], ",") {
				ti.Topics[t] = true
			}
			return ti
		}
	}
	return nil
}

func (b *Broker) ServeHTTP(w http.ResponseWriter, r *http.Request) {
	path := strings.TrimSuffix(r.URL.Path, "/")
	log.Printf("%s %s from %s", r.Method, path, r.RemoteAddr)

	if r.Method == "GET" && path == "/topics" {
		b.mu.Lock()
		out := make([]map[string]interface{}, 0, len(b.topics))
		for name, t := range b.topics {
			t.mu.Lock()
			out = append(out, map[string]interface{}{"topic": name, "size": len(t.Messages)})
			t.mu.Unlock()
		}
		b.mu.Unlock()
		writeJSON(w, 200, out)
		return
	}

	rest := strings.TrimPrefix(path, "/topics/")
	if r.Method == "POST" && strings.HasPrefix(path, "/topics/") && strings.HasSuffix(rest, "/messages") {
		name := strings.TrimSuffix(rest, "/messages")
		if !validTopic.MatchString(name) {
			log.Printf("400 invalid topic name %q from %s", name, r.RemoteAddr)
			w.WriteHeader(400)
			return
		}
		b.publish(w, r, name)
		return
	}

	if r.Method == "GET" && strings.HasPrefix(path, "/topics/") && strings.HasSuffix(rest, "/stream") {
		name := strings.TrimSuffix(rest, "/stream")
		if !validTopic.MatchString(name) {
			log.Printf("400 invalid topic name %q from %s", name, r.RemoteAddr)
			w.WriteHeader(400)
			return
		}
		b.stream(w, r, name)
		return
	}

	log.Printf("404 %s %s from %s", r.Method, path, r.RemoteAddr)
	http.NotFound(w, r)
}

func (b *Broker) publish(w http.ResponseWriter, r *http.Request, topicName string) {
	// A token from the tokens file is always required. With no tokens file no
	// token can match, so every publish is refused (fail closed).
	auth := r.Header.Get("Authorization")
	if !strings.HasPrefix(strings.ToLower(auth), "bearer ") {
		w.Header().Set("WWW-Authenticate", "Bearer")
		w.WriteHeader(401)
		log.Printf("Publish unauthorized (no token) %s topic=%s", r.RemoteAddr, topicName)
		return
	}
	ti := b.token(strings.TrimSpace(auth[7:]))
	if ti == nil {
		w.Header().Set("WWW-Authenticate", "Bearer")
		w.WriteHeader(401)
		log.Printf("Publish unauthorized (unknown token, or no tokens file) %s topic=%s", r.RemoteAddr, topicName)
		return
	}
	if !ti.Topics[topicName] {
		w.WriteHeader(403)
		log.Printf("Publish forbidden %s topic=%s", r.RemoteAddr, topicName)
		return
	}

	body, err := io.ReadAll(http.MaxBytesReader(w, r.Body, maxBody))
	if err != nil {
		w.WriteHeader(413)
		log.Printf("413 body too large or unreadable topic=%s from %s: %v", topicName, r.RemoteAddr, err)
		return
	}
	// The body must be a JSON object. "null" decodes without error, so check for a map.
	var probe map[string]json.RawMessage
	if err := json.Unmarshal(body, &probe); err != nil || probe == nil {
		w.WriteHeader(400)
		log.Printf("400 invalid json from %s topic=%s", r.RemoteAddr, topicName)
		return
	}
	// The sender is the token's publisher; a "sender" field in the body is ignored.
	var in struct {
		Sender string `json:"sender"`
		Body   string `json:"body"`
	}
	if err := json.Unmarshal(body, &in); err != nil {
		w.WriteHeader(400)
		log.Printf("400 malformed message from %s topic=%s: %v", r.RemoteAddr, topicName, err)
		return
	}

	t := b.topic(topicName)
	if t.loadErr != nil {
		w.WriteHeader(500)
		log.Printf("Publish refused topic=%s from %s: messages.json is unreadable (%v)", topicName, r.RemoteAddr, t.loadErr)
		return
	}
	t.pubMu.Lock() // one publish at a time per topic: ids, the file and the delivery order agree
	t.mu.Lock()
	msg := Message{ID: t.NextID, Topic: topicName, Sender: ti.Publisher, Body: in.Body, Time: time.Now().UTC()}
	t.Messages = append(t.Messages, msg)
	if err := b.persist(t); err != nil {
		// not saved, so not accepted: take the message back out
		t.Messages = t.Messages[:len(t.Messages)-1]
		t.mu.Unlock()
		t.pubMu.Unlock()
		w.WriteHeader(500)
		log.Printf("Publish failed (not saved) topic=%s from %s: %v", topicName, r.RemoteAddr, err)
		return
	}
	t.NextID++
	t.mu.Unlock()
	b.deliver <- msg // waits here only when the delivery loop is far behind
	t.pubMu.Unlock()

	writeJSON(w, 202, msg)
	log.Printf("Publish accepted id=%d topic=%s from %s", msg.ID, topicName, r.RemoteAddr)
}

func (b *Broker) stream(w http.ResponseWriter, r *http.Request, topicName string) {
	t := b.topic(topicName)
	s := &subscriber{client: r.RemoteAddr, wake: make(chan struct{}, 1)}
	t.mu.Lock()
	t.Subscribers[s] = struct{}{}
	t.mu.Unlock()
	log.Printf("Subscriber added topic=%s %s", topicName, r.RemoteAddr)
	defer func() {
		t.mu.Lock()
		delete(t.Subscribers, s)
		t.mu.Unlock()
		log.Printf("Subscriber gone topic=%s %s", topicName, r.RemoteAddr)
	}()

	w.Header().Set("Content-Type", "application/x-ndjson")
	w.WriteHeader(200)
	rc := http.NewResponseController(w)
	// send the status and headers now, so the subscriber knows it is subscribed
	if err := rc.Flush(); err != nil {
		return
	}
	enc := json.NewEncoder(w)
	for {
		batch := s.take()
		if len(batch) == 0 {
			select {
			case <-s.wake:
				continue
			case <-r.Context().Done():
				return
			}
		}
		for _, m := range batch {
			// A write that stalls for writeTimeout means the subscriber cannot receive
			// any more. Only then is it removed; a slow subscriber keeps its messages.
			_ = rc.SetWriteDeadline(time.Now().Add(writeTimeout))
			if err := enc.Encode(m); err != nil {
				log.Printf("Subscriber dropped topic=%s %s: write failed or stalled: %v", topicName, r.RemoteAddr, err)
				return
			}
			if err := rc.Flush(); err != nil {
				log.Printf("Subscriber dropped topic=%s %s: write failed or stalled: %v", topicName, r.RemoteAddr, err)
				return
			}
			log.Printf("Delivered id=%d topic=%s to %s", m.ID, m.Topic, r.RemoteAddr)
		}
	}
}

func writeJSON(w http.ResponseWriter, status int, v interface{}) {
	w.Header().Set("Content-Type", "application/json")
	w.WriteHeader(status)
	_ = json.NewEncoder(w).Encode(v)
}

func main() {
	addr := flag.String("addr", ":8080", "listen address")
	dataDir := flag.String("data", "broker-data", "data directory")
	tokens := flag.String("tokens", "tokens.txt", "tokens file")
	flag.Parse()
	b := NewBroker(*dataDir, *tokens)
	log.Printf("Broker listening on %s", *addr)
	log.Fatal(http.ListenAndServe(*addr, b))
}
