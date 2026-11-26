using System.Collections.Generic;
using UnityEngine;

namespace TsuriIto
{
    /// <summary>
    /// WorldState を見て、魚・網・照準の GameObject を作る／動かす。ホストもゲストも同じ処理。
    /// ゲストは 20Hz のスナップショットしか来ないので、位置はなめらかに補間する。
    /// </summary>
    public class GameView : MonoBehaviour
    {
        public static readonly Color[] PlayerColors =
        {
            new Color(1f, 0.55f, 0.15f), new Color(0.25f, 0.85f, 1f), new Color(0.55f, 1f, 0.3f), new Color(1f, 0.45f, 0.8f),
        };

        public Camera Cam;
        public int LocalPlayerId;
        /// <summary>ゲスト側：自分の照準は通信を待たずに手元の値で表示する</summary>
        public Vector3 LocalAim = Vector3.forward;

        /// <summary>イベント（捕獲など）を受け取ったとき。HUD・効果音・LED で使う</summary>
        public event System.Action<GameEvent> EventReceived;

        class FishView
        {
            public Transform root, card;
            public Vector3 target;
            public FishData data;
            public float hitShake, seen;
        }

        readonly Dictionary<ushort, FishView> fish = new Dictionary<ushort, FishView>();
        readonly Dictionary<ushort, (Transform t, Vector3 target)> nets = new Dictionary<ushort, (Transform, Vector3)>();
        readonly Dictionary<byte, Transform> crosshairs = new Dictionary<byte, Transform>();
        readonly Texture2D[] netTex = new Texture2D[4];
        readonly Texture2D[] ringTex = new Texture2D[4];
        int lastEventSeq = -1;

        /// <summary>表示中のものを全部消す（モードを切り替えて魚の番号が振り直されるとき）</summary>
        public void Clear()
        {
            foreach (var v in fish.Values) Destroy(v.root.gameObject);
            foreach (var v in nets.Values) Destroy(v.t.gameObject);
            foreach (var c in crosshairs.Values) Destroy(c.gameObject);
            fish.Clear(); nets.Clear(); crosshairs.Clear();
            lastEventSeq = -1;
        }

        public void Apply(WorldState s, bool interpolate)
        {
            // ---- 魚
            var alive = new HashSet<ushort>();
            foreach (var f in s.Fish)
            {
                alive.Add(f.Id);
                if (!fish.TryGetValue(f.Id, out var v)) { v = CreateFish(f); fish[f.Id] = v; }
                v.data = f;
                v.target = f.Pos;
                if (!interpolate) v.root.position = f.Pos;
            }
            RemoveMissing(fish, alive, v => Destroy(v.root.gameObject));

            // ---- 網
            alive.Clear();
            foreach (var n in s.Nets)
            {
                alive.Add(n.Id);
                if (!nets.TryGetValue(n.Id, out var v))
                {
                    var go = CardboardArt.Card("Net", NetTex(n.Owner), Vector2.one, transform, 0.3f);
                    go.transform.position = n.Pos;
                    v = (go.transform, n.Pos);
                }
                v.target = n.Pos;
                if (!interpolate) v.t.position = n.Pos;
                float size = Mathf.Lerp(0.5f, Balance.NetRadius * 2.2f, Mathf.Clamp01(n.Age * 4f));
                v.t.localScale = Vector3.one * size;
                v.t.rotation = Cam.transform.rotation * Quaternion.Euler(0, 0, n.Age * 400f);
                nets[n.Id] = v;
            }
            RemoveMissing(nets, alive, v => Destroy(v.t.gameObject));

            // ---- 照準
            var players = new HashSet<byte>();
            foreach (var p in s.Players)
            {
                players.Add(p.Id);
                if (!crosshairs.TryGetValue(p.Id, out var c))
                {
                    c = CardboardArt.Card("Crosshair" + p.Id, RingTex(p.Id), Vector2.one, transform, 0.5f).transform;
                    crosshairs[p.Id] = c;
                }
                bool local = p.Id == LocalPlayerId;
                Vector3 aim = local ? LocalAim : p.Aim;
                c.position = Cam.transform.position + aim.normalized * (local ? 6f : 6.2f);
                c.rotation = Cam.transform.rotation;
                c.localScale = Vector3.one * (local ? 0.42f : 0.32f);
            }
            foreach (var id in new List<byte>(crosshairs.Keys))
                if (!players.Contains(id)) { Destroy(crosshairs[id].gameObject); crosshairs.Remove(id); }

            // ---- イベント（同じものが何回か届くので、連番で 1 回だけ処理する）
            foreach (var e in s.Events)
            {
                if (lastEventSeq >= 0 && (short)(e.Seq - lastEventSeq) <= 0) continue;
                lastEventSeq = e.Seq;
                HandleEvent(e);
            }
        }

        static void RemoveMissing<T>(Dictionary<ushort, T> dict, HashSet<ushort> alive, System.Action<T> destroy)
        {
            List<ushort> gone = null;
            foreach (var kv in dict) if (!alive.Contains(kv.Key)) (gone ??= new List<ushort>()).Add(kv.Key);
            if (gone == null) return;
            foreach (var id in gone) { destroy(dict[id]); dict.Remove(id); }
        }

        void HandleEvent(GameEvent e)
        {
            if (e.Type == GameEventType.Catch && fish.TryGetValue(e.FishId, out var v))
            {
                // 表示中の魚を、網に絡まって落ちる演出に渡す（WorldState からは消えている）
                var anim = v.root.gameObject.AddComponent<CaughtFishAnim>();
                anim.Begin(NetTex(e.Player), Cam);
                fish.Remove(e.FishId);
            }
            else if (e.Type == GameEventType.Hit && fish.TryGetValue(e.FishId, out var h)) h.hitShake = 0.4f;
            EventReceived?.Invoke(e);
        }

        void Update()
        {
            float k = 1f - Mathf.Exp(-14f * Time.deltaTime);
            foreach (var v in fish.Values)
            {
                var sp = FishSpecies.Get(v.data.Species);
                // 補間（ホストは毎フレーム最新なので k はほぼ追従）
                v.root.position = Vector3.Lerp(v.root.position, v.target + Vector3.right * v.data.Dir * sp.Speed * 0.03f, k);
                // 段ボールの板がゆらゆら泳ぐ：向き（裏返し）＋ 首振り ＋ 当たったときのぶるぶる
                float t = Time.time * (2.5f + sp.Speed * 0.5f) + v.data.Id;
                float shake = v.hitShake > 0 ? Mathf.Sin(Time.time * 60f) * 12f * v.hitShake : 0f;
                v.hitShake = Mathf.Max(0, v.hitShake - Time.deltaTime);
                v.card.localRotation = Quaternion.Euler(0, Mathf.Sin(t) * 14f, Mathf.Sin(t * 0.5f) * 3f + shake);
                v.card.localScale = new Vector3(v.data.Dir, 1, 1);
                // 弱っている（HP が減った）魚は少し傾ける
                if (v.data.Hp < sp.Hp) v.card.localRotation *= Quaternion.Euler(0, 0, -8f * (sp.Hp - v.data.Hp) * v.data.Dir);
            }
            foreach (var n in nets.Values) n.t.position = Vector3.Lerp(n.t.position, n.target, k);
        }

        FishView CreateFish(FishData f)
        {
            var sp = FishSpecies.Get(f.Species);
            var tex = CardboardArt.FishTextures(sp);
            var root = new GameObject($"Fish_{sp.Key}_{f.Id}").transform;
            root.SetParent(transform, false);
            root.position = f.Pos;
            var card = new GameObject("Card").transform;
            card.SetParent(root, false);
            float h = sp.Length * tex[0].height / tex[0].width;
            var size = new Vector2(sp.Length, h);
            CardboardArt.Card("Front", tex[0], size, card);
            // 段ボールの厚み：少し後ろにずらした茶色い板を 2 枚
            for (int i = 1; i <= 2; i++)
            {
                var b = CardboardArt.Card("Thickness", tex[1], size, card);
                b.transform.localPosition = new Vector3(0.012f * i, -0.012f * i, 0.03f * i);
            }
            // 上から吊るしている割りばし
            var stickTex = new Texture2D(2, 2);
            stickTex.SetPixels(new[] { CardboardArt.CardboardDark, CardboardArt.Cardboard, CardboardArt.CardboardDark, CardboardArt.Cardboard });
            stickTex.Apply();
            var stick = CardboardArt.Card("Stick", stickTex, new Vector2(0.07f, 14f), root, 0f);
            stick.transform.localPosition = new Vector3(0, h * 0.35f + 7f, 0.05f);
            return new FishView { root = root, card = card, target = f.Pos, data = f };
        }

        Texture2D NetTex(int owner)
        {
            owner = Mathf.Clamp(owner, 0, 3);
            return netTex[owner] ??= CardboardArt.NetTexture(Color.Lerp(PlayerColors[owner], Color.white, 0.35f));
        }

        Texture2D RingTex(int owner)
        {
            owner = Mathf.Clamp(owner, 0, 3);
            return ringTex[owner] ??= CardboardArt.Circle(new Color(1, 1, 1, 0), PlayerColors[owner], 0.18f);
        }
    }

    /// <summary>捕まった魚：網に絡まってクルクル回りながら下へ落ち、フェードアウトする</summary>
    public class CaughtFishAnim : MonoBehaviour
    {
        float t;
        Vector3 vel;
        float spin;
        Renderer[] renderers;
        Transform net;

        public void Begin(Texture2D netTex, Camera cam)
        {
            var stick = transform.Find("Stick");
            if (stick != null) Destroy(stick.gameObject);   // 吊るしていたひもが切れる
            net = CardboardArt.Card("TangledNet", netTex, Vector2.one * 2.2f, transform, 0.3f).transform;
            net.localPosition = new Vector3(0, 0, -0.08f);
            vel = new Vector3(Random.Range(-1f, 1f), 3.5f, 0);
            spin = Random.Range(300f, 480f) * (Random.value < 0.5f ? -1 : 1);
            renderers = GetComponentsInChildren<Renderer>();
            foreach (var r in renderers) r.material = r.material;   // 個別にフェードさせるため複製
        }

        void Update()
        {
            t += Time.deltaTime;
            vel += Vector3.down * 9f * Time.deltaTime;
            transform.position += vel * Time.deltaTime;
            transform.Rotate(0, 0, spin * Time.deltaTime, Space.Self);
            float shrink = Mathf.Lerp(1f, 0.6f, t / 1.6f);
            transform.localScale = Vector3.one * shrink;
            float a = Mathf.Clamp01(1.6f - t);
            foreach (var r in renderers) { var c = r.material.color; c.a = a; r.material.color = c; }
            if (t > 1.6f) Destroy(gameObject);
        }
    }
}
