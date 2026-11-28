using UnityEngine;

namespace TsuriIto
{
    /// <summary>
    /// 段ボール工作風のパーティクル（板ポリゴンを使い回す）。
    /// 紙吹雪・水しぶき・泡・キラキラ・波紋のリング。カメラの方を向いて飛び、重力で落ち、フェードして消える。
    /// ParticleSystem を使わないのは、URP の標準パーティクル用シェーダーがビルドで消えることがあるため。
    /// </summary>
    public class Fx : MonoBehaviour
    {
        public static Fx I { get; private set; }
        public Camera Cam;

        public enum Kind { Confetti, Drop, Bubble, Star, Ring, Paper }

        struct P
        {
            public bool alive;
            public Kind kind;
            public Vector3 pos, vel;
            public float age, life, size, spin, angle, gravity, drag, grow;
            public Color color;
        }

        const int Max = 500;
        readonly P[] ps = new P[Max];
        readonly Transform[] tf = new Transform[Max];
        readonly MeshRenderer[] mr = new MeshRenderer[Max];
        readonly MaterialPropertyBlock mpb = new MaterialPropertyBlock();
        Material[] mats;
        int cursor;
        static readonly int ColorId = Shader.PropertyToID("_Color");

        void Awake()
        {
            I = this;
            mats = new[]
            {
                CardboardArt.NewMaterial(Square(), 0.5f),                                                       // Confetti
                CardboardArt.NewMaterial(CardboardArt.Circle(Color.white, Color.white, 0f), 0.5f),               // Drop
                CardboardArt.NewMaterial(CardboardArt.Circle(new Color(1, 1, 1, 0.25f), Color.white, 0.22f), 0.2f), // Bubble
                CardboardArt.NewMaterial(Star(), 0.3f),                                                         // Star
                CardboardArt.NewMaterial(CardboardArt.Circle(Color.clear, Color.white, 0.12f), 0.3f),            // Ring
                CardboardArt.NewMaterial(PaperBit(), 0.5f),                                                     // Paper
            };
            foreach (var m in mats) CardboardArt.Translucent(m);
            for (int i = 0; i < Max; i++)
            {
                var go = new GameObject("fx");
                go.transform.SetParent(transform, false);
                go.AddComponent<MeshFilter>().sharedMesh = CardboardArt.Quad;
                mr[i] = go.AddComponent<MeshRenderer>();
                mr[i].shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                tf[i] = go.transform;
                go.SetActive(false);
            }
        }

        /// <summary>出ている演出を全部消す（モードを切り替えたとき）</summary>
        public void ClearAll()
        {
            for (int i = 0; i < Max; i++) { ps[i].alive = false; tf[i].gameObject.SetActive(false); }
        }

        void Spawn(Kind kind, Vector3 pos, Vector3 vel, float size, Color color, float life, float gravity = 0f, float drag = 0f, float grow = 0f)
        {
            int i = cursor;
            cursor = (cursor + 1) % Max;
            ps[i] = new P
            {
                alive = true, kind = kind, pos = pos, vel = vel, size = size, color = color, life = life,
                gravity = gravity, drag = drag, grow = grow, spin = Random.Range(-540f, 540f), angle = Random.Range(0f, 360f),
            };
            mr[i].sharedMaterial = mats[(int)kind];
            tf[i].gameObject.SetActive(true);
        }

        // ---------------------------------------------------------------- まとめて出す演出
        static readonly Color[] ConfettiColors =
        {
            new Color(1f, 0.45f, 0.45f), new Color(1f, 0.85f, 0.3f), new Color(0.45f, 0.85f, 1f),
            new Color(0.6f, 1f, 0.5f), new Color(1f, 0.6f, 0.9f), CardboardArt.Cardboard,
        };

        /// <summary>捕獲：紙吹雪 + しぶき + キラキラ + リング。big = マグロなど</summary>
        public void CatchBurst(Vector3 pos, Color playerColor, bool big)
        {
            int n = big ? 70 : 28;
            for (int i = 0; i < n; i++)
            {
                var v = Random.onUnitSphere * Random.Range(3f, big ? 10f : 6.5f) + Vector3.up * 3f;
                Spawn(Random.value < 0.25f ? Kind.Paper : Kind.Confetti, pos, v, Random.Range(0.15f, 0.32f),
                      Random.value < 0.35f ? playerColor : ConfettiColors[Random.Range(0, ConfettiColors.Length)], Random.Range(1.0f, 1.8f), 7f, 1.2f);
            }
            for (int i = 0; i < (big ? 30 : 14); i++)
                Spawn(Kind.Drop, pos, Random.onUnitSphere * Random.Range(2f, 6f) + Vector3.up * 4f, Random.Range(0.08f, 0.18f),
                      new Color(0.75f, 0.92f, 1f, 0.9f), Random.Range(0.5f, 0.9f), 12f, 0.5f);
            for (int i = 0; i < (big ? 14 : 6); i++)
                Spawn(Kind.Star, pos + Random.insideUnitSphere * 1.2f, Random.insideUnitSphere * 1.5f, Random.Range(0.3f, 0.6f),
                      new Color(1f, 0.95f, 0.6f), Random.Range(0.4f, 0.8f), 0f, 2f, -0.6f);
            Spawn(Kind.Ring, pos, Vector3.zero, 0.6f, new Color(1f, 1f, 1f, 0.9f), 0.45f, 0f, 0f, big ? 14f : 7f);
            if (big) Spawn(Kind.Ring, pos, Vector3.zero, 0.4f, playerColor, 0.7f, 0f, 0f, 20f);
        }

        /// <summary>網が当たった（まだ捕まらない）：小さなしぶきと紙片</summary>
        public void HitBurst(Vector3 pos, Color playerColor)
        {
            for (int i = 0; i < 12; i++)
                Spawn(Kind.Drop, pos, Random.onUnitSphere * Random.Range(2f, 4f) + Vector3.up * 2f, Random.Range(0.07f, 0.14f),
                      new Color(0.8f, 0.95f, 1f, 0.9f), Random.Range(0.35f, 0.6f), 10f, 0.5f);
            for (int i = 0; i < 6; i++)
                Spawn(Kind.Paper, pos, Random.onUnitSphere * 3f, Random.Range(0.12f, 0.2f), CardboardArt.Cardboard, Random.Range(0.6f, 1f), 6f, 1f);
            Spawn(Kind.Ring, pos, Vector3.zero, 0.5f, playerColor, 0.3f, 0f, 0f, 6f);
        }

        /// <summary>網を撃ったとき：銃口の前にポコポコ泡</summary>
        public void MuzzleBubbles(Vector3 pos, Vector3 dir)
        {
            for (int i = 0; i < 7; i++)
                Spawn(Kind.Bubble, pos + Random.insideUnitSphere * 0.15f, dir * Random.Range(2f, 4f) + Random.insideUnitSphere * 0.8f + Vector3.up * 0.8f,
                      Random.Range(0.06f, 0.14f), Color.white, Random.Range(0.5f, 0.9f), -1.5f, 2f);
        }

        /// <summary>網が飛んでいる間の泡のしっぽ</summary>
        public void Trail(Vector3 pos)
        {
            Spawn(Kind.Bubble, pos + Random.insideUnitSphere * 0.2f, Vector3.up * 0.6f + Random.insideUnitSphere * 0.3f, Random.Range(0.05f, 0.12f),
                  new Color(1, 1, 1, 0.8f), Random.Range(0.4f, 0.8f), -1f, 1f);
        }

        /// <summary>マグロなど、珍しい魚のまわりのキラキラ</summary>
        public void Sparkle(Vector3 pos, float radius)
        {
            Spawn(Kind.Star, pos + Random.insideUnitSphere * radius, Vector3.up * 0.3f, Random.Range(0.15f, 0.3f),
                  new Color(1f, 0.95f, 0.55f), Random.Range(0.4f, 0.7f), 0f, 0f, -0.3f);
        }

        // ---------------------------------------------------------------- 毎フレーム
        void LateUpdate()
        {
            float dt = Time.deltaTime;
            var camRot = Cam != null ? Cam.transform.rotation : Quaternion.identity;
            for (int i = 0; i < Max; i++)
            {
                if (!ps[i].alive) continue;
                ref var p = ref ps[i];
                p.age += dt;
                if (p.age >= p.life) { p.alive = false; tf[i].gameObject.SetActive(false); continue; }
                p.vel += Vector3.down * p.gravity * dt;
                p.vel *= 1f / (1f + p.drag * dt);
                p.pos += p.vel * dt;
                p.angle += p.spin * dt * (p.kind == Kind.Confetti || p.kind == Kind.Paper ? 1f : 0.1f);
                float k = p.age / p.life;
                float size = Mathf.Max(0.001f, p.size + p.grow * p.age);
                // 紙吹雪はひらひら（横幅が裏返るように変わる）
                float flutter = p.kind == Kind.Confetti || p.kind == Kind.Paper ? Mathf.Abs(Mathf.Cos(p.age * 9f + i)) * 0.8f + 0.2f : 1f;
                tf[i].position = p.pos;
                tf[i].rotation = camRot * Quaternion.Euler(0, 0, p.angle);
                tf[i].localScale = new Vector3(size * flutter, size, 1f);
                var c = p.color;
                c.a *= p.kind == Kind.Ring ? (1f - k) : Mathf.Clamp01((1f - k) * 3f);
                mpb.SetColor(ColorId, c);
                mr[i].SetPropertyBlock(mpb);
            }
        }

        // ---------------------------------------------------------------- テクスチャ
        static Texture2D Square()
        {
            var t = new Texture2D(8, 8) { filterMode = FilterMode.Point };
            var px = new Color[64];
            for (int i = 0; i < 64; i++) px[i] = Color.white;
            t.SetPixels(px); t.Apply();
            return t;
        }

        static Texture2D Star()
        {
            const int S = 64;
            var t = new Texture2D(S, S);
            var px = new Color[S * S];
            for (int y = 0; y < S; y++)
                for (int x = 0; x < S; x++)
                {
                    float u = Mathf.Abs(x / (float)S - 0.5f) * 2, v = Mathf.Abs(y / (float)S - 0.5f) * 2;
                    float a = Mathf.Clamp01(1f - (Mathf.Sqrt(u) + Mathf.Sqrt(v)) * 0.95f) * 3f;
                    px[y * S + x] = new Color(1, 1, 1, Mathf.Clamp01(a));
                }
            t.SetPixels(px); t.Apply();
            return t;
        }

        /// <summary>ちぎった段ボールの切れ端（ギザギザのふち）</summary>
        static Texture2D PaperBit()
        {
            const int S = 32;
            var t = new Texture2D(S, S);
            var px = new Color[S * S];
            for (int y = 0; y < S; y++)
                for (int x = 0; x < S; x++)
                {
                    float u = x / (float)S - 0.5f, v = y / (float)S - 0.5f;
                    float ang = Mathf.Atan2(v, u);
                    float r = 0.38f + 0.08f * Mathf.Sin(ang * 7f) + 0.05f * Mathf.Sin(ang * 13f);
                    bool inside = Mathf.Sqrt(u * u + v * v) < r;
                    float flute = Mathf.Sin(x * 1.3f) * 0.08f;
                    px[y * S + x] = inside ? new Color(0.92f + flute, 0.92f + flute, 0.92f + flute, 1) : Color.clear;
                }
            t.SetPixels(px); t.Apply();
            return t;
        }
    }
}
