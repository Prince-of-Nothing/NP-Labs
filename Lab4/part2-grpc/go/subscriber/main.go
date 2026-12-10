package main

import (
	"context"
	"errors"
	"fmt"
	"io"
	"os"
	"strconv"
	"strings"
	"sync"
	"time"

	"google.golang.org/grpc"
	"google.golang.org/grpc/credentials/insecure"
	"google.golang.org/grpc/metadata"

	pb "nplabs/lab4grpc/pb"
)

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
		state, note, err = openState(name, broker)
		if err != nil {
			fmt.Println("Cannot read the state file:", err)
			return
		}
		if note != "" {
			fmt.Println(note)
		}
	}
	// One stream per topic, all on the same connection, in parallel. The program ends
	// when every stream has ended.
	var wg sync.WaitGroup
	for _, topic := range topics {
		wg.Add(1)
		go func(topic string) {
			defer wg.Done()
			follow(client, broker, topic, &out, state, name, token)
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
func follow(client pb.BrokerClient, broker, topic string, out *sync.Mutex, state *resumeState, name, token string) {
	say := func(line string) {
		out.Lock()
		fmt.Println(line)
		out.Unlock()
	}
	req := &pb.SubscribeRequest{Topic: topic, Client: name}
	var after int64
	resuming := false
	if state != nil {
		if after, resuming = state.get(topic); resuming {
			req.AfterId = &after
		}
	}
	ctx := context.Background()
	if token != "" {
		ctx = metadata.AppendToOutgoingContext(ctx, "authorization", "Bearer "+token)
	}
	say(fmt.Sprintf("Subscribing to %s topic=%s", broker, topic))
	stream, err := client.Subscribe(ctx, req)
	if err != nil {
		say(fmt.Sprintf("RPC error (topic=%s): %v", topic, err))
		return
	}
	if token != "" {
		// the broker keeps the position of the account
		md, err := stream.Header()
		if err != nil {
			say(fmt.Sprintf("RPC error (topic=%s): %v", topic, err))
			return
		}
		get := func(key string) string {
			if v := md.Get(key); len(v) > 0 {
				return v[0]
			}
			return ""
		}
		head, _ := strconv.ParseInt(get("last-id"), 10, 64)
		from, _ := strconv.ParseInt(get("resume-after"), 10, 64)
		if account := get("account"); account == "" {
			say(fmt.Sprintf("warning (topic=%s): the broker did not confirm an account, so it will not keep your position", topic))
		} else {
			say(fmt.Sprintf("Account %q on topic=%s: resuming after id %d, %d missed message(s) first", account, topic, from, max(head-from, 0)))
		}
	}
	if state != nil {
		// the broker sends its headers as soon as the subscription is made
		md, err := stream.Header()
		if err != nil {
			say(fmt.Sprintf("RPC error (topic=%s): %v", topic, err))
			return
		}
		var head int64
		if v := md.Get("last-id"); len(v) > 0 {
			head, _ = strconv.ParseInt(v[0], 10, 64)
		}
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
		if state != nil {
			if err := state.set(topic, m.Id); err != nil {
				say(fmt.Sprintf("warning (topic=%s): cannot save the state file: %v", topic, err))
			}
		}
		if token != "" {
			// tell the broker the message arrived; a crash before this repeats one message
			actx, cancel := context.WithTimeout(metadata.AppendToOutgoingContext(context.Background(), "authorization", "Bearer "+token), 10*time.Second)
			_, err := client.Ack(actx, &pb.AckRequest{Topic: topic, Id: m.Id})
			cancel()
			if err != nil {
				say(fmt.Sprintf("warning (topic=%s): cannot acknowledge id %d: %v", topic, m.Id, err))
			}
		}
	}
	say(fmt.Sprintf("Stream ended: topic=%s", topic))
}
