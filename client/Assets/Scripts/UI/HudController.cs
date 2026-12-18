// In-match HUD (design "Main"): room panel, timer + mode line, streak banner, kill feed rows, leaderboard,
// hull / pulse / dash panel, power and storm chips, storm edge glow. Reads the latest snapshot and the
// server events from MatchView. Every name is plain text (rich text off), coloured per player.
using System;
using System.Collections.Generic;
using NeonArena.Game;
using NeonArena.Net;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace NeonArena.UI
{
    [Serializable] public class KillRow { public GameObject root; public Image bg; public TMP_Text killer, victim; public Image icon; }
    [Serializable] public class LeaderRow { public GameObject root; public TMP_Text name, score; }

    public class HudController : MonoBehaviour
    {
        public MatchView match;

        [Header("Top left: room panel")]
        public TMP_Text roomCodeText, playersText;

        [Header("Top centre")]
        public TMP_Text timerText, modeText, bannerText, bannerSubText, countdownText;

        [Header("Top right")]
        public KillRow[] killRows;
        public Sprite feedSprite, feedOldestSprite;
        public GameObject leaderPanel;
        public LeaderRow[] leaderRows;

        [Header("Bottom left: hull / pulse / dash")]
        public Slider healthBar;
        public TMP_Text healthText, ammoText, dashText;

        [Header("Bottom centre: chips")]
        public GameObject powerChip, stormChip;
        public TMP_Text powerChipText, stormChipText;

        public Image stormEdge;               // full-screen red vignette; alpha rises near / outside the storm edge
        public float bannerSeconds = 1.8f, feedSeconds = 10f;

        // The server shrinks the storm at these match seconds (internal/game/match.go stormStarts).
        static readonly int[] stormStarts = { 60, 120, 180, 240 };

        struct Feed { public int killer, victim; public bool env; public string envText; public bool mine; public float at; }
        readonly List<Feed> feed = new List<Feed>();
        readonly Dictionary<int, int> scores = new Dictionary<int, int>();
        float bannerUntil;
        string room = "----";

        void Start()
        {
            foreach (var t in new TMP_Text[] { roomCodeText, playersText, timerText, modeText, bannerText, bannerSubText, countdownText,
                                               healthText, ammoText, dashText, powerChipText, stormChipText })
                if (t != null) t.richText = false;
            foreach (var r in killRows) { r.killer.richText = false; r.victim.richText = false; }
            foreach (var r in leaderRows) { r.name.richText = false; r.score.richText = false; }

            var net = NetClient.Instance;
            net.OnRoomCreated += r => { room = r.room; if (roomCodeText != null) roomCodeText.text = room; };
            net.OnRoomJoined += r => { room = r.room; if (roomCodeText != null) roomCodeText.text = room; };
            net.OnPlayerList += l =>
            {
                PlayerColors.Register(l, net.MyPid);
                if (playersText != null) playersText.text = l.players.Length + " / " + (l.max > 0 ? l.max : 8) + " players";
            };
            match.SnapshotReceived += OnSnapshot;
            match.EventReceived += OnEvent;
            match.MatchStarted += _ => { feed.Clear(); scores.Clear(); RefreshFeed(); };
            if (roomCodeText != null) roomCodeText.text = room;
            if (bannerText != null) bannerText.text = "";
            if (bannerSubText != null) bannerSubText.text = "";
            RefreshFeed();
        }

        void OnSnapshot(Snapshot s)
        {
            var rules = match.Start != null ? match.Start.rules : null;
            int maxHp = rules != null ? rules.maxHp : 100;
            int maxAmmo = rules != null ? rules.maxAmmo : 24;
            if (healthBar != null) healthBar.value = s.Self.Hp / (float)maxHp;
            if (healthText != null) healthText.text = s.Self.Hp + " / " + maxHp;
            if (ammoText != null) ammoText.text = s.Self.Ammo + " / " + maxAmmo;
            if (dashText != null)
            {
                bool ready = s.Self.DashCd == 0;
                dashText.text = ready ? "READY" : (s.Self.DashCd / 60f).ToString("0.0") + "s";
                dashText.color = ready ? new Color32(0xa3, 0xe6, 0x35, 255) : new Color32(0xe6, 0xe9, 0xf5, 255);
            }
            if (timerText != null) timerText.text = (s.Clock / 60).ToString("00") + ":" + (s.Clock % 60).ToString("00");
            if (countdownText != null)
            {
                bool cd = s.Phase == Phase.Countdown;
                countdownText.gameObject.SetActive(cd);
                if (cd) countdownText.text = s.Clock.ToString();
            }

            bool outside = false;
            if (stormEdge != null && rules != null)
            {
                float dx = s.Self.X - rules.stormCenterX, dy = s.Self.Y - rules.stormCenterY;
                float over = Mathf.Sqrt(dx * dx + dy * dy) - s.StormRadius;     // > 0: outside the safe circle
                outside = over > 0 && s.Phase == Phase.Playing && (s.Self.Flags & Flags.Alive) != 0 && !match.IsKoTH;
                var c = stormEdge.color; c.a = match.IsKoTH ? 0f : Mathf.Clamp01((over + 120f) / 240f) * 0.6f; stormEdge.color = c;
            }

            // power chip: whatever is active right now
            if (powerChip != null)
            {
                var parts = new List<string>();
                byte fl = s.Self.Flags;
                if ((fl & Flags.Shield) != 0) parts.Add("SHIELD " + (s.Self.ShieldDs / 10f).ToString("0.0") + "s");
                if ((fl & Flags.Overdrive) != 0) parts.Add("OVERDRIVE " + (s.Self.OverdriveDs / 10f).ToString("0.0") + "s");
                if ((fl & Flags.Mine) != 0) parts.Add("MINE READY [E]");
                if ((fl & Flags.SpawnProt) != 0 && parts.Count == 0) parts.Add("PROTECTED");
                powerChip.SetActive(parts.Count > 0);
                if (powerChipText != null) powerChipText.text = string.Join("   ", parts.ToArray());
            }
            // storm chip: warning countdown to the next shrink, or "outside" when taking damage
            if (stormChip != null)
            {
                string txt = null;
                if (outside) txt = "OUTSIDE THE STORM - TAKING DAMAGE";
                else if (!match.IsKoTH && rules != null && s.Phase == Phase.Playing)
                {
                    int elapsed = rules.timeLimit - s.Clock;
                    foreach (int at in stormStarts)
                        if (at > elapsed) { int left = at - elapsed; txt = "STORM closes in " + (left / 60) + ":" + (left % 60).ToString("00"); break; }
                }
                stormChip.SetActive(txt != null);
                if (stormChipText != null && txt != null) stormChipText.text = txt;
            }

            scores[net().MyPid] = s.Self.Score;
            foreach (var p in s.Players) scores[p.Pid] = p.Score;
            if (modeText != null) modeText.text = ModeLine(s);
            RefreshLeaderboard();
        }

        NetClient net() { return NetClient.Instance; }

        // Mode-aware line under the timer.
        string ModeLine(Snapshot s)
        {
            int target = match.Start != null && match.Start.rules != null ? match.Start.rules.winScore : 20;
            if (match.IsTeams)
            {
                int a = 0, b = 0;
                foreach (var kv in scores) { int t = match.TeamOf(kv.Key); if (t == 0) a += kv.Value; else if (t == 1) b += kv.Value; }
                return "TEAMS  .  CYAN " + a + " - " + b + " PINK  .  FIRST TO " + target;
            }
            if (match.IsKoTH) return "KING OF THE HILL  .  HILL " + s.Self.Score + " / " + target;
            if (match.Start != null && match.Start.mode == "lag_roulette") return "LAG ROULETTE  .  FIRST TO " + target;
            return "FREE-FOR-ALL  .  FIRST TO " + target;
        }

        void RefreshLeaderboard()
        {
            var rows = new List<KeyValuePair<int, int>>(scores);
            rows.Sort((a, b) => b.Value != a.Value ? b.Value.CompareTo(a.Value) : a.Key.CompareTo(b.Key));
            for (int i = 0; i < leaderRows.Length; i++)
            {
                bool has = i < rows.Count;
                leaderRows[i].root.SetActive(has);
                if (!has) continue;
                int pid = rows[i].Key;
                bool me = pid == net().MyPid;
                leaderRows[i].name.text = (i + 1) + "  " + PlayerColors.Display(pid);
                leaderRows[i].name.color = PlayerColors.Name(pid);
                leaderRows[i].name.fontStyle = me ? FontStyles.Bold : FontStyles.Normal;
                leaderRows[i].score.text = rows[i].Value.ToString();
            }
        }

        void OnEvent(GameEvent e)
        {
            switch (e.Kind)
            {
                case EventKind.Kill:
                {
                    bool env = e.Pid == Wire.NoPlayer;
                    feed.Add(new Feed { killer = e.Pid, victim = e.Target, env = env, envText = e.A == 2 ? "the storm" : "the arena", at = Time.time });
                    if (feed.Count > killRows.Length) feed.RemoveAt(0);
                    RefreshFeed();
                    break;
                }
                case EventKind.Streak:
                    Banner(e.A >= 4 ? "RAMPAGE" : e.A == 3 ? "TRIPLE KILL" : "DOUBLE KILL",
                           PlayerColors.Display(e.Pid) + "  .  streak x" + e.A);
                    break;
                case EventKind.Bounty:
                    if (e.Target == Wire.NoPlayer) Banner("BOUNTY", "on " + PlayerColors.Display(e.Pid) + "  .  +" + e.A);
                    else Banner("BOUNTY CLAIMED", PlayerColors.Display(e.Target) + "  .  +" + e.A);
                    break;
                case EventKind.StormWarning: Banner("STORM", "closing in " + (e.Ms / 1000) + " s"); break;
                case EventKind.Roulette:
                {
                    bool bomb = (e.A & 0x8000) != 0;      // Lag Bomb sets bit 15; Lag Roulette does not
                    uint ms = e.A & 0x7FFF;
                    if (ms == 0) break;                    // the lag ended: nothing to announce
                    Banner(bomb ? "LAG BOMB" : "LAG ROULETTE", PlayerColors.Display(e.Pid) + "  +" + ms + " ms");
                    break;
                }
            }
        }

        // Newest at the bottom; the top row (the oldest) is drawn dimmer, like the design.
        void RefreshFeed()
        {
            for (int i = 0; i < killRows.Length; i++)
            {
                var r = killRows[i];
                bool has = i < feed.Count;
                r.root.SetActive(has);
                if (!has) continue;
                var f = feed[i];
                r.killer.text = f.env ? f.envText : PlayerColors.Display(f.killer);
                r.killer.color = f.env ? new Color32(0x8b, 0x93, 0xb8, 255) : PlayerColors.Name(f.killer);
                r.victim.text = PlayerColors.Display(f.victim);
                r.victim.color = PlayerColors.Name(f.victim);
                bool oldest = i == 0 && feed.Count > 1;
                r.bg.sprite = oldest ? feedOldestSprite : feedSprite;
                var cg = r.root.GetComponent<CanvasGroup>();
                if (cg != null) cg.alpha = oldest ? 0.7f : 1f;
                LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)r.root.transform);
            }
        }

        void Banner(string title, string sub)
        {
            if (bannerText == null) return;
            bannerText.text = title;
            if (bannerSubText != null) bannerSubText.text = sub;
            bannerUntil = Time.time + bannerSeconds;
        }

        void Update()
        {
            if (bannerText != null && bannerText.text.Length > 0 && Time.time > bannerUntil)
            {
                bannerText.text = "";
                if (bannerSubText != null) bannerSubText.text = "";
            }
            if (feed.Count > 0 && Time.time - feed[0].at > feedSeconds) { feed.RemoveAt(0); RefreshFeed(); }
        }
    }
}
