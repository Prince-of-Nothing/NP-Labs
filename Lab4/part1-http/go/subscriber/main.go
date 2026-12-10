package main

import (
	"bufio"
	"bytes"
	"encoding/json"
	"fmt"
	"net/http"
	"net/url"
	"os"
	"strconv"
	"strings"
	"sync"
	"time"
)

type Message struct {
	ID     int64  `json:"id"`
	Topic  string `json:"topic"`
	Sender string `json:"sender"`
	Body   string `json:"body"`
}

const usage = `Usage: subscriber <brokerUrl> <topic>[,<topic>...] [name] [token]
  With a name, the subscriber remembers the last message it saw on each topic
  (file subscriber-<name>.state) and, when started again with the same name,
  also receives the messages published while it was away.
  With a subscriber token (an account made by "broker admin subscribers add"), the broker
  keeps the position instead, so no file is needed. The name may then be - (none).`

func main() {
	args := os.Args[1:]
	if len(args) < 2 {
		fmt.Println(usage)
		return
	}
	base := strings.TrimSuffix(args[0], "/")
	topics := splitTopics(args[1])
	if len(topics) == 0 {
		fmt.Println(usage)
		return
	}
	var out sync.Mutex // keeps the lines of the streams apart
	// An optional third argument names the subscriber and turns on the resume file. An
	// optional fourth argument is a subscriber token: then the broker keeps the position
	// and the file is not used.
	var state *resumeState
	name, token := "", ""
	if len(args) >= 3 && args[2] != "-" {
		name = args[2]
		if !validName.MatchString(name) {
			fmt.Println("The name may use letters, digits, '-' and '_' (1 to 32 characters).")
			return
		}
	}
	if len(args) >= 4 {
		token = args[3]
	}
	if name != "" && token == "" {
		var note string
		var err error
		state, note, err = openState(name, base)
		if err != nil {
			fmt.Println("Cannot read the state file:", err)
			return
		}
		if note != "" {
			fmt.Println(note)
		}
	}
	// One stream per topic, all in parallel. The program ends when every stream has ended.
	var wg sync.WaitGroup
	for _, topic := range topics {
		wg.Add(1)
		go func(topic string) {
			defer wg.Done()
			follow(base, topic, &out, state, name, token)
		}(topic)
	}
	wg.Wait()
}

// splitTopics turns "grades,news" into ["grades", "news"]. A single topic also works.
func splitTopics(arg string) []string {
	var topics []string
	for _, t := range strings.Split(arg, ",") {
		if t = strings.TrimSpace(t); t != "" {
			topics = append(topics, t)
		}
	}
	return topics
}

// follow prints the messages of one topic until its stream ends. With a state, it
// asks for the messages after the last one it saw, and records each message after
// printing it. A crash between the two repeats one message and never loses one.
func follow(base, topic string, out *sync.Mutex, state *resumeState, name, token string) {
	say := func(line string) {
		out.Lock()
		fmt.Println(line)
		out.Unlock()
	}
	endpoint := base + "/topics/" + topic + "/stream"
	var query []string
	var after int64
	resuming := false
	if name != "" {
		query = append(query, "client="+url.QueryEscape(name))
	}
	if state != nil {
		if after, resuming = state.get(topic); resuming {
			query = append(query, "after="+strconv.FormatInt(after, 10))
		}
	}
	if len(query) > 0 {
		endpoint += "?" + strings.Join(query, "&")
	}
	say(fmt.Sprintf("Subscribing to %s topic=%s", base, topic))
	req, _ := http.NewRequest("GET", endpoint, nil)
	if token != "" {
		req.Header.Set("Authorization", "Bearer "+token)
	}
	resp, err := http.DefaultClient.Do(req)
	if err != nil {
		say(fmt.Sprintf("error (topic=%s): %v", topic, err))
		return
	}
	defer resp.Body.Close()
	if resp.StatusCode != http.StatusOK {
		// for example, 400 for an invalid topic name, or 404 for a wrong address
		say(fmt.Sprintf("%s (topic=%s)", resp.Status, topic))
		return
	}
	if token != "" {
		// the broker keeps the position of the account
		account := resp.Header.Get("X-Account")
		head, _ := strconv.ParseInt(resp.Header.Get("X-Last-Id"), 10, 64)
		from, _ := strconv.ParseInt(resp.Header.Get("X-Resume-After"), 10, 64)
		if account == "" {
			say(fmt.Sprintf("warning (topic=%s): the broker did not confirm an account, so it will not keep your position", topic))
		} else {
			say(fmt.Sprintf("Account %q on topic=%s: resuming after id %d, %d missed message(s) first", account, topic, from, max(head-from, 0)))
		}
	}
	if state != nil {
		head, _ := strconv.ParseInt(resp.Header.Get("X-Last-Id"), 10, 64)
		switch {
		case !resuming:
			// first start with this name: remember where the topic is now
			state.set(topic, head)
			say(fmt.Sprintf("First start of %q on topic=%s: following from id %d", name, topic, head))
		case head < after:
			say(fmt.Sprintf("Resuming topic=%s: the broker's newest id %d is below the saved id %d, so its data was reset; receiving everything it has", topic, head, after))
		default:
			say(fmt.Sprintf("Resuming topic=%s after id %d: %d missed message(s) first", topic, after, head-after))
		}
	}
	scanner := bufio.NewScanner(resp.Body)
	scanner.Buffer(make([]byte, 4096), 1024*1024)
	for scanner.Scan() {
		line := strings.TrimSpace(scanner.Text())
		if line == "" {
			continue
		}
		var m Message
		if err := json.Unmarshal([]byte(line), &m); err != nil {
			say(line)
			continue
		}
		say(fmt.Sprintf("[%s] %s: %s", m.Topic, m.Sender, m.Body))
		if state != nil {
			if err := state.set(topic, m.ID); err != nil {
				say(fmt.Sprintf("warning (topic=%s): cannot save the state file: %v", topic, err))
			}
		}
		if token != "" {
			// tell the broker the message arrived; a crash before this repeats one message
			if err := ack(base, topic, token, m.ID); err != nil {
				say(fmt.Sprintf("warning (topic=%s): cannot acknowledge id %d: %v", topic, m.ID, err))
			}
		}
	}
	say(fmt.Sprintf("Stream ended: topic=%s", topic))
}

var ackClient = &http.Client{Timeout: 10 * time.Second}

// ack sends POST /topics/<topic>/ack {"id": id}: the account has received every message
// up to id.
func ack(base, topic, token string, id int64) error {
	body := bytes.NewReader([]byte(fmt.Sprintf(`{"id":%d}`, id)))
	req, err := http.NewRequest("POST", base+"/topics/"+topic+"/ack", body)
	if err != nil {
		return err
	}
	req.Header.Set("Authorization", "Bearer "+token)
	req.Header.Set("Content-Type", "application/json")
	resp, err := ackClient.Do(req)
	if err != nil {
		return err
	}
	resp.Body.Close()
	if resp.StatusCode != http.StatusNoContent {
		return fmt.Errorf("the broker answered %s", resp.Status)
	}
	return nil
}
