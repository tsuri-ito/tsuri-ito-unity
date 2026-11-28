using UnityEngine;

namespace TsuriIto
{
    /// <summary>魚の絵柄（手続き生成するときの模様）</summary>
    public enum FishPattern { Tai, Shimaaji, Buri, Okoze, Maguro }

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
        };

        public static FishSpecies Get(int id) => All[Mathf.Clamp(id, 0, All.Length - 1)];

        public static FishSpecies PickRandom(System.Random rng)
        {
            float total = 0;
            foreach (var s in All) total += s.SpawnWeight;
            float r = (float)rng.NextDouble() * total;
            foreach (var s in All) { r -= s.SpawnWeight; if (r <= 0) return s; }
            return All[0];
        }
    }

    /// <summary>ゲーム全体の調整値</summary>
    public static class Balance
    {
        public static float RoundSeconds = 30f;   // 自動テスト（-shortround）で短くできるよう static
        public const int MaxFish = 12;
        public const float SpawnInterval = 0.7f;
        public const float NetSpeed = 26f;
        public const float NetMaxDistance = 34f;
        public const float NetRadius = 0.9f;          // 網の当たり判定の半径（m）
        public const float FireCooldown = 0.35f;
        public const int HitBonus = 10;               // 複数ヒットが必要な魚に当てたときの得点
        public const float ComboWindow = 3f;
        public static readonly float[] ComboMultiplier = { 1f, 1.2f, 1.5f, 2f };
        public const float SwimZMin = 9f, SwimZMax = 22f;
    }
}
