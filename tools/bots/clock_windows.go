//go:build windows

package main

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

// nanotime is a high-resolution monotonic clock (Go's own clock is coarse on Windows).

func nanotime() int64 {
	var c int64
	qpc.Call(uintptr(unsafe.Pointer(&c)))
	if freq == 0 {
		return c
	}
	return (c/freq)*1e9 + (c%freq)*1e9/freq
}
