package hub

import (
	"encoding/json"
	"net/http"
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"time"

	"github.com/skip2/go-qrcode"

	"neonarena/server/internal/cpu"
	"neonarena/server/internal/game"
)

func mustJSON(v any) []byte {
	b, err := json.Marshal(v)
	if err != nil {
		panic(err)
	}
	return b
}

// ---- static files ----

var contentTypes = map[string]string{
	".html":         "text/html; charset=utf-8",
	".js":           "text/javascript; charset=utf-8",
	".mjs":          "text/javascript; charset=utf-8",
	".css":          "text/css; charset=utf-8",
	".json":         "application/json",
	".wasm":         "application/wasm",
	".data":         "application/octet-stream",
	".png":          "image/png",
	".jpg":          "image/jpeg",
	".svg":          "image/svg+xml",
	".ico":          "image/x-icon",
	".ogg":          "audio/ogg",
	".mp3":          "audio/mpeg",
	".wav":          "audio/wav",
	".txt":          "text/plain; charset=utf-8",
	".symbols.json": "application/json",
}

// staticHandler serves the Unity WebGL build. Unity's compressed builds are files such as
// Build/game.wasm.gz or Build/game.framework.js.br; the browser must get them with a
// Content-Encoding header and the content type of the *inner* file.
func staticHandler(dir string) http.Handler {
	fs := http.FileServer(http.Dir(dir))
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		p := r.URL.Path
		if p == "/" || p == "/index.html" {
			if _, err := os.Stat(filepath.Join(dir, "index.html")); err != nil {
				w.Header().Set("Content-Type", "text/html; charset=utf-8")
				w.WriteHeader(http.StatusOK)
				_, _ = w.Write([]byte("<!doctype html><title>Neon Arena</title><body style=\"font-family:sans-serif;background:#07080f;color:#e6e9f5;padding:2em\">" +
					"<h1>Neon Arena server is running</h1><p>No Unity build found in <code>" + dir +
					"</code>. Build the WebGL player and copy it there (see docs/UNITY_SETUP.md).</p><p>WebSocket endpoint: <code>/ws</code></p></body>"))
				return
			}
		}
		name := p
		switch {
		case strings.HasSuffix(name, ".gz"):
			w.Header().Set("Content-Encoding", "gzip")
			name = strings.TrimSuffix(name, ".gz")
		case strings.HasSuffix(name, ".br"):
			w.Header().Set("Content-Encoding", "br")
			name = strings.TrimSuffix(name, ".br")
		}
		if ct, ok := contentTypes[strings.ToLower(filepath.Ext(name))]; ok {
			w.Header().Set("Content-Type", ct)
		}
		w.Header().Set("Cache-Control", "no-cache")
		fs.ServeHTTP(w, r)
	})
}

// ---- QR code ----

// handleQR renders ?u=<url> as a PNG QR code for the lobby's invite screen.
func handleQR(w http.ResponseWriter, r *http.Request) {
	u := r.URL.Query().Get("u")
	if u == "" || len(u) > 512 {
		http.Error(w, "u must be 1..512 characters", http.StatusBadRequest)
		return
	}
	png, err := qrcode.Encode(u, qrcode.Medium, 256)
	if err != nil {
		http.Error(w, "cannot encode", http.StatusBadRequest)
		return
	}
	w.Header().Set("Content-Type", "image/png")
	w.Header().Set("Cache-Control", "public, max-age=3600")
	_, _ = w.Write(png)
}

// ---- stats ----

// Stats is the aggregate server statistics (no addresses, no names).
type Stats struct {
	UptimeSec    float64 `json:"uptimeSec"`
	CPUSec       float64 `json:"cpuSec"`
	Goroutines   int     `json:"goroutines"`
	HeapMB       float64 `json:"heapMB"`
	Clients      int64   `json:"clients"`
	Rooms        int     `json:"rooms"`
	Players      int     `json:"players"`
	Playing      int     `json:"playing"`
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
	Proto        string  `json:"proto"`
	Delta        bool    `json:"delta"`
}

// Snapshot collects the current statistics. resetTicks zeroes the tick counters afterwards.
func (h *Hub) Stats(resetTicks bool) Stats {
	var ms runtime.MemStats
	runtime.ReadMemStats(&ms)
	ts := game.ReadTickStats(resetTicks)
	st := Stats{
		UptimeSec: time.Since(h.start).Seconds(), CPUSec: cpu.ProcessSeconds(),
		Goroutines: runtime.NumGoroutine(), HeapMB: float64(ms.HeapAlloc) / (1 << 20),
		Clients: h.clients.Load(),
		BytesIn: h.bytesIn.Load(), BytesOut: h.bytesOut.Load(), MsgsIn: h.msgsIn.Load(), MsgsOut: h.msgsOut.Load(),
		WireIn: h.wireIn.Load(), WireOut: h.wireOut.Load(),
		SnapBytesOut: h.snapBytesOut.Load(), SnapsOut: h.snapsOut.Load(),
		Ticks: ts.Ticks, TickMaxUs: float64(ts.MaxNs) / 1e3,
		TickRate: h.cfg.Game.TickRate, Proto: h.cfg.Proto, Delta: h.cfg.Delta,
	}
	if ts.Ticks > 0 {
		st.TickAvgUs = float64(ts.TotalNs) / float64(ts.Ticks) / 1e3
	}
	h.mu.Lock()
	st.Rooms = len(h.rooms)
	for _, r := range h.rooms {
		total, _ := r.Players()
		st.Players += total
		if r.Phase() == 2 {
			st.Playing++
		}
	}
	h.mu.Unlock()
	return st
}

func (h *Hub) handleStats(w http.ResponseWriter, r *http.Request) {
	st := h.Stats(r.URL.Query().Get("reset") == "1")
	w.Header().Set("Content-Type", "application/json")
	w.Header().Set("Cache-Control", "no-store")
	_ = json.NewEncoder(w).Encode(st)
}
