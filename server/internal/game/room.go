// Package game holds the rooms: one goroutine per room owns all of its state,
// everything else talks to it through the inbox.
package game

import (
	"strings"
	"sync"
	"sync/atomic"
	"time"

	"neonarena/server/proto"
)

// MaxPlayers is the room capacity (pid is 0..7).
const MaxPlayers = 8

// Config is the room configuration shared by all rooms.
type Config struct {
	TickRate       int
	AllowSolo      bool          // allow a match with one player (testing)
	MaskIPs        bool          // mask IPs in player_list
	RoomTTL        time.Duration // an empty room is removed after this long
	ReconnectGrace time.Duration // a disconnected player's slot is held this long
	LagComp        bool          // rewind targets for hit detection
	ListEvery      time.Duration // player_list refresh period
	Seed           int64         // 0 = random
	// Timing overrides for tests (zero = defaults from protocol.md).
	CountdownSec int
	EndedSec     int
	TimeLimitSec int
	WinScore     int
}

func (c *Config) defaults() {
	if c.TickRate <= 0 {
		c.TickRate = 30
	}
	if c.RoomTTL <= 0 {
		c.RoomTTL = 3 * time.Minute
	}
	if c.ReconnectGrace <= 0 {
		c.ReconnectGrace = 30 * time.Second
	}
	if c.ListEvery <= 0 {
		c.ListEvery = 2 * time.Second
	}
	if c.CountdownSec <= 0 {
		c.CountdownSec = 3
	}
	if c.EndedSec <= 0 {
		c.EndedSec = 10
	}
	if c.TimeLimitSec <= 0 {
		c.TimeLimitSec = 300
	}
	if c.WinScore <= 0 {
		c.WinScore = 20
	}
}

// Player is a slot in a room.
type Player struct {
	Pid   int
	Peer  Peer
	Name  string
	Ready bool
	Host  bool
	sh    *ship // gameplay state, nil in the lobby
}

// JoinResult is the synchronous answer to Join.
type JoinResult struct {
	Pid  int
	Host bool
	Mode string
	Err  string // proto.Err* code, empty on success
	Msg  string
}

// Room is one lobby/match. Create with NewRoom.
type Room struct {
	Code string
	cfg  Config

	inbox chan any
	done  chan struct{}
	once  sync.Once
	// onClose is called from the room goroutine just before it stops.
	onClose func(*Room)
	// clock returns server time in ms (replaced in tests).
	clock func() uint32

	// ---- owned by the room goroutine ----
	players    [MaxPlayers]*Player
	mode       string
	phase      uint8
	emptySince time.Time
	lastList   time.Time
	m          *match // non-nil while a match exists (countdown..ended)

	// ---- readable from anywhere ----
	nPlayers   atomic.Int32
	nConnected atomic.Int32
	phaseAtom  atomic.Int32
}

type (
	joinMsg struct {
		peer  Peer
		name  string
		reply chan JoinResult
	}
	leaveMsg  struct{ peer Peer }
	resyncMsg struct{ peer Peer }
	readyMsg  struct {
		peer  Peer
		ready bool
	}
	settingsMsg struct {
		peer Peer
		mode string
	}
	startMsg struct{ peer Peer }
	inputMsg struct {
		peer Peer
		in   proto.InputBundle
		at   time.Time
	}
	dropMsg struct{ peer Peer }
)

// NewRoom creates a room and starts its goroutine.
func NewRoom(code string, cfg Config, mode string, onClose func(*Room)) *Room {
	r := newRoom(code, cfg, mode, onClose)
	go r.run()
	return r
}

// newRoom builds a room without starting its goroutine (tests drive handle/tick directly).
func newRoom(code string, cfg Config, mode string, onClose func(*Room)) *Room {
	cfg.defaults()
	return &Room{
		Code: code, cfg: cfg, mode: mode, onClose: onClose, clock: NowMs,
		inbox: make(chan any, 4096), done: make(chan struct{}),
		emptySince: time.Now(),
	}
}

func (r *Room) nowMs() uint32 { return r.clock() }

// ValidMode reports whether the mode is playable, and the error code if not.
func ValidMode(mode string) (ok bool, code string) {
	switch mode {
	case proto.ModeFFA, proto.ModeLagRoulette:
		return true, ""
	case "teams", "koth":
		return false, proto.ErrModeUnsupported
	}
	return false, proto.ErrBadMessage
}

// ---- public API (safe from any goroutine) ----

// Join adds the peer to the room and waits for the answer.
func (r *Room) Join(p Peer, name string) JoinResult {
	reply := make(chan JoinResult, 1)
	select {
	case r.inbox <- joinMsg{p, name, reply}:
	case <-r.done:
		return JoinResult{Err: proto.ErrRoomNotFound, Msg: "room no longer exists"}
	}
	select {
	case res := <-reply:
		return res
	case <-r.done:
		return JoinResult{Err: proto.ErrRoomNotFound, Msg: "room no longer exists"}
	}
}

func (r *Room) post(m any) {
	select {
	case r.inbox <- m:
	case <-r.done:
	}
}

func (r *Room) Leave(p Peer)             { r.post(leaveMsg{p}) }
func (r *Room) Resync(p Peer)            { r.post(resyncMsg{p}) }
func (r *Room) Dropped(p Peer)           { r.post(dropMsg{p}) }
func (r *Room) SetReady(p Peer, v bool)  { r.post(readyMsg{p, v}) }
func (r *Room) SetMode(p Peer, m string) { r.post(settingsMsg{p, m}) }
func (r *Room) Start(p Peer)             { r.post(startMsg{p}) }
func (r *Room) Close()                   { r.once.Do(func() { close(r.done) }) }
func (r *Room) Done() <-chan struct{}    { return r.done }
func (r *Room) Players() (total, connected int) {
	return int(r.nPlayers.Load()), int(r.nConnected.Load())
}
func (r *Room) Phase() int { return int(r.phaseAtom.Load()) }

// Input queues an input bundle. It never blocks: if the room is overloaded the
// input is dropped (the sender keeps sending, the server stays responsive).
func (r *Room) Input(p Peer, b *proto.InputBundle) {
	m := inputMsg{peer: p, in: *b, at: time.Now()}
	select {
	case r.inbox <- m:
	default:
	}
}

// ---- goroutine ----

func (r *Room) run() {
	tk := time.NewTicker(time.Second / time.Duration(r.cfg.TickRate))
	defer tk.Stop()
	for {
		select {
		case m := <-r.inbox:
			r.handle(m)
		case now := <-tk.C:
			r.tick(now)
		case <-r.done:
			r.shutdown()
			return
		}
	}
}

func (r *Room) shutdown() {
	for _, p := range r.players {
		if p != nil {
			p.Peer.SetLag(0)
			p.Peer.Left()
		}
	}
	if r.onClose != nil {
		r.onClose(r)
	}
}

func (r *Room) handle(msg any) {
	switch m := msg.(type) {
	case joinMsg:
		m.reply <- r.join(m.peer, m.name)
	case leaveMsg:
		if p := r.find(m.peer); p != nil {
			r.removePlayer(p, true)
		}
	case dropMsg:
		r.updateCounts()
		r.broadcastList()
	case resyncMsg:
		if p := r.find(m.peer); p != nil {
			r.resync(p)
		}
	case readyMsg:
		p := r.find(m.peer)
		if p != nil && r.phase == proto.PhaseLobby {
			p.Ready = m.ready
			r.broadcastList()
		}
	case settingsMsg:
		r.settings(m)
	case startMsg:
		r.start(m)
	case inputMsg:
		r.input(m)
	}
}

func (r *Room) find(p Peer) *Player {
	for _, pl := range r.players {
		if pl != nil && pl.Peer == p {
			return pl
		}
	}
	return nil
}

func (r *Room) count() int {
	n := 0
	for _, p := range r.players {
		if p != nil {
			n++
		}
	}
	return n
}

func (r *Room) updateCounts() {
	total, conn := 0, 0
	for _, p := range r.players {
		if p != nil {
			total++
			if p.Peer.Connected() {
				conn++
			}
		}
	}
	r.nPlayers.Store(int32(total))
	r.nConnected.Store(int32(conn))
	r.phaseAtom.Store(int32(r.phase))
}

func errFrame(code, msg string) *proto.Frame { return proto.JSONFrame(proto.NewError(code, msg)) }

func (r *Room) join(peer Peer, rawName string) JoinResult {
	if r.find(peer) != nil {
		return JoinResult{Err: proto.ErrBadMessage, Msg: "already in this room"}
	}
	name, ok := SanitizeName(rawName)
	if !ok {
		return JoinResult{Err: proto.ErrNameInvalid, Msg: "name must be 3 to 16 characters"}
	}
	if r.phase != proto.PhaseLobby {
		return JoinResult{Err: proto.ErrInMatch, Msg: "a match is already running in this room"}
	}
	slot := -1
	for i, p := range r.players {
		if p == nil {
			slot = i
			break
		}
	}
	if slot < 0 {
		return JoinResult{Err: proto.ErrRoomFull, Msg: "room is full"}
	}
	name = UniqueName(name, func(s string) bool {
		for _, p := range r.players {
			if p != nil && strings.EqualFold(p.Name, s) {
				return true
			}
		}
		return false
	})
	pl := &Player{Pid: slot, Peer: peer, Name: name, Host: r.count() == 0}
	r.players[slot] = pl
	r.emptySince = time.Time{}
	r.updateCounts()
	peer.Send(proto.JSONFrame(&proto.RoomJoined{Type: proto.TRoomJoined, Room: r.Code, Pid: slot, Host: pl.Host, Mode: r.mode, Max: MaxPlayers}))
	r.broadcastList()
	return JoinResult{Pid: slot, Host: pl.Host, Mode: r.mode}
}

// removePlayer takes a player out of the room (leave, kick, or grace expiry).
func (r *Room) removePlayer(p *Player, notify bool) {
	r.players[p.Pid] = nil
	p.Peer.SetLag(0)
	p.Peer.Left()
	if notify {
		p.Peer.Send(proto.JSONFrame(&proto.RoomLeft{Type: proto.TRoomLeft}))
	}
	if p.Host {
		r.pickHost()
	}
	if r.m != nil {
		r.m.playerRemoved(p)
	}
	if r.count() == 0 {
		r.emptySince = time.Now()
		r.endMatch(true)
	}
	r.updateCounts()
	r.broadcastList()
}

func (r *Room) pickHost() {
	var best *Player
	for _, p := range r.players {
		if p == nil {
			continue
		}
		if best == nil || (p.Peer.Connected() && !best.Peer.Connected()) {
			best = p
		}
	}
	for _, p := range r.players {
		if p != nil {
			p.Host = p == best
		}
	}
}

func (r *Room) settings(m settingsMsg) {
	p := r.find(m.peer)
	if p == nil {
		return
	}
	if !p.Host {
		m.peer.Send(errFrame(proto.ErrNotHost, "only the host can change settings"))
		return
	}
	if r.phase != proto.PhaseLobby {
		m.peer.Send(errFrame(proto.ErrBadMessage, "settings can only change in the lobby"))
		return
	}
	if ok, code := ValidMode(m.mode); !ok {
		m.peer.Send(errFrame(code, "mode not available: "+m.mode))
		return
	}
	r.mode = m.mode
	r.broadcastList()
}

func (r *Room) start(m startMsg) {
	p := r.find(m.peer)
	if p == nil {
		return
	}
	if !p.Host {
		m.peer.Send(errFrame(proto.ErrNotHost, "only the host can start the match"))
		return
	}
	if r.phase != proto.PhaseLobby {
		m.peer.Send(errFrame(proto.ErrBadMessage, "a match is already running"))
		return
	}
	n := 0
	for _, pl := range r.players {
		if pl == nil || !pl.Peer.Connected() {
			continue
		}
		n++
		if !pl.Ready {
			m.peer.Send(errFrame(proto.ErrNotReady, pl.Name+" is not ready"))
			return
		}
	}
	if n < 2 && !r.cfg.AllowSolo {
		m.peer.Send(errFrame(proto.ErrNotReady, "need at least 2 players"))
		return
	}
	r.beginCountdown(time.Now())
}

// resync gives a (re)connected player everything it needs to continue.
func (r *Room) resync(p *Player) {
	p.Peer.ResetBaseline()
	p.Peer.Send(proto.JSONFrame(&proto.RoomJoined{Type: proto.TRoomJoined, Room: r.Code, Pid: p.Pid, Host: p.Host, Mode: r.mode, Max: MaxPlayers}))
	r.updateCounts()
	r.broadcastList()
	if r.m != nil {
		p.Peer.Send(r.m.startFrame(p))
	}
}

func (r *Room) broadcast(f *proto.Frame) {
	for _, p := range r.players {
		if p != nil {
			p.Peer.Send(f)
		}
	}
}

func (r *Room) listFrame() *proto.Frame {
	pl := &proto.PlayerList{Type: proto.TPlayerList, Room: r.Code, Mode: r.mode, Max: MaxPlayers, Phase: int(r.phase)}
	for _, p := range r.players {
		if p == nil {
			continue
		}
		rtt, jit := p.Peer.Ping()
		ip := p.Peer.IP()
		if r.cfg.MaskIPs {
			ip = MaskIP(ip)
		}
		pl.Players = append(pl.Players, proto.PlayerEntry{
			Pid: p.Pid, Name: p.Name, IP: ip, Ping: int(rtt + 0.5), Jitter: int(jit + 0.5),
			Ready: p.Ready, Host: p.Host, Connected: p.Peer.Connected(),
		})
	}
	if pl.Players == nil {
		pl.Players = []proto.PlayerEntry{}
	}
	return proto.JSONFrame(pl)
}

func (r *Room) broadcastList() {
	r.broadcast(r.listFrame())
	r.lastList = time.Now()
}

// tick runs at the room tick rate in every phase.
func (r *Room) tick(now time.Time) {
	// Drop players whose reconnect grace ran out.
	for _, p := range r.players {
		if p != nil && !p.Peer.Connected() && p.Peer.DisconnectedFor() > r.cfg.ReconnectGrace {
			r.removePlayer(p, false)
		}
	}
	r.updateCounts()

	if r.count() == 0 {
		if r.emptySince.IsZero() {
			r.emptySince = now
		}
		if now.Sub(r.emptySince) >= r.cfg.RoomTTL {
			r.Close()
		}
		return
	}
	if now.Sub(r.lastList) >= r.cfg.ListEvery {
		r.broadcastList()
	}
	r.tickMatch(now)
}
