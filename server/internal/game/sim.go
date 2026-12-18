package game

import (
	"math"
	"time"

	"neonarena/server/proto"
)

// This file is the movement simulation shared (bit for bit) with the Unity client:
// client/Assets/Scripts/Game/SharedSim.cs is a line-by-line port. Rules for staying
// portable: float32 only, every product wrapped in float32(...) so the compiler cannot
// fuse multiply-add on arm64, no trig, only +,-,*,/ and sqrt (correctly rounded).

const (
	ArenaW      = 1600
	ArenaH      = 900
	ShipR       = 16
	MoveStep    = 4  // units per 1/60 s input step
	DashStep    = 14 // units per step while dashing
	DashSteps   = 8
	DashCdSteps = 180 // 3 s
	StepsPerSec = 60

	Shape45 = float32(0.70710678) // 1/sqrt(2), diagonal normalization
)

// Body is the part of a ship the movement simulation reads and writes.
type Body struct {
	X, Y     float32
	DashLeft uint8
	DashCd   uint16
	MoveDir  uint8 // button nibble (up,down,left,right) of the last movement
}

// Map is the arena.
type Map struct {
	W, H      float32
	Obstacles []proto.Obstacle
	Spawns    []proto.Spawn
	Pickups   []proto.PickupDef
	Hills     []proto.Hill
}

func dirOf(n uint8) (dx, dy float32) {
	if n&proto.BtnRight != 0 {
		dx++
	}
	if n&proto.BtnLeft != 0 {
		dx--
	}
	if n&proto.BtnUp != 0 {
		dy++
	}
	if n&proto.BtnDown != 0 {
		dy--
	}
	return
}

func sqrt32(x float32) float32 { return float32(math.Sqrt(float64(x))) }

func clamp32(v, lo, hi float32) float32 {
	if v < lo {
		return lo
	}
	if v > hi {
		return hi
	}
	return v
}

// Step advances the body by one input step (1/60 s). It returns true on the step a dash starts.
func Step(b *Body, buttons uint8, m *Map) (dashStarted bool) {
	if n := buttons & 15; n != 0 {
		b.MoveDir = n
	}
	if b.DashCd > 0 {
		b.DashCd--
	}
	if buttons&proto.BtnDash != 0 && b.DashCd == 0 && b.DashLeft == 0 {
		if dx, dy := dirOf(b.MoveDir); dx != 0 || dy != 0 {
			b.DashLeft = DashSteps
			b.DashCd = DashCdSteps
			dashStarted = true
		}
	}
	var dx, dy, speed float32
	if b.DashLeft > 0 {
		dx, dy = dirOf(b.MoveDir)
		speed = DashStep
		b.DashLeft--
	} else {
		dx, dy = dirOf(buttons & 15)
		speed = MoveStep
	}
	if dx == 0 && dy == 0 {
		return
	}
	vx, vy := float32(dx*speed), float32(dy*speed)
	if dx != 0 && dy != 0 {
		vx = float32(vx * Shape45)
		vy = float32(vy * Shape45)
	}
	b.X = float32(b.X + vx)
	resolve(b, m)
	b.Y = float32(b.Y + vy)
	resolve(b, m)
	return
}

// resolve pushes the ship out of the arena edge and the obstacles.
func resolve(b *Body, m *Map) {
	const r = float32(ShipR)
	b.X = clamp32(b.X, r, m.W-r)
	b.Y = clamp32(b.Y, r, m.H-r)
	for i := range m.Obstacles {
		o := &m.Obstacles[i]
		if o.Shape == "circle" {
			dx, dy := float32(b.X-o.X), float32(b.Y-o.Y)
			d2 := float32(dx*dx) + float32(dy*dy)
			minR := float32(o.R + r)
			if d2 < float32(minR*minR) {
				if d2 == 0 {
					b.X = float32(o.X + minR)
				} else {
					d := sqrt32(d2)
					b.X = float32(o.X + float32(float32(dx/d)*minR))
					b.Y = float32(o.Y + float32(float32(dy/d)*minR))
				}
			}
			continue
		}
		// rect: closest point to the ship centre
		cx := clamp32(b.X, o.X, float32(o.X+o.W))
		cy := clamp32(b.Y, o.Y, float32(o.Y+o.H))
		dx, dy := float32(b.X-cx), float32(b.Y-cy)
		d2 := float32(dx*dx) + float32(dy*dy)
		if d2 == 0 { // centre inside the rect: leave through the nearest side
			left, right := float32(b.X-o.X), float32((o.X+o.W)-b.X)
			down, up := float32(b.Y-o.Y), float32((o.Y+o.H)-b.Y)
			m := left
			side := 0
			if right < m {
				m, side = right, 1
			}
			if down < m {
				m, side = down, 2
			}
			if up < m {
				side = 3
			}
			switch side {
			case 0:
				b.X = float32(o.X - r)
			case 1:
				b.X = float32((o.X + o.W) + r)
			case 2:
				b.Y = float32(o.Y - r)
			default:
				b.Y = float32((o.Y + o.H) + r)
			}
		} else if d2 < float32(r*r) {
			d := sqrt32(d2)
			b.X = float32(cx + float32(float32(dx/d)*r))
			b.Y = float32(cy + float32(float32(dy/d)*r))
		}
	}
	b.X = clamp32(b.X, r, m.W-r)
	b.Y = clamp32(b.Y, r, m.H-r)
}

// ---- server clock shared with the hub ----

var clockStart = time.Now()

// NowMs is the server time used in the protocol: ms since the process started.
func NowMs() uint32 { return uint32(time.Since(clockStart).Milliseconds()) }

// GridCore builds the default arena (the layout of the UI mockups).
func GridCore() *Map {
	return &Map{
		W: ArenaW, H: ArenaH,
		Obstacles: []proto.Obstacle{
			{Shape: "rect", X: 375, Y: 640, W: 175, H: 50},
			{Shape: "rect", X: 975, Y: 215, W: 50, H: 190},
			{Shape: "rect", X: 250, Y: 230, W: 50, H: 170},
			{Shape: "rect", X: 1250, Y: 520, W: 175, H: 50},
			{Shape: "circle", X: 700, Y: 720, R: 44},
			{Shape: "circle", X: 800, Y: 450, R: 55},
			{Shape: "circle", X: 1150, Y: 780, R: 40},
		},
		Spawns: []proto.Spawn{
			{X: 150, Y: 150}, {X: 1450, Y: 750}, {X: 1450, Y: 150}, {X: 150, Y: 750},
			{X: 800, Y: 100}, {X: 800, Y: 820}, {X: 150, Y: 480}, {X: 1450, Y: 450},
		},
		Pickups: []proto.PickupDef{
			{X: 1150, Y: 650, Kind: PickShield},
			{X: 590, Y: 240, Kind: PickOverdrive},
			{X: 190, Y: 560, Kind: PickMine},
			{X: 450, Y: 450, Kind: PickShield},
			{X: 1250, Y: 300, Kind: PickOverdrive},
			{X: 800, Y: 250, Kind: PickMine},
			{X: 1300, Y: 800, Kind: PickLagBomb},
		},
		Hills: []proto.Hill{{X: 1000, Y: 620, R: 100}, {X: 600, Y: 500, R: 100}, {X: 1150, Y: 250, R: 100}},
	}
}

// Pickup kinds.
const (
	PickShield    = 1
	PickOverdrive = 2
	PickMine      = 3
	PickLagBomb   = 4
)
