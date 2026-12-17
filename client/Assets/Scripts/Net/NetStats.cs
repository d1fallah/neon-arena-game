// Numbers for the in-game network panel: ping, jitter, snapshot rate, bandwidth, ping history.
using System;

namespace NeonArena.Net
{
    public class NetStats
    {
        public const int HistorySize = 30;

        public double PingMs { get; private set; } = -1;
        public double JitterMs { get; private set; }
        public double LastRttMs { get; private set; }
        /// <summary>Snapshots per second actually received (the server tick rate as the client sees it).</summary>
        public double TickHz { get; private set; }
        public double DownBytesPerSec { get; private set; }
        public double UpBytesPerSec { get; private set; }
        public long TotalDown { get; private set; }
        public long TotalUp { get; private set; }
        /// <summary>Last 30 one-second ping samples, oldest first (the graph).</summary>
        public readonly float[] PingHistory = new float[HistorySize];

        double windowStart = -1;
        long winDown, winUp, winSnaps;
        bool have;

        public void OnReceived(int bytes) { winDown += bytes; TotalDown += bytes; }
        public void OnSent(int bytes) { winUp += bytes; TotalUp += bytes; }
        public void OnSnapshot() { winSnaps++; }

        /// <summary>One round trip. Smoothed like the server: srtt += (rtt - srtt)/8, RFC 3550 jitter.</summary>
        public void OnRtt(double rttMs)
        {
            if (rttMs < 0 || rttMs > 60000) return;
            if (!have) { PingMs = rttMs; JitterMs = 0; have = true; }
            else
            {
                JitterMs += (Math.Abs(rttMs - LastRttMs) - JitterMs) / 16;
                PingMs += (rttMs - PingMs) / 8;
            }
            LastRttMs = rttMs;
        }

        /// <summary>Call every frame with a monotonic clock in seconds.</summary>
        public void Tick(double nowSec)
        {
            if (windowStart < 0) { windowStart = nowSec; return; }
            double dt = nowSec - windowStart;
            if (dt < 1.0) return;
            DownBytesPerSec = winDown / dt;
            UpBytesPerSec = winUp / dt;
            TickHz = winSnaps / dt;
            winDown = winUp = winSnaps = 0;
            windowStart = nowSec;
            Array.Copy(PingHistory, 1, PingHistory, 0, HistorySize - 1);
            PingHistory[HistorySize - 1] = have ? (float)PingMs : 0f;
        }

        public void Reset()
        {
            PingMs = -1; JitterMs = 0; have = false; TickHz = 0; DownBytesPerSec = UpBytesPerSec = 0;
            winDown = winUp = winSnaps = 0; windowStart = -1;
            Array.Clear(PingHistory, 0, HistorySize);
        }
    }
}
