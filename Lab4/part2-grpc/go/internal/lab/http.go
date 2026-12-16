package lab

import (
	"bytes"
	"encoding/json"
	"fmt"
	"io"
	"net/http"
	"net/url"
	"strings"
	"time"
)

// HTTP is the broker's HTTP interface: the account API of the interactive clients (see Program.Users.cs).
type HTTP struct {
	base   string
	client *http.Client
}

// NewHTTP makes a client for a broker given as http://host:port (the http:// may be left out).
func NewHTTP(broker string) *HTTP {
	base := strings.TrimSuffix(broker, "/")
	if !strings.HasPrefix(base, "http://") && !strings.HasPrefix(base, "https://") {
		base = "http://" + base
	}
	return &HTTP{base: base, client: &http.Client{Timeout: 15 * time.Second}}
}

// call sends one JSON request and decodes the JSON answer into out (when out is not nil).
// A refusal of the broker is an *Error with its status and its message.
func (h *HTTP) call(method, path, token string, in, out any) error {
	var body io.Reader
	if in != nil {
		data, err := json.Marshal(in)
		if err != nil {
			return err
		}
		body = bytes.NewReader(data)
	}
	req, err := http.NewRequest(method, h.base+path, body)
	if err != nil {
		return err
	}
	if in != nil {
		req.Header.Set("Content-Type", "application/json")
	}
	if token != "" {
		req.Header.Set("Authorization", "Bearer "+token)
	}
	res, err := h.client.Do(req)
	if err != nil {
		return fmt.Errorf("the broker at %s cannot be reached: %v", h.base, err)
	}
	defer res.Body.Close()
	data, err := io.ReadAll(io.LimitReader(res.Body, 1<<20))
	if err != nil {
		return err
	}
	if res.StatusCode >= 300 {
		text := strings.TrimSpace(string(data))
		var refusal struct {
			Error string `json:"error"`
		}
		if json.Unmarshal(data, &refusal) == nil && refusal.Error != "" {
			text = refusal.Error
		}
		if text == "" {
			text = http.StatusText(res.StatusCode)
		}
		return &Error{Code: res.StatusCode, Text: text}
	}
	if out != nil && len(data) > 0 {
		if err := json.Unmarshal(data, out); err != nil {
			return fmt.Errorf("the broker answered something unexpected: %v", err)
		}
	}
	return nil
}

type sessionJSON struct {
	Token string `json:"token"`
	Name  string `json:"name"`
	Role  string `json:"role"`
}

type messageJSON struct {
	ID     int64     `json:"id"`
	Topic  string    `json:"topic"`
	Sender string    `json:"sender"`
	Body   string    `json:"body"`
	Time   time.Time `json:"time"`
}

func (m messageJSON) message() Message {
	return Message{ID: m.ID, Topic: m.Topic, Sender: m.Sender, Body: m.Body, Time: m.Time}
}

func sessionFromJSON(s sessionJSON) Session {
	return Session{Token: s.Token, Name: s.Name, Role: s.Role}
}

func (h *HTTP) Register(name, password, role string) (Session, error) {
	var s sessionJSON
	err := h.call("POST", "/users", "", map[string]string{"name": name, "password": password, "role": role}, &s)
	return sessionFromJSON(s), err
}

func (h *HTTP) Login(name, password string) (Session, error) {
	var s sessionJSON
	err := h.call("POST", "/sessions", "", map[string]string{"name": name, "password": password}, &s)
	return sessionFromJSON(s), err
}

func (h *HTTP) CreateTopic(token, topic, password string) error {
	return h.call("POST", "/topics", token, map[string]string{"topic": topic, "password": password}, nil)
}

func (h *HTTP) Authenticate(token, topic, password string) error {
	return h.call("POST", "/topics/"+url.PathEscape(topic)+"/authenticate", token,
		map[string]string{"password": password}, nil)
}

func (h *HTTP) Publish(token, topic, body string) (Message, error) {
	var m messageJSON
	err := h.call("POST", "/topics/"+url.PathEscape(topic)+"/messages", token, map[string]string{"body": body}, &m)
	return m.message(), err
}

func (h *HTTP) Follow(token, topic string) error {
	return h.call("POST", "/me/subscribe", token, map[string]string{"topic": topic}, nil)
}

func (h *HTTP) Unfollow(token, topic string) error {
	return h.call("POST", "/me/unsubscribe", token, map[string]string{"topic": topic}, nil)
}

func (h *HTTP) Fetch(token string) ([]Message, error) {
	var reply struct {
		Messages []messageJSON `json:"messages"`
	}
	if err := h.call("GET", "/me/messages", token, nil, &reply); err != nil {
		return nil, err
	}
	list := make([]Message, 0, len(reply.Messages))
	for _, m := range reply.Messages {
		list = append(list, m.message())
	}
	return list, nil
}

func (h *HTTP) Acknowledge(token, topic string, id int64) error {
	return h.call("POST", "/me/ack", token, map[string]any{"topic": topic, "id": id}, nil)
}
