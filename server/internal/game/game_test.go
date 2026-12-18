package game

import (
	"testing"
	"time"

	"neonarena/server/proto"
)

func TestStepDeterministicAndBounded(t *testing.T) {
	m := GridCore()
	run := func() Body {
		b := Body{X: 800, Y: 100}
		btn := []uint8{proto.BtnUp | proto.BtnRight, proto.BtnUp, proto.BtnLeft | proto.BtnDash, proto.BtnDash, 0, proto.BtnDown}
		for i := 0; i < 600; i++ {
			Step(&b, btn[i%len(btn)], m)
		}
		return b
	}
	a, b := run(), run()
	if a != b {
		t.Fatalf("not deterministic: %+v vs %+v", a, b)
	}
	if a.X < ShipR || a.X > ArenaW-ShipR || a.Y < ShipR || a.Y > ArenaH-ShipR {
		t.Errorf("left the arena: %+v", a)
	}
}

func TestStepMoveSpeedAndDash(t *testing.T) {
	m := &Map{W: 1600, H: 900}
	b := Body{X: 100, Y: 100}
	Step(&b, proto.BtnRight, m)
	if b.X != 104 || b.Y != 100 {
		t.Errorf("one step right: %+v", b)
	}
	b = Body{X: 100, Y: 100}
	Step(&b, proto.BtnRight|proto.BtnUp, m)
	want := float32(4) * Shape45
	if b.X != 100+want || b.Y != 100+want {
		t.Errorf("diagonal step: %+v", b)
	}
	b = Body{X: 100, Y: 100}
	if !Step(&b, proto.BtnRight|proto.BtnDash, m) {
		t.Fatal("dash should start")
	}
	if b.X != 114 || b.DashLeft != DashSteps-1 || b.DashCd != DashCdSteps {
		t.Errorf("dash step: %+v", b)
	}
	for i := 0; i < DashSteps-1; i++ {
		Step(&b, 0, m) // dash continues in the stored direction without keys
	}
	if b.X != 100+DashStep*DashSteps || b.DashLeft != 0 {
		t.Errorf("after dash: %+v", b)
	}
	if Step(&b, proto.BtnDash, m) {
		t.Error("dash must be on cooldown")
	}
	// no dash without a direction
	c := Body{X: 100, Y: 100}
	if Step(&c, proto.BtnDash, m) {
		t.Error("dash needs a direction")
	}
}

func TestStepObstacles(t *testing.T) {
	m := &Map{W: 1600, H: 900, Obstacles: []proto.Obstacle{
		{Shape: "rect", X: 200, Y: 100, W: 100, H: 100},
		{Shape: "circle", X: 600, Y: 400, R: 50},
	}}
	b := Body{X: 150, Y: 150} // walk right into the rect
	for i := 0; i < 60; i++ {
		Step(&b, proto.BtnRight, m)
	}
	if b.X > 200-ShipR+0.01 {
		t.Errorf("walked into the rect: %+v", b)
	}
	c := Body{X: 500, Y: 400} // walk right into the circle
	for i := 0; i < 60; i++ {
		Step(&c, proto.BtnRight, m)
	}
	if dist := dist2(c.X, c.Y, 600, 400); dist < (50+ShipR)*(50+ShipR)-1 {
		t.Errorf("inside the circle: %+v", c)
	}
}

func TestSnapshotsAndInputAck(t *testing.T) {
	g := newRig(t, proto.ModeFFA, nil)
	g.join("Alice")
	g.join("Bobby")
	g.startMatch()
	a := g.r.players[0]
	g.place(a, 400, 450)
	g.hold(a, proto.BtnRight, 0, 10) // 20 steps = 80 units
	last := g.peers[0].snaps[len(g.peers[0].snaps)-1]
	if last.Self.X != 480 {
		t.Errorf("self.x = %v want 480", last.Self.X)
	}
	if last.Ack != 20 {
		t.Errorf("ack = %d want 20", last.Ack)
	}
	if len(last.Players) != 2 || last.SelfPid != 0 {
		t.Errorf("snapshot players: %+v", last.Players)
	}
	// duplicate / old sequence numbers are ignored
	b := proto.InputBundle{Seq: 5, N: 1}
	b.Items[0] = proto.InputItem{Buttons: proto.BtnRight}
	g.r.handle(inputMsg{peer: a.Peer, in: b, at: g.now})
	g.step(2)
	if g.r.players[0].sh.X != 480 {
		t.Errorf("replayed input moved the ship: %v", g.r.players[0].sh.X)
	}
}

func TestSpeedHackBudget(t *testing.T) {
	g := newRig(t, proto.ModeFFA, nil)
	g.join("Alice")
	g.join("Bobby")
	g.startMatch()
	a := g.r.players[0]
	g.place(a, 100, 450)
	g.step(1)
	start := a.sh.X
	// 40 inputs sent at once: only the time budget (about 2 steps per tick, burst 8) is applied
	for k := 0; k < 10; k++ {
		b := proto.InputBundle{Seq: uint32(1000 + 4*k), VT: g.clk, N: 4}
		for i := 0; i < 4; i++ {
			b.Items[i] = proto.InputItem{Buttons: proto.BtnRight}
		}
		g.r.handle(inputMsg{peer: a.Peer, in: b, at: g.now})
	}
	g.step(1)
	if moved := a.sh.X - start; moved > 4*10 {
		t.Errorf("moved %v units in one tick, budget should cap at ~10 steps", moved)
	}
	g.step(60) // the backlog drains over time instead of being dropped
	if a.sh.X-start < 4*39 {
		t.Errorf("backlog was lost: moved %v", a.sh.X-start)
	}
}

func TestBulletKillScoreAndRespawn(t *testing.T) {
	g := newRig(t, proto.ModeFFA, nil)
	pa, a := g.join("Alice")
	_, b := g.join("Bobby")
	g.startMatch()
	g.place(a, 400, 450)
	g.place(b, 600, 450)
	g.hold(a, proto.BtnFire, 0, 40)
	if b.sh.alive || b.sh.deaths != 1 {
		t.Fatalf("victim alive=%v deaths=%d hp=%d", b.sh.alive, b.sh.deaths, b.sh.hp)
	}
	if a.sh.score != 1 || a.sh.kills != 1 || a.sh.streak != 1 {
		t.Errorf("killer: score=%d kills=%d streak=%d", a.sh.score, a.sh.kills, a.sh.streak)
	}
	if n := len(pa.events(proto.EvKill)); n != 1 {
		t.Errorf("kill events: %d", n)
	}
	if n := len(pa.events(proto.EvHit)); n != 5 {
		t.Errorf("hit events: %d want 5", n)
	}
	if n := len(pa.events(proto.EvShot)); n < 5 {
		t.Errorf("shot events: %d", n)
	}
	if a.sh.ammo > maxAmmo-5+3 {
		t.Errorf("ammo not consumed: %d", a.sh.ammo)
	}
	g.step(70) // respawn after 2 s
	if !b.sh.alive || b.sh.hp != maxHp || b.sh.spawnUntil == 0 {
		t.Errorf("respawn: alive=%v hp=%d prot=%d", b.sh.alive, b.sh.hp, b.sh.spawnUntil)
	}
	if len(pa.events(proto.EvRespawn)) != 1 {
		t.Error("respawn event missing")
	}
}

func TestSpawnProtectionAbsorbsHits(t *testing.T) {
	g := newRig(t, proto.ModeFFA, nil)
	g.join("Alice")
	g.join("Bobby")
	g.startMatch()
	a, b := g.r.players[0], g.r.players[1]
	g.place(a, 400, 450)
	g.place(b, 600, 450)
	b.sh.spawnUntil = g.r.m.ms + 5000
	g.hold(a, proto.BtnFire, 0, 30)
	if b.sh.hp != maxHp {
		t.Errorf("protected ship lost hp: %d", b.sh.hp)
	}
}

func TestFirstToWinScoreEndsMatch(t *testing.T) {
	g := newRig(t, proto.ModeFFA, nil)
	pa, a := g.join("Alice")
	_, b := g.join("Bobby")
	g.startMatch()
	if g.r.cfg.WinScore != 20 {
		t.Fatalf("default win score %d", g.r.cfg.WinScore)
	}
	a.sh.score = 19
	g.place(a, 400, 450)
	g.place(b, 600, 450)
	g.hold(a, proto.BtnFire, 0, 40)
	if g.r.phase != proto.PhaseEnded {
		t.Fatalf("phase %d, want ended", g.r.phase)
	}
	end := pa.msgs("match_end")
	if len(end) != 1 || end[0]["winner"].(float64) != 0 || end[0]["reason"] != "score" {
		t.Fatalf("match_end: %v", end)
	}
	g.step(40) // back to the lobby after EndedSec
	if g.r.phase != proto.PhaseLobby || g.r.m != nil || a.Ready {
		t.Errorf("not back in the lobby: phase=%d ready=%v", g.r.phase, a.Ready)
	}
}

func TestPowerUps(t *testing.T) {
	g := newRig(t, proto.ModeFFA, nil)
	pa, a := g.join("Alice")
	_, b := g.join("Bobby")
	g.startMatch()
	g.place(b, 1500, 800)
	mp := g.r.m.mp

	// shield
	g.place(a, mp.Pickups[0].X, mp.Pickups[0].Y)
	g.step(2)
	if a.sh.flags(g.r.m.ms)&proto.FlagShield == 0 || a.sh.shieldHp != shieldHP {
		t.Fatalf("no shield: %+v", a.sh.flags(g.r.m.ms))
	}
	if g.r.m.pickupMask&1 != 0 {
		t.Error("pickup slot should be empty")
	}
	// the shield soaks 60 damage, then hp is hit
	b.sh.X, b.sh.Y = 100, 100
	g.place(a, 400, 450)
	g.place(b, 600, 450)
	a.sh.hp = maxHp
	// overdrive
	g.place(b, mp.Pickups[1].X, mp.Pickups[1].Y)
	g.step(2)
	if b.sh.overUntil <= g.r.m.ms {
		t.Fatal("no overdrive")
	}
	// mine pickup and placement
	g.place(a, mp.Pickups[2].X, mp.Pickups[2].Y)
	g.step(2)
	if !a.sh.hasMine {
		t.Fatal("no mine")
	}
	g.place(b, 1500, 800)
	g.input(a, proto.BtnMine, 0)
	g.step(1)
	if len(g.r.m.mines) != 1 || a.sh.hasMine {
		t.Fatalf("mine not placed: %d", len(g.r.m.mines))
	}
	if len(pa.events(proto.EvPickup)) != 3 || len(pa.events(proto.EvMinePlaced)) != 1 {
		t.Errorf("events: pickups=%d placed=%d", len(pa.events(proto.EvPickup)), len(pa.events(proto.EvMinePlaced)))
	}
	mn := g.r.m.mines[0]
	// unarmed mine does nothing
	g.place(b, mn.x, mn.y)
	g.step(2)
	if b.sh.hp != maxHp {
		t.Fatal("unarmed mine exploded")
	}
	g.place(b, 1500, 800)
	g.step(35) // armed after 1 s
	if !mn.armed || len(pa.events(proto.EvMineArmed)) != 1 {
		t.Fatal("mine not armed")
	}
	g.place(a, 100, 100) // the owner is away
	g.place(b, mn.x, mn.y)
	g.step(2)
	if b.sh.hp != maxHp-mineDamage || len(g.r.m.mines) != 0 {
		t.Errorf("mine damage: hp=%d mines=%d", b.sh.hp, len(g.r.m.mines))
	}
	if len(pa.events(proto.EvMineExploded)) != 1 {
		t.Error("mine_exploded missing")
	}
}

func TestShieldAbsorbsDamage(t *testing.T) {
	g := newRig(t, proto.ModeFFA, nil)
	_, a := g.join("Alice")
	_, b := g.join("Bobby")
	g.startMatch()
	g.place(b, 600, 450)
	b.sh.shieldHp, b.sh.shieldUntil = shieldHP, g.r.m.ms+5000
	hit := func() { g.r.m.hit(&bullet{id: 1, owner: 0, x: 600, y: 450}, b) }
	for i := 0; i < 3; i++ { // 3 hits = 60 damage: all absorbed
		hit()
	}
	if b.sh.hp != maxHp || b.sh.shieldHp != 0 {
		t.Errorf("shield leaked: hp=%d shield=%d", b.sh.hp, b.sh.shieldHp)
	}
	hit() // the shield is gone: this one hurts
	if b.sh.hp != maxHp-bulletDamage {
		t.Errorf("after the shield broke: hp=%d", b.sh.hp)
	}
	_ = a
}

func TestStormDamage(t *testing.T) {
	g := newRig(t, proto.ModeFFA, nil)
	pa, a := g.join("Alice")
	_, b := g.join("Bobby")
	g.startMatch()
	g.place(a, 100, 100)
	g.place(b, 800, 450) // centre, safe
	g.r.m.stormR = 100
	g.step(90) // 3 s outside: about 24 damage
	if a.sh.hp > maxHp-20 || a.sh.hp < maxHp-30 {
		t.Errorf("storm damage after 3 s: hp=%d", a.sh.hp)
	}
	if b.sh.hp != maxHp {
		t.Errorf("safe ship damaged: %d", b.sh.hp)
	}
	a.sh.hp = 1
	g.step(10)
	if a.sh.alive || a.sh.deaths != 1 || b.sh.score != 0 {
		t.Errorf("storm death: alive=%v deaths=%d", a.sh.alive, a.sh.deaths)
	}
	ev := pa.events(proto.EvKill)
	if len(ev) != 1 || ev[0].Pid != proto.NoPlayer || ev[0].A != 2 {
		t.Errorf("kill event: %+v", ev)
	}
}

func TestStormSchedule(t *testing.T) {
	g := newRig(t, proto.ModeFFA, func(c *Config) { c.TimeLimitSec = 600 })
	pa, a := g.join("Alice")
	_, b := g.join("Bobby")
	g.startMatch()
	g.place(a, 800, 450)
	g.place(b, 800, 480)
	g.step(30 * 52) // 52 s: the first warning (at 50 s) has been sent, shrink not yet
	if len(pa.events(proto.EvStormWarning)) != 1 || len(pa.events(proto.EvStormShrink)) != 0 {
		t.Fatalf("warnings=%d shrinks=%d", len(pa.events(proto.EvStormWarning)), len(pa.events(proto.EvStormShrink)))
	}
	g.step(30 * 18) // 70 s: shrinking
	if len(pa.events(proto.EvStormShrink)) != 1 || g.r.m.stormR >= stormStartR || g.r.m.stormR <= stormTargets[0] {
		t.Errorf("shrinks=%d radius=%v", len(pa.events(proto.EvStormShrink)), g.r.m.stormR)
	}
	g.step(30 * 15) // 85 s: shrink finished
	if g.r.m.stormR != stormTargets[0] {
		t.Errorf("final radius %v want %v", g.r.m.stormR, stormTargets[0])
	}
}

func TestStreaksAndBounty(t *testing.T) {
	g := newRig(t, proto.ModeFFA, nil)
	pa, a := g.join("Alice")
	_, b := g.join("Bobby")
	g.startMatch()
	m := g.r.m
	killB := func(killer *Player, victim *Player) {
		victim.sh.alive, victim.sh.hp = true, maxHp
		m.kill(victim, killer.Pid, 0, 0, 0)
		victim.sh.respawnAt = 1 << 40 // stay dead for the test
		g.step(1)                     // events are flushed at the end of a tick
	}
	killB(a, b)
	killB(a, b)
	if st := pa.events(proto.EvStreak); len(st) != 1 || st[0].A != 2 {
		t.Fatalf("double kill event: %+v", st)
	}
	if len(pa.events(proto.EvBounty)) != 0 {
		t.Error("bounty before 3 points")
	}
	killB(a, b)
	if st := pa.events(proto.EvStreak); len(st) != 2 || st[1].A != 3 {
		t.Fatalf("triple kill event: %+v", st)
	}
	bo := pa.events(proto.EvBounty)
	if len(bo) != 1 || bo[0].Pid != 0 || bo[0].A != 3 || bo[0].Target != proto.NoPlayer {
		t.Fatalf("bounty placed: %+v", bo)
	}
	if a.sh.score != 3 || a.sh.flags(m.ms)&proto.FlagBounty == 0 {
		t.Errorf("score=%d flags=%b", a.sh.score, a.sh.flags(m.ms))
	}
	// killing the leader pays 1 + bounty
	killB(b, a)
	if b.sh.score != 4 {
		t.Errorf("claimed bounty: score=%d want 4", b.sh.score)
	}
	bo = pa.events(proto.EvBounty)
	if len(bo) < 2 || bo[1].Pid != 0 || bo[1].A != 3 || bo[1].Target != 1 {
		t.Errorf("bounty claimed event: %+v", bo)
	}
	if a.sh.streak != 0 || a.sh.bounty != 0 {
		t.Errorf("victim keeps streak/bounty: %d %d", a.sh.streak, a.sh.bounty)
	}
}

func TestLagCompensatedHit(t *testing.T) {
	g := newRig(t, proto.ModeFFA, nil)
	g.join("Alice")
	g.join("Bobby")
	g.startMatch()
	m := g.r.m
	target := g.r.players[1].sh
	target.hist = [histLen]histEntry{}
	target.histN, target.histHead = 0, 0
	target.record(1000) // 100 ms ago the target was here...
	target.X, target.Y = 600, 450
	target.hist[0].x, target.hist[0].y = 600, 450
	target.X, target.Y = 600, 480 // ...and now it has moved 30 units away
	target.record(1100)
	target.spawnUntil = 0
	target.alive = true
	fire := func(rewind uint32) bool {
		b := &bullet{id: 1, owner: 0, x: 590, y: 450, vx: bulletSpeed, vy: 0, life: 1, rewind: rewind}
		return !m.advanceBullet(b, 1.0/30, 1100) && target.hp < maxHp
	}
	if fire(0) {
		t.Fatal("without rewind the bullet should miss the moved target")
	}
	if !fire(100) {
		t.Fatal("with a 100 ms rewind the bullet should hit where the shooter saw the target")
	}
}

func TestPosAtInterpolates(t *testing.T) {
	s := &ship{alive: true}
	s.X, s.Y = 300, 0
	for i := 0; i < 5; i++ {
		s.X, s.Y = float32(100*i), 0
		s.record(uint32(1000 + 100*i))
	}
	if x, _, _ := s.posAt(1250); x != 250 {
		t.Errorf("interpolated x = %v want 250", x)
	}
	if x, _, _ := s.posAt(10); x != 0 {
		t.Errorf("older than history = %v want oldest (0)", x)
	}
	if x, _, _ := s.posAt(99999); x != 400 {
		t.Errorf("newer than history = %v want current", x)
	}
}

func TestLagRoulette(t *testing.T) {
	g := newRig(t, proto.ModeLagRoulette, func(c *Config) { c.TimeLimitSec = 600 })
	pa, _ := g.join("Alice")
	pb, _ := g.join("Bobby")
	g.startMatch()
	for i := 0; i < 30*21; i++ { // 21 s: the first round has started
		g.step(1)
	}
	ev := pa.events(proto.EvRoulette)
	if len(ev) != 1 || ev[0].A < 120 || ev[0].A > 180 {
		t.Fatalf("roulette events: %+v", ev)
	}
	lagged := []*fakePeer{pa, pb}[ev[0].Pid]
	if lagged.lag < 120*time.Millisecond || lagged.lag > 180*time.Millisecond {
		t.Errorf("lag not applied: %v", lagged.lag)
	}
	other := []*fakePeer{pb, pa}[ev[0].Pid]
	if other.lag != 0 {
		t.Error("only one player may be lagged")
	}
	g.step(30 * 16) // the lag lasts 15 s
	if lagged.lag != 0 {
		t.Errorf("lag not cleared: %v", lagged.lag)
	}
	if ev := pa.events(proto.EvRoulette); len(ev) != 2 || ev[1].A != 0 {
		t.Errorf("end event: %+v", ev)
	}
}

func TestFFAHasNoRoulette(t *testing.T) {
	g := newRig(t, proto.ModeFFA, func(c *Config) { c.TimeLimitSec = 600 })
	pa, _ := g.join("Alice")
	g.join("Bobby")
	g.startMatch()
	g.step(30 * 45)
	if len(pa.events(proto.EvRoulette)) != 0 {
		t.Error("roulette in ffa")
	}
}

func TestTimeLimitEndsMatch(t *testing.T) {
	g := newRig(t, proto.ModeFFA, func(c *Config) { c.TimeLimitSec = 5 })
	pa, a := g.join("Alice")
	g.join("Bobby")
	g.startMatch()
	a.sh.score = 2
	g.step(30 * 6)
	end := pa.msgs("match_end")
	if len(end) != 1 || end[0]["reason"] != "time" || end[0]["winner"].(float64) != 0 {
		t.Fatalf("match_end: %v", end)
	}
}

func TestStartRules(t *testing.T) {
	g := newRig(t, proto.ModeFFA, nil)
	pa, a := g.join("Alice")
	g.r.handle(startMsg{pa}) // host, but alone and not ready
	if g.r.phase != proto.PhaseLobby || pa.lastError() != proto.ErrNotReady {
		t.Errorf("solo start: phase=%d err=%q", g.r.phase, pa.lastError())
	}
	pb, b := g.join("Bobby")
	a.Ready = true
	g.r.handle(startMsg{pa})
	if g.r.phase != proto.PhaseLobby {
		t.Error("started with an unready player")
	}
	g.r.handle(startMsg{pb})
	if pb.lastError() != proto.ErrNotHost {
		t.Errorf("non-host start: %q", pb.lastError())
	}
	b.Ready = true
	g.r.handle(startMsg{pa})
	if g.r.phase != proto.PhaseCountdown {
		t.Errorf("phase %d", g.r.phase)
	}
	if n := len(pa.msgs("match_start")); n != 1 {
		t.Errorf("match_start frames: %d", n)
	}
	// joining a running match is refused
	if res := g.r.join(&fakePeer{id: "late", connected: true}, "Latecomer"); res.Err != proto.ErrInMatch {
		t.Errorf("late join: %q", res.Err)
	}
}
