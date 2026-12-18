package hub

import (
	"math"
	"testing"
	"time"
)

func TestRTTAndJitterEstimator(t *testing.T) {
	s := &Session{}
	if rtt, j := s.Ping(); rtt != -1 || j != -1 {
		t.Errorf("unknown ping should be -1,-1, got %v,%v", rtt, j)
	}
	for i := 0; i < 200; i++ {
		s.addRTT(40)
	}
	if rtt, j := s.Ping(); math.Abs(rtt-40) > 0.01 || j > 0.01 {
		t.Errorf("steady link: rtt=%v jitter=%v", rtt, j)
	}
	// alternating 30/50 ms: |D| = 20 every step, so jitter converges to 20 (RFC 3550)
	for i := 0; i < 400; i++ {
		s.addRTT(float64(30 + 20*(i%2)))
	}
	if rtt, j := s.Ping(); math.Abs(rtt-40) > 3 || math.Abs(j-20) > 1 {
		t.Errorf("alternating link: rtt=%v jitter=%v", rtt, j)
	}
	s.addRTT(-5)
	s.addRTT(1e9)
	if rtt, _ := s.Ping(); rtt > 100 {
		t.Error("absurd samples must be ignored")
	}
}

func TestHeartbeatFillsPingInPlayerList(t *testing.T) {
	cfg := baseCfg()
	cfg.PingEvery = 40 * time.Millisecond
	cfg.Game.ListEvery = 80 * time.Millisecond
	_, base := newTestServer(t, cfg)
	a := dial(t, base)
	a.send(map[string]any{"type": "create_room", "name": "Alice", "mode": "ffa"})
	a.expect("room_joined")
	deadline := time.Now().Add(3 * time.Second)
	for time.Now().Before(deadline) {
		pl := a.expect("player_list")
		p := pl["players"].([]any)[0].(map[string]any)
		if p["ping"].(float64) >= 0 {
			if p["ping"].(float64) > 500 {
				t.Fatalf("local ping %v ms is absurd", p["ping"])
			}
			return
		}
	}
	t.Fatal("player_list never carried a measured ping")
}

func TestReconnectKeepsSlot(t *testing.T) {
	_, base := newTestServer(t, baseCfg())
	a := dial(t, base)
	a.send(map[string]any{"type": "create_room", "name": "Alice", "mode": "ffa"})
	code := a.expect("room_created")["room"].(string)
	a.expect("room_joined")
	b := dial(t, base)
	b.send(map[string]any{"type": "join_room", "room": code, "name": "Bobby"})
	b.expect("room_joined")

	token, id := a.welcome["token"].(string), a.welcome["id"].(string)
	a.conn.CloseNow() // the network drops

	for { // the others see "rejoining..."
		pl := b.expect("player_list")
		ps := pl["players"].([]any)
		if len(ps) == 2 && ps[0].(map[string]any)["connected"] == false {
			break
		}
	}

	a2 := dial(t, base) // a brand-new socket gets a fresh identity first ...
	if a2.welcome["token"] == token {
		t.Fatal("fresh socket must not reuse the token")
	}
	a2.send(map[string]any{"type": "reconnect", "token": token})
	w := a2.expect("welcome") // ... and then adopts the old one
	if w["token"] != token || w["id"] != id {
		t.Fatalf("reconnect welcome: %v", w)
	}
	j := a2.expect("room_joined")
	if j["pid"].(float64) != 0 || j["host"] != true || j["room"] != code {
		t.Fatalf("slot not kept: %v", j)
	}
	for {
		pl := b.expect("player_list")
		ps := pl["players"].([]any)
		if len(ps) == 2 && ps[0].(map[string]any)["connected"] == true {
			break
		}
	}
	// the restored player can still act: toggling ready reaches the other player
	a2.send(map[string]any{"type": "ready", "ready": true})
	for {
		ps := b.expect("player_list")["players"].([]any)
		if len(ps) == 2 && ps[0].(map[string]any)["ready"] == true {
			break
		}
	}
}

func TestReconnectTakesOverLiveSocket(t *testing.T) {
	_, base := newTestServer(t, baseCfg())
	a := dial(t, base)
	a.send(map[string]any{"type": "create_room", "name": "Alice", "mode": "ffa"})
	a.expect("room_joined")
	a2 := dial(t, base) // e.g. a browser refresh: the old socket is still open
	a2.send(map[string]any{"type": "reconnect", "token": a.welcome["token"]})
	a2.expect("welcome")
	a2.expect("room_joined")
	// the old socket is closed by the server
	ctx, cancel := contextWithTimeout(3 * time.Second)
	defer cancel()
	for {
		if _, _, err := a.conn.Read(ctx); err != nil {
			break
		}
	}
}

func TestGraceExpiryAndRoomCleanup(t *testing.T) {
	cfg := baseCfg()
	cfg.Game.ReconnectGrace = 150 * time.Millisecond
	h, base := newTestServer(t, cfg) // RoomTTL is 300 ms in tests
	a := dial(t, base)
	a.send(map[string]any{"type": "create_room", "name": "Alice", "mode": "ffa"})
	code := a.expect("room_created")["room"].(string)
	a.expect("room_joined")
	token := a.welcome["token"]
	if h.Stats(false).Rooms != 1 {
		t.Fatal("room should exist")
	}
	a.conn.CloseNow()

	deadline := time.Now().Add(4 * time.Second)
	for h.Stats(false).Rooms != 0 {
		if time.Now().After(deadline) {
			t.Fatal("empty room was never cleaned up")
		}
		time.Sleep(20 * time.Millisecond)
	}
	b := dial(t, base)
	b.send(map[string]any{"type": "join_room", "room": code, "name": "Bobby"})
	b.expectError("room_not_found")
	b.send(map[string]any{"type": "reconnect", "token": token})
	b.expectError("bad_token") // the session died with its slot
}

func TestLeaveRoomAndHostHandover(t *testing.T) {
	_, base := newTestServer(t, baseCfg())
	a := dial(t, base)
	a.send(map[string]any{"type": "create_room", "name": "Alice", "mode": "ffa"})
	code := a.expect("room_created")["room"].(string)
	b := dial(t, base)
	b.send(map[string]any{"type": "join_room", "room": code, "name": "Bobby"})
	b.expect("room_joined")
	a.send(map[string]any{"type": "leave"})
	a.expect("room_left")
	for {
		ps := b.expect("player_list")["players"].([]any)
		if len(ps) == 1 {
			if ps[0].(map[string]any)["host"] != true {
				t.Fatal("host must pass to the remaining player")
			}
			break
		}
	}
	// the one who left can create/join again on the same socket
	a.send(map[string]any{"type": "join_room", "room": code, "name": "Alice"})
	a.expect("room_joined")
}
