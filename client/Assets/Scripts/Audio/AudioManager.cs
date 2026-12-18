// Music and sound effects. One AudioMixer with two groups (Music, SFX), each with an exposed volume
// parameter ("MusicVolume", "SFXVolume"). Muting sets the group to -80 dB, unmuting to 0 dB; both choices
// are saved in PlayerPrefs. Effects are played from events, never streamed over the network.
// Browsers block audio until the first click: call StartMenuMusic() from the join popup's click handler,
// never at page load.
using NeonArena.Net;
using UnityEngine;
using UnityEngine.Audio;

namespace NeonArena.Audio
{
    public enum Sfx
    {
        Shoot, Hit, Explosion, PickupShield, PickupOverdrive, PickupMine, Dash, MineArmed, MineExploded,
        StormWarning, Double, Triple, Rampage, UiClick, Countdown, Victory,
    }

    public class AudioManager : MonoBehaviour
    {
        public static AudioManager Instance { get; private set; }

        public AudioMixer mixer;
        public AudioMixerGroup musicGroup, sfxGroup;
        public AudioSource musicSource;
        public AudioClip menuMusic, matchMusic;
        [Tooltip("Clip per Sfx enum value, in enum order. Missing clips are skipped.")]
        public AudioClip[] sfxClips = new AudioClip[16];
        public float maxHearDistance = 20f; // Unity units: volume fades to 0 beyond this for other players' sounds

        const string MusicKey = "neon.music", SfxKey = "neon.sfx";
        public bool MusicOn { get; private set; }
        public bool SfxOn { get; private set; }
        bool started;

        void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(gameObject); return; }
            Instance = this;
            DontDestroyOnLoad(gameObject);
            MusicOn = PlayerPrefs.GetInt(MusicKey, 1) != 0;
            SfxOn = PlayerPrefs.GetInt(SfxKey, 1) != 0;
            Apply();
        }

        void Apply()
        {
            // Mute the source itself as well, so the music button works even when the mixer is not assigned.
            if (musicSource != null) musicSource.mute = !MusicOn;
            if (mixer == null) return;
            mixer.SetFloat("MusicVolume", MusicOn ? 0f : -80f);
            mixer.SetFloat("SFXVolume", SfxOn ? 0f : -80f);
        }

        public void SetMusic(bool on) { MusicOn = on; PlayerPrefs.SetInt(MusicKey, on ? 1 : 0); PlayerPrefs.Save(); Apply(); }
        public void SetSfx(bool on) { SfxOn = on; PlayerPrefs.SetInt(SfxKey, on ? 1 : 0); PlayerPrefs.Save(); Apply(); }

        /// <summary>Call from a click handler (autoplay rule). Safe to call again.</summary>
        public void StartMenuMusic() { PlayMusic(menuMusic); }
        public void StartMatchMusic() { PlayMusic(matchMusic); }

        void PlayMusic(AudioClip clip)
        {
            if (musicSource == null || clip == null) return;
            if (started && musicSource.clip == clip && musicSource.isPlaying) return;
            started = true;
            musicSource.outputAudioMixerGroup = musicGroup;
            musicSource.loop = true;
            musicSource.mute = !MusicOn;
            musicSource.clip = clip;
            musicSource.Play();
        }

        public void Click() { Play(Sfx.UiClick, Vector3.zero, false); }

        /// <summary>Plays an effect. Spatial sounds (other players) fade with distance from the camera.</summary>
        public void Play(Sfx sfx, Vector3 pos, bool spatial)
        {
            int i = (int)sfx;
            if (!SfxOn || i >= sfxClips.Length || sfxClips[i] == null) return;
            float vol = 1f;
            if (spatial && Camera.main != null)
            {
                float d = Vector2.Distance(pos, Camera.main.transform.position);
                vol = Mathf.Clamp01(1f - d / maxHearDistance);
                if (vol <= 0.01f) return;
            }
            var go = new GameObject("sfx_" + sfx);
            go.transform.position = pos;
            var src = go.AddComponent<AudioSource>();
            src.clip = sfxClips[i];
            src.outputAudioMixerGroup = sfxGroup;
            src.volume = vol;
            src.spatialBlend = 0f;
            src.Play();
            Destroy(go, sfxClips[i].length + 0.1f);
        }

        /// <summary>Maps a server event to a sound. <paramref name="mine"/> = the event concerns the local player.</summary>
        public void PlayGameEvent(GameEvent e, Vector3 pos, bool mine)
        {
            switch (e.Kind)
            {
                case EventKind.Shot: if (!mine) Play(Sfx.Shoot, pos, true); break; // our own shot played at once
                case EventKind.Hit: Play(Sfx.Hit, pos, !mine); break;
                case EventKind.Kill: Play(Sfx.Explosion, pos, true); break;
                case EventKind.Pickup:
                    Play(e.A == 1 ? Sfx.PickupShield : e.A == 2 ? Sfx.PickupOverdrive : e.A == 4 ? Sfx.MineArmed : Sfx.PickupMine, pos, !mine);
                    break;
                case EventKind.Streak: Play(e.A >= 4 ? Sfx.Rampage : e.A == 3 ? Sfx.Triple : Sfx.Double, Vector3.zero, false); break;
                case EventKind.StormWarning: Play(Sfx.StormWarning, Vector3.zero, false); break;
                case EventKind.MineArmed: Play(Sfx.MineArmed, pos, true); break;
                case EventKind.MineExploded: Play(Sfx.MineExploded, pos, true); break;
                case EventKind.Dash: if (!mine) Play(Sfx.Dash, pos, true); break;
            }
        }
    }
}
