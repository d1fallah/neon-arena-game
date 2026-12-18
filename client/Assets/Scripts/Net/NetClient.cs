// The one WebSocket to the server. Everything else in the game talks to the network through this class.
//  - URL is built from the page address (Application.absoluteURL) so the same build works on localhost,
//    the LAN and behind a Cloudflare tunnel (https -> wss). Never hard-coded.
//  - Incoming frames are routed by their first byte: '{' = JSON, 1..5 = binary (docs/protocol.md).
//  - Both directions pass through a LagSimulator (network panel) that keeps order.
//  - On an unexpected close it reconnects with the session token (kept in sessionStorage, per tab).
using System;
using System.Collections.Generic;
using System.Text;
using NativeWebSocket;
using UnityEngine;

namespace NeonArena.Net
{
    [DefaultExecutionOrder(-1000)] // Instance must exist before any other script's OnEnable
    public class NetClient : MonoBehaviour
    {
        public static NetClient Instance { get; private set; }

        [Header("Editor / desktop only (WebGL derives the URL from the page)")]
        public string editorServerUrl = "http://localhost:8080";
        [Header("What we ask the server to send us")]
        public bool binaryProtocol = true;
        public bool deltaSnapshots = true;

        // ---- events (all raised on the main thread, from Update) ----
        public event Action<Welcome> OnWelcome;
        public event Action<RoomCreated> OnRoomCreated;
        public event Action<RoomJoined> OnRoomJoined;
        public event Action<PlayerList> OnPlayerList;
        public event Action<MatchStart> OnMatchStart;
        public event Action<MatchEnd> OnMatchEnd;
        public event Action<Snapshot> OnSnapshot;
        public event Action<uint, GameEvent[]> OnEvents;
        public event Action<ErrorMsg> OnError;
        public event Action<string> OnStatus; // "connecting", "open", "closed", "reconnecting"

        public readonly NetStats Stats = new NetStats();
        public readonly ClockSync Clock = new ClockSync();
        public readonly LagSimulator LagOut = new LagSimulator();
        public readonly LagSimulator LagIn = new LagSimulator();

        public string PageUrl { get; private set; }
        public string ServerWsUrl { get; private set; }
        public string Token { get; private set; }
        public string MyId { get; private set; }
        public string MyIp { get; private set; }
        public int MyPid { get; set; } = -1;
        public bool IsOpen { get { return ws != null && ws.State == WebSocketState.Open; } }

        /// <summary>Extra round-trip delay the lag simulator adds (ms). Split evenly over both directions.</summary>
        public float SimulatedRttMs
        {
            get { return LagOut.DelayMs + LagIn.DelayMs; }
            set { LagOut.DelayMs = LagIn.DelayMs = Mathf.Max(0, value) / 2f; }
        }
        public float SimulatedJitterMs
        {
            get { return LagOut.JitterMs; }
            set { LagOut.JitterMs = LagIn.JitterMs = Mathf.Max(0, value); }
        }

        WebSocket ws;
        readonly SnapshotDecoder decoder = new SnapshotDecoder();
        bool wantOpen, reconnecting;
        float nextPing, reconnectAt;
        int reconnectTries;
        uint lastPingSent;

        static double LocalMs { get { return Time.realtimeSinceStartupAsDouble * 1000.0; } }
        public double ServerNowMs { get { return Clock.ServerNow(LocalMs); } }

        void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(gameObject); return; }
            Instance = this;
            DontDestroyOnLoad(gameObject);
            PageUrl = Application.absoluteURL;
            if (string.IsNullOrEmpty(PageUrl) || UrlUtil.Origin(PageUrl) == null) PageUrl = editorServerUrl;
            foreach (string a in Environment.GetCommandLineArgs())
                if (a.StartsWith("-server=", StringComparison.Ordinal)) PageUrl = a.Substring(8);
            Token = ClipboardBridge.SessionGet("neon.token");
        }

        // ---- connecting ----

        public void Connect()
        {
            if (ws != null && (ws.State == WebSocketState.Open || ws.State == WebSocketState.Connecting)) return;
            wantOpen = true;
            Open();
        }

        async void Open()
        {
            string q = "proto=" + (binaryProtocol ? "binary" : "json") + "&delta=" + (deltaSnapshots ? "1" : "0");
            string url = UrlUtil.WsUrlFromPage(PageUrl, "/ws", q);
            ServerWsUrl = url == null ? "" : (q != null && url.Contains("?") ? url.Substring(0, url.IndexOf('?')) : url);
            if (url == null) { Fail("bad_url", "Cannot build a WebSocket URL from '" + PageUrl + "'"); return; }
            decoder.Reset();
            LagIn.Clear(); LagOut.Clear();
            ws = new WebSocket(url);
            ws.OnOpen += HandleOpen;
            ws.OnMessage += HandleRaw;
            ws.OnError += e => Debug.LogWarning("[net] socket error: " + e);
            ws.OnClose += HandleClose;
            Status(reconnecting ? "reconnecting" : "connecting");
            try { await ws.Connect(); }
            catch (Exception e) { Debug.LogWarning("[net] connect failed: " + e.Message); }
        }

        public void Disconnect()
        {
            wantOpen = false;
            Token = null;
            ClipboardBridge.SessionSet("neon.token", "");
            if (ws != null) { var s = ws; ws = null; s.CancelConnection(); s.Close(); }
            Status("closed");
        }

        void HandleOpen()
        {
            Status("open");
            Stats.Reset();
            reconnectTries = 0;
            nextPing = 0;
            if (reconnecting && !string.IsNullOrEmpty(Token))
                SendJson(new ReconnectMsg { token = Token });
            reconnecting = false;
        }

        void HandleClose(WebSocketCloseCode code)
        {
            Status("closed");
            if (!wantOpen) return;
            // unexpected: try to come back to the same slot with the session token
            reconnecting = !string.IsNullOrEmpty(Token);
            reconnectAt = Time.unscaledTime + Mathf.Min(5f, 0.5f * (1 << Mathf.Min(reconnectTries, 4)));
            reconnectTries++;
        }

        void Fail(string code, string msg)
        {
            Debug.LogError("[net] " + msg);
            if (OnError != null) OnError(new ErrorMsg { type = MsgTypes.Error, code = code, message = msg });
        }

        void Status(string s) { if (OnStatus != null) OnStatus(s); }

        // ---- sending ----

        public void SendJson(object msg) { SendRaw(Encoding.UTF8.GetBytes(JsonUtility.ToJson(msg)), true); }

        public void CreateRoom(string name, string mode) { SendJson(new CreateRoomMsg { name = name, mode = mode }); }
        public void JoinRoom(string room, string name) { SendJson(new JoinRoomMsg { room = room, name = name }); }
        public void SetReady(bool ready) { SendJson(new ReadyMsg { ready = ready }); }
        public void SetMode(string mode) { SendJson(new SettingsMsg { mode = mode }); }
        public void StartMatch() { SendJson(new SimpleMsg { type = MsgTypes.Start }); }
        public void LeaveRoom() { SendJson(new SimpleMsg { type = MsgTypes.Leave }); }

        /// <summary>Sends 1..4 consecutive inputs (binary or JSON, following the negotiated protocol).</summary>
        public void SendInputs(uint baseSeq, InputItem[] items, int count)
        {
            uint vt = (uint)(long)Math.Max(0, ServerNowMs - InterpolationDelayMs);
            if (binaryProtocol) { SendRaw(BinaryCodec.EncodeInput(baseSeq, vt, items, count), false); return; }
            for (int i = 0; i < count; i++)
                SendJson(new InputJson { seq = baseSeq + i, buttons = items[i].Buttons, aim = items[i].Aim, vt = vt });
        }

        /// <summary>Set by the match view: how far in the past remote ships are drawn (sent as input.vt for lag compensation).</summary>
        public float InterpolationDelayMs = 100f;

        void SendRaw(byte[] data, bool text)
        {
            if (!IsOpen) return;
            Stats.OnSent(data.Length + 6); // payload + typical WebSocket frame header
            if (LagOut.Bypass) Transmit(data, text);
            else LagOut.Enqueue(data, text, LocalMs);
        }

        void Transmit(byte[] data, bool text)
        {
            if (!IsOpen) return;
            if (text) ws.SendText(Encoding.UTF8.GetString(data)); else ws.Send(data);
        }

        // ---- receiving ----

        void HandleRaw(byte[] data)
        {
            Stats.OnReceived(data.Length + 2);
            bool text = data.Length > 0 && data[0] == (byte)'{';
            if (LagIn.Bypass) Route(data, text);
            else LagIn.Enqueue(data, text, LocalMs);
        }

        void Route(byte[] data, bool text)
        {
            if (data.Length == 0) return;
            if (text) { RouteJson(Encoding.UTF8.GetString(data)); return; }
            switch (data[0])
            {
                case Wire.BSnapshot:
                {
                    Snapshot s = decoder.Decode(data);
                    if (s != null) DeliverSnapshot(s);
                    break;
                }
                case Wire.BEvent:
                {
                    uint tick; GameEvent[] ev;
                    if (BinaryCodec.DecodeEvents(data, out tick, out ev) && OnEvents != null) OnEvents(tick, ev);
                    break;
                }
                case Wire.BPing:
                {
                    uint t;
                    if (BinaryCodec.DecodePing(data, out t)) SendRaw(BinaryCodec.EncodePong(t), false);
                    break;
                }
                case Wire.BPong:
                {
                    uint t, st;
                    if (BinaryCodec.DecodePong(data, out t, out st)) OnPong(t, st);
                    break;
                }
            }
        }

        void DeliverSnapshot(Snapshot s)
        {
            Stats.OnSnapshot();
            Stats.OnSnapshotTick(s.Tick);
            if (OnSnapshot != null) OnSnapshot(s);
        }

        void OnPong(uint t, uint st)
        {
            double now = LocalMs;
            double rtt = (uint)((uint)now - t);
            Stats.OnRtt(rtt);
            if (st != 0) Clock.AddSample(now, rtt, st);
        }

        void RouteJson(string json)
        {
            var head = JsonUtility.FromJson<MsgType>(json);
            if (head == null || head.type == null) return;
            switch (head.type)
            {
                case MsgTypes.Welcome:
                {
                    var w = JsonUtility.FromJson<Welcome>(json);
                    Token = w.token; MyId = w.id; MyIp = w.ip;
                    ClipboardBridge.SessionSet("neon.token", w.token);
                    if (w.st != 0) Clock.Seed(LocalMs, w.st);
                    if (OnWelcome != null) OnWelcome(w);
                    break;
                }
                case MsgTypes.RoomCreated: if (OnRoomCreated != null) OnRoomCreated(JsonUtility.FromJson<RoomCreated>(json)); break;
                case MsgTypes.RoomJoined:
                {
                    var r = JsonUtility.FromJson<RoomJoined>(json);
                    MyPid = r.pid;
                    if (OnRoomJoined != null) OnRoomJoined(r);
                    break;
                }
                case MsgTypes.PlayerList: if (OnPlayerList != null) OnPlayerList(JsonUtility.FromJson<PlayerList>(json)); break;
                case MsgTypes.MatchStart:
                {
                    var m = JsonUtility.FromJson<MatchStart>(json);
                    MyPid = m.pid;
                    if (OnMatchStart != null) OnMatchStart(m);
                    break;
                }
                case MsgTypes.MatchEnd: if (OnMatchEnd != null) OnMatchEnd(JsonUtility.FromJson<MatchEnd>(json)); break;
                case MsgTypes.Error:
                {
                    var e = JsonUtility.FromJson<ErrorMsg>(json);
                    if (e.code == ErrorCodes.BadToken) { Token = null; ClipboardBridge.SessionSet("neon.token", ""); }
                    if (OnError != null) OnError(e);
                    break;
                }
                case MsgTypes.Snapshot: DeliverSnapshot(JsonConvert.ToSnapshot(JsonUtility.FromJson<SnapshotJson>(json))); break;
                case MsgTypes.Event:
                {
                    var ej = JsonUtility.FromJson<EventsJson>(json);
                    if (OnEvents != null) OnEvents((uint)ej.tick, JsonConvert.ToEvents(ej));
                    break;
                }
                case MsgTypes.Ping:
                    SendJson(new PongJson { type = MsgTypes.Pong, t = JsonUtility.FromJson<PingJson>(json).t });
                    break;
                case MsgTypes.Pong:
                {
                    var p = JsonUtility.FromJson<PongJson>(json);
                    OnPong((uint)p.t, (uint)p.st);
                    break;
                }
            }
        }

        // ---- per-frame work ----

        void Update()
        {
#if !UNITY_WEBGL || UNITY_EDITOR
            if (ws != null) ws.DispatchMessageQueue();
#endif
            double now = LocalMs;
            LagIn.Pump(now, Route);
            LagOut.Pump(now, Transmit);
            Stats.Tick(Time.unscaledTimeAsDouble);

            if (IsOpen && Time.unscaledTime >= nextPing)
            {
                nextPing = Time.unscaledTime + 1f;
                lastPingSent = (uint)now;
                if (binaryProtocol) SendRaw(BinaryCodec.EncodePing(lastPingSent), false);
                else SendJson(new PingJson { type = MsgTypes.Ping, t = lastPingSent });
            }
            if (wantOpen && !IsOpen && (ws == null || ws.State == WebSocketState.Closed) && Time.unscaledTime >= reconnectAt && reconnectTries > 0)
            {
                reconnectAt = float.MaxValue;
                Open();
            }
        }

        async void OnApplicationQuit()
        {
            wantOpen = false;
            if (ws != null) await ws.Close();
        }
    }
}
