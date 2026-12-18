// The in-game network panel (F3, design "NETWORK"): server and own address, ping / jitter / tick / down,
// a ping graph, and the demo buttons: Prediction ON/OFF, interpolation delay, lag simulator (added delay + jitter).
// While the panel is open the raw server position of your ship is drawn as a ghost.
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

        [Header("Texts")]
        public TMP_Text sideText, serverText, youText;
        public TMP_Text pingValue, jitterValue, tickValue, downValue;
        public TMP_Text extraText;          // loss, upload, prediction error, pending inputs

        [Header("Buttons")]
        public Button predictionButton, interpButton, lagButton;
        public TMP_Text predictionLabel, interpLabel, lagLabel;
        public Image predictionImage;
        public Sprite spriteOn, spriteOff;

        [Header("Ping graph (RawImage, 298 x 34 design px)")]
        public RawImage graph;
        public int graphWidth = 298, graphHeight = 34;
        public float graphMaxMs = 200f;

        static readonly int[] interpSteps = { 0, 50, 100, 150, 200 };
        // added round-trip delay (ms) and jitter (+- ms)
        static readonly int[] lagDelay = { 0, 50, 100, 200, 300 };
        static readonly int[] lagJitter = { 0, 10, 20, 40, 60 };
        int interpIdx = 2, lagIdx;

        Texture2D tex;
        Color32[] pixels;
        float nextRefresh;

        public bool Visible { get { return panel != null && panel.activeSelf; } }

        void Start()
        {
            foreach (var t in new TMP_Text[] { sideText, serverText, youText, pingValue, jitterValue, tickValue, downValue, extraText, predictionLabel, interpLabel, lagLabel })
                if (t != null) t.richText = false;
            panel.SetActive(false);
            if (predictionButton != null) predictionButton.onClick.AddListener(() => { match.Predictor.Enabled = !match.Predictor.Enabled; Labels(); });
            if (interpButton != null) interpButton.onClick.AddListener(() =>
            {
                interpIdx = (interpIdx + 1) % interpSteps.Length;
                match.InterpolationDelayMs = interpSteps[interpIdx];
                Labels();
            });
            if (lagButton != null) lagButton.onClick.AddListener(() =>
            {
                lagIdx = (lagIdx + 1) % lagDelay.Length;
                NetClient.Instance.SimulatedRttMs = lagDelay[lagIdx];
                NetClient.Instance.SimulatedJitterMs = lagJitter[lagIdx];
                Labels();
            });
            // start from the real interpolation delay
            for (int i = 0; i < interpSteps.Length; i++) if (Mathf.Abs(interpSteps[i] - match.InterpolationDelayMs) < 1f) interpIdx = i;
            if (graph != null)
            {
                tex = new Texture2D(graphWidth, graphHeight, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
                pixels = new Color32[graphWidth * graphHeight];
                graph.texture = tex;
            }
            Labels();
        }

        void Labels()
        {
            bool on = match.Predictor.Enabled;
            if (predictionLabel != null) predictionLabel.text = "Prediction " + (on ? "ON" : "OFF");
            if (predictionImage != null && spriteOn != null) predictionImage.sprite = on ? spriteOn : spriteOff;
            if (interpLabel != null) interpLabel.text = "Interp " + interpSteps[interpIdx] + "ms";
            if (lagLabel != null) lagLabel.text = "Lag sim +" + lagDelay[lagIdx] + "ms" + (lagJitter[lagIdx] > 0 ? " +-" + lagJitter[lagIdx] : "");
        }

        void Update()
        {
            if (Input.GetKeyDown(KeyCode.F3)) panel.SetActive(!panel.activeSelf);
            match.ShowGhost = panel.activeSelf;
            if (!panel.activeSelf || Time.unscaledTime < nextRefresh) return;
            nextRefresh = Time.unscaledTime + 0.25f;
            var net = NetClient.Instance;
            var s = net.Stats;
            bool secure = net.ServerWsUrl != null && net.ServerWsUrl.StartsWith("wss");
            if (sideText != null) sideText.text = (secure ? "wss" : "ws") + "  .  F3";
            if (serverText != null) serverText.text = "server  " + net.ServerWsUrl;
            if (youText != null) youText.text = "you     " + (string.IsNullOrEmpty(net.MyIp) ? "-" : net.MyIp);
            if (pingValue != null)
            {
                pingValue.text = s.PingMs < 0 ? "--" : s.PingMs.ToString("0") + "ms";
                pingValue.color = s.PingMs < 0 ? new Color32(0x8b, 0x93, 0xb8, 255) : s.PingMs < 80 ? new Color32(0xa3, 0xe6, 0x35, 255)
                                  : s.PingMs < 150 ? new Color32(0xfd, 0xe0, 0x47, 255) : new Color32(0xfc, 0xa5, 0xa5, 255);
            }
            if (jitterValue != null) jitterValue.text = s.JitterMs.ToString("0") + "ms";
            if (tickValue != null) tickValue.text = s.TickHz.ToString("0") + "Hz";
            if (downValue != null) downValue.text = (s.DownBytesPerSec / 1024).ToString("0.0") + "KB/s";
            if (extraText != null)
                extraText.text = "loss " + s.LossPct.ToString("0.#") + "%  .  up " + (s.UpBytesPerSec / 1024).ToString("0.0") + " KB/s  .  pred err "
                                 + match.Predictor.LastError.ToString("0.0") + "  .  pending " + match.Predictor.PendingCount;
            DrawGraph(s);
        }

        void DrawGraph(NetStats s)
        {
            if (tex == null) return;
            int w = tex.width, h = tex.height;
            var clear = new Color32(0, 0, 0, 0);
            for (int i = 0; i < pixels.Length; i++) pixels[i] = clear;
            // faint baseline
            for (int x = 0; x < w; x++) pixels[x] = new Color32(0x78, 0x8c, 0xff, 50);
            var line = new Color32(0x22, 0xd3, 0xee, 255);
            int n = NetStats.HistorySize;
            int px = 0, py = 0;
            for (int i = 0; i < n; i++)
            {
                int x = Mathf.RoundToInt(i / (float)(n - 1) * (w - 1));
                int y = Mathf.Clamp(Mathf.RoundToInt(s.PingHistory[i] / graphMaxMs * (h - 3)) + 1, 1, h - 2);
                if (i > 0) Line(px, py, x, y, line);
                px = x; py = y;
            }
            tex.SetPixels32(pixels);
            tex.Apply(false);
        }

        void Line(int x0, int y0, int x1, int y1, Color32 c)
        {
            int w = tex.width, h = tex.height;
            int dx = Mathf.Abs(x1 - x0), dy = -Mathf.Abs(y1 - y0), sx = x0 < x1 ? 1 : -1, sy = y0 < y1 ? 1 : -1, err = dx + dy;
            while (true)
            {
                for (int oy = 0; oy <= 1; oy++)
                    if (x0 >= 0 && x0 < w && y0 + oy >= 0 && y0 + oy < h) pixels[(y0 + oy) * w + x0] = c;
                if (x0 == x1 && y0 == y1) break;
                int e2 = 2 * err;
                if (e2 >= dy) { err += dy; x0 += sx; }
                if (e2 <= dx) { err += dx; y0 += sy; }
            }
        }
    }
}
