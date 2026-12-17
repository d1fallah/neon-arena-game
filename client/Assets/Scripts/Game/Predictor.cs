// Client-side prediction with server reconciliation.
//
//   1. Every 1/60 s the local ship is stepped with SharedSim immediately (no waiting for the network)
//      and the input is remembered as "pending" under its sequence number.
//   2. When a snapshot arrives it carries the exact server state of our ship and `ack`, the last input
//      the server applied. We drop pending inputs <= ack, start from the server state and replay the
//      rest. If the prediction was right the result equals where we already are; if not (a hit pushed
//      us, a lag spike dropped inputs) the ship is corrected.
//   3. The correction is not applied as a jump: the visual position keeps the old place and eases
//      toward the new one (SmoothTime), unless the error is huge (respawn), then it snaps.
//
// With Enabled = false the ship is drawn at the last server position, which shows the round-trip
// delay on screen: that is the network panel's prediction toggle, the demo of why prediction exists.
using System;
using System.Collections.Generic;
using NeonArena.Net;

namespace NeonArena.Game
{
    public class Predictor
    {
        struct Pending { public uint Seq; public byte Buttons; }

        public bool Enabled = true;
        public float SmoothTime = 0.10f;      // seconds for a correction to fade out
        public float SnapDistance = 80f;      // larger errors are applied at once (teleport/respawn)
        public SimMap Map = new SimMap();

        /// <summary>Last state received from the server (the "ghost" in the mockup).</summary>
        public Body Authoritative;
        public bool Alive = true;
        /// <summary>How many world units the last snapshot had to move the predicted ship (prediction error).</summary>
        public float LastError;
        public uint LastAck;
        public int PendingCount { get { return pending.Count; } }
        /// <summary>Next sequence number. Monotonic for the whole page lifetime (see protocol.md).</summary>
        public uint NextSeq { get { return nextSeq; } }

        Body body;
        float errX, errY;
        uint nextSeq = 1;
        readonly List<Pending> pending = new List<Pending>();

        public float X { get { return body.X + errX; } }
        public float Y { get { return body.Y + errY; } }
        public Body Current { get { return body; } }

        /// <summary>Start of a match (or respawn teleport): forget pending inputs, place the ship.</summary>
        public void Reset(SimMap map, float x, float y)
        {
            Map = map;
            pending.Clear();
            body = new Body { X = x, Y = y };
            Authoritative = body;
            errX = errY = 0;
            Alive = true;
        }

        /// <summary>
        /// Called once per 1/60 s input step. Returns the sequence number the input was sent under
        /// and whether this step started a dash (so the caller can play the sound immediately).
        /// </summary>
        public uint Apply(byte buttons, out bool dashStarted)
        {
            dashStarted = false;
            uint seq = nextSeq++;
            if (Enabled && Alive) dashStarted = SharedSim.Step(ref body, buttons, Map);
            pending.Add(new Pending { Seq = seq, Buttons = buttons });
            if (pending.Count > 600) pending.RemoveRange(0, pending.Count - 600); // 10 s: the connection is gone
            return seq;
        }

        public void OnSnapshot(Snapshot s)
        {
            Authoritative = Body.FromSelf(s.Self);
            Alive = (s.Self.Flags & Flags.Alive) != 0;
            LastAck = s.Ack;
            int drop = 0;
            while (drop < pending.Count && (int)(pending[drop].Seq - s.Ack) <= 0) drop++;
            if (drop > 0) pending.RemoveRange(0, drop);

            Body old = body;
            float oldRenderX = old.X + errX, oldRenderY = old.Y + errY;
            Body nb = Authoritative;
            if (Enabled && Alive)
                for (int i = 0; i < pending.Count; i++) SharedSim.Step(ref nb, pending[i].Buttons, Map);

            float ex = old.X - nb.X, ey = old.Y - nb.Y;
            LastError = (float)Math.Sqrt(ex * ex + ey * ey);
            body = nb;
            if (!Enabled) { errX = errY = 0; return; }
            errX = oldRenderX - nb.X;
            errY = oldRenderY - nb.Y;
            if (Math.Sqrt(errX * errX + errY * errY) > SnapDistance) errX = errY = 0;
        }

        /// <summary>Fades the visual correction out. Call every rendered frame.</summary>
        public void Tick(float dt)
        {
            if (errX == 0 && errY == 0) return;
            float k = (float)Math.Exp(-dt / Math.Max(0.001f, SmoothTime));
            errX *= k; errY *= k;
            if (Math.Abs(errX) < 0.01f && Math.Abs(errY) < 0.01f) errX = errY = 0;
        }
    }
}
