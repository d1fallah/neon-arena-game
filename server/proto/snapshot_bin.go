package proto

import (
	"errors"
	"slices"
)

// Binary snapshot codec with delta encoding (docs/protocol.md section 5.3).
//
// The encoder keeps the last snapshot it produced for ONE client and writes only the
// difference to it. That is sound because a WebSocket is TCP: ordered and lossless, so the
// client's decoder has seen exactly the snapshots the encoder produced, in order.
// A keyframe is simply a delta against an all-zero baseline.

const (
	sfKey     = 1 << 0
	sfMines   = 1 << 1
	sfPickups = 1 << 2
	sfStorm   = 1 << 3

	smPos    = 1 << 0
	smDash   = 1 << 1
	smVitals = 1 << 2
	smFlags  = 1 << 3
	smScore  = 1 << 4
	smPower  = 1 << 5
	smAll    = 0x3f

	pmPos   = 1 << 0
	pmAng   = 1 << 1
	pmHp    = 1 << 2
	pmFlags = 1 << 3
	pmScore = 1 << 4
	pmAll   = 0x1f
)

// ErrSnapshot is returned for malformed snapshot frames.
var ErrSnapshot = errors.New("proto: bad snapshot")

// SnapEncoder encodes snapshots for a single client.
type SnapEncoder struct {
	has   bool
	base  Snapshot // Players holds only the OTHER players, ascending pid
	spare []PlayerState
	body  Writer
}

// Reset forgets the baseline: the next snapshot is a keyframe.
func (e *SnapEncoder) Reset() { e.has = false }

func others(s *Snapshot, dst []PlayerState) []PlayerState {
	dst = dst[:0]
	for _, p := range s.Players {
		if p.Pid != s.SelfPid {
			dst = append(dst, p)
		}
	}
	return dst
}

func minesEqual(a, b []MineState) bool { return slices.Equal(a, b) }

// Encode writes s. With delta=false every snapshot is a keyframe.
func (e *SnapEncoder) Encode(s *Snapshot, delta bool) []byte {
	key := !delta || !e.has
	var zero Snapshot
	b := &e.base
	if key {
		b = &zero
	}
	cur := others(s, e.spare)

	var flags byte
	if key {
		flags |= sfKey
	}
	if key || !minesEqual(s.Mines, b.Mines) {
		flags |= sfMines
	}
	if key || s.Pickups != b.Pickups {
		flags |= sfPickups
	}
	if key || s.StormR != b.StormR {
		flags |= sfStorm
	}

	w := Writer{B: make([]byte, 0, 64+len(cur)*8)}
	w.U8(BSnapshot)
	w.U8(flags)
	w.Zz(int32(s.Tick - b.Tick))
	w.Zz(int32(s.TimeMs - b.TimeMs))
	w.Zz(int32(s.Ack - b.Ack))
	w.U8(s.Phase)
	w.Zz(int32(s.Clock) - int32(b.Clock))

	// self block
	var sm byte
	bs, ss := &b.Self, &s.Self
	if key {
		sm = smAll
	} else {
		if ss.X != bs.X || ss.Y != bs.Y {
			sm |= smPos
		}
		if ss.DashLeft != bs.DashLeft || ss.DashCd != bs.DashCd || ss.MoveDir != bs.MoveDir {
			sm |= smDash
		}
		if ss.Hp != bs.Hp || ss.Ammo != bs.Ammo {
			sm |= smVitals
		}
		if ss.Flags != bs.Flags {
			sm |= smFlags
		}
		if ss.Score != bs.Score || ss.Streak != bs.Streak {
			sm |= smScore
		}
		if ss.ShieldDs != bs.ShieldDs || ss.OverdriveDs != bs.OverdriveDs {
			sm |= smPower
		}
	}
	w.U8(sm)
	if sm&smPos != 0 {
		w.F32(ss.X)
		w.F32(ss.Y)
	}
	if sm&smDash != 0 {
		w.U8(ss.DashLeft)
		w.Uvar(uint32(ss.DashCd))
		w.U8(ss.MoveDir)
	}
	if sm&smVitals != 0 {
		w.U8(ss.Hp)
		w.U8(ss.Ammo)
	}
	if sm&smFlags != 0 {
		w.U8(ss.Flags)
	}
	if sm&smScore != 0 {
		w.U8(ss.Score)
		w.U8(ss.Streak)
	}
	if sm&smPower != 0 {
		w.U8(ss.ShieldDs)
		w.U8(ss.OverdriveDs)
	}

	// other players: merge-walk two ascending lists
	body := &e.body
	body.B = body.B[:0]
	n, bi := 0, 0
	var removed [MaxPlayersWire]uint8
	nr := 0
	for ci := 0; ci < len(cur) || bi < len(b.Players); {
		switch {
		case bi >= len(b.Players) || (ci < len(cur) && cur[ci].Pid < b.Players[bi].Pid):
			writePlayer(body, &cur[ci], &PlayerState{Pid: cur[ci].Pid}, pmAll)
			n++
			ci++
		case ci >= len(cur) || b.Players[bi].Pid < cur[ci].Pid:
			if nr < len(removed) {
				removed[nr] = b.Players[bi].Pid
				nr++
			}
			bi++
		default:
			if m := playerMask(&cur[ci], &b.Players[bi]); m != 0 {
				writePlayer(body, &cur[ci], &b.Players[bi], m)
				n++
			}
			ci++
			bi++
		}
	}
	w.Uvar(uint32(n))
	w.B = append(w.B, body.B...)
	w.Uvar(uint32(nr))
	for i := 0; i < nr; i++ {
		w.U8(removed[i])
	}

	if flags&sfPickups != 0 {
		w.Uvar(s.Pickups)
	}
	if flags&sfMines != 0 {
		w.Uvar(uint32(len(s.Mines)))
		for _, m := range s.Mines {
			w.U8(m.ID)
			w.U8(m.Pid)
			w.U16(m.X)
			w.U16(m.Y)
			w.U8(m.Armed)
		}
	}
	if flags&sfStorm != 0 {
		w.Zz(int32(s.StormR) - int32(b.StormR))
	}

	// the baseline for the next snapshot is exactly what the client now holds
	e.spare, e.base.Players = e.base.Players, cur
	e.base.Tick, e.base.TimeMs, e.base.Ack, e.base.Phase, e.base.Clock = s.Tick, s.TimeMs, s.Ack, s.Phase, s.Clock
	e.base.Self, e.base.Pickups, e.base.StormR = s.Self, s.Pickups, s.StormR
	e.base.Mines = append(e.base.Mines[:0], s.Mines...)
	e.has = true
	return w.B
}

// MaxPlayersWire bounds the number of players in one snapshot.
const MaxPlayersWire = 16

func playerMask(c, b *PlayerState) byte {
	var m byte
	if c.X != b.X || c.Y != b.Y {
		m |= pmPos
	}
	if c.Ang != b.Ang {
		m |= pmAng
	}
	if c.Hp != b.Hp {
		m |= pmHp
	}
	if c.Flags != b.Flags {
		m |= pmFlags
	}
	if c.Score != b.Score {
		m |= pmScore
	}
	return m
}

func writePlayer(w *Writer, c, b *PlayerState, m byte) {
	w.U8(c.Pid)
	w.U8(m)
	if m&pmPos != 0 {
		w.Zz(int32(c.X) - int32(b.X))
		w.Zz(int32(c.Y) - int32(b.Y))
	}
	if m&pmAng != 0 {
		w.Zz(int32(int16(c.Ang - b.Ang))) // wrap-around difference
	}
	if m&pmHp != 0 {
		w.U8(c.Hp)
	}
	if m&pmFlags != 0 {
		w.U8(c.Flags)
	}
	if m&pmScore != 0 {
		w.U8(c.Score)
	}
}

// SnapDecoder rebuilds snapshots on the receiving side (the bots, tests, and the C# port).
type SnapDecoder struct{ base Snapshot }

// Decode parses one snapshot frame. The result holds the other players only (the receiver's
// own ship is in Self). The returned snapshot is the decoder's baseline: do not modify it.
func (d *SnapDecoder) Decode(data []byte) (*Snapshot, error) {
	r := Reader{B: data}
	if r.U8() != BSnapshot {
		return nil, ErrSnapshot
	}
	flags := r.U8()
	b := d.base
	if flags&sfKey != 0 {
		b = Snapshot{}
	}
	s := Snapshot{Phase: 0}
	s.Tick = b.Tick + uint32(r.Zz())
	s.TimeMs = b.TimeMs + uint32(r.Zz())
	s.Ack = b.Ack + uint32(r.Zz())
	s.Phase = r.U8()
	s.Clock = uint16(int32(b.Clock) + r.Zz())

	s.Self = b.Self
	sm := r.U8()
	if sm&smPos != 0 {
		s.Self.X, s.Self.Y = r.F32(), r.F32()
	}
	if sm&smDash != 0 {
		s.Self.DashLeft, s.Self.DashCd, s.Self.MoveDir = r.U8(), uint16(r.Uvar()), r.U8()
	}
	if sm&smVitals != 0 {
		s.Self.Hp, s.Self.Ammo = r.U8(), r.U8()
	}
	if sm&smFlags != 0 {
		s.Self.Flags = r.U8()
	}
	if sm&smScore != 0 {
		s.Self.Score, s.Self.Streak = r.U8(), r.U8()
	}
	if sm&smPower != 0 {
		s.Self.ShieldDs, s.Self.OverdriveDs = r.U8(), r.U8()
	}

	players := slices.Clone(b.Players)
	n := int(r.Uvar())
	if n > MaxPlayersWire {
		return nil, ErrSnapshot
	}
	for i := 0; i < n && r.Err == nil; i++ {
		pid, m := r.U8(), r.U8()
		idx := slices.IndexFunc(players, func(p PlayerState) bool { return p.Pid == pid })
		if idx < 0 {
			players = append(players, PlayerState{Pid: pid})
			idx = len(players) - 1
		}
		p := &players[idx]
		if m&pmPos != 0 {
			p.X = uint16(int32(p.X) + r.Zz())
			p.Y = uint16(int32(p.Y) + r.Zz())
		}
		if m&pmAng != 0 {
			p.Ang += uint16(int16(r.Zz()))
		}
		if m&pmHp != 0 {
			p.Hp = r.U8()
		}
		if m&pmFlags != 0 {
			p.Flags = r.U8()
		}
		if m&pmScore != 0 {
			p.Score = r.U8()
		}
	}
	nr := int(r.Uvar())
	if nr > MaxPlayersWire {
		return nil, ErrSnapshot
	}
	for i := 0; i < nr && r.Err == nil; i++ {
		pid := r.U8()
		players = slices.DeleteFunc(players, func(p PlayerState) bool { return p.Pid == pid })
	}
	slices.SortFunc(players, func(a, b PlayerState) int { return int(a.Pid) - int(b.Pid) })
	s.Players = players

	s.Pickups, s.Mines, s.StormR = b.Pickups, b.Mines, b.StormR
	if flags&sfPickups != 0 {
		s.Pickups = r.Uvar()
	}
	if flags&sfMines != 0 {
		m := int(r.Uvar())
		if m > 255 {
			return nil, ErrSnapshot
		}
		s.Mines = make([]MineState, 0, m)
		for i := 0; i < m && r.Err == nil; i++ {
			s.Mines = append(s.Mines, MineState{ID: r.U8(), Pid: r.U8(), X: r.U16(), Y: r.U16(), Armed: r.U8()})
		}
	}
	if flags&sfStorm != 0 {
		s.StormR = uint16(int32(b.StormR) + r.Zz())
	}
	if r.Err != nil {
		return nil, r.Err
	}
	d.base = s
	return &s, nil
}
