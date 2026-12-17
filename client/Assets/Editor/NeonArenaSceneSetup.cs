// One-click builder for the Main scene. Menu: Tools > Neon Arena > Build Main Scene.
// Creates placeholder prefabs, the scene, all UI and wires every Inspector reference.
// Left for you: MainMixer + Music/SFX groups, audio clips, DOTween (see the end of Build()).
#if UNITY_EDITOR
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
    const string SpriteDir = "Assets/Prefabs/Sprites";
    const string SceneDir = "Assets/Scenes";
    const string ScenePath = "Assets/Scenes/Main.unity";

    static readonly Color Cyan = new Color(0.1f, 0.9f, 1f, 1f);
    static readonly Color Panel = new Color(0.04f, 0.05f, 0.12f, 0.95f);
    static readonly Color Field = new Color(0.1f, 0.12f, 0.22f, 1f);

    static DefaultControls.Resources uiRes;
    static TMP_DefaultControls.Resources tmpRes;

    // ------------------------------------------------------------------ entry
    [MenuItem("Tools/Neon Arena/Build Main Scene")]
    public static void Build()
    {
        if (!EditorUtility.DisplayDialog("Build Main Scene",
            "This creates placeholder prefabs and overwrites Assets/Scenes/Main.unity. Continue?", "Build", "Cancel")) return;

        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;

        EnsureDir(PrefabDir); EnsureDir(SpriteDir); EnsureDir(SceneDir);
        InitResources();

        Sprite ship = MakeSprite("ship", 64, DrawShip);
        Sprite bullet = MakeSprite("bullet", 16, DrawDisc);
        Sprite mine = MakeSprite("mine", 32, DrawMine);
        Sprite ring = MakeSprite("ring", 256, DrawRing);

        GameObject remotePrefab = MakeSpritePrefab("Remote Ship", ship, new Color(1f, 0.3f, 0.8f), 0);
        GameObject bulletPrefab = MakeSpritePrefab("Bullet", bullet, new Color(1f, 0.95f, 0.4f), 0);
        GameObject minePrefab = MakeSpritePrefab("Mine", mine, new Color(1f, 0.5f, 0.1f), 0);
        GameObject ghostPrefab = MakeSpritePrefab("Ghost", ship, new Color(1f, 1f, 1f, 0.3f), 0);
        GameObject rowPrefab = MakeRowPrefab();

        Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        // ---- EventSystem
        var esGo = new GameObject("EventSystem", typeof(EventSystem), typeof(StandaloneInputModule));

        // ---- NetClient
        var netGo = new GameObject("NetClient");
        var net = netGo.AddComponent<NetClient>();
        net.editorServerUrl = "http://localhost:8080";

        // ---- AudioManager (mixer, groups, clips left for you)
        var audioGo = new GameObject("AudioManager");
        var src = audioGo.AddComponent<AudioSource>();
        src.playOnAwake = false;
        src.loop = true;
        var audio = audioGo.AddComponent<AudioManager>();
        audio.musicSource = src;

        // ---- Camera
        var camGo = new GameObject("Main Camera", typeof(Camera), typeof(AudioListener));
        camGo.tag = "MainCamera";
        var cam = camGo.GetComponent<Camera>();
        cam.orthographic = true;
        cam.orthographicSize = 9f;
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(0.02f, 0.02f, 0.06f);
        camGo.transform.position = new Vector3(0, 0, -10);

        // ---- Arena
        var arena = new GameObject("Arena");
        var match = arena.AddComponent<MatchView>();
        var input = arena.AddComponent<InputSender>();

        var local = new GameObject("LocalShip", typeof(SpriteRenderer));
        local.transform.SetParent(arena.transform, false);
        var lsr = local.GetComponent<SpriteRenderer>();
        lsr.sprite = ship; lsr.color = Cyan; lsr.sortingOrder = 2;

        var storm = new GameObject("StormRing", typeof(SpriteRenderer));
        storm.transform.SetParent(arena.transform, false);
        var ssr = storm.GetComponent<SpriteRenderer>();
        ssr.sprite = ring; ssr.color = new Color(1f, 0.15f, 0.2f, 0.6f); ssr.sortingOrder = -1;

        match.localShip = local.transform;
        match.remoteShipPrefab = remotePrefab;
        match.bulletPrefab = bulletPrefab;
        match.minePrefab = minePrefab;
        match.ghostPrefab = ghostPrefab;
        match.stormRing = storm.transform;
        input.match = match;
        input.cam = cam;

        // ---- Canvas
        var canvasGo = new GameObject("Canvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        var canvas = canvasGo.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        var scaler = canvasGo.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920, 1080);
        scaler.matchWidthOrHeight = 0.5f;
        Transform cv = canvasGo.transform;

        // Lobby and match are built first so they sit under the popup (drawn last = on top).
        LobbyController lobby;
        GameObject lobbyContent = BuildLobby(cv, rowPrefab, match, out lobby);
        GameObject matchContent = BuildMatch(cv, match);
        JoinPopup popup = BuildJoinPopup(cv);

        lobby.popup = popup;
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
        Debug.Log("Neon Arena: Main scene built at " + ScenePath +
                  ". Still to assign by hand: AudioManager > Mixer, Music Group, Sfx Group, Menu Music, Match Music, Sfx Clips (16); " +
                  "MainMixer exposed params MusicVolume / SFXVolume; AudioSource output group; DOTween (optional).");
        EditorUtility.DisplayDialog("Done", "Main scene built.\nSee the Console for what is left to assign by hand.", "OK");
    }

    // ------------------------------------------------------------------ lobby
    static GameObject BuildLobby(Transform cv, GameObject rowPrefab, MatchView match, out LobbyController lobby)
    {
        var holder = Stretch("LobbyPanel", cv);              // always active: carries the controller
        lobby = holder.AddComponent<LobbyController>();
        var content = Stretch("Content", holder.transform);  // this is what gets shown / hidden
        Img(content, new Color(0.02f, 0.02f, 0.07f, 0.9f));

        // header
        lobby.roomCodeText = Txt("RoomCode", content.transform, "ROOM ----", 56, Cyan, TextAlignmentOptions.Left,
            new Vector2(0, 1), new Vector2(0, 1), new Vector2(40, -110), new Vector2(560, -30));
        var tMusic = ToggleButton(content.transform, "MusicToggle", AudioToggleButton.Kind.Music, new Vector2(1, 1), new Vector2(-360, -90), new Vector2(160, 50));
        var tSfx = ToggleButton(content.transform, "SfxToggle", AudioToggleButton.Kind.Sfx, new Vector2(1, 1), new Vector2(-180, -90), new Vector2(160, 50));

        lobby.statusText = Txt("Status", content.transform, "", 26, Color.white, TextAlignmentOptions.Left,
            new Vector2(0, 1), new Vector2(0, 1), new Vector2(40, -160), new Vector2(900, -120));

        // invite
        var inviteGo = TMP_DefaultControls.CreateInputField(tmpRes);
        inviteGo.name = "InviteField";
        inviteGo.transform.SetParent(content.transform, false);
        Place(inviteGo, new Vector2(0, 1), new Vector2(0, 1), new Vector2(40, -250), new Vector2(760, -200));
        lobby.inviteField = inviteGo.GetComponent<TMP_InputField>();
        lobby.inviteField.readOnly = true;
        lobby.copyButton = Btn("CopyButton", content.transform, "COPY LINK", new Vector2(0, 1), new Vector2(780, -250), new Vector2(220, 50));
        lobby.shareButton = Btn("ShareButton", content.transform, "SHARE", new Vector2(0, 1), new Vector2(1010, -250), new Vector2(160, 50));
        lobby.copyFeedback = Txt("CopyFeedback", content.transform, "", 22, new Color(0.5f, 1f, 0.6f), TextAlignmentOptions.Left,
            new Vector2(0, 1), new Vector2(0, 1), new Vector2(40, -300), new Vector2(760, -265));

        // QR
        var qr = new GameObject("QrImage", typeof(RawImage));
        qr.transform.SetParent(content.transform, false);
        Place(qr, new Vector2(1, 1), new Vector2(1, 1), new Vector2(-360, -480), new Vector2(-60, -180));
        lobby.qrImage = qr.GetComponent<RawImage>();

        // player list
        var list = new GameObject("PlayerList", typeof(Image), typeof(VerticalLayoutGroup));
        list.transform.SetParent(content.transform, false);
        Place(list, new Vector2(0, 0), new Vector2(0.62f, 1), new Vector2(40, 140), new Vector2(0, -330));
        list.GetComponent<Image>().color = Panel;
        var vlg = list.GetComponent<VerticalLayoutGroup>();
        vlg.childControlWidth = true; vlg.childControlHeight = true;
        vlg.childForceExpandWidth = true; vlg.childForceExpandHeight = false;
        vlg.spacing = 6; vlg.padding = new RectOffset(12, 12, 12, 12);
        lobby.listRoot = list.transform;
        lobby.rowPrefab = rowPrefab;

        // controls
        var dd = TMP_DefaultControls.CreateDropdown(tmpRes);
        dd.name = "ModeDropdown";
        dd.transform.SetParent(content.transform, false);
        Place(dd, new Vector2(0, 0), new Vector2(0, 0), new Vector2(40, 40), new Vector2(360, 100));
        var dropdown = dd.GetComponent<TMP_Dropdown>();
        dropdown.ClearOptions();
        dropdown.AddOptions(new System.Collections.Generic.List<string> { "Free-for-all", "Lag Roulette" });
        dropdown.value = 0;
        lobby.modeDropdown = dropdown;

        lobby.readyButton = Btn("ReadyButton", content.transform, "READY", new Vector2(1, 0), new Vector2(-640, 70), new Vector2(240, 64));
        lobby.startButton = Btn("StartButton", content.transform, "START", new Vector2(1, 0), new Vector2(-360, 70), new Vector2(240, 64));
        return content;
    }

    // ------------------------------------------------------------------ match HUD
    static GameObject BuildMatch(Transform cv, MatchView match)
    {
        var holder = Stretch("MatchPanel", cv);              // always active: carries Hud + NetworkPanel
        var hud = holder.AddComponent<HudController>();
        var netPanel = holder.AddComponent<NetworkPanel>();
        var content = Stretch("Content", holder.transform);

        hud.match = match;
        netPanel.match = match;

        // storm vignette first so it is behind everything else
        var edge = Stretch("StormEdge", content.transform);
        var eImg = Img(edge, new Color(1f, 0.1f, 0.15f, 0f));
        eImg.raycastTarget = false;
        hud.stormEdge = eImg;

        // health / ammo / dash (bottom left)
        var hp = DefaultControls.CreateSlider(uiRes);
        hp.name = "HealthBar"; hp.transform.SetParent(content.transform, false);
        Place(hp, new Vector2(0, 0), new Vector2(0, 0), new Vector2(40, 60), new Vector2(440, 90));
        var hpSlider = hp.GetComponent<Slider>();
        hpSlider.interactable = false; hpSlider.minValue = 0; hpSlider.maxValue = 100; hpSlider.value = 100;
        hpSlider.transition = Selectable.Transition.None;
        var handle = hp.transform.Find("Handle Slide Area"); if (handle != null) Object.DestroyImmediate(handle.gameObject);
        hud.healthBar = hpSlider;
        hud.healthText = Txt("HealthText", content.transform, "100", 28, Color.white, TextAlignmentOptions.Left,
            new Vector2(0, 0), new Vector2(0, 0), new Vector2(450, 55), new Vector2(600, 95));
        hud.ammoText = Txt("AmmoText", content.transform, "24", 28, new Color(1f, 0.95f, 0.4f), TextAlignmentOptions.Left,
            new Vector2(0, 0), new Vector2(0, 0), new Vector2(40, 100), new Vector2(240, 140));

        var dash = new GameObject("DashBar", typeof(Image));
        dash.transform.SetParent(content.transform, false);
        Place(dash, new Vector2(0, 0), new Vector2(0, 0), new Vector2(40, 30), new Vector2(440, 48));
        var dImg = dash.GetComponent<Image>();
        dImg.color = Cyan; dImg.type = Image.Type.Filled; dImg.fillMethod = Image.FillMethod.Horizontal; dImg.fillAmount = 1;
        hud.dashBar = dImg;

        // top centre
        hud.timerText = Txt("Timer", content.transform, "5:00", 44, Color.white, TextAlignmentOptions.Center,
            new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(-120, -70), new Vector2(120, -20));
        hud.scoreText = Txt("Score", content.transform, "0 / 20", 32, Cyan, TextAlignmentOptions.Center,
            new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(-160, -115), new Vector2(160, -75));
        hud.bannerText = Txt("Banner", content.transform, "", 72, new Color(1f, 0.8f, 0.2f), TextAlignmentOptions.Center,
            new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(-600, -330), new Vector2(600, -200));
        hud.countdownText = Txt("Countdown", content.transform, "3", 160, Color.white, TextAlignmentOptions.Center,
            new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(-300, -120), new Vector2(300, 120));
        hud.killFeedText = Txt("KillFeed", content.transform, "", 24, Color.white, TextAlignmentOptions.TopRight,
            new Vector2(1, 1), new Vector2(1, 1), new Vector2(-560, -300), new Vector2(-30, -30));

        // HUD audio toggles, top-left under the room panel
        ToggleButton(content.transform, "HudMusicToggle", AudioToggleButton.Kind.Music, new Vector2(0, 1), new Vector2(110, -60), new Vector2(160, 44));
        ToggleButton(content.transform, "HudSfxToggle", AudioToggleButton.Kind.Sfx, new Vector2(0, 1), new Vector2(290, -60), new Vector2(160, 44));

        // scoreboard (hidden)
        var sb = new GameObject("Scoreboard", typeof(Image));
        sb.transform.SetParent(content.transform, false);
        Place(sb, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(-400, -300), new Vector2(400, 300));
        sb.GetComponent<Image>().color = Panel;
        hud.scoreboardPanel = sb;
        hud.scoreboardText = Txt("ScoreboardText", sb.transform, "", 30, Color.white, TextAlignmentOptions.TopLeft,
            new Vector2(0, 0), new Vector2(1, 1), new Vector2(20, 20), new Vector2(-20, -20));
        sb.SetActive(false);

        // F3 network panel
        var np = new GameObject("NetworkPanelUI", typeof(Image));
        np.transform.SetParent(content.transform, false);
        Place(np, new Vector2(1, 0), new Vector2(1, 0), new Vector2(-520, 20), new Vector2(-20, 560));
        np.GetComponent<Image>().color = new Color(0.02f, 0.03f, 0.08f, 0.88f);
        netPanel.panel = np;
        netPanel.statsText = Txt("Stats", np.transform, "", 20, Color.white, TextAlignmentOptions.TopLeft,
            new Vector2(0, 1), new Vector2(1, 1), new Vector2(14, -190), new Vector2(-14, -10));

        var raw = new GameObject("PingGraph", typeof(RawImage));
        raw.transform.SetParent(np.transform, false);
        Place(raw, new Vector2(0, 1), new Vector2(1, 1), new Vector2(14, -320), new Vector2(-14, -200));
        netPanel.graph = raw.GetComponent<RawImage>();

        netPanel.predictionToggle = LabeledToggle(np.transform, "PredictionToggle", "Prediction", -340, true);
        netPanel.ghostToggle = LabeledToggle(np.transform, "GhostToggle", "Server ghost", -372, false);
        netPanel.interpDelaySlider = LabeledSlider(np.transform, "InterpSlider", -410, out netPanel.interpLabel);
        netPanel.lagSlider = LabeledSlider(np.transform, "LagSlider", -450, out netPanel.lagLabel);
        netPanel.jitterSlider = LabeledSlider(np.transform, "JitterSlider", -490, out netPanel.jitterLabel);
        np.SetActive(false);
        return content;
    }

    // ------------------------------------------------------------------ join popup
    static JoinPopup BuildJoinPopup(Transform cv)
    {
        var holder = Stretch("JoinPopup", cv);               // always active: carries the script
        var popup = holder.AddComponent<JoinPopup>();
        var root = Stretch("Root", holder.transform);        // dimmed background; script hides this
        Img(root, new Color(0f, 0f, 0.02f, 0.78f));
        popup.root = root;

        var card = new GameObject("Card", typeof(Image));
        card.transform.SetParent(root.transform, false);
        Place(card, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(-460, -320), new Vector2(460, 320));
        card.GetComponent<Image>().color = Panel;

        // Step 1
        var s1 = Stretch("Step1", card.transform);
        popup.step1 = s1;
        Txt("Title", s1.transform, "NEON ARENA", 64, Cyan, TextAlignmentOptions.Center,
            new Vector2(0, 1), new Vector2(1, 1), new Vector2(20, -110), new Vector2(-20, -30));
        Txt("Description", s1.transform, "Top-down arena shooter for 2 to 8 players. First to 20 eliminations wins.",
            26, Color.white, TextAlignmentOptions.Center, new Vector2(0, 1), new Vector2(1, 1), new Vector2(40, -230), new Vector2(-40, -120));
        var inf = TMP_DefaultControls.CreateInputField(tmpRes);
        inf.name = "NameField"; inf.transform.SetParent(s1.transform, false);
        Place(inf, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(-260, -20), new Vector2(260, 40));
        var nameField = inf.GetComponent<TMP_InputField>();
        nameField.characterLimit = 16;
        nameField.richText = false;
        popup.nameField = nameField;
        popup.counterText = Txt("Counter", s1.transform, "0/16", 22, Color.gray, TextAlignmentOptions.Right,
            new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(160, -60), new Vector2(260, -25));
        popup.nameHint = Txt("NameHint", s1.transform, "3 to 16 characters", 22, Color.gray, TextAlignmentOptions.Left,
            new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(-260, -60), new Vector2(100, -25));
        popup.randomButton = Btn("RandomButton", s1.transform, "RANDOM", new Vector2(0.5f, 0), new Vector2(-150, 90), new Vector2(240, 60));
        popup.nextButton = Btn("NextButton", s1.transform, "NEXT", new Vector2(0.5f, 0), new Vector2(150, 90), new Vector2(240, 60));

        // Step 2
        var s2 = Stretch("Step2", card.transform);
        popup.step2 = s2;
        Txt("HowTo", s2.transform,
            "HOW TO PLAY\n\nWASD / arrows: move\nMouse: aim\nClick or Space: fire\nShift: dash\nE / right click: drop mine\nTab: scoreboard\nF3: network panel",
            28, Color.white, TextAlignmentOptions.Center, new Vector2(0, 0), new Vector2(1, 1), new Vector2(40, 190), new Vector2(-40, -30));
        popup.errorText = Txt("Error", s2.transform, "", 24, new Color(1f, 0.4f, 0.4f), TextAlignmentOptions.Center,
            new Vector2(0, 0), new Vector2(1, 0), new Vector2(40, 150), new Vector2(-40, 190));
        popup.backButton = Btn("BackButton", s2.transform, "BACK", new Vector2(0.5f, 0), new Vector2(-200, 80), new Vector2(200, 60));
        popup.joinButton = Btn("JoinButton", s2.transform, "JOIN", new Vector2(0.5f, 0), new Vector2(100, 80), new Vector2(360, 60));
        popup.joinButtonLabel = popup.joinButton.GetComponentInChildren<TMP_Text>();
        s2.SetActive(false);
        return popup;
    }

    // ------------------------------------------------------------------ prefabs
    static GameObject MakeSpritePrefab(string name, Sprite sprite, Color color, int order)
    {
        var go = new GameObject(name, typeof(SpriteRenderer));
        var sr = go.GetComponent<SpriteRenderer>();
        sr.sprite = sprite; sr.color = color; sr.sortingOrder = order;
        string path = PrefabDir + "/" + name + ".prefab";
        var prefab = PrefabUtility.SaveAsPrefabAsset(go, path);
        Object.DestroyImmediate(go);
        return prefab;
    }

    static GameObject MakeRowPrefab()
    {
        var go = new GameObject("Row Prefab", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
        var h = go.GetComponent<HorizontalLayoutGroup>();
        h.childControlWidth = true; h.childControlHeight = true; h.childForceExpandWidth = true; h.spacing = 10;
        go.GetComponent<LayoutElement>().preferredHeight = 40;
        string[] names = { "Name", "IP", "Ping", "Ready" };
        float[] widths = { 4, 3, 1.5f, 1.5f };
        for (int i = 0; i < 4; i++)
        {
            var t = new GameObject(names[i], typeof(RectTransform)).AddComponent<TextMeshProUGUI>();
            t.transform.SetParent(go.transform, false);
            t.text = names[i];
            t.fontSize = 26;
            t.color = Color.white;
            t.richText = false;                      // names are plain text, never markup
            t.alignment = TextAlignmentOptions.Left;
            t.gameObject.AddComponent<LayoutElement>().flexibleWidth = widths[i];
        }
        var prefab = PrefabUtility.SaveAsPrefabAsset(go, PrefabDir + "/Row Prefab.prefab");
        Object.DestroyImmediate(go);
        return prefab;
    }

    // ------------------------------------------------------------------ sprites
    delegate bool Pixel(float x, float y); // x,y in -1..1, y up; returns true if painted

    static bool DrawShip(float x, float y)   // arrow pointing +X
    {
        if (x < -0.8f || x > 0.9f) return false;
        float half = 0.8f * (0.9f - x) / 1.7f;
        return Mathf.Abs(y) <= half;
    }
    static bool DrawDisc(float x, float y) { return x * x + y * y <= 0.8f; }
    static bool DrawMine(float x, float y)
    {
        float r = Mathf.Sqrt(x * x + y * y);
        return r <= 0.9f && (r >= 0.55f || r <= 0.3f);
    }
    static bool DrawRing(float x, float y)
    {
        float r = Mathf.Sqrt(x * x + y * y);
        return r <= 0.995f && r >= 0.975f;
    }

    static Sprite MakeSprite(string name, int size, Pixel p)
    {
        string path = SpriteDir + "/" + name + ".png";
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        var px = new Color32[size * size];
        for (int j = 0; j < size; j++)
            for (int i = 0; i < size; i++)
            {
                float x = (i + 0.5f) / size * 2f - 1f, y = (j + 0.5f) / size * 2f - 1f;
                px[j * size + i] = p(x, y) ? new Color32(255, 255, 255, 255) : new Color32(0, 0, 0, 0);
            }
        tex.SetPixels32(px);
        File.WriteAllBytes(path, tex.EncodeToPNG());
        Object.DestroyImmediate(tex);
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
        var imp = (TextureImporter)AssetImporter.GetAtPath(path);
        imp.textureType = TextureImporterType.Sprite;
        imp.spriteImportMode = SpriteImportMode.Single;
        imp.alphaIsTransparency = true;
        imp.mipmapEnabled = false;
        // ring covers the whole arena: 256 px at 1 unit per ... scaled by MatchView; others ~ship size
        imp.spritePixelsPerUnit = name == "ring" ? 256f : 100f;
        imp.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Sprite>(path);
    }

    // ------------------------------------------------------------------ UI helpers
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
    }

    static GameObject Stretch(string name, Transform parent)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        var rt = (RectTransform)go.transform;
        rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
        rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;
        return go;
    }

    static Image Img(GameObject go, Color c)
    {
        var i = go.GetComponent<Image>() ?? go.AddComponent<Image>();
        i.color = c;
        return i;
    }

    // anchors + offsets (offsetMin = bottom-left offset, offsetMax = top-right offset)
    static void Place(GameObject go, Vector2 aMin, Vector2 aMax, Vector2 offMin, Vector2 offMax)
    {
        var rt = (RectTransform)go.transform;
        rt.anchorMin = aMin; rt.anchorMax = aMax;
        rt.offsetMin = offMin; rt.offsetMax = offMax;
    }

    static TMP_Text Txt(string name, Transform parent, string text, float size, Color color, TextAlignmentOptions align,
                        Vector2 aMin, Vector2 aMax, Vector2 offMin, Vector2 offMax)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        var t = go.AddComponent<TextMeshProUGUI>();
        t.text = text; t.fontSize = size; t.color = color; t.alignment = align;
        t.raycastTarget = false;
        t.textWrappingMode = TextWrappingModes.Normal;
        Place(go, aMin, aMax, offMin, offMax);
        return t;
    }

    // button anchored at (anchor) with centre offset `pos` and size `size`
    static Button Btn(string name, Transform parent, string label, Vector2 anchor, Vector2 pos, Vector2 size)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
        go.transform.SetParent(parent, false);
        var rt = (RectTransform)go.transform;
        rt.anchorMin = anchor; rt.anchorMax = anchor; rt.sizeDelta = size; rt.anchoredPosition = pos;
        var img = go.GetComponent<Image>();
        img.sprite = uiRes.standard; img.type = Image.Type.Sliced; img.color = new Color(0.12f, 0.35f, 0.5f, 1f);
        var t = Txt("Label", go.transform, label, 26, Color.white, TextAlignmentOptions.Center,
            Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
        t.raycastTarget = false;
        return go.GetComponent<Button>();
    }

    static AudioToggleButton ToggleButton(Transform parent, string name, AudioToggleButton.Kind kind, Vector2 anchor, Vector2 pos, Vector2 size)
    {
        var b = Btn(name, parent, kind == AudioToggleButton.Kind.Music ? "MUSIC ON" : "SFX ON", anchor, pos, size);
        var tb = b.gameObject.AddComponent<AudioToggleButton>();
        tb.kind = kind;
        tb.label = b.GetComponentInChildren<TMP_Text>();
        return tb;
    }

    static Toggle LabeledToggle(Transform parent, string name, string label, float y, bool on)
    {
        var go = DefaultControls.CreateToggle(uiRes);
        go.name = name; go.transform.SetParent(parent, false);
        Place(go, new Vector2(0, 1), new Vector2(1, 1), new Vector2(14, y - 28), new Vector2(-14, y));
        var old = go.transform.Find("Label");
        if (old != null)
        {
            Object.DestroyImmediate(old.GetComponent<Text>());
            var t = old.gameObject.AddComponent<TextMeshProUGUI>();
            t.text = label; t.fontSize = 22; t.color = Color.white; t.alignment = TextAlignmentOptions.Left;
        }
        var tg = go.GetComponent<Toggle>();
        tg.isOn = on;
        return tg;
    }

    static Slider LabeledSlider(Transform parent, string name, float y, out TMP_Text label)
    {
        label = Txt(name + "Label", parent, name, 20, Color.white, TextAlignmentOptions.Left,
            new Vector2(0, 1), new Vector2(0.5f, 1), new Vector2(14, y - 24), new Vector2(0, y));
        var go = DefaultControls.CreateSlider(uiRes);
        go.name = name; go.transform.SetParent(parent, false);
        Place(go, new Vector2(0.5f, 1), new Vector2(1, 1), new Vector2(0, y - 24), new Vector2(-14, y - 4));
        return go.GetComponent<Slider>();
    }

    // ------------------------------------------------------------------ misc
    static void EnsureDir(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;
        string parent = Path.GetDirectoryName(path).Replace('\\', '/');
        EnsureDir(parent);
        AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
    }

    static void AddToBuildSettings(string path)
    {
        var list = new System.Collections.Generic.List<EditorBuildSettingsScene>(EditorBuildSettings.scenes);
        foreach (var s in list) if (s.path == path) return;
        list.Insert(0, new EditorBuildSettingsScene(path, true));
        EditorBuildSettings.scenes = list.ToArray();
    }
}
#endif
