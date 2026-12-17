# Decisions log

Choices made while working autonomously. Each line: what, and why.

## Environment
- **Go installed with `winget install GoLang.Go` (1.27.5).** Go was missing; the user chose winget.
- **Git:** `main` holds only the imported starter files; all work is on `dev`. Merge when you are happy.
- **No `-race` runs.** The race detector needs cgo and a C compiler, which this Windows PC does not have.

## Protocol (Phase 0)
- **Hand-written binary format** instead of MessagePack/Protobuf (user choice): no codegen, no IL2CPP/WebGL
  reflection trouble, smallest snapshots, every byte explainable in the report.
- **Format sniffed by first byte** (`{` = JSON, 1..31 = binary) because NativeWebSocket gives all frames as `byte[]`.
- **Server accepts both encodings of client messages always**; only what it *sends* is selected by flag or `?proto=`.
  Lets the browser and the bots mix formats, and makes debugging with a JSON client trivial.
- **Positions quantized to 0.1 unit in a `u16`**, not 0.01: the arena is 1600 units wide and 1600 x 100 overflows 16 bits.
  The player's own ship is sent as exact `f32` so reconciliation compares identical floats.
- **y axis up** (Unity 2D convention), so the client needs no coordinate flip.
- **Room slot id `pid` (0..7) in gameplay messages**, global `id` only in `welcome`; fits one byte.
- **Delta against the last snapshot sent to the same client**, valid because WebSocket is TCP (ordered, reliable).
  Keyframe = delta against an all-zero baseline, so one code path serves both; `delta=false` sends only keyframes.
- **Bullets are events, not entities**: a `shot` carries the spawn and direction, clients extrapolate the straight line.
  Saves most of the snapshot bytes and makes client-side shot prediction natural.
- **Pickups sent as one bitmask** (their positions and types come from `match_start`).
- **Dash direction stored as the last movement button nibble**, not a vector, so the shared movement code needs
  only `sqrt` and is bit-identical between Go and C#.
- **Aim is not part of movement**, so trig (not reproducible across platforms) never affects prediction.
- **`input` carries `vt`** (render time) for lag compensation and is clamped server-side to 250 ms.
- **Mode `teams` and `koth` rejected with `mode_unsupported`**: the brief lists them, the assignment phases do not require them.

## Server and game (Phases 1-3)
- **Sessions outlive sockets.** The room holds a `Session` (implements `game.Peer`), not a socket, so a reconnect just
  swaps the socket under the same Peer and the room never notices; `Connected()` drives "rejoining...".
- **One outbound queue per socket, one write loop.** Control frames and events are never dropped; a snapshot replaces an
  older unwritten snapshot (latest wins). More than 512 queued items closes the client as too slow. With injected lag the
  queue turns into a timestamped FIFO, which is how Lag Roulette delays outbound traffic without reordering it.
- **Inbound lag is applied as a due-time on inputs** (arrival + lag) instead of delaying the read loop, so the 60 Hz
  stream keeps its rhythm and only its latency changes.
- **The simulation clock is the tick counter** (`tick * 1000 / tickRate`), so powerup/storm/cooldown timing is
  deterministic and unit-testable; wall time is used only for the input budget and for `timeMs`/lag-compensation history.
- **Input budget:** each tick adds `elapsed * 60` steps (capped at 8). Prevents speed hacks, and a late client catches up
  by a bounded burst instead of teleporting.
- **Lag compensation:** a bullet remembers how many ms the shooter was in the past (`now - vt`, clamped 0..250) and is
  tested every tick against *rewound* target positions (interpolated 1.3 s ring buffer). The bullet itself is not
  rewound because the shooter's screen also shows the bullet "now" and the targets in the past.
- **Bullets are tested in 8-unit sub-steps** (bullet moves 30 units per tick, hit radius is 20), so nothing tunnels.
- **Dead players' inputs are consumed (acked) but ignored**, so the client's pending-input list never stalls.
- **Storm and mine kills:** storm kills award nothing; mine kills credit the mine's owner. An expired mine vanishes
  without damage. The owner is immune to their own mine's trigger but not to the blast.
- **Bounty:** only the *sole* leader with 3+ points carries it; its value is `clamp(streak, 1, 5)`; the killer of the
  carrier gets `1 + bounty` points.
- **Joining a running match is refused (`in_match`)**: rejoining uses the session token. Keeps the snapshot protocol simple.
- **`/stats` has no IPs or names** (aggregate only), so it is safe to leave on when the server is public.
- **WebSocket compression is disabled**: per-message deflate would distort the bandwidth measurements and cost CPU.

## Bandwidth (Phase 4)
- **Delta baseline = last snapshot written to that socket**, kept in the write loop (`proto.SnapEncoder`). Snapshots dropped
  by the latest-wins queue never reach the encoder, so they never become a baseline the client does not have.
- **Keyframes** are forced on first snapshot, `ResetBaseline()` (match start, reconnect) and when `delta=false`.
- **Golden vectors in one file** (`server/proto/testdata/golden.json`, frames as hex + expected decoded values with float
  bit patterns) rather than many `.bin` files: one artifact the C# conformance check can read. Regenerate with
  `UPDATE_GOLDEN=1 go test ./proto`.
- **Event batches carry both encodings** (`proto.Frame{JSON, Bin}`) built once and shared by every recipient.
