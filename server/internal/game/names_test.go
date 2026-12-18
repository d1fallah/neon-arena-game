package game

import (
	"strings"
	"testing"
	"unicode/utf8"
)

func TestSanitizeName(t *testing.T) {
	cases := []struct {
		in   string
		want string
		ok   bool
	}{
		{"  Nova  ", "Nova", true},
		{"ab", "", false},
		{"   a b  ", "a b", true},
		{"abc", "abc", true},
		{strings.Repeat("x", 16), strings.Repeat("x", 16), true},
		{strings.Repeat("x", 17), "", false},
		{"Pi\x00lot\n", "Pilot", true},
		{"\u202eevil", "evil", true}, // right-to-left override is stripped
		{"日本語の名前", "日本語の名前", true},
		{"\xff\xfe", "", false},
		{"  \t  ", "", false},
	}
	for _, c := range cases {
		got, ok := SanitizeName(c.in)
		if ok != c.ok || got != c.want {
			t.Errorf("SanitizeName(%q) = %q,%v want %q,%v", c.in, got, ok, c.want, c.ok)
		}
	}
}

func TestUniqueName(t *testing.T) {
	taken := map[string]bool{"Nova": true, "Nova2": true}
	if got := UniqueName("Nova", func(s string) bool { return taken[s] }); got != "Nova3" {
		t.Errorf("got %q", got)
	}
	long := strings.Repeat("x", 16)
	got := UniqueName(long, func(s string) bool { return s == long })
	if utf8.RuneCountInString(got) > MaxName || got != strings.Repeat("x", 15)+"2" {
		t.Errorf("long name suffix: %q", got)
	}
}

func TestMaskIP(t *testing.T) {
	cases := map[string]string{
		"192.168.1.41:52814": "192.168.•••.•••",
		"203.0.113.7":        "203.0.•••.•••",
		"[2001:db8::1]:443":  "2001:db8:•••",
		"garbage":            "•••",
	}
	for in, want := range cases {
		if got := MaskIP(in); got != want {
			t.Errorf("MaskIP(%q) = %q want %q", in, got, want)
		}
	}
}
