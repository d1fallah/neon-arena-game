package hub

import (
	"net/http"
	"strings"
	"testing"
	"time"
)

func TestCodeAlphabetAndUniqueness(t *testing.T) {
	for _, bad := range "0O1ILilo" {
		if strings.ContainsRune(CodeAlphabet, bad) {
			t.Errorf("alphabet contains look-alike %q", bad)
		}
	}
	seen := map[string]bool{}
	for i := 0; i < 2000; i++ {
		c := NewCode()
		if !ValidCode(c) {
			t.Fatalf("invalid code %q", c)
		}
		seen[c] = true
	}
	if len(seen) < 1900 { // 31^4 = 923k possibilities; collisions must be rare
		t.Errorf("only %d distinct codes in 2000", len(seen))
	}
	if ValidCode("K7Q0") || ValidCode("K7Q") || ValidCode("k7qx") {
		t.Error("ValidCode accepted a bad code")
	}
	if NormalizeCode(" k7qx ") != "K7QX" {
		t.Error("NormalizeCode")
	}
}

func TestLimiter(t *testing.T) {
	l := NewLimiter(3, 3*time.Second)
	now := time.Unix(1000, 0)
	l.now = func() time.Time { return now }
	for i := 0; i < 3; i++ {
		if !l.Allow("a") {
			t.Fatalf("attempt %d should pass", i)
		}
	}
	if l.Allow("a") {
		t.Error("4th attempt should be limited")
	}
	if !l.Allow("b") {
		t.Error("other key is independent")
	}
	now = now.Add(1100 * time.Millisecond) // refill 1 token (rate 1/s)
	if !l.Allow("a") {
		t.Error("token should have refilled")
	}
	if l.Allow("a") {
		t.Error("only one token refilled")
	}
	var off *Limiter
	if !off.Allow("x") {
		t.Error("nil limiter allows all")
	}
}

func TestParseLimit(t *testing.T) {
	n, d, err := ParseLimit("5/10s")
	if err != nil || n != 5 || d != 10*time.Second {
		t.Errorf("got %d %v %v", n, d, err)
	}
	if n, _, err := ParseLimit("0"); err != nil || n != 0 {
		t.Error("0 disables")
	}
	if _, _, err := ParseLimit("abc"); err == nil {
		t.Error("expected error")
	}
}

func TestClientIP(t *testing.T) {
	r, _ := http.NewRequest("GET", "/ws", nil)
	r.RemoteAddr = "10.0.0.2:4000"
	r.Header.Set("CF-Connecting-IP", "203.0.113.9")
	if got := ClientIP(r, false); got != "10.0.0.2:4000" {
		t.Errorf("without flag: %q", got)
	}
	if got := ClientIP(r, true); got != "203.0.113.9" {
		t.Errorf("with flag: %q", got)
	}
	r.Header.Set("CF-Connecting-IP", "not-an-ip")
	if got := ClientIP(r, true); got != "10.0.0.2:4000" {
		t.Errorf("invalid header must fall back: %q", got)
	}
	if HostOf("10.0.0.2:4000") != "10.0.0.2" || HostOf("1.2.3.4") != "1.2.3.4" {
		t.Error("HostOf")
	}
}
