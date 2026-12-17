package game

import (
	"sync/atomic"
	"time"
)

// Tick timing statistics across all rooms (read by /stats).
var tickCount, tickTotalNs, tickMaxNs atomic.Int64

func recordTick(d time.Duration) {
	ns := d.Nanoseconds()
	tickCount.Add(1)
	tickTotalNs.Add(ns)
	for {
		m := tickMaxNs.Load()
		if ns <= m || tickMaxNs.CompareAndSwap(m, ns) {
			return
		}
	}
}

// TickStats is a copy of the tick counters.
type TickStats struct {
	Ticks   int64
	TotalNs int64
	MaxNs   int64
}

// ReadTickStats returns the counters; reset also zeroes them (so a measurement
// window can be isolated).
func ReadTickStats(reset bool) TickStats {
	if reset {
		return TickStats{tickCount.Swap(0), tickTotalNs.Swap(0), tickMaxNs.Swap(0)}
	}
	return TickStats{tickCount.Load(), tickTotalNs.Load(), tickMaxNs.Load()}
}
