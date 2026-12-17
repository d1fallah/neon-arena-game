// Command server runs the Neon Arena game server: one process, one port.
// GET / serves the Unity WebGL build, /ws is the game WebSocket.
package main

import (
	"context"
	"flag"
	"log"
	"net/http"
	"os"
	"os/signal"
	"strings"
	"time"

	"neonarena/server/internal/game"
	"neonarena/server/internal/hub"
)

func main() {
	var (
		addr      = flag.String("addr", "0.0.0.0:8080", "listen address")
		static    = flag.String("static", "../client-build", "folder with the Unity WebGL build")
		tick      = flag.Int("tick", 30, "room tick rate in Hz")
		protoFlag = flag.String("proto", "binary", "default wire encoding: json or binary")
		delta     = flag.Bool("delta", true, "delta-coded snapshots (binary only)")
		trustCF   = flag.Bool("trust-cf", false, "read the client IP from CF-Connecting-IP (behind a Cloudflare Tunnel)")
		maskIPs   = flag.String("mask-ips", "auto", "mask IPs in the lobby: auto (on with -trust-cf), on, off")
		joinLimit = flag.String("join-limit", "5/10s", "create/join attempts per IP, COUNT/DURATION, 0 = off")
		roomTTL   = flag.Duration("room-ttl", 3*time.Minute, "remove an empty room after this long")
		grace     = flag.Duration("reconnect-grace", 30*time.Second, "hold a dropped player's slot this long")
		allowSolo = flag.Bool("allow-solo", false, "allow starting a match with one player")
		lagComp   = flag.Bool("lagcomp", true, "lag compensation for hit detection")
		stats     = flag.Bool("stats", true, "serve aggregate /stats")
		origins   = flag.String("allow-origin", "", "extra WebSocket Origin host patterns, comma separated (e.g. localhost:*)")
	)
	flag.Parse()

	if *protoFlag != "json" && *protoFlag != "binary" {
		log.Fatalf("-proto must be json or binary")
	}
	n, window, err := hub.ParseLimit(*joinLimit)
	if err != nil {
		log.Fatal(err)
	}
	mask := *trustCF
	switch *maskIPs {
	case "on":
		mask = true
	case "off":
		mask = false
	}
	var patterns []string
	for _, o := range strings.Split(*origins, ",") {
		if o = strings.TrimSpace(o); o != "" {
			patterns = append(patterns, o)
		}
	}

	h := hub.New(hub.Config{
		Proto: *protoFlag, Delta: *delta, TrustCF: *trustCF,
		JoinLimit: n, JoinWindow: window, StaticDir: *static, AllowOrigins: patterns, StatsOn: *stats,
		Game: game.Config{
			TickRate: *tick, AllowSolo: *allowSolo, MaskIPs: mask,
			RoomTTL: *roomTTL, ReconnectGrace: *grace, LagComp: *lagComp,
		},
	})

	srv := &http.Server{Addr: *addr, Handler: h.Handler(), ReadHeaderTimeout: 10 * time.Second}
	go func() {
		log.Printf("neon-arena server on http://%s  (static=%s proto=%s delta=%v tick=%dHz trust-cf=%v mask-ips=%v)",
			*addr, *static, *protoFlag, *delta, *tick, *trustCF, mask)
		if err := srv.ListenAndServe(); err != nil && err != http.ErrServerClosed {
			log.Fatal(err)
		}
	}()

	sig := make(chan os.Signal, 1)
	signal.Notify(sig, os.Interrupt)
	<-sig
	ctx, cancel := context.WithTimeout(context.Background(), 3*time.Second)
	defer cancel()
	_ = srv.Shutdown(ctx)
}
