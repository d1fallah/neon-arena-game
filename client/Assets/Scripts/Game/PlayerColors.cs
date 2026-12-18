// One colour per player, shared by the lobby list, the HUD (kill feed, leaderboard) and the ships in the arena.
// Slots are handed out in player-list order: you are always cyan, everybody else gets the next colour.
// Names are stored as plain strings and only ever shown through TMP fields with rich text off.
using System.Collections.Generic;
using NeonArena.Net;
using UnityEngine;

namespace NeonArena.Game
{
    public static class PlayerColors
    {
        // design-tokens.json: colors.players (ship colour, name colour)
        static readonly Color[] ship =
        {
            Hex(0x22d3ee), Hex(0xf472b6), Hex(0xa3e635), Hex(0xfb923c), Hex(0xa78bfa), Hex(0xe6e9f5), Hex(0xfacc15), Hex(0x2dd4bf),
        };
        static readonly Color[] name =
        {
            Hex(0x22d3ee), Hex(0xf9a8d4), Hex(0xbef264), Hex(0xfdba74), Hex(0xc4b5fd), Hex(0xe6e9f5), Hex(0xfde68a), Hex(0x99f6e4),
        };

        static readonly Dictionary<int, int> slotOf = new Dictionary<int, int>();
        static readonly Dictionary<int, string> nameOf = new Dictionary<int, string>();
        public static int MyPid = -1;

        static Color Hex(int rgb) { return new Color32((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255); }

        /// <summary>Call whenever a player list arrives. Existing players keep their colour.</summary>
        public static void Register(PlayerList l, int myPid)
        {
            MyPid = myPid;
            var used = new HashSet<int>(slotOf.Values);
            foreach (var p in l.players)
            {
                nameOf[p.pid] = p.name;
                if (slotOf.ContainsKey(p.pid)) continue;
                int slot = p.pid == myPid ? 0 : 1;
                if (p.pid != myPid) while (used.Contains(slot) && slot < ship.Length - 1) slot++;
                slotOf[p.pid] = slot; used.Add(slot);
            }
        }

        public static void Clear() { slotOf.Clear(); nameOf.Clear(); }

        static int Slot(int pid) { int s; return slotOf.TryGetValue(pid, out s) ? s : (pid == MyPid ? 0 : (pid % (ship.Length - 1)) + 1); }
        public static Color Ship(int pid) { return ship[Slot(pid)]; }
        public static Color Name(int pid) { return name[Slot(pid)]; }
        public static string Display(int pid)
        {
            if (pid == MyPid) return "You";
            string n; return nameOf.TryGetValue(pid, out n) ? n : "P" + pid;
        }
        public static string RealName(int pid) { string n; return nameOf.TryGetValue(pid, out n) ? n : "P" + pid; }
    }
}
