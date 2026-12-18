// One-click builder for the Main scene. Menu: Tools > Neon Arena > Build Main Scene.
// Styled from docs/design/design-tokens.json (design frame 1280x720, CanvasScaler reference 1280x720, lengths 1:1).
// All sprites are rasterized here from the exact SVG shapes in docs/design/svg-white (no external converter needed):
//   * world / icon sprites are white and tinted with Image.color / SpriteRenderer.color
//   * UI chrome (9-sliced panels, buttons, inputs...) has its fill and border colours baked in
// Left for you: MainMixer + Music/SFX groups, audio clips, DOTween.
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using NeonArena.Audio;
using NeonArena.Game;
using NeonArena.Net;
using NeonArena.UI;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

public static class NeonArenaSceneSetup
{
    const string PrefabDir = "Assets/Prefabs";
    const string SpriteDir = "Assets/Sprites/UI";
    const string MatDir = "Assets/Sprites/UI/TextMaterials";
    const string SceneDir = "Assets/Scenes";
    const string ScenePath = "Assets/Scenes/Main.unity";

    // ---- design tokens (colors) ------------------------------------------------------------
    const string Cyan = "#22d3ee", CyanLight = "#67e8f9", CyanPale = "#a5f3fc";
    const string Pink = "#f472b6", PinkText = "#f9a8d4";
    const string Orange = "#fb923c", OrangeText = "#fdba74";
    const string Lime = "#a3e635";
    const string Violet = "#a78bfa";
    const string Yellow = "#fde047", YellowText = "#fcd34d";
    const string Red = "#f43f5e";
    const string TxPrimary = "#e6e9f5", TxSecondary = "#aab2d6", TxMuted = "#8b93b8", TxOnAccent = "#041014", TxError = "#fda4af";
    const string Panel = "#0c0e1c";
    const string Edge = "#788cff";

    static DefaultControls.Resources uiRes;
    static TMP_DefaultControls.Resources tmpRes;
    static TMP_FontAsset uiFont, monoFont;
    static readonly Dictionary<string, Sprite> Spr = new Dictionary<string, Sprite>();
    static readonly Dictionary<string, Material> GlowMats = new Dictionary<string, Material>();

    static Color C(string s)
    {
        float a = 1f;
        int at = s.IndexOf('@');
        if (at >= 0) { a = float.Parse(s.Substring(at + 1), CultureInfo.InvariantCulture); s = s.Substring(0, at); }
        Color c;
        ColorUtility.TryParseHtmlString(s, out c);
        c.a = a;
        return c;
    }

    // =========================================================================================
    //  ENTRY
    // =========================================================================================
    [MenuItem("Tools/Neon Arena/Build Main Scene")]
    public static void Build()
    {
        if (!EditorUtility.DisplayDialog("Build Main Scene",
            "This regenerates the sprites in Assets/Sprites/UI, the prefabs, and overwrites Assets/Scenes/Main.unity. Continue?", "Build", "Cancel")) return;
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;

        EnsureDir(PrefabDir); EnsureDir(SpriteDir); EnsureDir(SceneDir);
        InitResources();
        Spr.Clear(); GlowMats.Clear();
        GenerateSprites();

        // ---- prefabs (all face +X at rotation 0)
        GameObject remotePrefab = SpritePrefab("Remote Ship", "ship-hollow", C(Pink), 1);
        GameObject bulletPrefab = SpritePrefab("Bullet", "bullet", C(CyanPale), 3);
        GameObject minePrefab = SpritePrefab("Mine", "pickup-mine", C(Pink), 0);
        GameObject ghostPrefab = SpritePrefab("Ghost", "ship-ghost", C(Cyan), 1);
        GameObject rowPrefab = MakeRowPrefab();

        Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        new GameObject("EventSystem", typeof(EventSystem), typeof(StandaloneInputModule));

        var netGo = new GameObject("NetClient");
        var net = netGo.AddComponent<NetClient>();
        net.editorServerUrl = "http://localhost:8080";

        var audioGo = new GameObject("AudioManager");
        var src = audioGo.AddComponent<AudioSource>();
        src.playOnAwake = false; src.loop = true;
        var audio = audioGo.AddComponent<AudioManager>();
        audio.musicSource = src;
        AssignAudioClips(audio);

        // ---- camera: 32 x 18 world units = the 1280x720 design frame (1 design px = 0.025 units)
        var camGo = new GameObject("Main Camera", typeof(Camera), typeof(AudioListener));
        camGo.tag = "MainCamera";
        var cam = camGo.GetComponent<Camera>();
        cam.orthographic = true; cam.orthographicSize = 9f;
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = C("#07080f");
        camGo.transform.position = new Vector3(0, 0, -10);

        // ---- arena
        var arena = new GameObject("Arena");
        var match = arena.AddComponent<MatchView>();
        var input = arena.AddComponent<InputSender>();

        var grid = new GameObject("Grid", typeof(SpriteRenderer));
        grid.transform.SetParent(arena.transform, false);
        var gsr = grid.GetComponent<SpriteRenderer>();
        gsr.sprite = Spr["gridMatch"]; gsr.drawMode = SpriteDrawMode.Tiled; gsr.size = new Vector2(34, 20); gsr.sortingOrder = -10;

        var local = new GameObject("LocalShip", typeof(SpriteRenderer));
        local.transform.SetParent(arena.transform, false);
        var lsr = local.GetComponent<SpriteRenderer>();
        lsr.sprite = Spr["ship-filled"]; lsr.color = C(Cyan); lsr.sortingOrder = 2;

        var storm = new GameObject("StormRing", typeof(SpriteRenderer));
        storm.transform.SetParent(arena.transform, false);
        var ssr = storm.GetComponent<SpriteRenderer>();
        ssr.sprite = Spr["stormRing"]; ssr.color = C(Red + "@0.7"); ssr.sortingOrder = -1;

        match.localShip = local.transform;
        match.remoteShipPrefab = remotePrefab;
        match.bulletPrefab = bulletPrefab;
        match.minePrefab = minePrefab;
        match.ghostPrefab = ghostPrefab;
        match.stormRing = storm.transform;
        match.labelFont = monoFont;
        match.pickupRing = Spr["pickup-ring"]; match.pickupShield = Spr["pickup-shield"];
        match.pickupOverdrive = Spr["pickup-overdrive"]; match.pickupMine = Spr["pickup-mine"];
        input.match = match;
        input.cam = cam;

        // ---- canvas: Scale With Screen Size, 1280x720, match 0.5
        var canvasGo = new GameObject("Canvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        canvasGo.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
        var scaler = canvasGo.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1280, 720);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
        scaler.matchWidthOrHeight = 0.5f;
        Transform cv = canvasGo.transform;

        LobbyController lobby;
        GameObject lobbyContent = BuildLobby(cv, rowPrefab, out lobby);
        GameObject matchContent = BuildMatch(cv, match);
        JoinPopup popup = BuildJoinPopup(cv);
        BuildResults(cv);

        lobby.popup = popup;
        lobby.quitMatchButton = quitMatchBtn;
        lobby.match = match;
        lobby.lobbyPanel = lobbyContent;
        lobby.matchPanel = matchContent;
        lobbyContent.SetActive(false);
        matchContent.SetActive(false);

        EditorSceneManager.SaveScene(scene, ScenePath);
        AddToBuildSettings(ScenePath);
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        Selection.activeGameObject = netGo;
        Debug.Log("Neon Arena: Main scene built at " + ScenePath + " (sprites in " + SpriteDir + "). Still to assign by hand: " +
                  "AudioManager > Mixer, Music Group, Sfx Group (the 16 SFX clips and 2 music loops are auto-assigned from Assets/Audio); MainMixer exposed params MusicVolume / SFXVolume; " +
                  "Music AudioSource output group; DOTween (optional). Fonts: " + (uiFont ? uiFont.name : "TMP default") + " / " + (monoFont ? monoFont.name : "TMP default") + ".");
        EditorUtility.DisplayDialog("Done", "Main scene built.\nSee the Console for what is left to assign by hand.", "OK");
    }

    // =========================================================================================
    //  AUDIO: wire the generated clips (tools/audiogen -> Assets/Audio) into the AudioManager
    static readonly string[] SfxFiles =
    {
        "01_shoot", "02_hit", "03_explosion", "04_pickup_shield", "05_pickup_overdrive", "06_pickup_mine", "07_dash",
        "08_mine_armed", "09_mine_exploded", "10_storm_warning", "11_streak_double", "12_streak_triple", "13_streak_rampage",
        "14_ui_click", "15_countdown", "16_victory",
    };

    static AudioClip ImportClip(string path, bool music)
    {
        if (!System.IO.File.Exists(path)) return null;
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
        var imp = AssetImporter.GetAtPath(path) as AudioImporter;
        if (imp != null)
        {
            var s = imp.defaultSampleSettings;
            s.compressionFormat = AudioCompressionFormat.Vorbis;   // small download in the WebGL build
            s.quality = music ? 0.4f : 0.5f;
            s.loadType = music ? AudioClipLoadType.CompressedInMemory : AudioClipLoadType.DecompressOnLoad;
            imp.defaultSampleSettings = s;
            imp.forceToMono = true;
            imp.SaveAndReimport();
        }
        return AssetDatabase.LoadAssetAtPath<AudioClip>(path);
    }

    static void AssignAudioClips(AudioManager audio)
    {
        audio.sfxClips = new AudioClip[SfxFiles.Length];
        int found = 0;
        for (int i = 0; i < SfxFiles.Length; i++)
        {
            audio.sfxClips[i] = ImportClip("Assets/Audio/SFX/" + SfxFiles[i] + ".wav", false);
            if (audio.sfxClips[i] != null) found++;
        }
        audio.menuMusic = ImportClip("Assets/Audio/Music/menu_music.wav", true);
        audio.matchMusic = ImportClip("Assets/Audio/Music/match_music.wav", true);
        if (found < SfxFiles.Length || audio.menuMusic == null || audio.matchMusic == null)
            Debug.LogWarning("Neon Arena: some audio clips were not found under Assets/Audio (run tools/audiogen). Found " + found + "/16 SFX.");
    }

    // =========================================================================================
    //  RESULTS (end of match). Always-active holder with the script; Root is the shown overlay.
    static void BuildResults(Transform cv)
    {
        var holder = Stretch("ResultsPanel", cv);
        var rp = holder.AddComponent<ResultsPanel>();
        var root = Stretch("Root", holder.transform);
        rp.root = root;
        var dim = root.AddComponent<Image>();
        dim.color = C("#05060d@0.82");                      // blocks clicks behind it
        var card = Pic(root.transform, "Card", Spr["popup"], Color.white, "C", 0, 0, 520, 560);
        card.raycastTarget = true;
        GlowBehind(card.rectTransform, "glowPopup", C(Cyan + "@0.35"), 60, 0);
        rp.titleText = T(card.transform, "Title", "VICTORY", 44, Cyan, false, true, 4, TextAlignmentOptions.Center, "popupTitle");
        Pos(rp.titleText.gameObject, "TC", 0, 30, 480, 60);
        rp.subtitleText = T(card.transform, "Subtitle", "", 15, TxSecondary, false, false, 0, TextAlignmentOptions.Center);
        Pos(rp.subtitleText.gameObject, "TC", 0, 96, 480, 24);
        rp.listText = T(card.transform, "List", "", 15, TxPrimary, true, false, 0, TextAlignmentOptions.TopLeft);
        Pos(rp.listText.gameObject, "TL", 40, 140, 440, 300);
        rp.listText.overflowMode = TextOverflowModes.Truncate;
        rp.continueButton = Btn(card.transform, "ContinueButton", "startButton", "BACK TO LOBBY", 16, TxOnAccent, false, true, 2, "BC", 0, 28, 260, 52);
        root.SetActive(false);
    }

    // =========================================================================================
    //  LOBBY
    // =========================================================================================
    static GameObject BuildLobby(Transform cv, GameObject rowPrefab, out LobbyController lobby)
    {
        var holder = Stretch("LobbyPanel", cv);              // always active: carries the controller
        lobby = holder.AddComponent<LobbyController>();
        var content = Stretch("Content", holder.transform);  // shown / hidden by the controller
        var bg = Pic(content.transform, "Background", Spr["gridLobby"], Color.white, "S", 0, 0, 0, 0);
        bg.type = Image.Type.Tiled;

        // header
        var logo = Pic(content.transform, "Logo", Spr["logo-mark"], C(Cyan), "TL", 56, 40, 36, 36);
        var title = T(content.transform, "Title", "NEON ARENA", 30, TxPrimary, false, true, 6, TextAlignmentOptions.MidlineLeft, "lobbyTitle");
        Pos(title.gameObject, "TL", 106, 40, 420, 36);
        AudioButton(content.transform, "MusicToggle", AudioToggleButton.Kind.Music, "TR", 104, 40);
        AudioButton(content.transform, "SfxToggle", AudioToggleButton.Kind.Sfx, "TR", 56, 40);

        // room card
        var room = Pic(content.transform, "RoomCard", Spr["panelRoom"], Color.white, "TL", 56, 104, 380, 264);
        GlowBehind(room.rectTransform, "glowRoomCard", C(Cyan + "@0.08"), 30, 0);
        var label = T(room.transform, "Label", "ROOM CODE", 12, TxMuted, false, false, 2, TextAlignmentOptions.MidlineLeft);
        Pos(label.gameObject, "TL", 24, 24, 200, 14);
        lobby.roomCodeText = T(room.transform, "RoomCode", "----", 56, Cyan, true, true, 14, TextAlignmentOptions.MidlineLeft, "roomCode");
        Pos(lobby.roomCodeText.gameObject, "TL", 24, 42, 224, 66);
        var qr = new GameObject("QrImage", typeof(RectTransform), typeof(RawImage));
        qr.transform.SetParent(room.transform, false);
        Pos(qr, "TL", 256, 24, 100, 100);
        lobby.qrImage = qr.GetComponent<RawImage>();

        lobby.inviteField = InputField(room.transform, "InviteField", "TL", 24, 136, 332, 40, 12, true, TxSecondary);
        lobby.inviteField.readOnly = true;
        lobby.inviteField.richText = false;
        lobby.copyButton = Btn(room.transform, "CopyButton", "copyButton", "COPY LINK", 14, CyanPale, false, true, 0, "TL", 24, 188, 232, 40);
        lobby.shareButton = Btn(room.transform, "ShareButton", "qrButton", "SHARE", 14, TxSecondary, false, false, 0, "TL", 266, 188, 90, 40);
        lobby.copyFeedback = T(room.transform, "CopyFeedback", "", 12, Lime, false, false, 0, TextAlignmentOptions.MidlineLeft);
        Pos(lobby.copyFeedback.gameObject, "TL", 24, 236, 332, 16);

        // settings card
        var set = Pic(content.transform, "SettingsCard", Spr["panelLobby"], Color.white, "TL", 56, 388, 380, 230);
        var sl = T(set.transform, "Label", "MATCH SETTINGS", 12, TxMuted, false, false, 2, TextAlignmentOptions.MidlineLeft);
        Pos(sl.gameObject, "TL", 24, 20, 300, 14);
        SettingRow(set.transform, "Map", "Grid Core", 42);
        SettingRow(set.transform, "Win at", "20 eliminations", 64);
        SettingRow(set.transform, "Extras", "Power-ups \u00b7 Shrinking storm", 86);
        string[] chipNames = { "Free-for-all", "Teams", "King of the Hill", "Lag Roulette" };
        lobby.modeChips = new Button[4];
        for (int i = 0; i < 4; i++)
        {
            lobby.modeChips[i] = Btn(set.transform, "Mode" + i, i == 3 ? "modeChipLag" : "modeChip", chipNames[i], 13, TxSecondary, false, false, 0,
                                     "TL", 24 + (i % 2) * 174, 124 + (i / 2) * 44, 158, 36);
        }
        lobby.chipNormal = Spr["modeChip"]; lobby.chipSelected = Spr["modeChipSelected"]; lobby.chipLag = Spr["modeChipLag"];
        lobby.hostRowSprite = Spr["rowHost"];

        // players panel
        var pl = Pic(content.transform, "PlayersPanel", Spr["panelLobby"], Color.white, "TL", 464, 104, 760, 494);
        string[] heads = { "PLAYER", "IP", "PING", "STATUS" };
        float[] hx = { 74, 368, 532, 630 };
        float[] hw = { 280, 150, 84, 92 };
        for (int i = 0; i < 4; i++)
        {
            var h = T(pl.transform, "Col" + heads[i], heads[i], 11, TxMuted, false, false, 1, i >= 2 ? TextAlignmentOptions.MidlineRight : TextAlignmentOptions.MidlineLeft);
            Pos(h.gameObject, "TL", hx[i], 24, hw[i], 14);
        }
        var list = Obj("PlayerList", pl.transform);
        Pos(list, "TL", 24, 50, 712, 420);
        var vlg = list.AddComponent<VerticalLayoutGroup>();
        vlg.childControlWidth = true; vlg.childControlHeight = true;
        vlg.childForceExpandWidth = true; vlg.childForceExpandHeight = false;
        vlg.spacing = 10; vlg.childAlignment = TextAnchor.UpperLeft;
        lobby.listRoot = list.transform;
        lobby.rowPrefab = rowPrefab;
        lobby.countText = T(pl.transform, "Count", "0 / 8", 13, TxSecondary, true, false, 0, TextAlignmentOptions.MidlineRight);
        Pos(lobby.countText.gameObject, "TR", 24, 22, 240, 16);
        var empty = Pic(pl.transform, "EmptySlot", Spr["modeChip"], new Color(1, 1, 1, 0.6f), "TL", 24, 428, 712, 38);
        lobby.emptySlotRow = empty.gameObject;
        lobby.emptySlotText = T(empty.transform, "Text", "Waiting for players", 13, TxMuted, false, false, 0, TextAlignmentOptions.MidlineLeft);
        Pos(lobby.emptySlotText.gameObject, "S", 0, 0, 0, 0);
        SetStretch(lobby.emptySlotText.rectTransform, 14, 0, 14, 0);
        var note = T(pl.transform, "IpNote", "The server reads each IP when the WebSocket opens. On a LAN they show in full; online they are masked.", 11, TxMuted, false, false, 0, TextAlignmentOptions.MidlineLeft);
        Pos(note.gameObject, "TL", 24, 468, 712, 16);
        lobby.connText = T(content.transform, "ConnText", "", 13, TxSecondary, true, false, 0, TextAlignmentOptions.MidlineRight);
        Pos(lobby.connText.gameObject, "TR", 160, 48, 640, 20);

        // footer
        lobby.statusText = T(content.transform, "Status", "", 13, TxSecondary, true, false, 0, TextAlignmentOptions.MidlineLeft);
        lobby.statusText.textWrappingMode = TextWrappingModes.Normal;
        Pos(lobby.statusText.gameObject, "BL", 220, 44, 200, 44);
        lobby.hintText = T(content.transform, "Hint", "Match starts when everyone is ready", 14, TxSecondary, false, false, 0, TextAlignmentOptions.MidlineRight);
        Pos(lobby.hintText.gameObject, "BR", 520, 54, 330, 22);
        lobby.startButton = Btn(content.transform, "StartButton", "startButton", "START", 18, TxOnAccent, false, true, 3, "BR", 56, 40, 250, 54);
        GlowBehind((RectTransform)lobby.startButton.transform, "glowStart", C(Cyan + "@0.55"), 28, 0);
        lobby.readyButton = Btn(content.transform, "ReadyButton", "qrButton10", "READY", 16, TxSecondary, false, false, 0, "BR", 324, 40, 170, 54);
        lobby.quitLobbyButton = Btn(content.transform, "QuitButton", "buttonGhost10", "Leave room", 15, TxSecondary, false, false, 0, "BL", 56, 40, 150, 54);
        return content;
    }

    static void SettingRow(Transform parent, string label, string value, float y)
    {
        var l = T(parent, label + "Label", label, 14, TxSecondary, false, false, 0, TextAlignmentOptions.MidlineLeft);
        Pos(l.gameObject, "TL", 24, y, 140, 20);
        var v = T(parent, label + "Value", value, 14, TxPrimary, false, false, 0, TextAlignmentOptions.MidlineRight);
        Pos(v.gameObject, "TL", 160, y, 196, 20);
    }

    // =========================================================================================
    //  MATCH HUD
    // =========================================================================================
    static Button quitMatchBtn;

    // Panel that sizes itself around its children (padding, spacing), like the HTML flex boxes in the design.
    static Image AutoRow(Transform parent, string name, Sprite sp, int l, int r, int t, int b, float spacing, TextAnchor align)
    {
        var img = Pic(parent, name, sp, Color.white, "TL", 0, 0, 10, 10);
        var h = img.gameObject.AddComponent<HorizontalLayoutGroup>();
        h.padding = new RectOffset(l, r, t, b); h.spacing = spacing; h.childAlignment = align;
        h.childControlWidth = true; h.childControlHeight = true;
        h.childForceExpandWidth = false; h.childForceExpandHeight = false;
        var f = img.gameObject.AddComponent<ContentSizeFitter>();
        f.horizontalFit = ContentSizeFitter.FitMode.PreferredSize; f.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        return img;
    }

    static void Fixed(GameObject go, float w, float h)
    {
        var le = go.AddComponent<LayoutElement>();
        le.preferredWidth = w; le.preferredHeight = h; le.minWidth = w; le.minHeight = h;
    }

    static KillRow MakeKillRow(Transform parent, int i)
    {
        var row = AutoRow(parent, "KillRow" + i, Spr["killFeedRow"], 10, 10, 6, 6, 8, TextAnchor.MiddleCenter);
        var cg = row.gameObject.AddComponent<CanvasGroup>(); cg.blocksRaycasts = false;
        var killer = T(row.transform, "Killer", "", 13, TxPrimary, false, true, 0, TextAlignmentOptions.MidlineLeft);
        var icon = Pic(row.transform, "Icon", Spr["icon-kill-crosshair"], C(TxSecondary), "TL", 0, 0, 14, 14);
        Fixed(icon.gameObject, 14, 14);
        var victim = T(row.transform, "Victim", "", 13, TxPrimary, false, true, 0, TextAlignmentOptions.MidlineLeft);
        row.gameObject.SetActive(false);
        return new KillRow { root = row.gameObject, bg = row, killer = killer, victim = victim, icon = icon };
    }

    static GameObject BuildMatch(Transform cv, MatchView match)
    {
        var holder = Stretch("MatchPanel", cv);              // always active: carries Hud + NetworkPanel
        var hud = holder.AddComponent<HudController>();
        var netPanel = holder.AddComponent<NetworkPanel>();
        var content = Stretch("Content", holder.transform);
        hud.match = match; netPanel.match = match;
        Transform ct = content.transform;

        // storm vignette (red inset glow, full frame, ignores clicks). HudController drives its alpha.
        var edge = Pic(ct, "StormEdge", Spr["stormVignette"], C(Red + "@0"), "S", 0, 0, 0, 0);
        hud.stormEdge = edge;

        // room panel, top-left: ROOM  K7QX | 6 / 8 players
        var room = AutoRow(ct, "RoomPanel", Spr["panelHud"], 14, 14, 10, 10, 10, TextAnchor.MiddleLeft);
        Pos(room.gameObject, "TL", 24, 20, 10, 10);
        T(room.transform, "RoomLabel", "ROOM", 13, TxMuted, true, false, 0, TextAlignmentOptions.MidlineLeft);
        hud.roomCodeText = T(room.transform, "RoomCode", "----", 15, TxPrimary, true, true, 2, TextAlignmentOptions.MidlineLeft);
        var div = Pic(room.transform, "Divider", Spr["dot"], C(Edge + "@0.25"), "TL", 0, 0, 1, 16);
        Fixed(div.gameObject, 1, 16);
        hud.playersText = T(room.transform, "Players", "1 / 8 players", 13, TxSecondary, false, false, 0, TextAlignmentOptions.MidlineLeft);

        // audio buttons (under the room panel) + quit
        AudioButton(ct, "HudMusicToggle", AudioToggleButton.Kind.Music, "TL", 24, 74);
        AudioButton(ct, "HudSfxToggle", AudioToggleButton.Kind.Sfx, "TL", 72, 74);
        quitMatchBtn = Btn(ct, "QuitMatchButton", "buttonGhost10", "QUIT", 12, TxSecondary, false, false, 0, "TL", 120, 74, 64, 40);

        // timer + mode line, top centre
        hud.timerText = T(ct, "Timer", "05:00", 34, TxPrimary, true, true, 0, TextAlignmentOptions.Center, "timer");
        Pos(hud.timerText.gameObject, "TC", 0, 16, 200, 42);
        hud.modeText = T(ct, "ModeLine", "", 12, TxMuted, false, false, 2, TextAlignmentOptions.Center);
        Pos(hud.modeText.gameObject, "TC", 0, 62, 560, 18);

        // streak banner (+ sub line) and countdown
        hud.bannerText = T(ct, "Banner", "", 28, Yellow, false, true, 6, TextAlignmentOptions.Center, "streakTitle");
        Pos(hud.bannerText.gameObject, "TC", 0, 92, 400, 36);
        hud.bannerSubText = T(ct, "BannerSub", "", 12, YellowText, true, false, 0, TextAlignmentOptions.Center);
        Pos(hud.bannerSubText.gameObject, "TC", 0, 130, 400, 18);
        hud.countdownText = T(ct, "Countdown", "3", 120, TxPrimary, true, true, 0, TextAlignmentOptions.Center, "timer");
        Pos(hud.countdownText.gameObject, "C", 0, 0, 400, 160);

        // kill feed, top-right: one rounded row per kill, newest at the bottom, the oldest dimmer
        var feed = Obj("KillFeed", ct);
        Pos(feed, "TR", 24, 20, 280, 124);
        var fv = feed.AddComponent<VerticalLayoutGroup>();
        fv.spacing = 6; fv.childAlignment = TextAnchor.UpperRight;
        fv.childControlWidth = false; fv.childControlHeight = false; fv.childForceExpandWidth = false; fv.childForceExpandHeight = false;
        hud.killRows = new KillRow[4];
        for (int i = 0; i < 4; i++) hud.killRows[i] = MakeKillRow(feed.transform, i);
        hud.feedSprite = Spr["killFeedRow"]; hud.feedOldestSprite = Spr["killFeedRowOldest"];

        // leaderboard, top-right under the feed: rank + name (player colour) and score
        var lb = Pic(ct, "Leaderboard", Spr["panelHud"], Color.white, "TR", 24, 150, 200, 172);
        hud.leaderPanel = lb.gameObject;
        var lt = T(lb.transform, "Title", "LEADERBOARD", 11, TxMuted, false, false, 2, TextAlignmentOptions.MidlineLeft);
        Pos(lt.gameObject, "TL", 14, 12, 172, 14);
        hud.leaderRows = new LeaderRow[5];
        for (int i = 0; i < 5; i++)
        {
            var rr = Obj("Row" + i, lb.transform);
            Pos(rr, "TL", 14, 34 + i * 26, 172, 20);
            var nm = T(rr.transform, "Name", "", 14, TxPrimary, false, false, 0, TextAlignmentOptions.MidlineLeft);
            Pos(nm.gameObject, "S", 0, 0, 0, 0);
            var sc = T(rr.transform, "Score", "", 14, TxPrimary, true, false, 0, TextAlignmentOptions.MidlineRight);
            Pos(sc.gameObject, "S", 0, 0, 0, 0);
            hud.leaderRows[i] = new LeaderRow { root = rr, name = nm, score = sc };
            rr.SetActive(false);
        }

        // small connection readout (ping / jitter / loss / tick), bottom-right; hidden while the full panel is open
        var netHud = holder.AddComponent<NetHud>();
        netHud.label = T(ct, "NetHud", "", 11, TxSecondary, true, false, 0, TextAlignmentOptions.BottomRight);
        netHud.label.richText = false;
        netHud.label.raycastTarget = false;
        netHud.panel = netPanel;
        Pos(netHud.label.gameObject, "BR", 16, 10, 360, 16);

        // player status, bottom-left: HULL 72 / 100, bar, PULSE 18 / 24   DASH READY
        var ps = Pic(ct, "PlayerStatus", Spr["panelHud"], Color.white, "BL", 24, 20, 300, 90);
        var hl = T(ps.transform, "HullLabel", "HULL", 13, TxMuted, false, false, 0, TextAlignmentOptions.MidlineLeft);
        Pos(hl.gameObject, "TL", 16, 14, 120, 16);
        hud.healthText = T(ps.transform, "HullText", "100 / 100", 13, TxPrimary, true, false, 0, TextAlignmentOptions.MidlineRight);
        Pos(hud.healthText.gameObject, "TL", 164, 14, 120, 16);
        hud.healthBar = FillSlider(ps.transform, "HealthBar", "healthTrack", "healthFill", C(Cyan), "TL", 16, 40, 268, 8, true);
        var stat = Obj("StatRow", ps.transform);
        Pos(stat, "TL", 16, 58, 268, 18);
        var sh = stat.AddComponent<HorizontalLayoutGroup>();
        sh.spacing = 6; sh.childAlignment = TextAnchor.MiddleLeft;
        sh.childControlWidth = true; sh.childControlHeight = true; sh.childForceExpandWidth = false; sh.childForceExpandHeight = false;
        T(stat.transform, "PulseLabel", "PULSE", 13, TxMuted, false, false, 0, TextAlignmentOptions.MidlineLeft);
        hud.ammoText = T(stat.transform, "PulseText", "24 / 24", 13, TxPrimary, true, false, 0, TextAlignmentOptions.MidlineLeft);
        var gap = Obj("Gap", stat.transform); Fixed(gap, 10, 1);
        T(stat.transform, "DashLabel", "DASH", 13, TxMuted, false, false, 0, TextAlignmentOptions.MidlineLeft);
        hud.dashText = T(stat.transform, "DashText", "READY", 13, Lime, true, false, 0, TextAlignmentOptions.MidlineLeft);

        // chips, bottom centre: active power-up and the storm countdown
        var chips = Obj("Chips", ct);
        Pos(chips, "BC", 0, 20, 560, 40);
        var cv2 = chips.AddComponent<HorizontalLayoutGroup>();
        cv2.spacing = 12; cv2.childAlignment = TextAnchor.LowerCenter;
        cv2.childControlWidth = false; cv2.childControlHeight = false; cv2.childForceExpandWidth = false; cv2.childForceExpandHeight = false;
        var pc = AutoRow(chips.transform, "PowerChip", Spr["chipShield"], 12, 12, 8, 8, 8, TextAnchor.MiddleCenter);
        var pic = Pic(pc.transform, "Icon", Spr["pickup-shield"], C(CyanPale), "TL", 0, 0, 16, 16);
        Fixed(pic.gameObject, 16, 16);
        hud.powerChipText = T(pc.transform, "Text", "SHIELD", 12, CyanPale, true, false, 0, TextAlignmentOptions.MidlineLeft);
        hud.powerChip = pc.gameObject; pc.gameObject.SetActive(false);
        var sc2 = AutoRow(chips.transform, "StormChip", Spr["chipStorm"], 12, 12, 8, 8, 8, TextAnchor.MiddleCenter);
        hud.stormChipText = T(sc2.transform, "Text", "STORM", 12, TxError, true, false, 0, TextAlignmentOptions.MidlineLeft);
        hud.stormChip = sc2.gameObject; sc2.gameObject.SetActive(false);

        // network panel (F3)
        var np = Pic(ct, "NetworkPanelUI", Spr["panelNetwork"], Color.white, "BR", 24, 20, 330, 218);
        netPanel.panel = np.gameObject;
        var nt = T(np.transform, "Title", "NETWORK", 11, Cyan, true, false, 2, TextAlignmentOptions.MidlineLeft);
        Pos(nt.gameObject, "TL", 16, 14, 160, 14);
        netPanel.sideText = T(np.transform, "Side", "ws . F3", 11, TxMuted, true, false, 0, TextAlignmentOptions.MidlineRight);
        Pos(netPanel.sideText.gameObject, "TR", 16, 14, 120, 14);
        netPanel.serverText = T(np.transform, "Server", "", 11, TxMuted, true, false, 0, TextAlignmentOptions.MidlineLeft);
        Pos(netPanel.serverText.gameObject, "TL", 16, 34, 298, 14);
        netPanel.youText = T(np.transform, "You", "", 11, TxMuted, true, false, 0, TextAlignmentOptions.MidlineLeft);
        Pos(netPanel.youText.gameObject, "TL", 16, 50, 298, 14);
        string[] sl = { "PING", "JITTER", "TICK", "DOWN" };
        var sv = new TMP_Text[4];
        for (int i = 0; i < 4; i++)
        {
            float x = 16 + i * 76.5f;
            var l = T(np.transform, sl[i] + "Label", sl[i], 10, TxMuted, true, false, 0, TextAlignmentOptions.MidlineLeft);
            Pos(l.gameObject, "TL", x, 74, 70, 12);
            sv[i] = T(np.transform, sl[i] + "Value", "--", 16, TxPrimary, true, false, 0, TextAlignmentOptions.MidlineLeft);
            Pos(sv[i].gameObject, "TL", x, 88, 74, 22);
        }
        netPanel.pingValue = sv[0]; netPanel.jitterValue = sv[1]; netPanel.tickValue = sv[2]; netPanel.downValue = sv[3];
        netPanel.extraText = T(np.transform, "Extra", "", 10, TxMuted, true, false, 0, TextAlignmentOptions.MidlineLeft);
        Pos(netPanel.extraText.gameObject, "TL", 16, 114, 298, 14);
        var raw = new GameObject("PingGraph", typeof(RectTransform), typeof(RawImage));
        raw.transform.SetParent(np.transform, false);
        Pos(raw, "TL", 16, 132, 298, 34);
        netPanel.graph = raw.GetComponent<RawImage>();
        netPanel.predictionButton = Btn(np.transform, "PredictionButton", "netBtnOn", "Prediction ON", 11, CyanPale, true, false, 0, "TL", 16, 176, 104, 26);
        netPanel.predictionLabel = netPanel.predictionButton.GetComponentInChildren<TMP_Text>();
        netPanel.predictionImage = netPanel.predictionButton.GetComponent<Image>();
        netPanel.spriteOn = Spr["netBtnOn"]; netPanel.spriteOff = Spr["netBtnOff"];
        netPanel.interpButton = Btn(np.transform, "InterpButton", "netBtnOn", "Interp 100ms", 11, CyanPale, true, false, 0, "TL", 125, 176, 92, 26);
        netPanel.interpLabel = netPanel.interpButton.GetComponentInChildren<TMP_Text>();
        netPanel.lagButton = Btn(np.transform, "LagButton", "netBtnLag", "Lag sim +0ms", 11, OrangeText, true, false, 0, "TL", 222, 176, 92, 26);
        netPanel.lagLabel = netPanel.lagButton.GetComponentInChildren<TMP_Text>();
        np.gameObject.SetActive(false);
        return content;
    }

    static Toggle NetToggle(Transform parent, string name, string label, string anc, float x, float y, float w, float h, bool on)
    {
        var go = Obj(name, parent);
        Pos(go, anc, x, y, w, h);
        var bg = go.AddComponent<Image>();
        bg.sprite = Spr["netBtnOff"]; bg.type = Image.Type.Sliced;
        var chk = Pic(go.transform, "Checkmark", Spr["netBtnOn"], Color.white, "S", 0, 0, 0, 0);
        var tg = go.AddComponent<Toggle>();
        tg.targetGraphic = bg; tg.graphic = chk; tg.transition = Selectable.Transition.None;
        tg.isOn = on;
        var t = T(go.transform, "Label", label, 11, CyanPale, true, false, 0, TextAlignmentOptions.Center);
        Pos(t.gameObject, "S", 0, 0, 0, 0);
        return tg;
    }

    static Slider NetSlider(Transform parent, string name, float y, out TMP_Text label)
    {
        label = T(parent, name + "Label", name, 11, TxMuted, true, false, 0, TextAlignmentOptions.MidlineLeft);
        Pos(label.gameObject, "TL", 16, y, 130, 14);
        var s = FillSlider(parent, name + "Slider", "miniTrack", "healthFill", C(Cyan), "TL", 150, y + 3, 164, 8, false);
        s.interactable = true;
        s.transition = Selectable.Transition.None;
        // knob
        var area = Obj("Handle Slide Area", s.transform);
        SetStretch((RectTransform)area.transform, 6, 0, 6, 0);
        var knob = Pic(area.transform, "Handle", Spr["knob"], C(CyanPale), "C", 0, 0, 12, 12);
        knob.raycastTarget = true;
        s.handleRect = knob.rectTransform;
        s.targetGraphic = knob;
        return s;
    }

    // =========================================================================================
    //  JOIN POPUP
    // =========================================================================================
    static JoinPopup BuildJoinPopup(Transform cv)
    {
        var holder = Stretch("JoinPopup", cv);               // always active: carries the script
        var popup = holder.AddComponent<JoinPopup>();
        var root = Stretch("Root", holder.transform);        // dim layer; the script hides this
        var dim = Pic(root.transform, "Dim", null, C("#04050c@0.78"), "S", 0, 0, 0, 0);
        dim.raycastTarget = true;
        popup.root = root;

        // ---- step 1 (640 x 380)
        var s1 = StepCard(root.transform, "Step1", 640, 380);
        popup.step1 = s1;
        var eb = T(s1.transform, "Eyebrow", "WELCOME, PILOT", 12, Cyan, true, false, 2, TextAlignmentOptions.MidlineLeft);
        Pos(eb.gameObject, "TL", 32, 32, 576, 14);
        var tt = T(s1.transform, "Title", "Choose your callsign", 30, TxPrimary, false, true, 0, TextAlignmentOptions.MidlineLeft, "popupTitle");
        Pos(tt.gameObject, "TL", 32, 54, 576, 38);
        var body = T(s1.transform, "Body", "Top-down neon arena shooter for 2 to 8 players. First to 20 eliminations wins. Other pilots will see the name you pick.", 15, TxSecondary, false, false, 0, TextAlignmentOptions.TopLeft);
        body.textWrappingMode = TextWrappingModes.Normal;
        Pos(body.gameObject, "TL", 32, 100, 576, 44);
        var nl = T(s1.transform, "NameLabel", "YOUR NAME", 12, TxMuted, false, false, 2, TextAlignmentOptions.MidlineLeft);
        Pos(nl.gameObject, "TL", 32, 166, 300, 14);
        popup.counterText = T(s1.transform, "Counter", "0/16", 12, TxMuted, true, false, 0, TextAlignmentOptions.MidlineRight);
        Pos(popup.counterText.gameObject, "TL", 388, 166, 100, 14);
        popup.nameField = InputField(s1.transform, "NameField", "TL", 32, 188, 456, 52, 20, false, Cyan);
        popup.nameField.characterLimit = 16;
        popup.nameField.richText = false;
        popup.randomButton = Btn(s1.transform, "RandomButton", "buttonGhost10", "Random", 14, TxSecondary, false, false, 0, "TL", 498, 188, 110, 52);
        popup.nameHint = T(s1.transform, "NameHint", "3 to 16 characters", 13, TxMuted, false, false, 0, TextAlignmentOptions.MidlineLeft);
        Pos(popup.nameHint.gameObject, "TL", 32, 248, 576, 16);
        popup.nextButton = Btn(s1.transform, "NextButton", "startButton", "Next", 16, TxOnAccent, false, true, 0, "BR", 32, 32, 140, 48);
        GlowBehind((RectTransform)popup.nextButton.transform, "glowPopupPrimary", C(Cyan + "@0.45"), 24, 0);
        Dots(s1.transform, 0);

        // ---- step 2 (640 x 540)
        var s2 = StepCard(root.transform, "Step2", 640, 540);
        popup.step2 = s2;
        var e2 = T(s2.transform, "Eyebrow", "HOW TO PLAY", 12, Cyan, true, false, 2, TextAlignmentOptions.MidlineLeft);
        Pos(e2.gameObject, "TL", 32, 32, 576, 14);
        var t2 = T(s2.transform, "Title", "Controls and goal", 30, TxPrimary, false, true, 0, TextAlignmentOptions.MidlineLeft, "popupTitle");
        Pos(t2.gameObject, "TL", 32, 54, 576, 38);
        string[][] keys =
        {
            new[] { "W|A|S|D", "Move", "or arrow keys" },
            new[] { "MOUSE", "Aim", "your ship follows it" },
            new[] { "CLICK|SPACE", "Fire", "hold for rapid fire" },
            new[] { "SHIFT", "Dash", "3 s cooldown" },
            new[] { "TAB", "Scoreboard", "hold for names and ping" },
            new[] { "F3", "Network panel", "ping, jitter, lag sim" },
        };
        for (int i = 0; i < keys.Length; i++)
            KeyCard(s2.transform, i, keys[i][0], keys[i][1], keys[i][2]);
        var goal = Pic(s2.transform, "GoalBox", Spr["goalBox"], Color.white, "TL", 32, 336, 576, 94);
        var gt = T(goal.transform, "Title", "GOAL", 12, Cyan, false, false, 2, TextAlignmentOptions.MidlineLeft);
        Pos(gt.gameObject, "TL", 18, 16, 300, 14);
        var gl = T(goal.transform, "Lines", "First to 20 eliminations wins the match.\nGrab power-ups and stay inside the shrinking storm.", 14, TxPrimary, false, false, 0, TextAlignmentOptions.TopLeft);
        gl.textWrappingMode = TextWrappingModes.Normal;
        Pos(gl.gameObject, "TL", 18, 38, 540, 44);
        popup.errorText = T(s2.transform, "Error", "", 13, TxError, false, false, 0, TextAlignmentOptions.MidlineLeft);
        Pos(popup.errorText.gameObject, "TL", 32, 438, 576, 18);
        popup.backButton = Btn(s2.transform, "BackButton", "buttonGhost10", "Back", 15, TxSecondary, false, false, 0, "BL", 32, 32, 110, 48);
        popup.joinButton = Btn(s2.transform, "JoinButton", "startButton", "Join room", 16, TxOnAccent, false, true, 0, "BR", 32, 32, 260, 48);
        GlowBehind((RectTransform)popup.joinButton.transform, "glowPopupPrimary", C(Cyan + "@0.45"), 24, 0);
        popup.joinButtonLabel = popup.joinButton.GetComponentInChildren<TMP_Text>();
        Dots(s2.transform, 1);
        s2.SetActive(false);
        return popup;
    }

    static GameObject StepCard(Transform parent, string name, float w, float h)
    {
        var step = Obj(name, parent);
        Pos(step, "C", 0, 0, w, h);
        // glows first (drawn behind), then the card background
        var g2 = Pic(step.transform, "GlowDrop", Spr["glowPopup"], C("#000000@0.6"), "S", 0, 0, 0, 0);
        float pad = GlowPad(60);
        SetStretch(g2.rectTransform, -pad, -pad - 30, -pad, -pad + 30);
        var g1 = Pic(step.transform, "Glow", Spr["glowPopup"], C(Cyan + "@0.18"), "S", 0, 0, 0, 0);
        SetStretch(g1.rectTransform, -pad, -pad, -pad, -pad);
        Pic(step.transform, "Card", Spr["popup"], Color.white, "S", 0, 0, 0, 0).raycastTarget = true;
        return step;
    }

    static void Dots(Transform parent, int active)
    {
        for (int i = 0; i < 2; i++)
        {
            var d = Pic(parent, "Dot" + i, Spr["dot"], C(i == active ? Cyan : Edge + "@0.3"), "BL", 32 + i * 30, 32 + 21, 24, 6);
        }
    }

    static void KeyCard(Transform parent, int index, string caps, string title, string sub)
    {
        int col = index % 2, row = index / 2;
        float x = 32 + col * (282 + 12), y = 104 + row * (64 + 12);
        var card = Pic(parent, "Key" + index, Spr["keyCard"], Color.white, "TL", x, y, 282, 64);
        float cx = 14;
        foreach (string cap in caps.Split('|'))
        {
            float w = Mathf.Max(28f, 8f * cap.Length + 16f);
            var k = Pic(card.transform, "Cap " + cap, Spr["keycap"], Color.white, "TL", cx, 18, w, 28);
            var kt = T(k.transform, "Label", cap, 12, TxPrimary, true, false, 0, TextAlignmentOptions.Center);
            Pos(kt.gameObject, "S", 0, 0, 0, 0);
            SetStretch(kt.rectTransform, 0, 2, 0, 0);
            cx += w + 4;
        }
        float tx = cx + 10, tw = 282 - tx - 12;
        var tt = T(card.transform, "Title", title, 14, TxPrimary, false, true, 0, TextAlignmentOptions.TopLeft);
        Pos(tt.gameObject, "TL", tx, 10, tw, 18);
        var st = T(card.transform, "Sub", sub, 12, TxMuted, false, false, 0, TextAlignmentOptions.TopLeft);
        st.textWrappingMode = TextWrappingModes.Normal;
        Pos(st.gameObject, "TL", tx, 28, tw, 30);
    }

    // =========================================================================================
    //  PREFABS
    // =========================================================================================
    static GameObject SpritePrefab(string name, string sprite, Color color, int order)
    {
        var go = new GameObject(name, typeof(SpriteRenderer));
        var sr = go.GetComponent<SpriteRenderer>();
        sr.sprite = Spr[sprite]; sr.color = color; sr.sortingOrder = order;
        var prefab = PrefabUtility.SaveAsPrefabAsset(go, PrefabDir + "/" + name + ".prefab");
        UnityEngine.Object.DestroyImmediate(go);
        return prefab;
    }

    static GameObject MakeRowPrefab()
    {
        var go = new GameObject("Row Prefab", typeof(RectTransform), typeof(Image), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
        var img = go.GetComponent<Image>();
        img.sprite = Spr["rowDefault"]; img.type = Image.Type.Sliced; img.raycastTarget = false;
        var h = go.GetComponent<HorizontalLayoutGroup>();
        h.padding = new RectOffset(14, 14, 9, 9);
        h.spacing = 14;
        h.childAlignment = TextAnchor.MiddleLeft;
        h.childControlWidth = true; h.childControlHeight = true;
        h.childForceExpandWidth = false; h.childForceExpandHeight = false;
        go.GetComponent<LayoutElement>().preferredHeight = 40;

        var icon = new GameObject("ShipIcon", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
        icon.transform.SetParent(go.transform, false);
        var ii = icon.GetComponent<Image>(); ii.sprite = Spr["ship-hollow"]; ii.color = C(Cyan); ii.raycastTarget = false;
        var il = icon.GetComponent<LayoutElement>(); il.preferredWidth = 22; il.preferredHeight = 22; il.minWidth = 22; il.minHeight = 22;

        // exact order: name, IP, ping, ready
        string[] names = { "Name", "IP", "Ping", "Ready" };
        for (int i = 0; i < 4; i++)
        {
            var t = new GameObject(names[i], typeof(RectTransform)).AddComponent<TextMeshProUGUI>();
            t.transform.SetParent(go.transform, false);
            bool mono = i == 1 || i == 2;
            ApplyFont(t, mono);
            t.text = names[i];
            t.richText = false;                          // names are plain text, never markup
            t.raycastTarget = false;
            t.textWrappingMode = TextWrappingModes.NoWrap;
            t.overflowMode = TextOverflowModes.Ellipsis;
            var le = t.gameObject.AddComponent<LayoutElement>();
            switch (i)
            {
                case 0: t.fontSize = 16; t.fontStyle = FontStyles.Bold; t.color = C(Cyan); t.alignment = TextAlignmentOptions.MidlineLeft; le.flexibleWidth = 1; le.minWidth = 60; break;
                case 1: t.fontSize = 12; t.color = C(TxSecondary); t.alignment = TextAlignmentOptions.MidlineLeft; le.preferredWidth = 150; le.minWidth = 150; break;
                case 2: t.fontSize = 13; t.color = C(Lime); t.alignment = TextAlignmentOptions.MidlineRight; le.preferredWidth = 84; le.minWidth = 84; break;
                default: t.fontSize = 13; t.fontStyle = FontStyles.Bold; t.color = C(Lime); t.alignment = TextAlignmentOptions.MidlineRight; le.preferredWidth = 92; le.minWidth = 92; break;
            }
        }
        var prefab = PrefabUtility.SaveAsPrefabAsset(go, PrefabDir + "/Row Prefab.prefab");
        UnityEngine.Object.DestroyImmediate(go);
        return prefab;
    }

    // =========================================================================================
    //  UI HELPERS
    // =========================================================================================
    static void InitResources()
    {
        uiRes = new DefaultControls.Resources
        {
            standard = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/UISprite.psd"),
            background = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/Background.psd"),
            inputField = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/InputFieldBackground.psd"),
            knob = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/Knob.psd"),
            checkmark = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/Checkmark.psd"),
            dropdown = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/DropdownArrow.psd"),
            mask = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/UIMask.psd"),
        };
        tmpRes = new TMP_DefaultControls.Resources
        {
            standard = uiRes.standard, background = uiRes.background, inputField = uiRes.inputField,
            knob = uiRes.knob, checkmark = uiRes.checkmark, dropdown = uiRes.dropdown, mask = uiRes.mask,
        };
        uiFont = FindFont("SpaceGrotesk");
        monoFont = FindFont("JetBrainsMono");
    }

    // Looks for a TMP_FontAsset whose name contains `key` (spaces and case ignored). null = TMP default font.
    static TMP_FontAsset FindFont(string key)
    {
        try
        {
            foreach (string guid in AssetDatabase.FindAssets("t:TMP_FontAsset"))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                string n = Path.GetFileNameWithoutExtension(path).Replace(" ", "").Replace("-", "");
                if (n.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0)
                    return AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(path);
            }
        }
        catch (Exception e) { Debug.LogWarning("Font lookup failed, using TMP default: " + e.Message); }
        return null;
    }

    static void ApplyFont(TMP_Text t, bool mono)
    {
        var f = mono ? monoFont : uiFont;
        if (f != null) t.font = f;
    }

    static GameObject Obj(string name, Transform parent)
    {
        var g = new GameObject(name, typeof(RectTransform));
        g.transform.SetParent(parent, false);
        return g;
    }

    static GameObject Stretch(string name, Transform parent)
    {
        var g = Obj(name, parent);
        SetStretch((RectTransform)g.transform, 0, 0, 0, 0);
        return g;
    }

    static void SetStretch(RectTransform rt, float l, float b, float r, float t)
    {
        rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.offsetMin = new Vector2(l, b); rt.offsetMax = new Vector2(-r, -t);
    }

    // anchor: TL TC TR BL BC BR C (centered) or S (stretch, ignores x..h).
    // x/y are distances from the named edge (design px). For "C": y is down from the centre, x is right of it.
    static void Pos(GameObject go, string a, float x, float y, float w, float h)
    {
        var rt = (RectTransform)go.transform;
        if (a == "S") { SetStretch(rt, 0, 0, 0, 0); return; }
        if (a == "C") a = "MC";
        float ax = a[1] == 'L' ? 0f : a[1] == 'R' ? 1f : 0.5f;
        float ay = a[0] == 'T' ? 1f : a[0] == 'B' ? 0f : 0.5f;
        rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(ax, ay);
        float px = ax == 1f ? -x : x;
        float py = ay == 0f ? y : -y;
        rt.anchoredPosition = new Vector2(px, py);
        rt.sizeDelta = new Vector2(w, h);
    }

    static Image Pic(Transform parent, string name, Sprite sp, Color col, string anc, float x, float y, float w, float h)
    {
        var g = Obj(name, parent);
        var im = g.AddComponent<Image>();
        im.sprite = sp; im.color = col; im.raycastTarget = false;
        im.type = sp != null && sp.border != Vector4.zero ? Image.Type.Sliced : Image.Type.Simple;
        Pos(g, anc, x, y, w, h);
        return im;
    }

    static float GlowPad(float blur) { return Mathf.Ceil(1.5f * blur); }

    // Inserts a soft glow sprite right behind `el` (same anchors), grown by the glow padding. dy = drop offset (down).
    static void GlowBehind(RectTransform el, string glowSprite, Color col, float blur, float dy)
    {
        float pad = GlowPad(blur);
        var g = Obj(el.name + "Glow", el.parent);
        var rt = (RectTransform)g.transform;
        rt.anchorMin = el.anchorMin; rt.anchorMax = el.anchorMax; rt.pivot = el.pivot;
        rt.sizeDelta = el.sizeDelta + new Vector2(2 * pad, 2 * pad);
        rt.anchoredPosition = el.anchoredPosition + new Vector2(pad * (2 * el.pivot.x - 1), pad * (2 * el.pivot.y - 1) - dy);
        var im = g.AddComponent<Image>();
        im.sprite = Spr[glowSprite]; im.color = col; im.raycastTarget = false;
        im.type = Spr[glowSprite].border != Vector4.zero ? Image.Type.Sliced : Image.Type.Simple;
        g.transform.SetSiblingIndex(el.GetSiblingIndex());
    }

    static TMP_Text T(Transform parent, string name, string text, float size, string color, bool mono, bool bold, float ls,
                      TextAlignmentOptions align, string glow = null)
    {
        var go = Obj(name, parent);
        var t = go.AddComponent<TextMeshProUGUI>();
        ApplyFont(t, mono);
        t.text = text; t.fontSize = size; t.color = C(color); t.alignment = align;
        t.fontStyle = bold ? FontStyles.Bold : FontStyles.Normal;
        t.characterSpacing = ls > 0 ? ls / size * 100f : 0f;
        t.richText = false;
        t.raycastTarget = false;
        t.textWrappingMode = TextWrappingModes.NoWrap;
        t.overflowMode = TextOverflowModes.Overflow;
        if (glow != null) ApplyGlow(t, glow);
        return t;
    }

    // Optional text glow through a duplicated TMP material preset (distance-field shader only). Never throws.
    static void ApplyGlow(TMP_Text t, string key)
    {
        try
        {
            string col; float power;
            switch (key)
            {
                case "timer": col = Cyan + "@0.6"; power = 0.6f; break;
                case "lobbyTitle": col = Cyan + "@0.55"; power = 0.7f; break;
                case "roomCode": col = Cyan + "@0.6"; power = 0.75f; break;
                case "popupTitle": col = Cyan + "@0.4"; power = 0.6f; break;
                case "streakTitle": col = Yellow + "@0.7"; power = 0.7f; break;
                case "bounty": col = Yellow + "@0.7"; power = 0.5f; break;
                default: return;
            }
            var f = t.font;
            if (f == null || f.material == null) return;
            string id = f.name + "_" + key + "_Glow";
            Material m;
            if (!GlowMats.TryGetValue(id, out m))
            {
                EnsureDir(MatDir);
                string path = MatDir + "/" + id + ".mat";
                m = new Material(f.material); m.name = id;
                m.EnableKeyword("GLOW_ON");
                if (m.HasProperty("_GlowColor")) m.SetColor("_GlowColor", C(col));
                if (m.HasProperty("_GlowPower")) m.SetFloat("_GlowPower", power);
                if (m.HasProperty("_GlowOuter")) m.SetFloat("_GlowOuter", 0.6f);
                if (m.HasProperty("_GlowOffset")) m.SetFloat("_GlowOffset", 0f);
                AssetDatabase.CreateAsset(m, path);
                GlowMats[id] = m;
            }
            t.fontSharedMaterial = m;
        }
        catch (Exception e) { Debug.LogWarning("Text glow skipped: " + e.Message); }
    }

    // Button with a baked-colour sliced sprite + a centred label.
    static Button Btn(Transform parent, string name, string sprite, string label, float size, string txtColor, bool mono, bool bold, float ls,
                      string anc, float x, float y, float w, float h)
    {
        var g = Obj(name, parent);
        Pos(g, anc, x, y, w, h);
        var im = g.AddComponent<Image>();
        im.sprite = Spr[sprite]; im.type = Image.Type.Sliced;
        var b = g.AddComponent<Button>();
        b.targetGraphic = im;
        var cb = b.colors;
        cb.normalColor = Color.white; cb.highlightedColor = new Color(0.9f, 0.95f, 1f, 1f);
        cb.pressedColor = new Color(0.75f, 0.8f, 0.9f, 1f); cb.selectedColor = Color.white;
        cb.disabledColor = new Color(1, 1, 1, 0.4f); cb.colorMultiplier = 1f; cb.fadeDuration = 0.08f;
        b.colors = cb;
        var t = T(g.transform, "Label", label, size, txtColor, mono, bold, ls, TextAlignmentOptions.Center);
        Pos(t.gameObject, "S", 0, 0, 0, 0);
        return b;
    }

    // 40x40 audio toggle: icon + mute slash. Visual on/off colours are static (AudioToggleButton only toggles the slash).
    static void AudioButton(Transform parent, string name, AudioToggleButton.Kind kind, string anc, float x, float y)
    {
        var g = Obj(name, parent);
        Pos(g, anc, x, y, 40, 40);
        var im = g.AddComponent<Image>();
        im.sprite = Spr["audioButtonOn"]; im.type = Image.Type.Sliced;
        var b = g.AddComponent<Button>();
        b.targetGraphic = im;
        var tb = g.AddComponent<AudioToggleButton>();
        tb.kind = kind;
        Pic(g.transform, "Icon", Spr[kind == AudioToggleButton.Kind.Music ? "icon-music" : "icon-sfx"], C(Cyan), "C", 0, 0, 20, 20);
        var slash = Pic(g.transform, "MuteSlash", Spr["icon-mute-slash"], C(TxMuted), "C", 0, 0, 24, 24);
        slash.gameObject.SetActive(false);
        tb.offSlash = slash.gameObject;
    }

    static TMP_InputField InputField(Transform parent, string name, string anc, float x, float y, float w, float h,
                                     float size, bool mono, string color)
    {
        var go = TMP_DefaultControls.CreateInputField(tmpRes);
        go.name = name;
        go.transform.SetParent(parent, false);
        Pos(go, anc, x, y, w, h);
        var im = go.GetComponent<Image>();
        im.sprite = Spr["input"]; im.type = Image.Type.Sliced; im.color = Color.white;
        var f = go.GetComponent<TMP_InputField>();
        var area = go.transform.Find("Text Area");
        if (area != null) SetStretch((RectTransform)area, 16, 4, 16, 4);
        foreach (var t in go.GetComponentsInChildren<TMP_Text>(true))
        {
            ApplyFont(t, mono);
            t.fontSize = size;
            t.richText = false;
            bool ph = t.name == "Placeholder";
            t.color = C(ph ? TxMuted : color);
            t.fontStyle = !mono && !ph && color == Cyan ? FontStyles.Bold : FontStyles.Normal;
            if (ph) t.text = "";
        }
        return f;
    }

    static TMP_Dropdown Dropdown(Transform parent, string name, string anc, float x, float y, float w, float h)
    {
        var go = TMP_DefaultControls.CreateDropdown(tmpRes);
        go.name = name;
        go.transform.SetParent(parent, false);
        Pos(go, anc, x, y, w, h);
        var im = go.GetComponent<Image>();
        im.sprite = Spr["modeChip"]; im.type = Image.Type.Sliced; im.color = Color.white;
        foreach (var t in go.GetComponentsInChildren<TMP_Text>(true))
        {
            ApplyFont(t, false);
            t.fontSize = 14; t.color = C(TxSecondary); t.richText = false;
        }
        foreach (var i in go.GetComponentsInChildren<Image>(true))
        {
            if (i.gameObject == go) continue;
            if (i.name == "Arrow") i.color = C(TxMuted);
            else if (i.name == "Template") { i.sprite = Spr["popup"]; i.type = Image.Type.Sliced; i.color = Color.white; }
            else if (i.name == "Item Background") i.color = C("#ffffff@0.05");
            else if (i.name == "Item Checkmark") i.color = C(Cyan);
        }
        return go.GetComponent<TMP_Dropdown>();
    }

    // Slider made of a sliced track + fill (no handle unless the caller adds one).
    static Slider FillSlider(Transform parent, string name, string trackSprite, string fillSprite, Color fillColor, string anc,
                             float x, float y, float w, float h, bool glow)
    {
        var g = Obj(name, parent);
        Pos(g, anc, x, y, w, h);
        var track = g.AddComponent<Image>();
        track.sprite = Spr[trackSprite]; track.type = Image.Type.Sliced;
        var area = Obj("Fill Area", g.transform);
        SetStretch((RectTransform)area.transform, 0, 0, 0, 0);
        var fill = Pic(area.transform, "Fill", Spr[fillSprite], fillColor, "S", 0, 0, 0, 0);
        fill.rectTransform.anchorMin = Vector2.zero; fill.rectTransform.anchorMax = new Vector2(0, 1);
        fill.rectTransform.sizeDelta = new Vector2(0, 0);
        if (glow)
        {
            var gl = Pic(fill.transform, "Glow", Spr["glowHealth"], C(Cyan), "S", 0, 0, 0, 0);
            float pad = GlowPad(10);
            SetStretch(gl.rectTransform, -pad, -pad, -pad, -pad);
            gl.transform.SetAsFirstSibling();   // note: still drawn over the fill; kept subtle by the sprite alpha
        }
        var s = g.AddComponent<Slider>();
        s.fillRect = fill.rectTransform;
        s.direction = Slider.Direction.LeftToRight;
        s.minValue = 0; s.maxValue = 1; s.value = 1;
        s.interactable = false;
        s.transition = Selectable.Transition.None;
        return s;
    }

    // =========================================================================================
    //  SPRITE GENERATION (software rasterizer for the exact SVG shapes + signed-distance UI chrome)
    // =========================================================================================
    sealed class Shp
    {
        public Vector2[] pts;
        public bool closed;
        public float fillA;                 // 0 = no fill
        public Func<Vector2, float> fillFn; // optional per-point fill alpha (gradients)
        public float sw;                    // stroke width, 0 = none
        public float strokeA = 1f;
        public float dash, gap;             // 0 = solid
        public float[] cum;
        int Segs { get { return closed ? pts.Length : pts.Length - 1; } }

        public Shp Prep()
        {
            int n = Segs;
            cum = new float[n + 1];
            for (int i = 0; i < n; i++) cum[i + 1] = cum[i] + (pts[(i + 1) % pts.Length] - pts[i]).magnitude;
            return this;
        }

        public float Distance(Vector2 p, out float arc)
        {
            float best = float.MaxValue; arc = 0;
            int n = Segs;
            for (int i = 0; i < n; i++)
            {
                Vector2 a = pts[i], b = pts[(i + 1) % pts.Length], ab = b - a;
                float l2 = ab.sqrMagnitude;
                float t = l2 < 1e-9f ? 0f : Mathf.Clamp01(Vector2.Dot(p - a, ab) / l2);
                float d = (p - (a + ab * t)).magnitude;
                if (d < best) { best = d; arc = cum[i] + t * Mathf.Sqrt(l2); }
            }
            return best;
        }

        public bool Inside(Vector2 p)
        {
            bool c = false;
            for (int i = 0, j = pts.Length - 1; i < pts.Length; j = i++)
            {
                Vector2 a = pts[i], b = pts[j];
                if ((a.y > p.y) != (b.y > p.y) && p.x < (b.x - a.x) * (p.y - a.y) / (b.y - a.y) + a.x) c = !c;
            }
            return c;
        }
    }

    static Shp Poly(float sw, float fill, params float[] xy)
    {
        var p = new Vector2[xy.Length / 2];
        for (int i = 0; i < p.Length; i++) p[i] = new Vector2(xy[2 * i], xy[2 * i + 1]);
        return new Shp { pts = p, closed = true, sw = sw, fillA = fill }.Prep();
    }
    static Shp Line(float sw, params float[] xy)
    {
        var p = new Vector2[xy.Length / 2];
        for (int i = 0; i < p.Length; i++) p[i] = new Vector2(xy[2 * i], xy[2 * i + 1]);
        return new Shp { pts = p, closed = false, sw = sw }.Prep();
    }
    static Shp Circle(float cx, float cy, float r, float sw, float fill, float strokeA = 1f, float dash = 0, float gap = 0)
    {
        const int N = 96;
        var p = new Vector2[N];
        for (int i = 0; i < N; i++) { float a = i * Mathf.PI * 2f / N; p[i] = new Vector2(cx + r * Mathf.Cos(a), cy + r * Mathf.Sin(a)); }
        return new Shp { pts = p, closed = true, sw = sw, fillA = fill, strokeA = strokeA, dash = dash, gap = gap }.Prep();
    }
    static Shp Arc(float cx, float cy, float r, float a0Deg, float a1Deg, float sw)
    {
        const int N = 32;
        var p = new Vector2[N + 1];
        for (int i = 0; i <= N; i++)
        {
            float a = Mathf.Deg2Rad * Mathf.Lerp(a0Deg, a1Deg, i / (float)N);
            p[i] = new Vector2(cx + r * Mathf.Cos(a), cy + r * Mathf.Sin(a));
        }
        return new Shp { pts = p, closed = false, sw = sw }.Prep();
    }
    static Shp RRect(float x, float y, float w, float h, float r, float sw, float fill, float strokeA = 1f)
    {
        var l = new List<Vector2>();
        Vector2[] c = { new Vector2(x + w - r, y + r), new Vector2(x + w - r, y + h - r), new Vector2(x + r, y + h - r), new Vector2(x + r, y + r) };
        for (int k = 0; k < 4; k++)
            for (int i = 0; i <= 8; i++)
            {
                float a = (k * 90f + i * 90f / 8f - 90f) * Mathf.Deg2Rad;
                l.Add(c[k] + r * new Vector2(Mathf.Cos(a), Mathf.Sin(a)));
            }
        return new Shp { pts = l.ToArray(), closed = true, sw = sw, fillA = fill, strokeA = strokeA }.Prep();
    }

    // Renders shapes in SVG user space (y down) into a white RGBA sprite. rotCW90 turns "north" art so it faces +X.
    static Sprite Raster(string name, float vx, float vy, float vw, float vh, int S, float ppu, bool rotCW90, params Shp[] shapes)
    {
        int W = Mathf.RoundToInt(vw * S), H = Mathf.RoundToInt(vh * S);
        var px = new Color32[W * H];
        const int SS = 3;
        float cx = vx + vw / 2f, cy = vy + vh / 2f;
        for (int j = 0; j < H; j++)
            for (int i = 0; i < W; i++)
            {
                float acc = 0f;
                for (int sy = 0; sy < SS; sy++)
                    for (int sx = 0; sx < SS; sx++)
                    {
                        float x = vx + (i + (sx + 0.5f) / SS) / S;
                        float y = vy + (H - (j + (sy + 0.5f) / SS)) / S;
                        if (rotCW90) { float ox = x, oy = y; x = cx + (oy - cy); y = cy - (ox - cx); }
                        var p = new Vector2(x, y);
                        float a = 0f;
                        foreach (var s in shapes)
                        {
                            if (s.fillA > 0f && s.Inside(p)) a += (1f - a) * s.fillA;
                            if (s.fillFn != null && s.Inside(p)) a += (1f - a) * s.fillFn(p);
                            if (s.sw > 0f)
                            {
                                float arc;
                                float d = s.Distance(p, out arc);
                                if (d <= s.sw / 2f && (s.dash <= 0f || Mathf.Repeat(arc, s.dash + s.gap) < s.dash))
                                    a += (1f - a) * s.strokeA;
                            }
                        }
                        acc += a;
                    }
                px[j * W + i] = new Color32(255, 255, 255, (byte)Mathf.Clamp(Mathf.RoundToInt(acc / (SS * SS) * 255f), 0, 255));
            }
        return Save(name, px, W, H, ppu, Vector4.zero, false);
    }

    static Sprite Save(string name, Color32[] px, int W, int H, float ppu, Vector4 border, bool repeat)
    {
        string path = SpriteDir + "/" + name + ".png";
        var tex = new Texture2D(W, H, TextureFormat.RGBA32, false);
        tex.SetPixels32(px);
        File.WriteAllBytes(path, tex.EncodeToPNG());
        UnityEngine.Object.DestroyImmediate(tex);
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
        var imp = (TextureImporter)AssetImporter.GetAtPath(path);
        imp.textureType = TextureImporterType.Sprite;
        imp.spriteImportMode = SpriteImportMode.Single;
        imp.spritePixelsPerUnit = ppu;
        imp.spriteBorder = border;
        imp.mipmapEnabled = false;
        imp.alphaIsTransparency = true;
        imp.filterMode = FilterMode.Bilinear;
        imp.wrapMode = repeat ? TextureWrapMode.Repeat : TextureWrapMode.Clamp;
        imp.textureCompression = TextureImporterCompression.Uncompressed;
        imp.npotScale = TextureImporterNPOTScale.None;
        var ts = new TextureImporterSettings();
        imp.ReadTextureSettings(ts);
        ts.spriteMeshType = SpriteMeshType.FullRect;
        imp.SetTextureSettings(ts);
        imp.SaveAndReimport();
        var sp = AssetDatabase.LoadAssetAtPath<Sprite>(path);
        Spr[name] = sp;
        return sp;
    }

    // Rounded panel with a baked fill and an inside border (border-box, like CSS). 9-sliced.
    static void Chrome(string name, float r, string fill, string border, float bw, float bottomExtra = 0f)
    {
        const int S = 4, SS = 3;
        float side = 2f * (r + 1f) + 2f;
        int W = Mathf.RoundToInt(side * S);
        var px = new Color32[W * W];
        Color f = C(fill), bd = border == null ? Color.clear : C(border);
        var half = new Vector2(side / 2f, side / 2f);
        for (int j = 0; j < W; j++)
            for (int i = 0; i < W; i++)
            {
                float pr = 0, pg = 0, pb = 0, pa = 0;
                for (int sy = 0; sy < SS; sy++)
                    for (int sx = 0; sx < SS; sx++)
                    {
                        float x = (i + (sx + 0.5f) / SS) / S;
                        float y = (W - (j + (sy + 0.5f) / SS)) / S;     // y down
                        Vector2 q = new Vector2(Mathf.Abs(x - half.x), Mathf.Abs(y - half.y)) - (half - new Vector2(r, r));
                        float d = new Vector2(Mathf.Max(q.x, 0), Mathf.Max(q.y, 0)).magnitude + Mathf.Min(Mathf.Max(q.x, q.y), 0f) - r;
                        if (d > 0f) continue;
                        Color c = f;
                        bool inBorder = border != null && (d > -bw || (bottomExtra > 0f && y > side - bottomExtra));
                        if (inBorder)
                        {
                            float oa = bd.a + c.a * (1f - bd.a);
                            c = oa <= 0f ? Color.clear : new Color((bd.r * bd.a + c.r * c.a * (1f - bd.a)) / oa, (bd.g * bd.a + c.g * c.a * (1f - bd.a)) / oa, (bd.b * bd.a + c.b * c.a * (1f - bd.a)) / oa, oa);
                        }
                        pr += c.r * c.a; pg += c.g * c.a; pb += c.b * c.a; pa += c.a;
                    }
                int n = SS * SS;
                Color32 o = new Color32(255, 255, 255, 0);
                if (pa > 0f) o = new Color32((byte)Mathf.RoundToInt(pr / pa * 255f), (byte)Mathf.RoundToInt(pg / pa * 255f), (byte)Mathf.RoundToInt(pb / pa * 255f), (byte)Mathf.RoundToInt(pa / n * 255f));
                px[j * W + i] = o;
            }
        float b = (r + 1f) * S;
        Save(name, px, W, W, 100f * S, new Vector4(b, b, b, b), false);
    }

    // Soft outer glow (white, tint with Image.color = shadow colour@alpha). CSS blur B ~ Gaussian sigma B/2.
    static void GlowRect(string name, float r, float blur)
    {
        const int S = 2;
        float pad = GlowPad(blur), inner = 2f * (r + 1f) + 2f, side = inner + 2f * pad, sigma = blur / 2f;
        int W = Mathf.RoundToInt(side * S);
        var px = new Color32[W * W];
        var c0 = new Vector2(side / 2f, side / 2f);
        for (int j = 0; j < W; j++)
            for (int i = 0; i < W; i++)
            {
                float x = (i + 0.5f) / S, y = (j + 0.5f) / S;
                Vector2 q = new Vector2(Mathf.Abs(x - c0.x), Mathf.Abs(y - c0.y)) - new Vector2(inner / 2f - r, inner / 2f - r);
                float d = new Vector2(Mathf.Max(q.x, 0), Mathf.Max(q.y, 0)).magnitude + Mathf.Min(Mathf.Max(q.x, q.y), 0f) - r;
                float a = 1f / (1f + Mathf.Exp(1.702f * d / sigma));
                px[j * W + i] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(Mathf.Clamp01(a) * 255f));
            }
        float b = (pad + r + 1f) * S;
        Save(name, px, W, W, 100f * S, new Vector4(b, b, b, b), false);
    }

    static void GlowDisc(string name, float r, float blur, float ppu)
    {
        const int S = 4;
        float pad = GlowPad(blur), side = 2f * (r + pad), sigma = blur / 2f;
        int W = Mathf.RoundToInt(side * S);
        var px = new Color32[W * W];
        for (int j = 0; j < W; j++)
            for (int i = 0; i < W; i++)
            {
                float x = (i + 0.5f) / S - side / 2f, y = (j + 0.5f) / S - side / 2f;
                float d = Mathf.Sqrt(x * x + y * y) - r;
                float a = 1f / (1f + Mathf.Exp(1.702f * d / sigma));
                px[j * W + i] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(Mathf.Clamp01(a) * 255f));
            }
        Save(name, px, W, W, ppu, Vector4.zero, false);
    }

    // Full-frame red inset glow (inset 0 0 110 0): white, intensity 1 at the very edge; tint = #f43f5e.
    static void Vignette(string name, float blur)
    {
        const int S = 1;
        float border = GlowPad(blur), sigma = blur / 2f;
        int W = Mathf.RoundToInt((2f * border + 2f) * S);
        var px = new Color32[W * W];
        for (int j = 0; j < W; j++)
            for (int i = 0; i < W; i++)
            {
                float x = (i + 0.5f) / S, y = (j + 0.5f) / S;
                float dx = Mathf.Min(x, W / (float)S - x), dy = Mathf.Min(y, W / (float)S - y);
                float ax = 1f / (1f + Mathf.Exp(1.702f * dx / sigma)), ay = 1f / (1f + Mathf.Exp(1.702f * dy / sigma));
                float a = 1f - (1f - ax) * (1f - ay);
                px[j * W + i] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(Mathf.Clamp01(a * 2f) * 255f));
            }
        float b = border * S;
        Save(name, px, W, W, 100f, new Vector4(b, b, b, b), false);
    }

    static void GridTile(string name, string lineColor, float ppu)
    {
        const int S = 2;
        int W = 40 * S;
        var px = new Color32[W * W];
        Color bg = C("#07080f"), ln = C(lineColor);
        for (int j = 0; j < W; j++)
            for (int i = 0; i < W; i++)
            {
                bool line = i < S || j >= W - S;             // 1 design px at the left and top edge of the cell
                Color c = line ? new Color(bg.r + (ln.r - bg.r) * ln.a, bg.g + (ln.g - bg.g) * ln.a, bg.b + (ln.b - bg.b) * ln.a, 1f) : bg;
                px[j * W + i] = (Color32)c;
            }
        Save(name, px, W, W, ppu, Vector4.zero, true);
    }

    static void GenerateSprites()
    {
        // ---- world sprites (30 px per design px? no: 4 px per design px, 1 design px = 0.025 world units)
        const int S = 4;
        const float W_PPU = S / 0.025f;      // 160 px per world unit
        const float U_PPU = 100f * S;        // UI: 1 design px = 1 canvas unit

        // ships point up in the SVG; rotate so they face +X at rotation 0
        var shipPts = new float[] { 20, 3, 36, 36, 20, 27, 4, 36 };
        Raster("ship-hollow", 0, 0, 40, 40, S, W_PPU, true, Poly(3f, 0f, shipPts));
        Raster("ship-filled", 0, 0, 40, 40, S, W_PPU, true, Poly(2.5f, 0.15f, shipPts));
        var ghost = Poly(1.5f, 0f, shipPts); ghost.dash = 4; ghost.gap = 3; ghost.strokeA = 0.55f;
        Raster("ship-ghost", 0, 0, 40, 40, S, W_PPU, true, ghost);
        Raster("logo-mark", 0, 0, 40, 40, S, U_PPU, false, Poly(2.5f, 0.15f, shipPts));   // logo points up (UI)

        Raster("bullet", 0, 0, 16, 3, S, W_PPU, false, RRect(0, 0, 16, 3, 1.5f, 0f, 1f));
        var trail = RRect(0, 0, 120, 4, 2f, 0f, 0f);
        trail.fillFn = p => 0.7f * Mathf.Clamp01(p.x / 120f);     // transparent at the tail, .7 at the ship
        Raster("ship-trail", 0, 0, 120, 4, S, W_PPU, false, trail);

        Raster("pickup-ring", 0, 0, 36, 36, S, W_PPU, false, Circle(18, 18, 17, 2f, 0f));
        Raster("pickup-shield", 0, 0, 20, 20, S, W_PPU, false, Poly(2f, 0f, 10, 1, 18, 5.5f, 18, 14.5f, 10, 19, 2, 14.5f, 2, 5.5f));
        Raster("pickup-overdrive", 0, 0, 20, 20, S, W_PPU, false, Poly(2f, 0f, 11, 1, 4, 11, 9, 11, 8, 19, 16, 8, 11, 8));
        Raster("pickup-mine", 0, 0, 20, 20, S, W_PPU, false, Circle(10, 10, 3, 0f, 1f), Circle(10, 10, 7, 2f, 0f, 1f, 3, 3));
        Raster("shield-ring", 0, 0, 60, 60, S, W_PPU, false, Circle(30, 30, 29, 2f, 0f, 0.7f));
        Raster("obstacle-rect", 0, 0, 144, 44, S, W_PPU, false, RRect(1, 1, 142, 42, 5, 2f, 0f, 0.6f));
        Raster("obstacle-circle", 0, 0, 74, 74, S, W_PPU, false, Circle(37, 37, 36, 2f, 0f, 0.6f));
        Raster("explosion", -60, -60, 120, 120, 2, W_PPU / 2f, false,
            Circle(0, 0, 36, 2f, 0f, 0.8f), Circle(-2, -2, 5, 0f, 1f),
            Circle(-46.5f, -24.5f, 2.5f, 0f, 1f), Circle(43, -13, 2, 0f, 1f), Circle(25.5f, 41.5f, 2.5f, 0f, 1f), Circle(-43, 33, 2, 0f, 1f));
        Raster("stormRing", 0, 0, 256, 256, 2, 512f, false, Circle(128, 128, 126, 2f, 0f));   // 1 world unit across, scaled by MatchView

        // ---- icons (24 px design grid)
        Raster("icon-music", 0, 0, 24, 24, S, U_PPU, false,
            Line(2f, 9, 18, 9, 5, 20, 3, 20, 16), Circle(6, 18, 3, 2f, 0f), Circle(17, 16, 3, 2f, 0f));
        Raster("icon-sfx", 0, 0, 24, 24, S, U_PPU, false,
            Poly(2f, 0f, 11, 5, 6, 9, 2, 9, 2, 15, 6, 15, 11, 19),
            Arc(11.929f, 12, 5, -44.4f, 44.4f, 2f), Arc(13.343f, 12, 9, -51.06f, 51.06f, 2f));
        Raster("icon-mute-slash", 0, 0, 24, 24, S, U_PPU, false, Line(2f, 3, 3, 21, 21));
        Raster("icon-kill-crosshair", 0, 0, 24, 24, S, U_PPU, false,
            Circle(12, 12, 8, 2f, 0f), Line(2f, 12, 2, 12, 7), Line(2f, 12, 17, 12, 22), Line(2f, 2, 12, 7, 12), Line(2f, 17, 12, 22, 12));

        // ---- UI chrome (9-sliced, colours baked)
        string neutral = Edge + "@0.2";
        Chrome("panelHud", 10, Panel + "@0.8", neutral, 1);
        Chrome("panelNetwork", 10, Panel + "@0.88", Cyan + "@0.35", 1);
        Chrome("panelLobby", 14, Panel + "@0.82", neutral, 1);
        Chrome("panelRoom", 14, Panel + "@0.82", Cyan + "@0.35", 1);
        Chrome("popup", 18, Panel + "@0.97", Cyan + "@0.4", 1);
        Chrome("rowDefault", 10, "#ffffff@0.03", null, 0);
        Chrome("rowHost", 10, Cyan + "@0.08", Cyan + "@0.3", 1);
        Chrome("input", 10, "#ffffff@0.04", Cyan + "@0.5", 1);
        Chrome("audioButtonOn", 10, Cyan + "@0.12", Cyan + "@0.6", 1);
        Chrome("audioButtonOff", 10, Panel + "@0.8", Edge + "@0.25", 1);
        Chrome("copyButton", 8, Cyan + "@0.1", Cyan + "@0.6", 1);
        Chrome("qrButton", 8, "#000000@0", Edge + "@0.3", 1);
        Chrome("qrButton10", 10, "#000000@0", Edge + "@0.3", 1);
        Chrome("buttonGhost10", 10, "#000000@0", Edge + "@0.35", 1);
        Chrome("startButton", 10, Cyan, null, 0);
        Chrome("modeChip", 8, "#000000@0", Edge + "@0.3", 1);
        Chrome("modeChipSelected", 8, Cyan + "@0.14", Cyan, 1);
        Chrome("modeChipLag", 8, Orange + "@0.08", Orange + "@0.6", 1);
        Chrome("healthTrack", 4, "#ffffff@0.08", null, 0);
        Chrome("healthFill", 4, "#ffffff", null, 0);
        Chrome("miniTrack", 2, "#ffffff@0.12", null, 0);
        Chrome("keycap", 6, "#ffffff@0.06", Edge + "@0.5", 1, 3f);
        Chrome("keyCard", 10, "#ffffff@0.04", null, 0);
        Chrome("goalBox", 12, Cyan + "@0.06", Cyan + "@0.25", 1);
        Chrome("killFeedRow", 8, Panel + "@0.8", null, 0);
        Chrome("killFeedRowOldest", 8, Panel + "@0.6", null, 0);
        Chrome("chip", 8, Panel + "@0.8", Edge + "@0.2", 1);
        Chrome("chipShield", 8, Panel + "@0.8", Cyan + "@0.6", 1);
        Chrome("chipStorm", 8, Panel + "@0.8", Red + "@0.7", 1);
        Chrome("netBtnOff", 6, "#000000@0", Edge + "@0.3", 1);
        Chrome("netBtnOn", 6, Cyan + "@0.12", Cyan, 1);
        Chrome("netBtnLag", 6, Orange + "@0.1", Orange + "@0.7", 1);
        Chrome("dot", 3, "#ffffff", null, 0);
        Chrome("knob", 6, "#ffffff", null, 0);

        // ---- soft glows matching the shadow.* tokens
        GlowRect("glowRoomCard", 14, 30);
        GlowRect("glowStart", 10, 28);
        GlowRect("glowPopupPrimary", 10, 24);
        GlowRect("glowPopup", 18, 60);
        GlowRect("glowHealth", 4, 10);
        GlowDisc("glowPickup", 18, 16, W_PPU);
        GlowDisc("glowStatusDot", 4, 8, U_PPU);
        Vignette("stormVignette", 110);

        // ---- tileable background grids (40x40 design px)
        GridTile("gridMatch", "#5a78ff@0.08", 80f);   // world: 80 px tile = 40 design px = 1 world unit
        GridTile("gridLobby", "#5a78ff@0.07", 200f);                                                       // UI: 80 px = 40 canvas units
    }

    // =========================================================================================
    //  MISC
    // =========================================================================================
    static void EnsureDir(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;
        string parent = Path.GetDirectoryName(path).Replace('\\', '/');
        EnsureDir(parent);
        AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
    }

    static void AddToBuildSettings(string path)
    {
        var list = new List<EditorBuildSettingsScene>(EditorBuildSettings.scenes);
        foreach (var s in list) if (s.path == path) return;
        list.Insert(0, new EditorBuildSettingsScene(path, true));
        EditorBuildSettings.scenes = list.ToArray();
    }
}
#endif
