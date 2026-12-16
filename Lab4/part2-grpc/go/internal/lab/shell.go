// Package lab is the interactive client of the Lab 4 publisher and subscriber: the prompt, the
// commands, the login, and the broker calls behind them. The HTTP and gRPC brokers are reached
// through the Backend interface (http.go or grpc.go). Accounts are an extension beyond the lab.
package lab

import (
	"bufio"
	"errors"
	"fmt"
	"io"
	"strconv"
	"strings"
	"sync"
	"time"
)

// The two roles of the interactive clients.
const (
	Publisher  = "publisher"
	Subscriber = "subscriber"
)

// Session is what a register or a login gives back.
type Session struct {
	Token, Name, Role string
}

// Message is one message as the broker keeps it.
type Message struct {
	ID     int64
	Topic  string
	Sender string
	Body   string
	Time   time.Time
}

// Error is a refusal of the broker. Code is the HTTP status of the refusal (the gRPC codes are mapped
// to the same numbers): 400 invalid, 401 not logged in or wrong name or password, 403 not allowed,
// 404 no such topic or not followed, 409 the name or topic is taken, 500 the broker failed.
type Error struct {
	Code int
	Text string
}

func (e *Error) Error() string { return e.Text }

// Backend is what the shell needs from a broker.
type Backend interface {
	Register(name, password, role string) (Session, error)
	Login(name, password string) (Session, error)
	CreateTopic(token, topic, password string) error
	Authenticate(token, topic, password string) error
	Publish(token, topic, body string) (Message, error)
	Follow(token, topic string) error
	Unfollow(token, topic string) error
	Fetch(token string) ([]Message, error)
	Acknowledge(token, topic string, id int64) error
}

// Command runs one command typed after login. args are the words after the command name.
type Command func(c *Client, args []string) error

// App is one program: its role, its commands after login, and what starts once a client is logged in.
type App struct {
	Role       string
	Backend    Backend
	Commands   map[string]Command
	AfterLogin func(c *Client)
	Connect    func(addresses []string) (Backend, string, error) // finds the broker for /port; main passes lab.Connect
}

// Client is the state of one shell: who is logged in, the topics whose password it has given (so it can
// give them again after a broker restart), and the topic it publishes to in focus mode.
type Client struct {
	app      *App
	mu       sync.Mutex
	name     string
	password string
	token    string
	started  bool
	topics   map[string]string
	focus    string
	outMu    sync.Mutex
	out      io.Writer
}

// Print writes one line for the user. It is safe to call from the background fetching too.
func (c *Client) Print(format string, args ...any) {
	c.outMu.Lock()
	defer c.outMu.Unlock()
	fmt.Fprintf(c.out, format+"\n", args...)
}

// Backend is the broker this shell talks to.
func (c *Client) Backend() Backend { return c.app.Backend }

// Role is "publisher" or "subscriber": the program's role.
func (c *Client) Role() string { return c.app.Role }

// LoggedIn reports whether a session is held.
func (c *Client) LoggedIn() bool {
	c.mu.Lock()
	defer c.mu.Unlock()
	return c.token != ""
}

func (c *Client) session() string {
	c.mu.Lock()
	defer c.mu.Unlock()
	return c.token
}

// Do runs a broker call with the session token. After a broker restart the session is gone: the
// client logs in again with the name and password it was given, and tries the call once more.
func (c *Client) Do(op func(token string) error) error {
	err := op(c.session())
	if statusOf(err) == 401 && c.relogin() == nil {
		return op(c.session())
	}
	return err
}

func (c *Client) relogin() error {
	c.mu.Lock()
	name, password := c.name, c.password
	c.mu.Unlock()
	if name == "" {
		return errors.New("not logged in")
	}
	s, err := c.app.Backend.Login(name, password)
	if err != nil {
		return err
	}
	c.mu.Lock()
	c.token = s.Token
	c.mu.Unlock()
	return nil
}

// Publish sends a message to a topic. A publisher whose topic authentication was lost (after a broker
// restart) gives the topic password again, when this run knows it.
func (c *Client) Publish(topic, body string) (Message, error) {
	var msg Message
	send := func(token string) error {
		var err error
		msg, err = c.app.Backend.Publish(token, topic, body)
		return err
	}
	err := c.Do(send)
	if statusOf(err) == 403 {
		if password := c.TopicPassword(topic); password != "" {
			auth := c.Do(func(token string) error { return c.app.Backend.Authenticate(token, topic, password) })
			if auth == nil {
				err = c.Do(send)
			}
		}
	}
	return msg, err
}

// RememberTopic keeps the password of a topic this run created or authenticated.
func (c *Client) RememberTopic(topic, password string) {
	c.mu.Lock()
	defer c.mu.Unlock()
	if c.topics == nil {
		c.topics = map[string]string{}
	}
	c.topics[topic] = password
}

// TopicPassword is the password of a topic this run knows, or "".
func (c *Client) TopicPassword(topic string) string {
	c.mu.Lock()
	defer c.mu.Unlock()
	return c.topics[topic]
}

// SetFocus enters focus mode on a topic ("" leaves it): every line typed is a message to it.
func (c *Client) SetFocus(topic string) {
	c.mu.Lock()
	defer c.mu.Unlock()
	c.focus = topic
}

func (c *Client) Focus() string {
	c.mu.Lock()
	defer c.mu.Unlock()
	return c.focus
}

// Run reads the commands from in and answers on out, until /exit or the end of the input.
func (a *App) Run(in io.Reader, out io.Writer) {
	c := &Client{app: a, out: out, topics: map[string]string{}}
	if a.Backend == nil {
		c.Print("Lab 4 %s, no broker found yet. Set its port with /port N, then log in with /register or /login.", a.Role)
	} else {
		c.Print("Lab 4 %s, broker ready. Log in with /register or /login, then /help lists the commands.", a.Role)
	}
	scanner := bufio.NewScanner(in)
	for {
		if focus := c.Focus(); focus != "" {
			fmt.Fprintf(out, "%s [%s]> ", a.Role, focus)
		} else {
			fmt.Fprintf(out, "%s> ", a.Role)
		}
		if !scanner.Scan() {
			return
		}
		line := strings.TrimSpace(strings.TrimPrefix(scanner.Text(), "\xef\xbb\xbf")) // Windows PowerShell 5.1 starts piped input with a byte-order mark
		if line == "" {
			continue
		}
		if focus := c.Focus(); focus != "" && line != "/exit" {
			if msg, err := c.Publish(focus, line); err != nil {
				c.report(err)
			} else {
				c.Print("sent #%d", msg.ID)
			}
			continue
		}
		words, err := Split(line)
		if err != nil {
			c.Print("%v", err)
			continue
		}
		if len(words) == 0 {
			continue
		}
		if c.dispatch(strings.ToLower(words[0]), words[1:]) {
			return
		}
	}
}

// dispatch runs one command and reports whether the shell ends.
func (c *Client) dispatch(name string, args []string) (quit bool) {
	switch name {
	case "/exit":
		if c.Focus() != "" {
			c.SetFocus("")
			c.Print("left focus mode")
			return false
		}
		return true
	case "/help":
		c.help()
	case "/register":
		c.register(args)
	case "/login":
		c.login(args)
	case "/port":
		c.port(args)
	default:
		cmd, ok := c.app.Commands[name]
		switch {
		case !ok:
			c.Print("unknown command %s: /help lists the commands", name)
		case !c.LoggedIn():
			c.Print("log in first: /register or /login")
		default:
			c.report(cmd(c, args))
		}
	}
	return false
}

func (c *Client) help() {
	c.Print("Before login: /register \"name\" \"password\"   /login \"name\" \"password\"")
	c.Print("              /port N (the broker at localhost:N)   /help   /exit")
	if !c.LoggedIn() {
		return
	}
	c.Print("After login:")
	for _, line := range helpLines[c.app.Role] {
		c.Print("  %s", line)
	}
	c.Print("  /help   /exit")
}

var helpLines = map[string][]string{
	"publisher": {
		`/create_topic "topic" "password"           create a topic (topics cannot be deleted)`,
		`/authentificate_topic "topic" "password"   give the password of a topic to publish to it`,
		`/publish "topic" "message"                 publish one message`,
		`/publish_focus "topic"                     every line typed is a message to the topic until /exit`,
	},
	"subscriber": {
		`/subscribe "topic"     receive the messages of a topic (the ones missed since the last one received, then new ones)`,
		`/unsubscribe "topic"   stop receiving a topic`,
	},
}

// noBroker tells a shell that has no broker yet how to get one.
func (c *Client) noBroker() {
	c.Print("no broker connected: start one, then set its port with /port N")
}

func (c *Client) register(args []string) {
	if len(args) != 2 {
		c.Print(`usage: /register "name" "password"`)
		return
	}
	if c.app.Backend == nil {
		c.noBroker()
		return
	}
	s, err := c.app.Backend.Register(args[0], args[1], c.app.Role)
	if err != nil {
		c.report(err)
		return
	}
	c.setSession(args[0], args[1], s)
	c.Print("registered and logged in as %s (%s)", s.Name, s.Role)
}

func (c *Client) login(args []string) {
	if len(args) != 2 {
		c.Print(`usage: /login "name" "password"`)
		return
	}
	if c.app.Backend == nil {
		c.noBroker()
		return
	}
	s, err := c.app.Backend.Login(args[0], args[1])
	if err != nil {
		c.report(err)
		return
	}
	if s.Role != c.app.Role {
		c.Print("refused: %s is a %s account; this program is for a %s", args[0], s.Role, c.app.Role)
		return
	}
	c.setSession(args[0], args[1], s)
	c.Print("logged in as %s", s.Name)
}

// port picks the broker before login: localhost at that port. The program finds out whether a broker there
// is HTTP or gRPC. Without /port the program looks at localhost:8080, then localhost:5000.
func (c *Client) port(args []string) {
	if c.LoggedIn() {
		c.Print("/port works before /login")
		return
	}
	if len(args) != 1 {
		c.Print("usage: /port N   for example /port 8080")
		return
	}
	n, err := strconv.Atoi(args[0])
	if err != nil || n < 1 || n > 65535 {
		c.Print("the port must be a number from 1 to 65535, not %q", args[0])
		return
	}
	if c.app.Connect == nil {
		c.Print("this program cannot change its broker")
		return
	}
	backend, found, err := c.app.Connect([]string{"localhost:" + strconv.Itoa(n)})
	if err != nil {
		c.Print("%v", err)
		return
	}
	c.app.Backend = backend
	c.Print("broker found: %s", found)
}

// setSession keeps the session, and starts the background work of the role once.
func (c *Client) setSession(name, password string, s Session) {
	c.mu.Lock()
	c.name, c.password, c.token = name, password, s.Token
	start := !c.started
	c.started = true
	c.mu.Unlock()
	if start && c.app.AfterLogin != nil {
		c.app.AfterLogin(c)
	}
}

// report prints an error: a refusal of the broker with its reason, anything else as it is.
func (c *Client) report(err error) {
	if err == nil {
		return
	}
	var refused *Error
	if errors.As(err, &refused) {
		c.Print("refused: %s", refused.Text)
		return
	}
	c.Print("%v", err)
}

// statusOf is the HTTP status of a refusal, or 0.
func statusOf(err error) int {
	var refused *Error
	if errors.As(err, &refused) {
		return refused.Code
	}
	return 0
}

// Split cuts a line into words. A word in double quotes may contain spaces; the quotes are removed.
func Split(line string) ([]string, error) {
	var words []string
	var word strings.Builder
	inWord, quoted := false, false
	for _, r := range line {
		switch {
		case r == '"':
			quoted = !quoted
			inWord = true
		case !quoted && (r == ' ' || r == '\t'):
			if inWord {
				words = append(words, word.String())
				word.Reset()
				inWord = false
			}
		default:
			word.WriteRune(r)
			inWord = true
		}
	}
	if quoted {
		return nil, errors.New(`a quote is missing its closing " (put the words in quotes, for example "Topic 1")`)
	}
	if inWord {
		words = append(words, word.String())
	}
	return words, nil
}
