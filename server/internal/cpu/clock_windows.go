//go:build windows

package cpu

import (
	"syscall"
	"unsafe"
)

var (
	k32  = syscall.NewLazyDLL("kernel32.dll")
	qpc  = k32.NewProc("QueryPerformanceCounter")
	qpf  = k32.NewProc("QueryPerformanceFrequency")
	freq int64
)

func init() { qpf.Call(uintptr(unsafe.Pointer(&freq))) }

// Nanotime is a high-resolution monotonic clock in nanoseconds. Go's own monotonic clock
// on Windows only ticks every 0.5-15 ms, which is useless for timing a 100 us game tick.
func Nanotime() int64 {
	var c int64
	qpc.Call(uintptr(unsafe.Pointer(&c)))
	if freq == 0 {
		return c
	}
	return (c/freq)*1e9 + (c%freq)*1e9/freq
}
