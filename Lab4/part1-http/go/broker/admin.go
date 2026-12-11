package main

// Administration from the server's own command line: an extension beyond the assignment.
//
//	broker admin [-tokens FILE] [-subscribers FILE] [-data DIR] <group> <command> [arguments]
//
// The commands only edit the same files the broker reads (the tokens file, the subscribers
// file, the positions in the data folder), so they work while the broker runs: the broker
// reads the files again at every publish and every subscribe. There is no network
// interface for administration, so nothing is added to the API of the lab.

import (
	"crypto/rand"
	"encoding/hex"
	"flag"
	"fmt"
	"os"
	"regexp"
	"sort"
	"strconv"
	"strings"
	"text/tabwriter"
)

const adminUsage = `Administration (edits the files the broker reads; works while the broker runs)

  broker admin [-tokens FILE] [-subscribers FILE] [-data DIR] <group> <command> [arguments]

  publishers list [--full]
  publishers add <topic1,topic2|*> [token]        a random token is made when none is given;
                                                  "*" lets the publisher create new topics
  publishers remove <id>                          <id> as list shows it
  publishers grant <id> <topics>                  allow more topics
  publishers revoke <id> <topics>                 allow fewer topics
  publishers rotate <id>                          a new token; the old one stops working
  publishers hash                                 store every plain-text token as a hash, drop names

  Tokens are stored as salted PBKDF2-SHA256 hashes. The token is printed once, when it is made.
  The lines hold no name: the broker knows a holder by an id derived from its stored secret
  (id-...). rotate and hash give it a new id; the topics it owns and its positions move with it.

  subscribers list [--full]                       accounts, topics and stored positions
  subscribers add [<topic1,topic2>|*] [token]     an account (no name); its position is kept by the broker
  subscribers remove <id>                         also forgets its positions
  subscribers grant|revoke|rotate <id> ...        as for publishers
  subscribers rewind <id> <topic> <message-id>    the next subscribe sends the messages after that id
  subscribers reset <id> [topic]                  forget the position: the next subscribe starts from now
  subscribers hash                                store every plain-text secret as a hash, drop names

  topics                                          the topics on disk: messages, newest id and owner

Defaults: -tokens tokens.txt, -subscribers subscribers.txt, -data broker-data`

var (
	reName  = regexp.MustCompile(`^[A-Za-z0-9_-]{1,32}$`)
	reToken = regexp.MustCompile(`^(?:[A-Za-z0-9-]{1,32}_)?[A-Za-z0-9._~+/=-]{8,128}$`)
)

// adminMain runs one administration command and returns the exit code.
func adminMain(args []string) int {
	fs := flag.NewFlagSet("admin", flag.ContinueOnError)
	tokensFile := fs.String("tokens", "tokens.txt", "tokens file (publishers)")
	subsFile := fs.String("subscribers", "subscribers.txt", "subscribers file (accounts)")
	dataDir := fs.String("data", "broker-data", "data folder")
	if err := fs.Parse(args); err != nil {
		return 2
	}
	rest := fs.Args()
	if len(rest) == 0 {
		fmt.Println(adminUsage)
		return 2
	}
	fail := func(err error) int {
		fmt.Println("error:", err)
		return 1
	}
	switch rest[0] {
	case "topics":
		stats := scanTopics(*dataDir)
		names := make([]string, 0, len(stats))
		for n := range stats {
			names = append(names, n)
		}
		sort.Strings(names)
		tw := tabwriter.NewWriter(os.Stdout, 0, 4, 2, ' ', 0)
		fmt.Fprintln(tw, "TOPIC\tMESSAGES\tNEWEST ID\tOWNER")
		for _, n := range names {
			owner := stats[n].Owner
			if owner == "" {
				owner = "-"
			}
			fmt.Fprintf(tw, "%s\t%d\t%d\t%s\n", n, stats[n].Messages, stats[n].Newest, owner)
		}
		tw.Flush()
		return 0
	case "publishers", "subscribers":
		if len(rest) < 2 {
			fmt.Println(adminUsage)
			return 2
		}
		isSub := rest[0] == "subscribers"
		path := *tokensFile
		if isSub {
			path = *subsFile
		}
		lf, err := openLines(path)
		if err != nil {
			return fail(err)
		}
		pos := newPosStore(*dataDir)
		cmd, a := rest[1], rest[2:]
		switch cmd {
		case "list":
			full := len(a) > 0 && a[0] == "--full"
			return adminList(lf, isSub, full, pos, *dataDir)
		case "add":
			err = adminAdd(lf, isSub, a)
		case "remove":
			err = adminRemove(lf, isSub, pos, a)
		case "grant", "revoke":
			err = adminTopics(lf, isSub, cmd, a)
		case "rotate":
			err = adminRotate(lf, isSub, pos, *dataDir, a)
		case "hash":
			err = adminHash(lf, isSub, pos, *dataDir)
		case "rewind":
			err = adminRewind(lf, isSub, pos, *dataDir, a)
		case "reset":
			err = adminReset(lf, isSub, pos, *dataDir, a)
		default:
			fmt.Println(adminUsage)
			return 2
		}
		if err != nil {
			return fail(err)
		}
		return 0
	}
	fmt.Println(adminUsage)
	return 2
}

// A file with one entry per line. The lines that are not entries (comments, blank lines)
// are kept as they are when the file is written again.
type lineFile struct {
	path  string
	lines []string
	crlf  bool
}

func openLines(path string) (*lineFile, error) {
	lf := &lineFile{path: path}
	data, err := os.ReadFile(path)
	if os.IsNotExist(err) {
		return lf, nil
	}
	if err != nil {
		return nil, err
	}
	text := decodeTokens(data) // the same decoding as the broker: UTF-8 or UTF-16, with or without a mark
	lf.crlf = strings.Contains(text, "\r\n")
	text = strings.ReplaceAll(text, "\r\n", "\n")
	text = strings.TrimSuffix(text, "\n")
	if text != "" {
		lf.lines = strings.Split(text, "\n")
	}
	return lf, nil
}

// save writes the file through a temporary file. It is always UTF-8 without a mark.
func (lf *lineFile) save() error {
	eol := "\n"
	if lf.crlf {
		eol = "\r\n"
	}
	text := ""
	if len(lf.lines) > 0 {
		text = strings.Join(lf.lines, eol) + eol
	}
	tmp := lf.path + ".tmp"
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
	return os.Rename(tmp, lf.path)
}

// entry is one line of the tokens or the subscribers file.
type entry struct {
	line     int
	token    string   // the stored secret: a hash, or a plain-text token from an older file
	identity string   // how the broker knows the holder (see identityOf); the name of an older line
	legacy   bool     // the line still has a name (the older format)
	topics   []string // nil: every topic (accounts only)
}

func (e entry) topicText() string {
	if e.topics == nil {
		return "*"
	}
	if len(e.topics) == 0 {
		return ""
	}
	return strings.Join(e.topics, ",")
}

// lineText writes the entry back in the new interactive format: identity + stored_secret + space-separated topics.
// A line of the older format keeps its name, so its identity does not change when only its topics do;
// "hash" and "rotate" write the current format.
func (e entry) lineText() string {
	if e.legacy {
		return e.token + " " + e.identity + " " + e.topicText()
	}
	// New format: identity stored_secret topic1 topic2 ...
	topicText := e.topicText()
	if topicText == "" {
		return e.identity + " " + e.token
	}
	return e.identity + " " + e.token + " " + strings.ReplaceAll(topicText, ",", " ")
}

// entries returns the lines that are entries: not comments, not blank.
// Supports both new interactive format (identity + stored_secret + space-separated topics)
// and current/legacy formats (stored_secret + comma-separated topics, optionally with name).
func (lf *lineFile) entries(isSub bool) []entry {
	var out []entry
	for i, line := range lf.lines {
		p := strings.Fields(line)
		if len(p) == 0 || strings.HasPrefix(p[0], "#") {
			continue
		}

		var e entry
		e.line = i

		// Detect new format: identity (id-...) + stored_secret + space-separated topics
		if len(p) >= 3 && strings.HasPrefix(p[0], "id-") && len(p[0]) == 19 {
			e.identity = p[0]
			e.token = p[1]
			e.legacy = false
			if len(p) > 2 {
				e.topics = p[2:]
			} else {
				e.topics = []string{}
			}
		} else {
			// Current or legacy format
			e.token = p[0]
			var topicField string
			switch len(p) {
			case 2:
				topicField = p[1]
				e.identity = identityOf(e.token)
			case 3:
				e.legacy, e.identity, topicField = true, p[1], p[2]
			default:
				continue
			}
			if !isSub || topicField != "*" {
				e.topics = strings.Split(topicField, ",")
			} else {
				e.topics = nil
			}
		}
		out = append(out, e)
	}
	return out
}

// find returns the entries with the given identity.
func (lf *lineFile) find(isSub bool, identity string) []entry {
	var out []entry
	for _, e := range lf.entries(isSub) {
		if e.identity == identity {
			out = append(out, e)
		}
	}
	return out
}

// newToken makes a random token with the given label: "<label>_" and 32 hex digits.
func newToken(label string) string {
	b := make([]byte, 16)
	if _, err := rand.Read(b); err != nil {
		panic(err)
	}
	return label + "_" + hex.EncodeToString(b)
}

// defaultLabel is the label of a new token: the first topic it is for, or "any" (a publisher) or
// "all" (an account) when the list starts with "*". Any other character becomes "-".
func defaultLabel(topicArg string, isSub bool) string {
	first := strings.TrimSpace(strings.Split(topicArg, ",")[0])
	if first == "" || first == "*" {
		if isSub {
			return "all"
		}
		return "any"
	}
	var b strings.Builder
	for i := 0; i < len(first) && b.Len() < 32; i++ {
		c := first[i]
		if c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z' || c >= '0' && c <= '9' || c == '-' {
			b.WriteByte(c)
		} else {
			b.WriteByte('-')
		}
	}
	return b.String()
}

// shownToken is what the list shows of a stored secret: a hash is shown as "hashed"; a
// plain-text token from an older file is shown masked, with a note.
func shownToken(stored string, full bool) string {
	if isHashed(stored) {
		if label, _ := splitStored(stored); label != "" {
			return label + "_hashed"
		}
		return "hashed"
	}
	if full || len(stored) <= 8 {
		return stored + " (plain text)"
	}
	return stored[:8] + "... (plain text)"
}

// parseTopicList checks "grades,news" and returns the topics without duplicates. For an
// account (isSub) a lone "*" means every topic (nil). For a publisher "*" may be one of the
// items: it lets the publisher create topics.
func parseTopicList(s string, isSub bool) ([]string, error) {
	if s == "*" && isSub {
		return nil, nil
	}
	var out []string
	seen := map[string]bool{}
	for _, t := range strings.Split(s, ",") {
		t = strings.TrimSpace(t)
		if t == "*" && !isSub {
			if !seen[t] {
				seen[t] = true
				out = append(out, t)
			}
			continue
		}
		if !validTopic.MatchString(t) {
			return nil, fmt.Errorf("%q is not a topic name (letters, digits, '-' and '_', 1 to 64 characters)", t)
		}
		if !seen[t] {
			seen[t] = true
			out = append(out, t)
		}
	}
	if len(out) == 0 {
		return nil, fmt.Errorf("no topics given")
	}
	return out, nil
}

func groupName(isSub bool) string {
	if isSub {
		return "subscribers"
	}
	return "publishers"
}

func adminList(lf *lineFile, isSub, full bool, pos *posStore, dataDir string) int {
	entries := lf.entries(isSub)
	stats := scanTopics(dataDir)
	tw := tabwriter.NewWriter(os.Stdout, 0, 4, 2, ' ', 0)
	legacy := 0
	if isSub {
		fmt.Fprintln(tw, "ACCOUNT\tTOPICS\tTOKEN\tPOSITIONS")
	} else {
		fmt.Fprintln(tw, "PUBLISHER\tTOPICS\tTOKEN")
	}
	for _, e := range entries {
		if e.legacy {
			legacy++
		}
		if !isSub {
			fmt.Fprintf(tw, "%s\t%s\t%s\n", e.identity, e.topicText(), shownToken(e.token, full))
			continue
		}
		m, err := pos.load(e.identity)
		text := "-"
		if err != nil {
			text = "unreadable"
		} else if len(m) > 0 {
			var names []string
			for t := range m {
				names = append(names, t)
			}
			sort.Strings(names)
			var parts []string
			for _, t := range names {
				s := fmt.Sprintf("%s:%d", t, m[t])
				if newest := stats[t].Newest; newest > m[t] {
					s += fmt.Sprintf(" (%d behind)", newest-m[t])
				}
				parts = append(parts, s)
			}
			text = strings.Join(parts, "  ")
		}
		fmt.Fprintf(tw, "%s\t%s\t%s\t%s\n", e.identity, e.topicText(), shownToken(e.token, full), text)
	}
	tw.Flush()
	if len(entries) == 0 {
		fmt.Println("(none)")
	}
	if legacy > 0 {
		fmt.Printf("%d line(s) still hold a name (the older format). \"broker admin %s hash\" moves them to the current format.\n", legacy, groupName(isSub))
	}
	return 0
}

func adminAdd(lf *lineFile, isSub bool, a []string) error {
	kind := "publisher"
	usage := "usage: publishers add <topic1,topic2|*> [token]"
	if isSub {
		kind = "account"
		usage = "usage: subscribers add [<topic1,topic2>|*] [token]"
		if len(a) > 2 {
			return fmt.Errorf("%s", usage)
		}
	} else if len(a) != 1 && len(a) != 2 {
		return fmt.Errorf("%s", usage)
	}
	topicArg := "*"
	if len(a) >= 1 {
		topicArg = a[0]
	}
	topics, err := parseTopicList(topicArg, isSub)
	if err != nil {
		return err
	}
	token := ""
	if len(a) == 2 {
		token = a[1]
		if !reToken.MatchString(token) {
			return fmt.Errorf("the token is <label>_<secret> or <secret>: the label is 1 to 32 letters, digits or -; the secret is 8 to 128 characters of letters, digits and . ~ + / = -")
		}
	}
	if token == "" {
		token = newToken(defaultLabel(topicArg, isSub))
	}
	for _, e := range lf.entries(isSub) {
		if secretMatches(e.token, token) {
			return fmt.Errorf("that token is already used by %s", e.identity)
		}
	}
	stored, err := storeToken(token)
	if err != nil {
		return err
	}
	identity := identityOf(stored)
	e := entry{token: stored, identity: identity, topics: topics}
	lf.lines = append(lf.lines, e.lineText())
	if err := lf.save(); err != nil {
		return err
	}
	fmt.Printf("Added %s %s, topics %s\nToken: %s\n(the token is stored as a hash; it is shown only now)\n", kind, identity, e.topicText(), token)
	return nil
}

// adminHash stores every plain-text secret as a hash and drops the names of lines in the older
// format. The token does not change, so clients keep working. The identity of a line follows its
// secret, so what the broker keeps under the old identity (topics owned, positions) moves to the
// new one.
func adminHash(lf *lineFile, isSub bool, pos *posStore, dataDir string) error {
	type move struct{ from, to string }
	var moves []move
	converted, renamed := 0, 0
	for _, e := range lf.entries(isSub) {
		if isHashed(e.token) && !e.legacy {
			continue
		}
		from, stored := e.identity, e.token
		if !isHashed(stored) {
			s, err := storeToken(stored)
			if err != nil {
				return err
			}
			stored = s
			converted++
		}
		if e.legacy {
			renamed++
		}
		e.token, e.identity, e.legacy = stored, identityOf(stored), false
		lf.lines[e.line] = e.lineText()
		if to := identityOf(stored); to != from {
			moves = append(moves, move{from, to})
		}
	}
	if converted == 0 && renamed == 0 {
		fmt.Println("nothing to convert")
		return nil
	}
	if err := lf.save(); err != nil {
		return err
	}
	for _, m := range moves {
		if err := carryIdentity(dataDir, m.from, m.to, pos, isSub); err != nil {
			return err
		}
	}
	kind := "publisher token(s)"
	if isSub {
		kind = "subscriber secret(s)"
	}
	fmt.Printf("%d %s stored as hashes; %d name(s) removed from the lines\n", converted, kind, renamed)
	for _, m := range moves {
		fmt.Printf("  %s is now %s\n", m.from, m.to)
	}
	return nil
}

func adminRemove(lf *lineFile, isSub bool, pos *posStore, a []string) error {
	if len(a) != 1 {
		return fmt.Errorf("usage: remove <id>")
	}
	found := lf.find(isSub, a[0])
	if len(found) == 0 {
		return fmt.Errorf("no such id: %q (see list)", a[0])
	}
	drop := map[int]bool{}
	for _, e := range found {
		drop[e.line] = true
	}
	var kept []string
	for i, l := range lf.lines {
		if !drop[i] {
			kept = append(kept, l)
		}
	}
	lf.lines = kept
	if err := lf.save(); err != nil {
		return err
	}
	if isSub {
		if err := pos.forget(a[0], ""); err != nil {
			return err
		}
	}
	fmt.Printf("Removed %s (%d line(s))\n", a[0], len(found))
	return nil
}

func adminTopics(lf *lineFile, isSub bool, cmd string, a []string) error {
	if len(a) != 2 {
		return fmt.Errorf("usage: %s <id> <topics>", cmd)
	}
	found := lf.find(isSub, a[0])
	if len(found) == 0 {
		return fmt.Errorf("no such id: %q (see list)", a[0])
	}
	topics, err := parseTopicList(a[1], isSub)
	if err != nil {
		return err
	}
	summary := ""
	for _, e := range found {
		var now []string
		if cmd == "grant" {
			if topics != nil && e.topics != nil { // an explicit list added to an explicit list
				now = append([]string{}, e.topics...)
				for _, t := range topics {
					if !contains(now, t) {
						now = append(now, t)
					}
				}
			} // otherwise the result is every topic (nil)
		} else {
			if e.topics == nil || topics == nil {
				return fmt.Errorf("%s has every topic (*): grant an explicit list first, or remove it", e.identity)
			}
			for _, t := range e.topics {
				if !contains(topics, t) {
					now = append(now, t)
				}
			}
			if len(now) == 0 {
				return fmt.Errorf("that would leave %s without topics: use remove", e.identity)
			}
		}
		e.topics = now
		lf.lines[e.line] = e.lineText()
		summary = e.topicText()
	}
	if err := lf.save(); err != nil {
		return err
	}
	fmt.Printf("%s now has topics %s\n", a[0], summary)
	return nil
}

func contains(list []string, s string) bool {
	for _, x := range list {
		if x == s {
			return true
		}
	}
	return false
}

// adminRotate gives the entry a new token. The new secret gives the line a new identity, so the
// topics it owns and the positions of an account move to the new identity.
func adminRotate(lf *lineFile, isSub bool, pos *posStore, dataDir string, a []string) error {
	if len(a) != 1 {
		return fmt.Errorf("usage: rotate <id>")
	}
	found := lf.find(isSub, a[0])
	if len(found) == 0 {
		return fmt.Errorf("no such id: %q (see list)", a[0])
	}
	e := found[0]
	label, _ := splitStored(e.token) // a new token keeps the label of the old one
	if label == "" {
		label = defaultLabel(e.topicText(), isSub)
	}
	token := newToken(label)
	stored, err := storeToken(token)
	if err != nil {
		return err
	}
	from := e.identity
	to := identityOf(stored)
	e.token, e.identity, e.legacy = stored, to, false
	lf.lines[e.line] = e.lineText()
	if err := lf.save(); err != nil {
		return err
	}
	if err := carryIdentity(dataDir, from, to, pos, isSub); err != nil {
		return err
	}
	fmt.Printf("New token. The identity is now %s (topics and positions moved with it)\nToken: %s\n(the token is stored as a hash; the old token no longer works)\n", to, token)
	return nil
}

func adminRewind(lf *lineFile, isSub bool, pos *posStore, dataDir string, a []string) error {
	if !isSub || len(a) != 3 {
		return fmt.Errorf("usage: subscribers rewind <id> <topic> <message-id>")
	}
	if len(lf.find(isSub, a[0])) == 0 {
		return fmt.Errorf("no such account: %q (see list)", a[0])
	}
	id, err := strconv.ParseInt(a[2], 10, 64)
	if err != nil || id < 0 {
		return fmt.Errorf("the message id must be a number, 0 or more")
	}
	if !validTopic.MatchString(a[1]) {
		return fmt.Errorf("%q is not a topic name", a[1])
	}
	if newest := scanTopics(dataDir)[a[1]].Newest; id > newest {
		return fmt.Errorf("topic %s only has ids up to %d", a[1], newest)
	}
	if err := pos.set(a[0], a[1], id, false); err != nil {
		return err
	}
	fmt.Printf("%s will receive the messages of %s after id %d at its next subscribe\n", a[0], a[1], id)
	return nil
}

func adminReset(lf *lineFile, isSub bool, pos *posStore, dataDir string, a []string) error {
	if !isSub || len(a) < 1 || len(a) > 2 {
		return fmt.Errorf("usage: subscribers reset <id> [topic]")
	}
	if len(lf.find(isSub, a[0])) == 0 {
		return fmt.Errorf("no such account: %q (see list)", a[0])
	}
	if len(a) == 1 {
		// every position is forgotten: the next login starts every topic from its newest message
		if err := pos.forget(a[0], ""); err != nil {
			return err
		}
		fmt.Printf("%s: positions forgotten; the next login starts every topic from its newest message\n", a[0])
		return nil
	}
	// one topic: its position moves to the newest message now
	if !validTopic.MatchString(a[1]) {
		return fmt.Errorf("%q is not a topic name", a[1])
	}
	newest := scanTopics(dataDir)[a[1]].Newest
	if err := pos.set(a[0], a[1], newest, false); err != nil {
		return err
	}
	fmt.Printf("%s: %s starts after id %d at the next subscribe (the newest message now)\n", a[0], a[1], newest)
	return nil
}
