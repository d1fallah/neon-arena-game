# Status

Branch `dev` holds all work (`main` has only the initial import). Merge when you are happy:
`git checkout main && git merge dev`.

## Done

| Phase | What | Verified by |
|---|---|---|
| 0 | `docs/protocol.md`: every message, JSON and binary mapping | read-through, golden vectors match it |
| 1 | Go server: one port, `/` static + `/ws`, IP capture (`-trust-cf`), hub, 4-char room codes, join rate limit, name rules, `/stats`, `/qr` | `go test` (hub, names, limiter, IP, WebSocket flow) |
| 2 | 30 Hz authoritative rooms: movement, bullets, lag-compensated hits, health, respawn, first to 20, shield / overdrive / mine, storm, streaks + bounty, FFA and Lag Roulette | `go test` (game package, plus a full match over a real WebSocket) |
| 3 | Heartbeat, RTT and jitter, session-token reconnect, grace period, room cleanup | `go test` |
| 4 | Binary snapshots with delta encoding (JSON selectable), per-client byte counters | `go test`, golden vectors, `docs/measurements.md` |
| 5 | `tools/bots` load tester; 10 / 50 / 100 / 200 bots, JSON vs binary vs delta, 20 / 30 / 60 Hz | `docs/measurements.md` (raw output in `docs/measurements-raw/`) |
| 6 | Unity C# scripts, `Clipboard.jslib`, `docs/UNITY_SETUP.md`, `tools/cscheck` | engine-free part **verified: `dotnet run --project tools/cscheck` passes 2303 checks** (Go golden frames, bit-exact movement trace); Unity-dependent scripts not compiled |

Headline numbers (i3-12100F, bots on the same machine): 100 players cost 27% of one core; a snapshot is 56 bytes with
delta binary vs 847 bytes JSON (15x less downstream); 2.6 KB/s down and 0.6 KB/s up per player. Details in `docs/measurements.md`.

## Not done / known gaps

* **The Unity-dependent scripts have never been compiled** (no Unity install here), so expect a few compile errors on first
  import. The engine-free core (BinaryCodec, SharedSim, Predictor, InterpolationBuffer, ClockSync, LagSimulator, NetStats,
  Utils) is checked by `dotnet run --project tools/cscheck`: 2303 checks pass against the Go golden frames and the movement trace.
* Modes **Teams** and **King of the Hill**, optional **Lag Bomb**, emotes, trail cosmetics, spectating: not built.
* Scenes, prefabs, art, bloom/particles, sound effects, music, DOTween animation: yours (the scripts expose the fields).
* Not tested with real browsers over a real network: all measurements are loopback. Use the lag simulator for the latency demo.
* `go test -race` was not run (needs cgo / a C compiler on Windows).
* The `shot` event for the local player is skipped on purpose (predicted locally), so a remote kill feed relies on `hit`/`kill` events only.

## How to run

Go is at `C:\Program Files\Go\bin` (add to PATH or call it by full path).

```
cd server
go vet ./... && go test ./...
go run . -addr 0.0.0.0:8080 -static ../client-build          # LAN / classroom
```

Useful flags: `-proto json|binary`, `-delta=false`, `-tick 30`, `-lagcomp`, `-join-limit 0` (disable the limiter for load tests),
`-trust-cf` (behind Cloudflare), `-mask-ips on|off|auto`, `-allow-solo` (start with one player, for testing).

Load test and measurements:

```
cd tools/bots && go vet ./... && go build -o bots.exe .
powershell -File tools/bots/measure.ps1        # full matrix, about 8 minutes, writes docs/measurements-raw/
```

Single run by hand: start the server with `-join-limit 0 -allow-solo`, then `bots.exe -url ws://127.0.0.1:8080/ws -n 50 -duration 30s`.

Internet play: `cloudflared tunnel --url http://localhost:8080`, run the server with `-trust-cf` so the real client IP comes from
`CF-Connecting-IP` (only safe when the server is reachable through the tunnel alone; otherwise anyone can forge that header).
LAN: allow the port in the OS firewall; on macOS accept the incoming-connection prompt.

## What you must do by hand

1. Install the Unity editor and follow `docs/UNITY_SETUP.md` (packages, mixer, scene, prefabs, wiring, WebGL build, copy to `client-build/`).
2. Fix whatever the first compile reports (MonoBehaviour scripts only; the core is already verified by cscheck).
3. Make or find sounds and music (check licences, credit them in the report).
4. Test with two browser tabs, then two machines on the LAN, then through the tunnel.
5. For the report: use `docs/measurements.md`, `docs/protocol.md` and `docs/DECISIONS.md`; repeat the measurement runs on the final build if you change the protocol.
