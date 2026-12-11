package main

import (
	"bytes"
	"encoding/json"
	"flag"
	"fmt"
	"io"
	"log"
	"net/http"
	"os"
	"path/filepath"
	"regexp"
	"sort"
	"strconv"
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
	// skip is the newest id the topic had when this subscriber subscribed. A message
	// with an id up to skip is not queued by push: it was either sent in the resume
	// replay already or was published before the subscription.
	skip  int64
	mu    sync.Mutex
	queue []Message
	wake  chan struct{} // holds at most one signal: the queue is not empty
}

// push appends a message to the queue. It never blocks.
func (s *subscriber) push(m Message) {
	if m.ID <= s.skip {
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
func (s *subscriber) take() []Message {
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
	Name        string
	NextID      int64
	Messages    []Message
	Subscribers map[*subscriber]struct{}
	loadErr     error // set when messages.json could not be read; publishes are refused
	journaled   int   // messages in the journal not yet folded into messages.json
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

	// tokens remembers the last state of the tokens file written to the log.
	tokens tokenCache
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

// appendJournal adds one message to the end of the topic's journal and flushes it
// to disk before returning. The caller holds t.pubMu and t.mu. If the write fails,
// the journal is cut back to its old length, so a refused message never comes back.
func (b *Broker) appendJournal(t *Topic, m Message) error {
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
		var m Message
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
	ti, readable := b.lookupToken(strings.TrimSpace(auth[7:]))
	if !readable {
		w.Header().Set("WWW-Authenticate", "Bearer")
		w.WriteHeader(401)
		log.Printf("Publish unauthorized (tokens file unreadable) %s topic=%s", r.RemoteAddr, topicName)
		return
	}
	if ti == nil {
		w.Header().Set("WWW-Authenticate", "Bearer")
		w.WriteHeader(401)
		log.Printf("Publish unauthorized (unknown token) %s topic=%s", r.RemoteAddr, topicName)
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
	if err := b.appendJournal(t, msg); err != nil {
		// not saved, so not accepted: take the message back out
		t.Messages = t.Messages[:len(t.Messages)-1]
		t.mu.Unlock()
		t.pubMu.Unlock()
		w.WriteHeader(500)
		log.Printf("Publish failed (not saved) topic=%s from %s: %v", topicName, r.RemoteAddr, err)
		return
	}
	t.NextID++
	t.journaled++
	if t.journaled >= compactEvery {
		if err := b.compact(t); err != nil {
			// not fatal: every message is already in the journal
			log.Printf("WARN topic=%s: snapshot not updated, journal kept: %v", topicName, err)
		}
	}
	t.mu.Unlock()
	b.deliver <- msg // waits here only when the delivery loop is far behind
	t.pubMu.Unlock()

	writeJSON(w, 202, msg)
	log.Printf("Publish accepted id=%d topic=%s from %s", msg.ID, topicName, r.RemoteAddr)
}

func (b *Broker) stream(w http.ResponseWriter, r *http.Request, topicName string) {
	// Optional ?after=<id>: the id of the last message the subscriber has seen. The
	// broker then sends the messages with a higher id first. Optional ?client=<name>
	// is only used in the log.
	q := r.URL.Query()
	hasAfter := q.Has("after")
	var after int64
	if hasAfter {
		n, err := strconv.ParseInt(q.Get("after"), 10, 64)
		if err != nil || n < 0 {
			log.Printf("400 invalid after=%q topic=%s from %s", q.Get("after"), topicName, r.RemoteAddr)
			w.WriteHeader(400)
			return
		}
		after = n
	}
	name := q.Get("client")
	if len(name) > 64 {
		name = name[:64]
	}

	t := b.topic(topicName)
	s := &subscriber{client: r.RemoteAddr, wake: make(chan struct{}, 1)}

	// Subscribing and taking the replay happen under one lock, so no message falls
	// between the replay and the live messages: everything with an id up to head is
	// in the replay (or is deliberately skipped), everything after it is queued by
	// the delivery loop because the subscriber is already registered.
	t.mu.Lock()
	head := t.NextID - 1
	var replay []Message
	resume := "no"
	if hasAfter {
		if after > head {
			log.Printf("WARN topic=%s: resume point %d is ahead of the newest id %d (the broker data was probably reset); sending everything", topicName, after, head)
			after = 0
		}
		i := sort.Search(len(t.Messages), func(i int) bool { return t.Messages[i].ID > after })
		replay = append(replay, t.Messages[i:]...)
		resume = fmt.Sprintf("after id %d, %d missed messages", after, len(replay))
	}
	s.skip = head
	s.queue = replay
	t.Subscribers[s] = struct{}{}
	t.mu.Unlock()
	log.Printf("Subscriber added topic=%s %s client=%q resume=%s", topicName, r.RemoteAddr, name, resume)
	defer func() {
		t.mu.Lock()
		delete(t.Subscribers, s)
		t.mu.Unlock()
		log.Printf("Subscriber gone topic=%s %s client=%q", topicName, r.RemoteAddr, name)
	}()

	w.Header().Set("Content-Type", "application/x-ndjson")
	// X-Last-Id is the newest id of the topic when the subscription started.
	w.Header().Set("X-Last-Id", strconv.FormatInt(head, 10))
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
	abs, _ := filepath.Abs(*tokens)
	log.Printf("Tokens file: %s (read on every publish)", abs)
	log.Printf("Broker listening on %s", *addr)
	log.Fatal(http.ListenAndServe(*addr, b))
}
