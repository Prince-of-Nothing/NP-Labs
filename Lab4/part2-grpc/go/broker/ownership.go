package main

// Topic creation and ownership: an extension beyond the assignment. This file is the same
// in both Go brokers (part1-http and part2-grpc).
//
// A topic is created by its first publish. Two ways allow it:
//   - the publisher's line names the topic (for example "grades"): the topic is created by
//     the first message, as in the assignment, and has no owner;
//   - the publisher's line lists "*": the topic may be any new name. The publisher that
//     creates it becomes its owner. The owner is kept in broker-data/<topic>/owner.txt, so
//     it survives a restart, and the owner may keep publishing to it.
//
// For a topic that already exists, the token must be listed for that topic or belong to its
// owner. Anything else is refused with 403 (PermissionDenied over gRPC). An unknown or
// missing token is refused with 401 (Unauthenticated) before any of this is checked.

import (
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"strings"
)

// ownerName is the file that holds the owner of a topic, in the topic's folder.
const ownerName = "owner.txt"

// errTopicTaken: the name is in use by a topic that belongs to another publisher.
var errTopicTaken = errors.New("the topic belongs to another publisher")

// access is what a token may do with a topic.
type access int

const (
	accessDenied  access = iota
	accessAllowed        // the topic exists and the token may publish to it, or the topic is listed
	accessCreate         // the topic does not exist yet and the publisher may create it
)

// accessTo decides what the token may do with the topic. It changes nothing on disk.
func (b *Broker) accessTo(ti *TokenInfo, topic string) access {
	if !validTopic.MatchString(topic) {
		return accessDenied
	}
	owner, exists := b.ownerOf(topic)
	switch {
	case exists && (ti.Topics[topic] || (owner != "" && owner == ti.Identity)):
		return accessAllowed
	case exists:
		return accessDenied
	case ti.Topics[topic]:
		return accessAllowed
	case ti.Create:
		return accessCreate
	}
	return accessDenied
}

// ownerOf returns the owner of a topic and whether the topic exists. The owner is read from the
// topic's folder on every call, so a change made by the admin commands applies at the next
// publish. A topic exists when its folder exists. It does not create anything in memory.
func (b *Broker) ownerOf(topic string) (string, bool) {
	dir := filepath.Join(b.dataDir, topic)
	if data, err := os.ReadFile(filepath.Join(dir, ownerName)); err == nil {
		return strings.TrimSpace(string(data)), true
	}
	_, err := os.Stat(dir)
	return "", err == nil
}

// createTopic makes a new topic owned by the publisher. If the name is already in use by
// the same publisher (a retry that raced with the first), it succeeds; by anyone else it
// fails with errTopicTaken. Nothing is left behind when the owner file cannot be written.
func (b *Broker) createTopic(topic, publisher string) error {
	b.createMu.Lock()
	defer b.createMu.Unlock()
	owner, exists := b.ownerOf(topic)
	if exists {
		if owner == publisher {
			return nil
		}
		return errTopicTaken
	}
	dir := filepath.Join(b.dataDir, topic)
	if err := os.Mkdir(dir, 0755); err != nil {
		if os.IsExist(err) {
			return errTopicTaken
		}
		return err
	}
	if err := writeFileAtomic(filepath.Join(dir, ownerName), publisher+"\n"); err != nil {
		os.RemoveAll(dir)
		return fmt.Errorf("cannot record the owner: %v", err)
	}
	b.topic(topic) // known from now on: GET /topics lists it
	return nil
}

// writeFileAtomic writes the text to the path through a temporary file, synced and renamed.
func writeFileAtomic(path, text string) error {
	tmp := path + ".tmp"
	f, err := os.Create(tmp)
	if err != nil {
		return err
	}
	if _, err := f.WriteString(text); err != nil {
		f.Close()
		return err
	}
	if err := f.Sync(); err != nil {
		f.Close()
		return err
	}
	if err := f.Close(); err != nil {
		return err
	}
	return os.Rename(tmp, path)
}

// loadOwner reads the owner file of a topic folder. A missing file means no owner.
func loadOwner(dataDir, topic string) (string, error) {
	data, err := os.ReadFile(filepath.Join(dataDir, topic, ownerName))
	if os.IsNotExist(err) {
		return "", nil
	}
	if err != nil {
		return "", err
	}
	owner := strings.TrimSpace(string(data))
	if !reName.MatchString(owner) {
		return "", fmt.Errorf("%s holds %q, which is not a publisher name", ownerName, owner)
	}
	return owner, nil
}

// publisherCanPublish checks if a publisher (with the given TokenInfo and identity) may publish to a topic.
// For existing topics: allowed if topic is in token's list, or publisher owns it, or publisher has entered it.
// For new topics: allowed if token has Create ("*").
func (b *Broker) publisherCanPublish(ti *TokenInfo, identity, topic string) (access, error) {
	if !validTopic.MatchString(topic) {
		return accessDenied, nil
	}
	owner, exists := b.ownerOf(topic)
	switch {
	case exists && (ti.Topics[topic] || (owner != "" && owner == identity) || b.hasEnteredTopic(identity, topic)):
		return accessAllowed, nil
	case exists:
		return accessDenied, nil
	case ti.Topics[topic]:
		return accessAllowed, nil
	case ti.Create:
		return accessCreate, nil
	}
	return accessDenied, nil
}
