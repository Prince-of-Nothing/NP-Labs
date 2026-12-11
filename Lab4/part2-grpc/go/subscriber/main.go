package main

import (
	"bufio"
	"context"
	"errors"
	"fmt"
	"io"
	"os"
	"strings"
	"sync"

	"google.golang.org/grpc"
	"google.golang.org/grpc/credentials/insecure"

	pb "nplabs/lab4grpc/pb"
)

const usage = "Usage: subscriber <brokerUrl> <topic>[,<topic>...]"

const interactiveUsage = `Usage: subscriber -interactive <brokerUrl>`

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
	broker := args[0]
	topics := splitTopics(args[1])
	if len(topics) == 0 {
		fmt.Println(usage)
		return
	}
	conn, err := grpc.NewClient(broker, grpc.WithTransportCredentials(insecure.NewCredentials()))
	if err != nil {
		fmt.Println("connect error:", err)
		return
	}
	defer conn.Close()
	client := pb.NewBrokerClient(conn)

	// One stream per topic, all on the same connection, in parallel. The program ends
	// when every stream has ended.
	var out sync.Mutex // keeps the lines of the streams apart
	var wg sync.WaitGroup
	for _, topic := range topics {
		wg.Add(1)
		go func(topic string) {
			defer wg.Done()
			follow(client, broker, topic, &out)
		}(topic)
	}
	wg.Wait()
}

<<<<<<< Updated upstream
=======
func runInteractive(args []string) {
	if len(args) < 1 {
		fmt.Println(interactiveUsage)
		return
	}
	broker := args[0]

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
	runSubscriberLoop(reader, client, broker, token, identity)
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
	if reply.Type != "subscriber" {
		return "", "", fmt.Errorf("token is for a %s, not a subscriber", reply.Type)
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
		IsPublisher: false,
	})
	if err != nil {
		return "", "", err
	}

	fmt.Printf("Account created. Your token: %s\n", reply.Token)
	fmt.Println("Save this token - it will not be shown again.")

	return reply.Token, reply.Identity, nil
}

func runSubscriberLoop(reader *bufio.Reader, client pb.BrokerClient, broker, token, identity string) {
	// Track active subscriptions
	subscriptions := map[string]*subscriptionState{}
	var subMu sync.Mutex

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
				if err := doSubscribe(client, token, topic); err != nil {
					fmt.Println("Error:", err)
					break
				}
				subMu.Lock()
				if subscriptions[topic] == nil {
					subscriptions[topic] = &subscriptionState{topic: topic, token: token}
				}
				// Restart stream for this topic
				go subscriptions[topic].restartStream(client, broker, &subMu)
				subMu.Unlock()
				fmt.Printf("Subscribed to %s\n", topic)

			case "/unsub":
				if len(fields) != 2 {
					fmt.Println("Usage: /unsub <topic>")
					break
				}
				topic := fields[1]
				if err := doUnsubscribe(client, token, topic); err != nil {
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
				ctx := metadata.AppendToOutgoingContext(context.Background(), "authorization", "Bearer "+token)
				resp, err := client.ListSubscriptions(ctx, &pb.ListSubscriptionsRequest{})
				if err != nil {
					fmt.Println("Error:", err)
					break
				}
				fmt.Println("Subscribed topics:")
				for _, t := range resp.Topics {
					fmt.Println("  ", t)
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
	topic      string
	token      string
	lastID     int64
	stopCh     chan struct{}
	streamDone chan struct{}
}

func (s *subscriptionState) restartStream(client pb.BrokerClient, broker string, subMu *sync.Mutex) {
	// Stop existing stream if any
	s.stop()

	s.stopCh = make(chan struct{})
	s.streamDone = make(chan struct{})

	go func() {
		defer close(s.streamDone)
		followInteractive(client, broker, s.topic, s.token, s.stopCh, &s.lastID)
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

func followInteractive(client pb.BrokerClient, broker, topic, token string, stopCh <-chan struct{}, lastID *int64) {
	say := func(line string) {
		fmt.Println(line)
	}

	ctx := metadata.AppendToOutgoingContext(context.Background(), "authorization", "Bearer "+token)
	req := &pb.SubscribeRequest{Topic: topic, Client: "interactive"}
	if *lastID > 0 {
		req.AfterId = lastID
	}

	say(fmt.Sprintf("Subscribing to %s topic=%s", broker, topic))
	stream, err := client.Subscribe(ctx, req)
	if err != nil {
		select {
		case <-stopCh:
			return // intentional stop
		default:
			say(fmt.Sprintf("error (topic=%s): %v", topic, err))
			return
		}
	}

	// Read headers
	md, err := stream.Header()
	if err != nil {
		select {
		case <-stopCh:
			return
		default:
			say(fmt.Sprintf("header error (topic=%s): %v", topic, err))
			return
		}
	}

	getHeader := func(key string) string {
		if v := md.Get(key); len(v) > 0 {
			return v[0]
		}
		return ""
	}

	head, _ := strconv.ParseInt(getHeader("last-id"), 10, 64)
	from, _ := strconv.ParseInt(getHeader("resume-after"), 10, 64)
	if account := getHeader("account"); account != "" {
		say(fmt.Sprintf("Account %q on topic=%s: resuming after id %d, %d missed message(s) first", account, topic, from, max(head-from, 0)))
	}

	if *lastID == 0 {
		// first start: remember where the topic is now
		*lastID = head
		say(fmt.Sprintf("First start on topic=%s: following from id %d", topic, head))
	} else if head < *lastID {
		say(fmt.Sprintf("Resuming topic=%s: the broker's newest id %d is below the saved id %d, so its data was reset; receiving everything it has", topic, head, *lastID))
	} else {
		say(fmt.Sprintf("Resuming topic=%s after id %d: %d missed message(s) first", topic, *lastID, head-*lastID))
	}

	for {
		select {
		case <-stopCh:
			return
		default:
		}

		m, err := stream.Recv()
		if errors.Is(err, io.EOF) {
			break
		}
		if err != nil {
			select {
			case <-stopCh:
				return
			default:
				say(fmt.Sprintf("stream error (topic=%s): %v", topic, err))
				return
			}
		}
		say(fmt.Sprintf("[%s] %s: %s", m.Topic, m.Sender, m.Body))
		if m.Id > *lastID {
			*lastID = m.Id
		}
		// Acknowledge
		actx, cancel := context.WithTimeout(metadata.AppendToOutgoingContext(context.Background(), "authorization", "Bearer "+token), 10*time.Second)
		_, err = client.Ack(actx, &pb.AckRequest{Topic: topic, Id: m.Id})
		cancel()
		if err != nil {
			say(fmt.Sprintf("warning (topic=%s): cannot acknowledge id %d: %v", topic, m.Id, err))
		}
	}
	say(fmt.Sprintf("Stream ended: topic=%s", topic))
}

func doSubscribe(client pb.BrokerClient, token, topic string) error {
	ctx := metadata.AppendToOutgoingContext(context.Background(), "authorization", "Bearer "+token)
	_, err := client.Sub(ctx, &pb.SubRequest{Topic: topic})
	return err
}

func doUnsubscribe(client pb.BrokerClient, token, topic string) error {
	ctx := metadata.AppendToOutgoingContext(context.Background(), "authorization", "Bearer "+token)
	_, err := client.Unsub(ctx, &pb.UnsubRequest{Topic: topic})
	return err
}

// --- Non-interactive functions (unchanged) ---

// followAll follows every topic of the broker. It reads the topic list every two seconds and starts
// a follower for each topic it has not seen, so a topic created later is followed too. A stream that
// ends is started again at the next look: with an account token that logs in again and receives what
// it missed. A topic the account may not read (PermissionDenied) is not tried again.
func followAll(client pb.BrokerClient, broker string, out *sync.Mutex, state *resumeState, name, token string) {
	say := func(line string) {
		out.Lock()
		fmt.Println(line)
		out.Unlock()
	}
	say(fmt.Sprintf("Following every topic (*) of %s: new topics are picked up every 2 seconds. Stop with Ctrl+C.", broker))
	running := map[string]bool{}
	var mu sync.Mutex
	for {
		reply, err := client.ListTopics(context.Background(), &pb.ListTopicsRequest{})
		if err != nil {
			say(fmt.Sprintf("cannot read the topic list of %s (%v); trying again", broker, err))
		} else {
			for _, info := range reply.Topics {
				topic := info.Name
				mu.Lock()
				busy := running[topic]
				running[topic] = true
				mu.Unlock()
				if busy {
					continue
				}
				go func(topic string) {
					refused := follow(client, broker, topic, out, state, name, token)
					mu.Lock()
					running[topic] = refused
					mu.Unlock()
				}(topic)
			}
		}
		time.Sleep(2 * time.Second)
	}
}

// refusedBy reports what the broker said about a call: a login refused (Unauthenticated), a topic the
// account may not read (PermissionDenied), or neither.
func refusedBy(err error) codes.Code { return status.Code(err) }

// loginRefused ends the program with a message: the broker does not know the account token.
func loginRefused(say func(string)) {
	say("Login refused: the broker does not know this account token (Unauthenticated).")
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
func follow(client pb.BrokerClient, broker, topic string, out *sync.Mutex) {
	say := func(line string) {
		out.Lock()
		fmt.Println(line)
		out.Unlock()
	}
	say(fmt.Sprintf("Subscribing to %s topic=%s", broker, topic))
	stream, err := client.Subscribe(context.Background(), &pb.SubscribeRequest{Topic: topic})
	if err != nil {
		say(fmt.Sprintf("RPC error (topic=%s): %v", topic, err))
		return
	}
	for {
		m, err := stream.Recv()
		if errors.Is(err, io.EOF) {
			break
		}
		if err != nil {
			say(fmt.Sprintf("stream error (topic=%s): %v", topic, err))
			break
		}
		say(fmt.Sprintf("[%s] %s: %s", m.Topic, m.Sender, m.Body))
	}
	say(fmt.Sprintf("Stream ended: topic=%s", topic))
<<<<<<< Updated upstream
}
=======
	return false
}

// refusal prints a failed subscription: a refused account token ends the program, a topic the
// account may not read is reported and reported as refused, anything else is a plain RPC error.
func refusal(say func(string), token, topic string, err error) bool {
	switch {
	case token != "" && refusedBy(err) == codes.Unauthenticated:
		loginRefused(say)
	case token != "" && refusedBy(err) == codes.PermissionDenied:
		say(fmt.Sprintf("This account may not read topic=%s (PermissionDenied): ask the admin to grant the topic", topic))
		return true
	default:
		say(fmt.Sprintf("RPC error (topic=%s): %v", topic, err))
	}
	return false
}
>>>>>>> Stashed changes
