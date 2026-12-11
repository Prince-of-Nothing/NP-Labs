package main

import (
	"bufio"
	"context"
	"fmt"
	"os"
	"regexp"
	"strings"

	"google.golang.org/grpc"
	"google.golang.org/grpc/codes"
	"google.golang.org/grpc/credentials/insecure"
	"google.golang.org/grpc/metadata"
	"google.golang.org/grpc/status"

	pb "nplabs/lab4grpc/pb"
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
	broker := args[0]
	topic := args[1]
	sender := args[2]
	token := ""
	if len(args) >= 4 {
		token = args[3]
	}
	conn, err := grpc.NewClient(broker, grpc.WithTransportCredentials(insecure.NewCredentials()))
	if err != nil {
		fmt.Println("connect error:", err)
		return
	}
	defer conn.Close()
	client := pb.NewBrokerClient(conn)

	fmt.Printf("Publishing to %s topic=%s as %s. Type lines (/help for commands):\n", broker, topic, sender)
	scanner := bufio.NewScanner(os.Stdin)
	for scanner.Scan() {
		line := scanner.Text()
		if strings.TrimSpace(line) == "" {
			continue
		}
<<<<<<< Updated upstream
		ctx := context.Background()
=======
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
		// a publish that gets no answer in 15 seconds is reported instead of waiting for ever
		ctx, cancel := context.WithTimeout(context.Background(), 15*time.Second)
>>>>>>> Stashed changes
		req := &pb.PublishRequest{Topic: topic, Sender: sender, Body: line}
		if token != "" {
			ctx = metadata.AppendToOutgoingContext(ctx, "authorization", "Bearer "+token)
		}
		reply, err := client.Publish(ctx, req)
		if err != nil {
			fmt.Println("RPC error:", err)
			switch status.Code(err) {
			case codes.Unauthenticated:
				fmt.Println("The broker does not know this token. Type /login <token>, then send the message again.")
			case codes.PermissionDenied:
				fmt.Printf("This token may not publish to topic %s. Type /topic <name> or /login <token>, then send again.\n", topic)
			}
			continue
		}
		fmt.Printf("Published id=%d\n", reply.Id)
	}
}

func runInteractive(args []string) {
	if len(args) < 2 {
		fmt.Println("Usage: publisher -interactive <brokerUrl> <sender>")
		return
	}
	broker := args[0]
	sender := args[1]

	conn, err := grpc.NewClient(broker, grpc.WithTransportCredentials(insecure.NewCredentials()))
	if err != nil {
		fmt.Println("connect error:", err)
		return
	}
	defer conn.Close()
	client := pb.NewBrokerClient(conn)

	reader := bufio.NewReader(os.Stdin)

	// Interactive startup flow
	fmt.Println("1) Log in")
	fmt.Println("2) Create account")
	fmt.Print("Choice: ")
	choice, _ := reader.ReadString('\n')
	choice = strings.TrimSpace(choice)

	var token, identity string
	switch choice {
	case "1":
		token, identity, err = interactiveLogin(reader, client)
	case "2":
		token, identity, err = interactiveRegister(reader, client)
	default:
		fmt.Println("Invalid choice")
		return
	}
	if err != nil {
		fmt.Println("Error:", err)
		return
	}

	fmt.Printf("Logged in as %s\n", identity)

	// Main interactive loop
	runPublisherLoop(reader, client, broker, sender, token)
}

func interactiveLogin(reader *bufio.Reader, client pb.BrokerClient) (string, string, error) {
	fmt.Print("Token: ")
	token, _ := reader.ReadString('\n')
	token = strings.TrimSpace(token)

	ctx := context.Background()
	reply, err := client.Login(ctx, &pb.LoginRequest{Token: token})
	if err != nil {
		return "", "", err
	}
	if reply.Type != "publisher" {
		return "", "", fmt.Errorf("token is for a %s, not a publisher", reply.Type)
	}

	return token, reply.Identity, nil
}

func interactiveRegister(reader *bufio.Reader, client pb.BrokerClient) (string, string, error) {
	fmt.Print("Name: ")
	name, _ := reader.ReadString('\n')
	name = strings.TrimSpace(name)

	fmt.Print("Password: ")
	password, _ := reader.ReadString('\n')
	password = strings.TrimSpace(password)

	ctx := context.Background()
	reply, err := client.Register(ctx, &pb.RegisterRequest{
		Password:    password,
		Topics:      "*",
		IsPublisher: true,
	})
	if err != nil {
		return "", "", err
	}

	fmt.Printf("Account created. Your token: %s\n", reply.Token)
	fmt.Println("Save this token - it will not be shown again.")

	return reply.Token, reply.Identity, nil
}

func runPublisherLoop(reader *bufio.Reader, client pb.BrokerClient, broker, sender, token string) {
	// Track entered topics
	enteredTopics := map[string]bool{}
	var currentTopic string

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
					if err := doEnterTopic(client, token, topic); err != nil {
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
				if err := doEnterTopic(client, token, topic); err != nil {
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
				if err := doLeaveTopic(client, token, topic); err != nil {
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
				ctx := metadata.AppendToOutgoingContext(context.Background(), "authorization", "Bearer "+token)
				resp, err := client.ListSubscriptions(ctx, &pb.ListSubscriptionsRequest{})
				if err != nil {
					fmt.Println("Error:", err)
					break
				}
				fmt.Println("Entered topics:")
				for _, t := range resp.Topics {
					marker := ""
					if t == currentTopic {
						marker = " (current)"
					}
					fmt.Printf("  %s%s\n", t, marker)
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
			ctx, cancel := context.WithTimeout(context.Background(), 15*time.Second)
			req := &pb.PublishRequest{Topic: currentTopic, Sender: sender, Body: line}
			ctx = metadata.AppendToOutgoingContext(ctx, "authorization", "Bearer "+token)
			reply, err := client.Publish(ctx, req)
			cancel()
			if err != nil {
				fmt.Println("error:", err)
				switch status.Code(err) {
				case codes.Unauthenticated:
					fmt.Println("The broker does not know this token. Use /enter with a valid token.")
				case codes.PermissionDenied:
					fmt.Printf("This token may not publish to topic %s. Use /enter <topic> or /login <token>, then send again.\n", currentTopic)
				}
				fmt.Print("> ")
				continue
			}
			fmt.Printf("Published id=%d\n", reply.Id)
		}
		fmt.Print("> ")
	}
}

func doEnterTopic(client pb.BrokerClient, token, topic string) error {
	ctx := metadata.AppendToOutgoingContext(context.Background(), "authorization", "Bearer "+token)
	_, err := client.EnterTopic(ctx, &pb.EnterTopicRequest{Topic: topic})
	return err
}

func doLeaveTopic(client pb.BrokerClient, token, topic string) error {
	ctx := metadata.AppendToOutgoingContext(context.Background(), "authorization", "Bearer "+token)
	_, err := client.LeaveTopic(ctx, &pb.LeaveTopicRequest{Topic: topic})
	return err
}