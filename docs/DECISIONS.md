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
