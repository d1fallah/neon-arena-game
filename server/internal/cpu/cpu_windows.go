//go:build windows

// Package cpu reports the CPU time used by this process.
package cpu

import "syscall"

// ProcessSeconds returns user+kernel CPU seconds consumed by the process.
func ProcessSeconds() float64 {
	var c, e, k, u syscall.Filetime
	h, err := syscall.GetCurrentProcess()
	if err != nil {
		return 0
	}
	if err := syscall.GetProcessTimes(h, &c, &e, &k, &u); err != nil {
		return 0
	}
	ft := func(f syscall.Filetime) uint64 { return uint64(f.HighDateTime)<<32 | uint64(f.LowDateTime) }
	return float64(ft(k)+ft(u)) / 1e7 // 100 ns units
}
