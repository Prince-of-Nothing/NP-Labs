package main

// Subscriber accounts: an optional extension beyond the assignment.
//
// A plain subscriber needs no account and gets the messages published after it subscribes.
// A subscriber that presents an account token gets, in addition, the messages it missed:
// the broker keeps, per account and topic, the id of the last message the subscriber
// acknowledged, and sends every later message first when the account subscribes again.
// The position lives on the broker (broker-data/.positions/<account>.json), so the
// subscriber needs no file and can continue from another computer.
//
// The accounts are listed in a file like the tokens file, one line per account:
//
//	<secret> <topic1,topic2>      (or * for every topic). A line holds no name: the account is
//		known by the identity derived from its secret (see identityOf in tokens.go).
//
// The file is read again at every use, so an account can be added or removed while the
// broker runs. Positions are only written when the subscriber acknowledges a message.
//
// Interactive features (opt-in via -open-registration):
// - Active subscriptions tracked in broker-data/.positions/subscriptions_<identity>.txt
// - Publisher entered topics tracked in broker-data/.positions/entered_<identity>.txt

import (
	"bytes"
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"sort"
	"strings"
	"sync"
)

var (
	errUnknownAccount     = errors.New("login refused: unknown account token")
	errAccountsUnreadable = errors.New("subscribers file unreadable")
	errTopicNotAllowed    = errors.New("topic not allowed for this account")
)

// lookupAccount finds the account of a subscriber token in the subscribers file. The file is
// read on every call, so an account can be added or removed while the broker runs.
func (b *Broker) lookupAccount(tok string) (*TokenInfo, bool) {
	return lookupFile(credFile{path: b.subsFile, accounts: true}, &b.accounts, tok)
}

// parseAccounts reads the subscribers file, see parseLines.
func parseAccounts(text string) ([]tokenLine, int) {
	return parseLines(text, true)
}

// authAccount checks a subscriber token for a topic and returns the account's name.
func (b *Broker) authAccount(token, topic string) (string, error) {
	ti, readable := b.lookupAccount(token)
	switch {
	case !readable:
		return "", errAccountsUnreadable
	case ti == nil:
		return "", errUnknownAccount
	case ti.Topics != nil && !ti.Topics[topic]:
		return "", errTopicNotAllowed
	}
	return ti.Identity, nil
}

// bearerToken returns the token of an "Authorization: Bearer <token>" value.
func bearerToken(value string) (string, bool) {
	value = strings.TrimSpace(value)
	if len(value) < 7 || !strings.EqualFold(value[:7], "bearer ") {
		return "", false
	}
	tok := strings.TrimSpace(value[7:])
	return tok, tok != ""
}

// posStore keeps the positions of the accounts: for each account a small JSON file with
// the id of the last acknowledged message per topic. Every write goes through a
// temporary file, so a crash never leaves a half-written file.
type posStore struct {
	dir string
	mu  sync.Mutex
}

func newPosStore(dataDir string) *posStore {
	// the name starts with a dot, so it is never taken for a topic folder
	return &posStore{dir: filepath.Join(dataDir, ".positions")}
}

func (p *posStore) path(account string) string { return filepath.Join(p.dir, account+".json") }

// load returns the positions of an account; no file means no positions.
func (p *posStore) load(account string) (map[string]int64, error) {
	m := map[string]int64{}
	data, err := os.ReadFile(p.path(account))
	if os.IsNotExist(err) {
		return m, nil
	}
	if err != nil {
		return nil, err
	}
	if err := json.Unmarshal(data, &m); err != nil {
		return nil, fmt.Errorf("%s is damaged: %v", p.path(account), err)
	}
	return m, nil
}

func (p *posStore) save(account string, m map[string]int64) error {
	if err := os.MkdirAll(p.dir, 0755); err != nil {
		return err
	}
	data, err := json.Marshal(m)
	if err != nil {
		return err
	}
	tmp := p.path(account) + ".tmp"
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
	return os.Rename(tmp, p.path(account))
}

// get returns the stored position of an account on a topic.
func (p *posStore) get(account, topic string) (int64, bool, error) {
	p.mu.Lock()
	defer p.mu.Unlock()
	m, err := p.load(account)
	if err != nil {
		return 0, false, err
	}
	id, ok := m[topic]
	return id, ok, nil
}

// set stores a position. With onlyForward the position never moves back, so an
// acknowledgement that arrives late cannot undo a newer one.
func (p *posStore) set(account, topic string, id int64, onlyForward bool) error {
	p.mu.Lock()
	defer p.mu.Unlock()
	m, err := p.load(account)
	if err != nil {
		return err
	}
	if old, ok := m[topic]; ok && onlyForward && old >= id {
		return nil
	}
	m[topic] = id
	return p.save(account, m)
}

// continueFrom returns the id that an account continues from on a topic, and stores it.
//
//   - The first login of an account (no positions file yet) starts every topic that exists at
//     that moment from its newest id, so the account starts from now and sees no old messages.
//   - A topic that has no position for an account that has logged in before (a topic created
//     while the account was away, or a topic granted later) is read from its first message, id 0:
//     the account missed all of it, so it gets all of it.
func (p *posStore) continueFrom(account, topic string, topics []string, newestOf func(string) int64) (int64, error) {
	p.mu.Lock()
	defer p.mu.Unlock()
	m, err := p.load(account)
	if err != nil {
		return 0, err
	}
	if id, ok := m[topic]; ok {
		return id, nil
	}
	if _, statErr := os.Stat(p.path(account)); os.IsNotExist(statErr) {
		for _, t := range topics {
			m[t] = newestOf(t)
		}
		if _, ok := m[topic]; !ok {
			m[topic] = newestOf(topic)
		}
	} else {
		m[topic] = 0
	}
	if err := p.save(account, m); err != nil {
		return 0, err
	}
	return m[topic], nil
}

// accountPosition is continueFrom for the topics of this broker.
func (b *Broker) accountPosition(account, topic string) (int64, error) {
	b.mu.Lock()
	names := make([]string, 0, len(b.topics))
	for name := range b.topics {
		names = append(names, name)
	}
	b.mu.Unlock()
	newestOf := func(name string) int64 {
		b.mu.Lock()
		t := b.topics[name]
		b.mu.Unlock()
		if t == nil {
			return 0
		}
		t.mu.Lock()
		defer t.mu.Unlock()
		return t.NextID - 1
	}
	return b.pos.continueFrom(account, topic, names, newestOf)
}

// forget removes the position of one topic, or all of them when topic is empty.
func (p *posStore) forget(account, topic string) error {
	p.mu.Lock()
	defer p.mu.Unlock()
	if topic == "" {
		err := os.Remove(p.path(account))
		if os.IsNotExist(err) {
			return nil
		}
		return err
	}
	m, err := p.load(account)
	if err != nil {
		return err
	}
	if _, ok := m[topic]; !ok {
		return nil
	}
	delete(m, topic)
	return p.save(account, m)
}

// topicStats is what the data folder says about one topic.
type topicStats struct {
	Messages int
	Newest   int64
	Owner    string // the publisher that created the topic with "*", or ""
}

// scanTopics reads the stored topics without changing any file, so it is safe while a
// broker runs: the snapshot messages.json and the journal are read, and a last journal
// line that is not complete yet is ignored.
func scanTopics(dataDir string) map[string]topicStats {
	out := map[string]topicStats{}
	entries, _ := os.ReadDir(dataDir)
	for _, e := range entries {
		name := e.Name()
		if !e.IsDir() || !validTopic.MatchString(name) {
			continue
		}
		ids := map[int64]bool{}
		var newest int64
		note := func(id int64) {
			ids[id] = true
			if id > newest {
				newest = id
			}
		}
		if data, err := os.ReadFile(filepath.Join(dataDir, name, "messages.json")); err == nil {
			var msgs []struct {
				ID int64 `json:"id"`
			}
			if json.Unmarshal(data, &msgs) == nil {
				for _, m := range msgs {
					note(m.ID)
				}
			}
		}
		if data, err := os.ReadFile(filepath.Join(dataDir, name, journalName)); err == nil {
			for {
				i := bytes.IndexByte(data, '\n')
				if i < 0 {
					break
				}
				var m struct {
					ID int64 `json:"id"`
				}
				if json.Unmarshal(data[:i], &m) == nil && m.ID > 0 {
					note(m.ID)
				}
				data = data[i+1:]
			}
		}
		owner := ""
		if data, err := os.ReadFile(filepath.Join(dataDir, name, ownerName)); err == nil {
			owner = strings.TrimSpace(string(data))
		}
		out[name] = topicStats{Messages: len(ids), Newest: newest, Owner: owner}
	}
	return out
}

// move renames the positions file of an account from one identity to another. Nothing is
// overwritten: a position already kept under the new identity is an error.
func (p *posStore) move(from, to string) error {
	p.mu.Lock()
	defer p.mu.Unlock()
	if _, err := os.Stat(p.path(from)); os.IsNotExist(err) {
		return nil
	}
	if _, err := os.Stat(p.path(to)); err == nil {
		return fmt.Errorf("positions for %s already exist", to)
	}
	return os.Rename(p.path(from), p.path(to))
}

// carryIdentity moves what the broker keeps under one identity to another: the owner of each
// topic (its owner.txt) and, for an account, its positions. The admin commands call it when a
// line gets a new secret (rotate, hash), because the identity is derived from the secret.
func carryIdentity(dataDir, from, to string, pos *posStore, account bool) error {
	if from == to {
		return nil
	}
	entries, _ := os.ReadDir(dataDir)
	for _, e := range entries {
		if !e.IsDir() || !validTopic.MatchString(e.Name()) {
			continue
		}
		path := filepath.Join(dataDir, e.Name(), ownerName)
		data, err := os.ReadFile(path)
		if err != nil || strings.TrimSpace(string(data)) != from {
			continue
		}
		if err := writeFileAtomic(path, to+"\n"); err != nil {
			return err
		}
	}
	if account {
		return pos.move(from, to)
	}
	return nil
}

// subFilePath returns the path to the subscriptions file for an account.
func (b *Broker) subFilePath(account string) string {
	return filepath.Join(b.dataDir, ".positions", "subscriptions_"+account+".txt")
}

// enteredFilePath returns the path to the entered topics file for a publisher.
func (b *Broker) enteredFilePath(identity string) string {
	return filepath.Join(b.dataDir, ".positions", "entered_"+identity+".txt")
}

// loadSubscriptions reads the active subscriptions for an account.
func (b *Broker) loadSubscriptions(account string) (map[string]bool, error) {
	path := b.subFilePath(account)
	data, err := os.ReadFile(path)
	if os.IsNotExist(err) {
		return map[string]bool{}, nil
	}
	if err != nil {
		return nil, err
	}
	subs := map[string]bool{}
	for _, line := range strings.Split(string(data), "\n") {
		line = strings.TrimSpace(line)
		if line != "" {
			subs[line] = true
		}
	}
	return subs, nil
}

// saveSubscriptions writes the active subscriptions for an account.
func (b *Broker) saveSubscriptions(account string, subs map[string]bool) error {
	path := b.subFilePath(account)
	if err := os.MkdirAll(filepath.Dir(path), 0755); err != nil {
		return err
	}
	var lines []string
	for t := range subs {
		lines = append(lines, t)
	}
	sort.Strings(lines)
	return os.WriteFile(path, []byte(strings.Join(lines, "\n")+"\n"), 0644)
}

// subscribeAccount adds a topic to the account's active subscriptions.
func (b *Broker) subscribeAccount(account, topic string) error {
	// Check if topic is in account's grant list (ceiling)
	ti, readable := b.lookupAccountByIdentity(account)
	if !readable || ti == nil {
		return errUnknownAccount
	}
	if ti.Topics != nil && !ti.Topics[topic] {
		return errTopicNotAllowed
	}

	subs, err := b.loadSubscriptions(account)
	if err != nil {
		return err
	}
	if subs[topic] {
		return nil // already subscribed
	}
	subs[topic] = true
	return b.saveSubscriptions(account, subs)
}

// unsubscribeAccount removes a topic from the account's active subscriptions.
func (b *Broker) unsubscribeAccount(account, topic string) error {
	subs, err := b.loadSubscriptions(account)
	if err != nil {
		return err
	}
	if !subs[topic] {
		return os.ErrNotExist
	}
	delete(subs, topic)
	return b.saveSubscriptions(account, subs)
}

// listSubscriptions returns the account's active subscriptions.
func (b *Broker) listSubscriptions(account string) ([]string, error) {
	// For wildcard accounts (*), return all broker topics
	ti, readable := b.lookupAccountByIdentity(account)
	if !readable || ti == nil {
		return nil, errUnknownAccount
	}
	if ti.Topics == nil {
		// Wildcard account: return all broker topics
		b.mu.Lock()
		names := make([]string, 0, len(b.topics))
		for name := range b.topics {
			names = append(names, name)
		}
		b.mu.Unlock()
		sort.Strings(names)
		return names, nil
	}
	// Limited account: return explicit subscriptions
	subs, err := b.loadSubscriptions(account)
	if err != nil {
		return nil, err
	}
	var topics []string
	for t := range subs {
		topics = append(topics, t)
	}
	sort.Strings(topics)
	return topics, nil
}

// lookupAccountByIdentity finds an account by its identity.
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

// loadEnteredTopics reads the entered topics for a publisher.
func (b *Broker) loadEnteredTopics(identity string) (map[string]bool, error) {
	path := b.enteredFilePath(identity)
	data, err := os.ReadFile(path)
	if os.IsNotExist(err) {
		return map[string]bool{}, nil
	}
	if err != nil {
		return nil, err
	}
	entered := map[string]bool{}
	for _, line := range strings.Split(string(data), "\n") {
		line = strings.TrimSpace(line)
		if line != "" {
			entered[line] = true
		}
	}
	return entered, nil
}

// saveEnteredTopics writes the entered topics for a publisher.
func (b *Broker) saveEnteredTopics(identity string, entered map[string]bool) error {
	path := b.enteredFilePath(identity)
	if err := os.MkdirAll(filepath.Dir(path), 0755); err != nil {
		return err
	}
	var lines []string
	for t := range entered {
		lines = append(lines, t)
	}
	sort.Strings(lines)
	return os.WriteFile(path, []byte(strings.Join(lines, "\n")+"\n"), 0644)
}

// enterTopic adds a topic to the publisher's entered topics.
func (b *Broker) enterTopic(identity, topic string) error {
	// Check if publisher is allowed: topic in token's list, or *, or owns it
	ti, readable := b.lookupTokenByIdentity(identity)
	if !readable || ti == nil {
		return errUnknownAccount // using same error
	}
	allowed := ti.Topics[topic] || ti.Create
	if !allowed {
		owner, exists := b.ownerOf(topic)
		if exists && owner == identity {
			allowed = true
		}
	}
	if !allowed {
		return errTopicNotAllowed
	}

	entered, err := b.loadEnteredTopics(identity)
	if err != nil {
		return err
	}
	if entered[topic] {
		return nil // already entered
	}
	entered[topic] = true
	return b.saveEnteredTopics(identity, entered)
}

// leaveTopic removes a topic from the publisher's entered topics.
func (b *Broker) leaveTopic(identity, topic string) error {
	entered, err := b.loadEnteredTopics(identity)
	if err != nil {
		return err
	}
	if !entered[topic] {
		return os.ErrNotExist
	}
	delete(entered, topic)
	return b.saveEnteredTopics(identity, entered)
}

// listEnteredTopics returns the publisher's entered topics (including implicit from token list).
func (b *Broker) listEnteredTopics(identity string) ([]string, error) {
	entered, err := b.loadEnteredTopics(identity)
	if err != nil {
		return nil, err
	}
	// Also include topics from token's grant list (implicitly entered)
	ti, readable := b.lookupTokenByIdentity(identity)
	if readable && ti != nil && ti.Topics != nil {
		for t := range ti.Topics {
			entered[t] = true
		}
	}
	var topics []string
	for t := range entered {
		topics = append(topics, t)
	}
	sort.Strings(topics)
	return topics, nil
}

// hasEnteredTopic checks if a publisher has entered a topic.
func (b *Broker) hasEnteredTopic(identity, topic string) bool {
	entered, err := b.loadEnteredTopics(identity)
	if err != nil {
		return false
	}
	return entered[topic]
}

// lookupTokenByIdentity finds a publisher token by its identity.
func (b *Broker) lookupTokenByIdentity(identity string) (*TokenInfo, bool) {
	data, err := os.ReadFile(b.tokensFile)
	if err != nil {
		return nil, false
	}
	lines, _ := parseTokens(decodeTokens(data))
	for _, l := range lines {
		if l.info.Identity == identity {
			return &l.info, true
		}
	}
	return nil, false
}
