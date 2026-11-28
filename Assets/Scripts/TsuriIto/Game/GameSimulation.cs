using UnityEngine;

namespace TsuriIto
{
    /// <summary>
    /// ホスト（またはひとりプレイ）だけが動かすゲームの計算：魚の出現・移動、網の飛行、当たり判定、得点、時間。
    /// 結果は WorldState に書き、表示（GameView）とゲストはそれを読む。
    /// </summary>
    public class GameSimulation
    {
        public readonly WorldState State = new WorldState();
        public Vector3 Origin = new Vector3(0, 0.3f, 0);   // 網の発射位置（カメラ）

        readonly System.Random rng = new System.Random();
        float time, spawnTimer;
        ushort nextFishId = 1, nextNetId = 1, nextEventSeq = 1;
        const float EventKeepSeconds = 1.2f;   // ゲストに確実に届くよう、この間スナップショットに入れ続ける

        public float Time => time;

        /// <summary>今のラウンドの段階（ゲーム中以外はふだんどおり）</summary>
        public RoundStage Stage
        {
            get
            {
                if (State.Phase != GamePhase.Playing) return RoundStage.Normal;
                float f = 1f - State.TimeLeft / Mathf.Max(1f, Balance.RoundSeconds);
                return f < Balance.CalmUntil ? RoundStage.Calm : f < Balance.StormFrom ? RoundStage.Normal : f < Balance.FinaleFrom ? RoundStage.Storm : RoundStage.Finale;
            }
        }
        RoundStage lastStage = RoundStage.Normal;

        public PlayerData AddPlayer(byte id, string name)
        {
            var p = State.GetPlayer(id);
            if (p == null) { p = new PlayerData { Id = id }; State.Players.Add(p); }
            p.Name = name;
            p.LastSeen = time;
            return p;
        }

        public void RemovePlayer(byte id) => State.Players.RemoveAll(p => p.Id == id);

        public void StartRound()
        {
            foreach (var p in State.Players) { p.Score = 0; p.Catches = 0; p.Combo = 0; p.LastCatchTime = -99f; }
            State.Nets.Clear();
            State.Phase = GamePhase.Countdown;
            State.Countdown = 3f;
            State.TimeLeft = Balance.RoundSeconds;
        }

        public void BackToLobby() { State.Phase = GamePhase.Lobby; }

        /// <summary>網を撃つ。クールダウン中なら false</summary>
        /// <param name="hand">0 = ふつう / 右手、1 = 二丁拳銃の左手（クールダウンは手ごと）</param>
        public bool Fire(byte playerId, Vector3 dir, int hand = 0)
        {
            var p = State.GetPlayer(playerId);
            if (p == null || time - (hand == 0 ? p.LastFireTime : p.LastFireTime2) < Balance.FireCooldown) return false;
            if (State.Phase == GamePhase.Countdown || State.Phase == GamePhase.Result) return false;
            if (hand == 0) p.LastFireTime = time; else p.LastFireTime2 = time;
            dir = dir.sqrMagnitude > 0 ? dir.normalized : Vector3.forward;
            State.Nets.Add(new NetData { Id = nextNetId++, Owner = playerId, Pos = Origin + dir * 1.2f, Vel = dir * Balance.NetSpeed });
            return true;
        }

        public void SetAim(byte playerId, Vector3 aim)
        {
            var p = State.GetPlayer(playerId);
            if (p != null) { p.Aim = aim; p.LastSeen = time; }
        }

        public void Tick(float dt)
        {
            time += dt;
            var s = State;
            s.Events.RemoveAll(e => time - e.Time > EventKeepSeconds);

            switch (s.Phase)
            {
                case GamePhase.Countdown:
                    s.Countdown -= dt;
                    if (s.Countdown <= 0) { s.Phase = GamePhase.Playing; s.Fish.Clear(); lastStage = RoundStage.Calm; AddEvent(GameEventType.RoundStart, 0, 0, 0, 0, Vector3.zero); }
                    break;
                case GamePhase.Playing:
                    s.TimeLeft -= dt;
                    if (s.TimeLeft <= 0) { s.TimeLeft = 0; s.Phase = GamePhase.Result; s.Nets.Clear(); AddEvent(GameEventType.RoundEnd, 0, 0, 0, 0, Vector3.zero); }
                    else OnStageChange();
                    break;
            }

            if (s.Phase != GamePhase.Countdown) SpawnFish(dt);
            MoveFish(dt);
            MoveNets(dt);
            foreach (var p in s.Players) if (time - p.LastCatchTime > Balance.ComboWindow) p.Combo = 0;
        }

        // ---------------------------------------------------------------- 魚
        /// <summary>段階が変わったとき：イワシの大群が来る / 去ってマグロが出る</summary>
        void OnStageChange()
        {
            var st = Stage;
            if (st == lastStage) return;
            lastStage = st;
            if (st == RoundStage.Storm)
            {
                AddEvent(GameEventType.SardineStorm, 0, FishSpecies.Iwashi.Id, 0, 0, Vector3.zero);
                // 最初の波：画面の端から端まで、いっせいに群れが押し寄せる
                for (int i = 0; i < 14; i++) SpawnSchool(FishSpecies.Iwashi, Mathf.Lerp(-0.9f, 0.9f, i / 13f));
                spawnTimer = 0;
            }
            else if (st == RoundStage.Finale)
            {
                // イワシは一斉に走り去る（新しくは出さない）
                foreach (var f in State.Fish) if (f.Species == FishSpecies.Iwashi.Id) f.Speed *= 3f;
                AddEvent(GameEventType.SardineLeave, 0, FishSpecies.Iwashi.Id, 0, 0, Vector3.zero);
                // マグロ登場（ここまでは出さない）
                var maguro = System.Array.Find(FishSpecies.All, x => x.Pattern == FishPattern.Maguro);
                if (!State.Fish.Exists(f => f.Species == maguro.Id)) SpawnSchool(maguro);
                spawnTimer = 0.8f;
            }
        }

        // ---------------------------------------------------------------- 魚
        void SpawnFish(float dt)
        {
            spawnTimer -= dt;
            if (spawnTimer > 0) return;
            var stage = Stage;
            bool playing = State.Phase == GamePhase.Playing;

            if (stage == RoundStage.Storm)
            {
                // イワシの大群：画面を覆うほど、上から下まで次々に群れが来る
                spawnTimer = Balance.StormSpawnInterval;
                if (State.Fish.Count >= Balance.StormMaxFish) return;
                SpawnSchool(FishSpecies.Iwashi);
                return;
            }

            int max = stage == RoundStage.Calm ? Balance.CalmMaxFish : Balance.MaxFish;
            // 大群のイワシが残っているあいだは数に入れない（去っていくのを待たずに、ふつうの魚を出す）
            int count = State.Fish.Count - State.Fish.FindAll(f => f.Species == FishSpecies.Iwashi.Id).Count;
            float interval = Balance.SpawnInterval * (stage == RoundStage.Calm ? Balance.CalmSpawnSlowdown : 1f);
            if (count >= max) return;
            spawnTimer = interval * (0.6f + (float)rng.NextDouble() * 0.8f);

            // マグロは最後の段階（と、ゲーム外の練習）だけ
            bool allowMaguro = !playing || stage == RoundStage.Finale;
            var sp = FishSpecies.PickRandom(rng, allowMaguro);
            if (sp.Pattern == FishPattern.Maguro && State.Fish.Exists(f => f.Species == sp.Id)) sp = FishSpecies.All[0];   // マグロは同時に 1 匹まで
            SpawnSchool(sp);
        }

        /// <param name="across">null = 画面の外から入ってくる。-1〜1 = 画面の横のその位置から（イワシの最初の波）</param>
        void SpawnSchool(FishSpecies sp, float? across = null)
        {
            bool iwashi = sp.Pattern == FishPattern.Iwashi;
            int count = iwashi ? 5 + rng.Next(sp.SchoolSize - 4) : 1 + rng.Next(sp.SchoolSize);
            sbyte dir = (sbyte)(rng.Next(2) == 0 ? 1 : -1);
            // イワシは手前寄り（画面を覆う）
            float z = iwashi ? Mathf.Lerp(Balance.SwimZMin, Balance.SwimZMin + 7f, (float)rng.NextDouble())
                             : Mathf.Lerp(Balance.SwimZMin, Balance.SwimZMax, (float)rng.NextDouble());
            float baseY = Mathf.Lerp(sp.DepthRange.x, sp.DepthRange.y, (float)rng.NextDouble());
            float speed = sp.Speed * (0.85f + (float)rng.NextDouble() * 0.3f);
            for (int i = 0; i < count; i++)
            {
                float startX = across.HasValue
                    ? across.Value * OceanStage.HalfWidthAt(z) - dir * i * sp.Length * 0.7f
                    : -dir * (OceanStage.HalfWidthAt(z) + sp.Length + i * sp.Length * (iwashi ? 0.7f : 1.3f));
                float y = iwashi ? baseY + ((float)rng.NextDouble() - 0.5f) * 1.6f : baseY + (i % 2 == 0 ? 0 : 0.8f);
                var f = new FishData
                {
                    Id = nextFishId++, Species = sp.Id, Hp = (byte)sp.Hp, Dir = dir, Speed = speed,
                    BaseY = y, Phase = (float)rng.NextDouble() * 6f,
                    Pos = new Vector3(startX, y, z + i * (iwashi ? 0.15f : 0.3f)),
                };
                State.Fish.Add(f);
            }
            if (sp.Pattern == FishPattern.Maguro) AddEvent(GameEventType.MaguroAppear, 0, sp.Id, 0, 0, Vector3.zero);
        }

        void MoveFish(float dt)
        {
            for (int i = State.Fish.Count - 1; i >= 0; i--)
            {
                var f = State.Fish[i];
                var sp = FishSpecies.Get(f.Species);
                var p = f.Pos;
                p.x += f.Dir * f.Speed * dt;
                p.y = f.BaseY + Mathf.Sin(time * 1.3f + f.Phase) * sp.Wiggle;
                f.Pos = p;
                float limit = OceanStage.HalfWidthAt(p.z) + sp.Length * 1.5f + 2f;
                if (p.x * f.Dir > limit) State.Fish.RemoveAt(i);
            }
        }

        // ---------------------------------------------------------------- 網
        void MoveNets(float dt)
        {
            for (int i = State.Nets.Count - 1; i >= 0; i--)
            {
                var n = State.Nets[i];
                Vector3 prev = n.Pos;
                n.Vel += Vector3.down * 2.5f * dt;   // 少しだけ落ちる
                n.Pos += n.Vel * dt;
                n.Age += dt;
                n.Travelled += (n.Pos - prev).magnitude;

                var hit = FindHit(prev, n.Pos);
                if (hit != null) { OnHit(n, hit); State.Nets.RemoveAt(i); continue; }
                if (n.Travelled > Balance.NetMaxDistance || n.Pos.y < -6f) State.Nets.RemoveAt(i);
            }
        }

        /// <summary>網が prev → cur に動く間に、どれかの魚の板を通り抜けたか（いちばん手前の魚）</summary>
        FishData FindHit(Vector3 prev, Vector3 cur)
        {
            FishData best = null;
            float bestZ = float.MaxValue;
            foreach (var f in State.Fish)
            {
                float z = f.Pos.z;
                if (z < Mathf.Min(prev.z, cur.z) - 0.2f || z > Mathf.Max(prev.z, cur.z) + 0.2f) continue;
                float t = Mathf.Abs(cur.z - prev.z) < 1e-4f ? 1f : Mathf.Clamp01((z - prev.z) / (cur.z - prev.z));
                Vector3 at = Vector3.Lerp(prev, cur, t);
                var sp = FishSpecies.Get(f.Species);
                float rx = sp.Length * 0.5f + Balance.NetRadius, ry = sp.Length * sp.Aspect * 0.5f + Balance.NetRadius * 0.8f;
                float dx = (at.x - f.Pos.x) / rx, dy = (at.y - f.Pos.y) / ry;
                if (dx * dx + dy * dy < 1f && z < bestZ) { best = f; bestZ = z; }
            }
            return best;
        }

        void OnHit(NetData net, FishData f)
        {
            var sp = FishSpecies.Get(f.Species);
            var p = State.GetPlayer(net.Owner);
            bool scoring = State.Phase == GamePhase.Playing;
            if (f.Hp > 1)
            {
                f.Hp--;
                f.Speed *= 1.15f;   // 当てられると逃げ足が速くなる
                int pts = scoring ? Balance.HitBonus : 0;
                if (p != null) p.Score += pts;
                AddEvent(GameEventType.Hit, net.Owner, f.Species, f.Id, pts, f.Pos);
                return;
            }
            State.Fish.Remove(f);
            int points = 0;
            if (p != null)
            {
                if (time - p.LastCatchTime <= Balance.ComboWindow) p.Combo = (byte)Mathf.Min(p.Combo + 1, Balance.ComboMultiplier.Length - 1);
                else p.Combo = 0;
                p.LastCatchTime = time;
                points = scoring ? Mathf.RoundToInt(sp.Points * Balance.ComboMultiplier[p.Combo]) : 0;
                p.Score += points;
                if (scoring) p.Catches++;
            }
            AddEvent(GameEventType.Catch, net.Owner, f.Species, f.Id, points, f.Pos);
        }

        void AddEvent(GameEventType type, byte player, byte species, ushort fishId, int points, Vector3 pos)
        {
            State.Events.Add(new GameEvent { Seq = nextEventSeq++, Type = type, Player = player, Species = species, FishId = fishId, Points = points, Pos = pos, Time = time });
        }
    }
}
