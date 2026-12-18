//go:build !windows

package main

import "time"

var start = time.Now()

// nanotime is a high-resolution monotonic clock in nanoseconds.
func nanotime() int64 { return int64(time.Since(start)) }
