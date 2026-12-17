package proto

import "encoding/json"

// JSON representations of snapshots and events (docs/protocol.md section 6).

type selfJSON struct {
	X           float32 `json:"x"`
	Y           float32 `json:"y"`
	DashLeft    uint8   `json:"dashLeft"`
	DashCd      uint16  `json:"dashCd"`
	MoveDir     uint8   `json:"moveDir"`
	Hp          uint8   `json:"hp"`
	Ammo        uint8   `json:"ammo"`
	Flags       uint8   `json:"flags"`
	Score       uint8   `json:"score"`
	Streak      uint8   `json:"streak"`
	ShieldDs    uint8   `json:"shieldDs"`
	OverdriveDs uint8   `json:"overdriveDs"`
}

type playerJSON struct {
	Pid   uint8   `json:"pid"`
	X     float32 `json:"x"`
	Y     float32 `json:"y"`
	Ang   float64 `json:"ang"`
	Hp    uint8   `json:"hp"`
	Flags uint8   `json:"flags"`
	Score uint8   `json:"score"`
}

type mineJSON struct {
	ID    uint8   `json:"id"`
	Pid   uint8   `json:"pid"`
	X     float32 `json:"x"`
	Y     float32 `json:"y"`
	Armed uint8   `json:"armed"`
}

type snapshotJSON struct {
	Type    string       `json:"type"`
	Tick    uint32       `json:"tick"`
	TimeMs  uint32       `json:"timeMs"`
	Ack     uint32       `json:"ack"`
	Phase   uint8        `json:"phase"`
	Clock   uint16       `json:"clock"`
	Self    selfJSON     `json:"self"`
	Players []playerJSON `json:"players"`
	Pickups uint32       `json:"pickups"`
	Mines   []mineJSON   `json:"mines"`
	StormR  float32      `json:"stormR"`
}

// EncodeSnapshotJSON encodes a full JSON snapshot for the receiver s.SelfPid.
func EncodeSnapshotJSON(s *Snapshot) []byte {
	o := snapshotJSON{
		Type: TSnapshot, Tick: s.Tick, TimeMs: s.TimeMs, Ack: s.Ack, Phase: s.Phase, Clock: s.Clock,
		Self: selfJSON{
			X: s.Self.X, Y: s.Self.Y, DashLeft: s.Self.DashLeft, DashCd: s.Self.DashCd, MoveDir: s.Self.MoveDir,
			Hp: s.Self.Hp, Ammo: s.Self.Ammo, Flags: s.Self.Flags, Score: s.Self.Score, Streak: s.Self.Streak,
			ShieldDs: s.Self.ShieldDs, OverdriveDs: s.Self.OverdriveDs,
		},
		Players: make([]playerJSON, 0, len(s.Players)),
		Pickups: s.Pickups,
		Mines:   make([]mineJSON, 0, len(s.Mines)),
		StormR:  DPos(s.StormR),
	}
	for _, p := range s.Players {
		if p.Pid == s.SelfPid {
			continue
		}
		o.Players = append(o.Players, playerJSON{Pid: p.Pid, X: DPos(p.X), Y: DPos(p.Y), Ang: DAng(p.Ang), Hp: p.Hp, Flags: p.Flags, Score: p.Score})
	}
	for _, m := range s.Mines {
		o.Mines = append(o.Mines, mineJSON{ID: m.ID, Pid: m.Pid, X: DPos(m.X), Y: DPos(m.Y), Armed: m.Armed})
	}
	b, _ := json.Marshal(&o)
	return b
}

var eventNames = map[uint8]string{
	EvShot: "shot", EvHit: "hit", EvKill: "kill", EvPickup: "pickup", EvStreak: "streak",
	EvBounty: "bounty", EvStormWarning: "storm_warning", EvStormShrink: "storm_shrink",
	EvRoulette: "roulette", EvMinePlaced: "mine_placed", EvMineArmed: "mine_armed",
	EvMineExploded: "mine_exploded", EvRespawn: "respawn", EvDash: "dash",
}

// EventName returns the JSON kind string for an event code.
func EventName(kind uint8) string { return eventNames[kind] }

type eventJSON struct {
	Kind   string  `json:"kind"`
	Pid    uint8   `json:"pid"`
	Target uint8   `json:"target"`
	ID     uint32  `json:"id"`
	X      float32 `json:"x"`
	Y      float32 `json:"y"`
	Ang    float32 `json:"ang"`
	A      uint32  `json:"a"`
	B      uint32  `json:"b"`
	C      uint32  `json:"c"`
	Ms     uint32  `json:"ms"`
}

type eventsMsgJSON struct {
	Type   string      `json:"type"`
	Tick   uint32      `json:"tick"`
	Events []eventJSON `json:"events"`
}

// EventsFrame builds a frame carrying an event batch in every format the server speaks.
func EventsFrame(tick uint32, evs []Event) *Frame {
	return &Frame{JSON: EventsJSON(tick, evs), Bin: EncodeEvents(tick, evs)}
}

// EventsJSON encodes an event batch as JSON.
func EventsJSON(tick uint32, evs []Event) []byte {
	o := eventsMsgJSON{Type: TEvent, Tick: tick, Events: make([]eventJSON, len(evs))}
	for i, e := range evs {
		o.Events[i] = eventJSON{Kind: EventName(e.Kind), Pid: e.Pid, Target: e.Target, ID: e.ID, X: e.X, Y: e.Y, Ang: e.Ang, A: e.A, B: e.B, C: e.C, Ms: e.Ms}
	}
	b, _ := json.Marshal(&o)
	return b
}
