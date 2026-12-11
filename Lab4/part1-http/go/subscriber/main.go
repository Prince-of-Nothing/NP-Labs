package main

import (
	"bufio"
	"encoding/json"
	"fmt"
	"io"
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

type accountInfo struct {
	Identity string
	Topics   string
	Token    string
}

func main() {
	args := os.Args[1:]
	interactive := false

	// Check for -interactive flag before parsing positional args
	filteredArgs := []string{}
	for _, arg := range args {
		if arg == "-interactive" {
			interactive = true
		} else {
			filteredArgs = append(filteredArgs, arg)
		}
	}
	args = filteredArgs

	if interactive {
		runInteractive(args)
		return
	}

	// Non-interactive mode (original behavior)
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
<<<<<<< Updated upstream
	// One stream per topic, all in parallel. The program ends when every stream has ended.
	var out sync.Mutex // keeps the lines of the streams apart
=======
	var out sync.Mutex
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
	if len(topics) == 1 && topics[0] == "*" {
		followAll(base, &out, state, name, token)
		return
	}
>>>>>>> Stashed changes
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

<<<<<<< Updated upstream
=======
func runInteractive(args []string) {
	if len(args) < 1 {
		fmt.Println("Usage: subscriber -interactive <brokerUrl>")
		return
	}
	base := strings.TrimSuffix(args[0], "/")

	reader := bufio.NewReader(os.Stdin)

	// Interactive startup flow
	fmt.Println("1) Log in")
	fmt.Println("2) Create account")
	fmt.Print("Choice: ")
	choice, _ := reader.ReadString('\n')
	choice = strings.TrimSpace(choice)

	var acc accountInfo
	var err error
	switch choice {
	case "1":
		acc, err = interactiveLogin(reader, base, true)
	case "2":
		acc, err = interactiveRegister(reader, base, true)
	default:
		fmt.Println("Invalid choice")
		return
	}
	if err != nil {
		fmt.Println("Error:", err)
		return
	}

	fmt.Printf("Logged in as %s (topics: %s)\n", acc.Identity, acc.Topics)

	// Main interactive loop
	runSubscriberLoop(reader, base, acc)
}

func interactiveLogin(reader *bufio.Reader, base string, isSubscriber bool) (accountInfo, error) {
	fmt.Print("Token: ")
	token, _ := reader.ReadString('\n')
	token = strings.TrimSpace(token)

	endpoint := base + "/accounts/login"
	body := bytes.NewReader([]byte(fmt.Sprintf(`{"token":%q}`, token)))
	resp, err := http.Post(endpoint, "application/json", body)
	if err != nil {
		return accountInfo{}, err
	}
	defer resp.Body.Close()

	if resp.StatusCode != http.StatusOK {
		body, _ := io.ReadAll(resp.Body)
		return accountInfo{}, fmt.Errorf("login failed: %s", strings.TrimSpace(string(body)))
	}

	var result map[string]string
	if err := json.NewDecoder(resp.Body).Decode(&result); err != nil {
		return accountInfo{}, err
	}

	expectedType := "subscriber"
	if !isSubscriber {
		expectedType = "publisher"
	}
	if result["type"] != expectedType {
		return accountInfo{}, fmt.Errorf("token is for a %s, not a %s", result["type"], expectedType)
	}

	return accountInfo{
		Identity: result["identity"],
		Topics:   result["topics"],
		Token:    token,
	}, nil
}

func interactiveRegister(reader *bufio.Reader, base string, isSubscriber bool) (accountInfo, error) {
	fmt.Print("Name: ")
	name, _ := reader.ReadString('\n')
	name = strings.TrimSpace(name)

	fmt.Print("Password: ")
	password, _ := reader.ReadString('\n')
	password = strings.TrimSpace(password)

	endpoint := base + "/accounts/subscribers"
	if !isSubscriber {
		endpoint = base + "/accounts/publishers"
	}

	body := bytes.NewReader([]byte(fmt.Sprintf(`{"password":%q}`, password)))
	resp, err := http.Post(endpoint, "application/json", body)
	if err != nil {
		return accountInfo{}, err
	}
	defer resp.Body.Close()

	if resp.StatusCode != http.StatusCreated {
		body, _ := io.ReadAll(resp.Body)
		return accountInfo{}, fmt.Errorf("registration failed: %s", strings.TrimSpace(string(body)))
	}

	var result map[string]string
	if err := json.NewDecoder(resp.Body).Decode(&result); err != nil {
		return accountInfo{}, err
	}

	return accountInfo{
		Identity: result["identity"],
		Topics:   "",
		Token:    result["token"],
	}, nil
}

func runSubscriberLoop(reader *bufio.Reader, base string, acc accountInfo) {
	// Track active subscriptions
	subscriptions := map[string]*subscriptionState{}
	var subMu sync.Mutex

	// Start with empty subscriptions - user will /sub topics
	fmt.Println("Commands: /sub <topic>  /unsub <topic>  /topics  /quit")
	fmt.Print("> ")

	for {
		line, err := reader.ReadString('\n')
		if err != nil {
			break
		}
		line = strings.TrimSpace(line)
		if line == "" {
			fmt.Print("> ")
			continue
		}

		if strings.HasPrefix(line, "/") {
			fields := strings.Fields(line)
			cmd := fields[0]

			switch cmd {
			case "/sub":
				if len(fields) != 2 {
					fmt.Println("Usage: /sub <topic>")
					break
				}
				topic := fields[1]
				if err := doSubscribe(base, acc.Token, topic); err != nil {
					fmt.Println("Error:", err)
					break
				}
				subMu.Lock()
				if subscriptions[topic] == nil {
					subscriptions[topic] = &subscriptionState{topic: topic, token: acc.Token}
				}
				// Restart stream for this topic
				go subscriptions[topic].restartStream(base, &subMu)
				subMu.Unlock()
				fmt.Printf("Subscribed to %s\n", topic)

			case "/unsub":
				if len(fields) != 2 {
					fmt.Println("Usage: /unsub <topic>")
					break
				}
				topic := fields[1]
				if err := doUnsubscribe(base, acc.Token, topic); err != nil {
					fmt.Println("Error:", err)
					break
				}
				subMu.Lock()
				if s, ok := subscriptions[topic]; ok {
					s.stop()
					delete(subscriptions, topic)
				}
				subMu.Unlock()
				fmt.Printf("Unsubscribed from %s\n", topic)

			case "/topics":
				resp, err := http.Get(base + "/subscriptions")
				if err != nil {
					fmt.Println("Error:", err)
					break
				}
				req, _ := http.NewRequest("GET", base+"/subscriptions", nil)
				req.Header.Set("Authorization", "Bearer "+acc.Token)
				resp, err = http.DefaultClient.Do(req)
				if err != nil {
					fmt.Println("Error:", err)
					break
				}
				body, _ := io.ReadAll(resp.Body)
				resp.Body.Close()
				if resp.StatusCode != http.StatusOK {
					fmt.Println("Error:", strings.TrimSpace(string(body)))
					break
				}
				var result map[string]interface{}
				json.Unmarshal(body, &result)
				if topics, ok := result["topics"].([]interface{}); ok {
					fmt.Println("Subscribed topics:")
					for _, t := range topics {
						fmt.Println("  ", t)
					}
				}

			case "/quit":
				// Stop all streams
				subMu.Lock()
				for _, s := range subscriptions {
					s.stop()
				}
				subMu.Unlock()
				fmt.Println("Goodbye!")
				return

			default:
				fmt.Println("Unknown command. Commands: /sub <topic>  /unsub <topic>  /topics  /quit")
			}
		} else {
			fmt.Println("Unknown command. Commands: /sub <topic>  /unsub <topic>  /topics  /quit")
		}
		fmt.Print("> ")
	}
}

type subscriptionState struct {
	topic       string
	token       string
	lastID      int64
	stopCh      chan struct{}
	streamDone  chan struct{}
}

func (s *subscriptionState) restartStream(base string, subMu *sync.Mutex) {
	// Stop existing stream if any
	s.stop()

	s.stopCh = make(chan struct{})
	s.streamDone = make(chan struct{})

	go func() {
		defer close(s.streamDone)
		followInteractive(base, s.topic, s.token, s.stopCh, &s.lastID)
	}()
}

func (s *subscriptionState) stop() {
	if s.stopCh != nil {
		close(s.stopCh)
		<-s.streamDone
		s.stopCh = nil
		s.streamDone = nil
	}
}

func followInteractive(base, topic, token string, stopCh <-chan struct{}, lastID *int64) {
	say := func(line string) {
		fmt.Println(line)
	}

	endpoint := base + "/topics/" + topic + "/stream"
	query := []string{"client=interactive"}
	if *lastID > 0 {
		query = append(query, "after="+strconv.FormatInt(*lastID, 10))
	}
	if len(query) > 0 {
		endpoint += "?" + strings.Join(query, "&")
	}

	req, _ := http.NewRequest("GET", endpoint, nil)
	req.Header.Set("Authorization", "Bearer "+token)

	resp, err := http.DefaultClient.Do(req)
	if err != nil {
		select {
		case <-stopCh:
			return // intentional stop
		default:
			say(fmt.Sprintf("error (topic=%s): %v", topic, err))
			return
		}
	}
	defer resp.Body.Close()

	if resp.StatusCode != http.StatusOK {
		select {
		case <-stopCh:
			return
		default:
			body, _ := io.ReadAll(resp.Body)
			say(fmt.Sprintf("%s (topic=%s): %s", resp.Status, topic, strings.TrimSpace(string(body))))
			return
		}
	}

	// Update lastID from headers
	if headStr := resp.Header.Get("X-Last-Id"); headStr != "" {
		if head, _ := strconv.ParseInt(headStr, 10, 64); head > *lastID {
			*lastID = head
		}
	}

	scanner := bufio.NewScanner(resp.Body)
	scanner.Buffer(make([]byte, 4096), 1024*1024)
	for scanner.Scan() {
		select {
		case <-stopCh:
			return
		default:
		}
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
		if m.ID > *lastID {
			*lastID = m.ID
		}
		// Acknowledge
		if err := ack(base, topic, token, m.ID); err != nil {
			say(fmt.Sprintf("warning (topic=%s): cannot acknowledge id %d: %v", topic, m.ID, err))
		}
	}
	say(fmt.Sprintf("Stream ended: topic=%s", topic))
}

func doSubscribe(base, token, topic string) error {
	req, _ := http.NewRequest("PUT", base+"/subscriptions/"+topic, nil)
	req.Header.Set("Authorization", "Bearer "+token)
	resp, err := http.DefaultClient.Do(req)
	if err != nil {
		return err
	}
	defer resp.Body.Close()
	if resp.StatusCode != http.StatusCreated && resp.StatusCode != http.StatusOK {
		body, _ := io.ReadAll(resp.Body)
		return fmt.Errorf("%s: %s", resp.Status, strings.TrimSpace(string(body)))
	}
	return nil
}

func doUnsubscribe(base, token, topic string) error {
	req, _ := http.NewRequest("DELETE", base+"/subscriptions/"+topic, nil)
	req.Header.Set("Authorization", "Bearer "+token)
	resp, err := http.DefaultClient.Do(req)
	if err != nil {
		return err
	}
	defer resp.Body.Close()
	if resp.StatusCode != http.StatusOK {
		body, _ := io.ReadAll(resp.Body)
		return fmt.Errorf("%s: %s", resp.Status, strings.TrimSpace(string(body)))
	}
	return nil
}

var ackClient = &http.Client{Timeout: 10 * time.Second}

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

// --- Non-interactive functions (unchanged) ---

// followAll follows every topic of the broker. It reads the topic list every two seconds and starts
// a follower for each topic it has not seen, so a topic created later is followed too. A stream that
// ends is started again at the next look: with an account token that logs in again and receives what
// it missed. A topic the account may not read (403) is not tried again.
func followAll(base string, out *sync.Mutex, state *resumeState, name, token string) {
	say := func(line string) {
		out.Lock()
		fmt.Println(line)
		out.Unlock()
	}
	say(fmt.Sprintf("Following every topic (*) of %s: new topics are picked up every 2 seconds. Stop with Ctrl+C.", base))
	running := map[string]bool{}
	var mu sync.Mutex
	for {
		topics, err := listTopics(base)
		if err != nil {
			say(fmt.Sprintf("cannot read the topic list of %s (%v); trying again", base, err))
		}
		for _, topic := range topics {
			mu.Lock()
			busy := running[topic]
			running[topic] = true
			mu.Unlock()
			if busy {
				continue
			}
			go func(topic string) {
				refused := follow(base, topic, out, state, name, token)
				mu.Lock()
				running[topic] = refused
				mu.Unlock()
			}(topic)
		}
		time.Sleep(2 * time.Second)
	}
}

// listTopics returns the names of the topics of the broker (GET /topics).
func listTopics(base string) ([]string, error) {
	resp, err := http.Get(base + "/topics")
	if err != nil {
		return nil, err
	}
	defer resp.Body.Close()
	if resp.StatusCode != http.StatusOK {
		return nil, fmt.Errorf("the broker answered %s", resp.Status)
	}
	var list []struct {
		Topic string `json:"topic"`
	}
	if err := json.NewDecoder(resp.Body).Decode(&list); err != nil {
		return nil, err
	}
	names := make([]string, 0, len(list))
	for _, t := range list {
		names = append(names, t.Topic)
	}
	return names, nil
}

// loginRefused ends the program with a message: the broker does not know the account token.
func loginRefused(say func(string)) {
	say("Login refused: the broker does not know this account token (401).")
	say("Check the token in subscribers.txt, or make the account with: broker admin subscribers add <topics|*>")
	os.Exit(1)
}

>>>>>>> Stashed changes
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
<<<<<<< Updated upstream
=======
	return false
>>>>>>> Stashed changes
}
