package game

import (
	"math"
	"math/rand/v2"
	"sort"
	"time"

	"neonarena/server/internal/cpu"
	"neonarena/server/proto"
)

// Gameplay constants. Timers are in simulated milliseconds (tick * 1000 / tickRate),
// cooldowns that the client also predicts are in input steps (1/60 s).
const (
	bulletSpeed  = 900.0 // units per second
	bulletLife   = 1.2   // seconds
	bulletR      = 4
	maxHp        = 100
	maxAmmo      = 24
	bulletDamage = 20
	fireCdSteps  = 8
	fireCdOver   = 4
	ammoRegen    = 12 // steps per ammo point
	respawnMs    = 2000
	spawnProtMs  = 1000
	shieldHP     = 60
	shieldMs     = 5000
	overdriveMs  = 6000
	pickupRespMs = 15000
	pickupR      = 18
	mineArmMs    = 1000
	mineTrigR    = 34
	mineBlastR   = 90
	mineDamage   = 60
	mineLifeMs   = 30000
	stormCx      = 800
	stormCy      = 450
	stormStartR  = 930
	stormMinR    = 160
	stormDps     = 8
	stormWarnMs  = 10000
	stormShrinkM = 20000
	rouletteGap  = 20000
	rouletteLen  = 15000
	histLen      = 40
	maxRewindMs  = 250
	maxQueued    = 64
	bountyMinSc  = 3
	maxBudget    = 8
	lagBombMs    = 4000   // Lag Bomb: how long the victim is delayed
	lagBombDelay = 200    // ms added each way
	kothWin      = 60     // King of the Hill: points (seconds alone on the hill) to win
	hillPeriodS  = 40     // seconds before the hill moves
	lagBombFlag  = 0x8000 // set in the roulette event's A field when the lag comes from a Lag Bomb
)

var (
	stormStarts  = [...]int64{60000, 120000, 180000, 240000}
	stormTargets = [...]float32{600, 430, 300, 160}
)

type qinput struct {
	seq     uint32
	buttons uint8
	aim     uint16
	vt      uint32
	due     time.Time
}

type histEntry struct {
	t     uint32
	x, y  float32
	alive bool
}

type ship struct {
	Body
	alive          bool
	hp, ammo       int
	fireCd, ammoT  int
	aim            uint16
	lastSeq        uint32
	seen           bool
	lastQueued     uint32
	q              []qinput
	budget         float64
	score, kills   int
	deaths, streak int
	shieldHp       int
	shieldUntil    int64
	overUntil      int64
	hasMine        bool
	minePrev       bool
	spawnUntil     int64
	respawnAt      int64
	bounty         int
	stormAcc       float64
	hist           [histLen]histEntry
	histN          int
	histHead       int
}

type bullet struct {
	id     uint32
	owner  uint8
	x, y   float32
	vx, vy float32
	life   float32
	rewind uint32 // ms the shooter was looking into the past when firing
}

type mine struct {
	id       uint8
	owner    uint8
	x, y     float32
	armAt    int64
	expireAt int64
	armed    bool
}

type match struct {
	r       *Room
	mp      *Map
	rng     *rand.Rand
	tick    uint32
	ms      int64 // simulated ms
	lastNow time.Time

	countdownEnd int64
	playStart    int64
	endAt        int64

	bullets      []*bullet
	nextBulletID uint32
	mines        []*mine
	nextMineID   uint8

	pickupMask   uint32
	pickupRespAt [8]int64

	stormR      float32
	stormFrom   float32
	stormTo     float32
	stormT0     int64
	stormT1     int64
	stormIdx    int
	stormWarn   int // next phase index to warn about
	leader      int // pid holding the bounty, -1 none
	roulettePid int
	rouletteAt  int64
	rouletteOff int64

	team      [MaxPlayers]int // Teams mode: 0 or 1 per player slot
	teamScore [2]int
	hillAcc   [MaxPlayers]float64
	bombOff   [MaxPlayers]int64 // Lag Bomb: when the victim's extra lag ends (0 = none)

	events []proto.Event
}

// ---- lifecycle -------------------------------------------------------------

func (r *Room) beginCountdown(now time.Time) {
	seed := uint64(r.cfg.Seed)
	if seed == 0 {
		seed = uint64(time.Now().UnixNano())
	}
	m := &match{
		r: r, mp: GridCore(), rng: rand.New(rand.NewPCG(seed, seed^0x9e3779b97f4a7c15)),
		lastNow: now, leader: -1, roulettePid: -1, stormR: stormStartR,
	}
	m.countdownEnd = int64(r.cfg.CountdownSec) * 1000
	m.pickupMask = (1 << uint(len(m.mp.Pickups))) - 1
	r.m = m
	r.phase = proto.PhaseCountdown
	i := 0
	for _, p := range r.players {
		if p == nil {
			continue
		}
		m.team[p.Pid] = i % 2 // alternate by slot order
		sp := m.mp.Spawns[i%len(m.mp.Spawns)]
		i++
		p.sh = &ship{Body: Body{X: sp.X, Y: sp.Y}, alive: true, hp: maxHp, ammo: maxAmmo}
		p.Peer.ResetBaseline()
	}
	for _, p := range r.players {
		if p != nil {
			p.Peer.Send(m.startFrame(p))
		}
	}
	r.broadcastList()
}

func (r *Room) endMatch(abort bool) {
	if r.m == nil {
		return
	}
	for _, p := range r.players {
		if p != nil {
			p.sh = nil
			p.Ready = false
			p.Peer.SetLag(0)
		}
	}
	r.m = nil
	r.phase = proto.PhaseLobby
	if !abort {
		r.broadcastList()
	}
}

func (m *match) rules() proto.Rules {
	r := m.r
	win := r.cfg.WinScore
	if r.mode == proto.ModeKoTH {
		win = kothWin
	}
	return proto.Rules{
		TickRate: r.cfg.TickRate, StepsPerSecond: StepsPerSec, ShipRadius: ShipR, MoveStep: MoveStep,
		DashStep: DashStep, DashSteps: DashSteps, DashCooldownSteps: DashCdSteps,
		BulletSpeed: bulletSpeed, BulletLife: bulletLife, BulletRadius: bulletR,
		MaxHp: maxHp, MaxAmmo: maxAmmo, Damage: bulletDamage, WinScore: win,
		TimeLimit: r.cfg.TimeLimitSec, RespawnMs: respawnMs,
		StormCenterX: stormCx, StormCenterY: stormCy, StormStart: stormStartR, StormMin: stormMinR, InterpMs: 100,
		HillPeriod: hillPeriodS,
	}
}

func (m *match) startFrame(p *Player) *proto.Frame {
	left := int((m.countdownEnd-m.ms)/1000) + 1
	if m.r.phase != proto.PhaseCountdown {
		left = 0
	}
	return proto.JSONFrame(&proto.MatchStart{
		Type: proto.TMatchStart, Mode: m.r.mode, Countdown: left, Pid: p.Pid,
		Map:   proto.MapDef{W: m.mp.W, H: m.mp.H, Obstacles: m.mp.Obstacles, Spawns: m.mp.Spawns, Pickups: m.mp.Pickups, Hills: m.mp.Hills},
		Rules: m.rules(), Team: m.team[p.Pid], Teams: m.teamList(),
	})
}

func (m *match) playerRemoved(p *Player) {
	r := m.r
	p.sh = nil
	if r.phase == proto.PhaseEnded {
		return
	}
	n, last := 0, -1
	for _, q := range r.players {
		if q != nil {
			n++
			last = q.Pid
		}
	}
	if n == 1 && !r.cfg.AllowSolo {
		m.finish(last, "forfeit")
	}
}

// ---- input -----------------------------------------------------------------

func (r *Room) input(msg inputMsg) {
	p := r.find(msg.peer)
	if p == nil || p.sh == nil || r.phase != proto.PhasePlaying {
		return
	}
	s := p.sh
	due := msg.at.Add(msg.peer.Lag())
	for i := 0; i < msg.in.N; i++ {
		seq := msg.in.Seq + uint32(i)
		if s.seen && int32(seq-s.lastQueued) <= 0 {
			continue // duplicate or out of order
		}
		s.seen, s.lastQueued = true, seq
		if len(s.q) >= maxQueued {
			s.q = s.q[1:]
		}
		it := msg.in.Items[i]
		s.q = append(s.q, qinput{seq: seq, buttons: it.Buttons, aim: it.Aim, vt: msg.in.VT, due: due})
	}
}

func (m *match) processInputs(now time.Time) {
	elapsed := now.Sub(m.lastNow).Seconds()
	if elapsed <= 0 || elapsed > 0.25 {
		elapsed = 1 / float64(m.r.cfg.TickRate)
	}
	for _, p := range m.r.players {
		if p == nil || p.sh == nil {
			continue
		}
		s := p.sh
		s.budget += elapsed * StepsPerSec
		if s.budget > maxBudget {
			s.budget = maxBudget
		}
		for len(s.q) > 0 && s.budget >= 1 && !s.q[0].due.After(now) {
			in := s.q[0]
			s.q = s.q[1:]
			s.budget--
			m.applyInput(p, in)
		}
	}
}

func (m *match) clock() uint32 { return m.r.nowMs() }

func (m *match) applyInput(p *Player, in qinput) {
	s := p.sh
	s.lastSeq = in.seq
	if !s.alive {
		return
	}
	if Step(&s.Body, in.buttons, m.mp) {
		m.emit(proto.Event{Kind: proto.EvDash, Pid: uint8(p.Pid)})
	}
	s.aim = in.aim
	if s.fireCd > 0 {
		s.fireCd--
	}
	if s.ammoT++; s.ammoT >= ammoRegen {
		s.ammoT = 0
		if s.ammo < maxAmmo {
			s.ammo++
		}
	}
	if in.buttons&proto.BtnFire != 0 && s.fireCd == 0 && s.ammo > 0 {
		s.ammo--
		s.fireCd = fireCdSteps
		if m.ms < s.overUntil {
			s.fireCd = fireCdOver
		}
		m.fire(p, s, in)
	}
	press := in.buttons&proto.BtnMine != 0
	if press && !s.minePrev && s.hasMine {
		s.hasMine = false
		m.placeMine(p.Pid, s)
	}
	s.minePrev = press
}

func (m *match) fire(p *Player, s *ship, in qinput) {
	ang := proto.DAng(s.aim)
	dx, dy := float32(math.Cos(ang)), float32(math.Sin(ang))
	x := float32(s.X + float32(dx*(ShipR+2)))
	y := float32(s.Y + float32(dy*(ShipR+2)))
	var rewind uint32
	if m.r.cfg.LagComp && in.vt != 0 {
		d := int64(m.clock()) - int64(in.vt)
		if d < 0 {
			d = 0
		}
		if d > maxRewindMs {
			d = maxRewindMs
		}
		rewind = uint32(d)
	}
	m.nextBulletID++
	b := &bullet{id: m.nextBulletID, owner: uint8(p.Pid), x: x, y: y,
		vx: float32(dx * bulletSpeed), vy: float32(dy * bulletSpeed), life: bulletLife, rewind: rewind}
	m.bullets = append(m.bullets, b)
	m.emit(proto.Event{Kind: proto.EvShot, Pid: b.owner, ID: b.id, X: x, Y: y, Ang: float32(ang)})
}

func (m *match) emit(e proto.Event) { m.events = append(m.events, e) }

// ---- tick ------------------------------------------------------------------

func (r *Room) tickMatch(now time.Time) {
	m := r.m
	if m == nil {
		return
	}
	t0 := cpu.Nanotime()
	m.tick++
	m.ms = int64(m.tick) * 1000 / int64(r.cfg.TickRate)
	switch r.phase {
	case proto.PhaseCountdown:
		if m.ms >= m.countdownEnd {
			r.phase = proto.PhasePlaying
			m.playStart = m.ms
			m.rouletteAt = m.ms + rouletteGap
			r.broadcastList()
		}
	case proto.PhasePlaying:
		m.play(now)
	case proto.PhaseEnded:
		if m.ms >= m.endAt {
			r.endMatch(false)
			recordTick(time.Duration(cpu.Nanotime() - t0))
			return
		}
	}
	m.lastNow = now
	m.sendSnapshots()
	recordTick(time.Duration(cpu.Nanotime() - t0))
}

func (m *match) play(now time.Time) {
	m.processInputs(now)
	m.updateShips()
	m.stepBullets()
	m.stepMines()
	m.stepPickups()
	m.stepStorm()
	m.stepRoulette()
	m.stepLagBombs()
	m.stepHill()
	m.record()
	if m.r.phase != proto.PhasePlaying {
		return
	}
	if m.ms-m.playStart >= int64(m.r.cfg.TimeLimitSec)*1000 {
		m.finish(m.timeoutWinner(), "time")
	}
}

func (m *match) ships() []*Player {
	out := make([]*Player, 0, MaxPlayers)
	for _, p := range m.r.players {
		if p != nil && p.sh != nil {
			out = append(out, p)
		}
	}
	return out
}

func (m *match) updateShips() {
	for _, p := range m.ships() {
		s := p.sh
		if !s.alive && m.ms >= s.respawnAt {
			m.respawn(p)
		}
	}
}

func (m *match) respawn(p *Player) {
	s := p.sh
	x, y := m.pickSpawn(p)
	*s = ship{Body: Body{X: x, Y: y}, alive: true, hp: maxHp, ammo: maxAmmo,
		lastSeq: s.lastSeq, seen: s.seen, lastQueued: s.lastQueued, q: s.q, budget: s.budget,
		score: s.score, kills: s.kills, deaths: s.deaths, bounty: s.bounty, spawnUntil: m.ms + spawnProtMs,
		hist: s.hist, histN: s.histN, histHead: s.histHead, aim: s.aim}
	m.emit(proto.Event{Kind: proto.EvRespawn, Pid: uint8(p.Pid), X: x, Y: y})
}

// pickSpawn chooses the spawn point farthest from living ships, preferring points inside the storm.
func (m *match) pickSpawn(who *Player) (float32, float32) {
	bestD, bi := float32(-1), -1
	for i, sp := range m.mp.Spawns {
		if dist2(sp.X, sp.Y, stormCx, stormCy) > (m.stormR-40)*(m.stormR-40) {
			continue
		}
		d := float32(1e9)
		for _, q := range m.ships() {
			if q == who || !q.sh.alive {
				continue
			}
			if dd := dist2(sp.X, sp.Y, q.sh.X, q.sh.Y); dd < d {
				d = dd
			}
		}
		if d > bestD {
			bestD, bi = d, i
		}
	}
	if bi < 0 {
		return float32(stormCx) + float32(m.rng.IntN(81)-40), float32(stormCy) + float32(m.rng.IntN(81)-40)
	}
	return m.mp.Spawns[bi].X, m.mp.Spawns[bi].Y
}

func dist2(ax, ay, bx, by float32) float32 {
	dx, dy := ax-bx, ay-by
	return dx*dx + dy*dy
}

// ---- lag compensation ------------------------------------------------------

func (s *ship) record(t uint32) {
	s.hist[s.histHead] = histEntry{t: t, x: s.X, y: s.Y, alive: s.alive}
	s.histHead = (s.histHead + 1) % histLen
	if s.histN < histLen {
		s.histN++
	}
}

func (m *match) record() {
	t := m.clock()
	for _, p := range m.ships() {
		p.sh.record(t)
	}
}

// posAt returns where the ship was at server time t, interpolating the history.
func (s *ship) posAt(t uint32) (x, y float32, alive bool) {
	if s.histN == 0 {
		return s.X, s.Y, s.alive
	}
	var prev *histEntry
	for i := 0; i < s.histN; i++ { // oldest to newest
		e := &s.hist[(s.histHead-s.histN+i+histLen*2)%histLen]
		if int32(e.t-t) >= 0 { // e is at or after t
			if prev == nil {
				return e.x, e.y, e.alive
			}
			span := float32(e.t - prev.t)
			if span <= 0 {
				return e.x, e.y, e.alive
			}
			f := float32(t-prev.t) / span
			return prev.x + (e.x-prev.x)*f, prev.y + (e.y-prev.y)*f, e.alive && prev.alive
		}
		prev = e
	}
	return s.X, s.Y, s.alive // t is newer than the history: current state
}

// ---- bullets ---------------------------------------------------------------

func (m *match) stepBullets() {
	dt := float32(1) / float32(m.r.cfg.TickRate)
	now := m.clock()
	alive := m.bullets[:0]
	for _, b := range m.bullets {
		if m.advanceBullet(b, dt, now) {
			alive = append(alive, b)
		}
	}
	for i := len(alive); i < len(m.bullets); i++ {
		m.bullets[i] = nil
	}
	m.bullets = alive
}

// advanceBullet moves a bullet one tick in small sub-steps; it returns false when the bullet is gone.
func (m *match) advanceBullet(b *bullet, dt float32, now uint32) bool {
	const sub = 8
	steps := int(math.Ceil(float64(bulletSpeed*dt) / sub))
	sdt := dt / float32(steps)
	for i := 0; i < steps; i++ {
		b.x += b.vx * sdt
		b.y += b.vy * sdt
		b.life -= sdt
		if b.life <= 0 || b.x < 0 || b.y < 0 || b.x > m.mp.W || b.y > m.mp.H || m.inObstacle(b.x, b.y) {
			return false
		}
		for _, p := range m.ships() {
			s := p.sh
			if uint8(p.Pid) == b.owner || !s.alive || m.sameTeam(int(b.owner), p.Pid) {
				continue
			}
			x, y, alive := s.X, s.Y, true
			if b.rewind > 0 {
				x, y, alive = s.posAt(now - b.rewind)
			}
			if !alive || dist2(b.x, b.y, x, y) >= (ShipR+bulletR)*(ShipR+bulletR) {
				continue
			}
			m.hit(b, p)
			return false
		}
	}
	return true
}

func (m *match) inObstacle(x, y float32) bool {
	for i := range m.mp.Obstacles {
		o := &m.mp.Obstacles[i]
		if o.Shape == "circle" {
			if dist2(x, y, o.X, o.Y) < o.R*o.R {
				return true
			}
		} else if x >= o.X && x <= o.X+o.W && y >= o.Y && y <= o.Y+o.H {
			return true
		}
	}
	return false
}

func (m *match) hit(b *bullet, target *Player) {
	s := target.sh
	ev := proto.Event{Kind: proto.EvHit, Pid: b.owner, Target: uint8(target.Pid), ID: b.id, X: b.x, Y: b.y}
	if m.ms < s.spawnUntil {
		m.emit(ev) // absorbed by spawn protection: a = 0
		return
	}
	dmg := bulletDamage
	if s.shieldHp > 0 && m.ms < s.shieldUntil {
		ab := min(dmg, s.shieldHp)
		s.shieldHp -= ab
		dmg -= ab
		ev.B = 1
	}
	ev.A = uint32(bulletDamage)
	m.emit(ev)
	if dmg > 0 {
		s.hp -= dmg
		if s.hp <= 0 {
			m.kill(target, int(b.owner), 0, b.x, b.y)
		}
	}
}

// ---- kills, streaks, bounty ------------------------------------------------

func (m *match) kill(victim *Player, killerPid int, cause uint32, x, y float32) {
	v := victim.sh
	if !v.alive {
		return
	}
	v.alive = false
	v.hp = 0
	v.deaths++
	v.respawnAt = m.ms + respawnMs
	v.hasMine, v.shieldHp, v.shieldUntil, v.overUntil = false, 0, 0, 0
	v.DashLeft = 0
	lostBounty := v.bounty
	v.streak = 0
	v.bounty = 0

	ev := proto.Event{Kind: proto.EvKill, Pid: proto.NoPlayer, Target: uint8(victim.Pid), X: x, Y: y, A: cause}
	var killer *Player
	if killerPid >= 0 && killerPid < MaxPlayers && killerPid != victim.Pid {
		killer = m.r.players[killerPid]
	}
	if killer != nil && killer.sh != nil {
		k := killer.sh
		k.kills++
		k.streak++
		gain := 1
		if lostBounty > 0 {
			gain += lostBounty
			m.emit(proto.Event{Kind: proto.EvBounty, Pid: uint8(victim.Pid), A: uint32(lostBounty), Target: uint8(killer.Pid)})
		}
		if m.isKoTH() {
			gain = 0 // King of the Hill: only the hill scores
		}
		k.score = min(255, k.score+gain)
		if m.isTeams() {
			m.teamScore[m.team[killer.Pid]]++
		}
		ev.Pid, ev.B, ev.C = uint8(killer.Pid), uint32(k.streak), uint32(k.score)
		m.emit(ev)
		if k.streak >= 2 {
			m.emit(proto.Event{Kind: proto.EvStreak, Pid: uint8(killer.Pid), A: uint32(k.streak)})
		}
		m.updateBounty()
		if m.isTeams() {
			if m.teamScore[m.team[killer.Pid]] >= m.r.cfg.WinScore {
				m.finish(killer.Pid, "score")
			}
		} else if !m.isKoTH() && k.score >= m.r.cfg.WinScore {
			m.finish(killer.Pid, "score")
		}
		return
	}
	m.emit(ev)
	m.updateBounty()
}

// updateBounty puts the bounty on the sole leader once they have bountyMinSc points.
func (m *match) updateBounty() {
	if m.isTeams() || m.isKoTH() {
		return // no bounty in team or hill play
	}
	best, second, bp := -1, -1, -1
	for _, p := range m.ships() {
		sc := p.sh.score
		switch {
		case sc > best:
			best, second, bp = sc, best, p.Pid
		case sc > second:
			second = sc
		}
	}
	newLeader := -1
	if best >= bountyMinSc && best > second {
		newLeader = bp
	}
	for _, p := range m.ships() {
		if p.Pid != newLeader {
			p.sh.bounty = 0
		}
	}
	if newLeader < 0 {
		m.leader = -1
		return
	}
	s := m.r.players[newLeader].sh
	val := max(1, min(s.streak, 5))
	if newLeader != m.leader || val != s.bounty {
		s.bounty = val
		m.emit(proto.Event{Kind: proto.EvBounty, Pid: uint8(newLeader), A: uint32(val), Target: proto.NoPlayer})
	}
	m.leader = newLeader
}

// ---- mines -----------------------------------------------------------------

func (m *match) placeMine(pid int, s *ship) {
	for used := true; used; {
		m.nextMineID++
		used = false
		for _, mn := range m.mines {
			if mn.id == m.nextMineID {
				used = true
			}
		}
	}
	mn := &mine{id: m.nextMineID, owner: uint8(pid), x: s.X, y: s.Y, armAt: m.ms + mineArmMs, expireAt: m.ms + mineLifeMs}
	m.mines = append(m.mines, mn)
	m.emit(proto.Event{Kind: proto.EvMinePlaced, ID: uint32(mn.id), Pid: mn.owner, X: mn.x, Y: mn.y})
}

func (m *match) stepMines() {
	keep := m.mines[:0]
	for _, mn := range m.mines {
		if !mn.armed && m.ms >= mn.armAt {
			mn.armed = true
			m.emit(proto.Event{Kind: proto.EvMineArmed, ID: uint32(mn.id)})
		}
		trig := m.ms >= mn.expireAt
		if mn.armed && !trig {
			for _, p := range m.ships() {
				if p.sh.alive && uint8(p.Pid) != mn.owner && !m.sameTeam(int(mn.owner), p.Pid) && dist2(p.sh.X, p.sh.Y, mn.x, mn.y) < mineTrigR*mineTrigR {
					trig = true
					break
				}
			}
		}
		if !trig {
			keep = append(keep, mn)
			continue
		}
		m.emit(proto.Event{Kind: proto.EvMineExploded, ID: uint32(mn.id), X: mn.x, Y: mn.y})
		m.blast(mn) // does nothing for an expired mine
	}
	for i := len(keep); i < len(m.mines); i++ {
		m.mines[i] = nil
	}
	m.mines = keep
}

func (m *match) blast(mn *mine) {
	if m.ms >= mn.expireAt {
		return // expired: removed without damage
	}
	for _, p := range m.ships() {
		s := p.sh
		if !s.alive || m.ms < s.spawnUntil || dist2(s.X, s.Y, mn.x, mn.y) > mineBlastR*mineBlastR ||
			(uint8(p.Pid) != mn.owner && m.sameTeam(int(mn.owner), p.Pid)) {
			continue
		}
		dmg := mineDamage
		if s.shieldHp > 0 && m.ms < s.shieldUntil {
			ab := min(dmg, s.shieldHp)
			s.shieldHp -= ab
			dmg -= ab
		}
		s.hp -= dmg
		if s.hp <= 0 {
			m.kill(p, int(mn.owner), 1, s.X, s.Y)
		}
	}
}

// ---- pickups, storm, roulette ------------------------------------------------

func (m *match) stepPickups() {
	for i, pk := range m.mp.Pickups {
		bit := uint32(1) << uint(i)
		if m.pickupMask&bit == 0 {
			if m.ms >= m.pickupRespAt[i] {
				m.pickupMask |= bit
			}
			continue
		}
		for _, p := range m.ships() {
			s := p.sh
			if !s.alive || dist2(s.X, s.Y, pk.X, pk.Y) > (ShipR+pickupR)*(ShipR+pickupR) {
				continue
			}
			switch pk.Kind {
			case PickShield:
				s.shieldHp, s.shieldUntil = shieldHP, m.ms+shieldMs
			case PickOverdrive:
				s.overUntil = m.ms + overdriveMs
			case PickLagBomb:
				t := m.nearestEnemy(p)
				if t == nil {
					continue // nobody to hit: keep the pickup
				}
				m.lagBomb(t)
			case PickMine:
				if s.hasMine {
					continue
				}
				s.hasMine = true
			}
			m.pickupMask &^= bit
			m.pickupRespAt[i] = m.ms + pickupRespMs
			m.emit(proto.Event{Kind: proto.EvPickup, Pid: uint8(p.Pid), A: uint32(pk.Kind), B: uint32(i)})
			break
		}
	}
}

func (m *match) stepStorm() {
	if m.isKoTH() {
		return // the hill is the pressure in this mode
	}
	t := m.ms - m.playStart
	if m.stormWarn < len(stormStarts) && t >= stormStarts[m.stormWarn]-stormWarnMs {
		m.emit(proto.Event{Kind: proto.EvStormWarning, Ms: stormWarnMs})
		m.stormWarn++
	}
	if m.stormIdx < len(stormStarts) && t >= stormStarts[m.stormIdx] {
		m.stormFrom, m.stormTo = m.stormR, stormTargets[m.stormIdx]
		m.stormT0, m.stormT1 = m.ms, m.ms+stormShrinkM
		m.emit(proto.Event{Kind: proto.EvStormShrink, A: uint32(proto.QPos(m.stormTo)), Ms: stormShrinkM})
		m.stormIdx++
	}
	if m.stormT1 > 0 {
		if m.ms >= m.stormT1 {
			m.stormR, m.stormT1 = m.stormTo, 0
		} else {
			f := float32(m.ms-m.stormT0) / float32(m.stormT1-m.stormT0)
			m.stormR = m.stormFrom + (m.stormTo-m.stormFrom)*f
		}
	}
	for _, p := range m.ships() {
		s := p.sh
		if !s.alive || dist2(s.X, s.Y, stormCx, stormCy) <= m.stormR*m.stormR {
			continue
		}
		s.stormAcc += stormDps / float64(m.r.cfg.TickRate)
		if w := int(s.stormAcc); w > 0 {
			s.stormAcc -= float64(w)
			s.hp -= w
			if s.hp <= 0 {
				m.kill(p, proto.NoPlayer, 2, s.X, s.Y)
			}
		}
	}
}

func (m *match) stepRoulette() {
	if m.r.mode != proto.ModeLagRoulette {
		return
	}
	if m.roulettePid >= 0 && m.ms >= m.rouletteOff {
		if p := m.r.players[m.roulettePid]; p != nil {
			p.Peer.SetLag(0)
		}
		m.emit(proto.Event{Kind: proto.EvRoulette, Pid: uint8(m.roulettePid), A: 0})
		m.roulettePid = -1
	}
	if m.roulettePid >= 0 || m.ms < m.rouletteAt {
		return
	}
	var cands []*Player
	for _, p := range m.ships() {
		if p.Peer.Connected() {
			cands = append(cands, p)
		}
	}
	m.rouletteAt = m.ms + rouletteGap
	if len(cands) == 0 {
		return
	}
	p := cands[m.rng.IntN(len(cands))]
	delay := 150 + m.rng.IntN(61) - 30
	p.Peer.SetLag(time.Duration(delay) * time.Millisecond)
	m.roulettePid = p.Pid
	m.rouletteOff = m.ms + rouletteLen
	m.emit(proto.Event{Kind: proto.EvRoulette, Pid: uint8(p.Pid), A: uint32(delay)})
}

// ---- end of match ------------------------------------------------------------

// timeoutWinner picks the winner when the clock runs out: best player, or in Teams mode the top scorer of the leading team.
func (m *match) timeoutWinner() int {
	if !m.isTeams() {
		return m.bestPlayer()
	}
	lt := m.leadingTeam()
	if lt < 0 {
		return -1
	}
	best := -1
	var bs *ship
	for _, p := range m.ships() {
		if m.team[p.Pid] == lt && (bs == nil || p.sh.score > bs.score) {
			best, bs = p.Pid, p.sh
		}
	}
	return best
}

func (m *match) bestPlayer() int {
	best := -1
	var bs *ship
	for _, p := range m.ships() {
		s := p.sh
		if bs == nil || s.score > bs.score || (s.score == bs.score && s.deaths < bs.deaths) {
			best, bs = p.Pid, s
		}
	}
	return best
}

func (m *match) finish(winner int, reason string) {
	r := m.r
	if r.phase == proto.PhaseEnded {
		return
	}
	r.phase = proto.PhaseEnded
	m.endAt = m.ms + int64(r.cfg.EndedSec)*1000
	for _, p := range r.players {
		if p != nil {
			p.Peer.SetLag(0)
		}
	}
	var scores []proto.ScoreEntry
	for _, p := range m.ships() {
		s := p.sh
		scores = append(scores, proto.ScoreEntry{Pid: p.Pid, Name: p.Name, Kills: s.kills, Deaths: s.deaths, Score: s.score, Team: m.team[p.Pid]})
	}
	sort.SliceStable(scores, func(i, j int) bool {
		if scores[i].Score != scores[j].Score {
			return scores[i].Score > scores[j].Score
		}
		return scores[i].Deaths < scores[j].Deaths
	})
	if winner < 0 {
		winner = proto.NoPlayer
	}
	if scores == nil {
		scores = []proto.ScoreEntry{}
	}
	winnerTeam := -1
	var teamScores []int
	if m.isTeams() {
		teamScores = []int{m.teamScore[0], m.teamScore[1]}
		if winner != proto.NoPlayer {
			winnerTeam = m.team[winner]
		}
	}
	r.broadcast(proto.JSONFrame(&proto.MatchEnd{Type: proto.TMatchEnd, Winner: winner, WinnerTeam: winnerTeam, TeamScores: teamScores, Reason: reason, Scores: scores}))
	r.broadcastList()
}

// ---- snapshots ---------------------------------------------------------------

func (s *ship) flags(ms int64) uint8 {
	var f uint8
	if s.alive {
		f |= proto.FlagAlive
	}
	if s.shieldHp > 0 && ms < s.shieldUntil {
		f |= proto.FlagShield
	}
	if ms < s.overUntil {
		f |= proto.FlagOverdrive
	}
	if s.hasMine {
		f |= proto.FlagMine
	}
	if ms < s.spawnUntil {
		f |= proto.FlagSpawnProt
	}
	if s.DashLeft > 0 {
		f |= proto.FlagDashing
	}
	if s.bounty > 0 {
		f |= proto.FlagBounty
	}
	return f
}

func tenths(until, now int64) uint8 {
	if until <= now {
		return 0
	}
	return uint8(min(255, (until-now+99)/100))
}

func (m *match) clockSeconds() uint16 {
	r := m.r
	switch r.phase {
	case proto.PhaseCountdown:
		return uint16(max(0, (m.countdownEnd-m.ms+999)/1000))
	case proto.PhasePlaying:
		return uint16(max(0, int64(r.cfg.TimeLimitSec)-(m.ms-m.playStart)/1000))
	}
	return 0
}

func (m *match) sendSnapshots() {
	r := m.r
	ships := m.ships()
	players := make([]proto.PlayerState, 0, len(ships))
	for _, p := range ships {
		s := p.sh
		players = append(players, proto.PlayerState{
			Pid: uint8(p.Pid), X: proto.QPos(s.X), Y: proto.QPos(s.Y), Ang: s.aim,
			Hp: uint8(max(0, s.hp)), Flags: s.flags(m.ms), Score: uint8(min(255, s.score)),
		})
	}
	var mines []proto.MineState
	for _, mn := range m.mines {
		a := uint8(0)
		if mn.armed {
			a = 1
		}
		mines = append(mines, proto.MineState{ID: mn.id, Pid: mn.owner, X: proto.QPos(mn.x), Y: proto.QPos(mn.y), Armed: a})
	}
	base := proto.Snapshot{
		Tick: m.tick, TimeMs: m.clock(), Phase: uint8(r.phase), Clock: m.clockSeconds(),
		Players: players, Pickups: m.pickupMask, Mines: mines, StormR: proto.QPos(m.stormR),
	}
	for _, p := range ships {
		s := p.sh
		sn := base
		sn.SelfPid = uint8(p.Pid)
		sn.Ack = s.lastSeq
		sn.Self = proto.SelfState{
			X: s.X, Y: s.Y, DashLeft: s.DashLeft, DashCd: s.DashCd, MoveDir: s.MoveDir,
			Hp: uint8(max(0, s.hp)), Ammo: uint8(s.ammo), Flags: s.flags(m.ms),
			Score: uint8(min(255, s.score)), Streak: uint8(min(255, s.streak)),
			ShieldDs: tenths(s.shieldUntil, m.ms), OverdriveDs: tenths(s.overUntil, m.ms),
		}
		p.Peer.SendSnapshot(&sn)
	}
	if len(m.events) > 0 {
		r.broadcast(proto.EventsFrame(m.tick, m.events))
		m.events = m.events[:0]
	}
}

// ---- modes: teams, king of the hill, lag bomb ---------------------------------

func (m *match) isTeams() bool { return m.r.mode == proto.ModeTeams }
func (m *match) isKoTH() bool  { return m.r.mode == proto.ModeKoTH }

// sameTeam is true for two different-or-same players on one team in Teams mode (friendly fire is off).
func (m *match) sameTeam(a, b int) bool {
	return m.isTeams() && a >= 0 && b >= 0 && a < MaxPlayers && b < MaxPlayers && m.team[a] == m.team[b]
}

func (m *match) teamList() []proto.TeamEntry {
	if !m.isTeams() {
		return nil
	}
	var out []proto.TeamEntry
	for _, p := range m.r.players {
		if p != nil {
			out = append(out, proto.TeamEntry{Pid: p.Pid, Team: m.team[p.Pid]})
		}
	}
	return out
}

// activeHill is the hill in play now: the zone moves every hillPeriodS seconds. The client derives the same
// index from the match clock (elapsed whole seconds / period), so no extra message is needed.
func (m *match) activeHill() proto.Hill {
	idx := int((m.ms-m.playStart)/1000/hillPeriodS) % len(m.mp.Hills)
	return m.mp.Hills[idx]
}

// stepHill: the only living ship inside the zone earns 1 point per second; two or more contest it.
func (m *match) stepHill() {
	if !m.isKoTH() || len(m.mp.Hills) == 0 || m.r.phase != proto.PhasePlaying {
		return
	}
	h := m.activeHill()
	var who *Player
	n := 0
	for _, p := range m.ships() {
		if p.sh.alive && dist2(p.sh.X, p.sh.Y, h.X, h.Y) <= h.R*h.R {
			n++
			who = p
		}
	}
	if n != 1 {
		return
	}
	m.hillAcc[who.Pid] += 1 / float64(m.r.cfg.TickRate)
	if m.hillAcc[who.Pid] >= 1 {
		m.hillAcc[who.Pid]--
		who.sh.score++
		m.updateBounty()
		if who.sh.score >= kothWin {
			m.finish(who.Pid, "score")
		}
	}
}

// nearestEnemy is the living, non-teammate ship closest to p that has no extra lag already.
func (m *match) nearestEnemy(p *Player) *Player {
	var best *Player
	bd := float32(1e18)
	for _, q := range m.ships() {
		if q == p || !q.sh.alive || m.sameTeam(p.Pid, q.Pid) || q.Pid == m.roulettePid || m.bombOff[q.Pid] != 0 {
			continue
		}
		if d := dist2(p.sh.X, p.sh.Y, q.sh.X, q.sh.Y); d < bd {
			best, bd = q, d
		}
	}
	return best
}

func (m *match) lagBomb(t *Player) {
	t.Peer.SetLag(lagBombDelay * time.Millisecond)
	m.bombOff[t.Pid] = m.ms + lagBombMs
	m.emit(proto.Event{Kind: proto.EvRoulette, Pid: uint8(t.Pid), A: uint32(lagBombDelay | lagBombFlag)})
}

func (m *match) stepLagBombs() {
	for pid := range m.bombOff {
		if m.bombOff[pid] == 0 || m.ms < m.bombOff[pid] {
			continue
		}
		m.bombOff[pid] = 0
		if p := m.r.players[pid]; p != nil {
			if pid != m.roulettePid {
				p.Peer.SetLag(0)
			}
			m.emit(proto.Event{Kind: proto.EvRoulette, Pid: uint8(pid), A: lagBombFlag})
		}
	}
}

// bestTeamPlayer is the timeout winner in Teams mode: the top scorer of the leading team, -1 on a tie.
func (m *match) leadingTeam() int {
	switch {
	case m.teamScore[0] > m.teamScore[1]:
		return 0
	case m.teamScore[1] > m.teamScore[0]:
		return 1
	}
	return -1
}
