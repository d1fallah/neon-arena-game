// The first screen after opening an invite link (/?room=K7QX): a popup over the dimmed arena.
//   Step 1: welcome + name (3-16 characters, live counter, Random button, default Pilot_####).
//   Step 2: how to play, then "Join room K7QX".
// Nothing connects before the player clicks "Join". That click also unlocks browser audio.
// Names are plain text: every TMP_Text used here has richText = false.
using System;
using NeonArena.Audio;
using NeonArena.Net;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace NeonArena.UI
{
    public class JoinPopup : MonoBehaviour
    {
        public const string NameKey = "neon.name";

        [Header("Panels")]
        public GameObject root;            // the whole popup (dim background included)
        public GameObject step1, step2;

        [Header("Step 1")]
        public TMP_InputField nameField;   // set Character Limit to 16 in the inspector as a convenience; the server re-checks
        public TMP_Text counterText;       // "7/16"
        public TMP_Text nameHint;          // "3 to 16 characters"
        public Button randomButton, nextButton;

        [Header("Step 2")]
        public Button joinButton, backButton;
        public TMP_Text joinButtonLabel;   // "Join room K7QX" / "Create a room"
        public TMP_Text errorText;

        /// <summary>Raised after the name is chosen and the player clicked Join. room == null means "create a new room".</summary>
        public event Action<string, string> Confirmed;

        public string RoomCode { get; private set; }
        readonly System.Random rng = new System.Random();

        void Awake()
        {
            foreach (var t in new TMP_Text[] { counterText, nameHint, joinButtonLabel, errorText })
                if (t != null) t.richText = false;
            if (nameField != null && nameField.textComponent != null) nameField.textComponent.richText = false;
        }

        void Start()
        {
            RoomCode = UrlUtil.NormalizeRoom(UrlUtil.QueryParam(Application.absoluteURL, "room"));
            string saved = PlayerPrefs.GetString(NameKey, "");
            nameField.text = string.IsNullOrEmpty(saved) ? NameRules.Default(rng) : saved;
            nameField.onValueChanged.AddListener(_ => Validate());
            randomButton.onClick.AddListener(() => { Click(); nameField.text = NameRules.Random(rng); });
            nextButton.onClick.AddListener(() => { Click(); Show(2); });
            backButton.onClick.AddListener(() => { Click(); Show(1); });
            joinButton.onClick.AddListener(OnJoin);
            joinButtonLabel.text = RoomCode != null ? "Join room " + RoomCode : "Create a room";
            if (errorText != null) errorText.text = "";
            Validate();
            Show(1);
            root.SetActive(true);
            // returning players with a saved name still see the popup (for the tutorial), name pre-filled
        }

        void Validate()
        {
            string clean;
            bool ok = NameRules.IsValid(nameField.text, out clean);
            counterText.text = NameRules.Length(clean) + "/" + NameRules.Max;
            nextButton.interactable = ok;
            if (nameHint != null) nameHint.text = ok ? "" : "Use " + NameRules.Min + " to " + NameRules.Max + " characters";
        }

        void Show(int step) { step1.SetActive(step == 1); step2.SetActive(step == 2); }

        static void Click() { if (AudioManager.Instance != null) AudioManager.Instance.Click(); }

        void OnJoin()
        {
            string clean;
            if (!NameRules.IsValid(nameField.text, out clean)) { Show(1); return; }
            PlayerPrefs.SetString(NameKey, clean);
            PlayerPrefs.Save();
            // This click is the user gesture browsers require before audio may start.
            if (AudioManager.Instance != null) { AudioManager.Instance.StartMenuMusic(); AudioManager.Instance.Click(); }
            joinButton.interactable = false;
            root.SetActive(false);
            if (Confirmed != null) Confirmed(RoomCode, clean);
        }

        /// <summary>Back to the first step after the player quit a room.</summary>
        public void Reopen()
        {
            if (errorText != null) errorText.text = "";
            joinButton.interactable = true;
            Validate();
            Show(1);
            root.SetActive(true);
        }

        /// <summary>Called by the lobby when the server rejected the join (room full, not found, name invalid...).</summary>
        public void ShowError(string message)
        {
            root.SetActive(true);
            Show(2);
            joinButton.interactable = true;
            if (errorText != null) errorText.text = message;
        }
    }
}
