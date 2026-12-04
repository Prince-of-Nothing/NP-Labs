package main

import (
	"bytes"
	"crypto/sha256"
	"encoding/binary"
	"fmt"
	"log"
	"os"
	"path/filepath"
	"strings"
	"sync"
	"unicode/utf16"
)

// TokenInfo is one entry of the tokens file: the token's publisher and the topics
// the token may publish to.
type TokenInfo struct {
	Publisher string
	Topics    map[string]bool
}

// tokenCache remembers the last state of the tokens file that was written to the log.
type tokenCache struct {
	mu    sync.Mutex
	state string
}

// lookupToken reads the tokens file on every call, so an edit takes effect at the next
// publish, with no restart. It returns the token's entry (nil when the token is not in
// the file) and whether the file could be read at all. A change of the file, or of
// whether it can be read, is written to the log once.
func (b *Broker) lookupToken(tok string) (*TokenInfo, bool) {
	abs, _ := filepath.Abs(b.tokensFile)
	data, err := os.ReadFile(b.tokensFile)
	b.tokens.mu.Lock()
	defer b.tokens.mu.Unlock()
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

// parseTokens reads one entry per line: <token> <publisher> <topic1,topic2>. Fields are
// separated by any white space, so Windows line endings and tabs are accepted. The first
// line that names a token wins. A line with fewer than three fields is skipped and counted.
func parseTokens(text string) (map[string]*TokenInfo, int) {
	entries := map[string]*TokenInfo{}
	skipped := 0
	for _, line := range strings.Split(text, "\n") {
		parts := strings.Fields(line)
		if len(parts) == 0 {
			continue
		}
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
	}
	return entries, skipped
}
