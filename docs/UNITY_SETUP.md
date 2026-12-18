# Unity setup (manual steps)

The C# scripts are in `client/Assets/Scripts/` and `client/Assets/Plugins/WebGL/`. Scenes, prefabs, art, sounds
and the mixer are yours to make. This list is the exact order. The scripts were written without Unity installed,
so **compile errors on the first import are possible**; fix them in the order the Console shows them
(`tools/cscheck` only compiles the engine-free files, see STATUS.md).

## 1. Project

1. Unity Hub, install **Unity 6 LTS** with the **WebGL Build Support** module.
2. Create a project from the **2D (Built-in Render Pipeline)** template, or open the existing `client/` folder
   as the project. If you create a new project elsewhere, copy `Assets/Scripts` and `Assets/Plugins` into it.
3. `Edit > Project Settings > Player > Other Settings`:
   * **Active Input Handling: Input Manager (Old)** (the scripts use `UnityEngine.Input`).
   * **API Compatibility Level: .NET Standard 2.1**.
4. `Window > Package Manager`:
   * `+ > Add package from git URL...` and enter `https://github.com/endel/NativeWebSocket.git#upm`.
   * Make sure **TextMeshPro** is installed (Unity UI package, usually present). Import the TMP Essentials when asked.
   * DOTween (optional, Asset Store, free): after import add `DOTWEEN` to
     `Project Settings > Player > Scripting Define Symbols`. Nothing requires it.

## 2. Audio mixer

1. `Assets > Create > Audio Mixer`, name it `MainMixer`.
2. Add two groups under Master: **Music** and **SFX**.
3. For each group, right-click the **Volume** label in the Inspector, `Expose 'Volume (of Music)' to script`,
   then in the Exposed Parameters list (top right) rename to exactly **MusicVolume** and **SFXVolume**.
4. Sounds: import short clips (Vorbis, quality about 0.4, Load Type *Decompress On Load* for SFX, *Streaming* for music).
   Check each licence and credit it in your report if the licence asks for that.

## 3. Scene layout

One scene is enough (`Main`); the lobby and the match are two panels of one Canvas.

```
Main
 +- NetClient            (empty object, NetClient component)         editorServerUrl = http://localhost:8080
 +- AudioManager         (AudioManager component + an AudioSource for music)
 +- Arena                (MatchView + InputSender components)
 |    +- LocalShip       (sprite; drag into MatchView > Local Ship)
 |    +- StormRing       (optional ring sprite, scaled by MatchView)
 +- Main Camera          (orthographic, size 9 if worldScale 0.02: the 1600x900 arena becomes 32x18 units)
 +- Canvas
      +- JoinPopup       (panel with Step1 and Step2 children)
      +- LobbyPanel      (LobbyController)
      +- MatchPanel      (HudController, NetworkPanel)
```

Wire the inspector fields:

| Component | Field | Value |
|---|---|---|
| AudioManager | Mixer / Music Group / Sfx Group | `MainMixer`, its **Music** and **SFX** groups |
| AudioManager | Music Source | its AudioSource (Play On Awake **off**, Output = Music group) |
| AudioManager | Menu Music / Match Music | your two looping clips |
| AudioManager | Sfx Clips | 16 slots in this order: Shoot, Hit, Explosion, PickupShield, PickupOverdrive, PickupMine, Dash, MineArmed, MineExploded, StormWarning, Double, Triple, Rampage, UiClick, Countdown, Victory (empty slots are skipped) |
| MatchView | Local Ship | the local ship object |
| MatchView | Remote Ship Prefab, Bullet Prefab, Mine Prefab | prefabs (sprites with a glow material). The bullet prefab can be empty of scripts, `BulletView` is added at runtime |
| MatchView | Ghost Prefab | optional: a faint copy of the ship that shows the raw server position (network panel toggle) |
| InputSender | Match / Cam | the MatchView and the main camera |
| JoinPopup | all | root panel, Step 1 and Step 2 panels, the name `TMP_InputField`, counter text, Random / Next / Back / Join buttons, Join label, error text |
| LobbyController | Popup / Match / panels | JoinPopup, MatchView, LobbyPanel, MatchPanel |
| LobbyController | Row Prefab | an object with **four** `TMP_Text` children in this order: name, IP, ping, ready |
| LobbyController | Mode Dropdown | two options in this order: *Free-for-all*, *Lag Roulette* |
| HudController | Match + texts | MatchView, health bar (Slider), ammo, timer, score, kill feed, banner, countdown, scoreboard panel (hidden), storm-edge Image (full-screen red vignette, alpha 0) |
| NetworkPanel | Panel / Match / controls | the F3 panel, MatchView, the toggles and sliders (the script sets their ranges), a `RawImage` for the ping graph |
| AudioToggleButton | Kind | one **Music** and one **Sfx** button in the lobby header, and again in the HUD top-left under the room panel |

Prefab notes: ships and bullets face **+X** at rotation 0 (the scripts rotate around Z, y is up).
Set every `TMP_Text` that shows a player name to **Rich Text off** (the scripts also do this in code).

## 4. WebGL build settings

1. `File > Build Profiles` (or Build Settings): select **Web**, `Switch Platform`, add the `Main` scene.
2. `Project Settings > Player > Publishing Settings` (WebGL):
   * **Compression Format: Gzip**. Do **not** use Brotli: browsers only accept it over HTTPS, which breaks the LAN demo over plain `http://`.
   * **Decompression Fallback**: leave off. The Go server already sends the right `Content-Encoding` for `.gz` files.
   * **Data caching**: on.
3. `Player > Resolution and Presentation`: **Run In Background** on (otherwise the game freezes when you click another tab, and the other player sees you vanish).
4. `Player > Other Settings`: **Managed Stripping Level: Low** if you hit missing-type errors from JsonUtility.
5. Optional: tick **Strip Engine Code** off for the first build, it is easier to debug.

## 5. Build and copy

1. `Build` into a new empty folder, for example `C:\build\neon-web`.
2. Copy the **contents** of that folder (`index.html`, `Build/`, `TemplateData/`) into `neon-arena/client-build/`,
   replacing the placeholder `index.html`.
3. Start the server from the repository root (it serves `client-build/`):

   ```
   cd server
   go run . -addr 0.0.0.0:8080 -static ../client-build
   ```
4. Open `http://localhost:8080/`. Create a room, copy the invite link, open it in a **second browser tab**:
   each tab keeps its own session token in `sessionStorage`, so two tabs are two players.
5. Press **F3** in a match for the network panel. The usual demo:
   1. Prediction on, lag slider 0: the ship moves instantly.
   2. Lag slider 200 ms: still instant (prediction), small correction pops on collisions.
   3. Prediction off: the ship now answers one round trip late.
   4. Interpolation delay 0 vs 100 ms: remote ships stutter vs move smoothly.

## 6. Editor and desktop testing

In the editor `Application.absoluteURL` is empty, so `NetClient > Editor Server Url` is used
(default `http://localhost:8080`; the scripts convert it to `ws://`). A desktop build also accepts
`-server=http://192.168.1.20:8080` on the command line. The clipboard and sessionStorage functions fall back
to the system clipboard and `PlayerPrefs`.

## 7. Common problems

* **"WebSocket connection failed" in the browser console**: the page is `https://` but the server link is `ws://`. The scripts derive the scheme from the page, so this usually means a hard-coded `editorServerUrl` in a WebGL build. Leave the field alone; it is ignored in WebGL when the page URL is valid.
* **Browser shows a gzip or wasm error**: you built with Brotli, or something rewrote the files. Rebuild with Gzip and copy again.
* **No sound until clicking**: expected; the music starts after the join popup click.
* **Movement rubber-bands in a build but not in the editor**: Unity versions with fused multiply-add on some CPUs can differ in the last bit of the float maths. The reconciliation corrects it within a snapshot, and `tools/cscheck` verifies the code path bit for bit on .NET.
