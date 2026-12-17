// C# side of Plugins/WebGL/Clipboard.jslib. Outside WebGL it falls back to the editor clipboard and PlayerPrefs.
using System.Runtime.InteropServices;
using UnityEngine;

namespace NeonArena.Net
{
    public static class ClipboardBridge
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport("__Internal")] static extern int Neon_CopyToClipboard(string text);
        [DllImport("__Internal")] static extern int Neon_Share(string title, string text, string url);
        [DllImport("__Internal")] static extern void Neon_SessionSet(string key, string value);
        [DllImport("__Internal")] static extern System.IntPtr Neon_SessionGet(string key);
#endif

        /// <summary>Copies text. Returns false when the browser refused; show a selectable text field then.</summary>
        public static bool Copy(string text)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            return Neon_CopyToClipboard(text) != 0;
#else
            GUIUtility.systemCopyBuffer = text;
            return true;
#endif
        }

        /// <summary>Opens the phone's share sheet (navigator.share). False when unsupported: use Copy instead.</summary>
        public static bool Share(string title, string text, string url)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            return Neon_Share(title, text, url) != 0;
#else
            return false;
#endif
        }

        /// <summary>Per-tab storage (sessionStorage), so two tabs of one browser are two different players.</summary>
        public static void SessionSet(string key, string value)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            Neon_SessionSet(key, value ?? "");
#else
            PlayerPrefs.SetString("session." + key, value ?? "");
#endif
        }

        public static string SessionGet(string key)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            string s = Marshal.PtrToStringUTF8(Neon_SessionGet(key));
#else
            string s = PlayerPrefs.GetString("session." + key, "");
#endif
            return string.IsNullOrEmpty(s) ? null : s;
        }
    }
}
