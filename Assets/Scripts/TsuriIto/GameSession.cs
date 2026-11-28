using System.Linq;
using TsuriIto.Net;
using TsuriIto.Server;
using UnityEngine;

namespace TsuriIto
{
    public enum SessionMode { Title, Solo, Host, Client }

    /// <summary>
    /// ゲーム全体の進行役。モード（ひとり／ホスト／ゲスト）に応じて、
    /// GameSimulation を自分で動かすか、ホストからのスナップショットを表示するかを切り替える。
    /// </summary>
    public class GameSession : MonoBehaviour
    {
        public SessionMode Mode { get; private set; } = SessionMode.Title;
        public OceanStage Stage { get; private set; }
        public GameView View { get; private set; }
        public AimInput Aim { get; private set; }
        /// <summary>二丁拳銃の左手の銃</summary>
        public AimInput Aim2 { get; private set; }
        /// <summary>二丁拳銃で遊んでいるか（ひとりで遊ぶときだけ）</summary>
        public bool Dual { get; private set; }
        /// <summary>通信なしのふたり対戦（1 台の Mac・1 つのドングルに銃 2 丁。1P = Aim、2P = Aim2）</summary>
        public bool Versus { get; private set; }
        /// <summary>デベロッパーツールで調整する銃（右手 / 左手）</summary>
        public AimInput DevAim => DevTargetsSecond ? Aim2 : Aim;
        public bool DevTargetsSecond;
        public GameSimulation Sim { get; private set; }
        public LanHost Host { get; private set; }
        public LanClient Client { get; private set; }
        public GameHud Hud { get; private set; }
        public GameAudio Audio { get; private set; }
        /// <summary>展示の API へのつなぎ（station.json が無ければ Configured = false）</summary>
        public StationClient Station { get; private set; }
        /// <summary>ステーションの回で遊んでいるときの roundId（結果をこの回として送る）。それ以外は null</summary>
        public string StationRoundId;
        /// <summary>リザルトで捕まえた魚を山積みにする</summary>
        public ResultPile Pile { get; private set; }

        public string PlayerName = "";
        /// <summary>ふたり対戦の 2P の名前</summary>
        public string PlayerName2 = "";

        /// <summary>今表示している状態（ホスト・ひとり = 自分の計算結果、ゲスト = 受け取ったもの）</summary>
        public WorldState State => Mode == SessionMode.Client ? Client?.State : Sim?.State;
        public int LocalPlayerId => Mode == SessionMode.Client ? (Client?.PlayerId ?? -1) : 0;

        WorldState showing;   // 前のフレームで表示した状態（切り替わったら表示を作り直す）

        void Show(WorldState s, bool interpolate)
        {
            if (s != showing) { View.Clear(); showing = s; }
            View.Apply(s, interpolate);
        }

        // タイトル画面の背景で魚を泳がせるための計算（誰も撃たない）
        readonly WorldState titleState = new WorldState();   // タイトル・待ち中に見せる空の海

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        {
            if (FindAnyObjectByType<GameSession>() != null) return;
            // サンプルシーンのカメラ・ライトはこちらで用意するので消す
            foreach (var c in FindObjectsByType<Camera>(FindObjectsSortMode.None)) Destroy(c.gameObject);
            new GameObject("TsuriIto").AddComponent<GameSession>();
        }

        void Awake()
        {
            Application.targetFrameRate = 120;
            PlayerName = PlayerPrefs.GetString("playerName", System.Environment.UserName);
            PlayerName2 = PlayerPrefs.GetString("playerName2", "プレイヤー2");

            Stage = new GameObject("Ocean").AddComponent<OceanStage>();
            Stage.transform.SetParent(transform, false);
            Stage.Build();

            View = new GameObject("View").AddComponent<GameView>();
            View.transform.SetParent(transform, false);
            View.Cam = Stage.Cam;
            View.EventReceived += OnGameEvent;
            View.NetSpawned += OnNetSpawned;

            Audio = gameObject.AddComponent<GameAudio>();
            Pile = new GameObject("ResultPile").AddComponent<ResultPile>();
            Pile.transform.SetParent(transform, false);
            Pile.Cam = Stage.Cam; Pile.Audio = Audio; Pile.CamFx = Stage.CamFx;
            var fx = new GameObject("Fx").AddComponent<Fx>();
            fx.transform.SetParent(transform, false);
            fx.Cam = Stage.Cam;

            Aim = gameObject.AddComponent<AimInput>();
            Aim.Cam = Stage.Cam;
            Aim.GunBound += name => Hud?.Toast($"マグロ銃 {name} を{(Dual ? "右手で" : Versus ? "1P で" : "")}使います");
            Aim2 = gameObject.AddComponent<AimInput>();
            Aim2.MakeSecondGun(Aim);
            Aim2.Cam = Stage.Cam;
            Aim2.GunBound += name => Hud?.Toast($"マグロ銃 {name} を{(Versus ? "2P" : "左手")}で使います");
            Hud = gameObject.AddComponent<GameHud>();
            Hud.Session = this;
            gameObject.AddComponent<DevTools>().Session = this;
            // 展示の API（station.json があるときだけ。無ければクライアントだけで動く）
            Station = gameObject.AddComponent<StationClient>();
            if (Station.Configured) ScoreServer.Current = new StationScoreServer(Station);
            gameObject.AddComponent<AttractionFlow>().Session = this;
            // 起動引数 -resendoutbox：送信待ちの結果を一括送信する
            if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-resendoutbox") >= 0)
                ScoreOutbox.ResendAll(ScoreServer.Current, (ok, ng) => Debug.Log($"[ScoreServer] -resendoutbox: 送れた {ok} 件、残り {ng} 件"));

        }

        // ---------------------------------------------------------------- モード切り替え
        public void StartSolo() => StartSolo(false);

        /// <summary>ひとりで遊ぶ。dual = 二丁拳銃（右手と左手の 2 丁で撃つ。得点はひとりぶん）</summary>
        public void StartSolo(bool dual)
        {
            Cleanup();
            Mode = SessionMode.Solo;
            Dual = dual;
            Sim = NewSim();
            Sim.AddPlayer(0, PlayerName);
            Sim.StartRound();
            OnLocalRoundStarted();
        }

        /// <summary>通信なしのふたり対戦。1P = 1 丁目の銃（またはマウス左クリック）、2P = 2 丁目の銃（または右クリック）</summary>
        public void StartVersus()
        {
            Cleanup();
            Mode = SessionMode.Solo;
            Versus = true;
            Sim = NewSim();
            Sim.AddPlayer(0, string.IsNullOrWhiteSpace(PlayerName) ? "プレイヤー1" : PlayerName);
            Sim.AddPlayer(1, string.IsNullOrWhiteSpace(PlayerName2) ? "プレイヤー2" : PlayerName2);
            Sim.StartRound();
            OnLocalRoundStarted();
        }

        public void CreateRoom()
        {
            Cleanup();
            try
            {
                Sim = NewSim();
                Sim.AddPlayer(0, PlayerName);
                Host = new LanHost(Sim, $"{PlayerName}の海");
                Mode = SessionMode.Host;
            }
            catch (System.Exception e)
            {
                Hud.Toast("ルームを作れません: " + e.Message);
                Cleanup();
            }
        }

        public void SearchRooms()
        {
            Cleanup();
            Client = new LanClient();
            Mode = SessionMode.Client;
        }

        public void JoinRoom(RoomInfo room, string code) => Client?.Join(room, PlayerName, code);

        /// <summary>ホストがラウンドを始める（ロビー・リザルトから）</summary>
        public void HostStartRound()
        {
            if (Sim == null || Mode == SessionMode.Client) return;
            // 前のラウンドの演出・ポップアップを消してから始める
            View.ClearEffects(); Hud.ResetForNewMode(); Fx.I?.ClearAll(); Stage.CamFx.ResetFx();
            Sim.StartRound();
            if (Mode == SessionMode.Solo) OnLocalRoundStarted();
        }

        // ---------------------------------------------------------------- 外部サーバー（名前を受け取る・結果を送る）
        // ひとり・二丁拳銃・ふたり対戦（この Mac だけで遊ぶとき）だけ。LAN 対戦では使わない。
        // やりとりは ScoreServer.Current（いまはオフライン。docs/server-integration.md）
        int serverRequestSeq;
        readonly string[] serverIds = new string[2];
        string roundId;
        System.DateTime roundStartedUtc;
        readonly int[][] speciesTally = { new int[FishSpecies.All.Length], new int[FishSpecies.All.Length] };
        bool resultSent;

        /// <summary>アトラクションの流れで、先にサーバーから受け取った参加者（1P, 2P の順）。あればラウンドの始めに聞き直さない</summary>
        ServerPlayer[] presetParticipants;
        public void SetParticipants(ServerPlayer[] players) => presetParticipants = players;
        public void ClearParticipants() => presetParticipants = null;

        /// <summary>ラウンドを始めたとき：遊ぶ人の名前をサーバーに聞く</summary>
        void OnLocalRoundStarted()
        {
            roundId = !string.IsNullOrEmpty(StationRoundId) ? StationRoundId : System.Guid.NewGuid().ToString("N").Substring(0, 12);
            roundStartedUtc = System.DateTime.UtcNow;
            foreach (var t in speciesTally) System.Array.Clear(t, 0, t.Length);
            serverIds[0] = serverIds[1] = "";
            resultSent = false;
            SubmitState = SubmitStatus.None;

            int count = Versus ? 2 : 1;
            if (presetParticipants != null)
            {
                for (int i = 0; i < count && i < presetParticipants.Length; i++)
                {
                    var p = presetParticipants[i];
                    if (p == null || string.IsNullOrWhiteSpace(p.name)) continue;
                    Sim.AddPlayer((byte)i, p.name.Trim());
                    serverIds[i] = p.id ?? "";
                }
                return;
            }
            int seq = ++serverRequestSeq;
            var sim = Sim;
            ScoreServer.Current.RequestPlayers(count, players =>
            {
                if (seq != serverRequestSeq || Sim != sim || players == null) return;   // 古い返事・使わない
                var names = new System.Collections.Generic.List<string>();
                for (int i = 0; i < count && i < players.Length; i++)
                {
                    var p = players[i];
                    if (p == null || string.IsNullOrWhiteSpace(p.name)) continue;   // 足りない人はゲームの名前のまま
                    Sim.AddPlayer((byte)i, p.name.Trim());
                    serverIds[i] = p.id ?? "";
                    names.Add(Versus ? $"{i + 1}P {p.name.Trim()}" : p.name.Trim());
                }
                if (names.Count > 0) Hud.Toast("サーバーから名前を受け取りました: " + string.Join(" / ", names));
            });
        }

        /// <summary>最終スコア。二丁拳銃は半分（リザルトの表示・ありがとうの画面・サーバーへ送る値）</summary>
        public int FinalScore(PlayerData p) => Dual ? p.Score / 2 : p.Score;

        /// <summary>ラウンドが終わったとき：それぞれのスコアを名前と一緒にサーバーへ送る</summary>
        void SubmitLocalRoundResult()
        {
            if (resultSent || Sim == null || roundId == null) return;
            resultSent = true;
            var players = Sim.State.Players.OrderBy(p => p.Id).ToList();
            var result = new RoundResult
            {
                roundId = roundId,
                mode = Versus ? "versus" : Dual ? "dual" : "solo",
                startedAt = roundStartedUtc.ToString("o"),
                endedAt = System.DateTime.UtcNow.ToString("o"),
                roundSeconds = Balance.RoundSeconds,
                // 端末の呼び名。Mac の名前には持ち主の名前が入ることがあるので使わない（PlayerPrefs "deviceLabel" で決める。既定は空）
                device = PlayerPrefs.GetString("deviceLabel", ""),
                players = players.Select(p => new PlayerResult
                {
                    slot = p.Id + 1,
                    id = p.Id < serverIds.Length ? serverIds[p.Id] ?? "" : "",
                    name = p.Name,
                    score = FinalScore(p),   // 二丁拳銃は半分
                    catches = p.Catches,
                    rank = 1 + players.Count(q => FinalScore(q) > FinalScore(p)),
                    fish = FishSpecies.All.Select(sp => new SpeciesCount { species = sp.Key, count = p.Id < speciesTally.Length ? speciesTally[p.Id][sp.Id] : 0 })
                                          .Where(c => c.count > 0).ToArray(),
                }).ToArray(),
            };
            LastResult = result;
            LocalScores.Add(result);   // サーバーがあってもなくても、この端末にも記録する（ランキング用）
            var server = ScoreServer.Current;
            SubmitState = SubmitStatus.Sending;
            server.SubmitResult(result, (ok, error) =>
            {
                if (ok) { SubmitState = SubmitStatus.Sent; return; }
                // 送れなかったら端末に残す（オフラインの実装は自分で保存している）。
                // 「final:」はサーバーが拒否したもの（中止された回など）。送り直しても通らないので残さない
                bool final = error != null && error.StartsWith("final:");
                if (!(server is OfflineScoreServer) && !final) ScoreOutbox.Save(result);
                SubmitState = final ? SubmitStatus.Rejected : SubmitStatus.Saved;
                Debug.LogWarning("[ScoreServer] 送れませんでした: " + error);
            });
        }

        public enum SubmitStatus { None, Sending, Sent, Saved, Rejected }
        /// <summary>このラウンドの結果を送れたか（Saved = 送れず、端末の送信待ちに保存した）</summary>
        public SubmitStatus SubmitState { get; private set; }

        /// <summary>最後に送った（送ろうとした）結果。確認・テスト用</summary>
        public RoundResult LastResult { get; private set; }

        public void BackToTitle()
        {
            Cleanup();
            StationRoundId = null;   // ステーションの回はここで終わり（ゲームを始めるときの Cleanup では消さない）
            Mode = SessionMode.Title;
        }

        GameSimulation NewSim() => new GameSimulation { Origin = Stage.Cam.transform.position };

        /// <summary>
        /// モードを切り替えるときの後片付け。前のゲームの計算・表示・演出をすべて止めて消す
        /// （タイトル ⇄ ゲーム、もう一度遊ぶ、など。ここを通らずにモードを変えない）
        /// </summary>
        void Cleanup()
        {
            serverRequestSeq++;   // 前のゲームへのサーバーの返事は捨てる
            View?.Clear();
            Hud?.ResetForNewMode();
            Pile?.Clear();
            Fx.I?.ClearAll();
            Stage?.CamFx?.ResetFx();
            lastCountdown = lastTick = -1;
            Host?.Dispose(); Host = null;
            Client?.Dispose(); Client = null;
            Sim = null;
            Dual = false;
            Versus = false;
            showing = null;
            PlayerPrefs.SetString("playerName", PlayerName);
            PlayerPrefs.SetString("playerName2", PlayerName2);
        }

        void OnDestroy() => Cleanup();
        void OnApplicationQuit() => Cleanup();

        // ---------------------------------------------------------------- 毎フレーム
        void Update()
        {
            float dt = Time.deltaTime;
            View.LocalAim = Aim.AimDirection;
            View.LocalAim2 = Dual && Mode == SessionMode.Solo ? Aim2.AimDirection : (Vector3?)null;
            View.SecondLocalPlayerId = Versus ? 1 : -1;
            View.SecondLocalAim = Aim2.AimDirection;

            switch (Mode)
            {
                case SessionMode.Title:
                    // タイトルでは何も動かさない（海の背景だけ。魚・網は出さない）
                    View.LocalPlayerId = -1;
                    Show(titleState, false);
                    break;

                case SessionMode.Solo:
                case SessionMode.Host:
                    if (Aim.FireDown && !Hud.MenuOpen && !DevTools.IsOpen && Sim.Fire(0, Aim.AimDirection)) OnLocalFire();
                    if (Dual && Aim2.FireDown && !Hud.MenuOpen && !DevTools.IsOpen && Sim.Fire(0, Aim2.AimDirection, 1)) OnLocalFire2();
                    if (Versus && Aim2.FireDown && !Hud.MenuOpen && !DevTools.IsOpen && Sim.Fire(1, Aim2.AimDirection)) OnPlayer2Fire();
                    Sim.SetAim(0, Aim.AimDirection);
                    if (Versus) Sim.SetAim(1, Aim2.AimDirection);
                    Sim.Tick(dt);
                    Host?.Update(dt);
                    View.LocalPlayerId = 0;
                    Show(Sim.State, false);
                    break;

                case SessionMode.Client:
                    Client.SetAim(Aim.AimDirection);
                    if (Aim.FireDown && !Hud.MenuOpen && !DevTools.IsOpen && Client.PlayerId >= 0) { Client.Fire(); OnLocalFire(); }
                    Client.Update(dt);
                    View.LocalPlayerId = Client.PlayerId;
                    if (Client.HasSnapshot) Show(Client.State, true);
                    else Show(titleState, false);   // ホストから届くまでは空の海
                    break;
            }
            UpdateMoodAndCues();
        }

        // ---------------------------------------------------------------- 音と演出
        int lastCountdown = -1, lastTick = -1;
        float rushTimer;

        /// <summary>BGM の切り替え、カウントダウンのピッ、残り 10 秒のチッ</summary>
        void UpdateMoodAndCues()
        {
            var s = Mode == SessionMode.Title || (Mode == SessionMode.Client && !Client.HasSnapshot) ? null : State;
            if (s == null) { Audio.SetMood(MusicMood.Calm); return; }
            switch (s.Phase)
            {
                case GamePhase.Lobby: Audio.SetMood(MusicMood.Calm); break;
                case GamePhase.Countdown:
                    Audio.SetMood(MusicMood.None);
                    int c = Mathf.CeilToInt(s.Countdown);
                    if (c != lastCountdown && c > 0) { Audio.Play(Audio.Beep, 0.8f); }
                    lastCountdown = c;
                    break;
                case GamePhase.Playing:
                    // 段階ごとに曲を変える：おだやか → ふつう → イワシ（速い太鼓）→ マグロ（急かす）
                    Audio.SetMood(s.Stage == RoundStage.Calm ? MusicMood.Calm : s.Stage == RoundStage.Storm ? MusicMood.Storm
                                : s.Stage == RoundStage.Finale ? MusicMood.Tense : MusicMood.Play);
                    // イワシの大群：ザザーッが何度も通り過ぎ、画面がずっと小さくゆれる
                    if (s.Stage == RoundStage.Storm && (rushTimer -= Time.deltaTime) <= 0)
                    {
                        rushTimer = Random.Range(0.35f, 0.6f);
                        Audio.Play(Audio.Rush, 0.55f, Random.Range(0.85f, 1.2f), Random.Range(0.2f, 0.9f));
                    }
                    Stage.CamFx.Rumble = s.Stage == RoundStage.Storm ? 0.18f : 0f;
                    int sec = Mathf.CeilToInt(s.TimeLeft);
                    if (s.TimeLeft <= 10f && sec != lastTick) Audio.Play(Audio.Tick, 0.9f, sec <= 3 ? 1.3f : 1f);
                    lastTick = sec;
                    break;
                case GamePhase.Result: Audio.SetMood(MusicMood.None); Stage.CamFx.Rumble = 0; break;
            }
            if (s.Phase != GamePhase.Countdown) lastCountdown = -1;
        }

        void OnLocalFire()
        {
            Aim.LedPulse();
            Audio.Play(Audio.Fire, 0.9f, Random.Range(0.95f, 1.08f), Versus ? -0.35f : 0f);
            View.PulseLocalCrosshair(0.35f);
        }

        void OnLocalFire2()
        {
            Aim2.LedPulse();
            Audio.Play(Audio.Fire, 0.9f, Random.Range(1.05f, 1.15f), -0.3f);
            View.PulseLocalCrosshair2(0.35f);
        }

        /// <summary>ふたり対戦の 2P が撃ったとき（音は少し右から）</summary>
        void OnPlayer2Fire()
        {
            Aim2.LedPulse();
            Audio.Play(Audio.Fire, 0.9f, Random.Range(1.05f, 1.15f), 0.35f);
            View.PulseSecondLocalCrosshair(0.35f);
        }

        /// <summary>この Mac で遊んでいるプレイヤーか（ふたり対戦なら 1P も 2P も）</summary>
        public bool IsLocalPlayer(int id) => id == LocalPlayerId || (Versus && id == 1);

        void OnNetSpawned(NetData n)
        {
            var cam = Stage.Cam.transform;
            float bx = Versus ? (n.Owner == 1 ? 0.9f : -0.9f) : 0f;   // ふたり対戦: 1P は左下、2P は右下から
            Fx.I?.MuzzleBubbles(cam.position + cam.rotation * new Vector3(bx, -0.9f, 1.6f), (n.Pos - cam.position).normalized);
            // 自分の網の音は撃った瞬間に鳴らしている。ほかの人の網は少し小さく、その方向から
            if (!IsLocalPlayer(n.Owner) && Mode != SessionMode.Title)
                Audio.Play(Audio.Fire, 0.45f, Random.Range(0.9f, 1.0f), GameAudio.PanOf(Stage.Cam, n.Pos));
        }

        void OnGameEvent(GameEvent e)
        {
            Hud.OnGameEvent(e);
            if (Mode == SessionMode.Title) return;   // タイトル画面の背景の海は静かに
            float pan = GameAudio.PanOf(Stage.Cam, e.Pos);
            bool mine = IsLocalPlayer(e.Player);
            if (Mode == SessionMode.Solo)
            {
                if ((e.Type == GameEventType.Catch && e.Points > 0 || e.Type == GameEventType.Junk) && e.Player < speciesTally.Length) speciesTally[e.Player][Mathf.Clamp(e.Species, 0, FishSpecies.All.Length - 1)]++;
                if (e.Type == GameEventType.RoundEnd) SubmitLocalRoundResult();
            }
            switch (e.Type)
            {
                case GameEventType.Hit:
                    Audio.Play(Audio.Hit, mine ? 1f : 0.6f, Random.Range(0.95f, 1.1f), pan);
                    Stage.CamFx.Shake(mine ? 0.12f : 0.05f);
                    break;
                case GameEventType.Catch:
                {
                    var sp = FishSpecies.Get(e.Species);
                    bool big = sp.Hp >= 3;
                    // 大きい魚ほど低く、小さい魚ほど高く
                    Audio.Play(Audio.Catch, mine ? 1f : 0.6f, Mathf.Lerp(1.15f, 0.85f, Mathf.InverseLerp(2f, 7f, sp.Length)), pan);
                    int combo = State?.GetPlayer(e.Player)?.Combo ?? 0;
                    if (mine && combo > 0) Audio.Play(Audio.Combo, 0.8f, 1f + combo * 0.12f, pan);
                    if (big)
                    {
                        Audio.Play(Audio.Fanfare, 1f);
                        Stage.CamFx.Shake(0.9f);
                        Stage.CamFx.Punch(1f);
                    }
                    else Stage.CamFx.Shake(mine ? 0.25f : 0.08f);
                    break;
                }
                case GameEventType.MaguroAppear: Audio.Play(Audio.Warning, 1f); Stage.CamFx.Shake(0.3f); break;
                case GameEventType.SardineStorm: Audio.Play(Audio.Rush, 1f, 0.8f); Stage.CamFx.Shake(0.7f); Stage.CamFx.Punch(0.6f); break;
                case GameEventType.StageChange:
                    if ((RoundStage)e.Species != RoundStage.Normal) Audio.Play(Audio.Sting, 0.9f);   // 「ふつう」はカットインなし
                    if ((RoundStage)e.Species == RoundStage.Finale) Audio.Play(Audio.MaguroTheme, 1f);
                    break;
                case GameEventType.SardineLeave: Audio.Play(Audio.Whistle, 0.6f, 1.3f); break;
                case GameEventType.RoundStart: Audio.Play(Audio.Whistle, 0.9f); break;
                case GameEventType.Junk:
                    // ゴミを取ってしまった：残念なラッパ + 画面がゆれる
                    Audio.Play(Audio.Sad, mine ? 1f : 0.6f, 1f, pan);
                    Audio.Play(Audio.Hit, 0.8f, 0.5f, pan);
                    Stage.CamFx.Shake(mine ? 0.45f : 0.15f);
                    break;
                case GameEventType.RoundEnd: Audio.Play(Audio.Gong, 1f); Stage.CamFx.Shake(0.4f); break;
            }
            if (e.Type == GameEventType.Catch && Versus)
            {
                // ふたり対戦：捕まえた人の銃だけ光らせる
                (e.Player == 1 ? Aim2 : Aim).LedBlink(e.Points >= 1000 ? 5 : 2);
            }
            else if (e.Type == GameEventType.Catch && e.Player == LocalPlayerId)
            {
                Aim.LedBlink(e.Points >= 1000 ? 5 : 2);
                if (Dual) Aim2.LedBlink(e.Points >= 1000 ? 5 : 2);
            }
        }
    }
}
