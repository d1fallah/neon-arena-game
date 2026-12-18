// Turns network data into things on screen during a match:
//   - the local ship from the Predictor (instant, corrected by snapshots),
//   - remote ships from the InterpolationBuffer (drawn `InterpolationDelayMs` in the past),
//   - mines and bullets from snapshots and events.
// It also forwards server events to the HUD and the AudioManager.
using System;
using System.Collections.Generic;
using NeonArena.Audio;
using NeonArena.Net;
using UnityEngine;

namespace NeonArena.Game
{
    public class MatchView : MonoBehaviour
    {
        [Header("Prefabs (you make these in the editor)")]
        public Transform localShip;          // the player's ship object, already in the scene
        public GameObject remoteShipPrefab;
        public GameObject ghostPrefab;       // optional: shows the raw server position of the local ship
        public GameObject bulletPrefab;      // needs a BulletView component
        public GameObject minePrefab;
        public Transform stormRing;
        [Header("World look (assigned by the scene builder)")]
        public TMPro.TMP_FontAsset labelFont;
        public Sprite pickupRing, pickupShield, pickupOverdrive, pickupMine;          // optional: scaled to the storm diameter

        [Header("World to Unity scale: 1 server unit = this many Unity units")]
        public float worldScale = 0.02f;

        public readonly Predictor Predictor = new Predictor();
        public readonly InterpolationBuffer Interp = new InterpolationBuffer();
        public MatchStart Start { get; private set; }
        public Snapshot Latest { get; private set; }
        public bool InMatch { get; private set; }
        public bool ShowGhost;               // network panel toggle
        public bool IsTeams { get { return Start != null && Start.mode == "teams"; } }
        public bool IsKoTH { get { return Start != null && Start.mode == "koth"; } }
        public int MyTeam { get { return Start != null ? Start.team : 0; } }
        readonly Dictionary<int, int> teamOf = new Dictionary<int, int>();
        public static Color TeamColor(int team) { return team == 0 ? new Color(0.13f, 0.83f, 0.93f) : new Color(1f, 0.3f, 0.7f); }
        public int TeamOf(int pid) { int t; return IsTeams && teamOf.TryGetValue(pid, out t) ? t : -1; }

        public event Action<GameEvent> EventReceived;
        public event Action<Snapshot> SnapshotReceived;
        public event Action<MatchStart> MatchStarted;
        public event Action<MatchEnd> MatchEnded;

        readonly Dictionary<byte, Transform> remotes = new Dictionary<byte, Transform>();
        readonly Dictionary<byte, GameObject> mines = new Dictionary<byte, GameObject>();
        GameObject ghost;
        bool placed;
        float lastShotAt;

        public float InterpolationDelayMs
        {
            get { return Interp.DelayMs; }
            set { Interp.DelayMs = Mathf.Clamp(value, 0, 500); if (NetClient.Instance != null) NetClient.Instance.InterpolationDelayMs = Interp.DelayMs; }
        }

        public Vector3 ToUnity(float x, float y)
        {
            float w = Start != null && Start.map != null ? Start.map.w : 1600, h = Start != null && Start.map != null ? Start.map.h : 900;
            return new Vector3((x - w / 2f) * worldScale, (y - h / 2f) * worldScale, 0);
        }

        NetClient subscribedTo;

        void OnEnable() { Subscribe(); }

        // Retry in case NetClient woke up after us (cheap no-op once subscribed).
        void LateUpdate() { if (subscribedTo == null) Subscribe(); }

        void Subscribe()
        {
            var n = NetClient.Instance;
            if (n == null || subscribedTo == n) return;
            subscribedTo = n;
            n.OnMatchStart += HandleMatchStart;
            n.OnMatchEnd += HandleMatchEnd;
            n.OnSnapshot += HandleSnapshot;
            n.OnEvents += HandleEvents;
            n.InterpolationDelayMs = Interp.DelayMs;
        }

        void OnDisable()
        {
            var n = subscribedTo;
            if (n == null) return;
            subscribedTo = null;
            n.OnMatchStart -= HandleMatchStart;
            n.OnMatchEnd -= HandleMatchEnd;
            n.OnSnapshot -= HandleSnapshot;
            n.OnEvents -= HandleEvents;
        }

        void HandleMatchStart(MatchStart m)
        {
            Start = m;
            teamOf.Clear();
            if (m.teams != null) foreach (var te in m.teams) teamOf[te.pid] = te.team;
            TintLocalShip();
            Interp.Clear();
            Predictor.Map = SimMap.From(m);
            placed = false;
            InMatch = true;
            ClearWorld();
            BuildMap(m);
            if (MatchStarted != null) MatchStarted(m);
        }

        void HandleMatchEnd(MatchEnd e)
        {
            InMatch = false;
            ClearWorld();
            if (MatchEnded != null) MatchEnded(e);
        }

        // ---- arena outline, obstacles and storm circle, drawn with LineRenderers (no prefabs needed) ----
        Transform mapRoot;
        LineRenderer stormLine;
        Material lineMat;

        LineRenderer NewLine(string name, Color c, float width, bool loop, int points)
        {
            var go = new GameObject(name);
            go.transform.SetParent(mapRoot, false);
            var lr = go.AddComponent<LineRenderer>();
            if (lineMat == null) lineMat = new Material(Shader.Find("Sprites/Default"));
            lr.sharedMaterial = lineMat;
            lr.useWorldSpace = true;
            lr.loop = loop;
            lr.positionCount = points;
            lr.startWidth = lr.endWidth = width;
            lr.startColor = lr.endColor = c;
            lr.numCornerVertices = 3;
            lr.sortingOrder = -5;
            return lr;
        }

        void SetCircle(LineRenderer lr, float cx, float cy, float r)
        {
            int n = lr.positionCount;
            for (int i = 0; i < n; i++)
            {
                float a = i * Mathf.PI * 2f / n;
                lr.SetPosition(i, ToUnity(cx + Mathf.Cos(a) * r, cy + Mathf.Sin(a) * r));
            }
        }

        void BuildMap(MatchStart m)
        {
            if (mapRoot != null) Destroy(mapRoot.gameObject);
            mapRoot = new GameObject("MapLines").transform;
            mapRoot.SetParent(transform, false);
            if (m.map == null) return;

            var border = NewLine("Border", new Color(0.35f, 0.47f, 1f, 0.8f), 0.08f, true, 4);
            border.SetPosition(0, ToUnity(0, 0)); border.SetPosition(1, ToUnity(m.map.w, 0));
            border.SetPosition(2, ToUnity(m.map.w, m.map.h)); border.SetPosition(3, ToUnity(0, m.map.h));

            var cyan = new Color(0.655f, 0.545f, 0.98f, 0.75f);   // design: obstacle #a78bfa@0.6 (+ glow)
            if (m.map.obstacles != null)
                foreach (var o in m.map.obstacles)
                {
                    if (o.shape == "circle")
                    {
                        var c = NewLine("Obstacle", cyan, 0.06f, true, 48);
                        SetCircle(c, o.x, o.y, o.r);
                    }
                    else
                    {
                        var r = NewLine("Obstacle", cyan, 0.06f, true, 4);
                        r.SetPosition(0, ToUnity(o.x, o.y)); r.SetPosition(1, ToUnity(o.x + o.w, o.y));
                        r.SetPosition(2, ToUnity(o.x + o.w, o.y + o.h)); r.SetPosition(3, ToUnity(o.x, o.y + o.h));
                    }
                }

            if (!IsKoTH) stormLine = NewLine("Storm", new Color(0.96f, 0.25f, 0.37f, 0.9f), 0.1f, true, 96);
            else stormLine = null;
            hillLine = (IsKoTH && m.map.hills != null && m.map.hills.Length > 0) ? NewLine("Hill", Color.white, 0.12f, true, 96) : null;

            pickupObjs = new GameObject[m.map.pickups != null ? m.map.pickups.Length : 0];
            for (int i = 0; i < pickupObjs.Length; i++)
            {
                var pk = m.map.pickups[i];
                Color pc = pk.kind == 1 ? new Color32(0x22, 0xd3, 0xee, 255) : pk.kind == 2 ? new Color32(0xfb, 0x92, 0x3c, 255)
                         : pk.kind == 4 ? new Color32(0xa7, 0x8b, 0xfa, 255) : new Color32(0xf4, 0x72, 0xb6, 255);
                Color tc = pk.kind == 1 ? new Color32(0x67, 0xe8, 0xf9, 255) : pk.kind == 2 ? new Color32(0xfd, 0xba, 0x74, 255)
                         : pk.kind == 4 ? new Color32(0xc4, 0xb5, 0xfd, 255) : new Color32(0xf9, 0xa8, 0xd4, 255);
                string label = pk.kind == 1 ? "SHIELD" : pk.kind == 2 ? "OVERDRIVE" : pk.kind == 4 ? "LAG BOMB" : "MINE";
                if (pickupRing != null)
                {
                    var root = new GameObject("Pickup_" + label);
                    root.transform.SetParent(mapRoot, false);
                    root.transform.position = ToUnity(pk.x, pk.y);
                    AddSprite(root.transform, pickupRing, pc, 0.9f, Vector3.zero, 3);                    // 36 design px
                    Sprite icon = pk.kind == 1 ? pickupShield : pk.kind == 2 ? pickupOverdrive : pickupMine;
                    if (icon != null) AddSprite(root.transform, icon, pc, 0.5f, Vector3.zero, 4);         // 20 design px
                    AddLabel(root.transform, label, tc, 1.5f, new Vector3(0, -0.95f, 0), 5);
                    pickupObjs[i] = root;
                    continue;
                }
                var outer = NewLine("Pickup", pc, 0.06f, true, 6);   // fallback when no sprites are assigned
                SetCircle(outer, pk.x, pk.y, 18f);
                var inner = NewLine("PickupCore", pc, 0.04f, true, pk.kind == 1 ? 3 : pk.kind == 2 ? 4 : 5);
                SetCircle(inner, pk.x, pk.y, 8f);
                pickupObjs[i] = outer.gameObject;
                inner.transform.SetParent(outer.transform, true);
            }
        }

        SpriteRenderer AddSprite(Transform parent, Sprite sp, Color c, float worldSize, Vector3 localPos, int order)
        {
            var go = new GameObject(sp.name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            var sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = sp; sr.color = c; sr.sortingOrder = order;
            float k = worldSize / Mathf.Max(0.0001f, sp.bounds.size.x);
            go.transform.localScale = new Vector3(k, k, 1);
            return sr;
        }

        /// <summary>World-space plain-text label (never parses markup).</summary>
        TMPro.TextMeshPro AddLabel(Transform parent, string text, Color c, float size, Vector3 localPos, int order)
        {
            var go = new GameObject("Label");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            var t = go.AddComponent<TMPro.TextMeshPro>();
            if (labelFont != null) t.font = labelFont;
            t.richText = false;
            t.text = text; t.color = c; t.fontSize = size;
            t.alignment = TMPro.TextAlignmentOptions.Center;
            t.textWrappingMode = TMPro.TextWrappingModes.NoWrap;
            t.rectTransform.sizeDelta = new Vector2(6f, 1f);
            t.sortingOrder = order;
            return t;
        }

        LineRenderer hillLine;

        // ---- name tags, your mini health bar, ghost label, bounty tag (world space, plain text) ----
        readonly Dictionary<int, TMPro.TextMeshPro> nameTags = new Dictionary<int, TMPro.TextMeshPro>();
        TMPro.TextMeshPro localTag, ghostTag, bountyTag;
        SpriteRenderer barTrack, barFill;
        int bountyPid = -1, bountyValue;
        static Sprite whiteSprite;

        static Sprite White()
        {
            if (whiteSprite == null) whiteSprite = Sprite.Create(Texture2D.whiteTexture, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f), 4f);
            return whiteSprite;
        }

        void UpdateTags()
        {
            var net = NetClient.Instance;
            int me = net != null ? net.MyPid : -1;
            if (localShip != null && localShip.gameObject.activeSelf)
            {
                if (localTag == null)
                {
                    localTag = AddLabel(transform, "You", PlayerColors.Name(me), 1.6f, Vector3.zero, 12);
                    barTrack = AddSprite(transform, White(), new Color(1, 1, 1, 0.12f), 1f, Vector3.zero, 11);
                    barFill = AddSprite(transform, White(), PlayerColors.Ship(me), 1f, Vector3.zero, 12);
                }
                Vector3 p = localShip.position;
                localTag.gameObject.SetActive(true); barTrack.gameObject.SetActive(true); barFill.gameObject.SetActive(true);
                localTag.transform.position = p + new Vector3(0, -1.0f, 0);
                float hp = Latest != null && Start != null && Start.rules != null ? Mathf.Clamp01(Latest.Self.Hp / (float)Start.rules.maxHp) : 1f;
                barTrack.transform.position = p + new Vector3(0, -1.35f, 0);
                barTrack.transform.localScale = new Vector3(1.3f, 0.1f, 1f);
                barFill.transform.position = p + new Vector3(-0.65f + 0.65f * hp, -1.35f, 0);
                barFill.transform.localScale = new Vector3(1.3f * hp, 0.1f, 1f);
            }
            else if (localTag != null) { localTag.gameObject.SetActive(false); barTrack.gameObject.SetActive(false); barFill.gameObject.SetActive(false); }

            foreach (var kv in remotes)
            {
                TMPro.TextMeshPro tag;
                if (!nameTags.TryGetValue(kv.Key, out tag) || tag == null)
                {
                    tag = AddLabel(transform, PlayerColors.RealName(kv.Key), PlayerColors.Name(kv.Key), 1.6f, Vector3.zero, 12);
                    nameTags[kv.Key] = tag;
                }
                bool vis = kv.Value != null && kv.Value.gameObject.activeSelf;
                tag.gameObject.SetActive(vis);
                if (vis) tag.transform.position = kv.Value.position + new Vector3(0, -1.0f, 0);
            }
            var stale = new List<int>();
            foreach (var kv in nameTags) if (!remotes.ContainsKey((byte)kv.Key)) stale.Add(kv.Key);
            foreach (int id in stale) { if (nameTags[id] != null) Destroy(nameTags[id].gameObject); nameTags.Remove(id); }

            // "server pos . +N ms" next to the ghost (the raw server position of your ship)
            if (ghost != null && ghost.activeSelf)
            {
                if (ghostTag == null) ghostTag = AddLabel(transform, "", new Color32(0xaa, 0xb2, 0xd6, 255), 1.3f, Vector3.zero, 12);
                ghostTag.gameObject.SetActive(true);
                ghostTag.transform.position = ghost.transform.position + new Vector3(1.9f, 0.5f, 0);
                ghostTag.text = "server pos  .  +" + (net != null && net.Stats.PingMs > 0 ? (net.Stats.PingMs / 2).ToString("0") : "0") + " ms";
            }
            else if (ghostTag != null) ghostTag.gameObject.SetActive(false);

            // BOUNTY +N above the player the whole room is hunting
            Transform target = null;
            if (bountyPid >= 0) { if (bountyPid == me) target = localShip; else { Transform t; if (remotes.TryGetValue((byte)bountyPid, out t)) target = t; } }
            if (target != null && target.gameObject.activeSelf)
            {
                if (bountyTag == null) bountyTag = AddLabel(transform, "", new Color32(0xfd, 0xe0, 0x47, 255), 1.5f, Vector3.zero, 13);
                bountyTag.gameObject.SetActive(true);
                bountyTag.text = "BOUNTY +" + bountyValue;
                bountyTag.transform.position = target.position + new Vector3(0, 1.1f, 0);
            }
            else if (bountyTag != null) bountyTag.gameObject.SetActive(false);
        }

        void TintLocalShip()
        {
            if (localShip == null) return;
            var c = IsTeams ? TeamColor(MyTeam) : PlayerColors.Ship(NetClient.Instance != null ? NetClient.Instance.MyPid : 0);
            foreach (var sr in localShip.GetComponentsInChildren<SpriteRenderer>(true)) sr.color = c;
            var own = localShip.GetComponent<SpriteRenderer>();
            if (own != null) own.color = c;
        }

        /// <summary>The hill in play is derived from the match clock, exactly like the server does (no message needed).</summary>
        void UpdateHill()
        {
            if (hillLine == null || Latest == null || Start.map.hills == null || Start.map.hills.Length == 0) return;
            int idx = 0;
            if (Latest.Phase == Phase.Playing)
            {
                int elapsed = Mathf.Max(0, Start.rules.timeLimit - Latest.Clock);
                idx = (elapsed / Mathf.Max(1, Start.rules.hillPeriod)) % Start.map.hills.Length;
            }
            var h = Start.map.hills[idx];
            SetCircle(hillLine, h.x, h.y, h.r);
            // who is inside? white = empty, cyan = me alone, pink = another player alone, red = contested
            int inside = 0; bool me = false;
            if (Predictor.Alive) { float dx = Predictor.X - h.x, dy = Predictor.Y - h.y; if (dx * dx + dy * dy <= h.r * h.r) { inside++; me = true; } }
            foreach (var p in Latest.Players)
            {
                if ((p.Flags & Flags.Alive) == 0) continue;
                float dx = p.WorldX - h.x, dy = p.WorldY - h.y;
                if (dx * dx + dy * dy <= h.r * h.r) inside++;
            }
            Color c = inside == 0 ? new Color(1, 1, 1, 0.55f) : inside > 1 ? new Color(0.96f, 0.25f, 0.37f) : me ? new Color(0.13f, 0.83f, 0.93f) : new Color(1f, 0.3f, 0.7f);
            hillLine.startColor = hillLine.endColor = c;
        }

        GameObject[] pickupObjs = new GameObject[0];

        void SpawnEventFx(GameEvent e)
        {
            switch (e.Kind)
            {
                case EventKind.Bounty:
                    if (e.Target == Wire.NoPlayer) { bountyPid = e.Pid; bountyValue = (int)e.A; } else if (e.Target == bountyPid) bountyPid = -1;
                    break;
                case EventKind.Hit: SpawnRing(e.X, e.Y, new Color(1f, 1f, 1f), 28f, 0.25f); break;
                case EventKind.Kill: SpawnRing(e.X, e.Y, new Color(1f, 0.3f, 0.7f), 110f, 0.6f); SpawnRing(e.X, e.Y, new Color(0.13f, 0.83f, 0.93f), 60f, 0.45f); break;
                case EventKind.MineExploded: SpawnRing(e.X, e.Y, new Color(1f, 0.6f, 0.1f), 90f, 0.5f); break;
                case EventKind.Respawn: SpawnRing(e.X, e.Y, new Color(0.13f, 0.83f, 0.93f), 50f, 0.5f); break;
                case EventKind.Dash:
                {
                    var net = NetClient.Instance;
                    if (net != null && e.Pid == net.MyPid) SpawnRing(Predictor.X, Predictor.Y, new Color(0.13f, 0.83f, 0.93f), 42f, 0.3f);
                    else if (Latest != null)
                        foreach (var p in Latest.Players)
                            if (p.Pid == e.Pid) { SpawnRing(p.WorldX, p.WorldY, new Color(0.13f, 0.83f, 0.93f), 42f, 0.3f); break; }
                    break;
                }
                case EventKind.Pickup:
                    if (Start != null && Start.map != null && Start.map.pickups != null && e.B < Start.map.pickups.Length)
                        SpawnRing(Start.map.pickups[(int)e.B].x, Start.map.pickups[(int)e.B].y, new Color(0.7f, 1f, 0.3f), 45f, 0.4f);
                    break;
            }
        }

        /// <summary>A ring child on a ship (shield, overdrive, mine carried, spawn protection), created on first use.</summary>
        void Badge(Transform ship, string name, bool on, Color c, float radius)
        {
            var t = ship.Find(name);
            if (t == null)
            {
                if (!on) return;
                if (lineMat == null) lineMat = new Material(Shader.Find("Sprites/Default"));
                var go = new GameObject(name);
                go.transform.SetParent(ship, false);
                var lr = go.AddComponent<LineRenderer>();
                lr.sharedMaterial = lineMat;
                lr.useWorldSpace = false;
                lr.loop = true;
                lr.positionCount = 32;
                lr.startWidth = lr.endWidth = 0.04f;
                lr.startColor = lr.endColor = c;
                lr.sortingOrder = 4;
                for (int i = 0; i < 32; i++)
                {
                    float a = i * Mathf.PI * 2f / 32f;
                    lr.SetPosition(i, new Vector3(Mathf.Cos(a) * radius, Mathf.Sin(a) * radius, 0));
                }
                t = go.transform;
            }
            t.gameObject.SetActive(on);
        }

        /// <summary>An expanding, fading ring: hit sparks, kill and mine explosions, respawns.</summary>
        void SpawnRing(float sx, float sy, Color c, float maxRadiusServerUnits, float seconds)
        {
            if (lineMat == null) lineMat = new Material(Shader.Find("Sprites/Default"));
            var go = new GameObject("Fx");
            go.transform.SetParent(transform, false);
            go.transform.position = ToUnity(sx, sy);
            var lr = go.AddComponent<LineRenderer>();
            lr.sharedMaterial = lineMat;
            lr.useWorldSpace = false;
            lr.loop = true;
            lr.positionCount = 32;
            lr.sortingOrder = 6;
            go.AddComponent<RingFx>().Init(lr, c, maxRadiusServerUnits * worldScale, seconds);
        }

        void ClearWorld()
        {
            foreach (var t in remotes.Values) if (t != null) Destroy(t.gameObject);
            foreach (var g in mines.Values) if (g != null) Destroy(g);
            remotes.Clear(); mines.Clear();
            foreach (var t in nameTags.Values) if (t != null) Destroy(t.gameObject);
            nameTags.Clear();
            bountyPid = -1;
            if (localTag != null) { Destroy(localTag.gameObject); Destroy(barTrack.gameObject); Destroy(barFill.gameObject); localTag = null; }
            if (ghostTag != null) { Destroy(ghostTag.gameObject); ghostTag = null; }
            if (bountyTag != null) { Destroy(bountyTag.gameObject); bountyTag = null; }
        }

        void HandleSnapshot(Snapshot s)
        {
            if (Start == null) return; // match_start always comes first; ignore strays
            Latest = s;
            if (!placed) { Predictor.Reset(Predictor.Map, s.Self.X, s.Self.Y); placed = true; }
            bool wasAlive = Predictor.Alive;
            Predictor.OnSnapshot(s);
            if (!wasAlive && Predictor.Alive) Predictor.Reset(Predictor.Map, s.Self.X, s.Self.Y); // respawn: no smoothing
            Interp.Add(s);
            SyncMines(s);
            for (int i = 0; i < pickupObjs.Length; i++) if (pickupObjs[i] != null) pickupObjs[i].SetActive((s.Pickups & (1u << i)) != 0);
            if (SnapshotReceived != null) SnapshotReceived(s);
        }

        void SyncMines(Snapshot s)
        {
            var seen = new HashSet<byte>();
            foreach (var m in s.Mines)
            {
                seen.Add(m.Id);
                GameObject go;
                if (!mines.TryGetValue(m.Id, out go) && minePrefab != null)
                {
                    go = Instantiate(minePrefab, transform);
                    mines[m.Id] = go;
                }
                if (go != null)
                {
                    go.transform.position = ToUnity(m.X / 10f, m.Y / 10f);
                    go.transform.localScale = Vector3.one * (m.Armed != 0 ? 1.2f : 0.8f);
                }
            }
            var gone = new List<byte>();
            foreach (var kv in mines) if (!seen.Contains(kv.Key)) gone.Add(kv.Key);
            foreach (var id in gone) { if (mines[id] != null) Destroy(mines[id]); mines.Remove(id); }
        }

        void HandleEvents(uint tick, GameEvent[] events)
        {
            var net = NetClient.Instance;
            foreach (var e in events)
            {
                if (e.Kind == EventKind.Shot) SpawnBullet(e);
                SpawnEventFx(e);
                bool involvesMe = (e.Kind == EventKind.Hit || e.Kind == EventKind.Kill)
                    ? (e.Pid == net.MyPid || e.Target == net.MyPid) : e.Pid == net.MyPid;
                if (AudioManager.Instance != null) AudioManager.Instance.PlayGameEvent(e, ToUnity(e.X, e.Y), involvesMe);
                if (EventReceived != null) EventReceived(e);
            }
        }

        /// <summary>Our own shot plays and spawns instantly (prediction); the server's echo of it is skipped.</summary>
        public void OnLocalFire()
        {
            if (Start == null || Start.rules == null || !Predictor.Alive || Time.time - lastShotAt < 0.12f) return;
            if (Latest != null && Latest.Self.Ammo == 0) return;
            lastShotAt = Time.time;
            Vector3 cam = Camera.main != null ? Camera.main.ScreenToWorldPoint(Input.mousePosition) : Vector3.zero;
            Vector3 me = ToUnity(Predictor.X, Predictor.Y);
            float ang = Mathf.Atan2(cam.y - me.y, cam.x - me.x);
            SpawnBulletAt(me, ang, 0);
            if (AudioManager.Instance != null) AudioManager.Instance.Play(Sfx.Shoot, me, false);
        }

        void SpawnBullet(GameEvent e)
        {
            if (e.Pid == NetClient.Instance.MyPid) return; // already shown by OnLocalFire
            float lag = Mathf.Max(0, (float)(NetClient.Instance.ServerNowMs - Interp.NewestTime) / 1000f);
            SpawnBulletAt(ToUnity(e.X, e.Y), e.Ang, Mathf.Min(lag, 0.25f));
        }

        /// <summary>Same test as the server's inObstacle, on a Unity-space point.</summary>
        bool InObstacle(Vector3 p)
        {
            if (Start == null || Start.map == null) return false;
            float x = p.x / worldScale + Start.map.w / 2f, y = p.y / worldScale + Start.map.h / 2f;
            if (x < 0 || y < 0 || x > Start.map.w || y > Start.map.h) return true; // out of the arena
            if (Start.map.obstacles == null) return false;
            foreach (var o in Start.map.obstacles)
            {
                if (o.shape == "circle")
                {
                    float dx = x - o.x, dy = y - o.y;
                    if (dx * dx + dy * dy < o.r * o.r) return true;
                }
                else if (x >= o.x && x <= o.x + o.w && y >= o.y && y <= o.y + o.h) return true;
            }
            return false;
        }

        void SpawnBulletAt(Vector3 pos, float ang, float lagSeconds)
        {
            if (bulletPrefab == null || Start == null) return;
            var go = Instantiate(bulletPrefab, transform);
            var b = go.GetComponent<BulletView>() ?? go.AddComponent<BulletView>();
            b.Init(pos, ang, Start.rules.bulletSpeed * worldScale, Start.rules.bulletLife, lagSeconds, InObstacle);
        }

        void Update()
        {
            if (!InMatch || Start == null) return;
            Predictor.Tick(Time.deltaTime);
            if (localShip != null)
            {
                localShip.position = ToUnity(Predictor.X, Predictor.Y);
                if (Camera.main != null)
                {
                    Vector3 m = Camera.main.ScreenToWorldPoint(Input.mousePosition);
                    float a = Mathf.Atan2(m.y - localShip.position.y, m.x - localShip.position.x);
                    localShip.rotation = Quaternion.Euler(0, 0, a * Mathf.Rad2Deg);
                    }
                    if (Latest != null)
                    {
                        byte fl = Latest.Self.Flags;
                        localShip.gameObject.SetActive(Predictor.Alive);
                        Badge(localShip, "Shield", (fl & Flags.Shield) != 0, new Color(0.13f, 0.83f, 0.93f), 0.55f);
                        Badge(localShip, "Overdrive", (fl & Flags.Overdrive) != 0, new Color(1f, 0.6f, 0.1f), 0.42f);
                        Badge(localShip, "MineHeld", (fl & Flags.Mine) != 0, new Color(1f, 0.3f, 0.7f), 0.2f);
                        Badge(localShip, "SpawnProt", (fl & Flags.SpawnProt) != 0, Color.white, 0.65f);
                }
            }

            if (ShowGhost && ghostPrefab != null)
            {
                if (ghost == null) ghost = Instantiate(ghostPrefab, transform);
                ghost.SetActive(true);
                ghost.transform.position = ToUnity(Predictor.Authoritative.X, Predictor.Authoritative.Y);
            }
            else if (ghost != null) ghost.SetActive(false);

            // remote ships: render time = estimated server time - interpolation delay
            double renderT = NetClient.Instance.ServerNowMs - Interp.DelayMs;
            var seen = new HashSet<byte>();
            if (Latest != null)
                foreach (var p in Latest.Players)
                {
                    seen.Add(p.Pid);
                    var smp = Interp.Sample(renderT, p.Pid);
                    Transform t;
                    if (!remotes.TryGetValue(p.Pid, out t) && remoteShipPrefab != null)
                    {
                        t = Instantiate(remoteShipPrefab, transform).transform;
                        remotes[p.Pid] = t;
                        var shipCol = IsTeams ? TeamColor(TeamOf(p.Pid)) : PlayerColors.Ship(p.Pid);
                        foreach (var sr in t.GetComponentsInChildren<SpriteRenderer>()) sr.color = shipCol;
                    }
                    if (t == null) continue;
                    t.gameObject.SetActive(smp.Valid && smp.Alive);
                    if (!smp.Valid) continue;
                    t.position = ToUnity(smp.X, smp.Y);
                    t.rotation = Quaternion.Euler(0, 0, smp.Ang * Mathf.Rad2Deg);
                    Badge(t, "Shield", (smp.Flags & Flags.Shield) != 0, new Color(0.13f, 0.83f, 0.93f), 0.55f);
                    Badge(t, "Overdrive", (smp.Flags & Flags.Overdrive) != 0, new Color(1f, 0.6f, 0.1f), 0.42f);
                    Badge(t, "SpawnProt", (smp.Flags & Flags.SpawnProt) != 0, Color.white, 0.65f);
                }
            var gone = new List<byte>();
            foreach (var kv in remotes) if (!seen.Contains(kv.Key)) gone.Add(kv.Key);
            foreach (var id in gone) { if (remotes[id] != null) Destroy(remotes[id].gameObject); remotes.Remove(id); }

            UpdateTags();
            UpdateHill();
            if (stormLine != null && Latest != null) SetCircle(stormLine, Start.rules.stormCenterX, Start.rules.stormCenterY, Latest.StormRadius);
            if (stormRing != null && Latest != null)
            {
                stormRing.position = ToUnity(Start.rules.stormCenterX, Start.rules.stormCenterY);
                float d = Latest.StormRadius * 2f * worldScale;
                stormRing.localScale = new Vector3(d, d, 1);
            }
        }

        /// <summary>Position a remote ship should be drawn at (for name tags and the minimap).</summary>
        public Vector3? RemotePosition(byte pid)
        {
            Transform t;
            return remotes.TryGetValue(pid, out t) && t != null ? (Vector3?)t.position : null;
        }
    }
}
