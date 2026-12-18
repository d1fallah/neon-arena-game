//go:build !windows

// Package cpu reports the CPU time used by this process.
package cpu

import "syscall"

// ProcessSeconds returns user+system CPU seconds consumed by the process.
func ProcessSeconds() float64 {
	var ru syscall.Rusage
	if err := syscall.Getrusage(syscall.RUSAGE_SELF, &ru); err != nil {
		return 0
	}
	tv := func(t syscall.Timeval) float64 { return float64(t.Sec) + float64(t.Usec)/1e6 }
	return tv(ru.Utime) + tv(ru.Stime)
}
