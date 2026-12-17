// Package hub owns connections: the WebSocket upgrade, sessions, the room registry,
// rate limiting, static files and the stats endpoint.
package hub

import (
	"context"
	"net/http"
	"strings"
	"sync"
	"sync/atomic"
	"time"

	"github.com/coder/websocket"

	"neonarena/server/internal/game"
	"neonarena/server/proto"
)

// Config is the server configuration (flags in main.go).
type Config struct {
	Proto        string // "json" or "binary": default encoding of snapshots, events, ping/pong
	Delta        bool   // delta-coded binary snapshots
	TrustCF      bool   // read CF-Connecting-IP
	JoinLimit    int    // join/create attempts per JoinWindow per IP (0 = off)
	JoinWindow   time.Duration
	StaticDir    string
	AllowOrigins []string // extra allowed WebSocket Origin host patterns
	StatsOn      bool
	PingEvery    time.Duration // server heartbeat period
	Game         game.Config
}

// Hub is the registry of sessions and rooms.
type Hub struct {
	cfg     Config
	start   time.Time
	limiter *Limiter

	mu       sync.Mutex
	sessions map[string]*Session // by token
	rooms    map[string]*game.Room

	clients atomic.Int64 // open sockets

	// traffic totals (payload bytes; wire* include estimated WebSocket headers)
	bytesIn, bytesOut, msgsIn, msgsOut atomic.Uint64
	wireIn, wireOut                    atomic.Uint64
	snapBytesOut, snapsOut             atomic.Uint64
}

// New creates a hub and starts its background heartbeat.
func New(cfg Config) *Hub {
	if cfg.Proto == "" {
		cfg.Proto = "binary"
	}
	if cfg.PingEvery <= 0 {
		cfg.PingEvery = time.Second
	}
	h := &Hub{
		cfg: cfg, start: time.Now(),
		limiter:  NewLimiter(cfg.JoinLimit, cfg.JoinWindow),
		sessions: map[string]*Session{},
		rooms:    map[string]*game.Room{},
	}
	go h.heartbeat()
	return h
}

// nowMs is the server clock used in protocol messages: ms since process start.
func (h *Hub) nowMs() uint32 { return uint32(time.Since(h.start).Milliseconds()) }

// Handler returns the HTTP handler: /ws, /stats, /qr and the static client build.
func (h *Hub) Handler() http.Handler {
	mux := http.NewServeMux()
	mux.HandleFunc("/ws", h.handleWS)
	if h.cfg.StatsOn {
		mux.HandleFunc("/stats", h.handleStats)
	}
	mux.HandleFunc("/qr", handleQR)
	mux.Handle("/", staticHandler(h.cfg.StaticDir))
	return mux
}

// ---- sessions and rooms ----

func (h *Hub) addSession(s *Session) {
	h.mu.Lock()
	h.sessions[s.token] = s
	h.mu.Unlock()
}

func (h *Hub) dropSession(s *Session) {
	h.mu.Lock()
	if h.sessions[s.token] == s {
		delete(h.sessions, s.token)
	}
	h.mu.Unlock()
}

func (h *Hub) sessionByToken(tok string) *Session {
	h.mu.Lock()
	defer h.mu.Unlock()
	return h.sessions[tok]
}

func (h *Hub) newRoom(mode string) *game.Room {
	h.mu.Lock()
	defer h.mu.Unlock()
	for try := 0; try < 1000; try++ {
		code := NewCode()
		if _, taken := h.rooms[code]; taken {
			continue
		}
		r := game.NewRoom(code, h.cfg.Game, mode, h.roomClosed)
		h.rooms[code] = r
		return r
	}
	return nil
}

func (h *Hub) roomClosed(r *game.Room) {
	h.mu.Lock()
	if h.rooms[r.Code] == r {
		delete(h.rooms, r.Code)
	}
	h.mu.Unlock()
}

func (h *Hub) roomByCode(code string) *game.Room {
	h.mu.Lock()
	defer h.mu.Unlock()
	return h.rooms[code]
}

// ---- websocket ----

func (h *Hub) handleWS(w http.ResponseWriter, r *http.Request) {
	ip := ClientIP(r, h.cfg.TrustCF)
	binary := h.cfg.Proto == "binary"
	delta := h.cfg.Delta
	q := r.URL.Query()
	switch q.Get("proto") {
	case "json":
		binary = false
	case "binary":
		binary = true
	}
	switch q.Get("delta") {
	case "0":
		delta = false
	case "1":
		delta = true
	}
	conn, err := websocket.Accept(w, r, &websocket.AcceptOptions{
		CompressionMode: websocket.CompressionDisabled, // keeps byte counts honest, saves CPU
		OriginPatterns:  h.cfg.AllowOrigins,
	})
	if err != nil {
		return // Accept already wrote the HTTP error
	}
	c := newClient(h, conn, ip, binary, delta, context.Background())
	s := newSession(h, ip)
	s.cl.Store(c)
	c.sess.Store(s)
	h.addSession(s)
	h.clients.Add(1)

	go c.writeLoop()
	s.Send(h.welcome(c, s))
	c.readLoop()
	c.closeWith("closed")
	h.clients.Add(-1)
	h.onGone(c)
}

func (h *Hub) welcome(c *Client, s *Session) *proto.Frame {
	p := "json"
	if c.binary {
		p = "binary"
	}
	return proto.JSONFrame(&proto.Welcome{
		Type: proto.TWelcome, ID: s.id, Token: s.token, IP: s.IP(), Proto: p, Delta: c.delta,
		TickRate: h.cfg.Game.TickRate, ST: h.nowMs(), Masked: h.cfg.Game.MaskIPs,
	})
}

// onGone runs when a socket ends.
func (h *Hub) onGone(c *Client) {
	s := c.sess.Load()
	if s == nil || !s.cl.CompareAndSwap(c, nil) {
		return // the session was taken over by a newer socket
	}
	s.discAt.Store(time.Now().UnixNano())
	if room := s.room.Load(); room != nil {
		room.Dropped(s)
	} else {
		h.dropSession(s)
	}
}

// ---- message dispatch ----

func (h *Hub) dispatch(c *Client, msg any) {
	s := c.sess.Load()
	switch m := msg.(type) {
	case *proto.InputBundle:
		if r := s.room.Load(); r != nil {
			r.Input(s, m)
		}
	case *proto.PingMsg:
		st := h.nowMs()
		s.Send(&proto.Frame{
			JSON: mustJSON(&proto.PongMsg{Type: proto.TPong, T: m.T, ST: st}),
			Bin:  proto.EncodePong(m.T, st, true),
		})
	case *proto.PongMsg:
		s.onPong(m.T)
	case *proto.CreateRoom:
		h.create(s, m)
	case *proto.JoinRoom:
		h.join(s, m)
	case *proto.Reconnect:
		h.reconnect(c, m)
	case *proto.Ready:
		if r := s.room.Load(); r != nil {
			r.SetReady(s, m.Ready)
		}
	case *proto.Settings:
		if r := s.room.Load(); r != nil {
			r.SetMode(s, m.Mode)
		}
	case *proto.StartMsg:
		if r := s.room.Load(); r != nil {
			r.Start(s)
		}
	case *proto.LeaveMsg:
		if r := s.room.Load(); r != nil {
			r.Leave(s)
		}
	}
}

func sendErr(s *Session, code, msg string) {
	s.Send(proto.JSONFrame(proto.NewError(code, msg)))
}

func (h *Hub) allowAttempt(s *Session) bool {
	if h.limiter.Allow(HostOf(s.IP())) {
		return true
	}
	sendErr(s, proto.ErrRateLimited, "too many attempts, wait a few seconds")
	return false
}

func (h *Hub) create(s *Session, m *proto.CreateRoom) {
	if s.room.Load() != nil {
		sendErr(s, proto.ErrBadMessage, "already in a room; leave first")
		return
	}
	if !h.allowAttempt(s) {
		return
	}
	if _, ok := game.SanitizeName(m.Name); !ok {
		sendErr(s, proto.ErrNameInvalid, "name must be 3 to 16 characters")
		return
	}
	mode := m.Mode
	if mode == "" {
		mode = proto.ModeFFA
	}
	if ok, code := game.ValidMode(mode); !ok {
		sendErr(s, code, "mode not available: "+mode)
		return
	}
	room := h.newRoom(mode)
	if room == nil {
		sendErr(s, proto.ErrRoomFull, "server is full, try again later")
		return
	}
	s.room.Store(room)
	s.Send(proto.JSONFrame(&proto.RoomCreated{Type: proto.TRoomCreated, Room: room.Code}))
	if res := room.Join(s, m.Name); res.Err != "" {
		s.room.Store(nil)
		room.Close()
		sendErr(s, res.Err, res.Msg)
	}
}

func (h *Hub) join(s *Session, m *proto.JoinRoom) {
	if s.room.Load() != nil {
		sendErr(s, proto.ErrBadMessage, "already in a room; leave first")
		return
	}
	if !h.allowAttempt(s) {
		return
	}
	code := NormalizeCode(m.Room)
	var room *game.Room
	if ValidCode(code) {
		room = h.roomByCode(code)
	}
	if room == nil {
		sendErr(s, proto.ErrRoomNotFound, "room not found or expired")
		return
	}
	s.room.Store(room)
	if res := room.Join(s, m.Name); res.Err != "" {
		s.room.Store(nil)
		sendErr(s, res.Err, res.Msg)
	}
}

// reconnect attaches a new socket to an existing session.
func (h *Hub) reconnect(c *Client, m *proto.Reconnect) {
	fresh := c.sess.Load()
	old := h.sessionByToken(strings.TrimSpace(m.Token))
	if old == nil || old == fresh {
		if !h.allowAttempt(fresh) {
			return
		}
		sendErr(fresh, proto.ErrBadToken, "unknown or expired session token")
		return
	}
	prev := old.cl.Swap(c)
	if prev != nil && prev != c {
		prev.closeWith("replaced by a newer connection")
	}
	old.setIP(c.ip)
	old.discAt.Store(0)
	c.sess.Store(old)
	fresh.cl.Store(nil)
	h.dropSession(fresh)
	old.Send(h.welcome(c, old))
	if r := old.room.Load(); r != nil {
		r.Resync(old)
	}
}

// ---- heartbeat ----

// heartbeat pings every connected session once per period. The client answers with
// pong; RTT and jitter feed player_list.
func (h *Hub) heartbeat() {
	t := time.NewTicker(h.cfg.PingEvery)
	defer t.Stop()
	for range t.C {
		h.mu.Lock()
		list := make([]*Session, 0, len(h.sessions))
		for _, s := range h.sessions {
			list = append(list, s)
		}
		h.mu.Unlock()
		now := h.nowMs()
		for _, s := range list {
			if c := s.cl.Load(); c != nil {
				c.enqueue(qitem{f: &proto.Frame{
					JSON: mustJSON(&proto.PingMsg{Type: proto.TPing, T: now}),
					Bin:  proto.EncodePing(now),
				}})
			}
		}
	}
}
