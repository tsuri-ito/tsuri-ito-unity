using System.Collections.Generic;
using UnityEngine;

namespace TsuriIto
{
    /// <summary>
    /// 段ボール工作風のテクスチャ・板ポリゴンを手続きで作る。
    /// 魚: 魚の形に切った段ボール（茶色のふち）に、写真（または手描き風の絵）を貼ったもの。
    /// </summary>
    public static class CardboardArt
    {
        public static readonly Color Cardboard = new Color(0.76f, 0.58f, 0.38f);
        public static readonly Color CardboardDark = new Color(0.55f, 0.40f, 0.25f);

        static Shader shader;
        static readonly Dictionary<int, Texture2D[]> fishCache = new Dictionary<int, Texture2D[]>();
        static Mesh quad;

        /// <summary>半透明で、後ろの物を隠さない（奥行きを書き込まない）マテリアルにする</summary>
        public static Material Translucent(Material m) { m.SetFloat("_ZWrite", 0f); m.renderQueue = 3100; return m; }

        public static Material NewMaterial(Texture tex, float cutoff = 0.5f)
        {
            if (shader == null) shader = Shader.Find("TsuriIto/CardboardUnlit") ?? Shader.Find("Universal Render Pipeline/Unlit");
            var m = new Material(shader) { mainTexture = tex };
            m.SetFloat("_Cutoff", cutoff);
            return m;
        }

        /// <summary>中心が原点、幅 1 × 高さ 1 の板（XY 平面）</summary>
        public static Mesh Quad
        {
            get
            {
                if (quad != null) return quad;
                quad = new Mesh { name = "CardQuad" };
                quad.vertices = new[] { new Vector3(-.5f, -.5f), new Vector3(.5f, -.5f), new Vector3(-.5f, .5f), new Vector3(.5f, .5f) };
                quad.uv = new[] { Vector2.zero, Vector2.right, Vector2.up, Vector2.one };
                quad.triangles = new[] { 0, 2, 1, 2, 3, 1 };
                quad.RecalculateBounds();
                return quad;
            }
        }

        /// <summary>テクスチャを貼った板を作る</summary>
        public static GameObject Card(string name, Texture tex, Vector2 size, Transform parent, float cutoff = 0.5f)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localScale = new Vector3(size.x, size.y, 1f);
            go.AddComponent<MeshFilter>().sharedMesh = Quad;
            go.AddComponent<MeshRenderer>().sharedMaterial = NewMaterial(tex, cutoff);
            return go;
        }

        static Texture2D NewTex(int w, int h)
        {
            return new Texture2D(w, h, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, anisoLevel = 4 };
        }

        // ------------------------------------------------------------ 魚

        /// <summary>[0] = 表（写真 + 段ボールのふち）、[1] = 厚み用の段ボール（茶色だけ）</summary>
        public static Texture2D[] FishTextures(FishSpecies sp)
        {
            if (fishCache.TryGetValue(sp.Id, out var cached)) return cached;
            const int W = 512;
            int H = Mathf.RoundToInt(W * (sp.Aspect + 0.18f));
            const int rim = 7;
            var rng = new System.Random(sp.Id * 977 + 13);

            var photo = LoadPhoto(sp.Key);
            var mask = new bool[W * H];
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    float u = (x - rim * 1.5f) / (W - rim * 3f), v = (y - H * 0.5f) / (W - rim * 3f);
                    mask[y * W + x] = photo != null ? photo.GetPixelBilinear(u, v / (H / (float)W) + 0.5f).a > 0.5f : InsideFish(sp, u, v);
                }
            var outer = Dilate(mask, W, H, rim);

            var front = NewTex(W, H);
            var back = NewTex(W, H);
            var px = new Color32[W * H];
            var bpx = new Color32[W * H];
            float spotSeed = (float)rng.NextDouble() * 100f;
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    int i = y * W + x;
                    float u = (x - rim * 1.5f) / (W - rim * 3f), v = (y - H * 0.5f) / (W - rim * 3f);
                    Color board = CardboardColor(x, y);
                    if (mask[i])
                    {
                        Color c = photo != null ? photo.GetPixelBilinear(u, v / (H / (float)W) + 0.5f) : PaintFish(sp, u, v, spotSeed);
                        c.a = 1f;
                        px[i] = c;
                    }
                    else if (outer[i]) px[i] = board;
                    else px[i] = new Color32(0, 0, 0, 0);
                    bpx[i] = outer[i] ? (Color32)(board * 0.78f + new Color(0, 0, 0, 0.22f)) : new Color32(0, 0, 0, 0);
                }
            front.SetPixels32(px); front.Apply(true);
            back.SetPixels32(bpx); back.Apply(true);
            var result = new[] { front, back };
            fishCache[sp.Id] = result;
            return result;
        }

        static Texture2D LoadPhoto(string key)
        {
            var t = Resources.Load<Texture2D>("FishPhotos/" + key);
            if (t == null) return null;
            if (!t.isReadable) { Debug.LogWarning($"FishPhotos/{key}: Read/Write を ON にしてください（Import Settings）"); return null; }
            return t;
        }

        /// <summary>u: 0 = 尾 … 1 = 頭、v: 上下（全長 1 に対する割合）</summary>
        static bool InsideFish(FishSpecies sp, float u, float v)
        {
            if (sp.IsJunk) return InsideJunk(sp, u, v);
            float halfH = sp.Aspect * 0.5f;
            float tailJoint = 0.2f;
            // 胴体
            if (u >= tailJoint && u <= 1f)
            {
                float t = (u - tailJoint) / (1f - tailJoint);
                float h = halfH * Mathf.Pow(Mathf.Sin(Mathf.PI * Mathf.Lerp(0.08f, 1f, t)), sp.Pattern == FishPattern.Maguro ? 0.55f : 0.7f);
                if (sp.Pattern == FishPattern.Okoze) h *= 1f + 0.12f * Mathf.Sin(u * 40f);   // ごつごつ
                float vc = v - halfH * 0.05f * (1 - t);
                if (Mathf.Abs(vc) < h) return true;
                // 背びれ
                if (vc > 0 && t > 0.25f && t < 0.75f)
                {
                    float fin = sp.Pattern == FishPattern.Okoze ? 0.22f * Mathf.Abs(Mathf.Sin(u * 55f)) : sp.Pattern == FishPattern.Maguro ? 0.05f : 0.10f;
                    if (vc < h + fin * sp.Aspect * 2f * Mathf.Sin(Mathf.PI * (t - 0.25f) / 0.5f)) return true;
                }
                // 腹びれ
                if (vc < 0 && t > 0.35f && t < 0.6f && -vc < h + 0.08f * sp.Aspect * Mathf.Sin(Mathf.PI * (t - 0.35f) / 0.25f)) return true;
                return false;
            }
            // 尾びれ（二股）
            if (u >= 0f && u < tailJoint)
            {
                float t = 1f - u / tailJoint;                 // 0 = 付け根 … 1 = 先
                float spread = Mathf.Lerp(halfH * 0.18f, halfH * (sp.Pattern == FishPattern.Maguro ? 1.3f : 1.05f), t);
                float notch = sp.Pattern == FishPattern.Okoze ? 0f : Mathf.Lerp(0f, spread * 0.6f, Mathf.Pow(t, 2f));
                float av = Mathf.Abs(v);
                return av < spread && av > notch;
            }
            return false;
        }

        // ------------------------------------------------------------ ゴミ（長靴・空き缶・ビン）
        /// <summary>u: 0 = 左 … 1 = 右、v: 上下（幅 1 に対する割合）</summary>
        static bool InsideJunk(FishSpecies sp, float u, float v)
        {
            float halfH = sp.Aspect * 0.5f;
            float jag = 0.02f * Mathf.Sin(u * 90f) + 0.015f * Mathf.Sin(u * 37f + 1f);   // ぼろぼろのふち
            switch (sp.Pattern)
            {
                case FishPattern.Boot:
                {
                    // 筒（左寄り、上が破れてギザギザ）＋ 足（右へ伸びる、つま先は丸い）
                    bool shaft = u > 0.12f && u < 0.56f && v > -halfH * 0.35f && v < halfH * 0.92f + jag * 2f;
                    float toe = Mathf.Clamp01((u - 0.12f) / 0.84f);
                    bool foot = u > 0.12f && v < -halfH * 0.2f && v > -halfH && u < 0.96f - Mathf.Pow(Mathf.Max(0, (-v - halfH * 0.2f) / (halfH * 0.8f) - 0.3f), 2f) * 0f
                                && (u < 0.82f || Vector2.Distance(new Vector2(u, v), new Vector2(0.82f, -halfH * 0.6f)) < halfH * 0.42f);
                    bool hole = Vector2.Distance(new Vector2(u, v), new Vector2(0.62f, -halfH * 0.55f)) < 0.035f;   // 穴
                    return (shaft || foot) && !hole && toe >= 0;
                }
                case FishPattern.Can:
                {
                    // 円柱を横から見た形。へこみで少しゆがむ
                    float dent = 0.04f * Mathf.Exp(-Mathf.Pow((v - halfH * 0.1f) / 0.12f, 2f));
                    return u > 0.14f + dent + jag * 0.3f && u < 0.86f && Mathf.Abs(v) < halfH * 0.96f;
                }
                case FishPattern.Bottle:
                {
                    // 胴（左）→ 肩 → 首（右）。首の先は割れてギザギザ
                    if (u > 0.04f && u < 0.62f) return Mathf.Abs(v) < halfH * 0.92f;
                    if (u >= 0.62f && u < 0.76f) return Mathf.Abs(v) < Mathf.Lerp(halfH * 0.92f, halfH * 0.36f, (u - 0.62f) / 0.14f);
                    return u < 0.94f + jag * 3f && Mathf.Abs(v) < halfH * 0.36f;
                }
            }
            return false;
        }

        static Color PaintJunk(FishSpecies sp, float u, float v, float seed)
        {
            float halfH = sp.Aspect * 0.5f;
            float k = Mathf.Clamp01(v / halfH * 0.5f + 0.5f);
            Color c = Color.Lerp(sp.Belly, sp.Top, k);
            float n = Mathf.PerlinNoise(u * 18f + seed, v * 18f);
            switch (sp.Pattern)
            {
                case FishPattern.Boot:
                    if (v < -halfH * 0.82f) c = new Color(0.08f, 0.08f, 0.08f);                        // 靴底
                    if (n > 0.68f) c = Color.Lerp(c, sp.Accent, 0.7f);                                    // 泥・はがれ
                    if (Mathf.Abs(u - 0.34f) < 0.012f && v > 0) c *= 0.6f;                              // しわ
                    break;
                case FishPattern.Can:
                    if (Mathf.Abs(v) < halfH * 0.35f) c = Color.Lerp(sp.Accent, new Color(0.9f, 0.85f, 0.8f), Mathf.PerlinNoise(u * 6f, v * 6f) * 0.5f);   // 色あせたラベル
                    if (Mathf.Abs(Mathf.Abs(v) - halfH * 0.9f) < halfH * 0.04f) c *= 0.7f;              // ふちの段
                    if (n > 0.62f) c = Color.Lerp(c, new Color(0.55f, 0.28f, 0.12f), 0.75f);              // さび
                    c += Color.white * 0.18f * Mathf.Clamp01(1f - Mathf.Abs(u - 0.32f) * 14f);           // 金属のつや
                    break;
                case FishPattern.Bottle:
                    c += Color.white * 0.25f * Mathf.Clamp01(1f - Mathf.Abs(v - halfH * 0.45f) * 18f);  // ガラスのつや
                    if (u > 0.15f && u < 0.5f && Mathf.Abs(v) < halfH * 0.5f && n > 0.35f) c = Color.Lerp(sp.Accent, new Color(0.6f, 0.55f, 0.4f), n);   // はがれかけのラベル
                    if (n > 0.75f) c *= 0.75f;                                                           // 汚れ
                    break;
            }
            float grain = Mathf.PerlinNoise(u * 300f, v * 300f) * 0.08f - 0.04f;
            return c + new Color(grain, grain, grain);
        }

        static Color PaintFish(FishSpecies sp, float u, float v, float seed)
        {
            if (sp.IsJunk) return PaintJunk(sp, u, v, seed);
            float halfH = sp.Aspect * 0.5f;
            float k = Mathf.Clamp01(v / halfH * 0.5f + 0.5f);          // 0 = 腹 … 1 = 背
            Color c = Color.Lerp(sp.Belly, sp.Top, Mathf.SmoothStep(0.15f, 0.85f, k));
            switch (sp.Pattern)
            {
                case FishPattern.Tai:
                    if (k > 0.45f && Mathf.PerlinNoise(u * 30f + seed, v * 30f) > 0.72f) c = Color.Lerp(c, sp.Accent, 0.8f);
                    break;
                case FishPattern.Shimaaji:
                case FishPattern.Buri:
                    if (Mathf.Abs(v - halfH * 0.05f) < halfH * 0.10f && u > 0.15f && u < 0.92f) c = Color.Lerp(c, sp.Accent, 0.85f);
                    break;
                case FishPattern.Okoze:
                    c = Color.Lerp(c, sp.Accent * 0.8f, Mathf.PerlinNoise(u * 14f + seed, v * 14f) * 0.8f);
                    if (Mathf.PerlinNoise(u * 40f, v * 40f + seed) > 0.7f) c *= 0.6f;
                    break;
                case FishPattern.Iwashi:
                    // 体の横に黒い点が一列（イワシの七つ星）
                    if (u > 0.3f && u < 0.82f && Mathf.Abs(v + halfH * 0.05f) < halfH * 0.16f && Mathf.Repeat(u * 14f, 1f) < 0.38f) c = sp.Accent;
                    if (k > 0.6f) c = Color.Lerp(c, new Color(0.35f, 0.55f, 0.75f), 0.3f);
                    break;
                case FishPattern.Maguro:
                    if (u > 0.2f && u < 0.36f && Mathf.Abs(v) > halfH * 0.35f && Mathf.Repeat(u * 60f, 1f) < 0.5f) c = sp.Accent;   // 小離鰭
                    if (k > 0.55f) c = Color.Lerp(c, new Color(0.25f, 0.35f, 0.65f), Mathf.PerlinNoise(u * 6f, seed) * 0.4f);
                    break;
            }
            // 尾びれは少し濃く
            if (u < 0.2f) c = Color.Lerp(c, sp.Top, 0.5f);
            // エラのライン
            float gill = Mathf.Abs(u - 0.8f + v * v * 2f);
            if (gill < 0.006f && Mathf.Abs(v) < halfH * 0.7f) c *= 0.7f;
            // 目
            Vector2 eye = new Vector2(0.90f, halfH * 0.25f);
            float d = Vector2.Distance(new Vector2(u, v), eye);
            float er = Mathf.Max(0.022f, sp.Aspect * 0.075f);
            if (d < er) c = d < er * 0.55f ? Color.black : (d < er * 0.7f ? new Color(0.9f, 0.75f, 0.2f) : Color.white);
            if (Vector2.Distance(new Vector2(u, v), eye + new Vector2(-er * 0.15f, er * 0.2f)) < er * 0.15f) c = Color.white;
            // 写真を印刷した紙っぽい、つや・ざらつき
            float grain = Mathf.PerlinNoise(u * 300f, v * 300f) * 0.08f - 0.04f;
            c += new Color(grain, grain, grain) + Color.white * 0.12f * Mathf.Clamp01(1f - Mathf.Abs(k - 0.75f) * 6f);
            return c;
        }

        static bool[] Dilate(bool[] m, int w, int h, int r)
        {
            var o = new bool[m.Length];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    if (!m[y * w + x]) continue;
                    for (int dy = -r; dy <= r; dy++)
                    {
                        int yy = y + dy; if (yy < 0 || yy >= h) continue;
                        for (int dx = -r; dx <= r; dx++)
                        {
                            int xx = x + dx; if (xx < 0 || xx >= w) continue;
                            if (dx * dx + dy * dy <= r * r) o[yy * w + xx] = true;
                        }
                    }
                }
            return o;
        }

        static Color CardboardColor(int x, int y)
        {
            float n = Mathf.PerlinNoise(x * 0.05f, y * 0.05f) * 0.12f;
            float flute = Mathf.Sin(x * 0.6f) * 0.02f;
            return Cardboard * (0.92f + n + flute) + new Color(0, 0, 0, 1);
        }

        // ------------------------------------------------------------ 背景

        /// <summary>段ボールに青い絵の具を塗った海の背景</summary>
        public static Texture2D OceanBackdrop()
        {
            const int W = 512, H = 256;
            var t = NewTex(W, H);
            var px = new Color[W * H];
            var deep = new Color(0.10f, 0.25f, 0.48f);
            var shallow = new Color(0.30f, 0.65f, 0.85f);
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    float v = y / (float)H;
                    // 刷毛で横に塗った跡
                    float stroke = Mathf.PerlinNoise(x * 0.006f, y * 0.12f) * 0.25f - 0.12f;
                    Color c = Color.Lerp(deep, shallow, Mathf.Clamp01(v + stroke));
                    // 塗り残しで段ボールが見える
                    if (Mathf.PerlinNoise(x * 0.03f + 7f, y * 0.05f) > 0.78f) c = Color.Lerp(c, Cardboard, 0.6f);
                    // 光の筋（紙を貼ったような）
                    float ray = Mathf.Repeat((x + y * 0.6f) / W * 5f, 1f);
                    if (v > 0.45f && ray < 0.06f) c = Color.Lerp(c, new Color(0.85f, 0.95f, 1f), 0.25f * v);
                    c.a = 1;
                    px[y * W + x] = c;
                }
            t.SetPixels(px); t.Apply(true);
            t.wrapMode = TextureWrapMode.Repeat;
            return t;
        }

        /// <summary>砂（段ボールに黄土色＋点々）</summary>
        public static Texture2D Sand()
        {
            const int W = 256, H = 256;
            var t = NewTex(W, H);
            var px = new Color[W * H];
            var rng = new System.Random(5);
            for (int i = 0; i < px.Length; i++)
            {
                int x = i % W, y = i / W;
                Color c = Color.Lerp(new Color(0.86f, 0.76f, 0.52f), Cardboard, Mathf.PerlinNoise(x * 0.04f, y * 0.04f) * 0.7f);
                if (rng.NextDouble() < 0.03) c *= 0.75f;
                c.a = 1; px[i] = c;
            }
            t.SetPixels(px); t.Apply(true);
            t.wrapMode = TextureWrapMode.Repeat;
            return t;
        }

        /// <summary>波打ったシルエット（海藻・岩・サンゴ）を段ボールのふち付きで</summary>
        public static Texture2D Seaweed(Color color, int seed)
        {
            const int W = 128, H = 512;
            var rng = new System.Random(seed);
            float phase = (float)rng.NextDouble() * 6f;
            var mask = new bool[W * H];
            for (int y = 0; y < H; y++)
            {
                float v = y / (float)H;
                float cx = W * 0.5f + Mathf.Sin(v * 9f + phase) * W * 0.18f;
                float half = W * 0.22f * (1f - v * 0.75f) * (0.8f + 0.2f * Mathf.Sin(v * 40f + phase));
                for (int x = 0; x < W; x++) mask[y * W + x] = Mathf.Abs(x - cx) < half;
            }
            return Silhouette(mask, W, H, color, 5);
        }

        public static Texture2D Rock(Color color, int seed)
        {
            const int W = 256, H = 160;
            float ph = seed * 1.7f;
            var mask = new bool[W * H];
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    float u = x / (float)W - 0.5f, v = y / (float)H;
                    float top = 0.85f * Mathf.Sqrt(Mathf.Max(0, 1f - 4f * u * u)) * (0.85f + 0.15f * Mathf.Sin(u * 13f + ph));
                    mask[y * W + x] = v < top && v > 0.02f;
                }
            return Silhouette(mask, W, H, color, 6);
        }

        static Texture2D Silhouette(bool[] mask, int w, int h, Color color, int rim)
        {
            var outer = Dilate(mask, w, h, rim);
            var t = NewTex(w, h);
            var px = new Color[w * h];
            for (int i = 0; i < px.Length; i++)
            {
                int x = i % w, y = i / w;
                if (mask[i])
                {
                    var c = color * (0.85f + Mathf.PerlinNoise(x * 0.05f, y * 0.05f) * 0.3f);
                    c.a = 1; px[i] = c;
                }
                else if (outer[i]) px[i] = CardboardColor(x, y);
                else px[i] = Color.clear;
            }
            t.SetPixels(px); t.Apply(true);
            return t;
        }

        /// <summary>網（ひもを編んだ格子 + 丸い枠）</summary>
        public static Texture2D NetTexture(Color rope)
        {
            const int S = 128;
            var t = NewTex(S, S);
            var px = new Color[S * S];
            for (int y = 0; y < S; y++)
                for (int x = 0; x < S; x++)
                {
                    float u = x / (float)S - 0.5f, v = y / (float)S - 0.5f;
                    float r = Mathf.Sqrt(u * u + v * v);
                    bool grid = Mathf.Repeat((u + v) * 9f, 1f) < 0.12f || Mathf.Repeat((u - v) * 9f, 1f) < 0.12f;
                    bool ring = r > 0.44f && r < 0.49f;
                    bool knot = grid && Mathf.Repeat((u + v) * 9f + 0.06f, 1f) < 0.24f && Mathf.Repeat((u - v) * 9f + 0.06f, 1f) < 0.24f;
                    if (r < 0.49f && (grid || ring)) px[y * S + x] = knot ? rope * 0.7f + new Color(0, 0, 0, 1) : rope;
                    else px[y * S + x] = Color.clear;
                }
            t.SetPixels(px); t.Apply(true);
            return t;
        }

        /// <summary>丸（泡・照準用）</summary>
        public static Texture2D Circle(Color fill, Color edge, float edgeWidth)
        {
            const int S = 64;
            var t = NewTex(S, S);
            var px = new Color[S * S];
            for (int y = 0; y < S; y++)
                for (int x = 0; x < S; x++)
                {
                    float r = new Vector2(x / (float)S - 0.5f, y / (float)S - 0.5f).magnitude * 2f;
                    px[y * S + x] = r > 1f ? Color.clear : (r > 1f - edgeWidth ? edge : fill);
                }
            t.SetPixels(px); t.Apply(true);
            return t;
        }
    }
}
