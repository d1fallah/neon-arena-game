# Neon Arena

A real-time multiplayer **neon arena shooter** that runs in the browser. 2 to 8 players per room, first to 20
eliminations wins. Built as a university project for *Advanced Network 2*, so the focus is the networking: a
server-authoritative Go server, client-side prediction, lag compensation and a compact binary protocol.

| Lobby | In-match HUD |
|---|---|
| ![Lobby](docs/images/lobby.png) | ![Match HUD](docs/images/match-hud.png) |

*These two images are the UI design the game is built to match.*

## Features

**Gameplay**
- Top-down ship combat: move, aim with the mouse, fire, dash.
- Power-ups: Shield, Overdrive (fire rate), Mine, Lag Bomb.
- A shrinking storm that pushes players together.
- Kill streaks (DOUBLE, TRIPLE, RAMPAGE) and a bounty on the leader.
- Modes: Free-for-all, Teams, King of the Hill, Lag Roulette (the server adds random lag to one player each round).
- Sound effects and two music loops, with separate Music and SFX mute buttons.

**Networking**
- **Server-authoritative:** each room is one goroutine with a fixed 30 Hz tick. Clients send inputs only (about 60 per second), never positions or hits.
- **Client-side prediction and server reconciliation:** your ship moves instantly and is corrected when the server state arrives.
- **Entity interpolation:** other players are drawn about 100 ms in the past.
- **Lag compensation:** the server rewinds player positions to what the shooter saw when it checks a hit.
- **Binary protocol with delta snapshots**, with JSON kept selectable for debugging.
- **Heartbeat (ping/pong), jitter estimate and reconnection** to the same match with a session token.
- **In-game network panel (F3):** ping, jitter, tick rate, bandwidth, ping graph and a lag simulator.
- **Load-test bots in Go** that connect 100+ fake players and measure CPU and bandwidth.

Measured on an i3-12100F, bots on the same machine (details in [docs/measurements.md](docs/measurements.md)):

| | Result |
|---|---|
| Snapshot size, JSON | 847 bytes |
| Snapshot size, binary + delta | 56 bytes (15x smaller overall) |
| Bandwidth per player | about 2.6 KB/s down, 0.6 KB/s up |
| Server CPU at 100 players | about 27% of one core |
| Average room tick | about 64 µs of a 33 ms budget |

## How it works

```
Browser (Unity WebGL)  <--- one WebSocket (ws://host/ws) --->  Go server
  input sender (60/s)                                           Hub: players, rooms, rate limits
  prediction + reconciliation                                   one goroutine per room, 30 Hz
  interpolation buffer (100 ms)                                 snapshots, events, lag compensation
```

One Go process on one port: `GET /` serves the Unity web build and `/ws` upgrades to a WebSocket.
The server records each client's IP at the upgrade, shows it in full on a LAN and masks it online.

## Run it

Requirements: [Go](https://go.dev/dl/) 1.27 or newer (see `server/go.mod`). The WebGL build is already in `client-build/`.

```
cd server
go run . -addr 0.0.0.0:8080 -static ../client-build
```

Open `http://localhost:8080/`. Add `-allow-solo` to start a match with one player (for testing).

**On a LAN:** other devices open `http://<your-ip>:8080/`.
- Windows: `powershell -ExecutionPolicy Bypass -File scripts\lan-server.ps1` opens the firewall port, prints the links and starts the server.
- macOS: find your address with `ipconfig getifaddr en0`, and allow incoming connections when macOS asks.
- Some university Wi-Fi networks isolate devices from each other. A phone hotspot or your own router works around that.

Useful server flags: `-proto json|binary`, `-delta`, `-tick 30`, `-trust-cf` (read `CF-Connecting-IP` behind a Cloudflare Tunnel), `-join-limit`, `-room-ttl`, `-reconnect-grace`. Run `go run . -h` for all of them.

## Controls

| Key | Action |
|---|---|
| W A S D / arrows | Move |
| Mouse | Aim |
| Click / Space | Fire |
| Shift | Dash |
| E / right click | Drop a mine |
| F3 | Network panel |

## Tests and tools

```
cd server && go vet ./... && go test ./...        # server tests
dotnet run --project tools/cscheck                # client scripts checked against the server's binary format
cd tools/bots && go run . -url ws://127.0.0.1:8080/ws -n 50   # load test with 50 fake players
```

## Build the client

The Unity project is in `client/` (Unity 6000.7.1f1). Open it, run **Tools > Neon Arena > Build Main Scene**,
assign the audio mixer, then build for Web (Gzip compression, Run In Background on) and copy the output into
`client-build/`. The exact steps are in [docs/UNITY_SETUP.md](docs/UNITY_SETUP.md).

## Documentation

- [docs/protocol.md](docs/protocol.md): every message, JSON and binary layout
- [docs/measurements.md](docs/measurements.md): load-test method and results
- [docs/DECISIONS.md](docs/DECISIONS.md): design choices and why
- [docs/UNITY_SETUP.md](docs/UNITY_SETUP.md): editor and WebGL build steps
- [STATUS.md](STATUS.md): what is done, what is not, how to run everything

## Project layout

```
server/        Go server: hub, rooms, game rules, protocol codec
tools/bots/    load-test bots
tools/cscheck/ conformance checks for the C# client scripts
tools/audiogen/ generator for the sound effects and music
client/        Unity project (C# scripts, editor scene builder)
client-build/  the WebGL build served by the server
docs/          protocol, measurements, decisions, design
scripts/       LAN helper script
```

## Credits

The sound effects and music are synthesized by `tools/audiogen`, so they carry no third-party licence.
Fonts: Space Grotesk and JetBrains Mono (SIL Open Font License). Networking in the browser uses
[NativeWebSocket](https://github.com/endel/NativeWebSocket); the server uses `coder/websocket` and `skip2/go-qrcode`.
