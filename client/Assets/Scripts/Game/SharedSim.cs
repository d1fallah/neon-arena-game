// Movement simulation shared bit for bit with the server (server/internal/game/sim.go).
// The client runs it for prediction; the server runs it for real. If the two ever disagree the
// player sees rubber-banding, so keep this file a line-by-line port of sim.go:
//   * float (32 bit) only, every product wrapped in an explicit (float) cast so no compiler can fuse
//     multiply-add differently from Go;
//   * no trig; only + - * / and Math.Sqrt (correctly rounded, like Go's math.Sqrt);
//   * the order of operations, the tie-breaks and the obstacle order are the same as in Go.
// tools/cscheck replays a recorded input trace from Go and compares positions bit by bit.
using System;
using NeonArena.Net;

namespace NeonArena.Game
{
    /// <summary>The part of a ship the movement simulation reads and writes (mirrors the "self" snapshot block).</summary>
    public struct Body
    {
        public float X, Y;
        public byte DashLeft;
        public ushort DashCd;
        public byte MoveDir;

        public static Body FromSelf(SelfState s)
        {
            return new Body { X = s.X, Y = s.Y, DashLeft = s.DashLeft, DashCd = s.DashCd, MoveDir = s.MoveDir };
        }
    }

    /// <summary>Arena geometry and movement numbers, filled from the match_start message.</summary>
    public class SimMap
    {
        public float W = 1600, H = 900;
        public Obstacle[] Obstacles = new Obstacle[0];
        public float ShipR = 16, MoveStep = 4, DashStep = 14;
        public int DashSteps = 8, DashCdSteps = 180;

        public static SimMap From(MatchStart m)
        {
            var s = new SimMap();
            if (m.map != null) { s.W = m.map.w; s.H = m.map.h; s.Obstacles = m.map.obstacles ?? s.Obstacles; }
            if (m.rules != null)
            {
                s.ShipR = m.rules.shipRadius; s.MoveStep = m.rules.moveStep; s.DashStep = m.rules.dashStep;
                s.DashSteps = m.rules.dashSteps; s.DashCdSteps = m.rules.dashCooldownSteps;
            }
            return s;
        }
    }

    public static class SharedSim
    {
        const float Shape45 = 0.70710678f; // 1/sqrt(2)

        static void DirOf(byte n, out float dx, out float dy)
        {
            dx = 0; dy = 0;
            if ((n & Buttons.Right) != 0) dx++;
            if ((n & Buttons.Left) != 0) dx--;
            if ((n & Buttons.Up) != 0) dy++;
            if ((n & Buttons.Down) != 0) dy--;
        }

        static float Sqrt32(float x) { return (float)Math.Sqrt((double)x); }

        static float Clamp(float v, float lo, float hi)
        {
            if (v < lo) return lo;
            if (v > hi) return hi;
            return v;
        }

        /// <summary>Advances the body by one 1/60 s input step. Returns true on the step a dash starts.</summary>
        public static bool Step(ref Body b, byte buttons, SimMap m)
        {
            bool dashStarted = false;
            byte n = (byte)(buttons & 15);
            if (n != 0) b.MoveDir = n;
            if (b.DashCd > 0) b.DashCd--;
            if ((buttons & Buttons.Dash) != 0 && b.DashCd == 0 && b.DashLeft == 0)
            {
                float ddx, ddy;
                DirOf(b.MoveDir, out ddx, out ddy);
                if (ddx != 0 || ddy != 0)
                {
                    b.DashLeft = (byte)m.DashSteps;
                    b.DashCd = (ushort)m.DashCdSteps;
                    dashStarted = true;
                }
            }
            float dx, dy, speed;
            if (b.DashLeft > 0)
            {
                DirOf(b.MoveDir, out dx, out dy);
                speed = m.DashStep;
                b.DashLeft--;
            }
            else
            {
                DirOf((byte)(buttons & 15), out dx, out dy);
                speed = m.MoveStep;
            }
            if (dx == 0 && dy == 0) return dashStarted;
            float vx = (float)(dx * speed), vy = (float)(dy * speed);
            if (dx != 0 && dy != 0)
            {
                vx = (float)(vx * Shape45);
                vy = (float)(vy * Shape45);
            }
            b.X = (float)(b.X + vx);
            Resolve(ref b, m);
            b.Y = (float)(b.Y + vy);
            Resolve(ref b, m);
            return dashStarted;
        }

        /// <summary>Pushes the ship out of the arena edge and the obstacles.</summary>
        static void Resolve(ref Body b, SimMap m)
        {
            float r = m.ShipR;
            b.X = Clamp(b.X, r, (float)(m.W - r));
            b.Y = Clamp(b.Y, r, (float)(m.H - r));
            for (int i = 0; i < m.Obstacles.Length; i++)
            {
                Obstacle o = m.Obstacles[i];
                if (o.shape == "circle")
                {
                    float cx = (float)(b.X - o.x), cy = (float)(b.Y - o.y);
                    float d2 = (float)(cx * cx) + (float)(cy * cy);
                    float minR = (float)(o.r + r);
                    if (d2 < (float)(minR * minR))
                    {
                        if (d2 == 0) b.X = (float)(o.x + minR);
                        else
                        {
                            float d = Sqrt32(d2);
                            b.X = (float)(o.x + (float)((float)(cx / d) * minR));
                            b.Y = (float)(o.y + (float)((float)(cy / d) * minR));
                        }
                    }
                    continue;
                }
                // rect: closest point to the ship centre
                float px = Clamp(b.X, o.x, (float)(o.x + o.w));
                float py = Clamp(b.Y, o.y, (float)(o.y + o.h));
                float dx = (float)(b.X - px), dy = (float)(b.Y - py);
                float dd = (float)(dx * dx) + (float)(dy * dy);
                if (dd == 0)
                {
                    float left = (float)(b.X - o.x), right = (float)((o.x + o.w) - b.X);
                    float down = (float)(b.Y - o.y), up = (float)((o.y + o.h) - b.Y);
                    float mn = left;
                    int side = 0;
                    if (right < mn) { mn = right; side = 1; }
                    if (down < mn) { mn = down; side = 2; }
                    if (up < mn) { side = 3; }
                    switch (side)
                    {
                        case 0: b.X = (float)(o.x - r); break;
                        case 1: b.X = (float)((o.x + o.w) + r); break;
                        case 2: b.Y = (float)(o.y - r); break;
                        default: b.Y = (float)((o.y + o.h) + r); break;
                    }
                }
                else if (dd < (float)(r * r))
                {
                    float d = Sqrt32(dd);
                    b.X = (float)(px + (float)((float)(dx / d) * r));
                    b.Y = (float)(py + (float)((float)(dy / d) * r));
                }
            }
            b.X = Clamp(b.X, r, (float)(m.W - r));
            b.Y = Clamp(b.Y, r, (float)(m.H - r));
        }
    }
}
