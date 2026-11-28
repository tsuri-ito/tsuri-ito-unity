using System.Collections.Generic;
using System.Linq;
using GunController;
using TsuriIto.Server;
using UnityEngine;
using UnityEngine.InputSystem;

namespace TsuriIto
{
    /// <summary>
    /// アトラクションとしての画面の流れ。毎回ちがう人が遊ぶ前提で、1 回遊んだら必ずタイトルに戻る。
    ///
    ///   タイトル（引き金でスタート。引いた銃が 1P）
    ///   → サーバーと通信中（次の参加者の名前を受け取る）
    ///   → 1P のキャリブレーション（真ん中の的を狙って引き金 = 初期値を確定）
    ///   → モード選択（1P の照準で選んで引き金）
    ///   → 2P のキャリブレーション（ふたり対戦のときだけ。2 人目が自分の銃で的を狙って引き金）
    ///   → 遊び方の説明（引き金でスタート）
    ///   → ゲーム → リザルト（最低 3 秒。そのあいだに結果をサーバーへ。全員が引き金を引いたら次へ）
    ///   → ありがとう → タイトル
    ///
    /// どの画面も、キーボードの Space / Enter（とマウスのクリック）でも進める（銃がうまく動かないときの係員用）。
    /// タイトルで Tab を押すと、係員用のメニュー（LAN 対戦・二丁拳銃・名前の入力など）を開ける。
    /// </summary>
    public class AttractionFlow : MonoBehaviour
    {
        public enum Step { Title, Server, Calib1, Mode, SoloStyle, Calib2, Explain, Game, Result, Thanks, Staff }

        public GameSession Session;
        public Step Current { get; private set; } = Step.Title;
        float stepTime;
        /// <summary>係員用メニューを開いている（タイトルの画面を GameHud のいつものメニューにする）</summary>
        public static bool StaffMenu { get; private set; }
        /// <summary>アトラクションの流れの画面を出している（GameHud はタイトル・リザルトのボタンを出さない）</summary>
        public static bool Active { get; private set; } = true;
        public static AttractionFlow I { get; private set; }

        // 参加者（サーバーから。足りなければ「プレイヤー1」「プレイヤー2」）
        readonly ServerPlayer[] participants = new ServerPlayer[2];
        bool versus;
        /// <summary>ひとりで遊ぶ → 二丁拳銃（最終スコアは半分）</summary>
        bool dual;
        bool serverReplied;
        int requestSeq;
        // リザルトで引き金を引いた人
        readonly bool[] confirmed = new bool[2];
        readonly List<(int id, string name, int score)> thanks = new List<(int, string, int)>();
        // ボタンのイベント（このフレームに押された銃）
        readonly List<int> pressedGuns = new List<int>();
        int hovered = -1;   // モード選択で照準が乗っているボタン（0 = ひとり、1 = ふたり）
        string calibFlash;
        float calibFlashT;

        // 時間（秒）
        const float ServerMinSeconds = 1.5f, ServerTimeout = 6f;
        const float ExplainMinSeconds = 2f, ExplainAutoStart = 20f;
        const float ResultMinSeconds = 3f, ResultAutoNext = 45f;
        const float ThanksSeconds = 5f;

        void Awake() => I = this;

        void Start()
        {
            Session.Aim.Receiver.ButtonEvent += e => { if (e.Pressed) pressedGuns.Add(e.GunId); };
            if (Session.Station != null)
            {
                // 係が回を中止した：点数は送らずタイトルへ
                Session.Station.RoundAborted += id =>
                {
                    if (Current == Step.Title || Current == Step.Thanks || Current == Step.Staff) return;
                    Session.Hud.Toast("係の人がこの回を中止しました");
                    GoTitle();
                };
            }
            bool offlineArg = System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-offline") >= 0;
            ClientOnly = offlineArg || PlayerPrefs.GetInt(PrefClientOnly, 0) == 1;
            ScoreServer.Current = !ClientOnly && CanUseServer ? (IScoreServer)new StationScoreServer(St) : new OfflineScoreServer();
            GoTitle();
        }

        // ---------------------------------------------------------------- 展示の API（station.json があるとき）
        /// <summary>展示の API につなぐ設定がある（参加者・開始・結果はサーバーが決める）</summary>
        bool StationMode => Session.Station != null && Session.Station.Configured && !ClientOnly;

        // ---- サーバーを使う / クライアント完結 の切り替え（タイトルと「じゅんび中」で。次の起動でも覚えておく）
        const string PrefClientOnly = "flow.clientOnly";
        /// <summary>サーバーの設定があっても使わない（クライアント完結）。起動引数 -offline でも</summary>
        public static bool ClientOnly { get; private set; }
        bool CanUseServer => Session.Station != null && Session.Station.Configured;

        void SetClientOnly(bool v, bool remember = true)
        {
            ClientOnly = v;
            if (remember) { PlayerPrefs.SetInt(PrefClientOnly, v ? 1 : 0); PlayerPrefs.Save(); }
            ScoreServer.Current = !v && CanUseServer ? (IScoreServer)new StationScoreServer(St) : new OfflineScoreServer();
            if (Current == Step.Title) { FetchRanking(); rankingAfterHello = !StationMode || St.Connected; }
            if (Current == Step.Server)
            {
                // じゅんび中に切り替えた：参加者を選び直す
                participants[0] = participants[1] = null;
                if (!StationMode) serverReplied = true;   // クライアント完結はすぐ進める
            }
            Session.Hud.Toast(v ? "クライアント完結モードにしました（この端末だけで遊びます）" : "サーバーを使うモードにしました");
        }

        void ToggleClientOnly()
        {
            if (!CanUseServer && ClientOnly == false) { Session.Hud.Toast("station.json が無いので、サーバーは使えません"); return; }
            SetClientOnly(!ClientOnly);
        }

        // 画面のボタン（クリックで「スタート」にならないよう、上にマウスがあるときは無視する）
        Rect toggleRect, backRect;
        bool MouseOverButtons()
        {
            var m = Mouse.current;
            if (m == null) return false;
            var mp = m.position.ReadValue();
            var p = new Vector2(mp.x, Screen.height - mp.y) / Scale;
            return toggleRect.Contains(p) || backRect.Contains(p);
        }
        StationClient St => Session.Station;
        /// <summary>この回の参加者を、サーバーの一覧から取り直す（先頭から 2 人まで。銃は 2 丁）</summary>
        void TakeStationPlayers()
        {
            participants[0] = participants[1] = null;
            for (int i = 0; i < 2 && i < St.Players.Count; i++) participants[i] = new ServerPlayer { id = St.Players[i].userId, name = St.Players[i].displayName };
        }
        bool StationPlaying => StationMode && St.Round != null && St.Round.status == "playing";
        string playedRoundId;
        bool rankingAfterHello;

        // ---------------------------------------------------------------- 進み方
        void Go(Step s) { backRect = Rect.zero; Current = s; stepTime = 0; hovered = -1; if (s != Step.Mode) debugChoice = -1; if (s == Step.Explain) explainReady = false; }

        void GoTitle()
        {
            StaffMenu = false;
            if (Session.Mode != SessionMode.Title) Session.BackToTitle();
            participants[0] = participants[1] = null;
            versus = false; dual = false;
            Session.Aim2.ForgetGun();   // 2P は毎回決め直す
            Session.ClearParticipants();
            Active = true;
            Go(Step.Title);
            playedRoundId = null;
            FetchRanking();
            rankingAfterHello = !StationMode || St.Connected;
        }

        void Update()
        {
            stepTime += Time.deltaTime;
            calibFlashT -= Time.deltaTime;
            var kb = Keyboard.current;
            bool keyNext = kb != null && (kb.spaceKey.wasPressedThisFrame || kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame);
            keyNext |= debugNext; debugNext = false;
            var presses = new List<int>(pressedGuns);
            pressedGuns.Clear();

            // 係員用メニュー（タイトルで Tab）。メニューからゲームを始めたら、流れは止めておく
            if (Current == Step.Title && kb != null && kb.tabKey.wasPressedThisFrame) { StaffMenu = !StaffMenu; Active = !StaffMenu; }
            if (StaffMenu)
            {
                if (Session.Mode != SessionMode.Title && Current != Step.Staff) Go(Step.Staff);
                if (Current == Step.Staff && Session.Mode == SessionMode.Title) { StaffMenu = false; GoTitle(); }
                return;
            }

            // 流れの外から（係員・自動テスト）ゲームが始められたら、流れは脇に寄る。タイトルに戻ったら最初から
            if (Current == Step.Staff) { if (Session.Mode == SessionMode.Title) GoTitle(); return; }
            if (Current != Step.Game && Current != Step.Result && Current != Step.Thanks && Session.Mode != SessionMode.Title)
            {
                Active = false;
                Go(Step.Staff);
                return;
            }
            // ゲーム中に Esc などでタイトルに戻されたら、流れも最初から
            if ((Current == Step.Game || Current == Step.Result) && Session.Mode == SessionMode.Title) { GoTitle(); return; }
            if (DevTools.IsOpen) return;   // デベロッパーツールを触っているあいだは進めない

            var aim1 = Session.Aim;
            bool p1Pressed = presses.Contains(aim1.GunId) && aim1.UsingGun;
            if ((Current == Step.Title || Current == Step.Server) && kb != null && kb.mKey.wasPressedThisFrame) ToggleClientOnly();
            if (Current == Step.Server && kb != null && (kb.backspaceKey.wasPressedThisFrame || kb.escapeKey.wasPressedThisFrame)) { GoTitle(); return; }
            switch (Current)
            {
                case Step.Title:
                    // 起動直後など、まだ API につながっていなかった：つながったら 1 回だけ取り直す
                    if (!rankingAfterHello && StationMode && St.Connected) { rankingAfterHello = true; FetchRanking(); }
                    if (stepTime < 0.5f) break;
                    if (presses.Count > 0)
                    {
                        // 引き金を引いた銃を 1P にする
                        int g = presses[0];
                        if (aim1.GunId != g) aim1.PickByClick(g);
                        StartServer();
                    }
                    else if (keyNext || (MouseClicked() && !MouseOverButtons())) StartServer();
                    break;

                case Step.Server:
                    if (StationMode)
                    {
                        // 係がカードを読んで参加者が入るまで待つ（係員は Space で名前なしのまま進められる）
                        TakeStationPlayers();
                        if ((St.Players.Count > 0 && stepTime >= ServerMinSeconds) || (keyNext && stepTime > 0.3f)) Go(Step.Calib1);
                        break;
                    }
                    bool offline = ScoreServer.Current is OfflineScoreServer;   // サーバーなし（クライアントだけ）なら待たない
                    if ((serverReplied && stepTime >= (offline ? 0.6f : ServerMinSeconds)) || stepTime >= ServerTimeout || (keyNext && stepTime > 0.3f)) Go(Step.Calib1);
                    break;

                case Step.Calib1:
                    if (stepTime < 0.4f) break;
                    if (p1Pressed || keyNext || (!aim1.UsingGun && MouseClicked()))
                    {
                        if (aim1.UsingGun) { aim1.SetZeroNow(); aim1.LedBlink(2); }
                        Flash("OK!");
                        Session.Audio.Play(Session.Audio.Combo, 0.9f);
                        if (StationMode && St.Players.Count > 0)
                        {
                            // 展示：人数はサーバーの参加者で決まる（2 人以上 = 対戦、1 人 = ひとりで遊ぶ → 1 丁 / 二丁）
                            TakeStationPlayers();
                            versus = St.Players.Count >= 2;
                            if (versus) { Session.Aim2.StartPicking(); Go(Step.Calib2); } else Go(Step.SoloStyle);
                        }
                        else Go(Step.Mode);
                    }
                    break;

                case Step.Mode:
                    hovered = debugChoice >= 0 ? debugChoice : HoveredModeButton();
                    if (stepTime < 0.5f) break;
                    if (kb != null && kb.digit1Key.wasPressedThisFrame) hovered = 0;
                    if (kb != null && kb.digit2Key.wasPressedThisFrame) hovered = 1;
                    bool choose = (p1Pressed || keyNext || MouseClicked() || (kb != null && (kb.digit1Key.wasPressedThisFrame || kb.digit2Key.wasPressedThisFrame))) && hovered >= 0;
                    if (choose)
                    {
                        versus = hovered == 1;
                        Session.Audio.Play(Session.Audio.Sting, 0.7f, 1.2f);
                        if (versus) { Session.Aim2.StartPicking(); Go(Step.Calib2); }
                        else Go(Step.SoloStyle);
                    }
                    break;

                case Step.SoloStyle:
                {
                    // ひとりで遊ぶ：1 丁で遊ぶか、二丁拳銃（左手にもう 1 丁。最終スコアは半分）か
                    hovered = debugChoice >= 0 ? debugChoice : HoveredModeButton();
                    if (stepTime < 0.5f) break;
                    if (kb != null && kb.digit1Key.wasPressedThisFrame) hovered = 0;
                    if (kb != null && kb.digit2Key.wasPressedThisFrame) hovered = 1;
                    bool pick = (p1Pressed || keyNext || MouseClicked() || (kb != null && (kb.digit1Key.wasPressedThisFrame || kb.digit2Key.wasPressedThisFrame))) && hovered >= 0;
                    if (pick)
                    {
                        dual = hovered == 1;
                        Session.Audio.Play(Session.Audio.Sting, 0.7f, 1.3f);
                        if (dual) { Session.Aim2.StartPicking(); Go(Step.Calib2); }
                        else Go(Step.Explain);
                    }
                    break;
                }

                case Step.Calib2:
                {
                    var aim2 = Session.Aim2;
                    if (aim2.UsingGun && !aim2.Picking && stepTime > 0.3f)
                    {
                        // 2 人目が引き金を引いた銃に決まった = そのとき的を狙っていた → 初期値を確定
                        aim2.SetZeroNow(); aim2.LedBlink(2);
                        Flash("OK!");
                        Session.Audio.Play(Session.Audio.Combo, 0.9f, 1.15f);
                        Go(Step.Explain);
                    }
                    else if (keyNext && stepTime > 0.4f)
                    {
                        // 2 丁目の銃が無い / 反応しないとき：係員がキーで進める（2P はマウスの右クリックで撃つ）
                        aim2.CancelPicking();
                        Go(Step.Explain);
                    }
                    break;
                }

                case Step.Explain:
                {
                    bool ready = stepTime >= ExplainAutoStart || (stepTime >= ExplainMinSeconds && (AnyParticipantPressed(presses) || keyNext || MouseClicked()));
                    if (ready) explainReady = true;
                    // 展示：係が「開始」するまで（round_started）プレイを始めない。係員の Space だけは、待たずに始められる（点数は送られない）
                    bool waitStation = StationMode && participants[0] != null && !string.IsNullOrEmpty(participants[0].id) && !StationPlaying;
                    if (explainReady && (!waitStation || (keyNext && stepTime > ExplainMinSeconds + 1f))) StartGame();
                    break;
                }

                case Step.Game:
                    if (Session.State != null && Session.State.Phase == GamePhase.Result) { confirmed[0] = confirmed[1] = false; Go(Step.Result); }
                    break;

                case Step.Result:
                {
                    int n = versus ? 2 : 1;
                    if (presses.Contains(aim1.GunId) && aim1.UsingGun) confirmed[0] = true;
                    if (n > 1 && presses.Contains(Session.Aim2.GunId) && Session.Aim2.UsingGun) confirmed[1] = true;
                    if (dual && presses.Contains(Session.Aim2.GunId) && Session.Aim2.UsingGun) confirmed[0] = true;   // 二丁拳銃はどちらの銃でも
                    if (MouseClicked()) { confirmed[0] = true; }
                    var mouse = Mouse.current;
                    if (n > 1 && mouse != null && mouse.rightButton.wasPressedThisFrame) confirmed[1] = true;
                    bool all = confirmed.Take(n).All(c => c);
                    bool sendDone = Session.SubmitState != GameSession.SubmitStatus.Sending || stepTime > ResultMinSeconds + 5f;
                    if ((stepTime >= ResultMinSeconds && all && sendDone) || keyNext && stepTime >= ResultMinSeconds || stepTime >= ResultAutoNext)
                    {
                        Session.Audio.Play(Session.Audio.Fanfare, 0.8f);
                        // ありがとうの画面に出す名前と点数を覚えてから、海を空にする（前のゲームの表示を残さない）
                        thanks.Clear();
                        foreach (var pl in Session.State.Players.OrderBy(pl => pl.Id)) thanks.Add((pl.Id, pl.Name, Session.FinalScore(pl)));
                        Session.BackToTitle();
                        Go(Step.Thanks);
                    }
                    break;
                }

                case Step.Thanks:
                    if (stepTime >= ThanksSeconds || (keyNext && stepTime > 1f)) GoTitle();
                    break;
            }
        }

        // ---- 自動テスト用：係員のキー操作の代わり
        bool debugNext;
        int debugChoice = -1;
        /// <summary>Space を押したのと同じ。choice = 0 / 1 ならモード選択でそれを選ぶ</summary>
        public void DebugNext(int choice = -1) { debugNext = true; if (choice >= 0) debugChoice = choice; }
        /// <summary>右上の切り替えボタンを押したのと同じ（自動テスト用）</summary>
        public void DebugToggleClientOnly() => ToggleClientOnly();
        /// <summary>「← もどる」を押したのと同じ（自動テスト用）</summary>
        public void DebugBack() { if (Current == Step.Server) GoTitle(); }
        public bool DebugClientOnly => ClientOnly;

        // ---- ランキング（タイトルに来るたびに 1 回だけ受け取る）
        RankingEntry[] ranking;
        string rankingNote;
        bool rankingLoading;
        int rankingSeq;
        const int RankingCount = 5;

        void FetchRanking()
        {
            rankingLoading = true; rankingNote = null;
            int seq = ++rankingSeq;
            try
            {
                ScoreServer.Current.RequestRanking(RankingCount, (entries, note) =>
                {
                    if (seq != rankingSeq) return;
                    rankingLoading = false;
                    ranking = entries;
                    rankingNote = note ?? ((entries == null || entries.Length == 0) ? "まだ記録がありません" : null);
                });
            }
            catch (System.Exception e)
            {
                // 受け取れなくてもエラーにはしない（小さく知らせるだけ）
                rankingLoading = false; ranking = null; rankingNote = "ランキングを取得できませんでした";
                Debug.LogWarning("[ScoreServer] ランキング: " + e.Message);
            }
        }

        void Flash(string s) { calibFlash = s; calibFlashT = 0.8f; }

        static bool MouseClicked()
        {
            var m = Mouse.current;
            return m != null && m.leftButton.wasPressedThisFrame;
        }

        bool AnyParticipantPressed(List<int> presses)
        {
            if (presses.Contains(Session.Aim.GunId) && Session.Aim.UsingGun) return true;
            return (versus || dual) && presses.Contains(Session.Aim2.GunId) && Session.Aim2.UsingGun;
        }

        void StartServer()
        {
            Session.Audio.Play(Session.Audio.Whistle, 0.8f);
            Go(Step.Server);
            serverReplied = false;
            int seq = ++requestSeq;
            ScoreServer.Current.RequestPlayers(2, players =>
            {
                if (seq != requestSeq) return;
                serverReplied = true;
                if (players == null) return;
                for (int i = 0; i < 2 && i < players.Length; i++)
                    if (players[i] != null && !string.IsNullOrWhiteSpace(players[i].name)) participants[i] = players[i];
            });
        }

        bool explainReady;

        void StartGame()
        {
            explainReady = false;
            if (StationPlaying)
            {
                // round_started の参加者で始める（この順にプレイヤー番号。3 人目以降は今回はプレイできない = 点数を送らない）
                TakeStationPlayers();
                if (versus && St.Players.Count < 2) versus = false;
                Session.StationRoundId = St.Round.id;
                playedRoundId = St.Round.id;
            }
            var p = new ServerPlayer[versus ? 2 : 1];   // 二丁拳銃もひとりぶん
            for (int i = 0; i < p.Length; i++)
                p[i] = participants[i] ?? new ServerPlayer { id = "", name = $"プレイヤー{i + 1}" };
            Session.SetParticipants(p);
            if (versus) Session.StartVersus(); else Session.StartSolo(dual);
            Go(Step.Game);
        }

        string NameOf(int i) => participants[i] != null ? participants[i].name : $"プレイヤー{i + 1}";

        // ---------------------------------------------------------------- 画面
        float Scale => Screen.height / 720f;
        float W => Screen.width / Scale;
        const float H = 720f;
        GUIStyle panel, label, small, btn;
        Texture2D boardTex, white, ring, dot;

        void Styles()
        {
            if (panel != null) return;
            white = Texture2D.whiteTexture;
            boardTex = new Texture2D(1, 1); boardTex.SetPixel(0, 0, new Color(0.80f, 0.63f, 0.42f, 0.95f)); boardTex.Apply();
            panel = new GUIStyle { normal = { background = boardTex }, padding = new RectOffset(20, 20, 16, 16) };
            var ink = new Color(0.22f, 0.14f, 0.08f);
            label = new GUIStyle { fontSize = 26, normal = { textColor = ink }, wordWrap = true, richText = true };
            small = new GUIStyle(label) { fontSize = 20 };
            Texture2D T(Color c) { var t = new Texture2D(1, 1); t.SetPixel(0, 0, c); t.Apply(); return t; }
            // 段ボール色のボタン（GameHud のボタンと同じ色）
            btn = new GUIStyle { fontSize = 16, alignment = TextAnchor.MiddleCenter, padding = new RectOffset(10, 10, 6, 6),
                normal = { background = T(new Color(0.55f, 0.40f, 0.25f, 0.95f)), textColor = Color.white },
                hover = { background = T(new Color(0.85f, 0.45f, 0.2f)), textColor = Color.white },
                active = { background = T(new Color(0.65f, 0.30f, 0.1f)), textColor = Color.white } };
            ring = CardboardArt.Circle(new Color(1, 1, 1, 0.12f), new Color(1f, 0.3f, 0.2f), 0.14f);
            dot = CardboardArt.Circle(new Color(1f, 0.3f, 0.2f), Color.white, 0.3f);
        }

        void OnGUI()
        {
            if (DevTools.IsOpen) return;
            Styles();
            GUI.depth = -5;
            GUI.matrix = Matrix4x4.Scale(new Vector3(Scale, Scale, 1));
            // ゲーム中以外は右上に、サーバーにつないでいるか・クライアント完結かを出す
            bool playing = Session.Mode != SessionMode.Title && Session.State != null && Session.State.Phase != GamePhase.Result;
            if (!playing) DrawModeBadge();
            if (StaffMenu) return;
            if (Current == Step.Game || Current == Step.Staff) return;   // ゲーム中は GameHud だけ
            var hud = Session.Hud;
            switch (Current)
            {
                case Step.Title: DrawTitle(hud); break;
                case Step.Server: DrawServer(hud); break;
                case Step.Calib1: DrawCalib(hud, 0); break;
                case Step.Mode: DrawMode(hud); break;
                case Step.SoloStyle: DrawSoloStyle(hud); break;
                case Step.Calib2: DrawCalib(hud, 1); break;
                case Step.Explain: DrawExplain(hud); break;
                case Step.Result: DrawResultPrompt(hud); break;
                case Step.Thanks: DrawThanks(hud); break;
            }
            if (calibFlashT > 0 && calibFlash != null)
                hud.Outlined(new Rect(0, H * 0.5f - 60, W, 120), calibFlash, Mathf.RoundToInt(110 * (1.2f - calibFlashT * 0.3f)), new Color(1f, 0.95f, 0.4f, Mathf.Clamp01(calibFlashT * 2f)));
        }

        float Pulse(float speed = 4f) => 0.5f + 0.5f * Mathf.Sin(Time.time * speed);

        void DrawTitle(GameHud hud)
        {
            float bob = Mathf.Sin(Time.time * 2f) * 6f;
            hud.Outlined(new Rect(0, 90 + bob, W, 130), "マグロ銃 つりいと", 100, new Color(1f, 0.9f, 0.6f));
            hud.Outlined(new Rect(0, 215, W, 44), "段ボールの海で、網を撃って魚をつかまえろ!", 30, Color.white);
            DrawRanking(hud, new Rect(W * 0.5f - 290, 300, 580, 250));
            float p = Pulse(5f);
            hud.Outlined(new Rect(0, 565, W, 80), "引き金を引いてスタート!", Mathf.RoundToInt(50 + p * 8), Color.Lerp(Color.white, new Color(1f, 0.85f, 0.3f), p));
            hud.Outlined(new Rect(0, H - 60, W, 30), "係員の方: Space / Enter でも進めます。Tab で係員用メニュー", 18, new Color(1, 1, 1, 0.6f));
            DrawStationStatus(hud);
        }

        /// <summary>タイトルのランキング（上位 5 件）。無い・取れないときは小さく一言</summary>
        void DrawRanking(GameHud hud, Rect r)
        {
            GUI.Box(r, GUIContent.none, panel);
            hud.Outlined(new Rect(r.x, r.y + 4, r.width, 40), "ランキング", 30, new Color(1f, 0.9f, 0.5f));
            var st = new GUIStyle(label) { fontSize = 22, wordWrap = false, alignment = TextAnchor.MiddleLeft };
            var stR = new GUIStyle(st) { alignment = TextAnchor.MiddleRight };
            float y = r.y + 50;
            if (rankingLoading) GUI.Label(new Rect(r.x + 30, y, r.width - 60, 30), "読み込み中…", small);
            else if (ranking != null)
            {
                string[] medal = { "<color=#c08000>1</color>", "<color=#808080>2</color>", "<color=#a0522d>3</color>", "4", "5" };
                for (int i = 0; i < ranking.Length && i < RankingCount; i++)
                {
                    var e = ranking[i];
                    string mode = e.mode == "dual" ? " <size=15>（二丁拳銃）</size>" : e.mode == "versus" ? " <size=15>（対戦）</size>" : "";
                    GUI.Label(new Rect(r.x + 30, y, 40, 34), $"<b>{(i < medal.Length ? medal[i] : (i + 1).ToString())}</b>", st);
                    GUI.Label(new Rect(r.x + 70, y, r.width * 0.6f, 34), $"{e.name} さん{mode}", st);
                    GUI.Label(new Rect(r.x, y, r.width - 30, 34), $"<b>{e.score}</b> 点", stR);
                    y += 36;
                }
            }
            if (!string.IsNullOrEmpty(rankingNote))
                GUI.Label(new Rect(r.x + 20, r.yMax - 30, r.width - 40, 24), rankingNote, new GUIStyle(small) { fontSize = 15, alignment = TextAnchor.MiddleRight });
        }

        /// <summary>展示の API の状態（左上に小さく）と、受付中の参加者</summary>
        void DrawStationStatus(GameHud hud)
        {
            if (Session.Station == null) return;
            if (StationMode && St.Players.Count > 0)
            {
                string names = string.Join("、", St.Players.Take(4).Select(p => p.displayName + " さん")) + (St.Players.Count > 4 ? " ほか" : "");
                hud.Outlined(new Rect(0, 262, W, 34), "受付中: " + names, 24, new Color(1f, 0.95f, 0.8f));
            }
        }

        /// <summary>右上のバッジ：サーバー接続中 / 接続待ち / クライアント完結モード（設定に問題があればその理由も）</summary>
        void DrawModeBadge()
        {
            string title, sub;
            Color c;
            if (StationMode && St.Connected) { title = "サーバー接続中"; sub = St.StationName; c = new Color(0.2f, 0.62f, 0.3f); }
            else if (StationMode) { title = "サーバー接続待ち…"; sub = "つながるまでは記録されません"; c = new Color(0.85f, 0.55f, 0.1f); }
            else if (ClientOnly && CanUseServer) { title = "クライアント完結モード"; sub = "サーバーの設定はあるけど使っていません"; c = new Color(0.3f, 0.42f, 0.6f); }
            else if (Session.Station != null && !string.IsNullOrEmpty(Session.Station.SettingsNote)) { title = "クライアント完結モード"; sub = "station.json に問題: " + Session.Station.SettingsNote; c = new Color(0.75f, 0.25f, 0.2f); }
            else { title = "クライアント完結モード"; sub = "サーバーなし（この端末に記録）"; c = new Color(0.3f, 0.42f, 0.6f); }
            var st = new GUIStyle(label) { fontSize = 18, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleRight, normal = { textColor = Color.white }, wordWrap = false };
            var st2 = new GUIStyle(st) { fontSize = 13, fontStyle = FontStyle.Normal, normal = { textColor = new Color(1, 1, 1, 0.9f) } };
            float w = Mathf.Max(st.CalcSize(new GUIContent(title)).x, st2.CalcSize(new GUIContent(sub)).x) + 44;
            w = Mathf.Min(w, W * 0.5f);
            var r = new Rect(W - w - 14, 30, w, 50);
            GUI.color = new Color(0, 0, 0, 0.25f); GUI.DrawTexture(new Rect(r.x + 3, r.y + 3, r.width, r.height), white);
            GUI.color = c; GUI.DrawTexture(r, white);
            // 状態のランプ（接続中は点滅）
            float blink = StationMode && St.Connected ? 0.6f + 0.4f * Mathf.Sin(Time.time * 4f) : 1f;
            GUI.color = new Color(1, 1, 1, blink); GUI.DrawTexture(new Rect(r.x + 12, r.y + 19, 12, 12), dot);
            GUI.color = Color.white;
            GUI.Label(new Rect(r.x + 30, r.y + 4, r.width - 42, 24), title, st);
            GUI.Label(new Rect(r.x + 30, r.y + 26, r.width - 42, 20), sub, st2);

            // タイトルと「じゅんび中」だけ、切り替えボタン
            toggleRect = Rect.zero;
            if ((Current == Step.Title || Current == Step.Server) && !StaffMenu)
            {
                string label2 = ClientOnly || !CanUseServer ? "サーバーを使う (M)" : "クライアント完結にする (M)";
                var bs = btn;
                float bw = Mathf.Max(200, bs.CalcSize(new GUIContent(label2)).x + 24);
                toggleRect = new Rect(W - bw - 14, r.yMax + 8, bw, 32);
                GUI.enabled = CanUseServer || ClientOnly;
                if (GUI.Button(toggleRect, CanUseServer || ClientOnly ? label2 : "station.json がありません", bs)) ToggleClientOnly();
                GUI.enabled = true;
            }
        }

        void DrawServer(GameHud hud)
        {
            // ひとつ前（タイトル）に戻るボタン
            backRect = new Rect(30, H - 90, 180, 52);
            if (GUI.Button(backRect, "← もどる", new GUIStyle(btn) { fontSize = 24 })) { GoTitle(); return; }
            GUI.Label(new Rect(30, H - 36, 260, 24), "（Backspace / Esc でも戻れます）", new GUIStyle(small) { fontSize = 14, normal = { textColor = new Color(1, 1, 1, 0.8f) } });
            if (StationMode)
            {
                hud.Outlined(new Rect(0, 200, W, 80), "じゅんび中" + new string('・', 1 + (int)(Time.time * 3f) % 3), 56, Color.white);
                var box = new Rect(W * 0.5f - 300, 320, 600, 220);
                GUI.Box(box, GUIContent.none, panel);
                GUILayout.BeginArea(new Rect(box.x + 24, box.y + 20, box.width - 48, box.height - 40));
                GUILayout.Label(St.Connected ? $"展示サーバーにつながっています（{St.StationName}）" : "展示サーバーにつないでいます…", small);
                GUILayout.Space(8);
                if (St.Players.Count == 0) GUILayout.Label("係の人がカードを読むのを待っています", label);
                else
                {
                    GUILayout.Label("<b>この回の参加者</b>", label);
                    for (int i = 0; i < St.Players.Count && i < 4; i++)
                        GUILayout.Label((i < 2 ? $"{i + 1}P  " : "　　") + $"<b>{St.Players[i].displayName}</b> さん" + (i >= 2 ? "（今回は見学）" : ""), label);
                }
                GUILayout.EndArea();
                if (St.Players.Count > 2) hud.Outlined(new Rect(0, 560, W, 30), $"銃は 2 丁なので、{St.Players.Count - 2} 人は今回プレイできません", 22, new Color(1f, 0.8f, 0.6f));
                return;
            }
            string dots = new string('・', 1 + (int)(Time.time * 3f) % 3);
            hud.Outlined(new Rect(0, 200, W, 80), "じゅんび中" + dots, 56, Color.white);
            var inner = new Rect(W * 0.5f - 300, 320, 600, 200);
            GUI.Box(inner, GUIContent.none, panel);
            GUILayout.BeginArea(new Rect(inner.x + 24, inner.y + 20, inner.width - 48, inner.height - 40));
            GUILayout.Label($"サーバーと通信しています（{ScoreServer.Current.Name}）", small);
            GUILayout.Space(10);
            if (serverReplied && participants[0] != null)
            {
                GUILayout.Label("<b>次の参加者</b>", label);
                for (int i = 0; i < 2; i++) if (participants[i] != null) GUILayout.Label($"{i + 1}P  <b>{participants[i].name}</b> さん", label);
            }
            else GUILayout.Label(ScoreServer.Current is OfflineScoreServer ? "サーバーなしで遊びます" : serverReplied ? "参加者の情報はありません（名前なしで遊びます）" : "参加者の情報を受け取っています…", label);
            GUILayout.EndArea();
        }

        void DrawCalib(GameHud hud, int who)
        {
            var aim = who == 0 ? Session.Aim : Session.Aim2;
            var col = GameView.PlayerColors[who];
            hud.Outlined(new Rect(0, 70, W, 60), who == 0 ? "銃の向きを合わせよう" : dual ? "左手の銃の向きを合わせよう" : "2 人目の銃の向きを合わせよう", 46, Color.white);
            string name = NameOf(dual ? 0 : who);
            string howTo = who == 0 ? $"{name} さん: 画面のまんなかの的に銃を向けて、引き金を引いてね"
                         : dual ? $"{name} さん: もう 1 丁の銃（左手）をまんなかの的に向けて、引き金を引いてね"
                                : $"{name} さん: 自分の銃をまんなかの的に向けて、引き金を引いてね";
            hud.Outlined(new Rect(0, 520, W, 44), howTo, 30, col);
            hud.Outlined(new Rect(0, 566, W, 34), "銃をまっすぐ構えて、止めてから引いてね", 22, Color.white);
            // まんなかの的（どくんどくん）
            float size = 170 + Pulse(5f) * 16;
            var c = new Vector2(W * 0.5f, H * 0.5f - 20);
            GUI.DrawTexture(new Rect(c.x - size / 2, c.y - size / 2, size, size), ring);
            GUI.DrawTexture(new Rect(c.x - size * 0.12f, c.y - size * 0.12f, size * 0.24f, size * 0.24f), dot);
            // 今の照準（1P の銃が決まっていれば）
            if (who == 0 && aim.UsingGun) DrawReticle(aim, col);
            if (who == 1 && !aim.UsingGun) hud.Outlined(new Rect(0, 610, W, 30), $"（2 丁目の銃が無いときは、係員が Space で進めます。{(dual ? "左手" : "2P")}はマウスの右クリックで撃ちます）", 18, new Color(1, 1, 1, 0.7f));
        }

        void DrawReticle(AimInput aim, Color col)
        {
            var cam = Session.Stage.Cam;
            var sp = cam.WorldToScreenPoint(cam.transform.position + aim.AimDirection.normalized * 6f);
            if (sp.z <= 0) return;
            var p = new Vector2(sp.x, Screen.height - sp.y) / Scale;
            GUI.color = col;
            GUI.DrawTexture(new Rect(p.x - 40, p.y - 40, 80, 80), ring);
            GUI.color = Color.white;
        }

        Rect ModeButton(int i) => new Rect(i == 0 ? W * 0.5f - 470 : W * 0.5f + 50, 230, 420, 260);

        int HoveredModeButton()
        {
            Vector2 p;
            var aim = Session.Aim;
            if (aim.UsingGun)
            {
                var cam = Session.Stage.Cam;
                var sp = cam.WorldToScreenPoint(cam.transform.position + aim.AimDirection.normalized * 6f);
                p = new Vector2(sp.x, Screen.height - sp.y) / Scale;
                // 照準は左右どちらかに寄っていれば選べる（真ん中は「まだ選んでいない」）
                return p.x < W * 0.5f - 40 ? 0 : p.x > W * 0.5f + 40 ? 1 : -1;
            }
            var m = Mouse.current;
            if (m == null) return hovered;
            var mp = m.position.ReadValue();
            p = new Vector2(mp.x, Screen.height - mp.y) / Scale;
            for (int i = 0; i < 2; i++) if (ModeButton(i).Contains(p)) return i;
            return -1;
        }

        void DrawMode(GameHud hud) => DrawChoice(hud, "あそびかたを選んでね", new[] { "ひとりで遊ぶ", "ふたりで対戦" }, new[] { "30 秒で何点とれるかな?", "2 丁の銃で点数を競おう!" });

        void DrawSoloStyle(GameHud hud) => DrawChoice(hud, "銃は何丁で遊ぶ?", new[] { "1 丁で遊ぶ", "二丁拳銃" }, new[] { "いつもの遊び方", "両手で撃ちまくれ! ※スコアは半分" });

        void DrawChoice(GameHud hud, string heading, string[] title, string[] sub)
        {
            hud.Outlined(new Rect(0, 80, W, 70), heading, 54, Color.white);
            hud.Outlined(new Rect(0, 150, W, 40), "銃を向けて、引き金で決定!", 28, new Color(1f, 0.9f, 0.6f));
            for (int i = 0; i < 2; i++)
            {
                var r = ModeButton(i);
                bool on = hovered == i;
                float grow = on ? 1.08f + Pulse(8f) * 0.03f : 1f;
                var rr = new Rect(r.center.x - r.width * grow / 2, r.center.y - r.height * grow / 2, r.width * grow, r.height * grow);
                GUI.color = on ? new Color(1f, 0.75f, 0.35f) : new Color(1, 1, 1, 0.85f);
                GUI.Box(rr, GUIContent.none, panel);
                GUI.color = Color.white;
                hud.Outlined(new Rect(rr.x, rr.y + rr.height * 0.25f, rr.width, 70), title[i], on ? 52 : 44, on ? Color.white : new Color(1f, 0.95f, 0.85f));
                hud.Outlined(new Rect(rr.x, rr.y + rr.height * 0.6f, rr.width, 40), sub[i], 24, Color.white);
            }
            if (Session.Aim.UsingGun) DrawReticle(Session.Aim, GameView.PlayerColors[0]);
            hud.Outlined(new Rect(0, H - 70, W, 30), "（係員の方: 1 / 2 キーでも選べます）", 18, new Color(1, 1, 1, 0.6f));
        }

        void DrawExplain(GameHud hud)
        {
            hud.Outlined(new Rect(0, 40, W, 60), "あそびかた", 50, Color.white);
            var inner = new Rect(40, 110, W * 0.55f - 40, 470);
            GUI.Box(inner, GUIContent.none, panel);
            GUILayout.BeginArea(new Rect(inner.x + 24, inner.y + 18, inner.width - 48, inner.height - 36));
            GUILayout.Label("<b>魚に銃を向けて、引き金を引くと網が飛ぶ!</b>", label);
            GUILayout.Label("つかまえた魚の点数が入るよ。続けてつかまえるとコンボで点数アップ!", small);
            GUILayout.Space(10);
            GUILayout.Label("<b>30 秒のながれ</b>", label);
            GUILayout.Label("・はじめは魚が少しずつ", small);
            GUILayout.Label("・<b>イワシの大群</b>が来たら、どこを撃っても取れる!", small);
            GUILayout.Label("・最後に<b>マグロ</b>が 2 匹! 3 発当てると 1000 点!", small);
            GUILayout.Space(10);
            GUILayout.Label("照準がずれたら: 銃を画面のまんなかに向けて、引き金を 1 秒長押し", small);
            if (versus) GUILayout.Label($"<b>1P {NameOf(0)}</b> さんはオレンジ、<b>2P {NameOf(1)}</b> さんは水色の網だよ", small);
            if (dual) GUILayout.Label("<b>二丁拳銃</b>: 両手で撃てるぶん、最後のスコアは<b>半分</b>になるよ", small);
            GUILayout.Label($"<color=#a01000>上から落ちてくる<b>長靴・空き缶・ビン</b>を取ると {Balance.JunkPoints} 点! よく狙って撃とう</color>", small);
            GUILayout.EndArea();
            hud.DrawFishLegend(new Rect(W * 0.55f + 20, 110, W * 0.45f - 60, 260));
            float p = Pulse(5f);
            float left = ExplainAutoStart - stepTime;
            bool waitStation = StationMode && participants[0] != null && !string.IsNullOrEmpty(participants[0].id) && !StationPlaying;
            string go = stepTime < ExplainMinSeconds ? "よく読んでね…" : explainReady && waitStation ? "係の人がスタートするのを待っています" : "引き金を引いたらスタート!";
            if (explainReady && waitStation)
            {
                hud.Outlined(new Rect(W * 0.55f, 410, W * 0.45f - 20, 50), "係の人がスタートするのを", 30, Color.Lerp(Color.white, new Color(1f, 0.85f, 0.3f), p));
                hud.Outlined(new Rect(W * 0.55f, 455, W * 0.45f - 20, 50), "待っています", 30, Color.Lerp(Color.white, new Color(1f, 0.85f, 0.3f), p));
            }
            else hud.Outlined(new Rect(W * 0.55f, 420, W * 0.45f - 20, 70), go, Mathf.RoundToInt(38 + p * 6), Color.Lerp(Color.white, new Color(1f, 0.85f, 0.3f), p));
            if (!(explainReady && waitStation))
                hud.Outlined(new Rect(W * 0.55f, 490, W * 0.45f - 20, 30), $"（{Mathf.CeilToInt(Mathf.Max(0, left))} 秒たつと自動でスタート）", 20, new Color(1, 1, 1, 0.75f));
        }

        void DrawResultPrompt(GameHud hud)
        {
            // リザルトの表は GameHud が描く。ここでは「引き金を引いてね」と送信状態
            int n = versus ? 2 : 1;
            float y = H - 96;
            if (stepTime < ResultMinSeconds)
            {
                hud.Outlined(new Rect(0, y, W, 40), "スコアを記録しています…", 26, Color.white);
            }
            else
            {
                string s = "";
                for (int i = 0; i < n; i++) s += (i > 0 ? "     " : "") + $"{(n > 1 ? $"{i + 1}P " : "")}{NameOf(i)} さん {(confirmed[i] ? "OK!" : "引き金を引いてね")}";
                float p = Pulse(5f);
                hud.Outlined(new Rect(0, y, W, 44), s, 30, Color.Lerp(Color.white, new Color(1f, 0.85f, 0.3f), p));
            }
            string status = Session.SubmitState switch
            {
                GameSession.SubmitStatus.Sending => "サーバーに送信中…",
                GameSession.SubmitStatus.Sent => "スコアをサーバーに送りました",
                GameSession.SubmitStatus.Saved => "スコアはこの端末に保存しました（あとでまとめて送ります）",
                GameSession.SubmitStatus.Rejected => "この回のスコアはサーバーに保存されませんでした（中止された回など）",
                _ => "",
            };
            hud.Outlined(new Rect(0, H - 46, W, 30), status, 18, new Color(1, 1, 1, 0.8f));
            // 展示：サーバーが決めた順位・トロフィー（round_saved）
            var saved = StationMode ? St.LastSaved : null;
            if (saved != null && saved.roundId == playedRoundId && saved.results != null && saved.results.Count > 0)
            {
                string Trophy(string t) => t == "gold" ? "<color=#d4a000>金</color>" : t == "silver" ? "<color=#9a9a9a>銀</color>" : t == "bronze" ? "<color=#a0522d>銅</color>" : "";
                var line = string.Join("    ", saved.results.Take(4).Select(r => $"{r.rank}位 {r.displayName} {(string.IsNullOrEmpty(r.trophy) ? "" : Trophy(r.trophy) + "トロフィー")}"));
                GUI.Label(new Rect(0, H - 136, W, 34), line, new GUIStyle(label) { fontSize = 22, alignment = TextAnchor.MiddleCenter, normal = { textColor = Color.white } });
            }
        }

        void DrawThanks(GameHud hud)
        {
            float pop = Mathf.Min(1f, stepTime * 3f);
            hud.Outlined(new Rect(0, 170, W, 120), "遊んでくれてありがとう!", Mathf.RoundToInt(84 * (0.6f + 0.4f * pop)), new Color(1f, 0.9f, 0.5f));
            for (int i = 0; i < thanks.Count; i++)
            {
                var (id, name, score) = thanks[i];
                hud.Outlined(new Rect(0, 330 + i * 60, W, 56), $"{name} さん  {score} 点", 40, GameView.PlayerColors[Mathf.Clamp(id, 0, 3)]);
            }
            hud.Outlined(new Rect(0, H - 120, W, 40), "またあそびにきてね!", 32, Color.white);
        }
    }
}
