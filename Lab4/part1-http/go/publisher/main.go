package main

import (
	"bufio"
	"bytes"
	"encoding/json"
	"fmt"
	"io"
	"net/http"
	"os"
	"regexp"
	"strings"
)

const help = `Commands (they are not sent as messages):
  /login <token>   use another token
  /topic <name>    publish to another topic
  /quit            leave
Start a line with // to send a message that begins with /.`

const interactiveHelp = `Commands:
  /enter <topic>   enter a topic (start publishing to it)
  /leave <topic>   leave a topic
  /use <topic>     set default topic for plain text lines
  /topic <topic>   publish to a topic (enters if needed)
  /topics          list entered topics
  /quit            exit
Plain text lines are published to the current /use topic.`

var topicName = regexp.MustCompile(`^[A-Za-z0-9_-]{1,64}$`)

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
	if len(args) < 3 {
		fmt.Println("Usage: publisher <brokerUrl> <topic> <sender> [token]")
		return
	}
	base := strings.TrimSuffix(args[0], "/")
	topic := args[1]
	sender := args[2]
	token := ""
	if len(args) >= 4 {
		token = args[3]
	}
<<<<<<< Updated upstream
	fmt.Printf("Publishing to %s topic=%s as %s. Type lines:\n", base, topic, sender)
=======
	fmt.Printf("Publishing to %s topic=%s as %s. Type lines (/help for commands):\n", base, topic, sender)
	client := &http.Client{Timeout: 15 * time.Second}
>>>>>>> Stashed changes
	scanner := bufio.NewScanner(os.Stdin)
	for scanner.Scan() {
		line := scanner.Text()
		if strings.TrimSpace(line) == "" {
			continue
		}
		// a line that starts with "/" is a command and is never sent; "//" sends one "/"
		if typed := strings.TrimSpace(line); strings.HasPrefix(typed, "//") {
			line = typed[1:]
		} else if strings.HasPrefix(typed, "/") {
			switch word := strings.Fields(typed); {
			case word[0] == "/quit":
				return
			case word[0] == "/login" && len(word) == 2:
				token = word[1]
				fmt.Println("Token changed. The next message uses it.")
			case word[0] == "/topic" && len(word) == 2 && topicName.MatchString(word[1]):
				topic = word[1]
				fmt.Println("Now publishing to topic=" + topic + ".")
			default:
				fmt.Println(help)
			}
			continue
		}
		payload, _ := json.Marshal(map[string]string{"sender": sender, "body": line})
		req, _ := http.NewRequest("POST", base+"/topics/"+topic+"/messages", bytes.NewReader(payload))
		req.Header.Set("Content-Type", "application/json")
		if token != "" {
			req.Header.Set("Authorization", "Bearer "+token)
		}
		resp, err := http.DefaultClient.Do(req)
		if err != nil {
			fmt.Println("error:", err)
			continue
		}
		body, _ := io.ReadAll(resp.Body)
		resp.Body.Close()
<<<<<<< Updated upstream
		fmt.Printf("%d %s: %s", resp.StatusCode, resp.Status, string(body))
=======
		// resp.Status is the code and the reason, for example "202 Accepted"
		fmt.Printf("%s: %s\n", resp.Status, strings.TrimSpace(string(body)))
		switch resp.StatusCode {
		case http.StatusUnauthorized:
			fmt.Println("The broker does not know this token. Type /login <token>, then send the message again.")
		case http.StatusForbidden:
			fmt.Printf("This token may not publish to topic %s. Type /topic <name> or /login <token>, then send again.\n", topic)
		}
>>>>>>> Stashed changes
	}
}

func runInteractive(args []string) {
	if len(args) < 2 {
		fmt.Println("Usage: publisher -interactive <brokerUrl> <sender>")
		return
	}
	base := strings.TrimSuffix(args[0], "/")
	sender := args[1]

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
		acc, err = interactiveLogin(reader, base, false)
	case "2":
		acc, err = interactiveRegister(reader, base, false)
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
	runPublisherLoop(reader, base, sender, acc)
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

	expectedType := "publisher"
	if isSubscriber {
		expectedType = "subscriber"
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

func runPublisherLoop(reader *bufio.Reader, base, sender string, acc accountInfo) {
	// Track entered topics
	enteredTopics := map[string]bool{}
	var currentTopic string

	client := &http.Client{Timeout: 15 * time.Second}

	fmt.Println(interactiveHelp)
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
			case "/topic":
				if len(fields) != 2 {
					fmt.Println("Usage: /topic <name>")
					break
				}
				topic := fields[1]
				if !topicName.MatchString(topic) {
					fmt.Println("Invalid topic name")
					break
				}
				// Also enter the topic if not already entered
				if !enteredTopics[topic] {
					if err := doEnterTopic(base, acc.Token, topic); err != nil {
						fmt.Println("Error:", err)
						break
					}
					enteredTopics[topic] = true
				}
				currentTopic = topic
				fmt.Println("Now publishing to topic=" + topic + ".")

			case "/enter":
				if len(fields) != 2 {
					fmt.Println("Usage: /enter <topic>")
					break
				}
				topic := fields[1]
				if !topicName.MatchString(topic) {
					fmt.Println("Invalid topic name")
					break
				}
				if err := doEnterTopic(base, acc.Token, topic); err != nil {
					fmt.Println("Error:", err)
					break
				}
				enteredTopics[topic] = true
				if currentTopic == "" {
					currentTopic = topic
				}
				fmt.Printf("Entered topic %s\n", topic)

			case "/leave":
				if len(fields) != 2 {
					fmt.Println("Usage: /leave <topic>")
					break
				}
				topic := fields[1]
				if err := doLeaveTopic(base, acc.Token, topic); err != nil {
					fmt.Println("Error:", err)
					break
				}
				delete(enteredTopics, topic)
				if currentTopic == topic {
					// Pick another entered topic if available
					currentTopic = ""
					for t := range enteredTopics {
						currentTopic = t
						break
					}
				}
				fmt.Printf("Left topic %s\n", topic)

			case "/use":
				if len(fields) != 2 {
					fmt.Println("Usage: /use <topic>")
					break
				}
				topic := fields[1]
				if !enteredTopics[topic] {
					fmt.Printf("Not entered in topic %s. Use /enter first.\n", topic)
					break
				}
				currentTopic = topic
				fmt.Printf("Now using topic %s\n", topic)

			case "/topics":
				// List entered topics via broker
				req, _ := http.NewRequest("GET", base+"/publishers/topics", nil)
				req.Header.Set("Authorization", "Bearer "+acc.Token)
				resp, err := client.Do(req)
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
					fmt.Println("Entered topics:")
					for _, t := range topics {
						marker := ""
						if t == currentTopic {
							marker = " (current)"
						}
						fmt.Printf("  %s%s\n", t, marker)
					}
				}

			case "/quit":
				fmt.Println("Goodbye!")
				return

			default:
				fmt.Println("Unknown command. Commands: /enter <topic>  /leave <topic>  /use <topic>  /topic <topic>  /topics  /quit")
			}
		} else {
			// Plain text - publish to current topic
			if currentTopic == "" {
				fmt.Println("No topic selected. Use /enter <topic> then /use <topic>")
				fmt.Print("> ")
				continue
			}
			payload, _ := json.Marshal(map[string]string{"sender": sender, "body": line})
			req, _ := http.NewRequest("POST", base+"/topics/"+currentTopic+"/messages", bytes.NewReader(payload))
			req.Header.Set("Content-Type", "application/json")
			req.Header.Set("Authorization", "Bearer "+acc.Token)
			resp, err := client.Do(req)
			if err != nil {
				fmt.Println("error:", err)
				fmt.Print("> ")
				continue
			}
			body, _ := io.ReadAll(resp.Body)
			resp.Body.Close()
			fmt.Printf("%s: %s\n", resp.Status, strings.TrimSpace(string(body)))
			switch resp.StatusCode {
			case http.StatusUnauthorized:
				fmt.Println("The broker does not know this token. Use /enter with a valid token.")
			case http.StatusForbidden:
				fmt.Printf("This token may not publish to topic %s. Use /enter <topic> or /login <token>, then send again.\n", currentTopic)
			}
		}
		fmt.Print("> ")
	}
}

func doEnterTopic(base, token, topic string) error {
	req, _ := http.NewRequest("POST", base+"/publishers/topics/"+topic, nil)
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

func doLeaveTopic(base, token, topic string) error {
	req, _ := http.NewRequest("DELETE", base+"/publishers/topics/"+topic, nil)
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