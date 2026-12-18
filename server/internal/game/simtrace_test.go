package game

import (
	"encoding/json"
	"math"
	"math/rand"
	"os"
	"path/filepath"
	"testing"
)

// TraceStep is one recorded movement step (float positions as IEEE bit patterns so C# can compare exactly).
type TraceStep struct {
	Buttons  uint8
	XBits    uint32
	YBits    uint32
	DashLeft uint8
	DashCd   uint16
	MoveDir  uint8
	Dashed   bool
}

type Trace struct {
	StartX, StartY float32
	Obstacles      any
	W, H           float32
	Steps          []TraceStep
}

// TestSimTrace replays a recorded input sequence and checks it against testdata/sim_trace.json.
// tools/cscheck replays the same inputs with client/Assets/Scripts/Game/SharedSim.cs and must land on the same bits.
// Regenerate with: UPDATE_GOLDEN=1 go test ./internal/game -run TestSimTrace
func TestSimTrace(t *testing.T) {
	mp := GridCore()
	b := Body{X: 150, Y: 150}
	rng := rand.New(rand.NewSource(42))
	tr := Trace{StartX: b.X, StartY: b.Y, W: mp.W, H: mp.H, Obstacles: mp.Obstacles}
	var held uint8
	for i := 0; i < 4000; i++ {
		if i%25 == 0 { // change direction every ~0.4 s, sometimes dash
			held = uint8(rng.Intn(16))
			if rng.Intn(4) == 0 {
				held |= 32
			}
		}
		dashed := Step(&b, held, mp)
		tr.Steps = append(tr.Steps, TraceStep{held, math.Float32bits(b.X), math.Float32bits(b.Y), b.DashLeft, b.DashCd, b.MoveDir, dashed})
	}
	path := filepath.Join("testdata", "sim_trace.json")
	if os.Getenv("UPDATE_GOLDEN") != "" {
		os.MkdirAll("testdata", 0o755)
		data, _ := json.Marshal(tr)
		if err := os.WriteFile(path, data, 0o644); err != nil {
			t.Fatal(err)
		}
		return
	}
	data, err := os.ReadFile(path)
	if err != nil {
		t.Fatalf("%v (run with UPDATE_GOLDEN=1 once)", err)
	}
	var old Trace
	if err := json.Unmarshal(data, &old); err != nil {
		t.Fatal(err)
	}
	if len(old.Steps) != len(tr.Steps) {
		t.Fatalf("trace length %d != %d", len(old.Steps), len(tr.Steps))
	}
	for i := range tr.Steps {
		if old.Steps[i] != tr.Steps[i] {
			t.Fatalf("step %d differs: golden %+v, now %+v (movement changed; regenerate and re-run cscheck)", i, old.Steps[i], tr.Steps[i])
		}
	}
}
