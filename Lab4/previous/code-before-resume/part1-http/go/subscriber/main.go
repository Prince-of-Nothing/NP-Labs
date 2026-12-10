package main

import (
	"bufio"
	"encoding/json"
	"fmt"
	"net/http"
	"os"
	"strings"
	"sync"
)

type Message struct {
	Topic  string `json:"topic"`
	Sender string `json:"sender"`
	Body   string `json:"body"`
}

const usage = "Usage: subscriber <brokerUrl> <topic>[,<topic>...]"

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
	// One stream per topic, all in parallel. The program ends when every stream has ended.
	var out sync.Mutex // keeps the lines of the streams apart
	var wg sync.WaitGroup
	for _, topic := range topics {
		wg.Add(1)
		go func(topic string) {
			defer wg.Done()
			follow(base, topic, &out)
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

// follow prints the messages of one topic until its stream ends.
func follow(base, topic string, out *sync.Mutex) {
	say := func(line string) {
		out.Lock()
		fmt.Println(line)
		out.Unlock()
	}
	say(fmt.Sprintf("Subscribing to %s topic=%s", base, topic))
	resp, err := http.Get(base + "/topics/" + topic + "/stream")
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
	}
	say(fmt.Sprintf("Stream ended: topic=%s", topic))
}
