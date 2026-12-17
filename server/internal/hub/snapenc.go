package hub

import (
	"github.com/coder/websocket"

	"neonarena/server/proto"
)

// snapEncoder holds per-client snapshot encoding state: the delta baseline, which is the
// last snapshot this client's write loop produced. Only the write loop touches it.
type snapEncoder struct{ e proto.SnapEncoder }

func (c *Client) encodeSnapshot(s *proto.Snapshot) ([]byte, websocket.MessageType) {
	if !c.binary {
		return proto.EncodeSnapshotJSON(s), websocket.MessageText
	}
	if sess := c.sess.Load(); sess != nil && sess.rebase.Swap(false) {
		c.enc.e.Reset() // match start or reconnect: send a keyframe
	}
	return c.enc.e.Encode(s, c.delta), websocket.MessageBinary
}
