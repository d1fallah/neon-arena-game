// In-match HUD: health, ammo, dash cooldown, timer, scoreboard (hold Tab), kill feed, streak banners,
// storm edge glow. Reads the latest snapshot and the server events from MatchView. All text is plain.
using System.Collections.Generic;
using System.Text;
using NeonArena.Game;
using NeonArena.Net;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace NeonArena.UI
{
    public class HudController : MonoBehaviour
    {
        public MatchView match;
        public Slider healthBar;
        public TMP_Text healthText, ammoText, timerText, scoreText, killFeedText, bannerText, countdownText;
        public Image dashBar;                 // fillAmount 1 = ready
        public GameObject scoreboardPanel;    // shown while Tab is held
        public TMP_Text scoreboardText;
        public TMP_Text powerText;            // active power-ups and the storm warning (optional)
        public Image stormEdge;               // full-screen red vignette; alpha rises when outside the storm
        public float bannerSeconds = 1.6f;

        readonly Dictionary<int, string> names = new Dictionary<int, string>();
        readonly Dictionary<int, int> scores = new Dictionary<int, int>();
        readonly List<string> feed = new List<string>();
        float bannerUntil;

        void Start()
        {
            foreach (var t in new TMP_Text[] { healthText, ammoText, timerText, scoreText, killFeedText, bannerText, countdownText, scoreboardText, powerText })
                if (t != null) t.richText = false;
            NetClient.Instance.OnPlayerList += l =>
            {
                foreach (var p in l.players) names[p.pid] = p.name;
            };
            match.SnapshotReceived += OnSnapshot;
            match.EventReceived += OnEvent;
            match.MatchStarted += _ => { feed.Clear(); scores.Clear(); if (killFeedText != null) killFeedText.text = ""; };
            if (bannerText != null) bannerText.text = "";
            if (scoreboardPanel != null) scoreboardPanel.SetActive(false);
        }

        string Name(int pid) { string n; return names.TryGetValue(pid, out n) ? n : "P" + pid; }

        void OnSnapshot(Snapshot s)
        {
            int maxHp = match.Start != null && match.Start.rules != null ? match.Start.rules.maxHp : 100;
            int maxAmmo = match.Start != null && match.Start.rules != null ? match.Start.rules.maxAmmo : 24;
            if (healthBar != null) healthBar.value = s.Self.Hp / (float)maxHp;
            if (healthText != null) healthText.text = s.Self.Hp.ToString();
            if (ammoText != null) ammoText.text = s.Self.Ammo + "/" + maxAmmo;
            if (dashBar != null)
            {
                int cdMax = match.Start != null && match.Start.rules != null ? match.Start.rules.dashCooldownSteps : 180;
                dashBar.fillAmount = 1f - Mathf.Clamp01(s.Self.DashCd / (float)cdMax);
            }
            if (timerText != null) timerText.text = (s.Clock / 60) + ":" + (s.Clock % 60).ToString("00");
            if (countdownText != null)
            {
                bool cd = s.Phase == Phase.Countdown;
                countdownText.gameObject.SetActive(cd);
                if (cd) countdownText.text = s.Clock.ToString();
            }
            if (stormEdge != null)
            {
                float dx = s.Self.X - match.Start.rules.stormCenterX, dy = s.Self.Y - match.Start.rules.stormCenterY;
                float dist = Mathf.Sqrt(dx * dx + dy * dy);
                float over = dist - s.StormRadius;               // > 0: outside the safe circle
                float a = Mathf.Clamp01((over + 120f) / 240f) * 0.6f; // starts glowing 120 units before the edge
                var c = stormEdge.color; c.a = a; stormEdge.color = c;
            }
            scores[match.Start != null ? NetClient.Instance.MyPid : 0] = s.Self.Score;
            if (powerText != null)
            {
                var pt = new StringBuilder();
                byte fl = s.Self.Flags;
                if ((fl & Flags.Shield) != 0) pt.Append("SHIELD ").Append((s.Self.ShieldDs / 10f).ToString("0.0")).Append("s   ");
                if ((fl & Flags.Overdrive) != 0) pt.Append("OVERDRIVE ").Append((s.Self.OverdriveDs / 10f).ToString("0.0")).Append("s   ");
                if ((fl & Flags.Mine) != 0) pt.Append("MINE READY [E]   ");
                if ((fl & Flags.SpawnProt) != 0) pt.Append("PROTECTED   ");
                if (match.Start != null && match.Start.rules != null && s.Phase == Phase.Playing && (fl & Flags.Alive) != 0)
                {
                    float dx = s.Self.X - match.Start.rules.stormCenterX, dy = s.Self.Y - match.Start.rules.stormCenterY;
                    if (Mathf.Sqrt(dx * dx + dy * dy) > s.StormRadius) pt.Append("\nOUTSIDE THE STORM - TAKING DAMAGE");
                }
                powerText.text = pt.ToString();
            }
            foreach (var p in s.Players) scores[p.Pid] = p.Score;
            if (scoreText != null) scoreText.text = ScoreLine(s);
        }

        // Mode-aware score line under the timer.
        string ScoreLine(Snapshot s)
        {
            int target = match.Start != null && match.Start.rules != null ? match.Start.rules.winScore : 20;
            if (match.IsTeams)
            {
                int a = 0, b = 0;
                foreach (var kv in scores) { int t = match.TeamOf(kv.Key); if (t == 0) a += kv.Value; else if (t == 1) b += kv.Value; }
                return "CYAN " + a + "  -  " + b + " PINK   (first to " + target + ")";
            }
            if (match.IsKoTH) return "HILL  " + s.Self.Score + " / " + target + "   (hold the ring alone)";
            return s.Self.Score + " / " + target;
        }

        void OnEvent(GameEvent e)
        {
            switch (e.Kind)
            {
                case EventKind.Kill:
                {
                    string killer = e.Pid == Wire.NoPlayer ? (e.A == 2 ? "the storm" : "the arena") : Name(e.Pid);
                    string how = e.A == 1 ? " [mine] " : " > ";
                    AddFeed(killer + how + Name(e.Target));
                    break;
                }
                case EventKind.Streak:
                    Banner(Name(e.Pid) + (e.A >= 4 ? ": RAMPAGE" : e.A == 3 ? ": TRIPLE KILL" : ": DOUBLE KILL"));
                    break;
                case EventKind.Bounty:
                    if (e.Target == Wire.NoPlayer) Banner("Bounty on " + Name(e.Pid) + ": " + e.A);
                    break;
                case EventKind.StormWarning: Banner("Storm closing in " + (e.Ms / 1000) + " s"); break;
                case EventKind.Roulette:
                {
                    bool bomb = (e.A & 0x8000) != 0;      // Lag Bomb sets bit 15; Lag Roulette does not
                    uint ms = e.A & 0x7FFF;
                    if (ms == 0) break;                    // the lag ended: nothing to announce
                    Banner((bomb ? "LAG BOMB: " : "LAG ROULETTE: ") + Name(e.Pid) + " +" + ms + " ms");
                    break;
                }
            }
        }

        void AddFeed(string line)
        {
            feed.Add(line);
            if (feed.Count > 5) feed.RemoveAt(0);
            if (killFeedText != null) killFeedText.text = string.Join("\n", feed.ToArray());
        }

        void Banner(string text)
        {
            if (bannerText == null) return;
            bannerText.text = text;
            bannerUntil = Time.time + bannerSeconds;
        }

        void Update()
        {
            if (bannerText != null && bannerText.text.Length > 0 && Time.time > bannerUntil) bannerText.text = "";
            bool tab = Input.GetKey(KeyCode.Tab);
            if (scoreboardPanel != null) scoreboardPanel.SetActive(tab);
            if (tab && scoreboardText != null)
            {
                var rows = new List<KeyValuePair<int, int>>(scores);
                rows.Sort((a, b) => b.Value.CompareTo(a.Value));
                var sb = new StringBuilder();
                foreach (var r in rows) sb.Append(Name(r.Key)).Append("  ").Append(r.Value).Append('\n');
                scoreboardText.text = sb.ToString();
            }
        }
    }
}
