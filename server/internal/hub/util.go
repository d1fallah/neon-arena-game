package hub

import (
	"fmt"
	"math/rand/v2"
	"net"
	"net/http"
	"strconv"
	"strings"
	"sync"
	"time"
)

// ---- client IP ----

// ClientIP returns the address recorded for a new WebSocket. Behind a Cloudflare
// Tunnel RemoteAddr is the tunnel, so with trustCF the CF-Connecting-IP header is
// used instead (a bare IP; Cloudflare does not tell us the client's port). Without
// the flag, or when the header is absent/invalid, it is r.RemoteAddr ("ip:port").
func ClientIP(r *http.Request, trustCF bool) string {
	if trustCF {
		if v := strings.TrimSpace(r.Header.Get("CF-Connecting-IP")); v != "" {
			if ip := net.ParseIP(v); ip != nil {
				return ip.String()
			}
		}
	}
	return r.RemoteAddr
}

// HostOf strips the port from "ip:port" (or returns a bare ip unchanged).
func HostOf(addr string) string {
	if h, _, err := net.SplitHostPort(addr); err == nil {
		return h
	}
	return addr
}

// ---- room codes ----

// CodeAlphabet leaves out look-alike characters: 0/O, 1/I/L.
const CodeAlphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789"

// CodeLen is the length of a room code.
const CodeLen = 4

// NewCode returns a random room code.
func NewCode() string {
	b := make([]byte, CodeLen)
	for i := range b {
		b[i] = CodeAlphabet[rand.IntN(len(CodeAlphabet))]
	}
	return string(b)
}

// NormalizeCode uppercases and trims user input.
func NormalizeCode(s string) string { return strings.ToUpper(strings.TrimSpace(s)) }

// ValidCode reports whether s is a well-formed room code.
func ValidCode(s string) bool {
	if len(s) != CodeLen {
		return false
	}
	for i := 0; i < len(s); i++ {
		if strings.IndexByte(CodeAlphabet, s[i]) < 0 {
			return false
		}
	}
	return true
}

// ---- rate limiter ----

// Limiter is a per-key token bucket: up to `burst` events at once, refilled evenly
// over `window`. A nil *Limiter allows everything.
type Limiter struct {
	mu     sync.Mutex
	rate   float64 // tokens per second
	burst  float64
	window time.Duration
	m      map[string]*bucket
	now    func() time.Time
	lastGC time.Time
}

type bucket struct {
	tokens float64
	last   time.Time
}

// NewLimiter allows `count` attempts per `window` per key. count <= 0 disables it.
func NewLimiter(count int, window time.Duration) *Limiter {
	if count <= 0 || window <= 0 {
		return nil
	}
	return &Limiter{rate: float64(count) / window.Seconds(), burst: float64(count), window: window,
		m: map[string]*bucket{}, now: time.Now}
}

// ParseLimit parses "5/10s". "0" or "" means disabled (returns 0).
func ParseLimit(s string) (count int, window time.Duration, err error) {
	s = strings.TrimSpace(s)
	if s == "" || s == "0" {
		return 0, 0, nil
	}
	a, b, ok := strings.Cut(s, "/")
	if !ok {
		return 0, 0, fmt.Errorf("limit %q: want COUNT/DURATION, e.g. 5/10s", s)
	}
	count, err = strconv.Atoi(a)
	if err != nil || count < 0 {
		return 0, 0, fmt.Errorf("limit %q: bad count", s)
	}
	window, err = time.ParseDuration(b)
	if err != nil || window <= 0 {
		return 0, 0, fmt.Errorf("limit %q: bad duration", s)
	}
	return count, window, nil
}

// Allow consumes one token for key and reports whether the attempt may proceed.
func (l *Limiter) Allow(key string) bool {
	if l == nil {
		return true
	}
	l.mu.Lock()
	defer l.mu.Unlock()
	now := l.now()
	if now.Sub(l.lastGC) > time.Minute {
		for k, b := range l.m {
			if now.Sub(b.last) > 2*l.window {
				delete(l.m, k)
			}
		}
		l.lastGC = now
	}
	b := l.m[key]
	if b == nil {
		b = &bucket{tokens: l.burst, last: now}
		l.m[key] = b
	}
	b.tokens += now.Sub(b.last).Seconds() * l.rate
	if b.tokens > l.burst {
		b.tokens = l.burst
	}
	b.last = now
	if b.tokens < 1 {
		return false
	}
	b.tokens--
	return true
}
