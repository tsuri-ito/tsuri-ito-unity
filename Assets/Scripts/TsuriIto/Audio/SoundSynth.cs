using System;
using UnityEngine;

namespace TsuriIto
{
    /// <summary>
    /// 効果音・BGM をコードで合成する（音声ファイルを使わない）。
    /// 段ボール工作の世界観に合わせて、木琴・ぽこぽこ・紙のがさがさ のような手作り感のある音にしている。
    /// </summary>
    public static class SoundSynth
    {
        const int Rate = 44100;
        static readonly System.Random rng = new System.Random(7);

        static float Noise() => (float)(rng.NextDouble() * 2 - 1);
        static float Note(int midi) => 440f * Mathf.Pow(2f, (midi - 69) / 12f);

        static AudioClip Make(string name, float seconds, Func<float, float> f)
        {
            int n = Mathf.CeilToInt(seconds * Rate);
            var data = new float[n];
            for (int i = 0; i < n; i++) data[i] = Mathf.Clamp(f(i / (float)Rate), -1f, 1f);
            // 末尾を少しフェードしてプチッと鳴らないように
            int fade = Mathf.Min(n / 4, 400);
            for (int i = 0; i < fade; i++) data[n - 1 - i] *= i / (float)fade;
            var clip = AudioClip.Create(name, n, 1, Rate, false);
            clip.SetData(data, 0);
            return clip;
        }

        /// <summary>木琴（マリンバ）っぽい音：基音 + 4 倍音、すぐ減衰</summary>
        static float Marimba(float t, float freq, float decay = 9f)
        {
            if (t < 0) return 0;
            float e = Mathf.Exp(-t * decay);
            return e * (Mathf.Sin(2 * Mathf.PI * freq * t) + 0.35f * Mathf.Sin(2 * Mathf.PI * freq * 4f * t) * Mathf.Exp(-t * 30f));
        }

        static float Tri(float phase) { phase = Mathf.Repeat(phase, 1f); return 4f * Mathf.Abs(phase - 0.5f) - 1f; }

        // ---------------------------------------------------------------- 効果音
        /// <summary>網を撃つ：ポンッ（筒から空気が抜ける音）＋ シュッ</summary>
        public static AudioClip Fire()
        {
            float lp = 0;
            return Make("fire", 0.32f, t =>
            {
                float f = Mathf.Lerp(320f, 90f, Mathf.Clamp01(t / 0.12f));
                float pop = Mathf.Sin(2 * Mathf.PI * f * t) * Mathf.Exp(-t * 22f);
                lp += (Noise() - lp) * 0.25f;
                float whoosh = lp * Mathf.Exp(-t * 9f) * Mathf.Clamp01(t * 60f);
                return pop * 0.8f + whoosh * 0.5f;
            });
        }

        /// <summary>網が魚に当たる（まだ捕まらない）：ポコッ（段ボールを叩いた音）</summary>
        public static AudioClip Hit()
        {
            return Make("hit", 0.22f, t =>
            {
                float body = Mathf.Sin(2 * Mathf.PI * 190f * t) * Mathf.Exp(-t * 28f) + 0.5f * Mathf.Sin(2 * Mathf.PI * 410f * t) * Mathf.Exp(-t * 40f);
                float click = Noise() * Mathf.Exp(-t * 300f);
                return body * 0.8f + click * 0.4f;
            });
        }

        /// <summary>捕獲：バシャッ（水しぶき）＋ キラキラ上がる木琴</summary>
        public static AudioClip Catch()
        {
            float bp1 = 0, bp2 = 0;
            int[] notes = { 72, 76, 79, 84 };
            return Make("catch", 0.75f, t =>
            {
                // しぶき：ノイズを 2 段の簡単なフィルターで「シャー」に
                bp1 += (Noise() - bp1) * 0.5f;
                bp2 += (bp1 - bp2) * 0.3f;
                float splash = (bp1 - bp2) * Mathf.Exp(-t * 8f) * Mathf.Clamp01(t * 80f);
                float mel = 0;
                for (int i = 0; i < notes.Length; i++) mel += Marimba(t - 0.05f - i * 0.06f, Note(notes[i]), 7f) * 0.45f;
                return splash * 0.9f + mel;
            });
        }

        /// <summary>コンボ：短いキラーン（AudioSource の pitch で段階を上げる）</summary>
        public static AudioClip Combo()
        {
            return Make("combo", 0.5f, t =>
                (Marimba(t, Note(88), 6f) + Marimba(t - 0.07f, Note(91), 6f) + 0.6f * Mathf.Sin(2 * Mathf.PI * Note(100) * t) * Mathf.Exp(-t * 10f)) * 0.45f);
        }

        /// <summary>マグロを捕まえた：ファンファーレ</summary>
        public static AudioClip Fanfare()
        {
            int[] notes = { 67, 72, 76, 79, 84 };
            float[] at = { 0f, 0.12f, 0.24f, 0.36f, 0.5f };
            return Make("fanfare", 1.8f, t =>
            {
                float s = 0;
                for (int i = 0; i < notes.Length; i++)
                {
                    float u = t - at[i];
                    if (u < 0) continue;
                    float len = i == notes.Length - 1 ? 1.2f : 0.14f;
                    float env = Mathf.Clamp01(u * 60f) * (u < len ? 1f : Mathf.Exp(-(u - len) * 12f)) * Mathf.Exp(-u * 0.8f);
                    float f = Note(notes[i]) * (1f + 0.004f * Mathf.Sin(2 * Mathf.PI * 5.5f * u) * Mathf.Clamp01(u * 3f));
                    // ラッパっぽく：のこぎり波を少し丸めたもの
                    float saw = 0;
                    for (int h = 1; h <= 6; h++) saw += Mathf.Sin(2 * Mathf.PI * f * h * u) / h;
                    s += saw * env * 0.32f;
                }
                return s;
            });
        }

        /// <summary>マグロ出現：ドゥン…ドゥン（低い警告音）</summary>
        public static AudioClip Warning()
        {
            return Make("warning", 1.1f, t =>
            {
                float s = 0;
                foreach (float at in new[] { 0f, 0.45f })
                {
                    float u = t - at;
                    if (u < 0) continue;
                    s += (Mathf.Sin(2 * Mathf.PI * 55f * u) + 0.5f * Mathf.Sin(2 * Mathf.PI * 110f * u) + 0.25f * Tri(82.5f * u)) * Mathf.Exp(-u * 4.5f) * Mathf.Clamp01(u * 50f);
                }
                return s * 0.6f;
            });
        }

        /// <summary>カウントダウンのピッ</summary>
        public static AudioClip Beep(float freq, float seconds)
        {
            return Make("beep", seconds, t => Mathf.Sin(2 * Mathf.PI * freq * t) * Mathf.Clamp01(t * 200f) * Mathf.Clamp01((seconds - t) * 20f) * 0.5f);
        }

        /// <summary>スタートの笛：ピーッ（ビブラート付き）</summary>
        public static AudioClip Whistle()
        {
            float phase = 0;
            return Make("whistle", 0.7f, t =>
            {
                phase += (2200f + 90f * Mathf.Sin(2 * Mathf.PI * 28f * t)) / Rate;
                float env = Mathf.Clamp01(t * 30f) * Mathf.Clamp01((0.7f - t) * 6f);
                return (Mathf.Sin(2 * Mathf.PI * phase) * 0.5f + Noise() * 0.06f) * env;
            });
        }

        /// <summary>終了のドラ（ボワーン）</summary>
        public static AudioClip Gong()
        {
            float[] ratios = { 1f, 1.47f, 2.09f, 2.56f, 3.2f };
            return Make("gong", 2.5f, t =>
            {
                float s = 0;
                for (int i = 0; i < ratios.Length; i++) s += Mathf.Sin(2 * Mathf.PI * 130f * ratios[i] * t) * Mathf.Exp(-t * (1.2f + i * 0.7f)) / (i + 1);
                return s * 0.55f * Mathf.Clamp01(t * 100f);
            });
        }

        /// <summary>残り時間の チッ</summary>
        public static AudioClip Tick() => Make("tick", 0.05f, t => (Mathf.Sin(2 * Mathf.PI * 1800f * t) * 0.6f + Noise() * 0.3f) * Mathf.Exp(-t * 90f));

        /// <summary>泡：ポコッと上がる音</summary>
        public static AudioClip Bubble() => Make("bubble", 0.12f, t => Mathf.Sin(2 * Mathf.PI * Mathf.Lerp(380f, 1100f, t / 0.12f) * t) * Mathf.Sin(Mathf.PI * t / 0.12f) * 0.4f);

        /// <summary>メニュー操作：コトッ</summary>
        public static AudioClip Click() => Make("click", 0.1f, t => Marimba(t, 880f, 30f) * 0.5f);

        /// <summary>ラッパっぽい音（のこぎり波を少し丸めたもの + ビブラート）</summary>
        static float Brass(float u, float freq, float len)
        {
            if (u < 0) return 0;
            float env = Mathf.Clamp01(u * 40f) * (u < len ? 1f : Mathf.Exp(-(u - len) * 10f));
            float f = freq * (1f + 0.005f * Mathf.Sin(2 * Mathf.PI * 5.5f * u) * Mathf.Clamp01(u * 2f));
            float saw = 0;
            for (int h = 1; h <= 7; h++) saw += Mathf.Sin(2 * Mathf.PI * f * h * u) / h;
            return saw * env;
        }

        /// <summary>段ボール箱をたたいたような太鼓（ドン）</summary>
        static float Drum(float u, float pitch = 1f)
        {
            if (u < 0) return 0;
            return Mathf.Sin(2 * Mathf.PI * Mathf.Lerp(150f, 52f, Mathf.Clamp01(u * 9f)) * pitch * u) * Mathf.Exp(-u * 11f);
        }

        /// <summary>カットインの「ダラララ… ジャーン!」：小太鼓のロール → ラッパの和音 + シンバル。ポップに、でも全力で</summary>
        public static AudioClip Sting()
        {
            int[] chord = { 60, 64, 67, 72, 76 };
            return Make("sting", 1.5f, t =>
            {
                float s = 0;
                // ロール（0〜0.28 秒、だんだん大きく）
                if (t < 0.3f) { float ph = Mathf.Repeat(t, 0.028f); s += Noise() * Mathf.Exp(-ph * 90f) * Mathf.Lerp(0.15f, 0.6f, t / 0.3f); }
                float u = t - 0.3f;
                if (u >= 0)
                {
                    foreach (var n in chord) s += Brass(u, Note(n), 0.45f) * 0.12f;
                    s += Drum(u, 0.9f) * 0.8f;
                    s += Noise() * Mathf.Exp(-u * 4f) * 0.22f;   // シンバル
                }
                return s;
            });
        }

        /// <summary>ゴミを取ってしまった：「ぽわ ぽわ ぽわ ぽわわ〜ん」（下がっていく残念なラッパ）</summary>
        public static AudioClip Sad()
        {
            int[] notes = { 62, 61, 60, 59 };
            float[] at = { 0f, 0.28f, 0.56f, 0.84f };
            float[] len = { 0.22f, 0.22f, 0.22f, 0.9f };
            return Make("sad", 2.0f, t =>
            {
                float s = 0;
                for (int i = 0; i < notes.Length; i++)
                {
                    float u = t - at[i];
                    if (u < 0) continue;
                    // 最後の音はビブラートしながら下がる
                    float bend = i == notes.Length - 1 ? Mathf.Pow(2f, (-0.5f * Mathf.Clamp01(u / 0.9f) + 0.25f * Mathf.Sin(2 * Mathf.PI * 6f * u) * Mathf.Clamp01(u * 3f)) / 12f) : 1f;
                    float wah = 0.6f + 0.4f * Mathf.Clamp01(u * 8f);   // ミュートを開くような「わ」
                    s += Brass(u, Note(notes[i] - 12) * bend, len[i]) * 0.3f * wah;
                }
                return s;
            });
        }

        /// <summary>イワシの群れが横切る「ザザザーッ」：帯域の動く風切り音</summary>
        public static AudioClip Rush()
        {
            float lp = 0, lp2 = 0;
            return Make("rush", 1.3f, t =>
            {
                float sweep = Mathf.Lerp(0.05f, 0.45f, Mathf.Sin(Mathf.PI * Mathf.Clamp01(t / 1.3f)));
                lp += (Noise() - lp) * sweep;
                lp2 += (lp - lp2) * sweep;
                float flutter = 0.7f + 0.3f * Mathf.Sin(2 * Mathf.PI * 18f * t);   // ひれがぱたぱた
                return (lp - lp2) * 2.2f * Mathf.Sin(Mathf.PI * Mathf.Clamp01(t / 1.3f)) * flutter;
            });
        }

        /// <summary>マグロ登場のテーマ：ティンパニ + ラッパで「パパパ パーン!」（勇ましく）</summary>
        public static AudioClip MaguroTheme()
        {
            int[] notes = { 67, 67, 67, 72, 76, 79 };
            float[] at = { 0f, 0.13f, 0.26f, 0.42f, 0.62f, 0.82f };
            float[] len = { 0.08f, 0.08f, 0.1f, 0.15f, 0.15f, 1.1f };
            return Make("maguro_theme", 2.4f, t =>
            {
                float s = 0;
                for (int i = 0; i < notes.Length; i++)
                {
                    s += Brass(t - at[i], Note(notes[i]), len[i]) * 0.28f;
                    if (i == notes.Length - 1) s += Brass(t - at[i], Note(notes[i] - 12), len[i]) * 0.18f + Brass(t - at[i], Note(notes[i] - 8), len[i]) * 0.12f;
                }
                foreach (float d in new[] { 0f, 0.42f, 0.82f, 0.94f, 1.06f }) s += Drum(t - d, 0.8f) * 0.7f;
                return s * Mathf.Exp(-Mathf.Max(0, t - 1.8f) * 4f);
            });
        }

        // ---------------------------------------------------------------- ループ
        /// <summary>水の中の環境音：低いゴーッ ＋ ときどき泡</summary>
        public static AudioClip Ambience()
        {
            const float len = 12f;
            float brown = 0;
            var bubbles = new float[18];
            for (int i = 0; i < bubbles.Length; i++) bubbles[i] = (float)rng.NextDouble() * (len - 0.3f);
            return Make("ambience", len, t =>
            {
                brown = Mathf.Clamp(brown + Noise() * 0.02f, -1f, 1f) * 0.998f;
                float swell = 0.6f + 0.4f * Mathf.Sin(2 * Mathf.PI * t / len * 2f);
                float s = brown * 0.5f * swell;
                foreach (var b in bubbles)
                {
                    float u = t - b;
                    if (u > 0 && u < 0.09f) s += Mathf.Sin(2 * Mathf.PI * Mathf.Lerp(500f, 1300f, u / 0.09f) * u) * Mathf.Sin(Mathf.PI * u / 0.09f) * 0.12f;
                }
                return s;
            });
        }

        /// <summary>
        /// イワシの大群の BGM：速いテンポで、太鼓とベースが走る（全力で撃ちまくる時間）。
        /// </summary>
        public static AudioClip MusicStorm()
        {
            const float bpm = 168f;
            float beat = 60f / bpm, sixteenth = beat / 4f;
            int bars = 4;
            float len = bars * 4 * beat;
            int[] roots = { 45, 45, 43, 41 };   // Am Am G F
            int[] arp = { 0, 7, 12, 7, 3, 7, 12, 15 };
            return Make("music_storm", len, t =>
            {
                float s = 0;
                int bar = Mathf.Min(bars - 1, Mathf.FloorToInt(t / (4 * beat)));
                int root = roots[bar];
                float kb = Mathf.Repeat(t, beat);
                s += Drum(kb) * 0.55f;                                                     // 4 つ打ち
                float sn = Mathf.Repeat(t + beat, 2 * beat);
                if (sn < 0.12f) s += Noise() * Mathf.Exp(-sn * 30f) * 0.25f;               // 2・4 拍目のスネア
                float hh = Mathf.Repeat(t, sixteenth);
                s += Noise() * Mathf.Exp(-hh * 120f) * 0.06f;                              // 16 分のシェイカー
                float e8 = Mathf.Repeat(t, beat / 2f);
                int e8i = Mathf.FloorToInt(t / (beat / 2f));
                float bf = Note(root - 12 + (e8i % 2 == 1 ? 12 : 0));
                s += Tri(bf * e8) * Mathf.Exp(-e8 * 6f) * 0.3f;                              // オクターブで走るベース
                int st = Mathf.FloorToInt(t / sixteenth);
                s += Marimba(Mathf.Repeat(t, sixteenth), Note(root + 24 + arp[st % arp.Length]), 14f) * 0.16f;   // 速い木琴のアルペジオ
                return s;
            });
        }

        /// <summary>
        /// BGM：木琴とベースの、のんびり楽しい海のループ（8 小節、ペンタトニック）。
        /// tense = true は終盤用（音を増やして少し急かす）。
        /// </summary>
        public static AudioClip Music(bool tense)
        {
            const float bpm = 116f;
            float beat = 60f / bpm;
            int bars = 8;
            float len = bars * 4 * beat;
            int[] chordRoots = { 48, 45, 41, 43, 48, 45, 41, 43 };   // C Am F G
            int[] scale = { 0, 2, 4, 7, 9, 12, 14, 16 };
            var r = new System.Random(tense ? 21 : 11);
            // メロディ：8 分音符ごとに、鳴らす・休む を決める
            int steps = bars * 8;
            var melody = new int[steps];
            int idx = 3;
            for (int i = 0; i < steps; i++)
            {
                bool rest = r.NextDouble() < (tense ? 0.15 : 0.35) && i % 4 != 0;
                idx = Mathf.Clamp(idx + r.Next(-2, 3), 0, scale.Length - 1);
                melody[i] = rest ? -1 : 72 + scale[idx];
            }
            return Make(tense ? "music_tense" : "music", len, t =>
            {
                float s = 0;
                float eighth = beat / 2f;
                int step = Mathf.FloorToInt(t / eighth);
                int bar = Mathf.Min(bars - 1, Mathf.FloorToInt(t / (4 * beat)));
                int root = chordRoots[bar];
                // 今と 1 つ前の音（減衰の尾を残す）
                for (int k = 0; k <= 1; k++)
                {
                    int st = step - k;
                    if (st < 0) continue;
                    float u = t - st * eighth;
                    if (melody[st] >= 0) s += Marimba(u, Note(melody[st]), 7f) * 0.22f;
                }
                // ベース：1 拍目と 3 拍目、ぽよん
                float bu = Mathf.Repeat(t, 2 * beat);
                int b2 = Mathf.FloorToInt(Mathf.Repeat(t, 4 * beat) / (2 * beat));
                float bf = Note(root - 12 + (b2 == 1 ? 7 : 0));
                s += Mathf.Sin(2 * Mathf.PI * bf * bu) * Mathf.Exp(-bu * 3f) * 0.32f;
                // 裏拍のシェイカー（紙の箱に豆を入れたような音）
                float sh = Mathf.Repeat(t + eighth, beat);
                if (sh < 0.06f) s += Noise() * Mathf.Exp(-sh * 70f) * (tense ? 0.09f : 0.05f);
                if (tense) { float kk = Mathf.Repeat(t, beat); s += Mathf.Sin(2 * Mathf.PI * Mathf.Lerp(120f, 45f, kk * 8f) * kk) * Mathf.Exp(-kk * 18f) * 0.35f; }
                return s;
            });
        }
    }
}
