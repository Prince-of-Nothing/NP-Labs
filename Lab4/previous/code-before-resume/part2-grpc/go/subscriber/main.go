package main

import (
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
}
