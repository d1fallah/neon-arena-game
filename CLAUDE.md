# Neon Arena — project brief

University project for the course **Advanced Network 2**. A real-time multiplayer browser game.
The course grades networking depth first, so networking features matter more than game content.

## Stack

- **Server:** Go. WebSockets via `coder/websocket` (or `gorilla/websocket`).
  The same Go binary also serves the Unity web build as static files.
- **Client:** Unity (C#), **Web (WebGL) build**.
  - Unity web builds cannot use `System.Net.WebSockets.ClientWebSocket`; use **NativeWebSocket** (`com.endel.nativewebsocket`).
  - The desktop build from the same project is a backup target.
- **Why WebSockets:** browsers give pages no raw UDP access, so WebSockets is the natural real-time transport for a browser game.
- **Messages:** JSON first for debugging, then a binary format (MessagePack or Protobuf) with delta snapshots. Measure bandwidth before and after for the report.

## Game concept

Top-down **neon arena shooter**, 2–8 players per room, free-for-all, first to 20 eliminations.
Glowing vector look (bloom, particle trails, explosions, screen shake). DOTween for UI animation.

Screens:
- Lobby: room code, copy invite link, QR code, player list with ping and ready state, match settings, start button.
- Match: kill feed, timer, leaderboard, health and ammo, network panel.

## Architecture: client-server over WebSockets

- Every player is a browser client (Unity WebGL) with **one WebSocket** to the server: `ws://<host>/ws`. No peer-to-peer.
- The Go server is the only authority. Clients send **inputs** (about 60/s); the server runs each room at **30 Hz** and sends back **snapshots**. Clients never send positions or hits.
- One Go process, one port: `GET /` serves the Unity web build over HTTP, `/ws` upgrades to WebSocket.
- Server parts: `/ws` handler (upgrade, read IP), Hub (registry: id → name, IP, conn, ping), one Room goroutine per match (tick loop, rules, power-ups, storm), a write loop per client, snapshot encoder (binary delta).

## Player IP addresses

- At the WebSocket upgrade the server records each client's address from `r.RemoteAddr`. Behind a Cloudflare Tunnel, read the `CF-Connecting-IP` header instead (RemoteAddr is the tunnel).
- Stored in the Hub's player record. Used for logs, per-IP join rate limiting and the lobby player list.
- LAN: show IPs in full in the lobby. Online: mask them (`192.168.•••.•••`) so players don't see each other's real IPs.
- IP is **not** the player's identity. Use a session token for reconnecting, since IPs change and several players can share one.

## Join popup (first screen after opening an invite link)

- Opening `/?room=K7QX` shows a popup over the dimmed arena before anything connects to a room.
- **Step 1, welcome and name:** a short description of the game, a name field (3–16 characters, live counter, "Random" button) and a default name like `Pilot_4821`. "Next" is disabled while the name is invalid.
- **Step 2, how to play:** key cards and the goal of the game, then "Join room K7QX".
- Controls: WASD or arrows to move, mouse to aim, click or Space to fire, Shift to dash, hold Tab for the scoreboard, F3 for the network panel.
- The chosen name goes in the `join_room` message. The server trims it, enforces 3–16 characters, rejects duplicates in the same room (adds a number) and never trusts the client's length check.
- Save the name locally (Unity `PlayerPrefs`) so returning players skip step 1 or get it pre-filled.
- Rendering names in the UI: treat them as plain text, never as markup.

## Audio: sound effects, background music, mute buttons

- Two separate toggles, shown in the lobby header and the in-game HUD (top-left, under the room panel): **Music** and **Sound effects**.
- Unity: one `AudioMixer` with two groups, `Music` and `SFX`, each with an exposed volume parameter. Muting sets the group to -80 dB, unmuting sets it back to 0 dB. Save both choices with `PlayerPrefs`.
- **Browser autoplay rule:** browsers block audio until the user has clicked something. Start the music (and the AudioContext) after the click in the join popup, never at page load.
- Sound effects are played by **events**, never streamed over the network:
  - Your own shot and dash play instantly (client-side prediction).
  - Hits, kills, pickups, streak banners and storm warnings play when the server's event arrives.
  - Other players' shots play at their position with volume by distance (`AudioSource` spatial blend).
- Effects to make: shoot, hit, explosion, pickup (one per power-up), dash, mine armed or exploding, storm warning, kill streak announcer, UI click, match countdown, victory.
- Music: one looping menu track and one looping match track. Use compressed audio (Vorbis) and keep the files small, because they ship inside the web build and slow the first load.
- Check the license of every sound and track. Credit them in the report if the license requires it.

## Fun features (gameplay)

- **Power-ups** on the map: Shield, Overdrive (fire rate), Mine. Optional: Lag Bomb (adds fake latency to the nearest enemy for a few seconds).
- **Shrinking storm** pushes players together; the edge of the screen glows red.
- **Kill streaks** with announcer banners (DOUBLE KILL, TRIPLE KILL) and a **bounty** on the leader.
- **Modes:** Free-for-all, Teams, King of the Hill, **Lag Roulette** (the server adds random lag to one player each round; it doubles as a live demo of prediction).
- Later: emotes, ship trail cosmetics, spectate after death.

## Networking features (the core of the grade)

1. **Server-authoritative:** each room is a goroutine with a fixed 30 Hz tick; clients send inputs only.
2. **Client-side prediction + server reconciliation:** the local ship moves instantly and is corrected when server state arrives.
3. **Entity interpolation:** remote players are rendered ~100 ms in the past.
4. **Lag compensation:** the server rewinds positions for hit detection.
5. **Binary protocol + delta snapshots.**
6. **Heartbeats (ping/pong) and reconnection** to the same match.
7. **In-game network panel:** ping, jitter, tick, bytes/sec, ping graph.
   Toggles: prediction on/off, interpolation delay, **lag simulator** (added delay and jitter). Key demo moment.
8. **Load-test bots in Go:** 100+ fake clients; measure CPU and bandwidth per player at different tick rates.

## Rooms and invite links

- Flow: `create_room` → server makes a code (e.g. `K7QX`) → `room_created` → the client builds `<page origin>/?room=K7QX`.
- A joining client reads `?room=` from `Application.absoluteURL`, connects, and sends `join_room`.
- **Never hard-code the host or `localhost`:** derive the WebSocket URL and the invite link from the page's own address.
- Clipboard: use a `.jslib` plugin (`navigator.clipboard.writeText`). Fall back to a selectable text field if the copy fails. Use `navigator.share` on mobile.
- Codes: 4 characters, leaving out look-alike characters (0/O, 1/I/L). Rate-limit join attempts per IP.
- Handle: room not found or expired, room full, cleanup a few minutes after the last player leaves.

## Hosting

- **Development and classroom demo:** the MacBook on the LAN. Listen on `0.0.0.0:8080`, use `ws://`, and allow incoming connections in the macOS firewall.
  University Wi-Fi may isolate clients from each other; a phone hotspot or own router is the backup.
- **Internet play:** the home PC (i3-12th gen, 16 GB) behind a **Cloudflare Tunnel** (`cloudflared`). It provides `https`/`wss`, needs no port forwarding and hides the home IP.
  The quick tunnel URL changes on each restart.
- Unity compressed builds: serve the correct `Content-Encoding` headers, or enable Decompression Fallback.

## Milestones

1. Connect; the server echoes messages; two players see each other move.
2. Lobbies, rooms and invite links.
3. Server-authoritative game rules at 30 Hz.
4. Prediction, reconciliation, interpolation, lag compensation.
5. Network panel and lag simulator.
6. Binary protocol, delta snapshots, load-test bots and measurements.
7. Polish: visuals, sound, scoreboard, reconnection.

## UI concept

Design mockups (in-game HUD and lobby): https://claude.ai/artifact/2GHMaFUJRr74x8ouFbFQWL
