package hub

import (
	"context"
	"sync"
	"sync/atomic"
	"time"

	"github.com/coder/websocket"

	"neonarena/server/proto"
)

const (
	maxQueue    = 512              // queued outbound items before a client is dropped as too slow
	readTimeout = 10 * time.Second // no inbound message for this long closes the socket
	writeTimout = 5 * time.Second
	maxInRate   = 200 // inbound messages per second
	maxMsgBytes = 4096
)

type qitem struct {
	at   time.Time
	f    *proto.Frame
	snap *proto.Snapshot
}

// Client is one WebSocket. All outbound traffic goes through its queue and write loop.
type Client struct {
	hub    *Hub
	sess   atomic.Pointer[Session]
	conn   *websocket.Conn
	ip     string
	binary bool // server sends binary snapshots/events/ping/pong
	delta  bool // delta-coded snapshots (only with binary)

	ctx    context.Context
	cancel context.CancelFunc

	mu     sync.Mutex
	q      []qitem
	notify chan struct{}
	closed bool
	reason string

	enc snapEncoder // binary snapshot encoder state (Phase 4)

	winStart time.Time
	winCount int
}

func newClient(h *Hub, conn *websocket.Conn, ip string, binary, delta bool, ctx context.Context) *Client {
	cctx, cancel := context.WithCancel(ctx)
	c := &Client{hub: h, conn: conn, ip: ip, binary: binary, delta: delta && binary,
		ctx: cctx, cancel: cancel, notify: make(chan struct{}, 1)}
	conn.SetReadLimit(maxMsgBytes)
	return c
}

func (c *Client) closeWith(reason string) {
	c.mu.Lock()
	if c.closed {
		c.mu.Unlock()
		return
	}
	c.closed = true
	c.reason = reason
	c.mu.Unlock()
	c.cancel()
	_ = c.conn.Close(websocket.StatusPolicyViolation, trunc(reason, 100))
}

func trunc(s string, n int) string {
	if len(s) > n {
		return s[:n]
	}
	return s
}

// enqueue adds an item. With no injected lag, a snapshot replaces an older snapshot
// that has not been written yet (latest wins); control frames and events are never dropped.
func (c *Client) enqueue(it qitem) {
	it.at = time.Now()
	lag := time.Duration(0)
	if s := c.sess.Load(); s != nil {
		lag = s.Lag()
	}
	c.mu.Lock()
	if c.closed {
		c.mu.Unlock()
		return
	}
	n := len(c.q)
	if it.snap != nil && lag == 0 && n > 0 && c.q[n-1].snap != nil {
		c.q[n-1] = it
	} else {
		if n >= maxQueue {
			c.mu.Unlock()
			c.closeWith("too slow")
			return
		}
		c.q = append(c.q, it)
	}
	c.mu.Unlock()
	select {
	case c.notify <- struct{}{}:
	default:
	}
}

// next blocks until the head of the queue is due (queue time + injected lag).
func (c *Client) next() (qitem, bool) {
	for {
		c.mu.Lock()
		if len(c.q) > 0 {
			it := c.q[0]
			var lag time.Duration
			if s := c.sess.Load(); s != nil {
				lag = s.Lag()
			}
			wait := time.Until(it.at.Add(lag))
			if wait <= 0 {
				c.q[0] = qitem{}
				c.q = c.q[1:]
				c.mu.Unlock()
				return it, true
			}
			c.mu.Unlock()
			t := time.NewTimer(wait)
			select {
			case <-t.C:
			case <-c.notify: // lag may have changed
				t.Stop()
			case <-c.ctx.Done():
				t.Stop()
				return qitem{}, false
			}
			continue
		}
		c.mu.Unlock()
		select {
		case <-c.notify:
		case <-c.ctx.Done():
			return qitem{}, false
		}
	}
}

func (c *Client) writeLoop() {
	for {
		it, ok := c.next()
		if !ok {
			return
		}
		var data []byte
		typ := websocket.MessageText
		isSnap := false
		if it.snap != nil {
			data, typ = c.encodeSnapshot(it.snap)
			isSnap = true
		} else if c.binary && it.f.Bin != nil {
			data, typ = it.f.Bin, websocket.MessageBinary
		} else {
			data = it.f.JSON
		}
		ctx, cancel := context.WithTimeout(c.ctx, writeTimout)
		err := c.conn.Write(ctx, typ, data)
		cancel()
		if err != nil {
			c.closeWith("write failed")
			return
		}
		c.countOut(len(data), isSnap)
	}
}

// wsHeader estimates the WebSocket frame header size for a payload of n bytes.
func wsHeader(n int, masked bool) int {
	h := 2
	switch {
	case n >= 65536:
		h += 8
	case n >= 126:
		h += 2
	}
	if masked {
		h += 4
	}
	return h
}

func (c *Client) countOut(n int, snap bool) {
	h := c.hub
	w := uint64(n + wsHeader(n, false))
	h.bytesOut.Add(uint64(n))
	h.wireOut.Add(w)
	h.msgsOut.Add(1)
	if snap {
		h.snapBytesOut.Add(uint64(n))
		h.snapsOut.Add(1)
	}
	if s := c.sess.Load(); s != nil {
		s.bytesOut.Add(uint64(n))
		s.wireOut.Add(w)
		s.msgsOut.Add(1)
	}
}

func (c *Client) countIn(n int) {
	h := c.hub
	w := uint64(n + wsHeader(n, true))
	h.bytesIn.Add(uint64(n))
	h.wireIn.Add(w)
	h.msgsIn.Add(1)
	if s := c.sess.Load(); s != nil {
		s.bytesIn.Add(uint64(n))
		s.wireIn.Add(w)
		s.msgsIn.Add(1)
	}
}

// readLoop reads until the socket ends. Errors close the connection.
func (c *Client) readLoop() {
	badMsgs := 0
	for {
		ctx, cancel := context.WithTimeout(c.ctx, readTimeout)
		_, data, err := c.conn.Read(ctx)
		cancel()
		if err != nil {
			return
		}
		c.countIn(len(data))

		now := time.Now()
		if now.Sub(c.winStart) >= time.Second {
			c.winStart, c.winCount = now, 0
		}
		c.winCount++
		if c.winCount > maxInRate {
			c.closeWith("rate limit")
			return
		}

		msg, err := proto.ParseClient(data)
		if err != nil {
			badMsgs++
			if badMsgs > 20 {
				c.closeWith("too many bad messages")
				return
			}
			if s := c.sess.Load(); s != nil {
				s.Send(proto.JSONFrame(proto.NewError(proto.ErrBadMessage, "cannot parse message")))
			}
			continue
		}
		c.hub.dispatch(c, msg)
	}
}
