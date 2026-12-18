package proto

import (
	"math"
	"testing"
)

func TestVarintZigzagRoundTrip(t *testing.T) {
	var w Writer
	us := []uint32{0, 1, 127, 128, 300, 16383, 16384, 1 << 21, 1 << 28, math.MaxUint32}
	zs := []int32{0, 1, -1, 63, -64, 64, 1000, -1000, math.MaxInt32, math.MinInt32}
	for _, u := range us {
		w.Uvar(u)
	}
	for _, z := range zs {
		w.Zz(z)
	}
	w.F32(-12.375)
	w.U16(0xBEEF)
	r := Reader{B: w.B}
	for _, u := range us {
		if got := r.Uvar(); got != u {
			t.Errorf("uvar %d -> %d", u, got)
		}
	}
	for _, z := range zs {
		if got := r.Zz(); got != z {
			t.Errorf("zz %d -> %d", z, got)
		}
	}
	if r.F32() != -12.375 || r.U16() != 0xBEEF || r.Err != nil || r.Remaining() != 0 {
		t.Errorf("tail: err=%v rem=%d", r.Err, r.Remaining())
	}
	// short buffer and overlong varint
	s := Reader{B: []byte{0x80}}
	s.Uvar()
	if s.Err == nil {
		t.Error("truncated varint must fail")
	}
	o := Reader{B: []byte{0x80, 0x80, 0x80, 0x80, 0x80, 0x01}}
	o.Uvar()
	if o.Err == nil {
		t.Error("6-byte varint must fail")
	}
}

func TestZigzagSizes(t *testing.T) {
	var w Writer
	w.Zz(-1)
	w.Zz(63)
	w.Zz(-64)
	if len(w.B) != 3 {
		t.Errorf("small deltas must take 1 byte each, got %d", len(w.B))
	}
}

func TestQuantization(t *testing.T) {
	for _, v := range []float32{0, 0.04, 0.05, 123.456, 1599.95, 1600} {
		got := DPos(QPos(v))
		if math.Abs(float64(got-v)) > 0.051 {
			t.Errorf("pos %v -> %v", v, got)
		}
	}
	if QPos(-5) != 0 || QPos(1e9) != 65535 {
		t.Error("QPos must clamp")
	}
	for _, a := range []float64{0, 1, math.Pi, 6.2, -1} {
		got := DAng(QAng(a))
		want := math.Mod(a+2*math.Pi, 2*math.Pi)
		if d := math.Abs(got - want); d > 0.0002 && d < 2*math.Pi-0.0002 {
			t.Errorf("angle %v -> %v", a, got)
		}
	}
}

func TestParseClientBinaryAndJSON(t *testing.T) {
	in := &InputBundle{Seq: 70000, VT: 123456, N: 2}
	in.Items[0] = InputItem{Buttons: BtnUp | BtnFire, Aim: 40000}
	in.Items[1] = InputItem{Buttons: BtnLeft, Aim: 1}
	b := EncodeInput(in)
	if len(b) != 1+3+3+1+6 {
		t.Errorf("input size %d", len(b))
	}
	got, err := ParseClient(b)
	if err != nil {
		t.Fatal(err)
	}
	g := got.(*InputBundle)
	if g.Seq != in.Seq || g.VT != in.VT || g.N != 2 || g.Items[0] != in.Items[0] || g.Items[1] != in.Items[1] {
		t.Errorf("round trip: %+v", g)
	}

	m, err := ParseClient([]byte(`{"type":"input","seq":9,"buttons":17,"aim":300,"vt":55}`))
	if err != nil || m.(*InputBundle).Seq != 9 || m.(*InputBundle).Items[0].Buttons != 17 {
		t.Errorf("json input: %v %v", m, err)
	}
	if p, _ := ParseClient(EncodePing(77)); p.(*PingMsg).T != 77 {
		t.Error("binary ping")
	}
	if p, _ := ParseClient(EncodePong(5, 9000, true)); p.(*PongMsg).ST != 9000 {
		t.Error("binary pong with st")
	}
	if p, _ := ParseClient(EncodePong(5, 0, false)); p.(*PongMsg).T != 5 {
		t.Error("binary pong without st")
	}
	for _, bad := range [][]byte{nil, {}, {0x7f}, {BInput, 1, 1, 9}, {BInput, 1, 1, 0}, []byte(`{"type":"nope"}`), []byte(`{`), []byte(`[1]`)} {
		if _, err := ParseClient(bad); err == nil {
			t.Errorf("accepted garbage %q", bad)
		}
	}
}

func TestEventsRoundTrip(t *testing.T) {
	evs := []Event{
		{Kind: EvShot, Pid: 2, ID: 300, X: 100.5, Y: 200.5, Ang: 1.5},
		{Kind: EvHit, Pid: 2, Target: 3, ID: 300, X: 10, Y: 20, A: 20, B: 1},
		{Kind: EvKill, Pid: 2, Target: 3, X: 10, Y: 20, A: 1, B: 4, C: 12},
		{Kind: EvPickup, Pid: 1, A: 3, B: 5},
		{Kind: EvStreak, Pid: 1, A: 3},
		{Kind: EvBounty, Pid: 1, A: 3, Target: NoPlayer},
		{Kind: EvStormWarning, Ms: 10000},
		{Kind: EvStormShrink, A: 6000, Ms: 20000},
		{Kind: EvRoulette, Pid: 4, A: 150},
		{Kind: EvMinePlaced, ID: 7, Pid: 1, X: 5, Y: 6},
		{Kind: EvMineArmed, ID: 7},
		{Kind: EvMineExploded, ID: 7, X: 5, Y: 6},
		{Kind: EvRespawn, Pid: 1, X: 150, Y: 150},
		{Kind: EvDash, Pid: 6},
	}
	tick, got, err := DecodeEvents(EncodeEvents(4242, evs))
	if err != nil || tick != 4242 || len(got) != len(evs) {
		t.Fatalf("decode: tick=%d n=%d err=%v", tick, len(got), err)
	}
	for i, e := range evs {
		g := got[i]
		if g.Kind != e.Kind || g.Pid != e.Pid || g.Target != e.Target || g.ID != e.ID || g.A != e.A || g.B != e.B || g.C != e.C || g.Ms != e.Ms {
			t.Errorf("event %d: %+v != %+v", i, g, e)
		}
		if math.Abs(float64(g.X-e.X)) > 0.06 || math.Abs(float64(g.Y-e.Y)) > 0.06 {
			t.Errorf("event %d position: %+v != %+v", i, g, e)
		}
	}
	if len(EncodeEvents(1, evs[:1])) > 14 {
		t.Errorf("shot event should be tiny, got %d bytes", len(EncodeEvents(1, evs[:1])))
	}
}
