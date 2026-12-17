package main

import (
	"context"
	"encoding/json"
	"fmt"
	"math"
	"math/rand/v2"
	"sync"
	"sync/atomic"
	"time"

	"github.com/coder/websocket"

	"neonarena/server/proto"
)

// bot is one fake player.
type bot struct {
	idx      int
	name     string
	cfg      *config
	host     bool
	expected int // players in this bot's room

	conn   *websocket.Conn
	cancel context.CancelFunc
	t0     time.Time
	stBase int64 // server time at welcome minus local ms since t0

	codeCh chan string
	phase  atomic.Int32
	rng    *rand.Rand

	// read-loop state
	dec        proto.SnapDecoder
	lastAck    uint32
	players    int
	allReady   bool
	meReady    bool
	lastStart  time.Time
	myPid      int
	seq        atomic.Uint32
	connected  atomic.Bool
	dead       atomic.Bool
	closedByUs atomic.Bool

	// metrics
	snaps, snapBytes, bytesIn, msgsIn, bytesOut, matchEnds, dropped atomic.Uint64
	decodeErrs, ackRegress, badPos                                  atomic.Uint64
	rttMu                                                           sync.Mutex
	rtts                                                            []float64
	pingSent                                                        atomic.Int64
}

func newBot(idx int, cfg *config) *bot {
	return &bot{
		idx: idx, cfg: cfg, name: fmt.Sprintf("Bot%03d", idx),
		codeCh: make(chan string, 1), rng: rand.New(rand.NewPCG(uint64(idx)+1, 0xC0FFEE)),
	}
}

func (b *bot) nowLocal() uint32 { return uint32(time.Since(b.t0).Milliseconds()) }

// serverNow is the bot's estimate of the server clock (welcome time plus elapsed time).
func (b *bot) serverNow() uint32 { return uint32(b.stBase + time.Since(b.t0).Milliseconds()) }

func (b *bot) connect(ctx context.Context) error {
	q := "proto=json"
	if b.cfg.binary {
		q = "proto=binary"
		if !b.cfg.delta {
			q += "&delta=0"
		}
	}
	dctx, cancel := context.WithTimeout(ctx, 15*time.Second)
	defer cancel()
	conn, _, err := websocket.Dial(dctx, b.cfg.wsBase+"/ws?"+q, nil)
	if err != nil {
		return err
	}
	conn.SetReadLimit(1 << 16)
	b.conn = conn
	b.t0 = time.Now()
	bctx, bcancel := context.WithCancel(ctx)
	b.cancel = bcancel
	b.connected.Store(true)
	go b.readLoop(bctx)
	go b.inputLoop(bctx)
	go b.pingLoop(bctx)
	return nil
}

func (b *bot) close() {
	b.closedByUs.Store(true)
	if b.cancel != nil {
		b.cancel()
	}
	if b.conn != nil {
		b.conn.CloseNow()
	}
}

func (b *bot) write(typ websocket.MessageType, data []byte) {
	if b.conn == nil || b.dead.Load() {
		return
	}
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	if err := b.conn.Write(ctx, typ, data); err != nil {
		b.markDead()
		return
	}
	b.bytesOut.Add(uint64(len(data)))
}

func (b *bot) markDead() {
	if b.dead.CompareAndSwap(false, true) && !b.closedByUs.Load() {
		b.dropped.Add(1)
	}
}

func (b *bot) sendJSON(v any) {
	d, _ := json.Marshal(v)
	b.write(websocket.MessageText, d)
}

// ---- receiving ----

type jsonSnap struct {
	Ack  uint32 `json:"ack"`
	Self struct {
		X, Y float32
	} `json:"self"`
	Phase uint8 `json:"phase"`
}

func (b *bot) readLoop(ctx context.Context) {
	for {
		_, data, err := b.conn.Read(ctx)
		if err != nil {
			b.markDead()
			return
		}
		b.bytesIn.Add(uint64(len(data)))
		b.msgsIn.Add(1)
		if len(data) == 0 {
			continue
		}
		if data[0] == '{' {
			b.onJSON(data)
			continue
		}
		switch data[0] {
		case proto.BSnapshot:
			s, err := b.dec.Decode(data)
			if err != nil {
				b.decodeErrs.Add(1)
				continue
			}
			b.snapBytes.Add(uint64(len(data)))
			b.onSnapshot(s.Ack, s.Self.X, s.Self.Y, s.Phase)
		case proto.BEvent:
			if _, _, err := proto.DecodeEvents(data); err != nil {
				b.decodeErrs.Add(1)
			}
		case proto.BPing:
			if m, err := proto.ParseClient(data); err == nil {
				b.write(websocket.MessageBinary, proto.EncodePong(m.(*proto.PingMsg).T, 0, false))
			}
		case proto.BPong:
			if _, err := proto.ParseClient(data); err == nil {
				b.onPong()
			}
		}
	}
}

func (b *bot) onSnapshot(ack uint32, x, y float32, phase uint8) {
	b.snaps.Add(1)
	b.phase.Store(int32(phase))
	if ack < b.lastAck {
		b.ackRegress.Add(1)
	}
	b.lastAck = ack
	if x < 0 || y < 0 || x > 1600 || y > 900 || math.IsNaN(float64(x)) || math.IsNaN(float64(y)) {
		b.badPos.Add(1)
	}
}

func (b *bot) onJSON(data []byte) {
	var m struct {
		Type    string `json:"type"`
		Room    string `json:"room"`
		Token   string `json:"token"`
		ST      uint32 `json:"st"`
		T       uint32 `json:"t"`
		Pid     int    `json:"pid"`
		Phase   int    `json:"phase"`
		Players []struct {
			Ready     bool `json:"ready"`
			Connected bool `json:"connected"`
		} `json:"players"`
	}
	if json.Unmarshal(data, &m) != nil {
		return
	}
	switch m.Type {
	case "welcome":
		b.stBase = int64(m.ST) - time.Since(b.t0).Milliseconds()
	case "room_created":
		select {
		case b.codeCh <- m.Room:
		default:
		}
	case "room_joined":
		b.myPid = m.Pid
		b.sendJSON(map[string]any{"type": "ready", "ready": true})
		b.meReady = true
	case "match_start":
		b.lastAck = 0
		b.phase.Store(proto.PhaseCountdown)
	case "match_end":
		b.matchEnds.Add(1)
		b.phase.Store(proto.PhaseEnded)
	case "player_list":
		b.onList(m.Phase, len(m.Players), func() bool {
			for _, p := range m.Players {
				if !p.Ready {
					return false
				}
			}
			return true
		}())
	case "ping":
		if b.cfg.binary {
			b.write(websocket.MessageBinary, proto.EncodePong(m.T, 0, false))
		} else {
			b.sendJSON(map[string]any{"type": "pong", "t": m.T})
		}
	case "pong":
		b.onPong()
	case "snapshot":
		var s jsonSnap
		if json.Unmarshal(data, &s) != nil {
			b.decodeErrs.Add(1)
			return
		}
		b.snapBytes.Add(uint64(len(data)))
		b.onSnapshot(s.Ack, s.Self.X, s.Self.Y, s.Phase)
	case "event":
	case "error":
		if b.cfg.verbose {
			fmt.Printf("bot %d: server error: %s\n", b.idx, data)
		}
	}
}

// onList keeps the room cycling: ready up in the lobby, and the host starts when everybody is ready.
func (b *bot) onList(phase, n int, all bool) {
	if phase == proto.PhaseLobby && b.phase.Load() != proto.PhasePlaying {
		b.phase.Store(proto.PhaseLobby)
		if !b.meReady {
			b.sendJSON(map[string]any{"type": "ready", "ready": true})
			b.meReady = true
		}
		if b.host && all && n == b.expected && time.Since(b.lastStart) > time.Second {
			b.lastStart = time.Now()
			b.sendJSON(map[string]any{"type": "start"})
		}
	}
	if phase != proto.PhaseLobby {
		b.meReady = false // the server clears ready flags when the match ends
	}
}

func (b *bot) addRTT(ms float64) {
	b.rttMu.Lock()
	b.rtts = append(b.rtts, ms)
	b.rttMu.Unlock()
}

func (b *bot) resetRTT() {
	b.rttMu.Lock()
	b.rtts = b.rtts[:0]
	b.rttMu.Unlock()
}

// ---- sending ----

func (b *bot) pingLoop(ctx context.Context) {
	tk := time.NewTicker(time.Second)
	defer tk.Stop()
	for {
		select {
		case <-ctx.Done():
			return
		case <-tk.C:
			t := b.nowLocal()
			b.pingSent.Store(nanotime())
			if b.cfg.binary {
				b.write(websocket.MessageBinary, proto.EncodePing(t))
			} else {
				b.sendJSON(map[string]any{"type": "ping", "t": t})
			}
		}
	}
}

// inputLoop sends random inputs at 60 Hz while the match is playing.
func (b *bot) inputLoop(ctx context.Context) {
	tk := time.NewTicker(time.Second / 60)
	defer tk.Stop()
	var (
		dir      uint8
		dirUntil time.Time
		fire     bool
		fireTill time.Time
		aim      = uint16(b.rng.IntN(65536))
	)
	dirs := []uint8{0, proto.BtnUp, proto.BtnDown, proto.BtnLeft, proto.BtnRight,
		proto.BtnUp | proto.BtnRight, proto.BtnUp | proto.BtnLeft, proto.BtnDown | proto.BtnRight, proto.BtnDown | proto.BtnLeft}
	for {
		select {
		case <-ctx.Done():
			return
		case now := <-tk.C:
			if b.phase.Load() != proto.PhasePlaying || b.dead.Load() {
				continue
			}
			if now.After(dirUntil) {
				dir = dirs[b.rng.IntN(len(dirs))]
				dirUntil = now.Add(time.Duration(400+b.rng.IntN(800)) * time.Millisecond)
			}
			if now.After(fireTill) {
				fire = b.rng.IntN(10) < 7
				fireTill = now.Add(time.Duration(300+b.rng.IntN(600)) * time.Millisecond)
			}
			aim += uint16(b.rng.IntN(6000)) - 3000
			btn := dir
			if fire {
				btn |= proto.BtnFire
			}
			if dir != 0 && b.rng.IntN(90) == 0 {
				btn |= proto.BtnDash
			}
			if b.rng.IntN(300) == 0 {
				btn |= proto.BtnMine
			}
			seq := b.seq.Add(1)
			in := &proto.InputBundle{Seq: seq, VT: b.serverNow() - 100, N: 1}
			in.Items[0] = proto.InputItem{Buttons: btn, Aim: aim}
			if b.cfg.binary {
				b.write(websocket.MessageBinary, proto.EncodeInput(in))
			} else {
				b.sendJSON(map[string]any{"type": "input", "seq": seq, "buttons": btn, "aim": aim, "vt": in.VT})
			}
		}
	}
}

// onPong records the RTT of the last ping with the high-resolution clock.
func (b *bot) onPong() {
	if s := b.pingSent.Load(); s != 0 {
		b.addRTT(float64(nanotime()-s) / 1e6)
	}
}
