package main

import (
	"fmt"
	"io"
	"runtime"
	"slices"
)

type result struct {
	N        int     `json:"n"`
	Rooms    int     `json:"rooms"`
	Proto    string  `json:"proto"`
	Delta    bool    `json:"delta"`
	TickRate int     `json:"tickRate"`
	Duration float64 `json:"durationSec"`
	SetupSec float64 `json:"setupSec"`
	Playing  int     `json:"playing"`
	Failed   bool    `json:"failed"`

	// server side (from /stats deltas over the window)
	CPUPercentOfCore  float64 `json:"serverCpuPercentOfOneCore"`
	CPUPercentOfTotal float64 `json:"serverCpuPercentOfAllCores"`
	LogicalCores      int     `json:"logicalCores"`
	TickAvgUs         float64 `json:"tickAvgMicros"`
	TickMaxUs         float64 `json:"tickMaxMicros"`
	Ticks             int64   `json:"ticks"`
	HeapMB            float64 `json:"serverHeapMB"`
	Goroutines        int     `json:"serverGoroutines"`
	ServerPlaying     int     `json:"serverPlayersPlaying"`

	// per client per second
	DownPayloadBps float64 `json:"downPayloadBytesPerSec"`
	DownWireBps    float64 `json:"downWireBytesPerSec"`
	UpPayloadBps   float64 `json:"upPayloadBytesPerSec"`
	UpWireBps      float64 `json:"upWireBytesPerSec"`
	SnapsPerSec    float64 `json:"snapshotsPerSec"`
	AvgSnapBytes   float64 `json:"avgSnapshotBytes"`
	MsgsDownPerSec float64 `json:"msgsDownPerSec"`
	MsgsUpPerSec   float64 `json:"msgsUpPerSec"`

	// client side cross-check and health
	BotDownBps   float64 `json:"botMeasuredDownBytesPerSec"`
	RTTp50       float64 `json:"rttP50ms"`
	RTTp95       float64 `json:"rttP95ms"`
	RTTp99       float64 `json:"rttP99ms"`
	RTTSamples   int     `json:"rttSamples"`
	MatchEnds    uint64  `json:"matchesEndedInWindow"`
	DecodeErrors uint64  `json:"decodeErrors"`
	AckRegress   uint64  `json:"ackRegressions"`
	BadPos       uint64  `json:"badPositions"`
	Dropped      uint64  `json:"droppedConnections"`
}

func (r *result) fill(a, b serverStats, ab, bb botTotals, wall float64, bots []*bot, cfg *config) {
	n := float64(cfg.n)
	r.TickRate = b.TickRate
	r.LogicalCores = runtime.NumCPU()
	r.CPUPercentOfCore = (b.CPUSec - a.CPUSec) / wall * 100
	r.CPUPercentOfTotal = r.CPUPercentOfCore / float64(r.LogicalCores)
	r.TickAvgUs, r.TickMaxUs, r.Ticks = b.TickAvgUs, b.TickMaxUs, b.Ticks
	r.HeapMB, r.Goroutines, r.ServerPlaying = b.HeapMB, b.Goroutines, b.Playing

	per := func(d uint64) float64 { return float64(d) / wall / n }
	r.DownPayloadBps = per(b.BytesOut - a.BytesOut)
	r.DownWireBps = per(b.WireOut - a.WireOut)
	r.UpPayloadBps = per(b.BytesIn - a.BytesIn)
	r.UpWireBps = per(b.WireIn - a.WireIn)
	r.MsgsDownPerSec = per(b.MsgsOut - a.MsgsOut)
	r.MsgsUpPerSec = per(b.MsgsIn - a.MsgsIn)
	if ds := b.SnapsOut - a.SnapsOut; ds > 0 {
		r.SnapsPerSec = per(ds)
		r.AvgSnapBytes = float64(b.SnapBytesOut-a.SnapBytesOut) / float64(ds)
	}
	r.BotDownBps = per(bb.bytesIn - ab.bytesIn)
	r.MatchEnds = bb.matchEnds - ab.matchEnds

	var rtts []float64
	for _, bt := range bots {
		bt.rttMu.Lock()
		rtts = append(rtts, bt.rtts...)
		bt.rttMu.Unlock()
		r.DecodeErrors += bt.decodeErrs.Load()
		r.AckRegress += bt.ackRegress.Load()
		r.BadPos += bt.badPos.Load()
	}
	r.Dropped = bb.dropped
	r.RTTSamples = len(rtts)
	slices.Sort(rtts)
	pct := func(p float64) float64 {
		if len(rtts) == 0 {
			return -1
		}
		return rtts[min(len(rtts)-1, int(p*float64(len(rtts))))]
	}
	r.RTTp50, r.RTTp95, r.RTTp99 = pct(0.50), pct(0.95), pct(0.99)
}

func kb(v float64) string { return fmt.Sprintf("%.2f KB/s", v/1024) }

func (r *result) print(w io.Writer) {
	fmt.Fprintf(w, "=== %d bots in %d rooms | %s%s | %d Hz | window %.0fs ===\n", r.N, r.Rooms, r.Proto,
		map[bool]string{true: " + delta", false: ""}[r.Delta], r.TickRate, r.Duration)
	fmt.Fprintf(w, "playing at start of window: %d/%d (setup took %.1fs)\n", r.Playing, r.N, r.SetupSec)
	fmt.Fprintf(w, "server CPU:      %.1f%% of one core  (%.1f%% of %d logical cores)\n", r.CPUPercentOfCore, r.CPUPercentOfTotal, r.LogicalCores)
	fmt.Fprintf(w, "tick time:       avg %.0f us, max %.0f us  (budget %.0f us at %d Hz), %d ticks\n", r.TickAvgUs, r.TickMaxUs, 1e6/float64(max(1, r.TickRate)), r.TickRate, r.Ticks)
	fmt.Fprintf(w, "per client down: %s payload, %s with WebSocket headers, %.1f msgs/s\n", kb(r.DownPayloadBps), kb(r.DownWireBps), r.MsgsDownPerSec)
	fmt.Fprintf(w, "per client up:   %s payload, %s with WebSocket headers, %.1f msgs/s\n", kb(r.UpPayloadBps), kb(r.UpWireBps), r.MsgsUpPerSec)
	fmt.Fprintf(w, "snapshots:       %.1f/s per client, %.0f bytes average\n", r.SnapsPerSec, r.AvgSnapBytes)
	fmt.Fprintf(w, "bots measured:   %s down (cross-check)\n", kb(r.BotDownBps))
	fmt.Fprintf(w, "ping RTT:        p50 %.1f ms, p95 %.1f ms, p99 %.1f ms (%d samples; bots share the machine)\n", r.RTTp50, r.RTTp95, r.RTTp99, r.RTTSamples)
	fmt.Fprintf(w, "server memory:   heap %.1f MB, %d goroutines\n", r.HeapMB, r.Goroutines)
	fmt.Fprintf(w, "health:          decode errors %d, ack regressions %d, bad positions %d, dropped connections %d, matches ended %d\n",
		r.DecodeErrors, r.AckRegress, r.BadPos, r.Dropped, r.MatchEnds)
	if r.Failed {
		fmt.Fprintln(w, "RESULT: FAILED (not every bot was playing, or the health line is not all zero)")
	} else {
		fmt.Fprintln(w, "RESULT: ok")
	}
}

func (r *result) markdownRow(label string) string {
	return fmt.Sprintf("| %s | %d | %d Hz | %.1f%% | %.0f / %.0f | %.2f | %.2f | %.0f | %.1f / %.1f / %.1f |",
		label, r.N, r.TickRate, r.CPUPercentOfCore, r.TickAvgUs, r.TickMaxUs,
		r.DownPayloadBps/1024, r.UpPayloadBps/1024, r.AvgSnapBytes, r.RTTp50, r.RTTp95, r.RTTp99)
}
