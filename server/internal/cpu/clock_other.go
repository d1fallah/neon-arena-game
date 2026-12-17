//go:build !windows

package cpu

import "time"

var start = time.Now()

// Nanotime is a high-resolution monotonic clock in nanoseconds.
func Nanotime() int64 { return int64(time.Since(start)) }
