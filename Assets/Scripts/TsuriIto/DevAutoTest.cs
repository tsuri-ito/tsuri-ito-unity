using System;
using System.Linq;
using UnityEngine;

namespace TsuriIto
{
    /// <summary>
    /// 動作確認用。起動引数で動く（ふだんは何もしない）。
    ///   -autotest &lt;dir&gt;   : ひとりプレイを始め、自動で魚を狙って撃ち、数秒ごとに dir へスクリーンショットを保存して終了
    ///   -autohost / -autojoin : 通信のテスト（ホストを作る / 見つけたルームに入る）。-autotest と組み合わせる
    ///   -devtools             : 起動時にデベロッパーツールを開く
    ///   -autoreconnect        : 数秒ごとにドングルへ再接続する（固まらないかの確認）
    ///   -wizard               : 9 秒後にキャリブレーション画面を開く（画面の確認用）
    ///   -shortround           : 1 ラウンドを 10 秒にする（リザルト画面の確認用）
    ///   -nogun                : ドングルを開かない（エディタがドングルを使っている間に試す用）
    ///   -dual                 : ひとりで遊ぶを二丁拳銃で始める（左手でも撃つ）
    ///   -versus               : 通信なしのふたり対戦で始める（ボットが 1P と 2P の両方で撃つ）。開始前に準備画面も撮る
    ///   -fullround            : 30 秒のラウンドを最後まで遊び、各段階（おだやか・ふつう・イワシの大群・マグロ）と結果を撮る
    ///   -attraction           : アトラクションの流れ（タイトル → … → ありがとう → タイトル）を係員のキー操作の代わりに進め、各画面を撮る。-versus と組み合わせるとふたり対戦
    ///   -replay               : ラウンドのあと、タイトルに戻って（撮る）もう一度始める（撮る）。前のゲームの表示が残らないかの確認
    ///   -fakeserver           : 外部サーバーの代わりに仮サーバーを使う（名前を受け取る・結果を送るの確認用）
    /// </summary>
    public class DevAutoTest : MonoBehaviour
    {
        GameSession session;
        string dir;
        float t;
        int shot;
        bool host, join, reconnect, wizard, started;
        int shotFrame;
        bool cutinHooked;
        float cutinAt = -1;
        string cutinName;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        {
            var args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, "-autotest");
            if (i < 0 || i + 1 >= args.Length) return;
            var go = new GameObject("DevAutoTest");
            var d = go.AddComponent<DevAutoTest>();
            d.dir = args[i + 1];
            d.host = args.Contains("-autohost");
            d.join = args.Contains("-autojoin");
            d.reconnect = args.Contains("-autoreconnect");
            d.wizard = args.Contains("-wizard");
            if (args.Contains("-shortround")) Balance.RoundSeconds = 10f;
            if (args.Contains("-devtools")) DevTools.Toggle();
            if (args.Contains("-fakeserver")) TsuriIto.Server.ScoreServer.Current = new TsuriIto.Server.FakeScoreServer();
        }

        void Update()
        {
            if (session == null) { session = FindAnyObjectByType<GameSession>(); if (session == null) return; }
            float prev = t;
            t += Time.unscaledDeltaTime;
            bool At(float s) => prev < s && t >= s;

            bool versus = Environment.GetCommandLineArgs().Contains("-versus");
            if (versus && At(1f)) session.Hud.OpenVersusSetup();
            if (At(2f)) { Capture(versus ? "versus_setup" : "title"); shotFrame = Time.frameCount; }
            if (versus && At(24f)) Capture("result");
            bool replay = Environment.GetCommandLineArgs().Contains("-replay");
            if (replay && At(19.5f)) { Capture("before_title"); }
            if (replay && At(20f)) session.BackToTitle();
            if (replay && At(20.6f)) Capture("title_after_game");
            if (replay && At(21f)) session.StartSolo(false);
            if (replay && At(21.4f)) Capture("replay_start");
            if (wizard && At(9f)) FindAnyObjectByType<CalibrationWizard>()?.Begin();
            if (reconnect && (At(5f) || At(8f) || At(11f) || At(14f)))
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                session.Aim.Receiver.Reconnect();
                Debug.Log($"AutoTest reconnect took {sw.ElapsedMilliseconds} ms -> {session.Aim.Receiver.Status}");
            }
            // 始める（ふたり対戦は、準備画面のスクリーンショットを撮り終えてから。起動直後は 1 フレームで数秒進むことがある）
            bool startNow = Environment.GetCommandLineArgs().Contains("-attraction") ? false : versus ? !started && t >= 3f && shotFrame > 0 && Time.frameCount > shotFrame + 3 : At(2.5f);
            if (startNow) started = true;
            if (startNow)
            {
                session.PlayerName = host ? "HostBot" : join ? "GuestBot" : "SoloBot";
                if (host) session.CreateRoom();
                else if (join) session.SearchRooms();
                else if (versus) { session.PlayerName2 = "ボット2"; session.StartVersus(); }
                else session.StartSolo(System.Environment.GetCommandLineArgs().Contains("-dual"));
            }
            if (join && session.Client != null && session.Client.Joined == null && session.Client.Rooms.Count > 0)
                session.JoinRoom(session.Client.Rooms[0], session.Client.Rooms[0].Code);
            if (host && At(9f)) session.HostStartRound();

            // 一番近い魚を狙って撃つ
            var s = session.State;
            if (s != null && Time.frameCount % 25 == 0 && s.Fish.Count > 0)
            {
                var cam = session.Stage.Cam.transform.position;
                var f = s.Fish.OrderBy(x => Mathf.Abs(x.Pos.x)).First();
                var sp = FishSpecies.Get(f.Species);
                var lead = f.Pos + Vector3.right * f.Dir * sp.Speed * ((f.Pos - cam).magnitude / Balance.NetSpeed);
                var dir = (lead - cam).normalized;
                if (session.Mode == SessionMode.Client) { session.Client.SetAim(dir); session.Client.Fire(); }
                else if (session.Sim != null) { session.Sim.SetAim(0, dir); session.Sim.Fire(0, dir); }
                // ふたり対戦の 2P：2 番目に近い魚を狙う（たまに 1P と同じ魚を取り合う）
                if (session.Versus && session.Sim != null && s.Fish.Count > 0 && Time.frameCount % 50 < 25)
                {
                    var g = s.Fish.OrderBy(x => Mathf.Abs(x.Pos.x)).Skip(s.Fish.Count > 1 && Time.frameCount % 3 != 0 ? 1 : 0).First();
                    var gsp = FishSpecies.Get(g.Species);
                    var glead = g.Pos + Vector3.right * g.Dir * gsp.Speed * ((g.Pos - cam).magnitude / Balance.NetSpeed);
                    session.Sim.Fire(1, (glead - cam).normalized);
                }
                if (session.Dual && session.Sim != null && s.Fish.Count > 1)
                {
                    var g = s.Fish.OrderBy(x => Mathf.Abs(x.Pos.x)).Skip(1).First();
                    session.Sim.Fire(0, (g.Pos - cam).normalized, 1);
                }
            }

            if (Environment.GetCommandLineArgs().Contains("-flowbuttons")) { FlowButtonsTest(prev); return; }
            if (Environment.GetCommandLineArgs().Contains("-attraction")) { AttractionStep(versus); return; }
            bool full = Environment.GetCommandLineArgs().Contains("-fullround");
            if (full)
            {
                // ゲーム開始はおよそ 6〜7 秒（起動の遅れ + カウントダウン 3 秒）。0-5 おだやか / 5-10 ふつう / 10-18 イワシ / 18-30 マグロ
                var shots = new (float at, string name)[] { (10f, "calm"), (14.5f, "normal"), (20f, "storm1"), (23f, "storm2"),
                                                            (28.5f, "finale1"), (33f, "finale2"), (41f, "result") };
                // カットインは、段階が変わった 0.5 秒後に撮る
                if (!cutinHooked && session.View != null)
                {
                    cutinHooked = true;
                    session.View.EventReceived += e => { if (e.Type == GameEventType.StageChange) { cutinAt = t + 0.5f; cutinName = "cutin_" + (RoundStage)e.Species; } };
                }
                if (cutinAt > 0 && t >= cutinAt) { cutinAt = -1; Capture(cutinName); }
                foreach (var (at, name) in shots) if (At(at)) { Capture(name); Debug.Log($"AutoTest {name}: fish={s?.Fish.Count} stage={session.Sim?.Stage} time={s?.TimeLeft:0.0}"); }
                if (t > 42f) Application.Quit();
                return;
            }
            for (int k = 1; k <= 6; k++) if (At(4f + k * 2.5f)) Capture("play" + k);
            if (t > (versus ? 25f : Environment.GetCommandLineArgs().Contains("-replay") ? 22.5f : 21f)) Application.Quit();
        }

        /// <summary>
        /// -flowbuttons: タイトルと「じゅんび中」のボタンを試す。
        /// 切り替え（クライアント完結 → サーバー）→ じゅんび中へ → 切り替え → もどる → タイトル。各所で撮って、状態をログに出す
        /// </summary>
        void FlowButtonsTest(float prev)
        {
            bool At(float s) => prev < s && t >= s;
            var flow = AttractionFlow.I;
            if (flow == null) return;
            void Log(string what) => Debug.Log($"AutoTest buttons: {what} -> step={flow.Current} clientOnly={flow.DebugClientOnly} server={TsuriIto.Server.ScoreServer.Current.Name}");
            if (At(3f)) { Log("start"); Capture("btn_title_start"); }
            if (At(4f)) { flow.DebugToggleClientOnly(); Log("toggle1"); }
            if (At(5f)) Capture("btn_title_toggled1");
            if (At(6f)) { flow.DebugToggleClientOnly(); Log("toggle2"); }
            if (At(7f)) Capture("btn_title_toggled2");
            if (At(8f)) { flow.DebugNext(); }
            if (At(9f)) { Log("server"); Capture("btn_server"); }
            if (At(10f)) { flow.DebugBack(); Log("back"); }
            if (At(11f)) { Log("after back"); Capture("btn_after_back"); }
            if (At(12f)) { flow.DebugNext(); }
            if (At(13f)) { Log("server again"); }
            if (At(13.5f)) { flow.DebugToggleClientOnly(); Log("toggle on server"); }
            if (At(14.5f)) { Capture("btn_server_toggled"); flow.DebugToggleClientOnly(); Log("toggle back"); }
            if (t > 16f) Application.Quit();
        }

        /// <summary>アトラクションの流れを、係員がキーを押す代わりに進める</summary>
        void AttractionStep(bool versus)
        {
            var flow = AttractionFlow.I;
            if (flow == null) return;
            if (flow.Current != lastFlowStep) { lastFlowStep = flow.Current; stepAt = t; shotTaken = false; explainPressed = false; Debug.Log($"AutoTest flow: {flow.Current} at {t:0.0}s"); }
            float inStep = t - stepAt;
            // 各画面で 0.9 秒たったら撮り、1.3 秒たったら進める（ゲーム・リザルト・ありがとうは自分で進む / 待つ）
            if (!shotTaken && inStep > (flow.Current == AttractionFlow.Step.Result ? 6.5f : 0.9f) && flow.Current != AttractionFlow.Step.Game) { shotTaken = true; Capture("flow_" + flow.Current + (titleRound > 0 && flow.Current == AttractionFlow.Step.Title ? "_again" : "")); }
            switch (flow.Current)
            {
                case AttractionFlow.Step.Title:
                    if (titleRound > 0 && inStep > 1.2f) Application.Quit();   // 2 周目のタイトルまで来たら終わり
                    if (inStep > 1.3f && titleRound == 0) { titleRound++; flow.DebugNext(); }
                    break;
                case AttractionFlow.Step.Mode: if (inStep > 1.3f) flow.DebugNext(versus ? 1 : 0); break;
                case AttractionFlow.Step.SoloStyle: if (inStep > 1.3f) flow.DebugNext(Environment.GetCommandLineArgs().Contains("-dual") ? 1 : 0); break;
                case AttractionFlow.Step.Calib1:
                case AttractionFlow.Step.Calib2:
                case AttractionFlow.Step.Explain:
                    // 展示のテスト（-station-config）では 1 回だけ押して、係の「開始」（round_started）を待つ
                    if (inStep > (flow.Current == AttractionFlow.Step.Explain ? 2.5f : 1.3f) && (!stationTest || !explainPressed)) { flow.DebugNext(); explainPressed = true; }
                    if (stationTest && inStep > 4f && !waitShot) { waitShot = true; Capture("flow_Explain_waiting"); }
                    break;
                case AttractionFlow.Step.Game: if (inStep > 9f && inStep - Time.unscaledDeltaTime <= 9f) Capture("flow_Game"); break;
                case AttractionFlow.Step.Result: if (inStep > 7f) flow.DebugNext(); break;   // 引き金の代わり（最低 3 秒は待つ）
            }
            if (t > 60f) Application.Quit();
        }
        bool stationTest => Environment.GetCommandLineArgs().Contains("-station-config");
        bool explainPressed, waitShot;
        AttractionFlow.Step lastFlowStep = (AttractionFlow.Step)(-1);
        float stepAt;
        bool shotTaken;
        int titleRound;

        void Capture(string name)
        {
            var path = System.IO.Path.Combine(dir, $"{++shot:00}_{(host ? "host" : join ? "guest" : "solo")}_{name}.png");
            ScreenCapture.CaptureScreenshot(path);
            Debug.Log("AutoTest screenshot: " + path);
        }
    }
}
