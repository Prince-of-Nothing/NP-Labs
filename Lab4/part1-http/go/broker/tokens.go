package main

<<<<<<< Updated upstream
=======
// Publisher tokens (the tokens file) and the secrets of the subscriber accounts (the
// subscribers file). This file is the same in both Go brokers (part1-http and part2-grpc).
//
// One entry per line:
//
//	<label>_<hash> <topic1,topic2>
//
// A token has the form <label>_<secret>, for example grades_9f2c1d7a0b6e4f83, where the label
// says what the token is for ("grades", "teacher", "all") and is not secret. The file keeps the
// label in front of a salted PBKDF2-HMAC-SHA256 hash of the whole token, never the token itself:
//
//	grades_pbkdf2-sha256$600000$<salt, base64>$<key, base64>
//
// A token without a label (tok-..., sub-..., or any other text) and a line without a label work
// as before.
//
// A line holds no name. The broker knows the holder by an identity derived from the stored
// secret (identityOf). The identity is the owner of the topics the publisher creates, the key
// of an account's positions and the sender of its messages. A line of the older format,
// "<secret> <name> <topics>", still works: its name is the identity, and "broker admin
// publishers hash" removes the name.
//
// The admin commands write hashes and print the token once. An older file that still has the
// token in plain text keeps working; "broker admin publishers hash" converts it.
// In a publisher's topic list "*" means: may create topics that do not exist yet (see
// ownership.go). A subscriber account's list may be "*" for every topic.

>>>>>>> Stashed changes
import (
	"bytes"
	"crypto/sha256"
	"encoding/binary"
	"encoding/hex"
	"fmt"
	"log"
	"os"
	"path/filepath"
<<<<<<< Updated upstream
=======
	"regexp"
	"strconv"
>>>>>>> Stashed changes
	"strings"
	"sync"
	"unicode/utf16"
)

// TokenInfo is one entry of the tokens file: the token's publisher and the topics
// the token may publish to.
type TokenInfo struct {
<<<<<<< Updated upstream
	Publisher string
	Topics    map[string]bool
=======
	// Identity is how the broker knows the holder: identityOf the stored secret, or the name of
	// a line of the older format.
	Identity string
	// Topics are the topics the token may use by name. For subscriber accounts nil means
	// every topic.
	Topics map[string]bool
	// Create is set when a publisher's line lists "*": the publisher may create topics.
	Create bool
>>>>>>> Stashed changes
}

// tokenCache remembers the last state of the tokens file that was written to the log.
type tokenCache struct {
	mu    sync.Mutex
	state string
}

<<<<<<< Updated upstream
// lookupToken reads the tokens file on every call, so an edit takes effect at the next
// publish, with no restart. It returns the token's entry (nil when the token is not in
// the file) and whether the file could be read at all. A change of the file, or of
// whether it can be read, is written to the log once.
func (b *Broker) lookupToken(tok string) (*TokenInfo, bool) {
	abs, _ := filepath.Abs(b.tokensFile)
	data, err := os.ReadFile(b.tokensFile)
	b.tokens.mu.Lock()
	defer b.tokens.mu.Unlock()
=======
const (
	kdfPrefix     = "pbkdf2-sha256$"
	kdfIterations = 600000 // the OWASP 2023 figure for PBKDF2-HMAC-SHA256
	kdfSaltBytes  = 16
	kdfKeyBytes   = 32
)

// labelRe is a label: letters, digits and "-", 1 to 32 characters. A label is not a secret.
var labelRe = regexp.MustCompile(`^[A-Za-z0-9-]{1,32}$`)

// splitStored splits a token or a stored secret at its label: the text before the first "_", when
// that is a valid label. Without one, label is "" and rest is the whole string.
func splitStored(stored string) (label, rest string) {
	if i := strings.IndexByte(stored, '_'); i > 0 && labelRe.MatchString(stored[:i]) {
		return stored[:i], stored[i+1:]
	}
	return "", stored
}

// isHashed reports whether a stored secret is a hash (as opposed to a plain-text token). A hash
// may follow a label.
func isHashed(secret string) bool {
	_, rest := splitStored(secret)
	return strings.HasPrefix(rest, kdfPrefix)
}

// storeToken returns the stored form of a token: its hash, with the label in front when it has one.
// The hash is over the whole token, label included, so the label is checked as well.
func storeToken(token string) (string, error) {
	label, _ := splitStored(token)
	h, err := hashSecret(token)
	if err != nil || label == "" {
		return h, err
	}
	return label + "_" + h, nil
}

// hashSecret returns the stored form of a token: a new random salt, then PBKDF2.
func hashSecret(secret string) (string, error) {
	salt := make([]byte, kdfSaltBytes)
	if _, err := rand.Read(salt); err != nil {
		return "", err
	}
	key, err := pbkdf2.Key(sha256.New, secret, salt, kdfIterations, kdfKeyBytes)
	if err != nil {
		return "", err
	}
	return fmt.Sprintf("%s%d$%s$%s", kdfPrefix, kdfIterations,
		base64.StdEncoding.EncodeToString(salt), base64.StdEncoding.EncodeToString(key)), nil
}

// secretMatches reports whether the presented token is the secret stored in one line. A
// plain-text secret is compared as it is. A hash is derived again from the presented token
// with the stored salt and iteration count, and the two keys are compared in constant time.
// A malformed hash never matches.
func secretMatches(stored, presented string) bool {
	_, rest := splitStored(stored)
	if !strings.HasPrefix(rest, kdfPrefix) {
		return subtle.ConstantTimeCompare([]byte(stored), []byte(presented)) == 1
	}
	parts := strings.Split(rest, "$")
	if len(parts) != 4 {
		return false
	}
	iter, err := strconv.Atoi(parts[1])
	if err != nil || iter < 1000 || iter > 10000000 {
		return false
	}
	salt, errSalt := base64.StdEncoding.DecodeString(parts[2])
	want, errKey := base64.StdEncoding.DecodeString(parts[3])
	if errSalt != nil || errKey != nil || len(salt) == 0 || len(want) == 0 {
		return false
	}
	key, err := pbkdf2.Key(sha256.New, presented, salt, iter, len(want))
	if err != nil {
		return false
	}
	return subtle.ConstantTimeCompare(key, want) == 1
}

// credCache remembers the entries of one file that the presented tokens matched. Hashing
// takes about 70 ms, so each token is hashed once per version of the file. The cache is
// emptied as soon as the file changes, so an edit, a rotation or a removal takes effect at
// the next publish or subscribe.
type credCache struct {
	mu       sync.Mutex
	state    string // the file as last seen (a hash of its bytes), or why it was unreadable
	verified map[[32]byte]TokenInfo
}

// credFile describes one file of credentials.
type credFile struct {
	path     string
	accounts bool // the subscribers file (accounts) rather than the tokens file
}

// lookupFile finds the entry of a token. The file is read on every call. It returns nil when
// the token is not in the file, and false when the file cannot be read at all. A change of
// the file, or of whether it can be read, is written to the log once.
func lookupFile(f credFile, cache *credCache, token string) (*TokenInfo, bool) {
	abs, _ := filepath.Abs(f.path)
	label, parse := "Tokens file", parseTokens
	if f.accounts {
		label, parse = "Subscribers file", parseAccounts
	}
	data, err := os.ReadFile(f.path)
>>>>>>> Stashed changes
	if err != nil {
		state := "unreadable: " + err.Error()
		if state != b.tokens.state {
			b.tokens.state = state
			log.Printf("Tokens file cannot be read: %s (%v). Publishes are refused until it can be read.", abs, err)
		}
		return nil, false
	}
	state := fmt.Sprintf("loaded: %x", sha256.Sum256(data))
	entries, skipped := parseTokens(decodeTokens(data))
	if state != b.tokens.state {
		b.tokens.state = state
		log.Printf("Tokens file loaded: %s (%d tokens, %d lines skipped)", abs, len(entries), skipped)
	}
	return entries[tok], true
}

// decodeTokens returns the text of the tokens file. Notepad and VS Code write UTF-8,
// with or without a byte order mark. Windows PowerShell 5 (">" redirection) writes
// UTF-16 with a byte order mark, which is decoded here.
func decodeTokens(data []byte) string {
	switch {
	case bytes.HasPrefix(data, []byte{0xFF, 0xFE}):
		return decodeUTF16(data[2:], binary.LittleEndian)
	case bytes.HasPrefix(data, []byte{0xFE, 0xFF}):
		return decodeUTF16(data[2:], binary.BigEndian)
	}
	return strings.TrimPrefix(string(data), "\uFEFF")
}

func decodeUTF16(b []byte, order binary.ByteOrder) string {
	units := make([]uint16, 0, len(b)/2)
	for i := 0; i+1 < len(b); i += 2 {
		units = append(units, order.Uint16(b[i:i+2]))
	}
	return string(utf16.Decode(units))
}

<<<<<<< Updated upstream
// parseTokens reads one entry per line: <token> <publisher> <topic1,topic2>. Fields are
// separated by any white space, so Windows line endings and tabs are accepted. The first
// line that names a token wins. A line with fewer than three fields is skipped and counted.
func parseTokens(text string) (map[string]*TokenInfo, int) {
	entries := map[string]*TokenInfo{}
=======
// identityOf is the identity of a line of the current format: "id-" and 16 hex digits of a
// SHA-256 over the stored secret. It does not reveal the token. It changes only when the secret
// changes (rotate, hash), and the admin commands then move what the broker keeps under it.
func identityOf(secret string) string {
	sum := sha256.Sum256([]byte("lab4-identity\n" + secret))
	return "id-" + hex.EncodeToString(sum[:8])
}

// parseLines reads a tokens file (accounts false) or a subscribers file (accounts true).
// Supported line formats:
// 1. New interactive format: "<identity> <stored_secret> <topic1> <topic2> ..." (space-separated topics)
// 2. Current format: "<stored_secret> <topic1,topic2,...>" (comma-separated topics)
// 3. Legacy format: "<stored_secret> <name> <topic1,topic2,...>" (with explicit name)
// An account's topics may be "*" (every topic); in a publisher's list "*" lets the publisher create topics.
// A line with an unsupported number of fields is skipped and counted. A line that starts with "#" is a comment.
func parseLines(text string, accounts bool) ([]tokenLine, int) {
	var out []tokenLine
>>>>>>> Stashed changes
	skipped := 0
	for _, line := range strings.Split(text, "\n") {
		parts := strings.Fields(line)
		if len(parts) == 0 {
			continue
		}
<<<<<<< Updated upstream
		if len(parts) < 3 {
			skipped++
			continue
		}
		if _, dup := entries[parts[0]]; dup {
			continue
		}
		ti := &TokenInfo{Publisher: parts[1], Topics: map[string]bool{}}
		for _, t := range strings.Split(parts[2], ",") {
			ti.Topics[t] = true
		}
		entries[parts[0]] = ti
=======

		var secret, identity string
		var topics []string

		// Detect format by field count and content
		// New format: identity (id-...) + stored_secret (label_hash...) + space-separated topics = 3+ fields
		// Current format: stored_secret + comma-separated topics = 2 fields
		// Legacy format: stored_secret + name + comma-separated topics = 3 fields
		if len(parts) >= 3 && strings.HasPrefix(parts[0], "id-") && len(parts[0]) == 19 {
			// New interactive format: identity + stored_secret + space-separated topics
			identity = parts[0]
			secret = parts[1]
			topics = parts[2:]
		} else {
			// Current or legacy format: comma-separated topics in last field
			secret = parts[0]
			var topicList string
			switch len(parts) {
			case 2:
				topicList = parts[1]
				identity = identityOf(secret)
			case 3:
				identity, topicList = parts[1], parts[2]
			default:
				skipped++
				continue
			}
			if accounts {
				if topicList != "*" {
					topics = strings.Split(topicList, ",")
				} else {
					topics = nil // nil means every topic
				}
			} else {
				topics = strings.Split(topicList, ",")
			}
		}

		info := TokenInfo{Identity: identity}
		if accounts {
			if len(topics) > 0 && topics[0] != "*" {
				info.Topics = map[string]bool{}
				for _, t := range topics {
					info.Topics[t] = true
				}
			} else if len(topics) == 1 && topics[0] == "*" {
				info.Topics = nil // every topic
			} else {
				info.Topics = map[string]bool{} // empty topic list
			}
		} else {
			info.Topics = map[string]bool{}
			for _, t := range topics {
				if t == "*" {
					info.Create = true
				} else if t != "" {
					info.Topics[t] = true
				}
			}
		}
		out = append(out, tokenLine{secret: secret, info: info})
>>>>>>> Stashed changes
	}
	return entries, skipped
}

// parseTokens reads the tokens file. The first line whose secret matches a token wins.
func parseTokens(text string) ([]tokenLine, int) {
	return parseLines(text, false)
}
