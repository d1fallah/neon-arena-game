// Conformance checks for the pure-C# client code. Exit code 0 = all passed.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using NeonArena.Game;
using NeonArena.Net;

static class Program
{
    static int failures, checks;

    static void Check(bool ok, string what)
    {
        checks++;
        if (!ok) { failures++; Console.WriteLine("FAIL: " + what); }
    }

    static string Find(string rel)
    {
        string d = AppContext.BaseDirectory;
        for (int i = 0; i < 10 && d != null; i++, d = Path.GetDirectoryName(d))
            if (File.Exists(Path.Combine(d, rel))) return Path.Combine(d, rel);
        throw new FileNotFoundException(rel);
    }

    static byte[] Hex(string h)
    {
        var b = new byte[h.Length / 2];
        for (int i = 0; i < b.Length; i++) b[i] = Convert.ToByte(h.Substring(i * 2, 2), 16);
        return b;
    }

    static float F(uint bits) { return BitConverter.ToSingle(BitConverter.GetBytes(bits), 0); }
    static uint Bits(float f) { return BitConverter.ToUInt32(BitConverter.GetBytes(f), 0); }

    static int Main()
    {
        GoldenFrames();
        SimTrace();
        PredictionAndInterpolation();
        Helpers();
        Console.WriteLine(failures == 0 ? "cscheck: " + checks + " checks passed" : "cscheck: " + failures + " of " + checks + " checks FAILED");
        return failures == 0 ? 0 : 1;
    }

    static void GoldenFrames()
    {
        var g = JsonDocument.Parse(File.ReadAllText(Find("server/proto/testdata/golden.json"))).RootElement;
        var dec = new SnapshotDecoder();
        int n = 0;
        foreach (var c in g.GetProperty("Snapshots").EnumerateArray())
        {
            var s = dec.Decode(Hex(c.GetProperty("Hex").GetString()));
            var e = c.GetProperty("Expect");
            string tag = "snapshot " + n++;
            Check(s != null, tag + " decodes");
            if (s == null) continue;
            Check(s.Tick == e.GetProperty("Tick").GetUInt32(), tag + " tick");
            Check(s.TimeMs == e.GetProperty("TimeMs").GetUInt32(), tag + " time");
            Check(s.Ack == e.GetProperty("Ack").GetUInt32(), tag + " ack");
            Check(s.Phase == e.GetProperty("Phase").GetByte(), tag + " phase");
            Check(s.Clock == e.GetProperty("Clock").GetUInt16(), tag + " clock");
            var se = e.GetProperty("Self");
            Check(Bits(s.Self.X) == se.GetProperty("XBits").GetUInt32() && Bits(s.Self.Y) == se.GetProperty("YBits").GetUInt32(), tag + " self position bits");
            Check(s.Self.Hp == se.GetProperty("Hp").GetByte() && s.Self.Ammo == se.GetProperty("Ammo").GetByte() && s.Self.Flags == se.GetProperty("Flags").GetByte(), tag + " self vitals");
            var ps = e.GetProperty("Players");
            Check(s.Players.Length == ps.Len(), tag + " player count");
            for (int i = 0; i < ps.Len() && i < s.Players.Length; i++)
            {
                var p = ps[i];
                var q = s.Players[i];
                Check(q.Pid == p.GetProperty("Pid").GetByte() && q.X == p.GetProperty("X").GetUInt16() && q.Y == p.GetProperty("Y").GetUInt16()
                      && q.Ang == p.GetProperty("Ang").GetUInt16() && q.Hp == p.GetProperty("Hp").GetByte() && q.Flags == p.GetProperty("Flags").GetByte()
                      && q.Score == p.GetProperty("Score").GetByte(), tag + " player " + i);
            }
            Check(s.Pickups == e.GetProperty("Pickups").GetUInt32() && s.StormR == e.GetProperty("StormR").GetUInt16(), tag + " pickups/storm");
            Check(s.Mines.Length == e.GetProperty("Mines").Len(), tag + " mines");
        }
        Check(n > 0, "golden file has snapshots");

        foreach (var c in g.GetProperty("Events").EnumerateArray())
        {
            uint tick; GameEvent[] ev;
            Check(BinaryCodec.DecodeEvents(Hex(c.GetProperty("Hex").GetString()), out tick, out ev), "events decode");
            if (ev == null) continue;
            var ex = c.GetProperty("Expect");
            Check(tick == c.GetProperty("Tick").GetUInt32() && ev.Length == ex.Len(), "events tick/count");
            for (int i = 0; i < ev.Length && i < ex.Len(); i++)
            {
                var x = ex[i];
                Check(ev[i].Kind == x.GetProperty("Kind").GetByte() && ev[i].Pid == x.GetProperty("Pid").GetByte() && ev[i].Target == x.GetProperty("Target").GetByte()
                      && ev[i].Id == x.GetProperty("ID").GetUInt32() && ev[i].A == x.GetProperty("A").GetUInt32() && ev[i].B == x.GetProperty("B").GetUInt32()
                      && ev[i].C == x.GetProperty("C").GetUInt32() && ev[i].Ms == x.GetProperty("Ms").GetUInt32(), "event " + i + " fields");
                Check(Math.Abs(ev[i].X - x.GetProperty("XQ").GetUInt16() / 10f) < 1e-3 && Math.Abs(ev[i].Y - x.GetProperty("YQ").GetUInt16() / 10f) < 1e-3, "event " + i + " position");
            }
        }

        // client -> server frames must be byte-identical to what Go produced
        foreach (var c in g.GetProperty("Inputs").EnumerateArray())
        {
            var items = new List<InputItem>();
            foreach (var it in c.GetProperty("Items").EnumerateArray()) items.Add(new InputItem((byte)it.GetProperty("Buttons").GetInt32(), (ushort)it.GetProperty("Aim").GetInt32()));
            byte[] mine = BinaryCodec.EncodeInput(c.GetProperty("Seq").GetUInt32(), c.GetProperty("VT").GetUInt32(), items.ToArray(), items.Count);
            Check(Convert.ToHexString(mine).ToLowerInvariant() == c.GetProperty("Hex").GetString(), "input frame bytes match Go");
        }
        Check(Convert.ToHexString(BinaryCodec.EncodePing(123456)).ToLowerInvariant() == g.GetProperty("Ping").GetString(), "ping bytes match Go");
        uint t, st;
        Check(BinaryCodec.DecodePong(Hex(g.GetProperty("Pong").GetString()), out t, out st) && t == 123456 && st == 98765, "pong decodes");
    }

    static void SimTrace()
    {
        var tr = JsonDocument.Parse(File.ReadAllText(Find("server/internal/game/testdata/sim_trace.json"))).RootElement;
        var map = new SimMap { W = tr.GetProperty("W").GetSingle(), H = tr.GetProperty("H").GetSingle() };
        var obs = new List<Obstacle>();
        foreach (var o in tr.GetProperty("Obstacles").EnumerateArray())
            obs.Add(new Obstacle { shape = o.GetProperty("shape").GetString(), x = o.GetProperty("x").GetSingle(), y = o.GetProperty("y").GetSingle(),
                                   w = o.GetProperty("w").GetSingle(), h = o.GetProperty("h").GetSingle(), r = o.GetProperty("r").GetSingle() });
        map.Obstacles = obs.ToArray();
        var b = new Body { X = tr.GetProperty("StartX").GetSingle(), Y = tr.GetProperty("StartY").GetSingle() };
        int i = 0, bad = 0;
        foreach (var s in tr.GetProperty("Steps").EnumerateArray())
        {
            bool dashed = SharedSim.Step(ref b, s.GetProperty("Buttons").GetByte(), map);
            bool ok = Bits(b.X) == s.GetProperty("XBits").GetUInt32() && Bits(b.Y) == s.GetProperty("YBits").GetUInt32()
                      && b.DashLeft == s.GetProperty("DashLeft").GetByte() && b.DashCd == s.GetProperty("DashCd").GetUInt16()
                      && b.MoveDir == s.GetProperty("MoveDir").GetByte() && dashed == s.GetProperty("Dashed").GetBoolean();
            if (!ok && bad++ == 0) Console.WriteLine("  first sim divergence at step " + i + ": got (" + b.X + ", " + b.Y + ")");
            i++;
        }
        Check(bad == 0 && i > 1000, "SharedSim reproduces the Go trace bit for bit (" + i + " steps, " + bad + " differ)");
    }

    static Snapshot Snap(uint tick, float x, float y, uint ack, params PlayerState[] others)
    {
        return new Snapshot { Tick = tick, TimeMs = tick * 33, Ack = ack, Phase = 2, Self = new SelfState { X = x, Y = y, Hp = 100, Flags = Flags.Alive }, Players = others };
    }

    static void PredictionAndInterpolation()
    {
        // Prediction: moving right 30 steps, then a snapshot that acks 10 and agrees with the replay: no error.
        var map = new SimMap();
        var p = new Predictor { Map = map };
        p.Reset(map, 800, 100);
        var shadow = new Body { X = 800, Y = 100 };
        bool d;
        for (int i = 0; i < 30; i++) { p.Apply(Buttons.Right, out d); if (i < 10) SharedSim.Step(ref shadow, Buttons.Right, map); }
        p.OnSnapshot(Snap(1, shadow.X, shadow.Y, 10));
        Check(p.PendingCount == 20 && p.LastError < 0.001f, "reconciliation keeps 20 pending inputs and no error when the server agrees");
        Check(Math.Abs(p.X - (800 + 30 * map.MoveStep)) < 0.01f, "predicted position includes un-acked inputs");
        // Server disagrees (we were pushed 40 units up): the ship is corrected, the visual error fades out.
        p.OnSnapshot(Snap(2, shadow.X, shadow.Y + 40, 10));
        Check(p.LastError > 39f, "prediction error is reported");
        float before = p.Y; p.Tick(0.5f);
        Check(Math.Abs(p.Y - (p.Current.Y)) < Math.Abs(before - p.Current.Y) || Math.Abs(before - p.Current.Y) < 0.01f, "visual error fades toward the corrected position");
        // Prediction off: the ship stays where the server says.
        var q = new Predictor { Map = map, Enabled = false };
        q.Reset(map, 800, 100);
        q.Apply(Buttons.Right, out d);
        Check(q.X == 800, "prediction off: input does not move the ship locally");

        // Interpolation: halfway between two snapshots, and angle wraps the short way round.
        var ib = new InterpolationBuffer { DelayMs = 100 };
        var a = new PlayerState { Pid = 1, X = 1000, Y = 1000, Ang = 65000, Hp = 100, Flags = Flags.Alive };
        var c = new PlayerState { Pid = 1, X = 2000, Y = 1000, Ang = 500, Hp = 100, Flags = Flags.Alive };
        ib.Add(Snap(1, 0, 0, 0, a));
        ib.Add(Snap(2, 0, 0, 0, c));
        var mid = ib.Sample(33 + 16.5, 1);
        Check(mid.Valid && Math.Abs(mid.X - 150) < 0.5f && Math.Abs(mid.Y - 100) < 0.01f, "interpolates halfway between snapshots");
        Check(mid.Ang > 6.2f || mid.Ang < 0.05f, "angle interpolation takes the short way round");
        var held = ib.Sample(66 + 500, 1);
        Check(held.Valid && held.X <= 200 + 100f / 33f * 100 + 1, "extrapolation is capped");
        a.Flags = Flags.Alive; c.Flags = 0; c.X = 9000; // died / respawned far away: no blending
        var ib2 = new InterpolationBuffer();
        ib2.Add(Snap(1, 0, 0, 0, a)); ib2.Add(Snap(2, 0, 0, 0, c));
        var jump = ib2.Sample(49.5, 1);
        Check(Math.Abs(jump.X - 100) < 0.01f || Math.Abs(jump.X - 900) < 0.01f, "no blending across a death/teleport");
    }

    static void Helpers()
    {
        // Clock sync: the sample with the lowest RTT wins.
        var cs = new ClockSync();
        cs.AddSample(1000, 200, 5000 + 100);   // offset 4100 + (200/2 - 100) -> 4100
        cs.AddSample(2000, 20, 6000 + 10);     // offset 4010
        Check(cs.BestRttMs == 20 && Math.Abs(cs.OffsetMs - (6010 + 10 - 2000)) < 0.01, "clock sync keeps the lowest-RTT sample");

        // Lag simulator never reorders, even with big jitter.
        var lag = new LagSimulator { DelayMs = 100, JitterMs = 90 };
        for (int i = 0; i < 200; i++) lag.Enqueue(new[] { (byte)i }, false, i);
        var order = new List<int>();
        lag.Pump(10000, (data, text) => order.Add(data[0]));
        bool sorted = order.Count == 200;
        for (int i = 0; i < order.Count; i++) sorted &= order[i] == i;
        Check(sorted, "lag simulator keeps message order");
        Check(new LagSimulator().Bypass, "lag simulator bypasses when off");

        // Stats
        var ns = new NetStats();
        ns.OnRtt(50); ns.OnRtt(70);
        Check(ns.PingMs > 50 && ns.PingMs < 70 && ns.JitterMs > 0, "ping smoothing and jitter");
        ns.Tick(0); ns.OnReceived(2000); ns.OnSnapshot(); ns.Tick(1.0);
        Check(Math.Abs(ns.DownBytesPerSec - 2000) < 1 && Math.Abs(ns.TickHz - 1) < 0.01, "bytes/sec and tick rate window");

        // URLs and names
        Check(UrlUtil.WsUrlFromPage("https://abc.trycloudflare.com/?room=K7QX") == "wss://abc.trycloudflare.com/ws", "https page -> wss");
        Check(UrlUtil.WsUrlFromPage("http://192.168.1.20:8080/index.html", "/ws", "proto=binary") == "ws://192.168.1.20:8080/ws?proto=binary", "http page with port -> ws");
        Check(UrlUtil.InviteLink("http://192.168.1.20:8080/?room=OLD", "K7QX") == "http://192.168.1.20:8080/?room=K7QX", "invite link from page origin");
        Check(UrlUtil.QueryParam("http://h/?a=1&room=k7qx#x", "room") == "k7qx" && UrlUtil.NormalizeRoom("k7qx") == "K7QX", "room query param");
        Check(UrlUtil.NormalizeRoom("K7Q0") == null && UrlUtil.NormalizeRoom("K7") == null, "look-alike characters and bad lengths are rejected");
        string clean;
        Check(!NameRules.IsValid("ab", out clean) && NameRules.IsValid("  Nova  ", out clean) && clean == "Nova", "name rules trim and enforce 3..16");
        Check(!NameRules.IsValid(new string('x', 17), out clean) && NameRules.IsValid(new string('x', 16), out clean), "name max 16");
    }
}

static class JsonExt
{
    // Go marshals nil slices as null; treat that as an empty array.
    public static int Len(this System.Text.Json.JsonElement e)
        => e.ValueKind == System.Text.Json.JsonValueKind.Array ? e.GetArrayLength() : 0;
}
