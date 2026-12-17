// audiogen synthesizes every sound of Neon Arena (16 effects + 2 music loops) as WAV files.
// Everything is generated from oscillators and noise, so there is nothing to license or credit.
//
//	go run . -out ../../client/Assets/Audio
package main

import (
	"encoding/binary"
	"flag"
	"math"
	"math/rand"
	"os"
	"path/filepath"
)

const sfxRate = 44100
const musicRate = 22050

type buf []float64

func newBuf(sec float64, rate int) buf { return make(buf, int(sec*float64(rate))) }

// ---- building blocks ----

func env(t, dur, attack, rel float64) float64 { // linear attack, exponential-ish release
	if t < attack {
		return t / attack
	}
	k := (dur - t) / rel
	if k < 1 {
		return math.Max(0, k)
	}
	return 1
}

func expDecay(t, tau float64) float64 { return math.Exp(-t / tau) }

func saw(ph float64) float64 { return 2 * (ph - math.Floor(ph+0.5)) }
func square(ph float64) float64 {
	if ph-math.Floor(ph) < 0.5 {
		return 1
	}
	return -1
}
func tri(ph float64) float64  { return 2*math.Abs(saw(ph)) - 1 }
func sine(ph float64) float64 { return math.Sin(2 * math.Pi * ph) }

type voice func(ph float64) float64

// tone adds a note with an exponential decay; freq may sweep from f0 to f1.
func (b buf) tone(rate int, start, dur, f0, f1, gain, tau float64, v voice) {
	n0 := int(start * float64(rate))
	n := int(dur * float64(rate))
	ph := 0.0
	for i := 0; i < n && n0+i < len(b); i++ {
		t := float64(i) / float64(rate)
		f := f0 + (f1-f0)*(t/dur)
		ph += f / float64(rate)
		a := expDecay(t, tau) * env(t, dur, 0.004, 0.02)
		b[n0+i] += v(ph) * gain * a
	}
}

// noise adds filtered noise (one-pole low-pass whose cutoff sweeps from c0 to c1, 0..1).
func (b buf) noise(rate int, rng *rand.Rand, start, dur, c0, c1, gain, tau float64) {
	n0 := int(start * float64(rate))
	n := int(dur * float64(rate))
	y := 0.0
	for i := 0; i < n && n0+i < len(b); i++ {
		t := float64(i) / float64(rate)
		c := c0 + (c1-c0)*(t/dur)
		y += c * (rng.Float64()*2 - 1 - y)
		b[n0+i] += y * gain * expDecay(t, tau) * env(t, dur, 0.002, 0.03)
	}
}

func (b buf) normalize(peak float64) buf {
	m := 0.0
	for _, s := range b {
		m = math.Max(m, math.Abs(s))
	}
	if m == 0 {
		return b
	}
	for i := range b {
		b[i] = b[i] / m * peak
	}
	return b
}

func writeWav(path string, b buf, rate int) error {
	data := make([]byte, len(b)*2)
	for i, s := range b {
		v := int16(math.Max(-1, math.Min(1, s)) * 32767)
		binary.LittleEndian.PutUint16(data[i*2:], uint16(v))
	}
	h := make([]byte, 44)
	copy(h[0:], "RIFF")
	binary.LittleEndian.PutUint32(h[4:], uint32(36+len(data)))
	copy(h[8:], "WAVEfmt ")
	binary.LittleEndian.PutUint32(h[16:], 16)
	binary.LittleEndian.PutUint16(h[20:], 1) // PCM
	binary.LittleEndian.PutUint16(h[22:], 1) // mono
	binary.LittleEndian.PutUint32(h[24:], uint32(rate))
	binary.LittleEndian.PutUint32(h[28:], uint32(rate*2))
	binary.LittleEndian.PutUint16(h[32:], 2)
	binary.LittleEndian.PutUint16(h[34:], 16)
	copy(h[36:], "data")
	binary.LittleEndian.PutUint32(h[40:], uint32(len(data)))
	return os.WriteFile(path, append(h, data...), 0o644)
}

func hz(note int) float64 { return 440 * math.Pow(2, float64(note-69)/12) } // MIDI note -> Hz

// ---- the 16 effects (names match the Sfx enum order in AudioManager.cs) ----

func effects() []struct {
	name string
	b    buf
} {
	rng := rand.New(rand.NewSource(7))
	var out []struct {
		name string
		b    buf
	}
	add := func(name string, b buf) {
		out = append(out, struct {
			name string
			b    buf
		}{name, b.normalize(0.8)})
	}
	r := sfxRate

	b := newBuf(0.16, r) // 01 shoot: laser zap
	b.tone(r, 0, 0.15, 1400, 260, 0.7, 0.07, square)
	b.tone(r, 0, 0.15, 700, 130, 0.5, 0.08, saw)
	add("01_shoot", b)

	b = newBuf(0.14, r) // 02 hit: short crunch
	b.noise(r, rng, 0, 0.12, 0.6, 0.15, 0.9, 0.04)
	b.tone(r, 0, 0.12, 240, 90, 0.7, 0.05, sine)
	add("02_hit", b)

	b = newBuf(0.8, r) // 03 explosion
	b.noise(r, rng, 0, 0.75, 0.5, 0.03, 1.0, 0.22)
	b.tone(r, 0, 0.7, 110, 35, 0.9, 0.25, sine)
	add("03_explosion", b)

	b = newBuf(0.45, r) // 04 pickup shield: calm rising chime
	for i, n := range []int{72, 76, 79, 84} {
		b.tone(r, float64(i)*0.07, 0.3, hz(n), hz(n), 0.5, 0.12, sine)
		b.tone(r, float64(i)*0.07, 0.3, hz(n+12), hz(n+12), 0.15, 0.08, sine)
	}
	add("04_pickup_shield", b)

	b = newBuf(0.4, r) // 05 pickup overdrive: fast rising buzz
	b.tone(r, 0, 0.35, 250, 1500, 0.5, 0.3, saw)
	b.tone(r, 0, 0.35, 125, 750, 0.4, 0.3, square)
	add("05_pickup_overdrive", b)

	b = newBuf(0.35, r) // 06 pickup mine: two low blips
	b.tone(r, 0, 0.1, 330, 330, 0.7, 0.08, square)
	b.tone(r, 0.12, 0.18, 220, 165, 0.7, 0.1, square)
	add("06_pickup_mine", b)

	b = newBuf(0.3, r) // 07 dash: whoosh
	b.noise(r, rng, 0, 0.28, 0.05, 0.5, 0.9, 0.12)
	b.tone(r, 0, 0.25, 300, 900, 0.25, 0.1, sine)
	add("07_dash", b)

	b = newBuf(0.4, r) // 08 mine armed: two beeps
	b.tone(r, 0, 0.08, 1500, 1500, 0.6, 0.06, square)
	b.tone(r, 0.15, 0.08, 1500, 1500, 0.6, 0.06, square)
	add("08_mine_armed", b)

	b = newBuf(1.0, r) // 09 mine exploded: bigger boom
	b.noise(r, rng, 0, 0.95, 0.6, 0.02, 1.0, 0.3)
	b.tone(r, 0, 0.9, 90, 28, 1.0, 0.35, sine)
	b.tone(r, 0, 0.2, 400, 80, 0.5, 0.06, saw)
	add("09_mine_exploded", b)

	b = newBuf(1.4, r) // 10 storm warning: two-tone siren
	for i := 0; i < 4; i++ {
		f := 620.0
		if i%2 == 1 {
			f = 880
		}
		b.tone(r, float64(i)*0.34, 0.34, f, f, 0.6, 5, tri)
	}
	add("10_storm_warning", b)

	streak := func(n int) buf { // 11-13 announcer stingers: n rising chimes
		bb := newBuf(0.2+0.13*float64(n)+0.5, r)
		for i := 0; i < n; i++ {
			f := hz(72 + i*4)
			bb.tone(r, float64(i)*0.13, 0.5, f, f, 0.5, 0.2, tri)
			bb.tone(r, float64(i)*0.13, 0.5, f*2, f*2, 0.2, 0.15, sine)
		}
		return bb
	}
	add("11_streak_double", streak(2))
	add("12_streak_triple", streak(3))
	b = streak(4)
	b.tone(r, 0, 0.9, 80, 40, 0.9, 0.3, sine)
	b.noise(r, rng, 0, 0.5, 0.3, 0.03, 0.5, 0.15)
	add("13_streak_rampage", b)

	b = newBuf(0.07, r) // 14 ui click
	b.tone(r, 0, 0.06, 1800, 1100, 0.7, 0.02, sine)
	add("14_ui_click", b)

	b = newBuf(0.3, r) // 15 countdown beep
	b.tone(r, 0, 0.25, 880, 880, 0.7, 0.2, sine)
	b.tone(r, 0, 0.25, 1760, 1760, 0.2, 0.1, sine)
	add("15_countdown", b)

	b = newBuf(1.6, r) // 16 victory fanfare
	for i, n := range []int{60, 64, 67, 72} {
		b.tone(r, float64(i)*0.15, 0.9, hz(n), hz(n), 0.45, 0.4, tri)
		b.tone(r, float64(i)*0.15, 0.9, hz(n+12), hz(n+12), 0.15, 0.3, sine)
	}
	for _, n := range []int{60, 64, 67, 72} {
		b.tone(r, 0.65, 0.9, hz(n), hz(n), 0.3, 0.5, tri)
	}
	add("16_victory", b)
	return out
}

// ---- music (loops: all notes end inside the loop, so the seam is silent) ----

func menuMusic() buf {
	r := musicRate
	rng := rand.New(rand.NewSource(3))
	_ = rng
	beat := 60.0 / 84
	bar := beat * 4
	chords := [][]int{{57, 60, 64}, {53, 57, 60}, {48, 52, 55}, {55, 59, 62}} // Am F C G
	b := newBuf(bar*8, r)                                                     // 8 bars, each chord twice
	for c := 0; c < 8; c++ {
		ch := chords[c/2]
		t0 := float64(c) * bar
		for _, n := range ch { // soft pad
			b.tone(r, t0, bar*0.98, hz(n), hz(n), 0.18, 3, tri)
			b.tone(r, t0, bar*0.98, hz(n)*1.004, hz(n)*1.004, 0.12, 3, sine)
		}
		b.tone(r, t0, bar*0.98, hz(ch[0]-12), hz(ch[0]-12), 0.3, 3, sine) // bass
		for i := 0; i < 8; i++ {                                          // slow arpeggio
			n := ch[i%3] + 12
			b.tone(r, t0+float64(i)*beat/2, beat*1.5, hz(n), hz(n), 0.16, 0.35, sine)
		}
	}
	return b.normalize(0.55)
}

func matchMusic() buf {
	r := musicRate
	rng := rand.New(rand.NewSource(5))
	bpm := 132.0
	beat := 60 / bpm
	bar := beat * 4
	roots := []int{45, 45, 41, 43} // A A F G (bass)
	b := newBuf(bar*8, r)
	for c := 0; c < 8; c++ {
		t0 := float64(c) * bar
		root := roots[c%4]
		for s := 0; s < 16; s++ { // 16th-note bass + arp
			t := t0 + float64(s)*beat/4
			if s%2 == 0 {
				b.tone(r, t, beat/4*1.6, hz(root), hz(root), 0.35, 0.09, saw)
			}
			arp := []int{0, 7, 12, 7, 15, 12, 7, 3}[s%8]
			if s%2 == 1 {
				b.tone(r, t, beat/4*1.2, hz(root+24+arp), hz(root+24+arp), 0.13, 0.06, square)
			}
		}
		for k := 0; k < 4; k++ { // kick on every beat
			b.tone(r, t0+float64(k)*beat, 0.2, 140, 45, 0.9, 0.07, sine)
		}
		for k := 0; k < 8; k++ { // hi-hat on the off-beats
			b.noise(r, rng, t0+float64(k)*beat/2+beat/4, 0.05, 0.9, 0.9, 0.12, 0.02)
		}
		b.noise(r, rng, t0+beat, 0.12, 0.7, 0.2, 0.25, 0.05) // snare on 2 and 4
		b.noise(r, rng, t0+3*beat, 0.12, 0.7, 0.2, 0.25, 0.05)
	}
	return b.normalize(0.55)
}

func main() {
	out := flag.String("out", "../../client/Assets/Audio", "output folder")
	flag.Parse()
	must := func(err error) {
		if err != nil {
			panic(err)
		}
	}
	sfx := filepath.Join(*out, "SFX")
	mus := filepath.Join(*out, "Music")
	must(os.MkdirAll(sfx, 0o755))
	must(os.MkdirAll(mus, 0o755))
	for _, e := range effects() {
		must(writeWav(filepath.Join(sfx, e.name+".wav"), e.b, sfxRate))
	}
	must(writeWav(filepath.Join(mus, "menu_music.wav"), menuMusic(), musicRate))
	must(writeWav(filepath.Join(mus, "match_music.wav"), matchMusic(), musicRate))
}
