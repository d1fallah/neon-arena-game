// Entity interpolation: remote ships are drawn `DelayMs` in the past (default 100 ms, roughly three
// snapshots at 30 Hz), so there are always two snapshots to blend between and network jitter
// shows up as slightly old positions instead of stutter.
using System;
using System.Collections.Generic;
using NeonArena.Net;

namespace NeonArena.Game
{
    public struct ShipSample
    {
        public bool Valid;
        public float X, Y, Ang; // world units, radians
        public byte Hp, Flags, Score;
        public bool Alive { get { return (Flags & NeonArena.Net.Flags.Alive) != 0; } }
    }

    public class InterpolationBuffer
    {
        struct Frame { public double T; public PlayerState[] Players; }

        public float DelayMs = 100f;
        /// <summary>Hold-last extrapolation limit when snapshots stop arriving.</summary>
        public float MaxExtrapolationMs = 100f;
        /// <summary>Position jumps larger than this are teleports (respawn): never blended.</summary>
        public float TeleportDistance = 300f;

        readonly List<Frame> frames = new List<Frame>();
        double lastT;
        uint lastRaw;
        bool any;

        public int Count { get { return frames.Count; } }
        public double NewestTime { get { return frames.Count > 0 ? frames[frames.Count - 1].T : 0; } }

        public void Clear() { frames.Clear(); any = false; }

        /// <summary>Adds a snapshot (server time <c>s.TimeMs</c>, which wraps at 2^32 ms).</summary>
        public void Add(Snapshot s)
        {
            double t = any ? lastT + (int)(s.TimeMs - lastRaw) : s.TimeMs;
            if (any && t <= lastT) return; // old or duplicate
            any = true; lastT = t; lastRaw = s.TimeMs;
            frames.Add(new Frame { T = t, Players = s.Players });
            if (frames.Count > 64) frames.RemoveAt(0);
        }

        static int Find(PlayerState[] a, byte pid)
        {
            for (int i = 0; i < a.Length; i++) if (a[i].Pid == pid) return i;
            return -1;
        }

        static float LerpAngle(float a, float b, float f)
        {
            double d = b - a;
            const double tau = 2 * Math.PI;
            d -= tau * Math.Floor((d + Math.PI) / tau); // shortest way round, in [-pi, pi)
            return (float)(a + d * f);
        }

        static ShipSample Of(PlayerState p)
        {
            return new ShipSample { Valid = true, X = p.WorldX, Y = p.WorldY, Ang = p.AngleRad, Hp = p.Hp, Flags = p.Flags, Score = p.Score };
        }

        /// <summary>Where ship <paramref name="pid"/> was at server time <paramref name="renderTimeMs"/>.</summary>
        public ShipSample Sample(double renderTimeMs, byte pid)
        {
            int n = frames.Count;
            if (n == 0) return default(ShipSample);
            // newest frame that has this pid, for hold/extrapolation
            if (renderTimeMs >= frames[n - 1].T)
            {
                int k = Find(frames[n - 1].Players, pid);
                if (k < 0) return default(ShipSample);
                ShipSample cur = Of(frames[n - 1].Players[k]);
                if (n >= 2 && cur.Alive)
                {
                    int k0 = Find(frames[n - 2].Players, pid);
                    double dt = frames[n - 1].T - frames[n - 2].T;
                    double over = Math.Min(renderTimeMs - frames[n - 1].T, MaxExtrapolationMs);
                    if (k0 >= 0 && dt > 0 && over > 0 && (frames[n - 2].Players[k0].Flags & NeonArena.Net.Flags.Alive) != 0)
                    {
                        PlayerState p0 = frames[n - 2].Players[k0];
                        float vx = (cur.X - p0.WorldX) / (float)dt, vy = (cur.Y - p0.WorldY) / (float)dt;
                        if (Math.Abs(vx * dt) < TeleportDistance && Math.Abs(vy * dt) < TeleportDistance)
                        {
                            cur.X += vx * (float)over; cur.Y += vy * (float)over;
                        }
                    }
                }
                return cur;
            }
            if (renderTimeMs <= frames[0].T)
            {
                int k = Find(frames[0].Players, pid);
                return k < 0 ? default(ShipSample) : Of(frames[0].Players[k]);
            }
            int i = 0;
            while (i + 1 < n && frames[i + 1].T <= renderTimeMs) i++;
            Frame a = frames[i], b = frames[i + 1];
            int ia = Find(a.Players, pid), ib = Find(b.Players, pid);
            if (ia < 0 && ib < 0) return default(ShipSample);
            if (ia < 0) return Of(b.Players[ib]);
            if (ib < 0) return Of(a.Players[ia]);
            ShipSample sa = Of(a.Players[ia]), sb = Of(b.Players[ib]);
            float dx = sb.X - sa.X, dy = sb.Y - sa.Y;
            if (!sa.Alive || !sb.Alive || dx * dx + dy * dy > TeleportDistance * TeleportDistance)
                return renderTimeMs - a.T < b.T - renderTimeMs ? sa : sb; // no blending across a death or respawn
            float f = (float)((renderTimeMs - a.T) / (b.T - a.T));
            return new ShipSample
            {
                Valid = true, X = sa.X + dx * f, Y = sa.Y + dy * f, Ang = LerpAngle(sa.Ang, sb.Ang, f),
                Hp = sb.Hp, Flags = sb.Flags, Score = sb.Score,
            };
        }
    }
}
