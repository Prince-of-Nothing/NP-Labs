package main

import (
	"time"

	"nplabs/lab4http/internal/lab"
)

// startFetching runs once after the subscriber logs in. Every second it asks the broker for the messages
// of the subscribed topics after the last one acknowledged, prints them, and then acknowledges them. A
// message is acknowledged only after it is printed, so a message is never lost; it may be printed twice
// if the acknowledgement fails.
func startFetching(c *lab.Client) {
	go func() {
		ticker := time.NewTicker(time.Second)
		defer ticker.Stop()
		lastError := ""
		for range ticker.C {
			if !c.LoggedIn() {
				continue
			}
			err := fetchAndAcknowledge(c)
			switch {
			case err == nil:
				lastError = ""
			case err.Error() != lastError:
				lastError = err.Error()
				c.Print("fetching messages failed: %v", err)
			}
		}
	}()
}

func fetchAndAcknowledge(c *lab.Client) error {
	var messages []lab.Message
	err := c.Do(func(token string) error {
		var err error
		messages, err = c.Backend().Fetch(token)
		return err
	})
	if err != nil {
		return err
	}
	highest := map[string]int64{}
	for _, m := range messages {
		c.Print("%s #%d %s: %s", m.Topic, m.ID, m.Sender, m.Body)
		if m.ID > highest[m.Topic] {
			highest[m.Topic] = m.ID
		}
	}
	for topic, id := range highest {
		err := c.Do(func(token string) error { return c.Backend().Acknowledge(token, topic, id) })
		if err != nil {
			return err
		}
	}
	return nil
}
