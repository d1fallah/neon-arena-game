package game

import (
	"net"
	"strconv"
	"strings"
	"unicode"
	"unicode/utf8"
)

// Name length limits (runes).
const (
	MinName = 3
	MaxName = 16
)

// SanitizeName trims the name, removes control and invisible format characters
// (such as right-to-left overrides) and checks the 3..16 rune limit. The server
// never trusts the client's own length check.
func SanitizeName(s string) (string, bool) {
	if !utf8.ValidString(s) {
		return "", false
	}
	var b strings.Builder
	for _, r := range s {
		if unicode.IsControl(r) || unicode.Is(unicode.Cf, r) || r == unicode.ReplacementChar {
			continue
		}
		b.WriteRune(r)
	}
	out := strings.TrimSpace(b.String())
	n := utf8.RuneCountInString(out)
	if n < MinName || n > MaxName {
		return "", false
	}
	return out, true
}

// UniqueName returns base, or base with a number suffix (Nova, Nova2, Nova3...)
// so that taken() is false for the result. The result stays within MaxName runes.
func UniqueName(base string, taken func(string) bool) string {
	if !taken(base) {
		return base
	}
	for i := 2; ; i++ {
		suffix := strconv.Itoa(i)
		r := []rune(base)
		if len(r)+len(suffix) > MaxName {
			r = r[:MaxName-len(suffix)]
		}
		cand := string(r) + suffix
		if !taken(cand) {
			return cand
		}
	}
}

// MaskIP hides the host part of an address: 192.168.1.41:5000 -> 192.168.•••.•••,
// 2001:db8::1 -> 2001:db8:•••. Unparseable input is fully masked.
func MaskIP(addr string) string {
	host := addr
	if h, _, err := net.SplitHostPort(addr); err == nil {
		host = h
	}
	host = strings.Trim(host, "[]")
	ip := net.ParseIP(host)
	if ip == nil {
		return "•••"
	}
	if v4 := ip.To4(); v4 != nil {
		return strconv.Itoa(int(v4[0])) + "." + strconv.Itoa(int(v4[1])) + ".•••.•••"
	}
	parts := strings.Split(ip.String(), ":")
	if len(parts) > 2 {
		parts = parts[:2]
	}
	return strings.Join(parts, ":") + ":•••"
}
