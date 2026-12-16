// Command subscriber is the interactive subscriber of the Lab 4 brokers. It works with the HTTP and the gRPC
// broker alike: it finds the one that is running.
//
//	subscriber                                tries localhost:8080 (HTTP), then localhost:5000 (gRPC)
//	subscriber 127.0.0.1:50051                tries HTTP, then gRPC, at that address
//	subscriber http://localhost:8080          HTTP only; grpc://localhost:5000 is gRPC only
//
// It starts a prompt that accepts /register, /login and /port N (the broker at localhost:N, before login).
// After login it prints the messages of the topics
// it subscribed to, including the ones missed since it last logged in; /help lists the commands.
package main

import (
	"fmt"
	"os"

	"nplabs/lab4grpc/internal/lab"
)

func main() {
	if len(os.Args) > 1 && (os.Args[1] == "-h" || os.Args[1] == "--help") {
		fmt.Fprintln(os.Stderr, "usage: subscriber [broker ...]   for example: subscriber localhost:5000 or subscriber http://localhost:8080")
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
	app := &lab.App{
		Role:       lab.Subscriber,
		Backend:    backend,
		Commands:   subscriberCommands(),
		AfterLogin: startFetching,
		Connect:    lab.Connect,
	}
	app.Run(os.Stdin, os.Stdout)
}
