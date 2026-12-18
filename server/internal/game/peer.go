package game

import (
	"time"

	"neonarena/server/proto"
)

// Peer is a player's identity and connection as the room sees it. The hub
// implements it with a session that survives socket reconnects, so a room keeps
// the same Peer value across a reconnect.
type Peer interface {
	ID() string
	// IP is the full "ip:port" (or bare ip) recorded at the WebSocket upgrade.
	IP() string
	Connected() bool
	DisconnectedFor() time.Duration
	// Send queues a pre-encoded frame (reliable, ordered). Dropped if disconnected.
	Send(f *proto.Frame)
	// SendSnapshot queues a snapshot; the client's write loop encodes it
	// (latest wins when the queue is not delayed).
	SendSnapshot(s *proto.Snapshot)
	// Ping returns smoothed RTT and jitter in ms, -1 when unknown.
	Ping() (rtt, jitter float64)
	Lag() time.Duration
	SetLag(d time.Duration)
	// ResetBaseline forces the next snapshot to be a keyframe.
	ResetBaseline()
	// Left tells the peer it is no longer in a room.
	Left()
	Kick(reason string)
}
