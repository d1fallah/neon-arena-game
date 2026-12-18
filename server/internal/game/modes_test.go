package game

import (
	"testing"
	"time"

	"neonarena/server/proto"
)

func TestTeamsFriendlyFireOffAndTeamWin(t *testing.T) {
	g := newRig(t, proto.ModeTeams, nil)
	pa, a := g.join("Alice") // slot 0 -> team 0
	_, b := g.join("Bobby")  // slot 1 -> team 1
	_, c := g.join("Cara")   // slot 2 -> team 0
	_, d := g.join("Danny")  // slot 3 -> team 1
	g.startMatch()
	m := g.r.m
	if m.team[a.Pid] != 0 || m.team[b.Pid] != 1 || m.team[c.Pid] != 0 || m.team[d.Pid] != 1 {
		t.Fatalf("teams: %v", m.team)
	}
	g.place(a, 300, 450)
	g.place(c, 420, 450) // teammate in the line of fire
	g.place(b, 600, 450)
	g.place(d, 1500, 850)
	g.hold(a, proto.BtnFire, 0, 40)
	if c.sh.hp != maxHp {
		t.Errorf("friendly fire: teammate hp %d", c.sh.hp)
	}
	if b.sh.alive {
		t.Fatalf("enemy behind the teammate should be dead (hp %d)", b.sh.hp)
	}
	if m.teamScore[0] != 1 || m.teamScore[1] != 0 {
		t.Errorf("team scores %v", m.teamScore)
	}
	if a.sh.bounty != 0 {
		t.Error("no bounty in team play")
	}
	// one kill short of the target -> the next kill ends the match for team 0
	m.teamScore[0] = g.r.cfg.WinScore - 1
	g.step(70) // b respawns
	g.place(a, 300, 450)
	g.place(b, 600, 450)
	g.place(c, 1500, 100)
	g.hold(a, proto.BtnFire, 0, 40)
	if g.r.phase != proto.PhaseEnded {
		t.Fatalf("phase %d, want ended", g.r.phase)
	}
	ends := pa.msgs("match_end")
	if len(ends) != 1 || ends[0]["winnerTeam"].(float64) != 0 {
		t.Fatalf("match_end: %v", ends)
	}
}

func TestTeamsMineSparesTeammates(t *testing.T) {
	g := newRig(t, proto.ModeTeams, nil)
	_, a := g.join("Alice")
	_, b := g.join("Bobby")
	_, c := g.join("Cara")
	g.startMatch()
	g.place(a, 800, 100)
	g.place(c, 830, 100) // teammate right next to the mine
	g.place(b, 1500, 850)
	m := g.r.m
	m.mines = append(m.mines, &mine{id: 1, owner: uint8(a.Pid), x: 810, y: 100, armAt: 0, expireAt: m.ms + 5000, armed: true})
	m.blast(m.mines[0])
	if c.sh.hp != maxHp {
		t.Errorf("teammate took mine damage: %d", c.sh.hp)
	}
	if a.sh.hp == maxHp {
		t.Error("the owner is still hurt by their own mine")
	}
}

func TestKingOfTheHill(t *testing.T) {
	g := newRig(t, proto.ModeKoTH, nil)
	_, a := g.join("Alice")
	_, b := g.join("Bobby")
	g.startMatch()
	m := g.r.m
	h := g.r.m.mp.Hills[0]
	if g.r.m.rules().WinScore != kothWin || g.r.m.rules().HillPeriod != hillPeriodS {
		t.Fatalf("rules %+v", g.r.m.rules())
	}
	g.place(a, h.X, h.Y)
	g.place(b, 100, 100)
	g.step(95) // ~3 s alone on the hill
	if a.sh.score < 2 || a.sh.score > 4 {
		t.Fatalf("hill score %d after ~3 s", a.sh.score)
	}
	before := a.sh.score
	g.place(b, h.X+20, h.Y) // contested: nobody scores
	g.step(95)
	if a.sh.score != before || b.sh.score != 0 {
		t.Errorf("contested hill scored: a=%d b=%d", a.sh.score, b.sh.score)
	}
	if m.stormR != stormStartR {
		t.Error("the storm must stay off in King of the Hill")
	}
	// kills do not score in this mode
	g.place(b, 100, 100)
	m.kill(b, a.Pid, 0, 100, 100)
	if a.sh.score != before || a.sh.kills != 1 {
		t.Errorf("kill scored in KotH: score %d kills %d", a.sh.score, a.sh.kills)
	}
	// reaching the target wins
	a.sh.score = kothWin - 1
	m.hillAcc[a.Pid] = 0.99
	g.place(a, h.X, h.Y)
	g.step(5)
	if g.r.phase != proto.PhaseEnded {
		t.Fatalf("phase %d, want ended", g.r.phase)
	}
}

func TestHillMovesWithTheClock(t *testing.T) {
	g := newRig(t, proto.ModeKoTH, nil)
	g.join("Alice")
	g.join("Bobby")
	g.startMatch()
	m := g.r.m
	h0 := m.activeHill()
	m.ms = m.playStart + hillPeriodS*1000 + 5
	if h1 := m.activeHill(); h1 == h0 {
		t.Error("the hill should have moved after one period")
	}
	m.ms = m.playStart + int64(len(m.mp.Hills))*hillPeriodS*1000 + 5
	if m.activeHill() != h0 {
		t.Error("the hill list should wrap around")
	}
}

func TestLagBomb(t *testing.T) {
	g := newRig(t, proto.ModeFFA, nil)
	pa, a := g.join("Alice")
	pb, b := g.join("Bobby")
	g.startMatch()
	mp := g.r.m.mp
	bomb := -1
	for i, pk := range mp.Pickups {
		if pk.Kind == PickLagBomb {
			bomb = i
		}
	}
	if bomb < 0 {
		t.Fatal("the map has no lag bomb pickup")
	}
	g.place(b, 200, 200)
	g.place(a, mp.Pickups[bomb].X, mp.Pickups[bomb].Y)
	g.step(2)
	if b.Peer.Lag() != lagBombDelay*time.Millisecond {
		t.Fatalf("victim lag %v", b.Peer.Lag())
	}
	if a.Peer.Lag() != 0 {
		t.Error("the thrower must not be delayed")
	}
	evs := pb.events(proto.EvRoulette)
	if len(evs) == 0 || evs[0].A&lagBombFlag == 0 || evs[0].A&^lagBombFlag != lagBombDelay || int(evs[0].Pid) != b.Pid {
		t.Fatalf("lag bomb event: %+v", evs)
	}
	_ = pa
	g.step(lagBombMs/33 + 5)
	if b.Peer.Lag() != 0 {
		t.Errorf("lag should end after %d ms, still %v", lagBombMs, b.Peer.Lag())
	}
}

func TestLagBombNeedsATarget(t *testing.T) {
	g := newRig(t, proto.ModeFFA, func(c *Config) { c.AllowSolo = true })
	_, a := g.join("Alice")
	g.startMatch()
	mp := g.r.m.mp
	for i, pk := range mp.Pickups {
		if pk.Kind == PickLagBomb {
			g.place(a, pk.X, pk.Y)
			g.step(2)
			if g.r.m.pickupMask&(1<<uint(i)) == 0 {
				t.Error("with no enemy the lag bomb pickup must stay on the map")
			}
		}
	}
}
