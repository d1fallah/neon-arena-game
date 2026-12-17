package hub

import (
	"context"
	"encoding/json"
	"testing"
	"time"

	"github.com/coder/websocket"

	"neonarena/server/proto"
)

// bc is a binary-protocol test client: JSON control messages, binary snapshots/events.
type bc struct {
	t     *testing.T
	conn  *websocket.Conn
	dec   proto.SnapDecoder
	snaps []*proto.Snapshot
	sizes []int
	key   []bool
	evs   int
	token string
}

func dialBinary(t *testing.T, base, query string) *bc {
	t.Helper()
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	conn, _, err := websocket.Dial(ctx, base+"/ws?"+query, nil)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { conn.CloseNow() })
	c := &bc{t: t, conn: conn}
	m := c.waitJSON("welcome")
	c.token = m["token"].(string)
	return c
}

func (c *bc) send(v any) {
	b, _ := json.Marshal(v)
	if err := c.conn.Write(context.Background(), websocket.MessageText, b); err != nil {
		c.t.Fatal(err)
	}
}

// pump reads one frame and handles it; returns the JSON object for text frames, nil for binary.
func (c *bc) pump(timeout time.Duration) map[string]any {
	ctx, cancel := context.WithTimeout(context.Background(), timeout)
	defer cancel()
	typ, data, err := c.conn.Read(ctx)
	if err != nil {
		c.t.Fatalf("read: %v", err)
	}
	if len(data) == 0 {
		c.t.Fatal("empty frame")
	}
	if data[0] == '{' {
		if typ != websocket.MessageText {
			c.t.Fatal("JSON must arrive as a text frame")
		}
		var m map[string]any
		_ = json.Unmarshal(data, &m)
		return m
	}
	if typ != websocket.MessageBinary {
		c.t.Fatal("binary must arrive as a binary frame")
	}
	switch data[0] {
	case proto.BSnapshot:
		s, err := c.dec.Decode(data)
		if err != nil {
			c.t.Fatalf("snapshot decode: %v", err)
		}
		c.snaps = append(c.snaps, s)
		c.sizes = append(c.sizes, len(data))
		c.key = append(c.key, data[1]&1 != 0)
	case proto.BEvent:
		if _, _, err := proto.DecodeEvents(data); err != nil {
			c.t.Fatalf("event decode: %v", err)
		}
		c.evs++
	case proto.BPing:
		p, _ := proto.ParseClient(data)
		_ = c.conn.Write(context.Background(), websocket.MessageBinary, proto.EncodePong(p.(*proto.PingMsg).T, 0, false))
	}
	return nil
}

func (c *bc) waitJSON(typ string) map[string]any {
	deadline := time.Now().Add(5 * time.Second)
	for time.Now().Before(deadline) {
		if m := c.pump(time.Until(deadline)); m != nil && m["type"] == typ {
			return m
		}
	}
	c.t.Fatalf("timeout waiting for %s", typ)
	return nil
}

func (c *bc) until(cond func() bool) {
	deadline := time.Now().Add(5 * time.Second)
	for !cond() {
		if time.Now().After(deadline) {
			c.t.Fatal("condition not reached")
		}
		c.pump(time.Until(deadline))
	}
}

func TestBinaryDeltaMatch(t *testing.T) {
	cfg := baseCfg()
	cfg.Proto, cfg.Delta = "binary", true
	cfg.Game.CountdownSec = 1
	h, base := newTestServer(t, cfg)

	a := dialBinary(t, base, "") // server default: binary + delta
	b := dialBinary(t, base, "")
	a.send(map[string]any{"type": "create_room", "name": "Alice", "mode": "ffa"})
	code := a.waitJSON("room_created")["room"].(string)
	b.send(map[string]any{"type": "join_room", "room": code, "name": "Bobby"})
	b.waitJSON("room_joined")
	a.send(map[string]any{"type": "ready", "ready": true})
	b.send(map[string]any{"type": "ready", "ready": true})
	time.Sleep(100 * time.Millisecond)
	a.send(map[string]any{"type": "start"})
	a.waitJSON("match_start")
	b.waitJSON("match_start")

	// binary inputs: move right and fire
	stop := make(chan struct{})
	go func() {
		seq := uint32(1)
		tk := time.NewTicker(16 * time.Millisecond)
		defer tk.Stop()
		for {
			select {
			case <-stop:
				return
			case <-tk.C:
				in := &proto.InputBundle{Seq: seq, VT: 0, N: 1}
				in.Items[0] = proto.InputItem{Buttons: proto.BtnRight | proto.BtnFire}
				seq++
				_ = a.conn.Write(context.Background(), websocket.MessageBinary, proto.EncodeInput(in))
			}
		}
	}()
	defer close(stop)

	a.until(func() bool { return len(a.snaps) > 60 && a.evs > 0 })
	b.until(func() bool { return len(b.snaps) > 30 })

	last := a.snaps[len(a.snaps)-1]
	if last.Ack == 0 || last.Self.X <= 150 {
		t.Errorf("binary inputs not applied: ack=%d x=%v", last.Ack, last.Self.X)
	}
	if len(last.Players) != 1 || last.Players[0].Pid != 1 {
		t.Errorf("others list: %+v", last.Players)
	}
	if !a.key[0] {
		t.Error("the first snapshot must be a keyframe")
	}
	keys, small := 0, 0
	for i, k := range a.key {
		if k {
			keys++
		} else if a.sizes[i] < 40 {
			small++
		}
	}
	if keys > 3 || small < len(a.key)/2 {
		t.Errorf("delta coding not effective: %d keyframes, %d small deltas of %d", keys, small, len(a.key))
	}

	// reconnect mid-match: the new socket gets a keyframe and a fresh baseline
	a.conn.CloseNow()
	a2 := dialBinary(t, base, "")
	a2.send(map[string]any{"type": "reconnect", "token": a.token})
	a2.waitJSON("welcome")
	a2.waitJSON("match_start")
	a2.until(func() bool { return len(a2.snaps) > 0 })
	if !a2.key[0] {
		t.Error("first snapshot after reconnect must be a keyframe")
	}

	st := h.Stats(false)
	if st.SnapsOut == 0 || st.SnapBytesOut/st.SnapsOut > 60 {
		t.Errorf("average snapshot size %d B too large", st.SnapBytesOut/max(1, st.SnapsOut))
	}
	t.Logf("snapshots sent: %d, average %d B, keyframes seen by A: %d/%d", st.SnapsOut, st.SnapBytesOut/max(1, st.SnapsOut), keys, len(a.key))
}

func TestProtoQueryOverride(t *testing.T) {
	cfg := baseCfg()
	cfg.Proto, cfg.Delta = "binary", true
	_, base := newTestServer(t, cfg)
	c := dialBinary(t, base, "proto=json")
	_ = c // welcome parsed as text: ok
	ctx, cancel := context.WithTimeout(context.Background(), 2*time.Second)
	defer cancel()
	conn, _, err := websocket.Dial(ctx, base+"/ws?proto=json", nil)
	if err != nil {
		t.Fatal(err)
	}
	defer conn.CloseNow()
	_, data, _ := conn.Read(ctx)
	var w map[string]any
	_ = json.Unmarshal(data, &w)
	if w["proto"] != "json" || w["delta"] != false {
		t.Errorf("welcome: %v", w)
	}
	conn2, _, _ := websocket.Dial(ctx, base+"/ws?proto=binary&delta=0", nil)
	defer conn2.CloseNow()
	_, data, _ = conn2.Read(ctx)
	_ = json.Unmarshal(data, &w)
	if w["proto"] != "binary" || w["delta"] != false {
		t.Errorf("welcome: %v", w)
	}
}
