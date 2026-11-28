using UnityEngine;

namespace TsuriIto
{
    public enum MusicMood { Calm, Play, Tense, None, Storm }

    /// <summary>効果音・BGM・環境音を鳴らす。音はすべて SoundSynth で起動時に作る</summary>
    public class GameAudio : MonoBehaviour
    {
        public AudioClip Fire, Hit, Catch, Combo, Fanfare, Warning, Beep, BeepHigh, Whistle, Gong, Tick, Bubble, Click;
        /// <summary>カットインの「ジャーン!」、イワシの群れの「ザザーッ」、マグロ登場のテーマ</summary>
        public AudioClip Sting, Rush, MaguroTheme, Sad;
        AudioClip music, musicTense, musicStorm, ambience;

        AudioSource[] sfx;
        int next;
        AudioSource musicA, musicB, amb;
        MusicMood mood = MusicMood.None;
        AudioSource activeMusic;

        [Range(0, 1)] public float sfxVolume = 0.9f;
        [Range(0, 1)] public float musicVolume = 0.32f;

        void Awake()
        {
            Fire = SoundSynth.Fire(); Hit = SoundSynth.Hit(); Catch = SoundSynth.Catch(); Combo = SoundSynth.Combo();
            Fanfare = SoundSynth.Fanfare(); Warning = SoundSynth.Warning(); Beep = SoundSynth.Beep(880f, 0.14f);
            BeepHigh = SoundSynth.Beep(1320f, 0.3f); Whistle = SoundSynth.Whistle(); Gong = SoundSynth.Gong();
            Tick = SoundSynth.Tick(); Bubble = SoundSynth.Bubble(); Click = SoundSynth.Click();
            music = SoundSynth.Music(false); musicTense = SoundSynth.Music(true); ambience = SoundSynth.Ambience();
            Sting = SoundSynth.Sting(); Sad = SoundSynth.Sad(); Rush = SoundSynth.Rush(); MaguroTheme = SoundSynth.MaguroTheme(); musicStorm = SoundSynth.MusicStorm();

            sfx = new AudioSource[12];
            for (int i = 0; i < sfx.Length; i++) sfx[i] = NewSource(false);
            musicA = NewSource(true); musicB = NewSource(true);
            amb = NewSource(true);
            amb.clip = ambience; amb.volume = 0.35f; amb.Play();
        }

        AudioSource NewSource(bool loop)
        {
            var s = gameObject.AddComponent<AudioSource>();
            s.playOnAwake = false; s.loop = loop; s.spatialBlend = 0f;
            return s;
        }

        /// <summary>効果音を鳴らす。pan: -1 = 左 … 1 = 右（画面上の位置に合わせると気持ちいい）</summary>
        public void Play(AudioClip clip, float volume = 1f, float pitch = 1f, float pan = 0f)
        {
            if (clip == null) return;
            var s = sfx[next];
            next = (next + 1) % sfx.Length;
            s.pitch = pitch;
            s.panStereo = Mathf.Clamp(pan, -1f, 1f);
            s.PlayOneShot(clip, volume * sfxVolume);
        }

        /// <summary>音の左右の位置を、ワールド座標から決める</summary>
        public static float PanOf(Camera cam, Vector3 world)
        {
            if (cam == null) return 0;
            var v = cam.WorldToViewportPoint(world);
            return (v.x - 0.5f) * 1.4f;
        }

        public void SetMood(MusicMood m)
        {
            if (m == mood) return;
            mood = m;
            var clip = m == MusicMood.Tense ? musicTense : m == MusicMood.Storm ? musicStorm : m == MusicMood.None ? null : music;
            if (clip != null && activeMusic != null && activeMusic.clip == clip && activeMusic.isPlaying)
            {
                activeMusic.pitch = m == MusicMood.Calm ? 0.94f : 1f;
                return;
            }
            // クロスフェードで切り替える
            var from = activeMusic;
            var to = activeMusic == musicA ? musicB : musicA;
            if (clip != null)
            {
                to.clip = clip;
                to.pitch = m == MusicMood.Calm ? 0.94f : 1f;
                to.volume = 0;
                to.Play();
                activeMusic = to;
            }
            else activeMusic = null;
            fadeFrom = from;
        }

        AudioSource fadeFrom;

        void Update()
        {
            float target = mood == MusicMood.Calm ? musicVolume * 0.75f : musicVolume;
            if (activeMusic != null) activeMusic.volume = Mathf.MoveTowards(activeMusic.volume, target, Time.unscaledDeltaTime * 0.6f);
            if (fadeFrom != null && fadeFrom != activeMusic)
            {
                fadeFrom.volume = Mathf.MoveTowards(fadeFrom.volume, 0, Time.unscaledDeltaTime * 0.8f);
                if (fadeFrom.volume <= 0) { fadeFrom.Stop(); fadeFrom = null; }
            }
        }
    }
}
