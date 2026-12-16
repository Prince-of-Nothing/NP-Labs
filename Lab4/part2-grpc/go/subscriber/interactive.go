package main

import (
	"fmt"

	"nplabs/lab4grpc/internal/lab"
)

func subscriberCommands() map[string]lab.Command {
	return map[string]lab.Command{
		"/subscribe":   subscribe,
		"/unsubscribe": unsubscribe,
	}
}

// subscribe follows a topic. The messages from now on are printed; the messages before it are not.
func subscribe(c *lab.Client, args []string) error {
	if len(args) != 1 {
		return usage(`/subscribe "topic"`)
	}
	topic := args[0]
	err := c.Do(func(token string) error { return c.Backend().Follow(token, topic) })
	if err != nil {
		return err
	}
	c.Print("subscribed to %s", topic)
	return nil
}

// unsubscribe stops following a topic. Its messages are no longer printed or kept as missed.
func unsubscribe(c *lab.Client, args []string) error {
	if len(args) != 1 {
		return usage(`/unsubscribe "topic"`)
	}
	topic := args[0]
	err := c.Do(func(token string) error { return c.Backend().Unfollow(token, topic) })
	if err != nil {
		return err
	}
	c.Print("unsubscribed from %s", topic)
	return nil
}

func usage(form string) error {
	return fmt.Errorf("usage: %s", form)
}
