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
        public TMP_Dropdown modeDropdown;      // options: ffa, teams, koth, lag_roulette (values must match the server's mode names)

        string[] modes = { "ffa", "teams", "koth", "lag_roulette" };
        bool ready;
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
            modeDropdown.onValueChanged.AddListener(i => { if (isHost) net.SetMode(modes[Mathf.Clamp(i, 0, modes.Length - 1)]); });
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
                if (pendingRoom == null) net.CreateRoom(pendingName, modes[modeDropdown.value]);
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
            modeDropdown.interactable = isHost;
            for (int i = 0; i < modes.Length; i++) if (modes[i] == l.mode && modeDropdown.value != i) modeDropdown.SetValueWithoutNotify(i);

            for (int i = listRoot.childCount - 1; i >= 0; i--) Destroy(listRoot.GetChild(i).gameObject);
            foreach (var p in l.players)
            {
                var row = Instantiate(rowPrefab, listRoot);
                var cells = row.GetComponentsInChildren<TMP_Text>();
                foreach (var c in cells) c.richText = false; // names are plain text, never markup
                if (cells.Length >= 4)
                {
                    cells[0].text = (p.host ? "* " : "") + p.name + (p.pid == net.MyPid ? " (you)" : "");
                    cells[1].text = p.ip;                       // the server already masks it online
                    cells[2].text = p.connected ? p.ping + " ms" : "rejoining...";
                    cells[3].text = p.ready ? "READY" : "...";
                }
            }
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
