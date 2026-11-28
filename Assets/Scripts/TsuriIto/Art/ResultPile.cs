using System.Collections.Generic;
using UnityEngine;

namespace TsuriIto
{
    /// <summary>
    /// リザルトで、捕まえた魚を上から落として山積みにする（物理）。
    /// 画面の決めた範囲（プレイヤーごと）の手前に、段ボールの箱（床と左右の壁）を置き、
    /// 魚の板を 1 匹ずつ落とす。小さい魚から順に、マグロは最後にどすん。
    /// 板は画面に平行な面の中だけで動く（奥行き方向には動かない）。
    /// </summary>
    public class ResultPile : MonoBehaviour
    {
        public Camera Cam;
        public GameAudio Audio;
        public CameraFx CamFx;

        const float Depth = 7f;             // カメラからの距離（ゲームの魚より手前）
        const float FishScale = 0.32f;      // 実際の魚の長さに対する大きさ
        const int MaxPieces = 70;           // 1 つの山に落とす数の上限（イワシが多すぎるとき）

        class Drop { public int pile; public byte species; }
        readonly List<GameObject> objs = new List<GameObject>();
        readonly Queue<Drop> queue = new Queue<Drop>();
        readonly List<(Vector3 left, Vector3 right, float top)> piles = new List<(Vector3, Vector3, float)>();
        float timer, interval;
        static PhysicsMaterial mat;
        static readonly Dictionary<byte, Material> fishMat = new Dictionary<byte, Material>();
        Material boxMat, boxDarkMat;

        public bool Running => objs.Count > 0;

        /// <summary>
        /// 山を作り始める。areas = 画面上の範囲（GUI 座標：左上が原点、高さ 720 基準）、species = その山に落とす魚（捕まえた順）
        /// </summary>
        public void Begin(List<(Rect area, List<byte> species)> list, float guiScale)
        {
            Clear();
            int total = 0;
            for (int i = 0; i < list.Count; i++)
            {
                var (area, species) = list[i];
                var bl = ToWorld(area.xMin, area.yMax, guiScale);
                var br = ToWorld(area.xMax, area.yMax, guiScale);
                var tl = ToWorld(area.xMin, area.yMin, guiScale);
                piles.Add((bl, br, tl.y));
                BuildBox(bl, br, tl.y);
                // 小さい魚から順に、マグロは最後（どすん）。イワシが多すぎたら間引く
                var order = new List<byte>(species);
                order.Sort((a, b) => FishSpecies.Get(a).Points.CompareTo(FishSpecies.Get(b).Points));
                if (order.Count > MaxPieces)
                {
                    var keep = new List<byte>();
                    int iwashiKeep = MaxPieces - order.FindAll(s => s != FishSpecies.Iwashi.Id).Count;
                    foreach (var s in order) if (s != FishSpecies.Iwashi.Id || iwashiKeep-- > 0) keep.Add(s);
                    order = keep;
                }
                foreach (var s in order) queue.Enqueue(new Drop { pile = i, species = s });
                total += order.Count;
            }
            // 何匹いても 3 秒くらいで落とし終わる（少なければゆっくり）
            interval = Mathf.Clamp(3f / Mathf.Max(1, total), 0.035f, 0.18f);
            // 山ごとに交互に落とす
            var all = new List<Drop>(queue);
            queue.Clear();
            all.Sort((a, b) => 0);
            var byPile = new List<Queue<Drop>>();
            for (int i = 0; i < list.Count; i++) byPile.Add(new Queue<Drop>());
            foreach (var d in all) byPile[d.pile].Enqueue(d);
            bool any = true;
            while (any)
            {
                any = false;
                foreach (var q in byPile) if (q.Count > 0) { queue.Enqueue(q.Dequeue()); any = true; }
            }
            timer = 0.2f;
        }

        public void Clear()
        {
            foreach (var o in objs) if (o != null) Destroy(o);
            objs.Clear();
            queue.Clear();
            piles.Clear();
        }

        Vector3 ToWorld(float gx, float gy, float guiScale)
        {
            float vx = gx * guiScale / Screen.width, vy = 1f - gy * guiScale / Screen.height;
            return Cam.ViewportToWorldPoint(new Vector3(vx, vy, Depth));
        }

        /// <summary>段ボールの箱：奥の板（見た目）＋ 床と左右の壁（当たり判定）</summary>
        void BuildBox(Vector3 bl, Vector3 br, float topY)
        {
            mat ??= new PhysicsMaterial("fish") { bounciness = 0.15f, dynamicFriction = 0.5f, staticFriction = 0.7f, bounceCombine = PhysicsMaterialCombine.Maximum };
            if (boxMat == null)
            {
                boxMat = CardboardArt.NewMaterial(Solid(new Color(0.62f, 0.45f, 0.28f)), 0f);
                boxDarkMat = CardboardArt.NewMaterial(Solid(new Color(0.42f, 0.29f, 0.17f)), 0f);
            }
            float w = br.x - bl.x, h = Mathf.Max(0.5f, (topY - bl.y) * 0.45f);   // 箱は範囲の下半分くらいの高さ
            var center = (bl + br) * 0.5f;
            // 奥の板（箱の内側）
            Quad("PileBack", new Vector3(center.x, bl.y + h * 0.5f, Depth + 0.6f), new Vector2(w, h), boxDarkMat);
            // 手前のふち（箱の手前の板。低め）
            Quad("PileFront", new Vector3(center.x, bl.y + 0.18f, Depth - 0.4f), new Vector2(w + 0.2f, 0.36f), boxMat);
            // 当たり判定：床・左右の壁（壁は高くして、こぼれないように）
            Wall(new Vector3(center.x, bl.y - 0.25f, Depth), new Vector3(w + 1f, 0.5f, 3f));
            Wall(new Vector3(bl.x - 0.25f, bl.y + 6f, Depth), new Vector3(0.5f, 12f, 3f));
            Wall(new Vector3(br.x + 0.25f, bl.y + 6f, Depth), new Vector3(0.5f, 12f, 3f));
        }

        static Texture2D Solid(Color c) { var t = new Texture2D(1, 1); t.SetPixel(0, 0, c); t.Apply(); return t; }

        void Quad(string name, Vector3 pos, Vector2 size, Material m)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            go.transform.position = pos;
            go.transform.rotation = Cam.transform.rotation;
            go.transform.localScale = new Vector3(size.x, size.y, 1);
            go.AddComponent<MeshFilter>().sharedMesh = CardboardArt.Quad;
            var r = go.AddComponent<MeshRenderer>(); r.sharedMaterial = m; r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            objs.Add(go);
        }

        void Wall(Vector3 pos, Vector3 size)
        {
            var go = new GameObject("PileWall");
            go.transform.SetParent(transform, false);
            go.transform.position = pos;
            var c = go.AddComponent<BoxCollider>(); c.size = size; c.sharedMaterial = mat;
            objs.Add(go);
        }

        void Update()
        {
            if (queue.Count == 0) return;
            timer -= Time.deltaTime;
            while (timer <= 0 && queue.Count > 0)
            {
                timer += interval;
                Spawn(queue.Dequeue());
            }
        }

        void Spawn(Drop d)
        {
            var sp = FishSpecies.Get(d.species);
            var (bl, br, top) = piles[d.pile];
            var tex = CardboardArt.FishTextures(sp)[0];
            float len = sp.Length * FishScale, hgt = len * tex.height / tex.width;
            if (!fishMat.TryGetValue(d.species, out var m) || m == null) fishMat[d.species] = m = CardboardArt.NewMaterial(tex, 0.4f);

            var go = new GameObject("PileFish_" + sp.Key);
            go.transform.SetParent(transform, false);
            float x = Random.Range(bl.x + len * 0.5f, Mathf.Max(bl.x + len * 0.5f, br.x - len * 0.5f));
            go.transform.position = new Vector3(x, top + hgt + Random.Range(0f, 0.6f), Depth + Random.Range(-0.05f, 0.05f));
            go.transform.rotation = Cam.transform.rotation * Quaternion.Euler(0, 0, Random.Range(-25f, 25f));
            // 見た目の板（向きはランダムに左右）
            var vis = new GameObject("Card");
            vis.transform.SetParent(go.transform, false);
            vis.transform.localScale = new Vector3(len * (Random.value < 0.5f ? -1f : 1f), hgt, 1f);
            vis.AddComponent<MeshFilter>().sharedMesh = CardboardArt.Quad;
            var r = vis.AddComponent<MeshRenderer>(); r.sharedMaterial = m; r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            // 当たり判定（板の形より少し細め）と物理
            var col = go.AddComponent<BoxCollider>();
            col.size = new Vector3(len * 0.92f, hgt * 0.7f, 0.5f);
            col.sharedMaterial = mat;
            var rb = go.AddComponent<Rigidbody>();
            rb.mass = Mathf.Max(0.2f, sp.Length);
            rb.constraints = RigidbodyConstraints.FreezePositionZ | RigidbodyConstraints.FreezeRotationX | RigidbodyConstraints.FreezeRotationY;
            rb.angularVelocity = new Vector3(0, 0, Random.Range(-4f, 4f));
            rb.linearVelocity = new Vector3(Random.Range(-0.5f, 0.5f), -2f, 0);
            rb.interpolation = RigidbodyInterpolation.Interpolate;
            rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            var land = go.AddComponent<PileLanding>();
            land.Owner = this; land.Big = sp.Hp >= 3; land.Size = sp.Length;
            objs.Add(go);
            // 板の重なりで z ファイティングしないよう、少しずつ手前に
            vis.transform.localPosition = new Vector3(0, 0, -0.002f * (objs.Count % 50));
        }

        /// <summary>魚が初めて何かに当たったとき（着地の音・ゆれ）</summary>
        public void OnLanded(bool big, float size)
        {
            if (Audio == null) return;
            if (big)
            {
                Audio.Play(Audio.Gong, 0.5f, 1.4f);
                Audio.Play(Audio.Hit, 1f, 0.5f);
                CamFx?.Shake(0.5f);
            }
            else Audio.Play(Audio.Bubble, 0.35f, Mathf.Lerp(1.6f, 0.8f, Mathf.InverseLerp(1f, 5f, size)));
        }
    }

    /// <summary>落とした魚の、最初の着地だけを知らせる</summary>
    public class PileLanding : MonoBehaviour
    {
        public ResultPile Owner;
        public bool Big;
        public float Size;
        bool landed;
        void OnCollisionEnter(Collision c)
        {
            if (landed) return;
            landed = true;
            Owner?.OnLanded(Big, Size);
        }
    }
}
