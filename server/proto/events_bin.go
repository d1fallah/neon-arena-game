package proto

// EncodeEvents builds the binary event batch (type 3). Layout per docs/protocol.md 5.4.
func EncodeEvents(tick uint32, evs []Event) []byte {
	var w Writer
	w.U8(BEvent)
	w.Uvar(tick)
	n := len(evs)
	if n > 255 {
		n = 255
	}
	w.U8(uint8(n))
	for _, e := range evs[:n] {
		w.U8(e.Kind)
		switch e.Kind {
		case EvShot:
			w.U8(e.Pid)
			w.Uvar(e.ID)
			w.U16(QPos(e.X))
			w.U16(QPos(e.Y))
			w.U16(QAng(float64(e.Ang)))
		case EvHit:
			w.U8(e.Pid)
			w.U8(e.Target)
			w.Uvar(e.ID)
			w.U16(QPos(e.X))
			w.U16(QPos(e.Y))
			w.U8(uint8(e.A))
			w.U8(uint8(e.B))
		case EvKill:
			w.U8(e.Pid)
			w.U8(e.Target)
			w.U16(QPos(e.X))
			w.U16(QPos(e.Y))
			w.U8(uint8(e.A))
			w.U8(uint8(e.B))
			w.U8(uint8(e.C))
		case EvPickup:
			w.U8(e.Pid)
			w.U8(uint8(e.A))
			w.U8(uint8(e.B))
		case EvStreak:
			w.U8(e.Pid)
			w.U8(uint8(e.A))
		case EvBounty:
			w.U8(e.Pid)
			w.U8(uint8(e.A))
			w.U8(e.Target)
		case EvStormWarning:
			w.Uvar(e.Ms)
		case EvStormShrink:
			w.U16(uint16(e.A))
			w.Uvar(e.Ms)
		case EvRoulette:
			w.U8(e.Pid)
			w.U16(uint16(e.A))
		case EvMinePlaced:
			w.U8(uint8(e.ID))
			w.U8(e.Pid)
			w.U16(QPos(e.X))
			w.U16(QPos(e.Y))
		case EvMineArmed:
			w.U8(uint8(e.ID))
		case EvMineExploded:
			w.U8(uint8(e.ID))
			w.U16(QPos(e.X))
			w.U16(QPos(e.Y))
		case EvRespawn:
			w.U8(e.Pid)
			w.U16(QPos(e.X))
			w.U16(QPos(e.Y))
		case EvDash:
			w.U8(e.Pid)
		}
	}
	return w.B
}

// DecodeEvents parses a binary event batch (used by tests and the bots).
func DecodeEvents(data []byte) (tick uint32, evs []Event, err error) {
	r := Reader{B: data}
	if r.U8() != BEvent {
		return 0, nil, ErrParse
	}
	tick = r.Uvar()
	n := int(r.U8())
	for i := 0; i < n && r.Err == nil; i++ {
		e := Event{Kind: r.U8()}
		switch e.Kind {
		case EvShot:
			e.Pid, e.ID = r.U8(), r.Uvar()
			e.X, e.Y, e.Ang = DPos(r.U16()), DPos(r.U16()), float32(DAng(r.U16()))
		case EvHit:
			e.Pid, e.Target, e.ID = r.U8(), r.U8(), r.Uvar()
			e.X, e.Y = DPos(r.U16()), DPos(r.U16())
			e.A, e.B = uint32(r.U8()), uint32(r.U8())
		case EvKill:
			e.Pid, e.Target = r.U8(), r.U8()
			e.X, e.Y = DPos(r.U16()), DPos(r.U16())
			e.A, e.B, e.C = uint32(r.U8()), uint32(r.U8()), uint32(r.U8())
		case EvPickup:
			e.Pid, e.A, e.B = r.U8(), uint32(r.U8()), uint32(r.U8())
		case EvStreak:
			e.Pid, e.A = r.U8(), uint32(r.U8())
		case EvBounty:
			e.Pid, e.A, e.Target = r.U8(), uint32(r.U8()), r.U8()
		case EvStormWarning:
			e.Ms = r.Uvar()
		case EvStormShrink:
			e.A, e.Ms = uint32(r.U16()), r.Uvar()
		case EvRoulette:
			e.Pid, e.A = r.U8(), uint32(r.U16())
		case EvMinePlaced:
			e.ID, e.Pid = uint32(r.U8()), r.U8()
			e.X, e.Y = DPos(r.U16()), DPos(r.U16())
		case EvMineArmed:
			e.ID = uint32(r.U8())
		case EvMineExploded:
			e.ID = uint32(r.U8())
			e.X, e.Y = DPos(r.U16()), DPos(r.U16())
		case EvRespawn:
			e.Pid = r.U8()
			e.X, e.Y = DPos(r.U16()), DPos(r.U16())
		case EvDash:
			e.Pid = r.U8()
		default:
			return 0, nil, ErrParse
		}
		evs = append(evs, e)
	}
	return tick, evs, r.Err
}
