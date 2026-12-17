// Binary wire format (docs/protocol.md section 5). Mirrors server/proto/{wire,snapshot_bin,events_bin}.go.
// Pure C#: no UnityEngine, so tools/cscheck can run it against the Go golden vectors.
using System;
using System.Collections.Generic;

namespace NeonArena.Net
{
    public class ByteWriter
    {
        byte[] buf = new byte[64];
        int len;
        void Ensure(int n)
        {
            if (len + n > buf.Length) Array.Resize(ref buf, Math.Max(buf.Length * 2, len + n));
        }
        public void U8(byte v) { Ensure(1); buf[len++] = v; }
        public void U16(ushort v) { Ensure(2); buf[len++] = (byte)v; buf[len++] = (byte)(v >> 8); }
        public void Uvar(uint v)
        {
            while (v >= 0x80) { U8((byte)(v | 0x80)); v >>= 7; }
            U8((byte)v);
        }
        public void Zz(int n) { Uvar((uint)((n << 1) ^ (n >> 31))); }
        public byte[] ToArray() { var r = new byte[len]; Array.Copy(buf, r, len); return r; }
    }

    /// <summary>Sticky-error reader: after the first failure every read returns 0 and Failed is true.</summary>
    public class ByteReader
    {
        readonly byte[] b;
        int off;
        public bool Failed;
        public ByteReader(byte[] data, int offset = 0) { b = data; off = offset; }
        public int Remaining { get { return b.Length - off; } }

        public byte U8()
        {
            if (Failed || off + 1 > b.Length) { Failed = true; return 0; }
            return b[off++];
        }
        public ushort U16()
        {
            if (Failed || off + 2 > b.Length) { Failed = true; return 0; }
            ushort v = (ushort)(b[off] | (b[off + 1] << 8));
            off += 2;
            return v;
        }
        public float F32()
        {
            if (Failed || off + 4 > b.Length) { Failed = true; return 0; }
            float f = BitConverter.ToSingle(b, off); // little endian on every Unity target
            off += 4;
            return f;
        }
        public uint Uvar()
        {
            if (Failed) return 0;
            uint v = 0;
            for (int i = 0; i < 5; i++)
            {
                if (off >= b.Length) { Failed = true; return 0; }
                byte x = b[off++];
                v |= (uint)(x & 0x7f) << (7 * i);
                if (x < 0x80) return v;
            }
            Failed = true;
            return 0;
        }
        public int Zz()
        {
            uint z = Uvar();
            return (int)(z >> 1) ^ -(int)(z & 1);
        }
    }

    public static class Quant
    {
        /// <summary>World units to decis (0.1 unit), clamped to ushort. Same rounding as Go's QPos.</summary>
        public static ushort Pos(float v)
        {
            double q = Math.Floor((double)v * 10 + 0.5);
            if (!(q > 0)) return 0;
            return q > 65535 ? (ushort)65535 : (ushort)q;
        }
        public static float Pos(ushort q) { return q / 10f; }

        public static ushort Ang(double rad)
        {
            double v = rad / (2 * Math.PI);
            v -= Math.Floor(v); // fractional turn in [0,1)
            return (ushort)((long)Math.Floor(v * 65536 + 0.5) & 0xffff);
        }
        public static double AngRad(ushort a) { return a / 65536.0 * 2 * Math.PI; }
    }

    public struct InputItem
    {
        public byte Buttons;
        public ushort Aim;
        public InputItem(byte buttons, ushort aim) { Buttons = buttons; Aim = aim; }
    }

    public static class BinaryCodec
    {
        // ---- client -> server ----

        /// <summary>Input bundle of 1..4 consecutive inputs; item i has seq = baseSeq + i.</summary>
        public static byte[] EncodeInput(uint baseSeq, uint vt, InputItem[] items, int count)
        {
            var w = new ByteWriter();
            w.U8(Wire.BInput);
            w.Uvar(baseSeq);
            w.Uvar(vt);
            w.U8((byte)count);
            for (int i = 0; i < count; i++) { w.U8(items[i].Buttons); w.U16(items[i].Aim); }
            return w.ToArray();
        }

        public static byte[] EncodePing(uint t)
        {
            var w = new ByteWriter();
            w.U8(Wire.BPing);
            w.Uvar(t);
            return w.ToArray();
        }

        /// <summary>Client answer to a server ping (no server time).</summary>
        public static byte[] EncodePong(uint t)
        {
            var w = new ByteWriter();
            w.U8(Wire.BPong);
            w.Uvar(t);
            return w.ToArray();
        }

        // ---- server -> client ----

        public static bool DecodePing(byte[] data, out uint t)
        {
            var r = new ByteReader(data, 1);
            t = r.Uvar();
            return data.Length > 0 && data[0] == Wire.BPing && !r.Failed;
        }

        public static bool DecodePong(byte[] data, out uint t, out uint st)
        {
            var r = new ByteReader(data, 1);
            t = r.Uvar();
            st = r.Remaining > 0 ? r.Uvar() : 0;
            return data.Length > 0 && data[0] == Wire.BPong && !r.Failed;
        }

        public static bool DecodeEvents(byte[] data, out uint tick, out GameEvent[] events)
        {
            tick = 0;
            events = null;
            if (data.Length == 0 || data[0] != Wire.BEvent) return false;
            var r = new ByteReader(data, 1);
            tick = r.Uvar();
            int n = r.U8();
            var list = new List<GameEvent>(n);
            for (int i = 0; i < n && !r.Failed; i++)
            {
                var e = new GameEvent { Kind = r.U8() };
                switch (e.Kind)
                {
                    case EventKind.Shot:
                        e.Pid = r.U8(); e.Id = r.Uvar();
                        e.X = Quant.Pos(r.U16()); e.Y = Quant.Pos(r.U16()); e.Ang = (float)Quant.AngRad(r.U16());
                        break;
                    case EventKind.Hit:
                        e.Pid = r.U8(); e.Target = r.U8(); e.Id = r.Uvar();
                        e.X = Quant.Pos(r.U16()); e.Y = Quant.Pos(r.U16());
                        e.A = r.U8(); e.B = r.U8();
                        break;
                    case EventKind.Kill:
                        e.Pid = r.U8(); e.Target = r.U8();
                        e.X = Quant.Pos(r.U16()); e.Y = Quant.Pos(r.U16());
                        e.A = r.U8(); e.B = r.U8(); e.C = r.U8();
                        break;
                    case EventKind.Pickup: e.Pid = r.U8(); e.A = r.U8(); e.B = r.U8(); break;
                    case EventKind.Streak: e.Pid = r.U8(); e.A = r.U8(); break;
                    case EventKind.Bounty: e.Pid = r.U8(); e.A = r.U8(); e.Target = r.U8(); break;
                    case EventKind.StormWarning: e.Ms = r.Uvar(); break;
                    case EventKind.StormShrink: e.A = r.U16(); e.Ms = r.Uvar(); break;
                    case EventKind.Roulette: e.Pid = r.U8(); e.A = r.U16(); break;
                    case EventKind.MinePlaced:
                        e.Id = r.U8(); e.Pid = r.U8(); e.X = Quant.Pos(r.U16()); e.Y = Quant.Pos(r.U16());
                        break;
                    case EventKind.MineArmed: e.Id = r.U8(); break;
                    case EventKind.MineExploded:
                        e.Id = r.U8(); e.X = Quant.Pos(r.U16()); e.Y = Quant.Pos(r.U16());
                        break;
                    case EventKind.Respawn: e.Pid = r.U8(); e.X = Quant.Pos(r.U16()); e.Y = Quant.Pos(r.U16()); break;
                    case EventKind.Dash: e.Pid = r.U8(); break;
                    default: return false;
                }
                list.Add(e);
            }
            events = list.ToArray();
            return !r.Failed;
        }
    }

    /// <summary>
    /// Rebuilds snapshots from the (delta) binary stream. It keeps the previous snapshot as the
    /// baseline, exactly like the server's encoder keeps the last one it sent to this client, so frames
    /// must be fed in arrival order and none may be skipped (TCP guarantees that).
    /// </summary>
    public class SnapshotDecoder
    {
        const int MaxPlayers = 16;
        const byte FKey = 1, FMines = 2, FPickups = 4, FStorm = 8;
        const byte SmPos = 1, SmDash = 2, SmVitals = 4, SmFlags = 8, SmScore = 16, SmPower = 32;
        const byte PmPos = 1, PmAng = 2, PmHp = 4, PmFlags = 8, PmScore = 16;

        Snapshot baseline = new Snapshot();

        public void Reset() { baseline = new Snapshot(); }

        /// <summary>Returns null if the frame is malformed. The result is the new baseline: do not modify it.</summary>
        public Snapshot Decode(byte[] data)
        {
            if (data == null || data.Length < 2 || data[0] != Wire.BSnapshot) return null;
            var r = new ByteReader(data, 1);
            byte flags = r.U8();
            Snapshot b = (flags & FKey) != 0 ? new Snapshot() : baseline;
            var s = new Snapshot();
            s.Tick = unchecked(b.Tick + (uint)r.Zz());
            s.TimeMs = unchecked(b.TimeMs + (uint)r.Zz());
            s.Ack = unchecked(b.Ack + (uint)r.Zz());
            s.Phase = r.U8();
            s.Clock = unchecked((ushort)((int)b.Clock + r.Zz()));

            s.Self = b.Self;
            byte sm = r.U8();
            if ((sm & SmPos) != 0) { s.Self.X = r.F32(); s.Self.Y = r.F32(); }
            if ((sm & SmDash) != 0) { s.Self.DashLeft = r.U8(); s.Self.DashCd = (ushort)r.Uvar(); s.Self.MoveDir = r.U8(); }
            if ((sm & SmVitals) != 0) { s.Self.Hp = r.U8(); s.Self.Ammo = r.U8(); }
            if ((sm & SmFlags) != 0) { s.Self.Flags = r.U8(); }
            if ((sm & SmScore) != 0) { s.Self.Score = r.U8(); s.Self.Streak = r.U8(); }
            if ((sm & SmPower) != 0) { s.Self.ShieldDs = r.U8(); s.Self.OverdriveDs = r.U8(); }

            var players = new List<PlayerState>(b.Players);
            uint n = r.Uvar();
            if (n > MaxPlayers) return null;
            for (uint i = 0; i < n && !r.Failed; i++)
            {
                byte pid = r.U8(), m = r.U8();
                int idx = players.FindIndex(p => p.Pid == pid);
                PlayerState p;
                if (idx < 0) p = new PlayerState { Pid = pid }; else p = players[idx];
                if ((m & PmPos) != 0) { p.X = unchecked((ushort)(p.X + r.Zz())); p.Y = unchecked((ushort)(p.Y + r.Zz())); }
                if ((m & PmAng) != 0) { p.Ang = unchecked((ushort)(p.Ang + (short)r.Zz())); }
                if ((m & PmHp) != 0) p.Hp = r.U8();
                if ((m & PmFlags) != 0) p.Flags = r.U8();
                if ((m & PmScore) != 0) p.Score = r.U8();
                if (idx < 0) players.Add(p); else players[idx] = p;
            }
            uint nr = r.Uvar();
            if (nr > MaxPlayers) return null;
            for (uint i = 0; i < nr && !r.Failed; i++)
            {
                byte pid = r.U8();
                players.RemoveAll(p => p.Pid == pid);
            }
            players.Sort((x, y) => x.Pid.CompareTo(y.Pid));
            s.Players = players.ToArray();

            s.Pickups = b.Pickups; s.Mines = b.Mines; s.StormR = b.StormR;
            if ((flags & FPickups) != 0) s.Pickups = r.Uvar();
            if ((flags & FMines) != 0)
            {
                uint mc = r.Uvar();
                if (mc > 255) return null;
                var mines = new MineState[mc];
                for (uint i = 0; i < mc && !r.Failed; i++)
                    mines[i] = new MineState { Id = r.U8(), Pid = r.U8(), X = r.U16(), Y = r.U16(), Armed = r.U8() };
                s.Mines = mines;
            }
            if ((flags & FStorm) != 0) s.StormR = unchecked((ushort)((int)b.StormR + r.Zz()));
            if (r.Failed) return null;
            baseline = s;
            return s;
        }
    }
}
