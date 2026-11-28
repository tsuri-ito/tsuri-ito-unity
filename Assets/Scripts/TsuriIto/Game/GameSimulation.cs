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
            foreach (var p in State.Players) { p.Score = 0; p.Catches = 0; p.Combo = 0; p.Misses = 0; p.LastCatchTime = -99f; }
            State.Nets.Clear();
            junkTimer = 1.5f;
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
                    if (s.Countdown <= 0) { s.Phase = GamePhase.Playing; s.Fish.Clear(); lastStage = RoundStage.Calm; State.Stage = RoundStage.Calm; secondMaguroAt = -1f; AddEvent(GameEventType.RoundStart, 0, 0, 0, 0, Vector3.zero); }
                    break;
                case GamePhase.Playing:
                    s.TimeLeft -= dt;
                    if (s.TimeLeft <= 0) { s.TimeLeft = 0; s.Phase = GamePhase.Result; s.Stage = RoundStage.Normal; s.Nets.Clear(); AddEvent(GameEventType.RoundEnd, 0, 0, 0, 0, Vector3.zero); }
                    else OnStageChange();
                    break;
            }

            if (s.Phase != GamePhase.Countdown) SpawnFish(dt);
            MoveFish(dt);
            MoveNets(dt);
            foreach (var p in s.Players) if (time - p.LastCatchTime > Balance.ComboWindow) p.Combo = 0;
        }

        // ---------------------------------------------------------------- 魚
        /// <summary>段階が変わったとき：カットインの合図、イワシの大群、マグロ登場</summary>
        void OnStageChange()
        {
            var st = Stage;
            State.Stage = st;
            if (st == lastStage) return;
            lastStage = st;
            AddEvent(GameEventType.StageChange, 0, (byte)st, 0, 0, Vector3.zero);
            if (st == RoundStage.Storm)
            {
                AddEvent(GameEventType.SardineStorm, 0, FishSpecies.Iwashi.Id, 0, 0, Vector3.zero);
                // 最初の波：画面の右下から左上へ、すでに何本もの列が流れている状態にする
                for (int i = 0; i < 9; i++) SpawnSardineStream(i / 8f);
                spawnTimer = 0;
            }
            else if (st == RoundStage.Finale)
            {
                // イワシは一斉に走り去る（新しくは出さない）
                foreach (var f in State.Fish) if (f.Species == FishSpecies.Iwashi.Id) { f.Speed *= 2.5f; f.Rise *= 2.5f; }
                AddEvent(GameEventType.SardineLeave, 0, FishSpecies.Iwashi.Id, 0, 0, Vector3.zero);
                // マグロ登場（ここまでは出さない）。1 匹目はすぐ、2 匹目は少しあとに逆側から
                SpawnSchool(Maguro);
                secondMaguroAt = time + Balance.SecondMaguroDelay;
                spawnTimer = 1.2f;
            }
        }

        static FishSpecies Maguro => System.Array.Find(FishSpecies.All, x => x.Pattern == FishPattern.Maguro);
        float secondMaguroAt = -1f;
        int MaguroCount => State.Fish.FindAll(f => f.Species == Maguro.Id).Count;

        void SpawnFish(float dt)
        {
            var stage = Stage;
            bool playing = State.Phase == GamePhase.Playing;
            // 2 匹目のマグロ
            if (stage == RoundStage.Finale && secondMaguroAt > 0 && time >= secondMaguroAt)
            {
                secondMaguroAt = -1f;
                if (MaguroCount < Balance.MaxMaguro) SpawnSchool(Maguro);
            }

            if (playing) SpawnJunk(dt, stage);

            spawnTimer -= dt;
            if (spawnTimer > 0) return;

            if (stage == RoundStage.Storm)
            {
                // イワシの大群：右下から左上へ、長い列が次々に流れてくる
                spawnTimer = Balance.StormSpawnInterval * (0.7f + (float)rng.NextDouble() * 0.6f);
                if (State.Fish.Count >= Balance.StormMaxFish) return;
                SpawnSardineStream(null);
                return;
            }

            int max = stage == RoundStage.Calm ? Balance.CalmMaxFish : Balance.MaxFish;
            // 去っていくイワシは数に入れない
            int count = State.Fish.FindAll(f => f.Species != FishSpecies.Iwashi.Id && !FishSpecies.Get(f.Species).IsJunk).Count;
            float interval = Balance.SpawnInterval * (stage == RoundStage.Calm ? Balance.CalmSpawnSlowdown : 1f);
            if (count >= max) return;
            spawnTimer = interval * (0.6f + (float)rng.NextDouble() * 0.8f);

            // マグロは最後の段階（と、ゲーム外の練習）だけ。最後の段階は同時に 2 匹まで
            bool allowMaguro = playing ? stage == RoundStage.Finale : State.Phase == GamePhase.Lobby;   // 結果発表中は出さない
            var sp = FishSpecies.PickRandom(rng, allowMaguro);
            int maxMaguro = playing ? Balance.MaxMaguro : 1;
            if (sp.Pattern == FishPattern.Maguro && MaguroCount >= maxMaguro) sp = FishSpecies.All[0];
            SpawnSchool(sp);
        }

        float junkTimer = 1.5f;

        /// <summary>ゴミ（長靴・空き缶・ビン）を上から落とす。数と間隔は段階しだい（Balance.JunkRate）</summary>
        void SpawnJunk(float dt, RoundStage stage)
        {
            junkTimer -= dt;
            if (junkTimer > 0) return;
            var (max, interval) = Balance.JunkRate(stage);
            junkTimer = interval * (0.7f + (float)rng.NextDouble() * 0.6f);
            if (State.Fish.FindAll(f => FishSpecies.Get(f.Species).IsJunk).Count >= max) return;
            var sp = FishSpecies.Junk[rng.Next(FishSpecies.Junk.Length)];
            float z = Mathf.Lerp(Balance.SwimZMin, Balance.SwimZMin + 6f, (float)rng.NextDouble());
            float hw = OceanStage.HalfWidthAt(z);
            float x = Mathf.Lerp(-hw * 0.85f, hw * 0.85f, (float)rng.NextDouble());
            float y = Origin.y + hw * 0.56f + sp.Length;
            State.Fish.Add(new FishData
            {
                Id = nextFishId++, Species = sp.Id, Hp = 1, Dir = (sbyte)(rng.Next(2) == 0 ? 1 : -1), Speed = sp.Speed * (float)rng.NextDouble(),
                Rise = -Balance.JunkFallSpeed * (0.8f + (float)rng.NextDouble() * 0.4f), BaseY = y, Phase = (float)rng.NextDouble() * 6f, Pos = new Vector3(x, y, z),
            });
        }

        void SpawnSchool(FishSpecies sp)
        {
            int count = 1 + rng.Next(sp.SchoolSize);
            sbyte dir = (sbyte)(rng.Next(2) == 0 ? 1 : -1);
            // 2 匹目のマグロは 1 匹目と逆向きから
            if (sp.Pattern == FishPattern.Maguro)
            {
                var other = State.Fish.Find(f => f.Species == sp.Id);
                if (other != null) dir = (sbyte)-other.Dir;
            }
            float z = Mathf.Lerp(Balance.SwimZMin, Balance.SwimZMax, (float)rng.NextDouble());
            float baseY = Mathf.Lerp(sp.DepthRange.x, sp.DepthRange.y, (float)rng.NextDouble());
            float speed = sp.Speed * (0.85f + (float)rng.NextDouble() * 0.3f);
            for (int i = 0; i < count; i++)
            {
                float startX = -dir * (OceanStage.HalfWidthAt(z) + sp.Length + i * sp.Length * 1.3f);
                float y = baseY + (i % 2 == 0 ? 0 : 0.8f);
                State.Fish.Add(new FishData
                {
                    Id = nextFishId++, Species = sp.Id, Hp = (byte)sp.Hp, Dir = dir, Speed = speed,
                    BaseY = y, Phase = (float)rng.NextDouble() * 6f, Pos = new Vector3(startX, y, z + i * 0.3f),
                });
            }
            if (sp.Pattern == FishPattern.Maguro) AddEvent(GameEventType.MaguroAppear, 0, sp.Id, 0, 0, Vector3.zero);
        }

        /// <summary>
        /// イワシの長い列を 1 本出す。画面の右下から左上へ、手前寄りをずらずら泳ぐ。
        /// progress = null なら画面の外から入ってくる。0〜1 なら、その分だけ進んだ位置に最初から置く（大群が始まった瞬間用）
        /// </summary>
        void SpawnSardineStream(float? progress)
        {
            var sp = FishSpecies.Iwashi;
            float z = Mathf.Lerp(Balance.StormZMin, Balance.StormZMax, (float)rng.NextDouble());
            float hw = OceanStage.HalfWidthAt(z), hh = hw * 0.56f;
            float speed = sp.Speed * (0.85f + (float)rng.NextDouble() * 0.3f);
            float rise = speed * Balance.StormRise;
            // 右下の角を出発点に、列ごとに少しずつ上下にずらす（画面全体を流れるように）
            float offset = Mathf.Lerp(-1.1f, 1.1f, (float)rng.NextDouble()) * hh * 1.6f;
            var start = new Vector3(hw + 2f, Origin.y - hh - 2f + offset, z);
            var travel = new Vector3(-speed, rise, 0).normalized;
            if (progress.HasValue) start += travel * (2f * hw + 4f) * progress.Value * 1.2f;
            int n = Balance.StreamLengthMin + rng.Next(Balance.StreamLengthMax - Balance.StreamLengthMin + 1);
            for (int i = 0; i < n; i++)
            {
                // 列の後ろほど右下に。少しばらつかせて、群れらしく
                var p = start - travel * (i * sp.Length * 0.75f) + new Vector3(0, ((float)rng.NextDouble() - 0.5f) * 0.9f, ((float)rng.NextDouble() - 0.5f) * 0.8f);
                State.Fish.Add(new FishData
                {
                    Id = nextFishId++, Species = sp.Id, Hp = (byte)sp.Hp, Dir = -1, Speed = speed * (0.95f + (float)rng.NextDouble() * 0.1f),
                    Rise = rise, BaseY = p.y, Phase = (float)rng.NextDouble() * 6f, Pos = p,
                });
            }
        }

        void MoveFish(float dt)
        {
            for (int i = State.Fish.Count - 1; i >= 0; i--)
            {
                var f = State.Fish[i];
                var sp = FishSpecies.Get(f.Species);
                var p = f.Pos;
                p.x += f.Dir * f.Speed * dt;
                f.BaseY += f.Rise * dt;
                p.y = f.BaseY + Mathf.Sin(time * 1.3f + f.Phase) * sp.Wiggle;
                f.Pos = p;
                float hw = OceanStage.HalfWidthAt(p.z);
                float limit = hw + sp.Length * 1.5f + 2f;
                // 出発点（画面の外）にいるあいだは消さない。進む向きの先で画面の外に出たら消す
                if (p.x * f.Dir > limit || p.y > Origin.y + hw * 0.56f + 4f || p.y < -7f) State.Fish.RemoveAt(i);   // 下は、落ちたゴミ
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
                if (n.Travelled > Balance.NetMaxDistance || n.Pos.y < -6f) { OnMiss(n); State.Nets.RemoveAt(i); }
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

        /// <summary>どの魚にも当たらなかった：外した回数が増えるほど大きくひく（0 点より下にはしない）</summary>
        void OnMiss(NetData net)
        {
            // 外しても減点しない（連打はゴミを取ってしまうことで不利になる）
            if (State.Phase != GamePhase.Playing) return;
            var p = State.GetPlayer(net.Owner);
            if (p == null) return;
            p.Misses++;
            return;
#pragma warning disable CS0162
            int pts = Mathf.Min(Balance.MissPenalty(p.Misses), p.Score);   // 実際にひいた点（0 点より下にはしない）
            p.Score -= pts;
            p.Combo = 0;
            // FishId に何回目か、Points に実際にひいた点（内訳の合計がスコアと合うように）
            AddEvent(GameEventType.Miss, net.Owner, 0, (ushort)Mathf.Min(p.Misses, 65535), -pts, net.Pos);
#pragma warning restore CS0162
        }

        void OnHit(NetData net, FishData f)
        {
            var sp = FishSpecies.Get(f.Species);
            var p = State.GetPlayer(net.Owner);
            bool scoring = State.Phase == GamePhase.Playing;
            if (sp.IsJunk)
            {
                // ゴミを取ってしまった：一律マイナス、コンボも切れる
                State.Fish.Remove(f);
                int pts = scoring ? sp.Points : 0;
                if (p != null) { p.Score += pts; p.Combo = 0; }
                AddEvent(GameEventType.Junk, net.Owner, f.Species, f.Id, pts, f.Pos);
                return;
            }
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
