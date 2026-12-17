package hub

import (
	"github.com/coder/websocket"

	"neonarena/server/proto"
)

// snapEncoder holds per-client snapshot encoding state (the delta baseline).
// Phase 1/2: JSON only. Phase 4 adds the binary delta encoder.
type snapEncoder struct{}

func (c *Client) encodeSnapshot(s *proto.Snapshot) ([]byte, websocket.MessageType) {
	return proto.EncodeSnapshotJSON(s), websocket.MessageText
}
