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
        public Transform stormRing;          // optional: scaled to the storm diameter

        [Header("World to Unity scale: 1 server unit = this many Unity units")]
        public float worldScale = 0.02f;

        public readonly Predictor Predictor = new Predictor();
        public readonly InterpolationBuffer Interp = new InterpolationBuffer();
        public MatchStart Start { get; private set; }
        public Snapshot Latest { get; private set; }
        public bool InMatch { get; private set; }
        public bool ShowGhost;               // network panel toggle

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

        void OnEnable()
        {
            var n = NetClient.Instance;
            if (n == null) return;
            n.OnMatchStart += HandleMatchStart;
            n.OnMatchEnd += HandleMatchEnd;
            n.OnSnapshot += HandleSnapshot;
            n.OnEvents += HandleEvents;
            n.InterpolationDelayMs = Interp.DelayMs;
        }

        void OnDisable()
        {
            var n = NetClient.Instance;
            if (n == null) return;
            n.OnMatchStart -= HandleMatchStart;
            n.OnMatchEnd -= HandleMatchEnd;
            n.OnSnapshot -= HandleSnapshot;
            n.OnEvents -= HandleEvents;
        }

        void HandleMatchStart(MatchStart m)
        {
            Start = m;
            Interp.Clear();
            Predictor.Map = SimMap.From(m);
            placed = false;
            InMatch = true;
            ClearWorld();
            if (MatchStarted != null) MatchStarted(m);
        }

        void HandleMatchEnd(MatchEnd e)
        {
            InMatch = false;
            if (MatchEnded != null) MatchEnded(e);
        }

        void ClearWorld()
        {
            foreach (var t in remotes.Values) if (t != null) Destroy(t.gameObject);
            foreach (var g in mines.Values) if (g != null) Destroy(g);
            remotes.Clear(); mines.Clear();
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

        void SpawnBulletAt(Vector3 pos, float ang, float lagSeconds)
        {
            if (bulletPrefab == null || Start == null) return;
            var go = Instantiate(bulletPrefab, transform);
            var b = go.GetComponent<BulletView>() ?? go.AddComponent<BulletView>();
            b.Init(pos, ang, Start.rules.bulletSpeed * worldScale, Start.rules.bulletLife, lagSeconds);
        }

        void Update()
        {
            if (!InMatch || Start == null) return;
            Predictor.Tick(Time.deltaTime);
            if (localShip != null) localShip.position = ToUnity(Predictor.X, Predictor.Y);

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
                    }
                    if (t == null) continue;
                    t.gameObject.SetActive(smp.Valid && smp.Alive);
                    if (!smp.Valid) continue;
                    t.position = ToUnity(smp.X, smp.Y);
                    t.rotation = Quaternion.Euler(0, 0, smp.Ang * Mathf.Rad2Deg);
                }
            var gone = new List<byte>();
            foreach (var kv in remotes) if (!seen.Contains(kv.Key)) gone.Add(kv.Key);
            foreach (var id in gone) { if (remotes[id] != null) Destroy(remotes[id].gameObject); remotes.Remove(id); }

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
