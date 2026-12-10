package main

import (
	"bufio"
	"fmt"
	"os"
	"regexp"
	"strconv"
	"strings"
	"sync"
)

// A subscriber that is given a name remembers, for every topic, the id of the last
// message it has printed. It keeps this in the file subscriber-<name>.state in the
// working directory, one line per topic:
//
//	broker <address>
//	grades 12
//	news 3
//
// When it starts again with the same name, it asks the broker for the messages with
// a higher id, so nothing published while it was away is lost. Without a name there
// is no file and no replay: the subscriber gets only the messages published after it
// subscribed, as the assignment says.

var validName = regexp.MustCompile(`^[A-Za-z0-9_-]{1,32}$`)

type resumeState struct {
	mu     sync.Mutex
	path   string
	broker string
	last   map[string]int64
}

// openState reads subscriber-<name>.state. A missing file means a first start. A file
// written for another broker is ignored (its ids mean nothing here); the note says so.
func openState(name, broker string) (*resumeState, string, error) {
	st := &resumeState{path: "subscriber-" + name + ".state", broker: broker, last: map[string]int64{}}
	f, err := os.Open(st.path)
	if os.IsNotExist(err) {
		return st, "", nil
	}
	if err != nil {
		return nil, "", err
	}
	defer f.Close()
	saved := map[string]int64{}
	savedBroker := ""
	sc := bufio.NewScanner(f)
	for sc.Scan() {
		fields := strings.Fields(sc.Text())
		if len(fields) != 2 {
			continue
		}
		if fields[0] == "broker" {
			savedBroker = fields[1]
			continue
		}
		if id, err := strconv.ParseInt(fields[1], 10, 64); err == nil && id >= 0 {
			saved[fields[0]] = id
		}
	}
	if err := sc.Err(); err != nil {
		return nil, "", err
	}
	if savedBroker != broker {
		return st, fmt.Sprintf("%s was written for broker %q, not %q: ignoring it and starting from new messages", st.path, savedBroker, broker), nil
	}
	st.last = saved
	return st, "", nil
}

// get returns the last id seen on the topic, and false if there is none yet.
func (s *resumeState) get(topic string) (int64, bool) {
	s.mu.Lock()
	defer s.mu.Unlock()
	id, ok := s.last[topic]
	return id, ok
}

// set records the last id seen on the topic and rewrites the file through a
// temporary file, so a crash never leaves a half-written state file.
func (s *resumeState) set(topic string, id int64) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	s.last[topic] = id
	var sb strings.Builder
	sb.WriteString("broker " + s.broker + "\n")
	for t, v := range s.last {
		sb.WriteString(fmt.Sprintf("%s %d\n", t, v))
	}
	tmp := s.path + ".tmp"
	if err := os.WriteFile(tmp, []byte(sb.String()), 0644); err != nil {
		return err
	}
	return os.Rename(tmp, s.path)
}
