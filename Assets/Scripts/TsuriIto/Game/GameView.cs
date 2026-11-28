using System.Collections.Generic;
using UnityEngine;

namespace TsuriIto
{
    /// <summary>
    /// WorldState を見て、魚・網・照準の GameObject を作る／動かす。ホストもゲストも同じ処理。
    /// ゲストは 20Hz のスナップショットしか来ないので、位置はなめらかに補間する。
    /// 魚は「割りばしで吊るした段ボールの人形」として、振り子のようにゆれる。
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
        /// <summary>二丁拳銃の左手の照準（null = 使っていない）</summary>
        public Vector3? LocalAim2;
        Transform crosshair2;
        float localPulse2;
        /// <summary>ふたり対戦の 2P（この Mac で遊ぶ 2 人目）のプレイヤー番号。-1 = いない</summary>
        public int SecondLocalPlayerId = -1;
        /// <summary>2P の照準（通信を待たずに手元の値で表示する）</summary>
        public Vector3 SecondLocalAim = Vector3.forward;
        float localPulseB;

        /// <summary>イベント（捕獲など）を受け取ったとき。HUD・効果音・LED で使う</summary>
        public event System.Action<GameEvent> EventReceived;
        /// <summary>網が新しく出たとき（だれが撃ったかに関係なく）。効果音・泡に使う</summary>
        public event System.Action<NetData> NetSpawned;

        const float FloorY = -5.55f;

        class FishView
        {
            public Transform root, hanger, card, shadow;
            public Renderer[] cardRenderers;
            public Vector3 target;
            public FishData data;
            public float hitShake, flash, swing, swingVel, sparkleTimer;
            public Vector3 lastTarget;
            public float tilt;          // 進む向きに合わせた傾き（右下 → 左上に泳ぐイワシ）
            public Transform aura;      // マグロの金色のオーラ
        }

        class NetView
        {
            public Transform t;
            public LineRenderer rope;
            public Vector3 target, launch;
            public float age, trailTimer;
        }

        readonly Dictionary<ushort, FishView> fish = new Dictionary<ushort, FishView>();
        readonly Dictionary<ushort, NetView> nets = new Dictionary<ushort, NetView>();
        readonly Dictionary<byte, Transform> crosshairs = new Dictionary<byte, Transform>();
        readonly Texture2D[] netTex = new Texture2D[4];
        readonly Texture2D[] ringTex = new Texture2D[4];
        readonly Material[] ropeMat = new Material[4];
        Texture2D stickTex, shadowTex, auraTex, junkAuraTex;
        int lastEventSeq = -1;
        float localPulse;      // 自分の照準のぷにっと（撃った・当てた）
        bool localHitMark;

        /// <summary>表示中のものを全部消す（モードを切り替えて魚の番号が振り直されるとき）</summary>
        public void Clear()
        {
            foreach (var v in fish.Values) { Destroy(v.root.gameObject); Destroy(v.shadow.gameObject); }
            foreach (var v in nets.Values) Destroy(v.t.gameObject);
            foreach (var c in crosshairs.Values) Destroy(c.gameObject);
            fish.Clear(); nets.Clear(); crosshairs.Clear();
            if (crosshair2 != null) { Destroy(crosshair2.gameObject); crosshair2 = null; }
            lastEventSeq = -1;
            ClearEffects();
        }

        /// <summary>外れた網・捕まった魚の演出（View の子として残っているもの）を消す</summary>
        public void ClearEffects()
        {
            foreach (var f in swarm) if (f.t != null) Destroy(f.t.gameObject);
            swarm.Clear();
            foreach (var a in GetComponentsInChildren<CaughtFishAnim>(true)) Destroy(a.gameObject);
            foreach (var a in GetComponentsInChildren<NetVanish>(true)) Destroy(a.gameObject);
            localPulse = localPulse2 = localPulseB = 0;
        }

        /// <summary>今の段階（イワシの大群の手前の群れなどに使う）</summary>
        public RoundStage Stage { get; private set; } = RoundStage.Normal;
        /// <summary>画面に出ているマグロ（HUD の目印に使う）</summary>
        public readonly List<Transform> MaguroOnScreen = new List<Transform>();

        public void Apply(WorldState s, bool interpolate)
        {
            Stage = s.Phase == GamePhase.Playing ? s.Stage : RoundStage.Normal;
            // ---- イベント（同じものが何回か届くので、連番で 1 回だけ処理する）
            // 捕まった魚は WorldState から消えているので、表示を消す前に処理する
            foreach (var e in s.Events)
            {
                if (lastEventSeq >= 0 && (short)(e.Seq - lastEventSeq) <= 0) continue;
                lastEventSeq = e.Seq;
                HandleEvent(e);
            }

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
            RemoveMissing(fish, alive, v => { Destroy(v.root.gameObject); Destroy(v.shadow.gameObject); });

            // ---- 網
            alive.Clear();
            foreach (var n in s.Nets)
            {
                alive.Add(n.Id);
                if (!nets.TryGetValue(n.Id, out var v))
                {
                    v = CreateNet(n);
                    nets[n.Id] = v;
                    NetSpawned?.Invoke(n);
                }
                v.target = n.Pos;
                v.age = n.Age;
                if (!interpolate) v.t.position = n.Pos;
            }
            RemoveMissing(nets, alive, v => v.t.gameObject.AddComponent<NetVanish>().rope = v.rope);

            // ---- 照準
            var players = new HashSet<byte>();
            foreach (var p in s.Players)
            {
                players.Add(p.Id);
                if (!crosshairs.TryGetValue(p.Id, out var c))
                {
                    c = CardboardArt.Card("Crosshair" + p.Id, RingTex(p.Id), Vector2.one, transform, 0.5f).transform;
                    var dot = CardboardArt.Card("Dot", CardboardArt.Circle(PlayerColors[p.Id % 4], Color.white, 0.35f), Vector2.one * 0.16f, c, 0.5f);
                    dot.transform.localPosition = new Vector3(0, 0, -0.01f);
                    crosshairs[p.Id] = c;
                }
                bool second = p.Id == SecondLocalPlayerId;
                bool local = p.Id == LocalPlayerId || second;
                Vector3 aim = second ? SecondLocalAim : p.Id == LocalPlayerId ? LocalAim : p.Aim;
                float lp = second ? localPulseB : localPulse;
                c.position = Cam.transform.position + aim.normalized * (local ? 6f : 6.2f);
                float pulse = local ? 1f + lp * 0.5f : 1f;
                // ふたり対戦では 2P の照準は逆回りに回る（重なっても見分けやすい）
                c.rotation = Cam.transform.rotation * Quaternion.Euler(0, 0, local ? lp * (second ? -90f : 90f) : 0f);
                c.localScale = Vector3.one * (local ? 0.42f : 0.32f) * pulse;
            }
            foreach (var id in new List<byte>(crosshairs.Keys))
                if (!players.Contains(id)) { Destroy(crosshairs[id].gameObject); crosshairs.Remove(id); }

            // 二丁拳銃の左手の照準（同じ色で、少し小さく、逆回りに回る）
            bool show2 = LocalAim2.HasValue && LocalPlayerId >= 0 && players.Contains((byte)LocalPlayerId);
            if (show2 && crosshair2 == null)
            {
                crosshair2 = CardboardArt.Card("Crosshair2", RingTex((byte)LocalPlayerId), Vector2.one, transform, 0.5f).transform;
                var dot = CardboardArt.Card("Dot", CardboardArt.Circle(Color.white, PlayerColors[LocalPlayerId % 4], 0.35f), Vector2.one * 0.16f, crosshair2, 0.5f);
                dot.transform.localPosition = new Vector3(0, 0, -0.01f);
            }
            if (crosshair2 != null)
            {
                crosshair2.gameObject.SetActive(show2);
                if (show2)
                {
                    crosshair2.position = Cam.transform.position + LocalAim2.Value.normalized * 6f;
                    crosshair2.rotation = Cam.transform.rotation * Quaternion.Euler(0, 0, -localPulse2 * 90f);
                    crosshair2.localScale = Vector3.one * 0.38f * (1f + localPulse2 * 0.5f);
                }
            }
        }

        public void PulseLocalCrosshair2(float amount) => localPulse2 = Mathf.Max(localPulse2, amount);
        /// <summary>ふたり対戦の 2P の照準をぷにっとさせる</summary>
        public void PulseSecondLocalCrosshair(float amount) => localPulseB = Mathf.Max(localPulseB, amount);

        /// <summary>自分が撃った・当てたときに照準をぷにっとさせる</summary>
        public void PulseLocalCrosshair(float amount) => localPulse = Mathf.Max(localPulse, amount);

        static void RemoveMissing<T>(Dictionary<ushort, T> dict, HashSet<ushort> alive, System.Action<T> destroy)
        {
            List<ushort> gone = null;
            foreach (var kv in dict) if (!alive.Contains(kv.Key)) (gone ??= new List<ushort>()).Add(kv.Key);
            if (gone == null) return;
            foreach (var id in gone) { destroy(dict[id]); dict.Remove(id); }
        }

        void HandleEvent(GameEvent e)
        {
            var color = PlayerColors[Mathf.Clamp(e.Player, 0, 3)];
            if (e.Type == GameEventType.Catch && fish.TryGetValue(e.FishId, out var v))
            {
                // 表示中の魚を、網に絡まって落ちる演出に渡す
                var sp = FishSpecies.Get(v.data.Species);
                Fx.I?.CatchBurst(v.root.position, color, sp.Hp >= 3);
                Destroy(v.shadow.gameObject);
                var anim = v.root.gameObject.AddComponent<CaughtFishAnim>();
                anim.Begin(NetTex(e.Player), v.data.Dir);
                fish.Remove(e.FishId);
                if (e.Player == LocalPlayerId) PulseLocalCrosshair(1f);
                if (e.Player == SecondLocalPlayerId) PulseSecondLocalCrosshair(1f);
            }
            else if (e.Type == GameEventType.Junk && fish.TryGetValue(e.FishId, out var j))
            {
                // ゴミ：網に絡まって落ちる（魚と同じ演出）。紙吹雪ではなく、灰色のもや
                Fx.I?.HitBurst(j.root.position, new Color(0.45f, 0.45f, 0.5f));
                Destroy(j.shadow.gameObject);
                var anim = j.root.gameObject.AddComponent<CaughtFishAnim>();
                anim.Begin(NetTex(e.Player), j.data.Dir);
                fish.Remove(e.FishId);
            }
            else if (e.Type == GameEventType.Hit && fish.TryGetValue(e.FishId, out var h))
            {
                h.hitShake = 0.45f;
                h.flash = 1f;
                h.swingVel += 260f * (Random.value < 0.5f ? -1 : 1);   // 叩かれて振り子が大きくゆれる
                Fx.I?.HitBurst(h.root.position, color);
                if (e.Player == LocalPlayerId) PulseLocalCrosshair(0.7f);
                if (e.Player == SecondLocalPlayerId) PulseSecondLocalCrosshair(0.7f);
            }
            EventReceived?.Invoke(e);
        }

        void Update()
        {
            float dt = Time.deltaTime;
            float k = 1f - Mathf.Exp(-14f * dt);
            localPulse = Mathf.MoveTowards(localPulse, 0, dt * 3f);
            localPulse2 = Mathf.MoveTowards(localPulse2, 0, dt * 3f);
            localPulseB = Mathf.MoveTowards(localPulseB, 0, dt * 3f);

            foreach (var v in fish.Values)
            {
                var sp = FishSpecies.Get(v.data.Species);
                v.root.position = Vector3.Lerp(v.root.position, v.target + Vector3.right * v.data.Dir * sp.Speed * 0.03f, k);
                // 進む向きに合わせて傾ける（上へ進む魚は頭が上を向く）
                var mv = v.target - v.lastTarget;
                if (mv.sqrMagnitude > 1e-6f && mv.sqrMagnitude < 4f)
                {
                    float want = Mathf.Atan2(mv.y, Mathf.Abs(mv.x) + 1e-4f) * Mathf.Rad2Deg;
                    if (sp.IsJunk) want = Mathf.Sin(Time.time * 0.9f + v.data.Id) * 35f;   // ゴミはくるくる、ゆっくり回りながら落ちる
                    else if (sp.Pattern != FishPattern.Iwashi) want *= 0.3f;   // ふつうの魚はゆらゆら分は少しだけ
                    v.tilt = Mathf.Lerp(v.tilt, Mathf.Clamp(want, -40f, 40f), 1f - Mathf.Exp(-(sp.IsJunk ? 2f : 8f) * dt));
                }
                v.lastTarget = v.target;
                if (v.aura != null)
                {
                    // マグロ：金色の輪がゆっくり回りながら、どくん、どくん
                    float beat = 1f + Mathf.Pow(Mathf.Abs(Mathf.Sin(Time.time * 3.2f)), 6f) * 0.18f;
                    v.aura.localScale = sp.IsJunk ? Vector3.one * sp.Length * 1.25f * (1f + Mathf.Sin(Time.time * 2f + v.data.Id) * 0.06f)
                                                  : new Vector3(sp.Length * 1.35f, sp.Length * 0.85f, 1) * beat;
                    v.aura.localRotation = Quaternion.Euler(0, 0, Time.time * 40f);
                }

                // 吊るした人形の振り子：進む向きと反対へ少し傾き、ばねで戻る
                float rest = -v.data.Dir * Mathf.Min(10f, sp.Speed * 1.6f) + Mathf.Sin(Time.time * 1.3f + v.data.Id) * 3f;
                v.swingVel += ((rest - v.swing) * 18f - v.swingVel * 3.2f) * dt;
                v.swing += v.swingVel * dt;
                v.hanger.localRotation = Quaternion.Euler(0, 0, v.swing);

                // 段ボールの板がぱたぱた泳ぐ：首振り＋しっぽ側の伸び縮み＋当たったときのぶるぶる
                float t = Time.time * (2.5f + sp.Speed * 0.6f) + v.data.Id;
                float shake = v.hitShake > 0 ? Mathf.Sin(Time.time * 60f) * 14f * v.hitShake : 0f;
                v.hitShake = Mathf.Max(0, v.hitShake - dt);
                var rot = Quaternion.Euler(0, Mathf.Sin(t) * 16f, Mathf.Sin(t * 0.5f) * 3f + shake + v.tilt * v.data.Dir);
                if (v.data.Hp < sp.Hp) rot *= Quaternion.Euler(0, 0, -10f * (sp.Hp - v.data.Hp) * v.data.Dir);   // 弱った魚は傾く
                v.card.localRotation = rot;
                v.card.localScale = new Vector3(v.data.Dir * (1f + Mathf.Sin(t * 2f) * 0.035f), 1f - Mathf.Sin(t * 2f) * 0.02f, 1);

                // 当たった瞬間に白く光る
                if (v.flash > 0)
                {
                    v.flash = Mathf.Max(0, v.flash - dt * 5f);
                    var c = Color.Lerp(Color.white, new Color(2.2f, 2.2f, 2.2f), v.flash);
                    foreach (var r in v.cardRenderers) r.material.color = c;
                }

                // 砂に落ちる影（高さで濃さと大きさが変わる）
                float height = v.root.position.y - FloorY;
                v.shadow.position = new Vector3(v.root.position.x, FloorY + 0.02f, v.root.position.z);
                float shadowScale = sp.Length * Mathf.Lerp(1f, 0.6f, height / 10f);
                v.shadow.localScale = new Vector3(shadowScale, shadowScale * 0.35f, 1);

                // 珍しい魚はキラキラ
                if (sp.Hp >= 3 && (v.sparkleTimer -= dt) <= 0) { v.sparkleTimer = 0.08f; Fx.I?.Sparkle(v.root.position, sp.Length * 0.45f); }
            }

            MaguroOnScreen.Clear();
            foreach (var v in fish.Values) if (v.aura != null && !FishSpecies.Get(v.data.Species).IsJunk) MaguroOnScreen.Add(v.root);
            UpdateSwarm(dt);

            foreach (var n in nets.Values)
            {
                n.t.position = Vector3.Lerp(n.t.position, n.target, k);
                float open = Mathf.Clamp01(n.age * 4f);
                float size = Mathf.Lerp(0.4f, Balance.NetRadius * 2.2f, 1f - (1f - open) * (1f - open)) * (1f + Mathf.Sin(n.age * 30f) * 0.04f * open);
                n.t.localScale = Vector3.one * size;
                n.t.rotation = Cam.transform.rotation * Quaternion.Euler(0, 0, n.age * 420f);
                UpdateRope(n.rope, n.launch, n.t.position, n.age);
                if ((n.trailTimer -= dt) <= 0) { n.trailTimer = 0.035f; Fx.I?.Trail(n.t.position); }
            }
        }

        // ---------------------------------------------------------------- イワシの大群の「手前の群れ」（見た目だけ。当たり判定なし）
        // カメラのすぐ前を、右下から左上へ大きなイワシがずらずら横切る。群れに巻き込まれた感じを出す
        class SwarmFish { public Transform t; public Vector3 local, vel; public float spin, life; }
        readonly List<SwarmFish> swarm = new List<SwarmFish>();
        float swarmTimer;
        Texture2D iwashiTex;
        Material swarmMat;

        void UpdateSwarm(float dt)
        {
            bool storm = Stage == RoundStage.Storm;
            if (storm)
            {
                swarmTimer -= dt;
                while (swarmTimer <= 0)
                {
                    swarmTimer += 0.035f;
                    SpawnSwarmFish();
                }
            }
            var cam = Cam.transform;
            for (int i = swarm.Count - 1; i >= 0; i--)
            {
                var f = swarm[i];
                f.life += dt;
                f.local += f.vel * dt * (storm ? 1f : 1.8f);   // 大群が終わったら速く去る
                f.t.position = cam.position + cam.rotation * f.local;
                // 絵は左向きにしてあるので、少し時計回りに傾けて頭を左上へ。尾をぱたぱた
                f.t.rotation = cam.rotation * Quaternion.Euler(0, Mathf.Sin(f.life * 22f + f.spin) * 18f, -28f + f.spin * 0.15f);
                if (f.local.x < -f.local.z * 1.4f - 1.5f || f.local.y > f.local.z * 0.9f + 1.5f || f.life > 4f) { Destroy(f.t.gameObject); swarm.RemoveAt(i); }
            }
        }

        void SpawnSwarmFish()
        {
            iwashiTex ??= CardboardArt.FishTextures(FishSpecies.Iwashi)[0];
            float z = Random.Range(1.6f, 4.2f);
            float w = z * 0.9f, h = z * 0.5f;
            // 右下の外から（右の辺と下の辺に沿ってばらまく）
            Vector3 start = Random.value < 0.6f ? new Vector3(w + 0.6f, Random.Range(-h - 0.5f, h * 0.6f), z) : new Vector3(Random.Range(-w * 0.2f, w + 0.6f), -h - 0.6f, z);
            float speed = Random.Range(7f, 11f) * (z / 3f);
            var vel = new Vector3(-1f, 0.55f + Random.Range(-0.08f, 0.08f), 0).normalized * speed;
            float len = Random.Range(0.55f, 0.85f) * (z / 3f);
            // マテリアルは 1 つを使い回す（1 秒に何十匹も出すので）
            swarmMat ??= CardboardArt.NewMaterial(iwashiTex, 0.4f);
            var go = new GameObject("SwarmIwashi");
            go.transform.SetParent(transform, false);
            go.transform.localScale = new Vector3(-len, len * iwashiTex.height / iwashiTex.width, 1f);   // x を負にして左向き
            go.AddComponent<MeshFilter>().sharedMesh = CardboardArt.Quad;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = swarmMat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            swarm.Add(new SwarmFish { t = go.transform, local = start, vel = vel, spin = Random.Range(-30f, 30f) });
        }

        /// <summary>網のロープ：撃った位置から網まで、少したるませて描く</summary>
        static void UpdateRope(LineRenderer rope, Vector3 from, Vector3 to, float age)
        {
            const int N = 10;
            float sag = Mathf.Min(1.2f, (to - from).magnitude * 0.06f);
            for (int i = 0; i < N; i++)
            {
                float u = i / (N - 1f);
                var p = Vector3.Lerp(from, to, u) + Vector3.down * sag * 4f * u * (1 - u);
                p += Vector3.right * Mathf.Sin(u * 8f - age * 25f) * 0.08f * u * (1 - u) * 4f;   // ロープのうねり
                rope.SetPosition(i, p);
            }
        }

        // ---------------------------------------------------------------- 作る
        FishView CreateFish(FishData f)
        {
            var sp = FishSpecies.Get(f.Species);
            var tex = CardboardArt.FishTextures(sp);
            float h = sp.Length * tex[0].height / tex[0].width;
            const float stickLen = 14f;
            float top = h * 0.35f + stickLen;   // 割りばしの上端（ここを支点にゆれる）

            var root = new GameObject($"Fish_{sp.Key}_{f.Id}").transform;
            root.SetParent(transform, false);
            root.position = f.Pos;
            var hanger = new GameObject("Hanger").transform;
            hanger.SetParent(root, false);
            hanger.localPosition = new Vector3(0, top, 0);
            var body = new GameObject("Body").transform;
            body.SetParent(hanger, false);
            body.localPosition = new Vector3(0, -top, 0);

            var card = new GameObject("Card").transform;
            card.SetParent(body, false);
            var size = new Vector2(sp.Length, h);
            var renderers = new List<Renderer> { CardboardArt.Card("Front", tex[0], size, card).GetComponent<Renderer>() };
            // 段ボールの厚み：少し後ろにずらした茶色い板を 2 枚
            for (int i = 1; i <= 2; i++)
            {
                var b = CardboardArt.Card("Thickness", tex[1], size, card);
                b.transform.localPosition = new Vector3(0.012f * i, -0.012f * i, 0.03f * i);
            }
            // 上から吊るしている割りばし
            if (stickTex == null)
            {
                stickTex = new Texture2D(2, 2);
                stickTex.SetPixels(new[] { CardboardArt.CardboardDark, CardboardArt.Cardboard, CardboardArt.CardboardDark, CardboardArt.Cardboard });
                stickTex.Apply();
            }
            // イワシの大群は割りばしなし（何百本も吊るすと画面が棒だらけになる）
            if (sp.Pattern != FishPattern.Iwashi && !sp.IsJunk)   // ゴミは上から落ちてくるので棒なし
            {
                var stick = CardboardArt.Card("Stick", stickTex, new Vector2(0.07f, stickLen), body, 0f);
                stick.transform.localPosition = new Vector3(0, h * 0.35f + stickLen * 0.5f, 0.05f);
            }
            Transform aura = null;
            if (sp.IsJunk)
            {
                // ゴミ：くすんだ紫がかった灰色のもや（取ると減点、の目印）
                junkAuraTex ??= CardboardArt.Circle(new Color(0.35f, 0.28f, 0.4f, 0.35f), new Color(0.45f, 0.35f, 0.5f, 0.6f), 0.08f);
                aura = CardboardArt.Card("JunkAura", junkAuraTex, Vector2.one, body, 0.2f).transform;
                aura.localPosition = new Vector3(0, 0, 0.12f);
            }
            else if (sp.Pattern == FishPattern.Maguro)
            {
                auraTex ??= CardboardArt.Circle(new Color(1f, 0.85f, 0.2f, 0.28f), new Color(1f, 0.95f, 0.5f, 0.95f), 0.1f);
                aura = CardboardArt.Card("MaguroAura", auraTex, Vector2.one, body, 0.4f).transform;
                aura.localPosition = new Vector3(0, 0, 0.12f);   // 魚の後ろ
            }

            // 影
            shadowTex ??= CardboardArt.Circle(new Color(0.05f, 0.1f, 0.2f, 0.5f), new Color(0.05f, 0.1f, 0.2f, 0.5f), 0f);
            var shadow = CardboardArt.Card("Shadow", shadowTex, Vector2.one, transform, 0.4f).transform;
            shadow.rotation = Quaternion.Euler(90, 0, 0);
            var sm = shadow.GetComponent<Renderer>().material;
            sm.color = new Color(1, 1, 1, 0.35f);

            return new FishView
            {
                root = root, hanger = hanger, card = card, shadow = shadow, cardRenderers = renderers.ToArray(),
                target = f.Pos, lastTarget = f.Pos, data = f, swing = sp.Pattern == FishPattern.Iwashi ? 0f : -f.Dir * 8f, aura = aura,
            };
        }

        NetView CreateNet(NetData n)
        {
            var go = CardboardArt.Card("Net", NetTex(n.Owner), Vector2.one, transform, 0.3f);
            go.transform.position = n.Pos;
            var rope = go.AddComponent<LineRenderer>();
            rope.positionCount = 10;
            rope.widthMultiplier = 0.035f;
            rope.numCapVertices = 2;
            int o = Mathf.Clamp(n.Owner, 0, 3);
            if (ropeMat[o] == null)
            {
                var t = new Texture2D(1, 1); t.SetPixel(0, 0, Color.white); t.Apply();
                ropeMat[o] = CardboardArt.NewMaterial(t, 0f);
                ropeMat[o].color = Color.Lerp(PlayerColors[o], new Color(0.9f, 0.8f, 0.6f), 0.5f);
            }
            rope.sharedMaterial = ropeMat[o];
            rope.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            // ロープの根元：画面の下（銃口のあたり）。自分以外はその人の照準側に少しずらす
            // ふたり対戦では 1P は左下、2P は右下から（どちらの網か見分けやすく）
            float lx = SecondLocalPlayerId >= 0 ? (n.Owner == SecondLocalPlayerId ? 0.9f : -0.9f)
                     : n.Owner == LocalPlayerId ? 0f : (o % 2 == 0 ? -1.2f : 1.2f);
            var launch = Cam.transform.position + Cam.transform.rotation * new Vector3(lx, -1.1f, 1.2f);
            return new NetView { t = go.transform, rope = rope, target = n.Pos, launch = launch };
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

    /// <summary>外れた網：しぼんで消える（ロープもいっしょに）</summary>
    public class NetVanish : MonoBehaviour
    {
        public LineRenderer rope;
        float t;
        Vector3 s0;
        void Start() => s0 = transform.localScale;
        void Update()
        {
            t += Time.deltaTime * 5f;
            transform.localScale = s0 * Mathf.Max(0, 1f - t);
            if (rope != null) rope.widthMultiplier = 0.035f * Mathf.Max(0, 1f - t);
            if (t >= 1f) Destroy(gameObject);
        }
    }

    /// <summary>捕まった魚：網に絡まってクルクル回りながら下へ落ち、フェードアウトする</summary>
    public class CaughtFishAnim : MonoBehaviour
    {
        const float Duration = 1.7f;
        float t;
        Vector3 vel;
        float spin;
        Renderer[] renderers;
        Transform net, body;

        public void Begin(Texture2D netTex, int dir)
        {
            // 吊るしていた割りばしが外れる（振り子の支点から切り離して、魚の位置で回す）
            foreach (var tr in GetComponentsInChildren<Transform>()) if (tr.name == "Stick") Destroy(tr.gameObject);
            body = transform.Find("Hanger/Body");
            if (body != null) { body.SetParent(transform, true); body.localPosition = Vector3.zero; body.localRotation = Quaternion.identity; }
            var hanger = transform.Find("Hanger");
            if (hanger != null) Destroy(hanger.gameObject);

            net = CardboardArt.Card("TangledNet", netTex, Vector2.one * 2.3f, transform, 0.3f).transform;
            net.localPosition = new Vector3(0, 0, -0.08f);
            vel = new Vector3(dir * 1.5f + Random.Range(-0.8f, 0.8f), 4.5f, 0);   // いったん跳ね上がってから落ちる
            spin = Random.Range(360f, 540f) * (Random.value < 0.5f ? -1 : 1);
            renderers = GetComponentsInChildren<Renderer>();
            foreach (var r in renderers) r.material = r.material;   // 個別にフェードさせるため複製
        }

        void Update()
        {
            t += Time.deltaTime;
            vel += Vector3.down * 10f * Time.deltaTime;
            transform.position += vel * Time.deltaTime;
            transform.Rotate(0, 0, spin * Time.deltaTime, Space.Self);
            // 最初にぎゅっと縮んで（網が締まる）、あとは小さくなりながら落ちる
            float squeeze = t < 0.15f ? 1f - Mathf.Sin(t / 0.15f * Mathf.PI) * 0.15f : 1f;
            transform.localScale = Vector3.one * Mathf.Lerp(1f, 0.55f, t / Duration) * squeeze;
            if (net != null) net.localRotation = Quaternion.Euler(0, 0, -t * 200f);
            float a = Mathf.Clamp01((Duration - t) / 0.6f);
            foreach (var r in renderers) { if (r == null) continue; var c = r.material.color; c.a = a; r.material.color = c; }
            if (t > Duration) Destroy(gameObject);
        }
    }
}
