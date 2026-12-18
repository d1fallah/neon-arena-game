// Command bots is the Neon Arena load-test client: it connects N fake players that
// form rooms, play with random inputs, and prints what the server cost per player.
//
//	server -addr 127.0.0.1:18080 -join-limit 0 -allow-solo
//	bots -url http://127.0.0.1:18080 -n 100 -duration 30s
package main

import (
	"context"
	"encoding/json"
	"flag"
	"fmt"
	"log"
	"net/http"
	"net/url"
	"os"
	"os/signal"
	"strings"
	"sync"
	"time"

	"neonarena/server/proto"
)

type config struct {
	base     string // http://host:port
	wsBase   string
	n        int
	roomSize int
	duration time.Duration
	warmup   time.Duration
	binary   bool
	delta    bool
	verbose  bool
}

func main() {
	var (
		urlFlag  = flag.String("url", "http://127.0.0.1:8080", "server base URL (http, https, ws or wss)")
		n        = flag.Int("n", 10, "number of fake players")
		roomSize = flag.Int("room-size", 8, "players per room (max 8)")
		duration = flag.Duration("duration", 30*time.Second, "measurement window")
		warmup   = flag.Duration("warmup", 5*time.Second, "settling time after all rooms are playing")
		protoF   = flag.String("proto", "binary", "wire format the bots ask for: binary or json")
		delta    = flag.Bool("delta", true, "ask for delta snapshots (binary only)")
		jsonOut  = flag.String("json", "", "write the result as JSON to this file")
		row      = flag.String("row", "", "also print a markdown table row with this label")
		verbose  = flag.Bool("v", false, "log room progress")
	)
	flag.Parse()
	if *roomSize < 1 || *roomSize > 8 {
		log.Fatal("-room-size must be 1..8")
	}
	u, err := url.Parse(*urlFlag)
	if err != nil || u.Host == "" {
		log.Fatalf("bad -url %q", *urlFlag)
	}
	httpScheme, wsScheme := "http", "ws"
	if u.Scheme == "https" || u.Scheme == "wss" {
		httpScheme, wsScheme = "https", "wss"
	}
	cfg := &config{
		base: httpScheme + "://" + u.Host, wsBase: wsScheme + "://" + u.Host,
		n: *n, roomSize: *roomSize, duration: *duration, warmup: *warmup,
		binary: *protoF == "binary", delta: *delta, verbose: *verbose,
	}

	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()
	sig := make(chan os.Signal, 1)
	signal.Notify(sig, os.Interrupt)
	go func() { <-sig; cancel() }()

	res := run(ctx, cfg)
	res.print(os.Stdout)
	if *row != "" {
		fmt.Println()
		fmt.Println(res.markdownRow(*row))
	}
	if *jsonOut != "" {
		b, _ := json.MarshalIndent(res, "", "  ")
		if err := os.WriteFile(*jsonOut, b, 0o644); err != nil {
			log.Fatal(err)
		}
	}
	if res.Failed {
		os.Exit(1)
	}
}

// ---- server stats ----

type serverStats struct {
	CPUSec       float64 `json:"cpuSec"`
	BytesIn      uint64  `json:"bytesIn"`
	BytesOut     uint64  `json:"bytesOut"`
	MsgsIn       uint64  `json:"msgsIn"`
	MsgsOut      uint64  `json:"msgsOut"`
	WireIn       uint64  `json:"wireIn"`
	WireOut      uint64  `json:"wireOut"`
	SnapBytesOut uint64  `json:"snapBytesOut"`
	SnapsOut     uint64  `json:"snapsOut"`
	Ticks        int64   `json:"ticks"`
	TickAvgUs    float64 `json:"tickAvgUs"`
	TickMaxUs    float64 `json:"tickMaxUs"`
	TickRate     int     `json:"tickRate"`
	Rooms        int     `json:"rooms"`
	Players      int     `json:"players"`
	Playing      int     `json:"playing"`
	Goroutines   int     `json:"goroutines"`
	HeapMB       float64 `json:"heapMB"`
	Proto        string  `json:"proto"`
}

func fetchStats(base string, reset bool) (serverStats, time.Time, error) {
	var st serverStats
	q := ""
	if reset {
		q = "?reset=1"
	}
	cl := http.Client{Timeout: 5 * time.Second}
	resp, err := cl.Get(base + "/stats" + q)
	if err != nil {
		return st, time.Time{}, err
	}
	defer resp.Body.Close()
	if resp.StatusCode != 200 {
		return st, time.Time{}, fmt.Errorf("/stats: %s", resp.Status)
	}
	at := time.Now()
	return st, at, json.NewDecoder(resp.Body).Decode(&st)
}

// ---- run ----

func run(ctx context.Context, cfg *config) *result {
	t0 := time.Now()
	bots := make([]*bot, cfg.n)
	for i := range bots {
		bots[i] = newBot(i, cfg)
	}
	// split into rooms
	var rooms [][]*bot
	for i := 0; i < cfg.n; i += cfg.roomSize {
		rooms = append(rooms, bots[i:min(i+cfg.roomSize, cfg.n)])
	}
	if len(rooms) > 1 && len(rooms[len(rooms)-1]) == 1 && cfg.roomSize > 1 {
		// a lone last bot joins the previous room if it has space, else plays solo (server needs -allow-solo)
		last := rooms[len(rooms)-1]
		prev := rooms[len(rooms)-2]
		if len(prev) < 8 {
			rooms[len(rooms)-2] = append(prev[:len(prev):len(prev)], last...)
			rooms = rooms[:len(rooms)-1]
		}
	}

	dialSem := make(chan struct{}, 16)
	var wg sync.WaitGroup
	for ri, rb := range rooms {
		wg.Add(1)
		go func(ri int, rb []*bot) {
			defer wg.Done()
			runRoom(ctx, cfg, ri, rb, dialSem)
		}(ri, rb)
		time.Sleep(30 * time.Millisecond) // ramp: avoid a connect storm
	}

	// wait until every connected bot is playing
	deadline := time.Now().Add(60 * time.Second)
	for time.Now().Before(deadline) && ctx.Err() == nil {
		ready := 0
		for _, b := range bots {
			if b.phase.Load() == proto.PhasePlaying {
				ready++
			}
		}
		if ready == cfg.n {
			break
		}
		time.Sleep(200 * time.Millisecond)
	}
	setup := time.Since(t0)
	res := &result{N: cfg.n, Rooms: len(rooms), Proto: protoName(cfg), Delta: cfg.binary && cfg.delta, Duration: cfg.duration.Seconds(), SetupSec: setup.Seconds()}
	for _, b := range bots {
		if b.phase.Load() == proto.PhasePlaying {
			res.Playing++
		}
	}
	select {
	case <-time.After(cfg.warmup):
	case <-ctx.Done():
	}

	// measurement window
	a, aAt, err := fetchStats(cfg.base, true)
	if err != nil {
		log.Printf("stats unavailable: %v", err)
		res.Failed = true
		return res
	}
	aBots := sumBots(bots)
	for _, b := range bots {
		b.resetRTT()
	}
	select {
	case <-time.After(cfg.duration):
	case <-ctx.Done():
	}
	bst, bAt, err := fetchStats(cfg.base, false)
	if err != nil {
		log.Printf("stats unavailable: %v", err)
		res.Failed = true
		return res
	}
	bBots := sumBots(bots)
	wall := bAt.Sub(aAt).Seconds()

	res.fill(a, bst, aBots, bBots, wall, bots, cfg)
	res.Failed = res.Playing < cfg.n || res.DecodeErrors > 0 || res.AckRegress > 0 || res.BadPos > 0 || res.Dropped > 0

	cancel(ctx, bots)
	wg.Wait()
	return res
}

func protoName(cfg *config) string {
	if cfg.binary {
		return "binary"
	}
	return "json"
}

func cancel(_ context.Context, bots []*bot) {
	for _, b := range bots {
		b.close()
	}
}

// runRoom connects the room's bots: the first creates, the others join the code it gets.
func runRoom(ctx context.Context, cfg *config, ri int, rb []*bot, sem chan struct{}) {
	host := rb[0]
	host.host = true
	for _, b := range rb {
		b.expected = len(rb)
	}
	dial := func(b *bot) bool {
		sem <- struct{}{}
		defer func() { <-sem }()
		if err := b.connect(ctx); err != nil {
			log.Printf("bot %d: connect: %v", b.idx, err)
			return false
		}
		return true
	}
	if !dial(host) {
		return
	}
	host.sendJSON(map[string]any{"type": "create_room", "name": host.name, "mode": modeFor(ri)})
	var code string
	select {
	case code = <-host.codeCh:
	case <-time.After(15 * time.Second):
		log.Printf("room %d: no room_created", ri)
		return
	case <-ctx.Done():
		return
	}
	if cfg.verbose {
		log.Printf("room %d = %s (%d bots)", ri, code, len(rb))
	}
	for _, b := range rb[1:] {
		if !dial(b) {
			continue
		}
		b.sendJSON(map[string]any{"type": "join_room", "room": code, "name": b.name})
		time.Sleep(10 * time.Millisecond)
	}
}

// rooms rotate through all four modes so every mode is exercised under load
func modeFor(ri int) string {
	switch ri % 4 {
	case 1:
		return proto.ModeTeams
	case 2:
		return proto.ModeKoTH
	case 3:
		return proto.ModeLagRoulette
	}
	return proto.ModeFFA
}

func sumBots(bots []*bot) (s botTotals) {
	for _, b := range bots {
		s.bytesIn += b.bytesIn.Load()
		s.msgsIn += b.msgsIn.Load()
		s.snaps += b.snaps.Load()
		s.snapBytes += b.snapBytes.Load()
		s.bytesOut += b.bytesOut.Load()
		s.matchEnds += b.matchEnds.Load()
		s.dropped += b.dropped.Load()
	}
	return
}

type botTotals struct {
	bytesIn, msgsIn, snaps, snapBytes, bytesOut, matchEnds, dropped uint64
}

var _ = strings.TrimSpace
