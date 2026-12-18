# Neon Arena wire protocol (version 1)

One WebSocket per player: `ws(s)://<host>/ws`. The Go server is the only authority. Clients send
**inputs** (about 60/s) and low-frequency control messages. The server runs each room at 30 Hz and
sends **snapshots** plus **event** batches. Clients never send positions or hits.

This document is the contract for both `server/proto` (Go) and `client/Assets/Scripts/Net` (C#).
If they disagree, this file wins and the code is the bug.

## 1. Transport and framing

| Frame            | Meaning                                                                     |
|------------------|-----------------------------------------------------------------------------|
| first byte `{`   | UTF-8 JSON object with a `"type"` field                                     |
| first byte 1..31 | binary message; the first byte is the binary type (section 5)               |

Receivers decide by the **first byte**, not by the WebSocket text/binary frame flag, because Unity's
NativeWebSocket hands every frame over as `byte[]`. A server sends JSON as text frames and binary as
binary frames anyway.

**What the server sends is chosen once per connection** and announced in `welcome.proto`:

* `"json"`: every message is JSON, snapshots are full JSON objects (debugging, and the bandwidth baseline).
* `"binary"`: `snapshot`, `event`, `ping`, `pong` are binary. Everything else stays JSON, because it is
  rare and easier to debug (`welcome`, `room_*`, `player_list`, `match_*`, `error`, ...).

Server default comes from the `-proto` flag. A client may override it with query parameters on the
upgrade URL: `/ws?proto=json` or `/ws?proto=binary&delta=0` (`delta=0` turns delta snapshots off).
**The server accepts both encodings of `input`, `ping` and `pong` at all times**, whatever it sends.

Limits: max inbound message 4 KiB, inbound rate cap 200 messages/s per connection (excess closes the socket).

## 2. Conventions

* **Coordinates:** Unity 2D style. x to the right, y **up**, origin bottom-left, arena `0..W` by `0..H`
  (default 1600 x 900 units). Angles are radians counter-clockwise from +x.
* **Server time** `st` / `timeMs`: milliseconds since the server process started, as `uint32`.
* **Ids:** `id` (string) identifies a connection globally. `pid` (0..7) is the **slot inside a room**; all
  gameplay messages use `pid`, so it fits one byte. `255` means "nobody / the world".
* **Names** are plain text. Clients must never render them as markup (disable rich text).
* Colours: slot `pid` maps to a palette index on the client (cyan, pink, lime, orange, violet, white, yellow, red).
* JSON is written so that Unity `JsonUtility` can read it: flat objects, arrays of objects, no maps, no
  null, no nesting deeper than needed. Unused fields of a generic object are `0` / `""`.

## 3. Client to server (JSON)

| `type`        | Fields                                   | Notes |
|---------------|------------------------------------------|-------|
| `create_room` | `name`, `mode`                           | Creates a room, joins it as host. `mode`: `ffa` or `lag_roulette` |
| `join_room`   | `room`, `name`                           | `room` is the 4-character code, case-insensitive |
| `reconnect`   | `token`                                  | Must be the first message on a new socket (section 8) |
| `ready`       | `ready` (bool)                           | Lobby only |
| `settings`    | `mode`                                   | Host only, lobby only |
| `start`       | (none)                                   | Host only. All players ready and at least 2 players (the `-allow-solo` flag lifts the minimum) |
| `leave`       | (none)                                   | Leave the room, keep the socket |
| `ping`        | `t` (client clock, ms)                   | Server answers with `pong` |
| `pong`        | `t` (echo)                               | Answer to a server `ping` |
| `input`       | `seq`, `buttons`, `aim`, `vt`            | See below. Also available as binary (section 5.1) |

`input`:

* `seq`: uint32, increases by 1 per input. The server applies inputs strictly in order.
* `buttons`: bit mask: `1` up, `2` down, `4` left, `8` right, `16` fire, `32` dash, `64` drop mine.
* `aim`: uint16 angle, `radians / 2π * 65536`.
* `vt`: the server time (ms, uint32) the player was **rendering** when the input was made (clock-synced
  `now - interpolation delay`). The server uses it for lag compensation (section 9).

`seq` stays monotonic for the lifetime of the page, **across matches and reconnects**: the server accepts any first
`seq` after `match_start` and then drops anything that is not newer than the last one it queued (duplicates, reordering).
Gaps are fine; the `ack` in snapshots tells the client what was applied.

The server applies at most about 60 steps per second per player (a time budget with a burst of 8), so sending inputs
faster than real time cannot speed a ship up; surplus inputs wait in a queue of 64.

Each input is one fixed simulation step of **1/60 s**. The client never sends a time step or a position.

## 4. Server to client (JSON)

| `type`         | Fields |
|----------------|--------|
| `welcome`      | `id`, `token`, `ip`, `proto`, `delta` (bool), `tickRate`, `st`, `masked` (bool) |
| `room_created` | `room` |
| `room_joined`  | `room`, `pid`, `host` (bool), `mode`, `max` |
| `room_left`    | (none) |
| `player_list`  | `room`, `mode`, `max`, `phase`, `players` (array of player entries) |
| `match_start`  | `mode`, `countdown` (seconds), `pid`, `map`, `rules` |
| `match_end`    | `winner` (pid or 255), `reason` (`score`, `time`), `scores` (array) |
| `error`        | `code`, `message` |
| `ping`, `pong`, `snapshot`, `event` | JSON form in `json` mode only; binary otherwise |

### welcome
Sent immediately after the upgrade (and again after a successful `reconnect`).
`ip` is the client's own address as the server saw it (`CF-Connecting-IP` behind a tunnel); it is the
caller's own, so it is never masked. `token` is the 128-bit session token, 32 hex characters.
`tickRate` is the room tick rate in Hz (30). `st` is the current server time for a first clock estimate.

### player_list
Rebroadcast on every membership/ready change and every 2 s (ping and jitter refresh).

Player entry: `{ pid, name, ip, ping, jitter, ready, host, connected }`

* `ip`: full `203.0.113.7:51234` when the server runs unmasked (LAN). When masked: `203.0.•••.•••`
  (IPv6: `2001:db8:•••`). The room's own entry for the receiver is also masked when `welcome.masked` is true;
  the receiver already has the real value from `welcome`.
* `ping` / `jitter`: milliseconds measured by the server (section 8). `-1` when unknown.
* `connected: false` means the slot is held for a reconnect ("rejoining...").
* `phase`: `0` lobby, `1` countdown, `2` playing, `3` ended.

### match_start
Sent when the countdown begins.

```json
{ "type":"match_start", "mode":"ffa", "countdown":3, "pid":2,
  "map":   { "w":1600, "h":900,
             "obstacles":[ {"shape":"rect","x":300,"y":600,"w":140,"h":40,"r":0},
                           {"shape":"circle","x":600,"y":720,"w":0,"h":0,"r":35} ],
             "spawns":[ {"x":200,"y":150} ],
             "pickups":[ {"x":920,"y":720,"kind":1} ] },
  "rules": { "tickRate":30, "stepsPerSecond":60, "shipRadius":16, "moveStep":4.0,
             "dashStep":14.0, "dashSteps":8, "dashCooldownSteps":180,
             "bulletSpeed":900, "bulletLife":1.2, "bulletRadius":4, "maxHp":100, "maxAmmo":24,
             "damage":20, "winScore":20, "timeLimit":300, "respawnMs":2000,
             "stormCenterX":800, "stormCenterY":450, "stormStart":820, "stormMin":160,
             "interpMs":100 } }
```

`obstacles` for `rect`: `x,y` is the **lower-left corner**, size `w,h`. For `circle`: `x,y` is the centre, `r` the radius.
`pickups[i].kind`: `1` shield, `2` overdrive, `3` mine. The snapshot's pickup bit `i` says whether slot `i` is active.
The client must take the map and rules from this message; it does not hard-code them.

### match_end
`scores`: array of `{ pid, name, kills, deaths, score }`, sorted best first. After 10 s the room returns to the lobby.

### error
`code` is one of: `room_not_found`, `room_full`, `name_invalid`, `rate_limited`, `bad_token`, `not_host`,
`not_ready`, `bad_message`, `mode_unsupported`, `in_match` (joining a running match without a reserved slot).
`message` is human readable English. After `rate_limited` the server does not close the socket.

### Join flow

```
client                               server
  | ---- (WebSocket upgrade) ------->|   IP recorded here
  |<------------------- welcome -----|
  | -- create_room {name,mode} ----->|   (or join_room {room,name})
  |<-------------- room_created -----|   (create only)
  |<--------------- room_joined -----|
  |<--------------- player_list -----|   (to everyone in the room)
  | -- ready {ready:true} ---------->|
  | -- start ----------------------->|   (host)
  |<--------------- match_start -----|
  |<=========== snapshot / event ====|   30 Hz
  | ========= input (60 Hz) -------->|
  |<----------------- match_end -----|
```

The invite link is built by the **client** from the page's own address: `<origin>/?room=K7QX`. The server only
has to find the room by code.

## 5. Binary messages

Primitives (all little endian):

| Name        | Encoding |
|-------------|----------|
| `u8`, `u16` | fixed width |
| `f32`       | IEEE-754 single |
| `uvar`      | unsigned LEB128, 7 bits per byte, high bit = more bytes (max 5 bytes for uint32) |
| `zz`        | signed value, zigzag then `uvar`: `z = (n << 1) ^ (n >> 31)`, back: `n = (z >> 1) ^ -(z & 1)` |
| `pos`       | position in **decis**: `u16 = round(units * 10)`, range 0..6553.5 units |
| `ang`       | `u16 = round(radians / 2π * 65536) mod 65536` |

Binary type byte: `1` input, `2` snapshot, `3` event, `4` ping, `5` pong.

### 5.1 `input` (type 1), client to server

```
u8   type = 1
uvar baseSeq          seq of the first input in this message
uvar vt               server time (ms, uint32) the client was rendering
u8   count            1..4 inputs (the client sends several only if its frame was late)
count x { u8 buttons, u16 ang }      i-th input has seq = baseSeq + i
```
A single input is 1 + 1..3 + 4..5 + 1 + 3 = about 11 bytes, against about 75 bytes of JSON.

### 5.2 `ping` (4) and `pong` (5)

```
ping: u8 4, uvar t
pong: u8 5, uvar t, [uvar st]        st present only in the server's answer to a client ping
```

### 5.3 `snapshot` (type 2), server to client

A snapshot is the state of the match at one tick, **from the receiver's point of view**: it contains the
receiver's own ship at full precision (`self`) and every other ship quantized (`players`).

Snapshot fields (this is also the JSON shape, section 6):

| Field      | Meaning |
|------------|---------|
| `tick`     | server tick counter |
| `timeMs`   | server time at this tick |
| `ack`      | seq of the last input of **this client** the server has applied |
| `phase`    | 0 lobby, 1 countdown, 2 playing, 3 ended |
| `clock`    | seconds left in the match (countdown: seconds to go) |
| `self`     | own ship, exact: `x y` (f32), `dashLeft`, `dashCd`, `moveDir`, `hp`, `ammo`, `flags`, `score`, `streak`, `shieldDs`, `overdriveDs` |
| `players`  | other ships: `pid x y ang hp flags score` (`x`,`y` in decis) |
| `pickups`  | bit `i` set = pickup slot `i` is active |
| `mines`    | `id pid x y armed` |
| `stormR`   | storm radius in decis |

`flags` (both for `self` and `players`): bit0 alive, bit1 shield, bit2 overdrive, bit3 carrying a mine,
bit4 spawn-protected, bit5 dashing, bit6 bounty on this player, bit7 reserved. A dead ship is not rendered; `players`
keeps listing it with `alive = 0` so the scoreboard stays complete.

`self` carries exactly the fields the shared movement code needs to be replayed, so prediction can be
reconciled bit-exactly: `x`, `y`, `dashLeft` (steps of dash remaining), `dashCd` (steps of cooldown remaining),
`moveDir` (the button nibble of the last movement; dash direction when no key is held).

**Wire layout.** Every number that can change is sent as a zigzag **difference against a baseline**, which is
the last snapshot the server sent to this same client (`KEY` snapshots use an empty baseline of all zeros, so
the same code handles both). This is valid because WebSocket runs on TCP: in order, no loss.

```
u8   type  = 2
u8   flags            bit0 KEY, bit1 MINES, bit2 PICKUPS, bit3 STORM
zz   tick   - base.tick
zz   timeMs - base.timeMs
zz   ack    - base.ack
u8   phase
zz   clock  - base.clock
--- self block
u8   selfMask          bit0 pos, bit1 dash, bit2 vitals, bit3 flags, bit4 score, bit5 power-ups
 [bit0] f32 x, f32 y                       (full precision; sent when changed)
 [bit1] u8 dashLeft, uvar dashCd, u8 moveDir
 [bit2] u8 hp, u8 ammo
 [bit3] u8 flags
 [bit4] u8 score, u8 streak
 [bit5] u8 shieldDs, u8 overdriveDs        (remaining time in tenths of a second)
--- other players
uvar n                  number of changed or new players
n x { u8 pid, u8 mask,  mask bit0: zz dx, zz dy   (decis, vs baseline; new player: vs 0)
                        mask bit1: zz dAng        (int16 wrap-around difference of ang)
                        mask bit2: u8 hp
                        mask bit3: u8 flags
                        mask bit4: u8 score }
uvar r                  number of players gone since the baseline
r x u8 pid
--- optional blocks
[PICKUPS] uvar pickupMask
[MINES]   uvar m, m x { u8 id, u8 pid, u16 x, u16 y, u8 armed }     (the complete list; not delta coded)
[STORM]   zz stormR - base.stormR
```

In a delta snapshot a player that did not change is simply absent from the list. A `KEY` snapshot lists every
player with `mask = 0x1F`. Keyframes are sent on join, reconnect, and every snapshot when `delta=0`.
The client keeps the last decoded snapshot as the next baseline.

### 5.4 `event` (type 3), server to client

Events are things that happened at a tick and are not recoverable from state: shots, hits, kills, pick-ups,
announcer lines, storm timing. They are sent as one batch per tick, **only when there is something to say**.

```
u8   type = 3
uvar tick
u8   count
count x { u8 kind, fields by kind }
```

| code | JSON `kind`      | JSON fields used                          | Binary fields after the kind byte |
|-----:|------------------|-------------------------------------------|-----------------------------------|
| 1    | `shot`           | `pid`, `id`=bullet id, `x`,`y`, `ang`      | `u8 pid, uvar bid, u16 x, u16 y, u16 ang` |
| 2    | `hit`            | `pid`=shooter, `target`, `id`=bullet id, `x`,`y`, `a`=damage, `b`=1 if the shield absorbed it | `u8 pid, u8 target, uvar bid, u16 x, u16 y, u8 dmg, u8 flags` |
| 3    | `kill`           | `pid`=killer (255 = none), `target`=victim, `x`,`y`, `a`=cause (0 bullet, 1 mine, 2 storm), `b`=killer's streak, `c`=killer's new score | `u8 pid, u8 target, u16 x, u16 y, u8 cause, u8 streak, u8 score` |
| 4    | `pickup`         | `pid`, `a`=item (1 shield, 2 overdrive, 3 mine), `b`=pickup slot | `u8 pid, u8 item, u8 slot` |
| 5    | `streak`         | `pid`, `a`=streak count (2 double, 3 triple, 4+ rampage) | `u8 pid, u8 count` |
| 6    | `bounty`         | `pid`=player carrying it, `a`=value, `target`=player who claimed it (255 = just placed) | `u8 pid, u8 value, u8 claimedBy` |
| 7    | `storm_warning`  | `ms`=time until the next shrink            | `uvar ms` |
| 8    | `storm_shrink`   | `a`=target radius in decis, `ms`=duration  | `u16 radius, uvar ms` |
| 9    | `roulette`       | `pid`=lagged player, `a`=added delay in ms | `u8 pid, u16 delay` |
| 10   | `mine_placed`    | `id`, `pid`, `x`,`y`                       | `u8 id, u8 pid, u16 x, u16 y` |
| 11   | `mine_armed`     | `id`                                       | `u8 id` |
| 12   | `mine_exploded`  | `id`, `x`,`y`                              | `u8 id, u16 x, u16 y` |
| 13   | `respawn`        | `pid`, `x`,`y`                             | `u8 pid, u16 x, u16 y` |
| 14   | `dash`           | `pid`                                      | `u8 pid` |

JSON event object: `{ kind, pid, target, id, x, y, ang, a, b, c, ms }` (unused fields are `0`). In JSON,
`x`,`y` are plain units (floats) and `ang` is radians; in binary they are `pos` / `ang`.

**Bullets are not snapshot entities.** A `shot` event carries the spawn point and direction; every client moves
the bullet in a straight line at `rules.bulletSpeed` for `rules.bulletLife` seconds and removes it on a `hit` with
the same `id` (or when it hits an obstacle or the arena edge, which the client can also compute). The shooter's
client draws its own bullet immediately and reuses it when the server's `shot` arrives (prediction).

## 6. JSON form of the binary messages

The JSON mode carries the same fields, always as full snapshots (no delta):

```json
{ "type":"snapshot", "tick":1204, "timeMs":40133, "ack":2408, "phase":2, "clock":187,
  "self":{ "x":812.5, "y":341.25, "dashLeft":0, "dashCd":0, "moveDir":9, "hp":72, "ammo":18,
           "flags":1, "score":12, "streak":3, "shieldDs":42, "overdriveDs":0 },
  "players":[ { "pid":1, "x":930.4, "y":502.1, "ang":1.57, "hp":100, "flags":1, "score":10 } ],
  "pickups":5, "mines":[ { "id":3, "pid":1, "x":100.0, "y":50.0, "armed":1 } ], "stormR":612.5 }
```
`players[].x/y` are plain floats in JSON (the server sends the value it would quantize, rounded to decis).
`ping`/`pong`: `{"type":"ping","t":123456}`, `{"type":"pong","t":123456,"st":40133}`.

## 7. Bandwidth model (what the report measures)

Per client per second at 30 Hz, 8 players: JSON snapshots about 30 x 1.1 KB; binary keyframes about 30 x 90 B;
binary delta about 30 x 25-40 B. Inputs: JSON about 60 x 75 B, binary about 60 x 11 B. Measured numbers are in
`docs/measurements.md`; this section is only the expectation.

## 8. Heartbeat, jitter, reconnect

**Server to client ping, every 1 s:** `ping {t = server time}`. The client replies `pong {t}` immediately. The server
computes `rtt = now - t` per answer. `ping` shown to players is the smoothed value `srtt += (rtt - srtt) / 8`.
Jitter follows RFC 3550: `j += (|rtt - prevRtt| - j) / 16`. Both go into `player_list`.

**Client to server ping** (client chooses the rate, 1 per second is typical): `ping {t = client clock ms}`, answer
`pong {t, st}`. The client computes `rtt = clockNow - t` and the clock offset
`offset = st + rtt/2 - clockNow`, from which `serverNow = clockNow + offset`. It keeps the lowest-RTT samples of the
last few seconds, which is what the interpolation render time and `input.vt` are built from.

**Timeouts:** no inbound message for 10 s closes the socket.

**Session token and reconnect.** `welcome.token` identifies the player, not the IP (IPs change and can be
shared). When a socket drops while the player is in a room, the server keeps the slot (and the ship, which
stands still) for `-reconnect-grace` (default 30 s) and shows `connected:false` in `player_list`.
The client opens a new socket and sends `reconnect {token}` as its first message. Success: the server answers
`welcome` (same `id` and `token`), `room_joined`, `player_list`, and, if a match runs, `match_start` followed by a
**keyframe** snapshot. `error bad_token` if the token is unknown or the grace period has expired. After the grace
period the player is removed from the room. The client stores the token per browser tab (`sessionStorage`), never in
`PlayerPrefs`, so two tabs can be two different players.

## 9. Lag compensation contract

The server keeps 1 s of position history per ship. When it applies a fire input, it computes
`viewDelay = clamp(now - input.vt, 0, 250 ms)` and tests the bullet against enemy positions **rewound by
`viewDelay`**, so the shooter hits what they saw. The clamp bounds how far into the past a client can shoot
(a client that lies about `vt` gains at most 250 ms). This is why `vt` must be the render time of the shooter,
not the current server time.

## 10. Server-side lag (Lag Roulette)

In mode `lag_roulette` every 20 s the server picks one random connected player and delays everything it sends to
and accepts from them by `150 +- 30 ms` for 15 s, preserving order. An `event roulette` announces it. This is
independent of the client's own lag simulator, which is purely local and applied by the client to both directions.

## 11. Game modes, hills and the Lag Bomb

`create_room` / `settings` accept `mode` = `ffa`, `teams`, `koth` or `lag_roulette`. Anything else is `bad_message`.
All of this rides on JSON messages (`match_start`, `match_end`) and on the existing binary events; the binary
snapshot layout did not change.

| Mode | Rules |
| ---- | ----- |
| `ffa` | Every ship for itself. First to `rules.winScore` points; kills give 1 point plus the bounty. |
| `teams` | Two teams (cyan = 0, pink = 1), assigned alternately by slot order. Friendly fire is off for bullets and mines (a player still hurts themself with their own mine). A kill scores 1 for the killer's team; first team to `winScore` kills wins, the clock decides otherwise. No bounty. |
| `koth` | Standing alone inside the active hill earns 1 point per second; two or more ships contest it and nobody scores. Kills give no points. First to `rules.winScore` (60) wins. The storm is off. |
| `lag_roulette` | As `ffa`, plus the server-side lag of section 10. |

**match_start additions.** `map.hills`: `[{x,y,r}]`. `rules.hillPeriod`: seconds each hill stays active.
`team`: this player's team and `teams`: `[{pid, team}]` for everyone (Teams mode only, otherwise `0` / empty).
The active hill is never sent: both sides compute `index = (elapsedSeconds / hillPeriod) % len(hills)` with
`elapsedSeconds = rules.timeLimit - snapshot.clock` (the server uses `(ms - playStart) / 1000`, the same whole seconds).

**match_end additions.** `winnerTeam` (`-1` unless Teams mode; `-1` also means a draw), `teamScores` (`[team0, team1]`
in Teams mode) and `team` on every score entry.

**Lag Bomb.** A fourth pickup (`kind` 4, purple) on the map. Picking it up delays the nearest living enemy (never a
teammate, never someone already delayed) by 200 ms each way for 4 s, in order, like Lag Roulette. The server reuses
the `roulette` event: `a` carries the delay in ms with bit 15 (`0x8000`) set for a Lag Bomb; `a & 0x7fff == 0` means
the lag ended. If nobody can be hit the pickup stays on the map.
