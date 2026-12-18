// Put on a UI Button (lobby header and HUD top-left, under the room panel). One for Music, one for SFX.
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace NeonArena.Audio
{
    [RequireComponent(typeof(Button))]
    public class AudioToggleButton : MonoBehaviour
    {
        public enum Kind { Music, Sfx }
        public Kind kind;
        public TMP_Text label;            // optional: "MUSIC ON" / "MUSIC OFF"
        public GameObject offSlash;       // optional: a line drawn over the icon when muted

        void OnEnable() { GetComponent<Button>().onClick.AddListener(Toggle); Refresh(); }
        void OnDisable() { GetComponent<Button>().onClick.RemoveListener(Toggle); }

        void Toggle()
        {
            var a = AudioManager.Instance;
            if (a == null) return;
            if (kind == Kind.Music) a.SetMusic(!a.MusicOn); else a.SetSfx(!a.SfxOn);
            a.Click();
            Refresh();
        }

        void Refresh()
        {
            var a = AudioManager.Instance;
            if (a == null) return;
            bool on = kind == Kind.Music ? a.MusicOn : a.SfxOn;
            if (label != null) label.text = (kind == Kind.Music ? "MUSIC " : "SFX ") + (on ? "ON" : "OFF");
            if (offSlash != null) offSlash.SetActive(!on);
        }
    }
}
