package main

// Publisher tokens (the tokens file) and the secrets of the subscriber accounts (the
// subscribers file). This file is the same in both Go brokers (part1-http and part2-grpc).
//
// One entry per line:
//
//	<secret> <publisher> <topic1,topic2>
//
// The secret is stored as a salted PBKDF2-HMAC-SHA256 hash, never as the token itself:
//
//	pbkdf2-sha256$600000$<salt, base64>$<key, base64>
//
// The admin commands write hashes and print the token once. An older file that still has
// the token in plain text keeps working; "broker admin publishers hash" converts it.
// In a publisher's topic list "*" means: may create topics that do not exist yet (see
// ownership.go). A subscriber account's list may be "*" for every topic.

import (
	"bytes"
	"crypto/pbkdf2"
	"crypto/rand"
	"crypto/sha256"
	"crypto/subtle"
	"encoding/base64"
	"encoding/binary"
	"fmt"
	"log"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"sync"
	"unicode/utf16"
)

// TokenInfo is what a line of the tokens or the subscribers file says about one token.
type TokenInfo struct {
	Publisher string
	// Topics are the topics the token may use by name. For subscriber accounts nil means
	// every topic.
	Topics map[string]bool
	// Create is set when a publisher's line lists "*": the publisher may create topics.
	Create bool
}

// tokenLine is one entry of a file: the stored secret and what it grants.
type tokenLine struct {
	secret string
	info   TokenInfo
}

const (
	kdfPrefix     = "pbkdf2-sha256$"
	kdfIterations = 600000 // the OWASP 2023 figure for PBKDF2-HMAC-SHA256
	kdfSaltBytes  = 16
	kdfKeyBytes   = 32
)

// isHashed reports whether a stored secret is a hash (as opposed to a plain-text token).
func isHashed(secret string) bool { return strings.HasPrefix(secret, kdfPrefix) }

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
	if !isHashed(stored) {
		return subtle.ConstantTimeCompare([]byte(stored), []byte(presented)) == 1
	}
	parts := strings.Split(stored, "$")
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
	if err != nil {
		state := "unreadable: " + err.Error()
		cache.mu.Lock()
		if state != cache.state {
			cache.state = state
			cache.verified = nil
			if os.IsNotExist(err) && f.accounts {
				log.Printf("%s %s does not exist: subscriber accounts are off until it is created", label, abs)
			} else {
				log.Printf("%s cannot be read: %s (%v). Publishes are refused until it can be read.", label, abs, err)
			}
		}
		cache.mu.Unlock()
		return nil, false
	}
	state := fmt.Sprintf("loaded: %x", sha256.Sum256(data))
	lines, skipped := parse(decodeTokens(data))
	plain := 0
	for _, l := range lines {
		if !isHashed(l.secret) {
			plain++
		}
	}
	cache.mu.Lock()
	if state != cache.state {
		cache.state = state
		cache.verified = map[[32]byte]TokenInfo{}
		log.Printf("%s loaded: %s (%d entries, %d in plain text, %d lines skipped)", label, abs, len(lines), plain, skipped)
		if plain > 0 {
			cmd := "publishers"
			if f.accounts {
				cmd = "subscribers"
			}
			log.Printf("WARN %d plain-text token(s) in %s: run \"broker admin %s hash\" to store them hashed", plain, abs, cmd)
		}
	}
	key := sha256.Sum256([]byte(token))
	if info, ok := cache.verified[key]; ok {
		cache.mu.Unlock()
		return &info, true
	}
	cache.mu.Unlock()

	for _, l := range lines {
		if !secretMatches(l.secret, token) {
			continue
		}
		info := l.info
		cache.mu.Lock()
		if cache.state == state {
			cache.verified[key] = info
		}
		cache.mu.Unlock()
		return &info, true
	}
	return nil, true
}

// lookupToken finds a publisher's token in the tokens file.
func (b *Broker) lookupToken(tok string) (*TokenInfo, bool) {
	return lookupFile(credFile{path: b.tokensFile}, &b.tokens, tok)
}

// decodeTokens returns the text of a tokens or subscribers file. Notepad and VS Code write
// UTF-8, with or without a byte order mark. Windows PowerShell 5 (">" redirection) writes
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

// parseTokens reads the tokens file. A line with fewer than three fields is skipped and
// counted; a line that starts with "#" is a comment. The first line whose secret matches a
// token wins.
func parseTokens(text string) ([]tokenLine, int) {
	var out []tokenLine
	skipped := 0
	for _, line := range strings.Split(text, "\n") {
		parts := strings.Fields(line)
		if len(parts) == 0 || strings.HasPrefix(parts[0], "#") {
			continue
		}
		if len(parts) < 3 {
			skipped++
			continue
		}
		info := TokenInfo{Publisher: parts[1], Topics: map[string]bool{}}
		for _, t := range strings.Split(parts[2], ",") {
			if t == "*" {
				info.Create = true
			} else if t != "" {
				info.Topics[t] = true
			}
		}
		out = append(out, tokenLine{secret: parts[0], info: info})
	}
	return out, skipped
}
