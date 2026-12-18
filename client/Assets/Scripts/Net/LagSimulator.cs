// Network lag simulator for the demo (network panel). It sits between the socket and the game in
// both directions and delays every message by `DelayMs` plus random jitter, but never reorders:
// delivery time = max(previous delivery, now + delay + jitter). Reordering would corrupt the delta
// snapshot stream, and TCP (what a real WebSocket is) never reorders either.
using System;
using System.Collections.Generic;

namespace NeonArena.Net
{
    public class LagSimulator
    {
        struct Item { public double Due; public byte[] Data; public bool Text; }

        public float DelayMs;   // one-way delay added by this instance
        public float JitterMs;  // uniform +-JitterMs around the delay
        readonly Queue<Item> queue = new Queue<Item>();
        readonly Random rng = new Random();
        double lastDue;

        public int Queued { get { return queue.Count; } }

        /// <summary>True when a message may skip the queue (no lag configured and nothing waiting).</summary>
        public bool Bypass { get { return DelayMs <= 0 && JitterMs <= 0 && queue.Count == 0; } }

        public void Enqueue(byte[] data, bool text, double nowMs)
        {
            double j = JitterMs > 0 ? (rng.NextDouble() * 2 - 1) * JitterMs : 0;
            double due = Math.Max(nowMs + DelayMs + j, Math.Max(lastDue, nowMs));
            lastDue = due;
            queue.Enqueue(new Item { Due = due, Data = data, Text = text });
        }

        /// <summary>Delivers everything that is due, in order.</summary>
        public void Pump(double nowMs, Action<byte[], bool> deliver)
        {
            while (queue.Count > 0 && queue.Peek().Due <= nowMs)
            {
                var it = queue.Dequeue();
                deliver(it.Data, it.Text);
            }
        }

        public void Clear() { queue.Clear(); lastDue = 0; }
    }
}
