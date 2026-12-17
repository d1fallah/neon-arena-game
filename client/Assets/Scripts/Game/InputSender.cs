// Reads the keyboard and mouse, steps the local prediction at a fixed 60 Hz and sends the inputs.
// One input = one 1/60 s step. The server applies them one by one (no client dt), so the client and the
// server integrate the same sequence. Inputs go out in bundles of up to 4 once per rendered frame.
using NeonArena.Net;
using UnityEngine;

namespace NeonArena.Game
{
    public class InputSender : MonoBehaviour
    {
        public MatchView match;
        public Camera cam;
        public const float Step = 1f / 60f;

        float acc;
        readonly InputItem[] bundle = new InputItem[Wire.MaxBundle];
        public System.Action DashStarted; // play the dash sound immediately (prediction)
        public System.Action FirePressed;

        /// <summary>False while a menu or chat has focus.</summary>
        public bool Enabled = true;

        void Start()
        {
            // instant local feedback (prediction): own shot spawns and sounds at once, own dash sounds at once
            if (match != null) FirePressed += match.OnLocalFire;
            DashStarted += () =>
            {
                var a = NeonArena.Audio.AudioManager.Instance;
                if (a != null && match != null) a.Play(NeonArena.Audio.Sfx.Dash, match.ToUnity(match.Predictor.X, match.Predictor.Y), false);
            };
        }

        void Update()
        {
            if (match == null || !match.InMatch || NetClient.Instance == null || !NetClient.Instance.IsOpen) { acc = 0; return; }
            acc += Mathf.Min(Time.unscaledDeltaTime, 0.1f);
            byte buttons = Enabled ? ReadButtons() : (byte)0;
            ushort aim = Enabled ? ReadAim() : (ushort)0;
            if ((buttons & Buttons.Fire) != 0 && FirePressed != null) FirePressed();

            int n = 0;
            uint baseSeq = 0;
            while (acc >= Step)
            {
                acc -= Step;
                bool dashed;
                uint seq = match.Predictor.Apply(buttons, out dashed);
                if (dashed && DashStarted != null) DashStarted();
                if (n == 0) baseSeq = seq;
                bundle[n++] = new InputItem(buttons, aim);
                if (n == Wire.MaxBundle)
                {
                    NetClient.Instance.SendInputs(baseSeq, bundle, n);
                    n = 0;
                }
            }
            if (n > 0) NetClient.Instance.SendInputs(baseSeq, bundle, n);
        }

        static byte ReadButtons()
        {
            byte b = 0;
            if (Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow)) b |= Buttons.Up;
            if (Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow)) b |= Buttons.Down;
            if (Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftArrow)) b |= Buttons.Left;
            if (Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow)) b |= Buttons.Right;
            if (Input.GetMouseButton(0) || Input.GetKey(KeyCode.Space)) b |= Buttons.Fire;
            if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)) b |= Buttons.Dash;
            if (Input.GetKey(KeyCode.E) || Input.GetMouseButton(1)) b |= Buttons.Mine;
            return b;
        }

        ushort ReadAim()
        {
            if (cam == null) cam = Camera.main;
            if (cam == null) return 0;
            Vector3 mouse = cam.ScreenToWorldPoint(Input.mousePosition);
            Vector3 me = match.ToUnity(match.Predictor.X, match.Predictor.Y);
            double rad = System.Math.Atan2(mouse.y - me.y, mouse.x - me.x); // y up, same as the server
            return Quant.Ang(rad);
        }
    }
}
