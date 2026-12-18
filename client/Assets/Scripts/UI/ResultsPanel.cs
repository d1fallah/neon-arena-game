// End-of-match screen: winner, why the match ended, and the final scoreboard. Shown on top of the lobby
// when match_end arrives; closes with the button, or by itself after a few seconds. Names are plain text.
using System.Text;
using NeonArena.Net;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace NeonArena.UI
{
    public class ResultsPanel : MonoBehaviour
    {
        public GameObject root;                 // the dim overlay + card; this component's object stays active
        public TMP_Text titleText, subtitleText, listText;
        public Button continueButton;
        public float autoCloseSeconds = 15f;

        float closeAt;
        NetClient subscribedTo;

        void Start()
        {
            foreach (var t in new TMP_Text[] { titleText, subtitleText, listText }) if (t != null) t.richText = false;
            if (root != null) root.SetActive(false);
            if (continueButton != null) continueButton.onClick.AddListener(Hide);
            Subscribe();
        }

        void Subscribe()
        {
            var n = NetClient.Instance;
            if (n == null || subscribedTo == n) return;
            subscribedTo = n;
            n.OnMatchEnd += Show;
            n.OnMatchStart += OnStart;
        }

        void OnDestroy()
        {
            if (subscribedTo == null) return;
            subscribedTo.OnMatchEnd -= Show;
            subscribedTo.OnMatchStart -= OnStart;
        }

        void OnStart(MatchStart _) { Hide(); }

        void Show(MatchEnd e)
        {
            if (root == null) return;
            int me = NetClient.Instance != null ? NetClient.Instance.MyPid : -1;
            bool teamsMode = e.teamScores != null && e.teamScores.Length == 2;
            int myTeam = -1;
            if (teamsMode && e.scores != null) foreach (var s in e.scores) if (s.pid == me) myTeam = s.team;
            if (teamsMode)
            {
                bool draw = e.winnerTeam < 0;
                bool won = !draw && e.winnerTeam == myTeam;
                string tn = e.winnerTeam == 0 ? "CYAN" : "PINK";
                if (titleText != null) titleText.text = draw ? "DRAW" : won ? "VICTORY" : "DEFEAT";
                if (subtitleText != null) subtitleText.text = (draw ? "Teams tied" : tn + " team wins") + "  " + e.teamScores[0] + " : " + e.teamScores[1];
                var tb = new StringBuilder();
                if (e.scores != null)
                    for (int i = 0; i < e.scores.Length; i++)
                    {
                        var s = e.scores[i];
                        tb.Append(s.team == 0 ? "[CYAN]  " : "[PINK]  ").Append(s.name).Append(s.pid == me ? "  (you)" : "")
                          .Append("\n      ").Append(s.kills).Append(" K / ").Append(s.deaths).Append(" D\n");
                    }
                if (listText != null) listText.text = tb.ToString();
                root.SetActive(true);
                closeAt = Time.unscaledTime + autoCloseSeconds;
                return;
            }
            string winnerName = null;
            var sb = new StringBuilder();
            if (e.scores != null)
                for (int i = 0; i < e.scores.Length; i++)
                {
                    var s = e.scores[i];
                    if (s.pid == e.winner) winnerName = s.name;
                    sb.Append(i + 1).Append(".  ").Append(s.name).Append(s.pid == me ? "  (you)" : "")
                      .Append("\n      ").Append(s.score).Append(" pts   ").Append(s.kills).Append(" K / ").Append(s.deaths).Append(" D\n");
                }
            bool none = e.winner == Wire.NoPlayer;
            bool iWon = !none && e.winner == me;
            if (titleText != null) titleText.text = none ? "MATCH OVER" : iWon ? "VICTORY" : "DEFEAT";
            if (subtitleText != null)
            {
                string why = e.reason == "score" ? "first to the target score" : e.reason == "time" ? "time limit reached" :
                             e.reason == "forfeit" ? "everyone else left" : "";
                subtitleText.text = (none ? "No winner" : (winnerName ?? "Player") + " wins") + (why.Length > 0 ? " - " + why : "");
            }
            if (listText != null) listText.text = sb.ToString();
            root.SetActive(true);
            closeAt = Time.unscaledTime + autoCloseSeconds;
        }

        void Hide() { if (root != null) root.SetActive(false); }

        void Update()
        {
            if (subscribedTo == null) Subscribe();
            if (root != null && root.activeSelf && Time.unscaledTime >= closeAt) Hide();
        }
    }
}
