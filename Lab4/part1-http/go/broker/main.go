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
	"strings"
	"sync"
	"time"

	"golang.org/x/time/rate"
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

<<<<<<< Updated upstream
	// tokens remembers the last state of the tokens file written to the log.
	tokens tokenCache
=======
	// tokens and accounts remember the last state of the tokens file and of the
	// subscribers file written to the log.
	tokens     credCache
	accounts   credCache
	createMu   sync.Mutex // one topic is created at a time (ownership.go)
	pos        *posStore  // positions of the subscriber accounts
	openReg    bool       // allow self-service registration
	regLimiters map[string]*rate.Limiter // per-IP rate limiters
	regLimiterMu sync.Mutex
>>>>>>> Stashed changes
}

// validTopic: letters, digits, '-' and '_', 1 to 64 characters. A topic name is
// used as a directory name, so nothing else is allowed.
var validTopic = regexp.MustCompile(`^[A-Za-z0-9_-]{1,64}$`)

func newTopic(name string) *Topic {
	return &Topic{Name: name, NextID: 1, Subscribers: map[*subscriber]struct{}{}}
}

<<<<<<< Updated upstream
func NewBroker(dataDir, tokensFile string) *Broker {
	b := &Broker{
		dataDir:    dataDir,
		tokensFile: tokensFile,
		topics:     map[string]*Topic{},
		deliver:    make(chan Message, 1024),
=======
func NewBroker(dataDir, tokensFile, subsFile string, openReg bool) *Broker {
	b := &Broker{
		dataDir:     dataDir,
		tokensFile:  tokensFile,
		subsFile:    subsFile,
		topics:      map[string]*Topic{},
		deliver:     make(chan Message, 1024),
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

<<<<<<< Updated upstream
	if r.Method == "GET" && path == "/topics" {
=======
	// New interactive endpoints (opt-in via -open-registration)
	if b.openReg && strings.HasPrefix(path, "/accounts/") {
		b.handleAccounts(w, r, path)
		return
	}

	// Subscription management endpoints (require account token)
	if strings.HasPrefix(path, "/subscriptions") {
		b.handleSubscriptions(w, r, path)
		return
	}

	// Publisher topic entry endpoints (require publisher token)
	if strings.HasPrefix(path, "/publishers/topics") {
		b.handlePublisherTopics(w, r, path)
		return
	}

	isList := path == "/topics"
	rest := strings.TrimPrefix(path, "/topics/")
	isPublish := strings.HasPrefix(path, "/topics/") && strings.HasSuffix(rest, "/messages")
	isStream := strings.HasPrefix(path, "/topics/") && strings.HasSuffix(rest, "/stream")
	isAck := strings.HasPrefix(path, "/topics/") && strings.HasSuffix(rest, "/ack")

	if r.Method == "GET" && isList {
>>>>>>> Stashed changes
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
<<<<<<< Updated upstream
		log.Printf("Publish forbidden %s topic=%s", r.RemoteAddr, topicName)
=======
		log.Printf("Publish forbidden %s topic=%s publisher=%s", r.RemoteAddr, topicName, ti.Identity)
>>>>>>> Stashed changes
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

<<<<<<< Updated upstream
=======
	if strings.TrimSpace(in.Body) == "" {
		w.WriteHeader(400)
		log.Printf("400 message without a body from %s topic=%s", r.RemoteAddr, topicName)
		return
	}

	if acc == accessCreate {
		// the publisher may create topics and this name is free: it becomes the topic's owner
		if err := b.createTopic(topicName, ti.Identity); err != nil {
			if errors.Is(err, errTopicTaken) {
				w.WriteHeader(403)
				log.Printf("Publish forbidden %s topic=%s publisher=%s: the topic belongs to another publisher", r.RemoteAddr, topicName, ti.Identity)
			} else {
				w.WriteHeader(500)
				log.Printf("Publish failed (topic not created) topic=%s from %s: %v", topicName, r.RemoteAddr, err)
			}
			return
		}
		log.Printf("Topic created topic=%s owner=%s from %s", topicName, ti.Identity, r.RemoteAddr)
	} else {
		// For existing topics, check if publisher has entered the topic (unless they own it or have it in token list)
		owner, exists := b.ownerOf(topicName)
		hasInToken := ti.Topics[topicName]
		if !(hasInToken || (exists && owner == ti.Identity)) {
			// Must have entered the topic
			if !b.hasEnteredTopic(ti.Identity, topicName) {
				w.WriteHeader(403)
				log.Printf("Publish forbidden %s topic=%s publisher=%s: publisher has not entered this topic (use POST /publishers/topics/%s)", r.RemoteAddr, topicName, ti.Identity, topicName)
				return
			}
		}
	}

>>>>>>> Stashed changes
	t := b.topic(topicName)
	if t.loadErr != nil {
		w.WriteHeader(500)
		log.Printf("Publish refused topic=%s from %s: messages.json is unreadable (%v)", topicName, r.RemoteAddr, t.loadErr)
		return
	}
	t.pubMu.Lock() // one publish at a time per topic: ids, the file and the delivery order agree
	t.mu.Lock()
	msg := Message{ID: t.NextID, Topic: topicName, Sender: ti.Identity, Body: in.Body, Time: time.Now().UTC()}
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

// --- Account registration and login (opt-in via -open-registration) ---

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

func (b *Broker) handleAccounts(w http.ResponseWriter, r *http.Request, path string) {
	// Rate limiting per IP for register endpoints
	rest := strings.TrimPrefix(path, "/accounts/")
	isRegister := (r.Method == "POST" && (rest == "subscribers" || rest == "publishers"))
	if isRegister {
		ip := strings.Split(r.RemoteAddr, ":")[0]
		if !b.getRegLimiter(ip).Allow() {
			w.Header().Set("Retry-After", "1")
			w.WriteHeader(429)
			log.Printf("429 registration rate limited from %s", r.RemoteAddr)
			return
		}
	}

	switch {
	case r.Method == "POST" && rest == "subscribers":
		b.registerAccount(w, r, true)
	case r.Method == "POST" && rest == "publishers":
		b.registerAccount(w, r, false)
	case r.Method == "POST" && rest == "login":
		b.loginAccount(w, r)
	default:
		w.WriteHeader(404)
	}
}

// registerAccount creates a new subscriber or publisher account.
// Body: {"password": "secret", "topics": "topic1,topic2"} (topics optional, default empty)
// Returns: {"token": "label_password", "identity": "id-<16hex>"}
func (b *Broker) registerAccount(w http.ResponseWriter, r *http.Request, isSubscriber bool) {
	var in struct {
		Password string `json:"password"`
		Topics   string `json:"topics"`
	}
	body, err := io.ReadAll(http.MaxBytesReader(w, r.Body, 4096))
	if err != nil {
		w.WriteHeader(400)
		return
	}
	if err := json.Unmarshal(body, &in); err != nil {
		w.WriteHeader(400)
		return
	}
	password := strings.TrimSpace(in.Password)
	if password == "" {
		w.WriteHeader(400)
		return
	}

	// Parse and validate topics
	var topics []string
	if strings.TrimSpace(in.Topics) != "" {
		for _, t := range strings.Split(in.Topics, ",") {
			t = strings.TrimSpace(t)
			if t == "*" {
				if isSubscriber {
					topics = nil // nil means all topics
					break
				} else {
					topics = append(topics, "*") // for publishers, * means can create
				}
				continue
			}
			if !validTopic.MatchString(t) {
				w.WriteHeader(400)
				log.Printf("400 invalid topic name %q in registration from %s", t, r.RemoteAddr)
				return
			}
			topics = append(topics, t)
		}
	}

	// Derive label from first topic or use default
	label := defaultLabel(in.Topics, isSubscriber)

	// Token format: label_password
	token := label + "_" + password

	// Check if account already exists
	file := b.subsFile
	if !isSubscriber {
		file = b.tokensFile
	}
	data, err := os.ReadFile(file)
	if err == nil {
		lines, _ := parseLines(decodeTokens(data), isSubscriber)
		for _, l := range lines {
			if secretMatches(l.secret, token) {
				// Account exists - return existing identity (login-like behavior)
				identity := l.info.Identity
				writeJSON(w, 200, map[string]string{
					"token":     token,
					"identity":  identity,
				})
				kind := "subscriber"
				if !isSubscriber {
					kind = "publisher"
				}
				log.Printf("Login %s identity=%s from %s", kind, identity, r.RemoteAddr)
				return
			}
		}
	}

	// Store as hash
	stored, err := storeToken(token)
	if err != nil {
		w.WriteHeader(500)
		return
	}

	identity := identityOf(stored)

	// Build line for file in new format: identity stored_secret topics...
	topicText := ""
	if isSubscriber && topics == nil {
		topicText = "*"
	} else if len(topics) > 0 {
		topicText = strings.Join(topics, ",")
	}
	var line string
	if topicText != "" {
		line = identity + " " + stored + " " + strings.ReplaceAll(topicText, ",", " ") + "\n"
	} else {
		line = identity + " " + stored + "\n"
	}

	// Append to file (atomic write)
	tmp := file + ".tmp"
	fileData, _ := os.ReadFile(file)
	if err := os.WriteFile(tmp, append(fileData, []byte(line)...), 0644); err != nil {
		w.WriteHeader(500)
		return
	}
	if err := os.Rename(tmp, file); err != nil {
		w.WriteHeader(500)
		return
	}

	// Return token and identity
	writeJSON(w, 201, map[string]string{
		"token":     token,
		"identity":  identity,
	})
	kind := "subscriber"
	if !isSubscriber {
		kind = "publisher"
	}
	log.Printf("Registered %s identity=%s from %s", kind, identity, r.RemoteAddr)
}

// loginAccount verifies a token and returns account info.
// Body: {"token": "label_secret"}
// Returns: {"type": "subscriber|publisher", "identity": "id-...", "topics": "...", "canCreate": true/false}
func (b *Broker) loginAccount(w http.ResponseWriter, r *http.Request) {
	var in struct {
		Token string `json:"token"`
	}
	body, err := io.ReadAll(http.MaxBytesReader(w, r.Body, 4096))
	if err != nil {
		w.WriteHeader(400)
		return
	}
	if err := json.Unmarshal(body, &in); err != nil {
		w.WriteHeader(400)
		return
	}
	tok := strings.TrimSpace(in.Token)
	if tok == "" {
		w.WriteHeader(400)
		return
	}

	// Try as publisher token first
	ti, readable := b.lookupToken(tok)
	if readable && ti != nil {
		topics := joinTopics(ti.Topics, ti.Create)
		writeJSON(w, 200, map[string]interface{}{
			"type":      "publisher",
			"identity":  ti.Identity,
			"topics":    topics,
			"canCreate": ti.Create,
		})
		return
	}

	// Try as subscriber account
	ai, readable := b.lookupAccount(tok)
	if !readable {
		w.Header().Set("WWW-Authenticate", "Bearer")
		w.WriteHeader(401)
		return
	}
	if ai == nil {
		w.Header().Set("WWW-Authenticate", "Bearer")
		w.WriteHeader(401)
		return
	}

	var topics string
	if ai.Topics == nil {
		topics = "*"
	} else {
		topics = joinTopics(ai.Topics, false)
	}
	writeJSON(w, 200, map[string]interface{}{
		"type":     "subscriber",
		"identity": ai.Identity,
		"topics":   topics,
	})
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

// --- Subscription management (subscriber side) ---

func (b *Broker) handleSubscriptions(w http.ResponseWriter, r *http.Request, path string) {
	auth := r.Header.Get("Authorization")
	if !strings.HasPrefix(strings.ToLower(auth), "bearer ") {
		w.Header().Set("WWW-Authenticate", "Bearer")
		w.WriteHeader(401)
		return
	}
	tok := strings.TrimSpace(auth[7:])
	account, err := b.authAccount(tok, "") // empty topic = just check token validity
	switch err {
	case nil:
	case errTopicNotAllowed:
		// token is valid but empty topic check passed
	default:
		w.Header().Set("WWW-Authenticate", "Bearer")
		w.WriteHeader(401)
		log.Printf("401 invalid subscription token from %s", r.RemoteAddr)
		return
	}

	rest := strings.TrimPrefix(path, "/subscriptions")
	switch {
	case r.Method == "GET" && (rest == "" || rest == "/"):
		b.listSubscriptions(w, account)
	case r.Method == "PUT" && strings.HasPrefix(rest, "/"):
		topic := strings.TrimPrefix(rest, "/")
		if !validTopic.MatchString(topic) {
			w.WriteHeader(400)
			return
		}
		b.subscribeAccount(w, account, topic)
	case r.Method == "DELETE" && strings.HasPrefix(rest, "/"):
		topic := strings.TrimPrefix(rest, "/")
		if !validTopic.MatchString(topic) {
			w.WriteHeader(400)
			return
		}
		b.unsubscribeAccount(w, account, topic)
	default:
		w.WriteHeader(404)
	}
}

// listSubscriptions returns the topics the account is actively subscribed to
func (b *Broker) listSubscriptions(w http.ResponseWriter, account string) {
	// Read active subscriptions from file
	subFile := filepath.Join(b.dataDir, ".positions", "subscriptions_"+account+".txt")
	data, err := os.ReadFile(subFile)
	var topics []string
	if err == nil {
		for _, line := range strings.Split(string(data), "\n") {
			line = strings.TrimSpace(line)
			if line != "" {
				topics = append(topics, line)
			}
		}
	}
	sort.Strings(topics)
	writeJSON(w, 200, map[string]interface{}{"topics": topics, "identity": account})
}

// lookupAccountByIdentity finds an account by its identity (for listing)
func (b *Broker) lookupAccountByIdentity(identity string) (*TokenInfo, bool) {
	data, err := os.ReadFile(b.subsFile)
	if err != nil {
		return nil, false
	}
	lines, _ := parseAccounts(decodeTokens(data))
	for _, l := range lines {
		if l.info.Identity == identity {
			return &l.info, true
		}
	}
	return nil, false
}

// subscribeAccount adds a topic to the account's subscription (if allowed by grant list)
func (b *Broker) subscribeAccount(w http.ResponseWriter, account, topic string) {
	// Check if topic is in account's grant list (ceiling)
	ti, _ := b.lookupAccountByIdentity(account)
	if ti == nil {
		w.WriteHeader(404)
		return
	}
	if ti.Topics != nil && !ti.Topics[topic] {
		w.WriteHeader(403)
		log.Printf("403 account %s may not subscribe to topic=%s (not in grant list)", account, topic)
		return
	}

	// Add to account's active subscriptions (stored in a new file or extended format)
	// For now, we track active subscriptions in a separate file: subscriptions_<identity>.txt
	subFile := filepath.Join(b.dataDir, ".positions", "subscriptions_"+account+".txt")
	os.MkdirAll(filepath.Dir(subFile), 0755)

	// Read current subscriptions
	subs := map[string]bool{}
	if data, err := os.ReadFile(subFile); err == nil {
		for _, line := range strings.Split(string(data), "\n") {
			line = strings.TrimSpace(line)
			if line != "" {
				subs[line] = true
			}
		}
	}

	if subs[topic] {
		writeJSON(w, 200, map[string]string{"status": "already subscribed", "topic": topic})
		return
	}

	subs[topic] = true
	var lines []string
	for t := range subs {
		lines = append(lines, t)
	}
	sort.Strings(lines)
	if err := os.WriteFile(subFile, []byte(strings.Join(lines, "\n")+"\n"), 0644); err != nil {
		w.WriteHeader(500)
		return
	}

	writeJSON(w, 201, map[string]string{"status": "subscribed", "topic": topic})
	log.Printf("Account %s subscribed to topic=%s", account, topic)
}

// unsubscribeAccount removes a topic from the account's subscription (keeps position)
func (b *Broker) unsubscribeAccount(w http.ResponseWriter, account, topic string) {
	subFile := filepath.Join(b.dataDir, ".positions", "subscriptions_"+account+".txt")
	data, err := os.ReadFile(subFile)
	if err != nil {
		if os.IsNotExist(err) {
			w.WriteHeader(404)
			return
		}
		w.WriteHeader(500)
		return
	}

	subs := map[string]bool{}
	for _, line := range strings.Split(string(data), "\n") {
		line = strings.TrimSpace(line)
		if line != "" {
			subs[line] = true
		}
	}

	if !subs[topic] {
		w.WriteHeader(404)
		return
	}

	delete(subs, topic)
	var lines []string
	for t := range subs {
		lines = append(lines, t)
	}
	sort.Strings(lines)
	if err := os.WriteFile(subFile, []byte(strings.Join(lines, "\n")+"\n"), 0644); err != nil {
		w.WriteHeader(500)
		return
	}

	writeJSON(w, 200, map[string]string{"status": "unsubscribed", "topic": topic})
	log.Printf("Account %s unsubscribed from topic=%s (position kept)", account, topic)
}

// --- Publisher topic entry management ---

func (b *Broker) handlePublisherTopics(w http.ResponseWriter, r *http.Request, path string) {
	auth := r.Header.Get("Authorization")
	if !strings.HasPrefix(strings.ToLower(auth), "bearer ") {
		w.Header().Set("WWW-Authenticate", "Bearer")
		w.WriteHeader(401)
		return
	}
	tok := strings.TrimSpace(auth[7:])
	ti, readable := b.lookupToken(tok)
	if !readable || ti == nil {
		w.Header().Set("WWW-Authenticate", "Bearer")
		w.WriteHeader(401)
		return
	}

	rest := strings.TrimPrefix(path, "/publishers/topics")

	switch r.Method {
	case "GET":
		if rest == "" || rest == "/" {
			b.listEnteredTopics(w, ti)
			return
		}
		w.WriteHeader(404)
		return
	case "POST":
		topic := strings.TrimPrefix(rest, "/")
		if !validTopic.MatchString(topic) {
			w.WriteHeader(400)
			return
		}
		b.enterTopic(w, ti, topic)
	case "DELETE":
		topic := strings.TrimPrefix(rest, "/")
		if !validTopic.MatchString(topic) {
			w.WriteHeader(400)
			return
		}
		b.leaveTopic(w, ti, topic)
	default:
		w.WriteHeader(405)
	}
}

// enterTopic adds a topic to the publisher's entered topics
func (b *Broker) enterTopic(w http.ResponseWriter, ti *TokenInfo, topic string) {
	// Check if publisher is allowed: topic in token's list, or *, or owns it
	allowed := ti.Topics[topic] || ti.Create
	if !allowed {
		owner, exists := b.ownerOf(topic)
		if exists && owner == ti.Identity {
			allowed = true
		}
	}
	if !allowed {
		w.WriteHeader(403)
		log.Printf("403 publisher %s may not enter topic=%s", ti.Identity, topic)
		return
	}

	// Track entered topics
	enterFile := filepath.Join(b.dataDir, ".positions", "entered_"+ti.Identity+".txt")
	os.MkdirAll(filepath.Dir(enterFile), 0755)

	entered := map[string]bool{}
	if data, err := os.ReadFile(enterFile); err == nil {
		for _, line := range strings.Split(string(data), "\n") {
			line = strings.TrimSpace(line)
			if line != "" {
				entered[line] = true
			}
		}
	}

	if entered[topic] {
		writeJSON(w, 200, map[string]string{"status": "already entered", "topic": topic})
		return
	}

	entered[topic] = true
	var lines []string
	for t := range entered {
		lines = append(lines, t)
	}
	sort.Strings(lines)
	if err := os.WriteFile(enterFile, []byte(strings.Join(lines, "\n")+"\n"), 0644); err != nil {
		w.WriteHeader(500)
		return
	}

	writeJSON(w, 201, map[string]string{"status": "entered", "topic": topic})
	log.Printf("Publisher %s entered topic=%s", ti.Identity, topic)
}

// leaveTopic removes a topic from the publisher's entered topics
func (b *Broker) leaveTopic(w http.ResponseWriter, ti *TokenInfo, topic string) {
	enterFile := filepath.Join(b.dataDir, ".positions", "entered_"+ti.Identity+".txt")
	data, err := os.ReadFile(enterFile)
	if err != nil {
		if os.IsNotExist(err) {
			w.WriteHeader(404)
			return
		}
		w.WriteHeader(500)
		return
	}

	entered := map[string]bool{}
	for _, line := range strings.Split(string(data), "\n") {
		line = strings.TrimSpace(line)
		if line != "" {
			entered[line] = true
		}
	}

	if !entered[topic] {
		w.WriteHeader(404)
		return
	}

	delete(entered, topic)
	var lines []string
	for t := range entered {
		lines = append(lines, t)
	}
	sort.Strings(lines)
	if err := os.WriteFile(enterFile, []byte(strings.Join(lines, "\n")+"\n"), 0644); err != nil {
		w.WriteHeader(500)
		return
	}

	writeJSON(w, 200, map[string]string{"status": "left", "topic": topic})
	log.Printf("Publisher %s left topic=%s", ti.Identity, topic)
}

// listEnteredTopics returns the publisher's entered topics
func (b *Broker) listEnteredTopics(w http.ResponseWriter, ti *TokenInfo) {
	enterFile := filepath.Join(b.dataDir, ".positions", "entered_"+ti.Identity+".txt")
	data, err := os.ReadFile(enterFile)
	var topics []string
	if err == nil {
		for _, line := range strings.Split(string(data), "\n") {
			line = strings.TrimSpace(line)
			if line != "" {
				topics = append(topics, line)
			}
		}
	}
	sort.Strings(topics)
	// Also include topics from token's grant list (implicitly entered)
	if ti.Topics != nil {
		for t := range ti.Topics {
			found := false
			for _, existing := range topics {
				if existing == t {
					found = true
					break
				}
			}
			if !found {
				topics = append(topics, t)
			}
		}
		sort.Strings(topics)
	}
	writeJSON(w, 200, map[string]interface{}{"topics": topics, "identity": ti.Identity})
}

// hasEnteredTopic checks if a publisher has entered a topic
func (b *Broker) hasEnteredTopic(identity, topic string) bool {
	enterFile := filepath.Join(b.dataDir, ".positions", "entered_"+identity+".txt")
	data, err := os.ReadFile(enterFile)
	if err != nil {
		return false
	}
	for _, line := range strings.Split(string(data), "\n") {
		line = strings.TrimSpace(line)
		if line == topic {
			return true
		}
	}
	return false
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
<<<<<<< Updated upstream
	flag.Parse()
	b := NewBroker(*dataDir, *tokens)
	abs, _ := filepath.Abs(*tokens)
	log.Printf("Tokens file: %s (read on every publish)", abs)
=======
	subs := flag.String("subscribers", "subscribers.txt", "subscriber accounts file (optional)")
	openReg := flag.Bool("open-registration", false, "allow self-service account registration (subscribers/publishers)")
	flag.Parse()
	b := NewBroker(*dataDir, *tokens, *subs, *openReg)
	abs, _ := filepath.Abs(*tokens)
	log.Printf("Tokens file: %s (read on every publish)", abs)
	if *openReg {
		log.Printf("Self-service registration ENABLED")
	}
	// Listen first, so a busy port ends the program with a clear message.
	lis, err := net.Listen("tcp", *addr)
	if err != nil {
		log.Fatalf("ERROR cannot listen on %s: %v (is another broker already using this port?)", *addr, err)
	}
	// A client has 10 seconds to send its request headers. There is no overall read or
	// write timeout on purpose: a subscriber's answer stays open for as long as it listens.
	srv := &http.Server{Handler: b, ReadHeaderTimeout: 10 * time.Second}
	// Ctrl+C or a stop signal: say so and leave. Every accepted message is already on disk.
	go func() {
		sig := make(chan os.Signal, 1)
		signal.Notify(sig, os.Interrupt, syscall.SIGTERM)
		<-sig
		log.Printf("Broker stopping (signal); every accepted message is already on disk")
		srv.Close()
	}()
>>>>>>> Stashed changes
	log.Printf("Broker listening on %s", *addr)
	log.Fatal(http.ListenAndServe(*addr, b))
}
