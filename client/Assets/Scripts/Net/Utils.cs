// Small pure helpers: building URLs from the page address and validating names.
using System;
using System.Globalization;
using System.Text;

namespace NeonArena.Net
{
    public static class UrlUtil
    {
        /// <summary>"https://host:8443/index.html?room=K7QX" -> "https://host:8443", or null if not an http(s) URL.</summary>
        public static string Origin(string pageUrl)
        {
            Uri u;
            if (string.IsNullOrEmpty(pageUrl) || !Uri.TryCreate(pageUrl, UriKind.Absolute, out u)) return null;
            if (u.Scheme != "http" && u.Scheme != "https") return null;
            return u.GetLeftPart(UriPartial.Authority);
        }

        /// <summary>The WebSocket URL for the page that served the game: http->ws, https->wss, same host and port.
        /// Never hard-code a host: the same build works on localhost, on the LAN and behind a tunnel.</summary>
        public static string WsUrlFromPage(string pageUrl, string path = "/ws", string query = null)
        {
            string o = Origin(pageUrl);
            if (o == null) return null;
            string ws = o.StartsWith("https://", StringComparison.Ordinal) ? "wss://" + o.Substring(8) : "ws://" + o.Substring(7);
            return ws + path + (string.IsNullOrEmpty(query) ? "" : "?" + query);
        }

        /// <summary>The link to send to friends: &lt;page origin&gt;/?room=CODE</summary>
        public static string InviteLink(string pageUrl, string room)
        {
            string o = Origin(pageUrl);
            return o == null ? null : o + "/?room=" + Uri.EscapeDataString(room);
        }

        /// <summary>Reads one query parameter; null if absent.</summary>
        public static string QueryParam(string url, string key)
        {
            if (string.IsNullOrEmpty(url)) return null;
            int q = url.IndexOf('?');
            if (q < 0) return null;
            string query = url.Substring(q + 1);
            int hash = query.IndexOf('#');
            if (hash >= 0) query = query.Substring(0, hash);
            foreach (string part in query.Split('&'))
            {
                int eq = part.IndexOf('=');
                string k = eq < 0 ? part : part.Substring(0, eq);
                if (!string.Equals(Uri.UnescapeDataString(k), key, StringComparison.Ordinal)) continue;
                return eq < 0 ? "" : Uri.UnescapeDataString(part.Substring(eq + 1).Replace('+', ' '));
            }
            return null;
        }

        /// <summary>Room codes are 4 characters, no look-alikes (0/O, 1/I/L), upper case.</summary>
        public static string NormalizeRoom(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return null;
            string c = raw.Trim().ToUpperInvariant();
            if (c.Length != 4) return null;
            foreach (char ch in c) if ("ABCDEFGHJKMNPQRSTUVWXYZ23456789".IndexOf(ch) < 0) return null;
            return c;
        }
    }

    public static class NameRules
    {
        public const int Min = 3, Max = 16;
        static readonly string[] Words = { "Comet", "Pulse", "Zenith", "Echo", "Nova", "Static", "Flux", "Ion", "Vector", "Photon" };

        /// <summary>Removes control and invisible format characters and trims, like the server.</summary>
        public static string Clean(string s)
        {
            if (s == null) return "";
            var sb = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                var cat = char.GetUnicodeCategory(c);
                if (cat == UnicodeCategory.Control || cat == UnicodeCategory.Format) continue;
                sb.Append(c);
            }
            return sb.ToString().Trim();
        }

        /// <summary>Length in Unicode code points (what the server counts), not UTF-16 units.</summary>
        public static int Length(string s)
        {
            int n = 0;
            for (int i = 0; i < s.Length; i++)
            {
                if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) i++;
                n++;
            }
            return n;
        }

        public static bool IsValid(string raw, out string clean)
        {
            clean = Clean(raw);
            int n = Length(clean);
            return n >= Min && n <= Max;
        }

        /// <summary>Default name for first-time players: Pilot_4821.</summary>
        public static string Default(Random rng) { return "Pilot_" + rng.Next(1000, 10000); }

        /// <summary>The "Random" button: Comet42, Nova87, ...</summary>
        public static string Random(Random rng) { return Words[rng.Next(Words.Length)] + rng.Next(10, 100); }
    }
}
