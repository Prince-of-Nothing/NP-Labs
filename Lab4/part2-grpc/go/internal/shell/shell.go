// Package shell is what the interactive publisher and subscriber have in common: reading a line
// (with the prompt only on a real console), reading a password without showing it, splitting a
// command such as /publish grades "Lab 3 grades are online", and the options -user, -password,
// -topic and -name. It uses only the standard library. The same file is in both Go modules of Lab 4.
package shell

import (
	"bufio"
	"fmt"
	"os"
	"regexp"
	"strings"
)

// NameRe is what a user name may look like (as the broker's admin command requires).
var NameRe = regexp.MustCompile(`^[A-Za-z0-9_-]{1,32}$`)

// TopicRe is what a topic name may look like.
var TopicRe = regexp.MustCompile(`^[A-Za-z0-9_-]{1,64}$`)

// Terminal reports whether the standard input is a console. Prompts are shown, and a password is
// hidden, only then; a program that is fed from a file or a pipe stays quiet and readable.
func Terminal() bool {
	fi, err := os.Stdin.Stat()
	return err == nil && fi.Mode()&os.ModeCharDevice != 0
}

// Input reads lines from the standard input.
type Input struct {
	r   *bufio.Reader
	tty bool
}

// NewInput makes the reader of the standard input.
func NewInput() *Input {
	return &Input{r: bufio.NewReaderSize(os.Stdin, 64*1024), tty: Terminal()}
}

// TTY tells whether the input is a console.
func (in *Input) TTY() bool { return in.tty }

// Line shows the prompt (on a console only) and reads one line without its line ending.
// It returns false at the end of the input.
func (in *Input) Line(prompt string) (string, bool) {
	if in.tty && prompt != "" {
		fmt.Print(prompt)
	}
	return in.read()
}

// Secret is Line for a password: on a console what is typed is not shown.
func (in *Input) Secret(prompt string) (string, bool) {
	if !in.tty {
		return in.read()
	}
	fmt.Print(prompt)
	restore := hideEcho()
	line, ok := in.read()
	restore()
	fmt.Println()
	return line, ok
}

func (in *Input) read() (string, bool) {
	line, err := in.r.ReadString('\n')
	if err != nil && line == "" {
		return "", false
	}
	return strings.TrimRight(line, "\r\n"), true
}

// Command splits "/publish grades hello" into the name "publish" and the rest "grades hello".
// A line that does not start with "/" is not a command.
func Command(line string) (name, rest string, ok bool) {
	line = strings.TrimSpace(line)
	if !strings.HasPrefix(line, "/") || len(line) == 1 {
		return "", "", false
	}
	line = line[1:]
	i := strings.IndexAny(line, " \t")
	if i < 0 {
		return strings.ToLower(line), "", true
	}
	return strings.ToLower(line[:i]), strings.TrimSpace(line[i+1:]), true
}

// Next takes the first word off the text and returns it with the text that follows. A word in
// "double" or 'single' quotes may hold spaces.
func Next(s string) (word, rest string) {
	s = strings.TrimLeft(s, " \t")
	if s == "" {
		return "", ""
	}
	if q := s[0]; q == '"' || q == '\'' {
		if end := strings.IndexByte(s[1:], q); end >= 0 {
			return s[1 : end+1], strings.TrimLeft(s[end+2:], " \t")
		}
	}
	i := strings.IndexAny(s, " \t")
	if i < 0 {
		return s, ""
	}
	return s[:i], strings.TrimLeft(s[i+1:], " \t")
}

// Words splits a text into words, as Next does.
func Words(s string) []string {
	var out []string
	for {
		var w string
		w, s = Next(s)
		if w == "" && s == "" {
			return out
		}
		out = append(out, w)
	}
}

// Message returns the text of a message: what is left of the line, with one pair of quotes around
// it removed, so both  /publish grades "Lab 3 grades"  and  /publish grades Lab 3 grades  work.
func Message(s string) string {
	s = strings.TrimSpace(s)
	if len(s) >= 2 && (s[0] == '"' || s[0] == '\'') && s[len(s)-1] == s[0] {
		return s[1 : len(s)-1]
	}
	return s
}

// Options are the named options of the command line.
type Options struct {
	User, Password, Topic, Name string
}

// SplitArgs separates the options (-user, -password, -topic, -name; also --user and -user=ana)
// from the other arguments, which are returned in order. The environment variables LAB4_USER and
// LAB4_PASSWORD fill in the user and the password when the options are absent, so that a password
// need not appear on the command line. An argument such as "-" is not an option.
func SplitArgs(args []string) (Options, []string, error) {
	var o Options
	var pos []string
	for i := 0; i < len(args); i++ {
		a := args[i]
		key, val, hasVal := strings.Cut(strings.TrimPrefix(strings.TrimPrefix(a, "-"), "-"), "=")
		var dst *string
		if strings.HasPrefix(a, "-") {
			switch key {
			case "user", "u":
				dst = &o.User
			case "password", "pass", "p":
				dst = &o.Password
			case "topic", "t":
				dst = &o.Topic
			case "name", "n":
				dst = &o.Name
			}
		}
		if dst == nil {
			pos = append(pos, a)
			continue
		}
		if !hasVal {
			if i+1 >= len(args) {
				return o, nil, fmt.Errorf("the option %s needs a value", a)
			}
			i++
			val = args[i]
		}
		*dst = val
	}
	if o.User == "" {
		o.User = os.Getenv("LAB4_USER")
	}
	if o.Password == "" {
		o.Password = os.Getenv("LAB4_PASSWORD")
	}
	return o, pos, nil
}
