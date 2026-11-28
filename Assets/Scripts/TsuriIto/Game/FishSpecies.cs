using UnityEngine;

namespace TsuriIto
{
    /// <summary>魚の絵柄（手続き生成するときの模様）</summary>
    public enum FishPattern { Tai, Shimaaji, Buri, Okoze, Maguro, Iwashi, Boot, Can, Bottle }

    /// <summary>
    /// 魚 1 種類ぶんの設定。ゲームバランスはここ（All）の数値を変えれば調整できる。docs/game-design.md 2章
    /// </summary>
    public class FishSpecies
    {
        public byte Id;
        public string Key;          // 写真の差し替え用ファイル名（Resources/FishPhotos/<Key>）
        public string Name;         // 表示名
        public int Hp;              // 捕まえるのに必要なヒット数
        public int Points;          // 捕獲したときの得点
        public float Speed;         // 泳ぐ速さ（m/s）
        public float Length;        // 全長（m）
        public float Aspect;        // 高さ / 全長
        public float SpawnWeight;   // 出現しやすさ
        public Vector2 DepthRange;  // y の範囲
        public float Wiggle;        // 上下のゆらゆら幅
        public FishPattern Pattern;
        public Color Top, Belly, Accent;
        public int SchoolSize = 1;  // 群れの最大数
        /// <summary>ゴミ（長靴・空き缶・ビン）：上からゆっくり落ちてくる。網に入れてしまうと Points（マイナス）</summary>
        public bool IsJunk => Points < 0;

        public static readonly FishSpecies[] All =
        {
            new FishSpecies { Id = 0, Key = "tai", Name = "マダイ", Hp = 1, Points = 100, Speed = 3.2f, Length = 3.4f, Aspect = 0.55f,
                SpawnWeight = 30, DepthRange = new Vector2(-2.5f, 3f), Wiggle = 0.5f, Pattern = FishPattern.Tai,
                Top = new Color(0.93f, 0.36f, 0.42f), Belly = new Color(1f, 0.82f, 0.80f), Accent = new Color(0.35f, 0.75f, 1f) },
            new FishSpecies { Id = 1, Key = "shimaaji", Name = "シマアジ", Hp = 1, Points = 150, Speed = 4.4f, Length = 3.0f, Aspect = 0.45f,
                SpawnWeight = 26, DepthRange = new Vector2(-2f, 4f), Wiggle = 0.35f, Pattern = FishPattern.Shimaaji, SchoolSize = 3,
                Top = new Color(0.45f, 0.62f, 0.62f), Belly = new Color(0.90f, 0.93f, 0.90f), Accent = new Color(1f, 0.85f, 0.25f) },
            new FishSpecies { Id = 2, Key = "buri", Name = "ブリ・ヒラマサ", Hp = 2, Points = 300, Speed = 5.4f, Length = 4.6f, Aspect = 0.30f,
                SpawnWeight = 16, DepthRange = new Vector2(-1f, 4.5f), Wiggle = 0.25f, Pattern = FishPattern.Buri,
                Top = new Color(0.20f, 0.36f, 0.52f), Belly = new Color(0.88f, 0.90f, 0.92f), Accent = new Color(1f, 0.86f, 0.20f) },
            new FishSpecies { Id = 3, Key = "okoze", Name = "オニオコゼ", Hp = 1, Points = 250, Speed = 1.4f, Length = 2.2f, Aspect = 0.55f,
                SpawnWeight = 14, DepthRange = new Vector2(-4.6f, -3.6f), Wiggle = 0.1f, Pattern = FishPattern.Okoze,
                Top = new Color(0.55f, 0.30f, 0.22f), Belly = new Color(0.85f, 0.60f, 0.45f), Accent = new Color(0.95f, 0.45f, 0.30f) },
            new FishSpecies { Id = 4, Key = "maguro", Name = "マグロ", Hp = 3, Points = 1000, Speed = 6.8f, Length = 7.0f, Aspect = 0.32f,
                SpawnWeight = 5, DepthRange = new Vector2(0f, 4f), Wiggle = 0.3f, Pattern = FishPattern.Maguro,
                Top = new Color(0.10f, 0.15f, 0.32f), Belly = new Color(0.82f, 0.85f, 0.90f), Accent = new Color(1f, 0.85f, 0.15f) },
            // イワシ：ふだんは出ない（SpawnWeight 0）。ラウンドの「イワシの大群」のときだけ、群れで大量に出る。得点はふつうの魚の 1/5
            new FishSpecies { Id = 5, Key = "iwashi", Name = "イワシ", Hp = 1, Points = 20, Speed = 9f, Length = 1.3f, Aspect = 0.24f,
                SpawnWeight = 0, DepthRange = new Vector2(-4.2f, 5f), Wiggle = 0.25f, Pattern = FishPattern.Iwashi, SchoolSize = 10,
                Top = new Color(0.22f, 0.38f, 0.58f), Belly = new Color(0.90f, 0.93f, 0.96f), Accent = new Color(0.10f, 0.14f, 0.22f) },
            // ゴミ：ふだんの出方（SpawnWeight）では出ず、GameSimulation が上から落とす。とってしまうと一律 -300 点
            new FishSpecies { Id = 6, Key = "boot", Name = "ボロボロの長靴", Hp = 1, Points = Balance.JunkPoints, Speed = 0.35f, Length = 1.25f, Aspect = 0.95f,
                SpawnWeight = 0, Wiggle = 0.15f, Pattern = FishPattern.Boot,
                Top = new Color(0.26f, 0.32f, 0.22f), Belly = new Color(0.16f, 0.18f, 0.14f), Accent = new Color(0.55f, 0.42f, 0.28f) },
            new FishSpecies { Id = 7, Key = "can", Name = "ボロボロの空き缶", Hp = 1, Points = Balance.JunkPoints, Speed = 0.35f, Length = 0.75f, Aspect = 1.35f,
                SpawnWeight = 0, Wiggle = 0.15f, Pattern = FishPattern.Can,
                Top = new Color(0.72f, 0.74f, 0.76f), Belly = new Color(0.50f, 0.52f, 0.55f), Accent = new Color(0.72f, 0.20f, 0.16f) },
            new FishSpecies { Id = 8, Key = "bottle", Name = "割れたビン", Hp = 1, Points = Balance.JunkPoints, Speed = 0.35f, Length = 1.15f, Aspect = 0.42f,
                SpawnWeight = 0, Wiggle = 0.15f, Pattern = FishPattern.Bottle,
                Top = new Color(0.30f, 0.55f, 0.32f), Belly = new Color(0.18f, 0.36f, 0.22f), Accent = new Color(0.85f, 0.80f, 0.62f) },
        };

        public static FishSpecies Get(int id) => All[Mathf.Clamp(id, 0, All.Length - 1)];

        /// <summary>ふだんの魚から 1 種類えらぶ。allowMaguro = false ならマグロは出さない</summary>
        public static FishSpecies PickRandom(System.Random rng, bool allowMaguro = true)
        {
            bool Ok(FishSpecies s) => s.SpawnWeight > 0 && (allowMaguro || s.Pattern != FishPattern.Maguro);
            float total = 0;
            foreach (var s in All) if (Ok(s)) total += s.SpawnWeight;
            float r = (float)rng.NextDouble() * total;
            foreach (var s in All) { if (!Ok(s)) continue; r -= s.SpawnWeight; if (r <= 0) return s; }
            return All[0];
        }

        public static FishSpecies Iwashi => All[5];
        public static readonly FishSpecies[] Junk = { All[6], All[7], All[8] };
    }

    /// <summary>ゲーム全体の調整値</summary>
    public static class Balance
    {
        public static float RoundSeconds = 30f;   // 自動テスト（-shortround）で短くできるよう static
        public const int MaxFish = 14;          // 画面にいる魚の上限（ふつうの段階）
        public const float SpawnInterval = 0.58f;
        public const float NetSpeed = 26f;
        public const float NetMaxDistance = 34f;
        public const float NetRadius = 0.9f;          // 網の当たり判定の半径（m）
        public const float FireCooldown = 0.35f;
        public const int HitBonus = 10;               // 複数ヒットが必要な魚に当てたときの得点
        public const float ComboWindow = 3f;
        public static readonly float[] ComboMultiplier = { 1f, 1.2f, 1.5f, 2f };
        public const float SwimZMin = 9f, SwimZMax = 22f;

        // ---- ゴミ（長靴・空き缶・ビン）。上からゆっくり落ちてくる。網に入れると一律マイナス
        public const int JunkPoints = -300;
        public const float JunkFallSpeed = 0.75f;   // m/s
        /// <summary>段階ごとの、画面にいるゴミの上限と、出る間隔（秒）。イワシの大群のあいだは出さない</summary>
        public static (int max, float interval) JunkRate(RoundStage st) => st switch
        {
            RoundStage.Calm => (9, 0.73f),
            RoundStage.Normal => (15, 0.4f),
            RoundStage.Storm => (0, 99f),
            _ => (15, 0.37f),
        };

        // ---- 外したときのマイナス（いまは使っていない。外しても減点しない）（連打しすぎないように）。n 回目に外すと MissPenaltyFirst × MissPenaltyGrowth^(n-1) 点ひく
        // 1 回目 -20、5 回目 -61、10 回目 -247、15 回目 -996（はじめはゆるやか、だんだん急に）
        public const float MissPenaltyFirst = 20f;
        public static readonly float MissPenaltyGrowth = Mathf.Pow(50f, 1f / 14f);   // 15 回目で 20 × 50 = 1000
        public static int MissPenalty(int nth) => Mathf.RoundToInt(MissPenaltyFirst * Mathf.Pow(MissPenaltyGrowth, Mathf.Max(0, nth - 1)));

        // ---- ラウンドの流れ（ラウンドの長さに対する割合。30 秒なら 0〜5 秒 / 5〜10 秒 / 10〜18 秒 / 18〜30 秒）
        /// <summary>おだやか：魚が少ない</summary>
        public const float CalmUntil = 5f / 30f;
        /// <summary>イワシの大群が来る</summary>
        public const float StormFrom = 10f / 30f;
        /// <summary>イワシが去り、マグロが出る（ここまでマグロは出ない）</summary>
        public const float FinaleFrom = 18f / 30f;
        public const int CalmMaxFish = 6;
        public const float CalmSpawnSlowdown = 2.2f;
        /// <summary>イワシの大群のときの、画面にいるイワシの上限</summary>
        public const int StormMaxFish = 200;
        public const float StormSpawnInterval = 0.32f;
        /// <summary>イワシの列の長さ（匹）</summary>
        public const int StreamLengthMin = 14, StreamLengthMax = 24;
        /// <summary>イワシが泳ぐ奥行き（手前寄り。ふつうの魚は 9〜22）</summary>
        public const float StormZMin = 6.5f, StormZMax = 12f;
        /// <summary>イワシが上へ進む速さ（横の速さに対する割合）。右下 → 左上</summary>
        public const float StormRise = 0.5f;
        /// <summary>最後の段階でのマグロの同時出現数と、2 匹目が出るまでの秒数</summary>
        public const int MaxMaguro = 2;
        public const float SecondMaguroDelay = 2.5f;
    }
}
