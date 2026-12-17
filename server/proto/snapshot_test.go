package proto

import (
	"encoding/hex"
	"encoding/json"
	"math"
	"math/rand/v2"
	"os"
	"slices"
	"strings"
	"testing"
)

// world is a toy match used to generate snapshot sequences.
type world struct {
	rng  *rand.Rand
	snap Snapshot
	self uint8
}

func newWorld(seed uint64, self uint8) *world {
	w := &world{rng: rand.New(rand.NewPCG(seed, 99)), self: self}
	w.snap = Snapshot{Tick: 1000, TimeMs: 33000, Phase: 2, Clock: 280, SelfPid: self, Pickups: 0x3f, StormR: 9300}
	w.snap.Self = SelfState{X: 800.5, Y: 450.25, Hp: 100, Ammo: 24, Flags: FlagAlive}
	for pid := uint8(0); pid < 6; pid++ {
		w.snap.Players = append(w.snap.Players, PlayerState{Pid: pid, X: 1000 + uint16(pid)*500, Y: 2000 + uint16(pid)*300, Hp: 100, Flags: FlagAlive})
	}
	return w
}

// next advances the toy match one tick with random changes and returns an independent copy.
func (w *world) next() *Snapshot {
	r := w.rng
	s := &w.snap
	s.Tick++
	s.TimeMs += 33 + uint32(r.IntN(3))
	s.Ack += uint32(r.IntN(3))
	if r.IntN(30) == 0 {
		s.Clock--
	}
	if r.IntN(2) == 0 {
		s.Self.X += float32(r.IntN(9)-4) * 0.7
		s.Self.Y += float32(r.IntN(9)-4) * 0.7
	}
	if r.IntN(10) == 0 {
		s.Self.DashLeft, s.Self.DashCd, s.Self.MoveDir = uint8(r.IntN(9)), uint16(r.IntN(181)), uint8(r.IntN(16))
	}
	if r.IntN(8) == 0 {
		s.Self.Hp, s.Self.Ammo = uint8(r.IntN(101)), uint8(r.IntN(25))
	}
	if r.IntN(20) == 0 {
		s.Self.Flags, s.Self.Score, s.Self.Streak = uint8(r.IntN(128)), uint8(r.IntN(25)), uint8(r.IntN(6))
		s.Self.ShieldDs, s.Self.OverdriveDs = uint8(r.IntN(60)), uint8(r.IntN(70))
	}
	for i := range s.Players {
		p := &s.Players[i]
		if r.IntN(3) != 0 { // most ships move every tick
			p.X = uint16(int32(p.X) + int32(r.IntN(81)-40))
			p.Y = uint16(int32(p.Y) + int32(r.IntN(81)-40))
		}
		if r.IntN(4) == 0 {
			p.Ang += uint16(r.IntN(2000)) - 1000 // may wrap around 0 / 65535
		}
		if r.IntN(25) == 0 {
			p.Hp = uint8(r.IntN(101))
		}
		if r.IntN(40) == 0 {
			p.Flags, p.Score = uint8(r.IntN(128)), uint8(r.IntN(25))
		}
	}
	if r.IntN(40) == 0 && len(s.Players) > 2 { // a player leaves (never the receiver)
		i := r.IntN(len(s.Players))
		if s.Players[i].Pid != w.self {
			s.Players = slices.Delete(s.Players, i, i+1)
		}
	}
	if r.IntN(40) == 0 && len(s.Players) < 8 { // a player (re)joins
		for pid := uint8(0); pid < 8; pid++ {
			if !slices.ContainsFunc(s.Players, func(p PlayerState) bool { return p.Pid == pid }) {
				s.Players = append(s.Players, PlayerState{Pid: pid, X: uint16(r.IntN(16000)), Y: uint16(r.IntN(9000)), Hp: 100, Flags: FlagAlive})
				slices.SortFunc(s.Players, func(a, b PlayerState) int { return int(a.Pid) - int(b.Pid) })
				break
			}
		}
	}
	if r.IntN(30) == 0 {
		s.Pickups ^= 1 << uint(r.IntN(6))
	}
	if r.IntN(25) == 0 {
		s.Mines = nil
		for i := r.IntN(4); i > 0; i-- {
			s.Mines = append(s.Mines, MineState{ID: uint8(r.IntN(200)), Pid: uint8(r.IntN(8)), X: uint16(r.IntN(16000)), Y: uint16(r.IntN(9000)), Armed: uint8(r.IntN(2))})
		}
	}
	if r.IntN(3) == 0 && s.StormR > 1600 {
		s.StormR -= uint16(r.IntN(5))
	}
	cp := *s
	cp.Players = slices.Clone(s.Players)
	cp.Mines = slices.Clone(s.Mines)
	return &cp
}

// want is what a receiver must reconstruct: everything except its own entry in Players.
func want(s *Snapshot) Snapshot {
	w := *s
	w.Players = others(s, nil)
	w.SelfPid = 0
	return w
}

func sameSnap(a, b Snapshot) bool {
	return a.Tick == b.Tick && a.TimeMs == b.TimeMs && a.Ack == b.Ack && a.Phase == b.Phase && a.Clock == b.Clock &&
		a.Self == b.Self && a.Pickups == b.Pickups && a.StormR == b.StormR &&
		slices.Equal(a.Players, b.Players) && slices.Equal(a.Mines, b.Mines)
}

func TestSnapshotRoundTripRandom(t *testing.T) {
	for _, delta := range []bool{true, false} {
		w := newWorld(1, 3)
		var enc SnapEncoder
		var dec SnapDecoder
		for i := 0; i < 3000; i++ {
			s := w.next()
			if i%500 == 250 {
				enc.Reset() // forced keyframe (match start / reconnect)
			}
			frame := enc.Encode(s, delta)
			got, err := dec.Decode(frame)
			if err != nil {
				t.Fatalf("delta=%v step %d: %v", delta, i, err)
			}
			if exp := want(s); !sameSnap(*got, exp) {
				t.Fatalf("delta=%v step %d mismatch:\n got %+v\nwant %+v", delta, i, *got, exp)
			}
		}
	}
}

func TestDeltaIsMuchSmallerThanKeyframe(t *testing.T) {
	w := newWorld(2, 3)
	var enc SnapEncoder
	first := enc.Encode(w.next(), true)
	if len(first) > 100 {
		t.Errorf("keyframe with 5 other players is %d bytes", len(first))
	}
	total := 0
	const n = 300
	for i := 0; i < n; i++ {
		total += len(enc.Encode(w.next(), true))
	}
	avg := float64(total) / n
	if avg > float64(len(first))*0.6 {
		t.Errorf("average delta %.1f B is not much smaller than the %d B keyframe", avg, len(first))
	}
	// a snapshot where nothing changed is a handful of bytes
	s := w.next()
	enc.Encode(s, true)
	again := *s
	again.Tick++
	again.TimeMs += 33
	if n := len(enc.Encode(&again, true)); n > 12 {
		t.Errorf("idle delta snapshot is %d bytes", n)
	}
	t.Logf("keyframe %d B, average delta %.1f B (random walk), JSON %d B", len(first), avg, len(EncodeSnapshotJSON(w.next())))
}

func TestSnapshotDecodeRejectsGarbage(t *testing.T) {
	var dec SnapDecoder
	w := newWorld(3, 3)
	var enc SnapEncoder
	good := enc.Encode(w.next(), true)
	for _, bad := range [][]byte{nil, {}, {BEvent}, good[:3], good[:len(good)-2], {BSnapshot, 1}} {
		if _, err := dec.Decode(bad); err == nil {
			t.Errorf("accepted %x", bad)
		}
	}
	if _, err := dec.Decode(good); err != nil {
		t.Errorf("good frame rejected after garbage: %v", err)
	}
}

// ---- golden vectors shared with the C# client (tools/cscheck) ----

type goldSelf struct {
	XBits, YBits          uint32
	DashLeft              uint8
	DashCd                uint16
	MoveDir, Hp, Ammo     uint8
	Flags, Score, Streak  uint8
	ShieldDs, OverdriveDs uint8
}

type goldSnap struct {
	Tick, TimeMs, Ack uint32
	Phase             uint8
	Clock             uint16
	Self              goldSelf
	Players           []PlayerState
	Pickups           uint32
	Mines             []MineState
	StormR            uint16
}

type goldSnapCase struct {
	Hex    string
	Expect goldSnap
}

type goldEvent struct {
	Kind, Pid, Target uint8
	ID                uint32
	XQ, YQ, AngQ      uint16
	A, B, C, Ms       uint32
}

type goldEventCase struct {
	Hex    string
	Tick   uint32
	Expect []goldEvent
}

type goldInput struct{ Buttons, Aim int }

type goldInputCase struct {
	Hex   string
	Seq   uint32
	VT    uint32
	Items []goldInput
}

type golden struct {
	SelfPid   int
	Snapshots []goldSnapCase
	Events    []goldEventCase
	Inputs    []goldInputCase
	Ping      string // hex of EncodePing(123456)
	Pong      string // hex of EncodePong(123456, 98765, true)
}

func makeGolden() golden {
	g := golden{SelfPid: 3}
	w := newWorld(7, 3)
	var enc SnapEncoder
	for i := 0; i < 160; i++ {
		s := w.next()
		if i == 80 {
			enc.Reset()
		}
		frame := enc.Encode(s, true)
		e := want(s)
		g.Snapshots = append(g.Snapshots, goldSnapCase{Hex: hex.EncodeToString(frame), Expect: goldSnap{
			Tick: e.Tick, TimeMs: e.TimeMs, Ack: e.Ack, Phase: e.Phase, Clock: e.Clock,
			Self: goldSelf{math.Float32bits(e.Self.X), math.Float32bits(e.Self.Y), e.Self.DashLeft, e.Self.DashCd, e.Self.MoveDir,
				e.Self.Hp, e.Self.Ammo, e.Self.Flags, e.Self.Score, e.Self.Streak, e.Self.ShieldDs, e.Self.OverdriveDs},
			Players: e.Players, Pickups: e.Pickups, Mines: e.Mines, StormR: e.StormR,
		}})
	}
	batches := [][]Event{
		{{Kind: EvShot, Pid: 2, ID: 300, X: 100.5, Y: 200.5, Ang: 1.5}, {Kind: EvDash, Pid: 6}},
		{{Kind: EvHit, Pid: 2, Target: 3, ID: 300, X: 10, Y: 20, A: 20, B: 1}, {Kind: EvKill, Pid: 2, Target: 3, X: 10, Y: 20, A: 1, B: 4, C: 12}},
		{{Kind: EvPickup, Pid: 1, A: 3, B: 5}, {Kind: EvStreak, Pid: 1, A: 3}, {Kind: EvBounty, Pid: 1, A: 3, Target: NoPlayer}},
		{{Kind: EvStormWarning, Ms: 10000}, {Kind: EvStormShrink, A: 6000, Ms: 20000}, {Kind: EvRoulette, Pid: 4, A: 150}},
		{{Kind: EvMinePlaced, ID: 7, Pid: 1, X: 5, Y: 6}, {Kind: EvMineArmed, ID: 7}, {Kind: EvMineExploded, ID: 7, X: 5, Y: 6}, {Kind: EvRespawn, Pid: 1, X: 150, Y: 150}},
	}
	for i, b := range batches {
		frame := EncodeEvents(uint32(5000+i), b)
		tick, evs, err := DecodeEvents(frame)
		if err != nil {
			panic(err)
		}
		c := goldEventCase{Hex: hex.EncodeToString(frame), Tick: tick}
		for _, e := range evs {
			c.Expect = append(c.Expect, goldEvent{e.Kind, e.Pid, e.Target, e.ID, QPos(e.X), QPos(e.Y), QAng(float64(e.Ang)), e.A, e.B, e.C, e.Ms})
		}
		g.Events = append(g.Events, c)
	}
	for _, in := range []*InputBundle{
		{Seq: 1, VT: 40000, N: 1, Items: [MaxBundle]InputItem{{Buttons: BtnUp | BtnFire, Aim: 12345}}},
		{Seq: 70000, VT: 1 << 28, N: 3, Items: [MaxBundle]InputItem{{Buttons: 0, Aim: 0}, {Buttons: 127, Aim: 65535}, {Buttons: BtnLeft | BtnDash, Aim: 32768}}},
	} {
		c := goldInputCase{Hex: hex.EncodeToString(EncodeInput(in)), Seq: in.Seq, VT: in.VT}
		for i := 0; i < in.N; i++ {
			c.Items = append(c.Items, goldInput{int(in.Items[i].Buttons), int(in.Items[i].Aim)})
		}
		g.Inputs = append(g.Inputs, c)
	}
	g.Ping = hex.EncodeToString(EncodePing(123456))
	g.Pong = hex.EncodeToString(EncodePong(123456, 98765, true))
	return g
}

const goldenPath = "testdata/golden.json"

// TestGolden pins the wire format. If you change the format on purpose, run
//
//	UPDATE_GOLDEN=1 go test ./proto
//
// and update client/Assets/Scripts/Net/BinaryCodec.cs to match (tools/cscheck will tell you).
func TestGolden(t *testing.T) {
	b, err := json.MarshalIndent(makeGolden(), "", " ")
	if err != nil {
		t.Fatal(err)
	}
	if os.Getenv("UPDATE_GOLDEN") != "" {
		if err := os.MkdirAll("testdata", 0o755); err != nil {
			t.Fatal(err)
		}
		if err := os.WriteFile(goldenPath, append(b, '\n'), 0o644); err != nil {
			t.Fatal(err)
		}
		t.Skip("golden file updated")
	}
	old, err := os.ReadFile(goldenPath)
	if err != nil {
		t.Fatalf("%v (run with UPDATE_GOLDEN=1 once)", err)
	}
	norm := func(s string) string { return strings.TrimSpace(strings.ReplaceAll(s, "\r\n", "\n")) }
	if norm(string(old)) != norm(string(b)) {
		t.Error("wire format changed: golden.json is out of date (UPDATE_GOLDEN=1 go test ./proto)")
	}
	// the stored frames must decode back to the stored expectations
	var g golden
	if err := json.Unmarshal(old, &g); err != nil {
		t.Fatal(err)
	}
	var dec SnapDecoder
	for i, c := range g.Snapshots {
		raw, _ := hex.DecodeString(c.Hex)
		s, err := dec.Decode(raw)
		if err != nil || s.Tick != c.Expect.Tick || math.Float32bits(s.Self.X) != c.Expect.Self.XBits || !slices.Equal(s.Players, c.Expect.Players) {
			t.Fatalf("golden snapshot %d does not decode: %v", i, err)
		}
	}
}
