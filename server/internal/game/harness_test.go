package game

import (
	"encoding/json"
	"strconv"
	"testing"
	"time"

	"neonarena/server/proto"
)

// fakePeer records everything a room sends it.
type fakePeer struct {
	id        string
	connected bool
	discAt    time.Time
	lag       time.Duration
	frames    []*proto.Frame
	snaps     []*proto.Snapshot
	left      bool
	rebase    int
}

func (f *fakePeer) ID() string                     { return f.id }
func (f *fakePeer) IP() string                     { return "10.0.0.7:5555" }
func (f *fakePeer) Connected() bool                { return f.connected }
func (f *fakePeer) DisconnectedFor() time.Duration { return time.Since(f.discAt) }
func (f *fakePeer) Send(fr *proto.Frame)           { f.frames = append(f.frames, fr) }
func (f *fakePeer) SendSnapshot(s *proto.Snapshot) { f.snaps = append(f.snaps, s) }
func (f *fakePeer) Ping() (float64, float64)       { return 40, 3 }
func (f *fakePeer) Lag() time.Duration             { return f.lag }
func (f *fakePeer) SetLag(d time.Duration)         { f.lag = d }
func (f *fakePeer) ResetBaseline()                 { f.rebase++ }
func (f *fakePeer) Left()                          { f.left = true }
func (f *fakePeer) Kick(string)                    {}

// events returns every event of the given kind this peer received (JSON frames).
func (f *fakePeer) events(kind uint8) []proto.Event {
	var out []proto.Event
	name := proto.EventName(kind)
	for _, fr := range f.frames {
		var m struct {
			Type   string `json:"type"`
			Events []struct {
				Kind   string `json:"kind"`
				Pid    uint8  `json:"pid"`
				Target uint8  `json:"target"`
				ID     uint32 `json:"id"`
				A      uint32 `json:"a"`
				B      uint32 `json:"b"`
				C      uint32 `json:"c"`
				Ms     uint32 `json:"ms"`
				X, Y   float32
			} `json:"events"`
		}
		if json.Unmarshal(fr.JSON, &m) != nil || m.Type != "event" {
			continue
		}
		for _, e := range m.Events {
			if e.Kind == name {
				out = append(out, proto.Event{Kind: kind, Pid: e.Pid, Target: e.Target, ID: e.ID, A: e.A, B: e.B, C: e.C, Ms: e.Ms})
			}
		}
	}
	return out
}

// msgs returns all JSON frames of a type.
func (f *fakePeer) msgs(typ string) []map[string]any {
	var out []map[string]any
	for _, fr := range f.frames {
		var m map[string]any
		if json.Unmarshal(fr.JSON, &m) == nil && m["type"] == typ {
			out = append(out, m)
		}
	}
	return out
}

func (f *fakePeer) lastError() string {
	e := f.msgs("error")
	if len(e) == 0 {
		return ""
	}
	return e[len(e)-1]["code"].(string)
}

// rig drives a room with a fake clock; no goroutine runs.
type rig struct {
	t     *testing.T
	r     *Room
	now   time.Time
	clk   uint32
	seq   map[Peer]uint32
	peers []*fakePeer
}

func newRig(t *testing.T, mode string, mutate func(*Config)) *rig {
	t.Helper()
	cfg := Config{TickRate: 30, AllowSolo: false, LagComp: true, Seed: 1, CountdownSec: 1, EndedSec: 1, RoomTTL: time.Second, ReconnectGrace: time.Second}
	if mutate != nil {
		mutate(&cfg)
	}
	g := &rig{t: t, now: time.Unix(1000, 0), clk: 5000, seq: map[Peer]uint32{}}
	g.r = newRoom("TEST", cfg, mode, nil)
	g.r.clock = func() uint32 { return g.clk }
	return g
}

func (g *rig) join(name string) (*fakePeer, *Player) {
	g.t.Helper()
	p := &fakePeer{id: "id" + name, connected: true}
	res := g.r.join(p, name)
	if res.Err != "" {
		g.t.Fatalf("join %s: %s", name, res.Err)
	}
	g.peers = append(g.peers, p)
	return p, g.r.players[res.Pid]
}

// step advances n ticks of 1/30 s.
func (g *rig) step(n int) {
	for i := 0; i < n; i++ {
		g.now = g.now.Add(time.Second / 30)
		g.clk += 33
		g.r.tick(g.now)
	}
}

// startMatch readies everybody, starts, and runs until the phase is Playing.
func (g *rig) startMatch() {
	g.t.Helper()
	for _, p := range g.r.players {
		if p != nil {
			p.Ready = true
		}
	}
	g.r.handle(startMsg{g.r.players[0].Peer})
	if g.r.phase != proto.PhaseCountdown {
		g.t.Fatalf("phase %d after start, want countdown (errors: %q)", g.r.phase, g.peers[0].lastError())
	}
	g.step(int(g.r.cfg.CountdownSec)*30 + 2)
	if g.r.phase != proto.PhasePlaying {
		g.t.Fatalf("phase %d, want playing", g.r.phase)
	}
}

// place puts a ship at a position and clears spawn protection.
func (g *rig) place(p *Player, x, y float32) {
	p.sh.X, p.sh.Y = x, y
	p.sh.spawnUntil = 0
}

// input queues one tick worth (2 steps) of identical input for the peer.
func (g *rig) input(p *Player, buttons uint8, aim uint16) {
	b := proto.InputBundle{Seq: g.seq[p.Peer] + 1, VT: g.clk, N: 2}
	b.Items[0] = proto.InputItem{Buttons: buttons, Aim: aim}
	b.Items[1] = b.Items[0]
	g.seq[p.Peer] += 2
	g.r.handle(inputMsg{peer: p.Peer, in: b, at: g.now})
}

// hold sends input every tick for n ticks.
func (g *rig) hold(p *Player, buttons uint8, aim uint16, n int) {
	for i := 0; i < n; i++ {
		g.input(p, buttons, aim)
		g.step(1)
	}
}

func itoa(i int) string { return strconv.Itoa(i) }
