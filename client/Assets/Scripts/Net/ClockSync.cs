// Estimates the server clock from ping/pong pairs (docs/protocol.md section 8).
//   rtt    = localNow - t              (t is our own clock when the ping left)
//   offset = serverTime + rtt/2 - localNow
// The sample with the lowest RTT is the least disturbed by queueing, so it gives the best offset.
using System.Collections.Generic;

namespace NeonArena.Net
{
    public class ClockSync
    {
        struct Sample { public double At, Rtt, Offset; }

        readonly List<Sample> samples = new List<Sample>();
        public double OffsetMs { get; private set; }
        public bool Synced { get; private set; }
        /// <summary>RTT of the sample the current offset came from.</summary>
        public double BestRttMs { get; private set; }

        /// <summary>Coarse first estimate from the welcome message (one-way delay unknown).</summary>
        public void Seed(double localNowMs, double serverTimeMs)
        {
            if (Synced) return;
            OffsetMs = serverTimeMs - localNowMs;
            Synced = true;
        }

        public void AddSample(double localNowMs, double rttMs, double serverTimeMs)
        {
            if (rttMs < 0 || rttMs > 10000) return;
            samples.Add(new Sample { At = localNowMs, Rtt = rttMs, Offset = serverTimeMs + rttMs / 2 - localNowMs });
            samples.RemoveAll(s => localNowMs - s.At > 20000);
            if (samples.Count > 12) samples.RemoveAt(0);
            Sample best = samples[0];
            foreach (var s in samples) if (s.Rtt < best.Rtt) best = s;
            OffsetMs = best.Offset;
            BestRttMs = best.Rtt;
            Synced = true;
        }

        public double ServerNow(double localNowMs) { return localNowMs + OffsetMs; }
    }
}
