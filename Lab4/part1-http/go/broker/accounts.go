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
//	<token> <account> <topic1,topic2>      (or * for every topic)
//
// The file is read again at every use, so an account can be added or removed while the
// broker runs. Positions are only written when the subscriber acknowledges a message.

import (
	"bytes"
	"crypto/sha256"
	"encoding/json"
	"errors"
	"fmt"
	"log"
	"os"
	"path/filepath"
	"strings"
	"sync"
)

var (
	errUnknownAccount     = errors.New("unknown token")
	errAccountsUnreadable = errors.New("subscribers file unreadable")
	errTopicNotAllowed    = errors.New("topic not allowed")
)

// lookupAccount reads the subscribers file on every call and returns the account of the
// token (nil when the token is not in the file) and whether the file could be read. A
// change of the file is written to the log once. Topics == nil means every topic.
func (b *Broker) lookupAccount(tok string) (*TokenInfo, bool) {
	abs, _ := filepath.Abs(b.subsFile)
	data, err := os.ReadFile(b.subsFile)
	b.accounts.mu.Lock()
	defer b.accounts.mu.Unlock()
	if err != nil {
		state := "unreadable: " + err.Error()
		if state != b.accounts.state {
			b.accounts.state = state
			if os.IsNotExist(err) {
				log.Printf("Subscribers file %s does not exist: subscriber accounts are off until it is created", abs)
			} else {
				log.Printf("Subscribers file cannot be read: %s (%v)", abs, err)
			}
		}
		return nil, false
	}
	state := fmt.Sprintf("loaded: %x", sha256.Sum256(data))
	entries, skipped := parseAccounts(decodeTokens(data))
	if state != b.accounts.state {
		b.accounts.state = state
		log.Printf("Subscribers file loaded: %s (%d accounts, %d lines skipped)", abs, len(entries), skipped)
	}
	return entries[tok], true
}

// parseAccounts reads one account per line: <token> <account> [<topic1,topic2> | *]. The
// topics may be left out, which means every topic. The first line that names a token wins.
func parseAccounts(text string) (map[string]*TokenInfo, int) {
	entries := map[string]*TokenInfo{}
	skipped := 0
	for _, line := range strings.Split(text, "\n") {
		parts := strings.Fields(line)
		if len(parts) == 0 {
			continue
		}
		if len(parts) < 2 || strings.HasPrefix(parts[0], "#") {
			skipped++
			continue
		}
		if _, dup := entries[parts[0]]; dup {
			continue
		}
		ti := &TokenInfo{Publisher: parts[1]}
		if len(parts) >= 3 && parts[2] != "*" {
			ti.Topics = map[string]bool{}
			for _, t := range strings.Split(parts[2], ",") {
				ti.Topics[t] = true
			}
		}
		entries[parts[0]] = ti
	}
	return entries, skipped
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
	return ti.Publisher, nil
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
		out[name] = topicStats{Messages: len(ids), Newest: newest}
	}
	return out
}
