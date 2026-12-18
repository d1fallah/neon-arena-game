// Lobby screen logic: connect after the join popup, create or join the room, show the player list
// (name, IP, ping, ready), invite link (copy / share / QR), mode selection, ready and start buttons.
using System.Collections;
using System.Text;
using NeonArena.Audio;
using NeonArena.Game;
using NeonArena.Net;
using TMPro;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;

namespace NeonArena.UI
{
    public class LobbyController : MonoBehaviour
    {
        public JoinPopup popup;
        public MatchView match;
        public GameObject lobbyPanel, matchPanel;

        [Header("Room panel")]
        public TMP_Text roomCodeText;
        public TMP_InputField inviteField;     // selectable fallback if copying fails
        public Button copyButton, shareButton;
        public TMP_Text copyFeedback;
        public RawImage qrImage;
        public TMP_Text statusText;

        [Header("Player list (one row prefab with 4 TMP_Text children: name, ip, ping, ready)")]
        public Transform listRoot;
        public GameObject rowPrefab;

        [Header("Controls")]
        public Button readyButton, startButton;
        public Button quitLobbyButton, quitMatchButton;   // leave the room and go back to the join popup
        public Button[] modeChips;             // 4 buttons in the order of 'modes' (ffa, teams, koth, lag_roulette)
        public Sprite chipNormal, chipSelected, chipLag;
        public TMP_Text connText, countText, hintText;   // header connection line, "6 / 8 . 4 ready", footer hint
        public GameObject emptySlotRow;        // "Waiting for players" row (optional)
        public TMP_Text emptySlotText;
        public Button leaveButton;

        string[] modes = { "ffa", "teams", "koth", "lag_roulette" };
        bool ready;
        int modeIndex;
        static readonly Color[] palette =
        {
            new Color32(0x22,0xd3,0xee,255), new Color32(0xf4,0x72,0xb6,255), new Color32(0xa3,0xe6,0x35,255),
            new Color32(0xfb,0x92,0x3c,255), new Color32(0xa7,0x8b,0xfa,255), new Color32(0xe6,0xe9,0xf5,255),
            new Color32(0xfa,0xcc,0x15,255), new Color32(0x2d,0xd4,0xbf,255),
        };
        string pendingRoom, pendingName;
        string currentRoom;
        bool isHost;
        NetClient net;

        void Start()
        {
            net = NetClient.Instance;
            foreach (var t in new TMP_Text[] { roomCodeText, copyFeedback, statusText })
                if (t != null) t.richText = false;
            net.OnWelcome += OnWelcome;
            net.OnRoomCreated += r => { currentRoom = r.room; ShowRoom(); };
            net.OnRoomJoined += r => { currentRoom = r.room; isHost = r.host; ShowRoom(); };
            net.OnPlayerList += OnPlayerList;
            net.OnError += OnError;
            net.OnStatus += s => { if (statusText != null) statusText.text = s == "open" ? "" : s; };
            net.OnMatchStart += _ =>
            {
                lobbyPanel.SetActive(false); matchPanel.SetActive(true);
                if (AudioManager.Instance != null) { AudioManager.Instance.StartMatchMusic(); AudioManager.Instance.Play(Sfx.Countdown, Vector3.zero, false); }
            };
            net.OnMatchEnd += _ =>
            {
                lobbyPanel.SetActive(true); matchPanel.SetActive(false);
                ready = false;
                if (AudioManager.Instance != null) { AudioManager.Instance.StartMenuMusic(); AudioManager.Instance.Play(Sfx.Victory, Vector3.zero, false); }
            };

            popup.Confirmed += (room, name) => { pendingRoom = room; pendingName = name; net.Connect(); };
            readyButton.onClick.AddListener(() => { ready = !ready; net.SetReady(ready); Click(); });
            startButton.onClick.AddListener(() => { net.StartMatch(); Click(); });
            copyButton.onClick.AddListener(CopyInvite);
            if (quitLobbyButton != null) quitLobbyButton.onClick.AddListener(Quit);
            if (quitMatchButton != null) quitMatchButton.onClick.AddListener(Quit);
            if (shareButton != null) shareButton.onClick.AddListener(() => ClipboardBridge.Share("Neon Arena", "Join my room " + currentRoom, Invite()));
            for (int i = 0; modeChips != null && i < modeChips.Length; i++)
            {
                int idx = i;
                modeChips[i].onClick.AddListener(() => { Click(); if (isHost) { SetModeIndex(idx); net.SetMode(modes[idx]); } });
            }
            if (leaveButton != null) leaveButton.onClick.AddListener(Quit);
            foreach (var t in new TMP_Text[] { connText, countText, hintText, emptySlotText }) if (t != null) t.richText = false;
            SetModeIndex(0);
            lobbyPanel.SetActive(true); matchPanel.SetActive(false);
        }

        /// <summary>Tell the server we leave, close the socket a moment later (so the message is flushed),
        /// and show the join popup again. A browser tab cannot be closed from the page, so this is "quit".</summary>
        void Quit()
        {
            Click();
            if (net.IsOpen) net.LeaveRoom();
            StartCoroutine(QuitRoutine());
        }

        IEnumerator QuitRoutine()
        {
            yield return new WaitForSecondsRealtime(0.15f);
            net.Disconnect();
            ready = false; isHost = false; currentRoom = null; pendingName = null;
            lobbyPanel.SetActive(true); matchPanel.SetActive(false);
            if (AudioManager.Instance != null) AudioManager.Instance.StartMenuMusic();
            popup.Reopen();
        }

        void OnWelcome(Welcome w)
        {
            // After a reconnect the server rebinds our slot; nothing to send. First connection: create or join.
            if (!string.IsNullOrEmpty(pendingName))
            {
                if (pendingRoom == null) net.CreateRoom(pendingName, modes[modeIndex]);
                else net.JoinRoom(pendingRoom, pendingName);
                pendingName = null;
            }
        }

        string Invite() { return UrlUtil.InviteLink(net.PageUrl, currentRoom); }

        void ShowRoom()
        {
            if (roomCodeText != null) roomCodeText.text = currentRoom;
            string link = Invite();
            if (inviteField != null) inviteField.text = link;
            StartCoroutine(LoadQr(link));
        }

        void CopyInvite()
        {
            Click();
            bool ok = ClipboardBridge.Copy(Invite());
            if (copyFeedback != null) copyFeedback.text = ok ? "Copied!" : "Select the link and press Ctrl+C";
            if (!ok && inviteField != null) { inviteField.Select(); inviteField.selectionAnchorPosition = 0; inviteField.selectionFocusPosition = inviteField.text.Length; }
        }

        IEnumerator LoadQr(string link)
        {
            if (qrImage == null || string.IsNullOrEmpty(link)) yield break;
            string url = UrlUtil.Origin(net.PageUrl) + "/qr?u=" + UnityWebRequest.EscapeURL(link);
            using (var req = UnityWebRequestTexture.GetTexture(url))
            {
                yield return req.SendWebRequest();
                if (req.result == UnityWebRequest.Result.Success) qrImage.texture = DownloadHandlerTexture.GetContent(req);
            }
        }

        void OnPlayerList(PlayerList l)
        {
            isHost = false;
            foreach (var p in l.players) if (p.pid == net.MyPid && p.host) isHost = true;
            startButton.gameObject.SetActive(isHost);
            for (int i = 0; modeChips != null && i < modeChips.Length; i++) modeChips[i].interactable = isHost;
            for (int i = 0; i < modes.Length; i++) if (modes[i] == l.mode) SetModeIndex(i);

            for (int i = listRoot.childCount - 1; i >= 0; i--) Destroy(listRoot.GetChild(i).gameObject);
            int readyCount = 0, slot = 1;
            foreach (var p in l.players)
            {
                bool me = p.pid == net.MyPid;
                if (p.ready) readyCount++;
                Color col = me ? palette[0] : palette[slot++ % palette.Length];
                var row = Instantiate(rowPrefab, listRoot);
                var cells = row.GetComponentsInChildren<TMP_Text>();
                foreach (var c in cells) c.richText = false; // names are plain text, never markup
                var icon = row.transform.Find("ShipIcon");
                if (icon != null) icon.GetComponent<Image>().color = col;
                if (p.host && me && hostRowSprite != null) row.GetComponent<Image>().sprite = hostRowSprite;
                if (cells.Length >= 4)
                {
                    cells[0].text = p.name + (p.host ? "  - host" : "") + (me ? "  (you)" : "");
                    cells[0].color = col;
                    cells[1].text = p.ip;                       // the server already masks it online
                    if (!p.connected) { cells[2].text = "rejoining..."; cells[2].color = muted; }
                    else
                    {
                        cells[2].text = p.ping + " ms";
                        cells[2].color = p.ping < 80 ? lime : p.ping < 150 ? amber : rose;
                    }
                    cells[3].text = p.ready ? "READY" : "Not ready";
                    cells[3].color = p.ready ? lime : muted;
                    cells[3].fontStyle = p.ready ? FontStyles.Bold : FontStyles.Normal;
                }
            }
            int max = 8;
            if (countText != null) countText.text = l.players.Length + " / " + max + "  .  " + readyCount + " ready";
            if (emptySlotRow != null)
            {
                emptySlotRow.SetActive(l.players.Length < max);
                emptySlotRow.transform.SetAsLastSibling();
                if (emptySlotText != null) emptySlotText.text = "Waiting for players  .  " + (max - l.players.Length) + " open slots";
            }
            if (hintText != null) hintText.text = isHost ? "Match starts when everyone is ready" : "Waiting for the host to start";
        }

        public Sprite hostRowSprite;
        static readonly Color lime = new Color32(0xa3,0xe6,0x35,255), amber = new Color32(0xfa,0xcc,0x15,255),
                              rose = new Color32(0xfb,0x71,0x85,255), muted = new Color32(0x8b,0x93,0xb8,255);

        void SetModeIndex(int i)
        {
            modeIndex = Mathf.Clamp(i, 0, modes.Length - 1);
            for (int k = 0; modeChips != null && k < modeChips.Length; k++)
            {
                bool sel = k == modeIndex, lag = k == 3;
                var img = modeChips[k].GetComponent<Image>();
                var label = modeChips[k].GetComponentInChildren<TMP_Text>();
                if (img != null) img.sprite = lag ? chipLag : sel ? chipSelected : chipNormal;
                if (label != null)
                {
                    label.fontStyle = sel ? FontStyles.Bold : FontStyles.Normal;
                    label.color = lag ? new Color32(0xfd,0xba,0x74,255) : sel ? new Color32(0xa5,0xf3,0xfc,255) : new Color32(0xaa,0xb2,0xd6,255);
                }
            }
        }

        void Update()
        {
            if (connText == null || net == null || !lobbyPanel.activeInHierarchy) return;
            var st = net.Stats;
            connText.text = net.IsOpen
                ? "Connected  .  " + net.ServerWsUrl + "  .  " + (st.PingMs < 0 ? "--" : st.PingMs.ToString("0")) + " ms  .  " + st.TickHz.ToString("0") + " Hz"
                : "Not connected";
        }

        void OnError(ErrorMsg e)
        {
            string text;
            switch (e.code)
            {
                case ErrorCodes.RoomNotFound: text = "That room does not exist or has expired."; break;
                case ErrorCodes.RoomFull: text = "That room is full."; break;
                case ErrorCodes.NameInvalid: text = "Pick another name (3 to 16 characters)."; break;
                case ErrorCodes.RateLimited: text = "Too many attempts. Wait a few seconds."; break;
                case ErrorCodes.NotReady: text = "Everyone must be ready first."; break;
                default: text = e.message; break;
            }
            if (e.code == ErrorCodes.RoomNotFound || e.code == ErrorCodes.RoomFull || e.code == ErrorCodes.NameInvalid || e.code == ErrorCodes.RateLimited)
                popup.ShowError(text);
            else if (statusText != null) statusText.text = text;
        }

        static void Click() { if (AudioManager.Instance != null) AudioManager.Instance.Click(); }
    }
}
