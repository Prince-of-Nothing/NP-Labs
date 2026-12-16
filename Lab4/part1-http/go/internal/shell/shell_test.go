package shell

import (
	"reflect"
	"testing"
)

func TestCommand(t *testing.T) {
	name, rest, ok := Command(`/Publish grades "Lab 3 is online"`)
	if !ok || name != "publish" || rest != `grades "Lab 3 is online"` {
		t.Fatalf("got %q %q %v", name, rest, ok)
	}
	if _, _, ok := Command("hello"); ok {
		t.Fatal("a plain line is not a command")
	}
	if _, _, ok := Command("/"); ok {
		t.Fatal("a lone slash is not a command")
	}
	if name, rest, ok := Command("/quit"); !ok || name != "quit" || rest != "" {
		t.Fatalf("got %q %q %v", name, rest, ok)
	}
}

func TestNextAndMessage(t *testing.T) {
	topic, text := Next(`grades "Lab 3 grades are online"`)
	if topic != "grades" || Message(text) != "Lab 3 grades are online" {
		t.Fatalf("got %q %q", topic, text)
	}
	topic, text = Next("grades hello   world")
	if topic != "grades" || Message(text) != "hello   world" {
		t.Fatalf("got %q %q", topic, text)
	}
	if got := Message(`"it's"`); got != "it's" {
		t.Fatalf("got %q", got)
	}
	if got := Message(`"open`); got != `"open` {
		t.Fatalf("an unmatched quote stays: %q", got)
	}
	if got := Words(`a "b c" d`); !reflect.DeepEqual(got, []string{"a", "b c", "d"}) {
		t.Fatalf("got %q", got)
	}
}

func TestSplitArgs(t *testing.T) {
	t.Setenv("LAB4_USER", "")
	t.Setenv("LAB4_PASSWORD", "")
	o, pos, err := SplitArgs([]string{"http://x", "-user", "ana", "--password=pw", "grades", "-", "-topic", "news"})
	if err != nil || o.User != "ana" || o.Password != "pw" || o.Topic != "news" {
		t.Fatalf("got %+v %v", o, err)
	}
	if !reflect.DeepEqual(pos, []string{"http://x", "grades", "-"}) {
		t.Fatalf("positional: %q", pos)
	}
	if _, _, err := SplitArgs([]string{"-user"}); err == nil {
		t.Fatal("an option without a value must be an error")
	}
	t.Setenv("LAB4_USER", "env-user")
	t.Setenv("LAB4_PASSWORD", "env-pw")
	o, _, _ = SplitArgs([]string{"u"})
	if o.User != "env-user" || o.Password != "env-pw" {
		t.Fatalf("environment: %+v", o)
	}
	o, _, _ = SplitArgs([]string{"-user", "cli"})
	if o.User != "cli" {
		t.Fatalf("an option wins over the environment: %+v", o)
	}
}
