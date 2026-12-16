// Command publisher is the interactive publisher of the Lab 4 brokers. It works with the HTTP and the gRPC
// broker alike: it finds the one that is running.
//
//	publisher                                 tries localhost:8080 (HTTP), then localhost:5000 (gRPC)
//	publisher 127.0.0.1:50051                 tries HTTP, then gRPC, at that address
//	publisher http://localhost:8080           HTTP only; grpc://localhost:5000 is gRPC only
//
// It starts a prompt that accepts /register, /login and /port N (the broker at localhost:N, before login).
// After login it accepts the publisher commands;
// /help lists them.
package main

import (
	"fmt"
	"os"
	"strings"

	"nplabs/lab4grpc/internal/lab"
)

func main() {
	if len(os.Args) > 1 && (os.Args[1] == "-h" || os.Args[1] == "--help") {
		fmt.Fprintln(os.Stderr, "usage: publisher [broker ...]   for example: publisher localhost:5000 or publisher http://localhost:8080")
		os.Exit(2)
	}
	addresses := os.Args[1:]
	if len(addresses) == 0 {
		addresses = lab.DefaultBrokers
	}
	backend, found, err := lab.Connect(addresses)
	if err != nil {
		fmt.Fprintln(os.Stderr, err)
		fmt.Fprintln(os.Stderr, "start a broker, then set its port at the prompt with /port N")
	} else {
		fmt.Fprintf(os.Stderr, "broker found: %s\n", found)
	}
	app := &lab.App{Role: lab.Publisher, Backend: backend, Commands: publisherCommands(), Connect: lab.Connect}
	app.Run(os.Stdin, os.Stdout)
}

func publisherCommands() map[string]lab.Command {
	return map[string]lab.Command{
		"/create_topic":         createTopic,
		"/authentificate_topic": authenticateTopic,
		"/publish":              publish,
		"/publish_focus":        publishFocus,
	}
}

// createTopic makes a topic with its password. The creator is authenticated on it.
func createTopic(c *lab.Client, args []string) error {
	if len(args) != 2 {
		return usage(`/create_topic "topic" "password"`)
	}
	topic, password := args[0], args[1]
	err := c.Do(func(token string) error { return c.Backend().CreateTopic(token, topic, password) })
	if err != nil {
		return err
	}
	c.RememberTopic(topic, password)
	c.Print("created topic %s; you are authenticated on it", topic)
	return nil
}

// authenticateTopic gives the password of a topic, which lets this publisher publish to it.
func authenticateTopic(c *lab.Client, args []string) error {
	if len(args) != 2 {
		return usage(`/authentificate_topic "topic" "password"`)
	}
	topic, password := args[0], args[1]
	err := c.Do(func(token string) error { return c.Backend().Authenticate(token, topic, password) })
	if err != nil {
		return err
	}
	c.RememberTopic(topic, password)
	c.Print("authenticated on topic %s", topic)
	return nil
}

// publish sends one message. Words after the topic are joined, so the message may be typed without quotes.
func publish(c *lab.Client, args []string) error {
	if len(args) < 2 {
		return usage(`/publish "topic" "message"`)
	}
	msg, err := c.Publish(args[0], strings.Join(args[1:], " "))
	if err != nil {
		return err
	}
	c.Print("published #%d to %s", msg.ID, args[0])
	return nil
}

// publishFocus turns the prompt into a message box for one topic until /exit.
func publishFocus(c *lab.Client, args []string) error {
	if len(args) != 1 {
		return usage(`/publish_focus "topic"`)
	}
	c.SetFocus(args[0])
	c.Print("focus mode on %s: every line you type is published there; /exit leaves focus mode", args[0])
	return nil
}

func usage(form string) error {
	return fmt.Errorf("usage: %s", form)
}
