package hub

import (
	"context"
	"encoding/json"
	"net/http/httptest"
	"strings"
	"testing"
	"time"

	"github.com/coder/websocket"

	"neonarena/server/internal/game"
)

type tc struct {
	t       *testing.T
	conn    *websocket.Conn
	seen    map[string]int // message types skipped or returned so far
	welcome map[string]any
	noPong  bool // stop answering server pings (simulates a frozen client)
}

func newTestServer(t *testing.T, cfg Config) (*Hub, string) {
	t.Helper()
	if cfg.StatsOn == false {
		cfg.StatsOn = true
	}
	cfg.Game.RoomTTL = 300 * time.Millisecond
	h := New(cfg)
	srv := httptest.NewServer(h.Handler())
	t.Cleanup(srv.Close)
	return h, "ws" + strings.TrimPrefix(srv.URL, "http")
}

func dial(t *testing.T, base string) *tc {
	t.Helper()
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	conn, _, err := websocket.Dial(ctx, base+"/ws?proto=json", nil)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { conn.CloseNow() })
	c := &tc{t: t, conn: conn, seen: map[string]int{}}
	c.welcome = c.expect("welcome")
	return c
}

func (c *tc) send(v any) {
	c.t.Helper()
	b, _ := json.Marshal(v)
	ctx, cancel := context.WithTimeout(context.Background(), 2*time.Second)
	defer cancel()
	if err := c.conn.Write(ctx, websocket.MessageText, b); err != nil {
		c.t.Fatal(err)
	}
}

// expect reads until a message of the given type arrives (ignoring heartbeat pings and other chatter).
func (c *tc) expect(typ string) map[string]any {
	c.t.Helper()
	deadline := time.Now().Add(4 * time.Second)
	for time.Now().Before(deadline) {
		ctx, cancel := context.WithTimeout(context.Background(), time.Until(deadline))
		_, data, err := c.conn.Read(ctx)
		cancel()
		if err != nil {
			c.t.Fatalf("waiting for %s: %v", typ, err)
		}
		var m map[string]any
		if json.Unmarshal(data, &m) != nil {
			continue
		}
		if s, ok := m["type"].(string); ok {
			c.seen[s]++
		}
		if m["type"] == "ping" && !c.noPong { // answer the server heartbeat like a real client
			c.send(map[string]any{"type": "pong", "t": m["t"]})
		}
		if m["type"] == typ {
			return m
		}
	}
	c.t.Fatalf("timeout waiting for %s", typ)
	return nil
}

func (c *tc) expectError(code string) {
	c.t.Helper()
	m := c.expect("error")
	if m["code"] != code {
		c.t.Fatalf("error code %v want %s (%v)", m["code"], code, m["message"])
	}
}

func contextWithTimeout(d time.Duration) (context.Context, context.CancelFunc) {
	return context.WithTimeout(context.Background(), d)
}

func baseCfg() Config {
	return Config{Proto: "json", Game: game.Config{TickRate: 30, MaskIPs: false}}
}

func TestRoomFlow(t *testing.T) {
	_, base := newTestServer(t, baseCfg())
	a := dial(t, base)
	a.send(map[string]any{"type": "create_room", "name": "  Alice ", "mode": "ffa"})
	created := a.expect("room_created")
	code := created["room"].(string)
	if !ValidCode(code) {
		t.Fatalf("bad code %q", code)
	}
	joined := a.expect("room_joined")
	if joined["host"] != true || joined["pid"].(float64) != 0 {
		t.Fatalf("creator should be host pid 0: %v", joined)
	}

	b := dial(t, base)
	b.send(map[string]any{"type": "join_room", "room": strings.ToLower(code), "name": "alice"}) // duplicate, case-insensitive
	if j := b.expect("room_joined"); j["host"] != false || j["pid"].(float64) != 1 {
		t.Fatalf("second player: %v", j)
	}
	pl := b.expect("player_list")
	players := pl["players"].([]any)
	if len(players) != 2 {
		t.Fatalf("want 2 players, got %v", players)
	}
	if n := players[1].(map[string]any)["name"]; n != "alice2" {
		t.Errorf("duplicate name should be suffixed, got %v", n)
	}
	ip := players[0].(map[string]any)["ip"].(string)
	if !strings.HasPrefix(ip, "127.0.0.1:") {
		t.Errorf("LAN mode must show the full IP, got %q", ip)
	}

	// ready flag is broadcast
	b.send(map[string]any{"type": "ready", "ready": true})
	for {
		m := a.expect("player_list")
		ps := m["players"].([]any)
		if len(ps) == 2 && ps[1].(map[string]any)["ready"] == true {
			break
		}
	}
	// only the host may start / change settings
	b.send(map[string]any{"type": "start"})
	b.expectError("not_host")
	b.send(map[string]any{"type": "settings", "mode": "lag_roulette"})
	b.expectError("not_host")
	a.send(map[string]any{"type": "settings", "mode": "capture_the_flag"})
	a.expectError("bad_message")
	a.send(map[string]any{"type": "start"})
	a.expectError("not_ready") // the host itself is not ready
}

// TestPlayMatchOverWebSocket plays the real pipeline: lobby, countdown, snapshots, input ack, events.
func TestPlayMatchOverWebSocket(t *testing.T) {
	cfg := baseCfg()
	cfg.Game.CountdownSec = 1
	cfg.Game.AllowSolo = false
	_, base := newTestServer(t, cfg)
	a := dial(t, base)
	a.send(map[string]any{"type": "create_room", "name": "Alice", "mode": "ffa"})
	code := a.expect("room_created")["room"].(string)
	b := dial(t, base)
	b.send(map[string]any{"type": "join_room", "room": code, "name": "Bobby"})
	b.expect("room_joined")
	a.send(map[string]any{"type": "ready", "ready": true})
	b.send(map[string]any{"type": "ready", "ready": true})
	time.Sleep(100 * time.Millisecond)
	a.send(map[string]any{"type": "start"})
	ms := a.expect("match_start")
	rules := ms["rules"].(map[string]any)
	if ms["pid"].(float64) != 0 || rules["winScore"].(float64) != 20 || len(ms["map"].(map[string]any)["obstacles"].([]any)) == 0 {
		t.Fatalf("match_start: %v", ms)
	}
	b.expect("match_start")
	for { // wait until playing
		if s := a.expect("snapshot"); s["phase"].(float64) == 2 {
			break
		}
	}
	for i := 0; i < 10; i++ {
		a.send(map[string]any{"type": "input", "seq": 1 + i, "buttons": 8 | 16, "aim": 0, "vt": 0})
	}
	deadline := time.Now().Add(3 * time.Second)
	var last map[string]any
	for time.Now().Before(deadline) {
		last = a.expect("snapshot")
		if last["ack"].(float64) >= 10 {
			break
		}
	}
	if last["ack"].(float64) < 10 {
		t.Fatalf("inputs never acknowledged: %v", last["ack"])
	}
	self := last["self"].(map[string]any)
	if self["x"].(float64) <= 150 { // spawn x is 150; moved right
		t.Errorf("ship did not move: %v", self)
	}
	if len(last["players"].([]any)) != 1 {
		t.Errorf("snapshot must list the other player only: %v", last["players"])
	}
	if a.seen["event"] == 0 {
		t.Error("no shot events arrived")
	}
}

func TestJoinErrors(t *testing.T) {
	_, base := newTestServer(t, baseCfg())
	a := dial(t, base)
	a.send(map[string]any{"type": "join_room", "room": "ZZZZ", "name": "Alice"})
	a.expectError("room_not_found")
	a.send(map[string]any{"type": "join_room", "room": "bad", "name": "Alice"})
	a.expectError("room_not_found")
	a.send(map[string]any{"type": "create_room", "name": "ab", "mode": "ffa"})
	a.expectError("name_invalid")
	a.send(map[string]any{"type": "create_room", "name": "Alice", "mode": "nope"})
	a.expectError("bad_message")
	a.send(map[string]any{"type": "create_room", "name": "Alice", "mode": "capture_the_flag"})
	a.expectError("bad_message")
	a.send(map[string]any{"type": "bogus"})
	a.expectError("bad_message")
	a.send(map[string]any{"type": "reconnect", "token": "deadbeef"})
	a.expectError("bad_token")
}

func TestRoomFull(t *testing.T) {
	_, base := newTestServer(t, baseCfg())
	host := dial(t, base)
	host.send(map[string]any{"type": "create_room", "name": "Host1", "mode": "ffa"})
	code := host.expect("room_created")["room"].(string)
	for i := 1; i < game.MaxPlayers; i++ {
		c := dial(t, base)
		c.send(map[string]any{"type": "join_room", "room": code, "name": "Guest" + string(rune('A'+i))})
		c.expect("room_joined")
	}
	extra := dial(t, base)
	extra.send(map[string]any{"type": "join_room", "room": code, "name": "Late"})
	extra.expectError("room_full")
}

func TestJoinRateLimit(t *testing.T) {
	cfg := baseCfg()
	cfg.JoinLimit, cfg.JoinWindow = 3, time.Minute
	_, base := newTestServer(t, cfg)
	a := dial(t, base)
	for i := 0; i < 3; i++ {
		a.send(map[string]any{"type": "join_room", "room": "ZZZZ", "name": "Alice"})
		a.expectError("room_not_found")
	}
	a.send(map[string]any{"type": "join_room", "room": "ZZZZ", "name": "Alice"})
	a.expectError("rate_limited")
}

func TestMaskedIPs(t *testing.T) {
	cfg := baseCfg()
	cfg.Game.MaskIPs = true
	_, base := newTestServer(t, cfg)
	a := dial(t, base)
	a.send(map[string]any{"type": "create_room", "name": "Alice", "mode": "ffa"})
	pl := a.expect("player_list")
	if ip := pl["players"].([]any)[0].(map[string]any)["ip"]; ip != "127.0.•••.•••" {
		t.Errorf("masked ip = %v", ip)
	}
}

func TestPingPong(t *testing.T) {
	_, base := newTestServer(t, baseCfg())
	a := dial(t, base)
	a.send(map[string]any{"type": "ping", "t": 4242})
	m := a.expect("pong")
	if m["t"].(float64) != 4242 || m["st"] == nil {
		t.Errorf("pong: %v", m)
	}
}

func TestStatsAndStatic(t *testing.T) {
	h, _ := newTestServer(t, baseCfg())
	st := h.Stats(false)
	if st.Rooms != 0 || st.TickRate != 30 {
		t.Errorf("stats: %+v", st)
	}
	srv := httptest.NewServer(h.Handler())
	defer srv.Close()
	for _, p := range []string{"/stats", "/qr?u=http://x/?room=K7QX", "/"} {
		resp, err := srv.Client().Get(srv.URL + p)
		if err != nil || resp.StatusCode != 200 {
			t.Errorf("GET %s: %v %v", p, err, resp)
			continue
		}
		resp.Body.Close()
	}
	resp, _ := srv.Client().Get(srv.URL + "/qr")
	if resp.StatusCode != 400 {
		t.Errorf("qr without u: %d", resp.StatusCode)
	}
}
