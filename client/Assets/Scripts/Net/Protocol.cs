// Wire protocol types: see docs/protocol.md. Pure C# (no UnityEngine) so tools/cscheck can test it.
// The JSON classes are shaped for UnityEngine.JsonUtility: public fields, arrays of classes, no maps.
using System;

namespace NeonArena.Net
{
    public static class MsgTypes
    {
        public const string CreateRoom = "create_room", JoinRoom = "join_room", Reconnect = "reconnect",
            Ready = "ready", Settings = "settings", Start = "start", Leave = "leave", Ping = "ping", Pong = "pong",
            Input = "input", Welcome = "welcome", RoomCreated = "room_created", RoomJoined = "room_joined",
            RoomLeft = "room_left", PlayerList = "player_list", MatchStart = "match_start", MatchEnd = "match_end",
            Snapshot = "snapshot", Event = "event", Error = "error";
    }

    public static class ErrorCodes
    {
        public const string RoomNotFound = "room_not_found", RoomFull = "room_full", NameInvalid = "name_invalid",
            RateLimited = "rate_limited", BadToken = "bad_token", NotHost = "not_host", NotReady = "not_ready",
            BadMessage = "bad_message", ModeUnsupported = "mode_unsupported", InMatch = "in_match";
    }

    public static class Buttons
    {
        public const byte Up = 1, Down = 2, Left = 4, Right = 8, Fire = 16, Dash = 32, Mine = 64;
    }

    public static class Phase
    {
        public const int Lobby = 0, Countdown = 1, Playing = 2, Ended = 3;
    }

    public static class Flags
    {
        public const byte Alive = 1, Shield = 2, Overdrive = 4, Mine = 8, SpawnProt = 16, Dashing = 32, Bounty = 64;
    }

    public static class EventKind
    {
        public const byte Shot = 1, Hit = 2, Kill = 3, Pickup = 4, Streak = 5, Bounty = 6, StormWarning = 7,
            StormShrink = 8, Roulette = 9, MinePlaced = 10, MineArmed = 11, MineExploded = 12, Respawn = 13, Dash = 14;

        public static byte FromName(string name)
        {
            switch (name)
            {
                case "shot": return Shot;
                case "hit": return Hit;
                case "kill": return Kill;
                case "pickup": return Pickup;
                case "streak": return Streak;
                case "bounty": return Bounty;
                case "storm_warning": return StormWarning;
                case "storm_shrink": return StormShrink;
                case "roulette": return Roulette;
                case "mine_placed": return MinePlaced;
                case "mine_armed": return MineArmed;
                case "mine_exploded": return MineExploded;
                case "respawn": return Respawn;
                case "dash": return Dash;
            }
            return 0;
        }
    }

    public static class Wire
    {
        /// <summary>The pid meaning "nobody / the world".</summary>
        public const byte NoPlayer = 255;
        public const byte BInput = 1, BSnapshot = 2, BEvent = 3, BPing = 4, BPong = 5;
        public const int MaxBundle = 4;
    }

    // ---- decoded game data (shared by the binary and JSON paths) ----

    public struct SelfState
    {
        public float X, Y;
        public byte DashLeft;
        public ushort DashCd;
        public byte MoveDir, Hp, Ammo, Flags, Score, Streak, ShieldDs, OverdriveDs;
    }

    public struct PlayerState
    {
        public byte Pid;
        public ushort X, Y, Ang; // decis (0.1 unit) and u16 angle
        public byte Hp, Flags, Score;
        public float WorldX { get { return X / 10f; } }
        public float WorldY { get { return Y / 10f; } }
        public float AngleRad { get { return Ang / 65536f * 2f * (float)Math.PI; } }
    }

    public struct MineState
    {
        public byte Id, Pid;
        public ushort X, Y;
        public byte Armed;
    }

    public class Snapshot
    {
        public uint Tick, TimeMs, Ack;
        public byte Phase;
        public ushort Clock;
        public SelfState Self;
        public PlayerState[] Players = new PlayerState[0]; // the OTHER players
        public uint Pickups;
        public MineState[] Mines = new MineState[0];
        public ushort StormR;
        public float StormRadius { get { return StormR / 10f; } }
    }

    public struct GameEvent
    {
        public byte Kind, Pid, Target;
        public uint Id;
        public float X, Y, Ang;
        public uint A, B, C, Ms;
    }

    // ---- JSON DTOs (JsonUtility) ----

    [Serializable] public class MsgType { public string type; }

    [Serializable] public class Welcome
    {
        public string type, id, token, ip, proto;
        public bool delta, masked;
        public int tickRate;
        public long st;
    }

    [Serializable] public class RoomCreated { public string type, room; }

    [Serializable] public class RoomJoined
    {
        public string type, room, mode;
        public int pid, max;
        public bool host;
    }

    [Serializable] public class PlayerEntry
    {
        public int pid, ping, jitter;
        public string name, ip;
        public bool ready, host, connected;
    }

    [Serializable] public class PlayerList
    {
        public string type, room, mode;
        public int max, phase;
        public PlayerEntry[] players;
    }

    [Serializable] public class Obstacle { public string shape; public float x, y, w, h, r; }
    [Serializable] public class SpawnPoint { public float x, y; }
    [Serializable] public class Hill { public float x, y, r; }
    [Serializable] public class TeamEntry { public int pid, team; }
    [Serializable] public class PickupDef { public float x, y; public int kind; }

    [Serializable] public class MapDef
    {
        public float w, h;
        public Obstacle[] obstacles;
        public SpawnPoint[] spawns;
        public PickupDef[] pickups;
        public Hill[] hills;                        // King of the Hill zones (index = (elapsed s / hillPeriod) % count)
    }

    [Serializable] public class Rules
    {
        public int tickRate = 30, stepsPerSecond = 60, dashSteps = 8, dashCooldownSteps = 180;
        public int maxHp = 100, maxAmmo = 24, damage = 20, winScore = 20, timeLimit = 300, respawnMs = 2000, interpMs = 100;
        public float shipRadius = 16, moveStep = 4, dashStep = 14, bulletSpeed = 900, bulletLife = 1.2f, bulletRadius = 4;
        public float stormCenterX = 800, stormCenterY = 450, stormStart = 930, stormMin = 160;
        public int hillPeriod = 40;                 // King of the Hill: seconds the hill stays before it moves
    }

    [Serializable] public class MatchStart
    {
        public string type, mode;
        public int countdown, pid;
        public MapDef map;
        public int team;                            // my team (Teams mode)
        public TeamEntry[] teams;                   // everyone's team (Teams mode only)
        public Rules rules;
    }

    [Serializable] public class ScoreEntry { public int pid, kills, deaths, score, team; public string name; }

    [Serializable] public class MatchEnd
    {
        public string type, reason;
        public int winner, winnerTeam;              // winnerTeam: -1 unless Teams mode
        public int[] teamScores;                    // Teams mode: kills per team
        public ScoreEntry[] scores;
    }

    [Serializable] public class ErrorMsg { public string type, code, message; }
    [Serializable] public class PingJson { public string type; public long t; }
    [Serializable] public class PongJson { public string type; public long t, st; }

    // client -> server
    [Serializable] public class CreateRoomMsg { public string type = MsgTypes.CreateRoom; public string name, mode; }
    [Serializable] public class JoinRoomMsg { public string type = MsgTypes.JoinRoom; public string room, name; }
    [Serializable] public class ReconnectMsg { public string type = MsgTypes.Reconnect; public string token; }
    [Serializable] public class ReadyMsg { public string type = MsgTypes.Ready; public bool ready; }
    [Serializable] public class SettingsMsg { public string type = MsgTypes.Settings; public string mode; }
    [Serializable] public class SimpleMsg { public string type; }
    [Serializable] public class InputJson { public string type = MsgTypes.Input; public long seq; public int buttons, aim; public long vt; }

    // JSON-mode snapshot and events
    [Serializable] public class SelfJson
    {
        public float x, y;
        public int dashLeft, dashCd, moveDir, hp, ammo, flags, score, streak, shieldDs, overdriveDs;
    }
    [Serializable] public class PlayerJson { public int pid, hp, flags, score; public float x, y, ang; }
    [Serializable] public class MineJson { public int id, pid, armed; public float x, y; }
    [Serializable] public class SnapshotJson
    {
        public string type;
        public long tick, timeMs, ack;
        public int phase, clock;
        public SelfJson self;
        public PlayerJson[] players;
        public long pickups;
        public MineJson[] mines;
        public float stormR;
    }
    [Serializable] public class EventJson
    {
        public string kind;
        public int pid, target;
        public long id;
        public float x, y, ang;
        public long a, b, c, ms;
    }
    [Serializable] public class EventsJson { public string type; public long tick; public EventJson[] events; }

    /// <summary>Converts the JSON-mode snapshot/events into the shared decoded types.</summary>
    public static class JsonConvert
    {
        public static ushort Q(float v)
        {
            double q = Math.Floor((double)v * 10 + 0.5);
            if (!(q > 0)) return 0;
            return q > 65535 ? (ushort)65535 : (ushort)q;
        }

        public static Snapshot ToSnapshot(SnapshotJson j)
        {
            var s = new Snapshot
            {
                Tick = (uint)j.tick, TimeMs = (uint)j.timeMs, Ack = (uint)j.ack, Phase = (byte)j.phase,
                Clock = (ushort)j.clock, Pickups = (uint)j.pickups, StormR = Q(j.stormR),
            };
            var f = j.self;
            s.Self = new SelfState
            {
                X = f.x, Y = f.y, DashLeft = (byte)f.dashLeft, DashCd = (ushort)f.dashCd, MoveDir = (byte)f.moveDir,
                Hp = (byte)f.hp, Ammo = (byte)f.ammo, Flags = (byte)f.flags, Score = (byte)f.score, Streak = (byte)f.streak,
                ShieldDs = (byte)f.shieldDs, OverdriveDs = (byte)f.overdriveDs,
            };
            int n = j.players == null ? 0 : j.players.Length;
            s.Players = new PlayerState[n];
            for (int i = 0; i < n; i++)
            {
                var p = j.players[i];
                s.Players[i] = new PlayerState
                {
                    Pid = (byte)p.pid, X = Q(p.x), Y = Q(p.y), Hp = (byte)p.hp, Flags = (byte)p.flags, Score = (byte)p.score,
                    Ang = (ushort)((long)Math.Floor(p.ang / (2 * Math.PI) * 65536 + 0.5) & 0xffff),
                };
            }
            int m = j.mines == null ? 0 : j.mines.Length;
            s.Mines = new MineState[m];
            for (int i = 0; i < m; i++)
            {
                var k = j.mines[i];
                s.Mines[i] = new MineState { Id = (byte)k.id, Pid = (byte)k.pid, X = Q(k.x), Y = Q(k.y), Armed = (byte)k.armed };
            }
            return s;
        }

        public static GameEvent[] ToEvents(EventsJson j)
        {
            int n = j.events == null ? 0 : j.events.Length;
            var r = new GameEvent[n];
            for (int i = 0; i < n; i++)
            {
                var e = j.events[i];
                r[i] = new GameEvent
                {
                    Kind = EventKind.FromName(e.kind), Pid = (byte)e.pid, Target = (byte)e.target, Id = (uint)e.id,
                    X = e.x, Y = e.y, Ang = e.ang, A = (uint)e.a, B = (uint)e.b, C = (uint)e.c, Ms = (uint)e.ms,
                };
            }
            return r;
        }
    }
}
