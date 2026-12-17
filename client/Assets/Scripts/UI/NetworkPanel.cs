// The in-game network panel (F3): ping, jitter, snapshot rate, bytes/sec, prediction error and a ping graph,
// plus the demo controls: prediction on/off, interpolation delay, lag simulator (added delay and jitter).
using System.Text;
using NeonArena.Game;
using NeonArena.Net;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace NeonArena.UI
{
    public class NetworkPanel : MonoBehaviour
    {
        public GameObject panel;
        public MatchView match;
        public TMP_Text statsText;

        [Header("Controls")]
        public Toggle predictionToggle;     // ON = prediction + reconciliation, OFF = draw the server position (shows the lag)
        public Toggle ghostToggle;          // draw the raw server position of your ship
        public Slider interpDelaySlider;    // 0..300 ms
        public Slider lagSlider;            // 0..400 ms added round-trip delay
        public Slider jitterSlider;         // 0..100 ms
        public TMP_Text interpLabel, lagLabel, jitterLabel;

        [Header("Ping graph: a UI Image whose texture is drawn here")]
        public RawImage graph;
        public int graphHeight = 64;
        public float graphMaxMs = 200f;

        Texture2D tex;
        Color32[] pixels;
        float nextRefresh;
        readonly StringBuilder sb = new StringBuilder(256);

        void Start()
        {
            if (statsText != null) statsText.richText = false;
            panel.SetActive(false);
            if (predictionToggle != null) { predictionToggle.isOn = true; predictionToggle.onValueChanged.AddListener(v => match.Predictor.Enabled = v); }
            if (ghostToggle != null) ghostToggle.onValueChanged.AddListener(v => match.ShowGhost = v);
            if (interpDelaySlider != null)
            {
                interpDelaySlider.minValue = 0; interpDelaySlider.maxValue = 300; interpDelaySlider.wholeNumbers = true;
                interpDelaySlider.value = match.InterpolationDelayMs;
                interpDelaySlider.onValueChanged.AddListener(v => { match.InterpolationDelayMs = v; Labels(); });
            }
            if (lagSlider != null)
            {
                lagSlider.minValue = 0; lagSlider.maxValue = 400; lagSlider.wholeNumbers = true;
                lagSlider.onValueChanged.AddListener(v => { NetClient.Instance.SimulatedRttMs = v; Labels(); });
            }
            if (jitterSlider != null)
            {
                jitterSlider.minValue = 0; jitterSlider.maxValue = 100; jitterSlider.wholeNumbers = true;
                jitterSlider.onValueChanged.AddListener(v => { NetClient.Instance.SimulatedJitterMs = v; Labels(); });
            }
            Labels();
            if (graph != null)
            {
                int w = NetStats.HistorySize * 4;
                tex = new Texture2D(w, graphHeight, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
                pixels = new Color32[w * graphHeight];
                graph.texture = tex;
            }
        }

        void Labels()
        {
            if (interpLabel != null) interpLabel.text = "Interpolation " + (int)match.InterpolationDelayMs + " ms";
            if (lagLabel != null) lagLabel.text = "Added lag " + (int)NetClient.Instance.SimulatedRttMs + " ms RTT";
            if (jitterLabel != null) jitterLabel.text = "Jitter +-" + (int)NetClient.Instance.SimulatedJitterMs + " ms";
        }

        void Update()
        {
            if (Input.GetKeyDown(KeyCode.F3)) panel.SetActive(!panel.activeSelf);
            if (!panel.activeSelf || Time.unscaledTime < nextRefresh) return;
            nextRefresh = Time.unscaledTime + 0.25f;
            var s = NetClient.Instance.Stats;
            sb.Length = 0;
            sb.Append("ping    ").Append(s.PingMs < 0 ? "--" : s.PingMs.ToString("0")).Append(" ms\n");
            sb.Append("jitter  ").Append(s.JitterMs.ToString("0.0")).Append(" ms\n");
            sb.Append("tick    ").Append(s.TickHz.ToString("0")).Append(" Hz\n");
            sb.Append("down    ").Append((s.DownBytesPerSec / 1024).ToString("0.00")).Append(" KB/s\n");
            sb.Append("up      ").Append((s.UpBytesPerSec / 1024).ToString("0.00")).Append(" KB/s\n");
            sb.Append("pred. error ").Append(match.Predictor.LastError.ToString("0.0")).Append(" units\n");
            sb.Append("pending inputs ").Append(match.Predictor.PendingCount).Append('\n');
            sb.Append("server clock offset ").Append(NetClient.Instance.Clock.OffsetMs.ToString("0")).Append(" ms");
            if (statsText != null) statsText.text = sb.ToString();
            DrawGraph(s);
        }

        void DrawGraph(NetStats s)
        {
            if (tex == null) return;
            int w = tex.width, h = tex.height;
            var bg = new Color32(10, 14, 28, 220);
            for (int i = 0; i < pixels.Length; i++) pixels[i] = bg;
            for (int i = 0; i < NetStats.HistorySize; i++)
            {
                int bar = Mathf.Clamp(Mathf.RoundToInt(s.PingHistory[i] / graphMaxMs * (h - 1)), 0, h - 1);
                var c = s.PingHistory[i] < 80 ? new Color32(0, 255, 160, 255) : s.PingHistory[i] < 150 ? new Color32(255, 220, 0, 255) : new Color32(255, 60, 90, 255);
                for (int x = i * 4; x < i * 4 + 3; x++)
                    for (int y = 0; y <= bar; y++) pixels[y * w + x] = c;
            }
            tex.SetPixels32(pixels);
            tex.Apply(false);
        }
    }
}
