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
  publishers add <name> <topic1,topic2|*> [token] a random token is made when none is given;
                                                  "*" lets the publisher create new topics
  publishers remove <name>
  publishers grant <name> <topics>                allow more topics
  publishers revoke <name> <topics>               allow fewer topics
  publishers rotate <name>                        a new token; the old one stops working
  publishers hash                                 store every plain-text token as a hash

  Tokens are stored as salted PBKDF2-SHA256 hashes. The token is printed once, when it is made.

  subscribers list [--full]                       accounts, topics and stored positions
  subscribers add <name> [<topics>|*] [token]     an account: its position is kept by the broker
  subscribers remove <name>                       also forgets its positions
  subscribers grant|revoke|rotate <name> ...      as for publishers
  subscribers rewind <name> <topic> <id>          the next subscribe sends the messages after <id>
  subscribers reset <name> [topic]                forget the position: the next subscribe starts from now
  subscribers hash                                store every plain-text secret as a hash

  topics                                          the topics on disk: messages, newest id and owner

Defaults: -tokens tokens.txt, -subscribers subscribers.txt, -data broker-data`

var (
	reName  = regexp.MustCompile(`^[A-Za-z0-9_-]{1,32}$`)
	reToken = regexp.MustCompile(`^[A-Za-z0-9._~+/=-]{8,128}$`)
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
		path, minFields, prefix := *tokensFile, 3, "tok-"
		if isSub {
			path, minFields, prefix = *subsFile, 2, "sub-"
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
			return adminList(lf, minFields, isSub, full, pos, *dataDir)
		case "add":
			err = adminAdd(lf, minFields, isSub, prefix, a)
		case "remove":
			err = adminRemove(lf, minFields, isSub, pos, a)
		case "grant", "revoke":
			err = adminTopics(lf, minFields, isSub, cmd, a)
		case "rotate":
			err = adminRotate(lf, minFields, prefix, a)
		case "hash":
			err = adminHash(lf, minFields, isSub)
		case "rewind":
			err = adminRewind(lf, minFields, isSub, pos, *dataDir, a)
		case "reset":
			err = adminReset(lf, minFields, isSub, pos, *dataDir, a)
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

type entry struct {
	line   int
	token  string
	name   string
	topics []string // nil: every topic (subscribers only)
}

func (e entry) topicText() string {
	if e.topics == nil {
		return "*"
	}
	return strings.Join(e.topics, ",")
}

func (e entry) lineText() string { return e.token + " " + e.name + " " + e.topicText() }

func (lf *lineFile) entries(minFields int) []entry {
	var out []entry
	for i, line := range lf.lines {
		p := strings.Fields(line)
		if len(p) < minFields || strings.HasPrefix(p[0], "#") {
			continue
		}
		e := entry{line: i, token: p[0], name: p[1]}
		if len(p) >= 3 && (minFields == 3 || p[2] != "*") {
			e.topics = strings.Split(p[2], ",") // a publisher's "*" is kept: it may create topics
		} else if minFields == 3 {
			e.topics = []string{}
		}
		out = append(out, e)
	}
	return out
}

func (lf *lineFile) find(minFields int, name string) []entry {
	var out []entry
	for _, e := range lf.entries(minFields) {
		if e.name == name {
			out = append(out, e)
		}
	}
	return out
}

func newToken(prefix string) string {
	b := make([]byte, 16)
	if _, err := rand.Read(b); err != nil {
		panic(err)
	}
	return prefix + hex.EncodeToString(b)
}

// shownToken is what the list shows of a stored secret: a hash is shown as "hashed"; a
// plain-text token from an older file is shown masked, with a note.
func shownToken(stored string, full bool) string {
	if isHashed(stored) {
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

func adminList(lf *lineFile, minFields int, isSub, full bool, pos *posStore, dataDir string) int {
	entries := lf.entries(minFields)
	stats := scanTopics(dataDir)
	tw := tabwriter.NewWriter(os.Stdout, 0, 4, 2, ' ', 0)
	if isSub {
		fmt.Fprintln(tw, "ACCOUNT\tTOPICS\tTOKEN\tPOSITIONS")
	} else {
		fmt.Fprintln(tw, "PUBLISHER\tTOPICS\tTOKEN")
	}
	for _, e := range entries {
		if !isSub {
			fmt.Fprintf(tw, "%s\t%s\t%s\n", e.name, e.topicText(), shownToken(e.token, full))
			continue
		}
		m, err := pos.load(e.name)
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
		fmt.Fprintf(tw, "%s\t%s\t%s\t%s\n", e.name, e.topicText(), shownToken(e.token, full), text)
	}
	tw.Flush()
	if len(entries) == 0 {
		fmt.Println("(none)")
	}
	return 0
}

func adminAdd(lf *lineFile, minFields int, isSub bool, prefix string, a []string) error {
	kind := "publisher"
	if isSub {
		kind = "account"
	}
	if len(a) < 1 || (!isSub && len(a) < 2) || len(a) > 3 {
		if isSub {
			return fmt.Errorf("usage: subscribers add <name> [<topics>|*] [token]")
		}
		return fmt.Errorf("usage: publishers add <name> <topic1,topic2> [token]")
	}
	name := a[0]
	if !reName.MatchString(name) {
		return fmt.Errorf("%q is not a name (letters, digits, '-' and '_', 1 to 32 characters)", name)
	}
	topicArg := "*"
	if len(a) >= 2 {
		topicArg = a[1]
	}
	topics, err := parseTopicList(topicArg, isSub)
	if err != nil {
		return err
	}
	token := ""
	if len(a) == 3 {
		token = a[2]
		if !reToken.MatchString(token) {
			return fmt.Errorf("the token must be 8 to 128 characters: letters, digits and . _ ~ + / = -")
		}
	}
	if token == "" {
		token = newToken(prefix)
	}
	for _, e := range lf.entries(minFields) {
		if e.name == name {
			return fmt.Errorf("%s %q already exists (use grant, revoke or rotate)", kind, name)
		}
		if secretMatches(e.token, token) {
			return fmt.Errorf("that token is already used by %q", e.name)
		}
	}
	stored, err := hashSecret(token)
	if err != nil {
		return err
	}
	e := entry{token: stored, name: name, topics: topics}
	lf.lines = append(lf.lines, e.lineText())
	if err := lf.save(); err != nil {
		return err
	}
	fmt.Printf("Added %s %s, topics %s\nToken: %s\n(the token is stored as a hash; it is shown only now)\n", kind, name, e.topicText(), token)
	return nil
}

// adminHash stores every plain-text secret of the file as a hash. The token does not change,
// so clients keep working.
func adminHash(lf *lineFile, minFields int, isSub bool) error {
	n := 0
	for _, e := range lf.entries(minFields) {
		if isHashed(e.token) {
			continue
		}
		stored, err := hashSecret(e.token)
		if err != nil {
			return err
		}
		e.token = stored
		lf.lines[e.line] = e.lineText()
		n++
	}
	if n > 0 {
		if err := lf.save(); err != nil {
			return err
		}
	}
	kind := "publisher token(s)"
	if isSub {
		kind = "subscriber secret(s)"
	}
	fmt.Printf("%d %s stored as hashes\n", n, kind)
	return nil
}

func adminRemove(lf *lineFile, minFields int, isSub bool, pos *posStore, a []string) error {
	if len(a) != 1 {
		return fmt.Errorf("usage: remove <name>")
	}
	found := lf.find(minFields, a[0])
	if len(found) == 0 {
		return fmt.Errorf("no such name: %q", a[0])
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

func adminTopics(lf *lineFile, minFields int, isSub bool, cmd string, a []string) error {
	if len(a) != 2 {
		return fmt.Errorf("usage: %s <name> <topics>", cmd)
	}
	found := lf.find(minFields, a[0])
	if len(found) == 0 {
		return fmt.Errorf("no such name: %q", a[0])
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
				return fmt.Errorf("%s has every topic (*): grant an explicit list first, or remove it", e.name)
			}
			for _, t := range e.topics {
				if !contains(topics, t) {
					now = append(now, t)
				}
			}
			if len(now) == 0 {
				return fmt.Errorf("that would leave %s without topics: use remove", e.name)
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

func adminRotate(lf *lineFile, minFields int, prefix string, a []string) error {
	if len(a) != 1 {
		return fmt.Errorf("usage: rotate <name>")
	}
	found := lf.find(minFields, a[0])
	if len(found) == 0 {
		return fmt.Errorf("no such name: %q", a[0])
	}
	token := newToken(prefix)
	stored, err := hashSecret(token)
	if err != nil {
		return err
	}
	e := found[0]
	e.token = stored
	lf.lines[e.line] = e.lineText()
	if err := lf.save(); err != nil {
		return err
	}
	fmt.Printf("New token for %s: %s\n(the token is stored as a hash; the old token no longer works)\n", e.name, token)
	return nil
}

func adminRewind(lf *lineFile, minFields int, isSub bool, pos *posStore, dataDir string, a []string) error {
	if !isSub || len(a) != 3 {
		return fmt.Errorf("usage: subscribers rewind <name> <topic> <id>")
	}
	if len(lf.find(minFields, a[0])) == 0 {
		return fmt.Errorf("no such account: %q", a[0])
	}
	id, err := strconv.ParseInt(a[2], 10, 64)
	if err != nil || id < 0 {
		return fmt.Errorf("the id must be a number, 0 or more")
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

func adminReset(lf *lineFile, minFields int, isSub bool, pos *posStore, dataDir string, a []string) error {
	if !isSub || len(a) < 1 || len(a) > 2 {
		return fmt.Errorf("usage: subscribers reset <name> [topic]")
	}
	if len(lf.find(minFields, a[0])) == 0 {
		return fmt.Errorf("no such account: %q", a[0])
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
