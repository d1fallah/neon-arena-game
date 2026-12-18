package hub

import (
	"crypto/rand"
	"encoding/hex"
	"math"
	"sync"
	"sync/atomic"
	"time"

	"neonarena/server/internal/game"
	"neonarena/server/proto"
)

// Session is a player's identity. It outlives a single socket: after a drop the
// client reconnects with the token and is attached to the same Session, so the
// room keeps the same Peer. Session implements game.Peer.
type Session struct {
	hub   *Hub
	id    string
	token string

	mu     sync.Mutex
	ip     string // full "ip:port" recorded at the (latest) upgrade
	srtt   float64
	jitter float64
	last   float64
	have   bool

	cl     atomic.Pointer[Client]
	room   atomic.Pointer[game.Room]
	lagNs  atomic.Int64
	discAt atomic.Int64 // unix nanos when the socket dropped, 0 while connected
	rebase atomic.Bool  // next snapshot must be a keyframe

	// per-session traffic counters (payload bytes; wire* include estimated WebSocket headers)
	bytesIn, bytesOut, msgsIn, msgsOut atomic.Uint64
	wireIn, wireOut                    atomic.Uint64
}

func randHex(n int) string {
	b := make([]byte, n)
	if _, err := rand.Read(b); err != nil {
		panic(err)
	}
	return hex.EncodeToString(b)
}

func newSession(h *Hub, ip string) *Session {
	return &Session{hub: h, id: randHex(8), token: randHex(16), ip: ip}
}

func (s *Session) ID() string { return s.id }

func (s *Session) IP() string {
	s.mu.Lock()
	defer s.mu.Unlock()
	return s.ip
}

func (s *Session) setIP(ip string) {
	s.mu.Lock()
	s.ip = ip
	s.mu.Unlock()
}

func (s *Session) Connected() bool { return s.cl.Load() != nil }

func (s *Session) DisconnectedFor() time.Duration {
	d := s.discAt.Load()
	if d == 0 {
		return 0
	}
	return time.Since(time.Unix(0, d))
}

func (s *Session) Send(f *proto.Frame) {
	if c := s.cl.Load(); c != nil {
		c.enqueue(qitem{f: f})
	}
}

func (s *Session) SendSnapshot(sn *proto.Snapshot) {
	if c := s.cl.Load(); c != nil {
		c.enqueue(qitem{snap: sn})
	}
}

// Ping returns smoothed RTT and jitter (ms), -1 when no pong has arrived yet.
func (s *Session) Ping() (float64, float64) {
	s.mu.Lock()
	defer s.mu.Unlock()
	if !s.have {
		return -1, -1
	}
	return s.srtt, s.jitter
}

func (s *Session) Lag() time.Duration     { return time.Duration(s.lagNs.Load()) }
func (s *Session) SetLag(d time.Duration) { s.lagNs.Store(int64(d)) }
func (s *Session) ResetBaseline()         { s.rebase.Store(true) }

// Left is called by the room when the player is no longer in it.
func (s *Session) Left() {
	s.room.Store(nil)
	if !s.Connected() {
		s.hub.dropSession(s)
	}
}

func (s *Session) Kick(reason string) {
	if c := s.cl.Load(); c != nil {
		c.closeWith(reason)
	}
}

// onPong records a heartbeat answer. rtt is measured against the time the ping was
// queued, so delay injected on the way out (Lag Roulette) is already included; the
// inbound half of the injected delay is added here.
func (s *Session) onPong(t uint32) {
	s.addRTT(float64(uint32(s.hub.nowMs())-t) + float64(s.Lag().Milliseconds()))
}

// addRTT folds one round-trip sample (ms) into the smoothed RTT and the jitter estimate.
func (s *Session) addRTT(rtt float64) {
	if rtt < 0 || rtt > 60000 {
		return
	}
	s.mu.Lock()
	if !s.have {
		s.srtt, s.jitter, s.have = rtt, 0, true
	} else {
		// RFC 3550 jitter estimator on successive RTTs, and a smoothed RTT.
		s.jitter += (math.Abs(rtt-s.last) - s.jitter) / 16
		s.srtt += (rtt - s.srtt) / 8
	}
	s.last = rtt
	s.mu.Unlock()
}
