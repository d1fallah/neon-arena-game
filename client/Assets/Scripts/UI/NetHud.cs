// Small always-on connection readout for the match HUD: ping, jitter, packet loss and tick rate in one line.
// (The full panel with graph and lag simulator is NetworkPanel, toggled with F3.)
using NeonArena.Net;
using TMPro;
using UnityEngine;

namespace NeonArena.UI
{
    public class NetHud : MonoBehaviour
    {
        public TMP_Text label;
        public NetworkPanel panel;    // hide the one-line readout while the full panel is open
        float next;

        void Update()
        {
            if (label == null || NetClient.Instance == null || Time.unscaledTime < next) return;
            next = Time.unscaledTime + 0.5f;
            label.enabled = panel == null || !panel.Visible;
            var s = NetClient.Instance.Stats;
            string ping = s.PingMs < 0 ? "--" : s.PingMs.ToString("0");
            label.text = "PING " + ping + "ms   JIT " + s.JitterMs.ToString("0.0") + "   LOSS " + s.LossPct.ToString("0.#") + "%   TICK " + s.TickHz.ToString("0");
            // green / amber / red by the worst of ping and loss
            bool bad = s.PingMs > 150 || s.LossPct > 5;
            bool warn = s.PingMs > 80 || s.LossPct > 1 || s.JitterMs > 20;
            label.color = bad ? new Color(1f, 0.30f, 0.45f) : warn ? new Color(1f, 0.80f, 0.25f) : new Color(0.35f, 1f, 0.7f);
        }
    }
}
