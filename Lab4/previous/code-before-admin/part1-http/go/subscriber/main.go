package main

import (
	"bufio"
	"encoding/json"
	"fmt"
	"net/http"
	"net/url"
	"os"
	"strconv"
	"strings"
	"sync"
)

type Message struct {
	ID     int64  `json:"id"`
	Topic  string `json:"topic"`
	Sender string `json:"sender"`
	Body   string `json:"body"`
}

const usage = `Usage: subscriber <brokerUrl> <topic>[,<topic>...] [name]
  With a name, the subscriber remembers the last message it saw on each topic
  (file subscriber-<name>.state) and, when started again with the same name,
  also receives the messages published while it was away.`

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
	// An optional third argument names the subscriber and turns on the resume file.
	var state *resumeState
	if len(args) >= 3 {
		name := args[2]
		if !validName.MatchString(name) {
			fmt.Println("The name may use letters, digits, '-' and '_' (1 to 32 characters).")
			return
		}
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
			follow(base, topic, &out, state, args)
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
func follow(base, topic string, out *sync.Mutex, state *resumeState, args []string) {
	say := func(line string) {
		out.Lock()
		fmt.Println(line)
		out.Unlock()
	}
	endpoint := base + "/topics/" + topic + "/stream"
	var after int64
	resuming := false
	if state != nil {
		endpoint += "?client=" + url.QueryEscape(args[2])
		if after, resuming = state.get(topic); resuming {
			endpoint += "&after=" + strconv.FormatInt(after, 10)
		}
	}
	say(fmt.Sprintf("Subscribing to %s topic=%s", base, topic))
	resp, err := http.Get(endpoint)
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
	if state != nil {
		head, _ := strconv.ParseInt(resp.Header.Get("X-Last-Id"), 10, 64)
		switch {
		case !resuming:
			// first start with this name: remember where the topic is now
			state.set(topic, head)
			say(fmt.Sprintf("First start of %q on topic=%s: following from id %d", args[2], topic, head))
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
	}
	say(fmt.Sprintf("Stream ended: topic=%s", topic))
}
