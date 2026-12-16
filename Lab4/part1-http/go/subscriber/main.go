// Command subscriber is the interactive subscriber of the Lab 4 HTTP broker.
//
//	subscriber <broker URL>     for example: subscriber http://127.0.0.1:8080
//
// It starts a prompt that accepts /register and /login. After login it prints the messages of the topics
// it subscribed to, including the ones missed since it last logged in; /help lists the commands.
package main

import (
	"fmt"
	"os"

	"nplabs/lab4http/internal/lab"
)

func main() {
	if len(os.Args) != 2 || os.Args[1] == "-h" || os.Args[1] == "--help" {
		fmt.Fprintln(os.Stderr, "usage: subscriber <broker URL>   for example: subscriber http://127.0.0.1:8080")
		os.Exit(2)
	}
	app := &lab.App{
		Role:       lab.Subscriber,
		Backend:    lab.NewHTTP(os.Args[1]),
		Commands:   subscriberCommands(),
		AfterLogin: startFetching,
	}
	app.Run(os.Stdin, os.Stdout)
}
