# Measurements

Load tests of the Go server with `tools/bots` (fake players that join rooms, ready up, play a match and
send random inputs at 60 Hz). Everything here is reproducible with `tools/bots/measure.ps1`; the raw tool
output of every run is in `docs/measurements-raw/`.

## Setup

| | |
|---|---|
| Machine | Intel i3-12100F (4 cores / 8 logical), 16 GB, Windows 11 |
| Server | `server.exe -join-limit 0 -allow-solo -tick N -proto P -delta=D`, normal `go build`, Go 1.27.5 |
| Bots | `bots.exe`, same machine, loopback (`ws://127.0.0.1:8080/ws`) |
| Rooms | 8 players per room (100 bots = 12 full rooms + 1 room of 4) |
| Window | 5 s warm-up, then 30 s measured. Server counters are reset at the start of the window (`/stats?reset=1`) |
| Mode | Free-for-all, all bots playing at the start of the window (checked and printed) |

How each number is obtained:

* **Server CPU** = process CPU time (user + kernel, from `GetProcessTimes`) over the window divided by wall time.
  100% = one fully used core. The machine has 8 logical cores, so 27% of one core is 3.4% of the machine.
* **Tick time** = wall time of one room tick (simulation + building and queueing snapshots), measured with the
  Windows high-resolution counter. It is **per room tick**, not per server: with 13 rooms the server runs
  13 ticks every 33 ms. The budget is 33.3 ms at 30 Hz.
* **Bandwidth** = bytes of WebSocket payload per client counted by the server, plus a separate column that adds
  the WebSocket frame header (2 bytes down; 6 bytes up because client frames are masked). TCP/IP headers are not
  counted. The bots count what they receive and agree with the server numbers (cross-check line in the raw files).
* **RTT** = bot ping to server pong, measured by the bots.

## 1. Scaling with the number of players (30 Hz, binary + delta)

| Run | Bots | Tick rate | Server CPU (one core) | Tick avg / max (µs) | Down KB/s per client | Up KB/s per client | Avg snapshot (B) | RTT p50 / p95 / p99 (ms) |
|---|---|---|---|---|---|---|---|---|
| A1 | 10 | 30 Hz | 3.0% | 39 / 306 | 2.36 | 0.58 | 51 | 0.1 / 0.1 / 0.2 |
| A2 | 50 | 30 Hz | 12.7% | 62 / 8302 | 2.60 | 0.58 | 56 | 0.1 / 0.2 / 41.3 |
| A3 | 100 | 30 Hz | 27.1% | 64 / 1243 | 2.62 | 0.58 | 56 | 0.1 / 0.3 / 143.7 |
| A4 (stress) | 200 | 30 Hz | 49.2% | 65 / 1811 | 2.66 | 0.58 | 57 | 0.1 / 0.4 / 137.8 |

* CPU grows linearly with players: about 0.25% of a core per player. 200 players use half of one core.
* Bandwidth per client does not depend on the number of players on the server, because a room has at most 8.
  The cost is per room: 2.6 KB/s down and 0.58 KB/s up per player, about 21 KB/s per full room.
* The average tick takes about 64 µs, 0.2% of the 33 ms budget. The server is nowhere near CPU limited; the
  200-bot stress run still has the same tick time.
* The large **max** tick values (8.3 ms in A2) and the **p99 RTT** of 130–140 ms are scheduling noise from
  running 100–200 bot goroutines and the server on the same 8 logical cores (garbage collection and OS
  scheduling), not game-logic cost. p50 and p95 stay at 0.1–0.4 ms. A separate machine for the bots would
  remove most of this.

## 2. Message format and delta encoding (50 bots, 30 Hz)

| Run | Format | Server CPU | Tick avg (µs) | Down KB/s per client | Avg snapshot (B) |
|---|---|---|---|---|---|
| B1 | JSON (`-proto json`) | 13.7% | 63 | 30.88 | 847 |
| B2 | binary, full snapshots (`-delta=false`) | 13.2% | 62 | 4.64 | 125 |
| B3 | binary + delta | 13.7% | 61 | 2.61 | 56 |

* JSON to binary: **847 B to 125 B per snapshot (-85%)**. Positions become 16-bit fixed point, angles 16-bit,
  field names disappear.
* Binary to binary+delta: **125 B to 56 B (-55%)**. Overall, delta binary is **15x smaller than JSON**
  (30.9 to 2.6 KB/s down per client).
* Upstream: binary inputs cost 0.58 KB/s per client (60 inputs/s sent in bundles of up to 4). In JSON mode
  inputs are JSON too, so upstream rises to 3.69 KB/s (6x).
* Server CPU is almost identical because encoding is a small part of the work; the saving is bandwidth, which
  matters for players on mobile data and for the Cloudflare tunnel.
* Note: 56 B on average is for bots that move randomly. Idle players change less and compress even better;
  a fight with many events costs more.

## 3. Tick rate (100 bots, binary + delta)

| Run | Tick rate | Server CPU | Tick avg / max (µs) | Down KB/s per client | Snapshots/s | Avg snapshot (B) |
|---|---|---|---|---|---|---|
| C1 | 20 Hz | 23.3% | 89 / 699 | 2.15 | 20 | 61 |
| A3 | 30 Hz | 27.1% | 64 / 1243 | 2.62 | 30 | 56 |
| C2 | 60 Hz | 29.0% | 37 / 1012 | 4.15 | 60 | 53 |

* Bandwidth does **not** scale linearly with tick rate: 3x the ticks (20 to 60 Hz) costs only 1.9x the
  bandwidth, because delta snapshots are smaller when less time has passed between them (53 B at 60 Hz vs
  61 B at 20 Hz) and the fixed per-frame overhead is a small part.
* CPU rises from 23% to 29%. The per-tick time shrinks at higher rates because each tick has less to change,
  but there are more ticks.
* 30 Hz is the default: it gives a smooth 33 ms snapshot interval for a 100 ms interpolation buffer at
  2.6 KB/s per player. 60 Hz would be possible on this machine but halves the gain per byte.

## Caveats

* Bots and server share one machine and loopback, so there is **no network latency, loss or jitter**. These
  numbers measure server cost and message size, not network behaviour. The in-game lag simulator is the tool
  for the latency demo.
* Bots move randomly; real players cluster, fire and trigger more events, so snapshots will be somewhat larger.
* The Go timer on Windows has a coarse clock (about 0.5–15 ms). Tick and RTT times therefore use the Windows
  high-resolution counter (`QueryPerformanceCounter`); the first smoke test with the plain Go clock showed 0 µs.
* Single runs of 30 s, no repetitions: treat differences of a few percent (for example CPU in B1–B3) as noise.
* TCP/IP and TLS overhead is not included. Behind the Cloudflare tunnel the TLS records add a few percent.
