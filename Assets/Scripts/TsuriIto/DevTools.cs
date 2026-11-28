using GunController;
using UnityEngine;
using UnityEngine.InputSystem;

namespace TsuriIto
{
    /// <summary>
    /// デベロッパーツール（F1 で開閉）。
    /// 画面の手前に銃のモデルを出し、手元のマグロ銃と同じように動くか（回転の軸が合っているか）を確かめる。
    /// モデルはゲームが照準に使っている姿勢（AimInput.GunPose）そのもので回す。
    /// つまり「モデルが手元の銃とまったく同じに動く」＝ 照準も正しく動く。
    /// 合っていなければ「キャリブレーション」（画面の的を 3 つ狙うだけ）で直す。
    /// </summary>
    public class DevTools : MonoBehaviour
    {
        public static bool IsOpen { get; private set; }
        public GameSession Session;

        enum View { Behind, Side, Top }
        View view = View.Behind;

        Transform stage, gunModel;
        Renderer trigger, calib, ledRed, ledGreen;
        GUIStyle panel, text, head, big, small, btn, bigBtn, warn;
        Texture2D bg;
        Vector2 scroll;
        bool showDetail;
        CalibrationWizard wizard;

        // ---- 軸の修正モード（上下・左右・ひねりが入れ替わっている / 逆のとき）
        static readonly string[] FixSteps =
        {
            "銃を画面の正面に向けて、まっすぐ持って止める",
            "銃口だけを上へ 45° くらい上げて止める（ひねらない・左右に振らない）",
            "正面に戻してから、銃口を右へ 45° くらい向けて止める（高さはそのまま）",
            "正面に戻してから、右へ 45° くらいひねって止める（時計回り。銃口は正面のまま）",
        };
        int fixStep = -1;   // -1 = 修正モードではない
        AimInput fixTarget;
        readonly Quaternion[] fixRaw = new Quaternion[4], fixShown = new Quaternion[4];
        const int FixBuffer = 15;
        readonly Quaternion[] fixHist = new Quaternion[FixBuffer];
        int fixHistCount, fixHistHead;
        string fixMessage, fixWarning;
        float fixWarningTimer;
        bool fixSubscribed;

        // ---- 初期値（0,0,0）と回り続けの補正
        const int ZHist = 90;                 // 動きの速さを見るための、ここ 1.5 秒くらいの姿勢
        readonly Quaternion[] zq = new Quaternion[ZHist];
        readonly float[] zt = new float[ZHist];
        int zCount, zHead;
        AimInput zAim;
        const float DriftSeconds = 5f;
        bool driftMeasuring;
        float driftStart;
        readonly Quaternion[] dq = new Quaternion[2000];
        readonly float[] dt = new float[2000];
        int dCount;
        string zeroMessage;

        // カメラから見たモデルの位置（パネルの右側、手前）
        static readonly Vector3 StagePos = new Vector3(0.62f, -0.1f, 2.1f);

        public static void Toggle()
        {
            IsOpen = !IsOpen;
            if (!IsOpen && CalibrationWizard.Active) FindAnyObjectByType<CalibrationWizard>()?.Cancel();
            if (!IsOpen) FindAnyObjectByType<DevTools>()?.CancelAxisFix();
        }

        // ---------------------------------------------------------------- 軸の修正モード
        public void BeginAxisFix()
        {
            fixTarget = Session.DevAim;
            fixStep = 0; fixHistCount = 0; fixMessage = null; fixWarning = null;
        }

        public void CancelAxisFix() { fixStep = -1; }

        void UpdateAxisFix(Keyboard kb)
        {
            fixWarningTimer -= Time.deltaTime;
            if (fixStep < 0) return;
            if (!fixTarget.UsingGun) { CancelAxisFix(); fixMessage = "<color=#f97>銃がつながっていません</color>"; return; }
            fixHist[fixHistHead] = fixTarget.CompensatedRaw;
            fixHistHead = (fixHistHead + 1) % FixBuffer;
            fixHistCount = Mathf.Min(fixHistCount + 1, FixBuffer);
            if (kb != null && (kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame)) FixCapture();
            if (kb != null && kb.escapeKey.wasPressedThisFrame) CancelAxisFix();
        }

        Quaternion FixLatest => fixHist[(fixHistHead + FixBuffer - 1) % FixBuffer];

        /// <summary>この 15 サンプルでどれだけ動いたか（度）</summary>
        float FixMotion()
        {
            float max = 0;
            for (int i = 0; i < fixHistCount; i++) max = Mathf.Max(max, Quaternion.Angle(fixHist[i], FixLatest));
            return max;
        }

        void FixCapture()
        {
            if (fixStep < 0 || fixHistCount < FixBuffer) return;
            if (FixMotion() > 2.5f) { fixWarning = "動いています。止めてから記録してください"; fixWarningTimer = 2.5f; return; }
            fixRaw[fixStep] = FixLatest;
            fixShown[fixStep] = fixTarget.PoseWithoutAxisFix ?? Quaternion.identity;
            fixWarning = null;
            fixTarget.LedBlink(1);
            if (++fixStep < FixSteps.Length) return;

            CancelAxisFix();
            var (fix, err, report) = GunAxisFix.Solve(fixRaw, fixShown);
            string r = report != null ? "\n<size=15>" + report + "</size>" : "";
            if (fix == null) { fixMessage = "<color=#f97>失敗: " + err + "</color>" + r; return; }
            fixTarget.SetAxisFix(fix);   // 保存して、今の向きを正面にする
            fixTarget.LedBlink(3);
            fixMessage = $"<color=#7f7>軸を直しました（一致度 {fix.Quality:0.00}）。保存しました。</color>" + r +
                         "\n銃を動かして、上下・左右・ひねりの数字とモデルが合っているか確かめてください";
            Session.Hud.Toast("軸を直しました!");
        }

        // ---------------------------------------------------------------- 初期値（0,0,0）と回り続けの補正
        void UpdateZero()
        {
            var aim = Session != null ? Session.DevAim : null;
            if (aim != zAim) { zAim = aim; zCount = 0; driftMeasuring = false; }
            if (aim == null || !aim.UsingGun || !aim.Receiver.IsConnected(aim.GunId)) { zCount = 0; driftMeasuring = false; return; }
            float now = Time.realtimeSinceStartup;
            zq[zHead] = aim.CompensatedRaw; zt[zHead] = now;
            zHead = (zHead + 1) % ZHist; zCount = Mathf.Min(zCount + 1, ZHist);

            if (!driftMeasuring) return;
            // 補正をかける前の生の値で測る（測り直したときに、前の補正と混ざらないように）
            if (dCount < dq.Length) { dq[dCount] = aim.Receiver.GetGun(aim.GunId).RawQuat; dt[dCount] = now; dCount++; }
            if (now - driftStart < DriftSeconds) return;
            driftMeasuring = false;
            var (rate, err) = GunZero.MeasureDrift(dq, dt, dCount);
            if (err != null) { zeroMessage = "<color=#f97>" + err + "</color>"; return; }
            aim.SetDrift(rate, true);
            zeroMessage = $"<color=#7f7>回り続けの補正を保存しました（{rate.magnitude:0.000}°/秒）</color>" +
                          (aim.Zero.HasPose ? "" : "\n次に、銃を画面の正面に向けて「初期値を確定」を押してください");
        }

        Quaternion ZLatest => zq[(zHead + ZHist - 1) % ZHist];

        /// <summary>ここ 1 秒くらいの回転の速さ（°/秒）。止めているのに 0 にならなければ回り続けている</summary>
        float ZSpeed()
        {
            if (zCount < 10) return 0;
            int oldest = (zHead + ZHist - zCount) % ZHist;
            float span = zt[(zHead + ZHist - 1) % ZHist] - zt[oldest];
            return span > 0.2f ? Quaternion.Angle(zq[oldest], ZLatest) / span : 0;
        }

        /// <summary>ここ 0.25 秒くらいでどれだけ動いたか（度）</summary>
        float ZMotion()
        {
            float max = 0;
            for (int i = 0; i < Mathf.Min(zCount, 15); i++) max = Mathf.Max(max, Quaternion.Angle(zq[(zHead + ZHist - 1 - i) % ZHist], ZLatest));
            return max;
        }

        void DrawZero(AimInput aim, bool connected)
        {
            GUILayout.Space(10);
            GUILayout.Label("<b>初期値（0,0,0）と回り続けの補正</b>", text);
            GUILayout.Label("止めているのに照準が回り続けるときは ①銃を机に置いて「回り続けを測る」 ②銃を画面の正面に向けて「初期値を確定」", small);
            if (connected) GUILayout.Label($"今の回転の速さ {ZSpeed():0.00}°/秒（止めていて 0.05 より大きければ回り続けている）", small);

            GUILayout.BeginHorizontal();
            GUI.enabled = connected && !driftMeasuring;
            if (GUILayout.Button("初期値を確定（今の向き = 0,0,0）", btn))
            {
                if (zCount < 15 || ZMotion() > 2.5f) zeroMessage = "<color=#f97>動いています。銃を止めてから押してください</color>";
                else { aim.SetZeroNow(); zeroMessage = "<color=#7f7>初期値を保存しました。今の向きが 上下 0・左右 0・ひねり 0 です</color>"; Session.Hud.Toast("初期値を確定しました"); }
            }
            GUI.enabled = true;
            if (aim.Zero.HasPose && GUILayout.Button("消す", btn, GUILayout.Width(80))) { aim.ClearZeroPose(); aim.Recenter(); zeroMessage = null; }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUI.enabled = connected;
            if (driftMeasuring)
            {
                float left = DriftSeconds - (Time.realtimeSinceStartup - driftStart);
                if (GUILayout.Button($"測っています… あと {Mathf.Max(0, left):0} 秒（触らない） / やめる", btn)) driftMeasuring = false;
            }
            else if (GUILayout.Button($"回り続けを測る（置いたまま {DriftSeconds:0} 秒）", btn))
            {
                driftMeasuring = true; driftStart = Time.realtimeSinceStartup; dCount = 0; zeroMessage = null;
            }
            GUI.enabled = true;
            if (aim.Zero.HasDrift && !driftMeasuring && GUILayout.Button("消す", btn, GUILayout.Width(80))) { aim.SetDrift(Vector3.zero, false); zeroMessage = null; }
            GUILayout.EndHorizontal();

            string poseState = aim.Zero.HasPose ? "<color=#7f7>初期値: 確定済み</color>" : "初期値: なし";
            string driftState = aim.Zero.HasDrift ? $"<color=#7f7>回り続けの補正: {aim.Zero.DriftDegPerSec.magnitude:0.000}°/秒</color>" : "回り続けの補正: なし";
            GUILayout.Label(poseState + "    " + driftState, small);
            if (zeroMessage != null) GUILayout.Label(zeroMessage, text);
        }

        void DrawAxisFix(AimInput aim, bool connected)
        {
            GUILayout.Space(10);
            if (fixStep >= 0)
            {
                GUILayout.Label($"<color=#fd5><b>軸の修正 {fixStep + 1} / {FixSteps.Length}</b></color>", head);
                GUILayout.Label("<b>" + FixSteps[fixStep] + "</b>", text);
                if (fixStep > 0 && fixHistCount > 0)
                    GUILayout.Label($"正面からの回転 {Quaternion.Angle(fixRaw[0], FixLatest):0}°", big);
                bool moving = FixMotion() > 2.5f;
                GUILayout.Label(moving ? "<color=#f97>● 動いています</color>" : "<color=#7f7>● 止まっています</color>", text);
                if (fixWarningTimer > 0 && fixWarning != null) GUILayout.Label(fixWarning, warn);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("記録（引き金 / Enter）", btn)) FixCapture();
                if (GUILayout.Button("やめる (Esc)", btn, GUILayout.Width(150))) CancelAxisFix();
                GUILayout.EndHorizontal();
                return;
            }
            GUILayout.Label("上下・左右・ひねりが<b>入れ替わる・逆になる</b>ときは↓（4 つの動きを記録して軸を付け替える）", text);
            GUI.enabled = connected;
            if (GUILayout.Button("軸の修正モード", btn)) BeginAxisFix();
            GUI.enabled = true;
            if (aim.AxisFix != null)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label($"<color=#7f7>軸の修正を使用中</color>（一致度 {aim.AxisFix.Quality:0.00}）", text);
                if (GUILayout.Button("消す", btn, GUILayout.Width(90))) { aim.SetAxisFix(null); aim.Recenter(); fixMessage = null; }
                GUILayout.EndHorizontal();
            }
            if (fixMessage != null) GUILayout.Label(fixMessage, text);
        }

        void Update()
        {
            var kb = Keyboard.current;
            if (kb != null && kb.f1Key.wasPressedThisFrame) Toggle();
            if (stage == null) Build();
            if (wizard == null) { wizard = gameObject.AddComponent<CalibrationWizard>(); wizard.Session = Session; }
            if (!fixSubscribed && Session != null && Session.Aim != null && Session.Aim2 != null)
            {
                Session.Aim.TriggerPressed += () => { if (fixStep >= 0 && fixTarget == Session.Aim) FixCapture(); };
                Session.Aim2.TriggerPressed += () => { if (fixStep >= 0 && fixTarget == Session.Aim2) FixCapture(); };
                fixSubscribed = true;
            }
            UpdateAxisFix(kb);
            UpdateZero();
            stage.gameObject.SetActive(IsOpen);
            if (!IsOpen) return;

            var cam = Session.Stage.Cam.transform;
            // キャリブレーション中は的の邪魔にならないよう、モデルを画面の右下に寄せる
            var pos = CalibrationWizard.Active ? new Vector3(0.95f, -0.45f, 2.1f) : StagePos;
            stage.position = cam.position + cam.rotation * pos;
            stage.rotation = cam.rotation * ViewRotation();

            var aim = Session.DevAim;
            gunModel.localRotation = aim.GunPose ?? Quaternion.Euler(0, Mathf.Sin(Time.time) * 20f, 0);   // 未接続なら首振りデモ

            var rx = aim.Receiver;
            bool connected = aim.UsingGun && rx.IsConnected(aim.GunId);
            var g = connected ? rx.GetGun(aim.GunId) : default;
            SetColor(trigger, connected && g.Trigger ? Color.yellow : new Color(0.8f, 0.1f, 0.1f));
            SetColor(calib, connected && g.Calib ? Color.yellow : new Color(0.2f, 0.4f, 0.9f));
            bool ledOn = connected && g.LedMode != GunLedMode.Off;
            SetColor(ledRed, ledOn ? new Color(1f, 0.2f, 0.2f) : new Color(0.3f, 0.1f, 0.1f));
            SetColor(ledGreen, ledOn ? new Color(0.2f, 1f, 0.3f) : new Color(0.1f, 0.3f, 0.1f));
        }

        Quaternion ViewRotation() => view switch
        {
            View.Side => Quaternion.Euler(0, 90f, 0),    // 右横から見る（銃口が画面の右を向く）
            View.Top => Quaternion.Euler(-90f, 0, 0),    // 真上から見る（銃口が画面の上を向く）
            _ => Quaternion.identity,                     // 後ろから見る（手に持っているのと同じ向き）
        };

        static Quaternion? DisplayPose(AimInput aim) => aim.GunPose;

        // ---------------------------------------------------------------- モデル
        void Build()
        {
            stage = new GameObject("DevTools_GunStage").transform;
            stage.SetParent(transform, false);

            // 世界の軸（固定）：X 赤 = 右、Y 緑 = 上、Z 青 = 画面の奥（正面）
            var world = new GameObject("WorldAxes").transform;
            world.SetParent(stage, false);
            Bar(world, Vector3.right, 0.5f, new Color(1f, 0.3f, 0.3f, 1f), 0.008f);
            Bar(world, Vector3.up, 0.5f, new Color(0.3f, 1f, 0.3f, 1f), 0.008f);
            Bar(world, Vector3.forward, 0.5f, new Color(0.3f, 0.5f, 1f, 1f), 0.008f);

            gunModel = new GameObject("GunModel").transform;
            gunModel.SetParent(stage, false);
            var navy = new Color(0.15f, 0.22f, 0.45f);
            // マグロの胴体（銃口 = +Z）
            Part(PrimitiveType.Sphere, gunModel, new Vector3(0, 0.02f, 0), new Vector3(0.20f, 0.24f, 0.62f), navy);
            Part(PrimitiveType.Sphere, gunModel, new Vector3(0, -0.04f, 0.02f), new Vector3(0.16f, 0.14f, 0.5f), new Color(0.8f, 0.82f, 0.88f));   // お腹
            // 尾びれ（後ろ）
            Part(PrimitiveType.Cube, gunModel, new Vector3(0, 0.02f, -0.36f), new Vector3(0.02f, 0.26f, 0.08f), new Color(1f, 0.82f, 0.2f), Quaternion.Euler(0, 0, 0));
            // 背びれ（上）
            Part(PrimitiveType.Cube, gunModel, new Vector3(0, 0.15f, -0.02f), new Vector3(0.015f, 0.1f, 0.14f), new Color(1f, 0.82f, 0.2f), Quaternion.Euler(-25, 0, 0));
            // 銃口（前）
            Part(PrimitiveType.Cylinder, gunModel, new Vector3(0, 0.02f, 0.34f), new Vector3(0.07f, 0.06f, 0.07f), new Color(0.3f, 0.3f, 0.32f), Quaternion.Euler(90, 0, 0));
            // 目（右側だけ。左右の取り違いに気づけるように）
            Part(PrimitiveType.Sphere, gunModel, new Vector3(0.085f, 0.06f, 0.2f), Vector3.one * 0.04f, Color.white);
            // 持ち手（下）とトリガー
            Part(PrimitiveType.Cube, gunModel, new Vector3(0, -0.2f, -0.06f), new Vector3(0.07f, 0.26f, 0.1f), new Color(0.45f, 0.3f, 0.18f), Quaternion.Euler(-15, 0, 0));
            trigger = Part(PrimitiveType.Cube, gunModel, new Vector3(0, -0.13f, 0.04f), new Vector3(0.025f, 0.07f, 0.025f), Color.red);
            // キャリブボタン（右側面）と LED（上）
            calib = Part(PrimitiveType.Cube, gunModel, new Vector3(0.1f, 0f, -0.1f), new Vector3(0.02f, 0.04f, 0.04f), Color.blue);
            ledRed = Part(PrimitiveType.Sphere, gunModel, new Vector3(-0.03f, 0.13f, 0.12f), Vector3.one * 0.03f, Color.red);
            ledGreen = Part(PrimitiveType.Sphere, gunModel, new Vector3(0.03f, 0.13f, 0.12f), Vector3.one * 0.03f, Color.green);
            // 銃の軸（いっしょに回る）：銃口 = 青、上 = 緑、右 = 赤
            Bar(gunModel, Vector3.forward, 0.75f, new Color(0.3f, 0.5f, 1f), 0.016f);
            Bar(gunModel, Vector3.up, 0.32f, new Color(0.3f, 1f, 0.3f), 0.016f);
            Bar(gunModel, Vector3.right, 0.32f, new Color(1f, 0.3f, 0.3f), 0.016f);
        }

        static Renderer Part(PrimitiveType type, Transform parent, Vector3 pos, Vector3 scale, Color color, Quaternion? rot = null)
        {
            var go = GameObject.CreatePrimitive(type);
            Destroy(go.GetComponent<Collider>());
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localScale = scale;
            go.transform.localRotation = rot ?? Quaternion.identity;
            var r = go.GetComponent<Renderer>();
            if (devShader == null) devShader = Shader.Find("TsuriIto/DevLit");
            r.material = new Material(devShader) { color = color };   // URP の標準マテリアルはビルドで消えることがあるので使わない
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            return r;
        }

        static void Bar(Transform parent, Vector3 dir, float length, Color color, float width)
        {
            var r = Part(PrimitiveType.Cube, parent, dir * length * 0.5f, Vector3.one * width, color, Quaternion.FromToRotation(Vector3.forward, dir));
            r.transform.localScale = new Vector3(width, width, length);
            r.transform.localRotation = Quaternion.FromToRotation(Vector3.forward, dir);
            // 先端に玉
            Part(PrimitiveType.Sphere, parent, dir * length, Vector3.one * width * 2.5f, color);
        }

        static Shader devShader;

        static void SetColor(Renderer r, Color c) { if (r != null && r.material.color != c) r.material.color = c; }


        // ---------------------------------------------------------------- パネル（720 の高さ基準で拡大して描く）
        const float PanelW = 530f;

        void Styles()
        {
            if (panel != null) return;
            bg = new Texture2D(1, 1); bg.SetPixel(0, 0, new Color(0.08f, 0.1f, 0.14f, 0.9f)); bg.Apply();
            panel = new GUIStyle { normal = { background = bg }, padding = new RectOffset(16, 16, 12, 12) };
            text = new GUIStyle { fontSize = 19, normal = { textColor = new Color(0.92f, 0.94f, 0.97f) }, richText = true, wordWrap = true };
            small = new GUIStyle(text) { fontSize = 16, normal = { textColor = new Color(0.7f, 0.74f, 0.8f) } };
            head = new GUIStyle(text) { fontSize = 22, fontStyle = FontStyle.Bold };
            big = new GUIStyle(text) { fontSize = 24, fontStyle = FontStyle.Bold, wordWrap = false };
            warn = new GUIStyle(text) { normal = { textColor = new Color(1f, 0.55f, 0.45f) } };
            btn = new GUIStyle(GUI.skin.button) { fontSize = 18, fixedHeight = 40 };
            bigBtn = new GUIStyle(GUI.skin.button) { fontSize = 22, fontStyle = FontStyle.Bold, fixedHeight = 58 };
        }

        void OnGUI()
        {
            if (!IsOpen || CalibrationWizard.Active) return;
            Styles();
            GUI.depth = -10;
            float s = Screen.height / 720f;
            GUI.matrix = Matrix4x4.Scale(new Vector3(s, s, 1));
            var aim = Session.DevAim;
            var rx = aim.Receiver;

            GUILayout.BeginArea(new Rect(10, 10, PanelW, 700), panel);
            scroll = GUILayout.BeginScrollView(scroll, false, true, GUIStyle.none, GUI.skin.verticalScrollbar);   // 縦だけスクロール（幅は変えない）

            GUILayout.BeginHorizontal();
            GUILayout.Label("デベロッパーツール", head);
            if (GUILayout.Button("閉じる (F1)", btn, GUILayout.Width(130))) Toggle();
            GUILayout.EndHorizontal();

            // ---- 調整する銃（二丁拳銃用に、左手の銃も選べる）
            GUILayout.BeginHorizontal();
            GUILayout.Label("調整する銃:", text, GUILayout.Width(130));
            if (GUILayout.Toggle(!Session.DevTargetsSecond, " 1丁目（右手・1P）", btn)) Session.DevTargetsSecond = false;
            if (GUILayout.Toggle(Session.DevTargetsSecond, " 2丁目（左手・2P）", btn)) Session.DevTargetsSecond = true;
            GUILayout.EndHorizontal();

            // ---- 接続
            bool connected = aim.UsingGun && rx.IsConnected(aim.GunId);
            GUILayout.BeginHorizontal();
            if (aim.UsingGun)
            {
                var g = rx.GetGun(aim.GunId);
                GUILayout.Label(connected ? $"<color=#7f7>●</color> {g.BoardName} 接続中  {rx.PacketsPerSecond}/秒  IMU {(g.ImuOk ? "OK" : "<color=#f77>NG</color>")}"
                                          : "<color=#f77>●</color> 銃からデータが来ていません", text);
            }
            else if (!rx.IsFake && aim.VisibleGunCount > 0)
                GUILayout.Label($"<color=#fd5>●</color> 銃が {aim.VisibleGunCount} 丁見えています。どれが自分の銃か選んでください", text);
            else GUILayout.Label("<color=#f97>●</color> ドングルなし（マウス操作）", text);
            if (GUILayout.Button("再接続", btn, GUILayout.Width(100))) rx.Reconnect();
            GUILayout.EndHorizontal();

            // ---- 自分の銃（近くの友だちの銃と混ざらないよう、MAC で覚える）
            if (!rx.IsFake)
            {
                GUILayout.BeginHorizontal();
                if (aim.Picking)
                {
                    GUILayout.Label("<color=#fd5><b>自分の銃の引き金を引いてください</b></color>", text);
                    if (GUILayout.Button("やめる", btn, GUILayout.Width(100))) aim.CancelPicking();
                }
                else
                {
                    string mine = string.IsNullOrEmpty(aim.BoundMac) ? "未登録" : GunReceiver.BoardNameOf(aim.BoundMac);
                    GUILayout.Label($"自分の銃: {mine}  （見えている銃 {aim.VisibleGunCount} 丁）", text);
                    if (GUILayout.Button("銃を選ぶ", btn, GUILayout.Width(110))) aim.StartPicking();
                    if (!string.IsNullOrEmpty(aim.BoundMac) && GUILayout.Button("忘れる", btn, GUILayout.Width(90))) aim.ForgetGun();
                }
                GUILayout.EndHorizontal();
                // 引き金が反応しない銃でも選べるよう、見えている銃をボタンで並べる
                var ids = aim.PickableGunIds();
                if (ids.Count > 0 && (aim.Picking || !aim.UsingGun || ids.Count > 1))
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label("クリックで選ぶ:", text, GUILayout.Width(120));
                    foreach (int id in ids)
                    {
                        string name = rx.GetGun(id).BoardName;
                        bool isMine = aim.UsingGun && aim.GunId == id;
                        if (GUILayout.Button(isMine ? $"{name}（使用中）" : $"{name} を使う", btn, GUILayout.Width(190)) && !isMine) aim.PickByClick(id);
                    }
                    GUILayout.EndHorizontal();
                }
            }

            // ---- サーバーの送信待ち（送れなかった結果）
            int outbox = TsuriIto.Server.ScoreOutbox.Count;
            if (outbox > 0)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label($"送信待ちの結果 {outbox} 件（{TsuriIto.Server.ScoreServer.Current.Name}）", small);
                if (GUILayout.Button("一括送信", btn, GUILayout.Width(110)))
                    TsuriIto.Server.ScoreOutbox.ResendAll(TsuriIto.Server.ScoreServer.Current, (ok, ng) => Session.Hud.Toast($"一括送信: 送れた {ok} 件 / 残り {ng} 件"));
                GUILayout.EndHorizontal();
            }

            // ---- キャリブレーション
            GUILayout.Space(10);
            GUILayout.Label("右のモデルが、手元の銃と<b>同じ向き・同じ回り方</b>をすれば OK。ずれていたら↓", text);
            GUI.enabled = connected;
            if (GUILayout.Button("キャリブレーション（的を 3 つ狙うだけ）", bigBtn)) wizard.Begin();
            GUI.enabled = true;
            if (wizard.ResultMessage != null) GUILayout.Label(wizard.ResultMessage, text);
            else if (aim.AxisFix != null) GUILayout.Label("<color=#7f7>軸の修正モードの結果を使用中</color>（キャリブレーションすると、そちらに切り替わります）", text);
            else if (aim.PoseCalib != null) GUILayout.Label($"<color=#7f7>キャリブレーション済み</color>（一致度 {aim.PoseCalib.Quality:0.00}）", text);
            else GUILayout.Label("まだキャリブレーションしていません（従来の軸設定を使用中）", small);

            DrawAxisFix(aim, connected);
            DrawZero(aim, connected);

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("正面リセット (R)", btn)) aim.Recenter();
            if (GUILayout.Button("LED を光らせる", btn)) aim.LedBlink(2);
            GUILayout.EndHorizontal();

            // ---- 角度
            GUILayout.Space(10);
            if (aim.GunPose is Quaternion pose)
            {
                Vector3 d = pose * Vector3.forward;
                float pitch = Mathf.Asin(Mathf.Clamp(d.y, -1, 1)) * Mathf.Rad2Deg;
                float yaw = Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg;
                float roll = -Vector3.SignedAngle(Vector3.ProjectOnPlane(Vector3.up, d), Vector3.ProjectOnPlane(pose * Vector3.up, d), d);
                GUILayout.Label($"上下 {pitch:+0;-0}°  左右 {yaw:+0;-0}°  ひねり {roll:+0;-0}°", big);
                GUILayout.Label("上に向けると上下が＋、右に向けると左右が＋、右にひねるとひねりが＋になれば正しい", small);
            }

            // ---- 見え方・感度
            GUILayout.Space(10);
            GUILayout.BeginHorizontal();
            GUILayout.Label("モデル", text, GUILayout.Width(70));
            if (GUILayout.Toggle(view == View.Behind, "後ろから", btn)) view = View.Behind;
            if (GUILayout.Toggle(view == View.Side, "右横から", btn)) view = View.Side;
            if (GUILayout.Toggle(view == View.Top, "上から", btn)) view = View.Top;
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label($"感度 ×{aim.sensitivity:0.0}", text, GUILayout.Width(110));
            float sens = Mathf.Round(GUILayout.HorizontalSlider(aim.sensitivity, 0.5f, 3f, GUILayout.Height(30)) * 10f) / 10f;
            if (!Mathf.Approximately(sens, aim.sensitivity)) { aim.sensitivity = sens; aim.SaveCalibration(); }
            GUILayout.EndHorizontal();
            GUILayout.Label("太い軸 = 銃（青 銃口 / 緑 上 / 赤 右）、白い目は銃の右側", small);

            // ---- 詳細
            GUILayout.Space(10);
            showDetail = GUILayout.Toggle(showDetail, showDetail ? "▼ 詳細を閉じる" : "▶ 詳細（生データ・手動の軸設定）", btn);
            if (showDetail) DrawDetail(aim, rx);

            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        void DrawDetail(AimInput aim, GunReceiver rx)
        {
            GUILayout.Label(rx.Status, small);
            if (aim.UsingGun)
            {
                var g = rx.GetGun(aim.GunId);
                var q = g.RawQuat;
                GUILayout.Label($"欠落 {rx.LostPackets}  チェックサム誤り {rx.ChecksumErrors}  トリガー {(g.Trigger ? "押" : "-")}  キャリブ {(g.Calib ? "押" : "-")}  LED {g.LedMode}", small);
                GUILayout.Label($"クォータニオン w {q.w:+0.00;-0.00} x {q.x:+0.00;-0.00} y {q.y:+0.00;-0.00} z {q.z:+0.00;-0.00}", small);
                GUILayout.Label($"加速度 {g.RawAccel}" + (aim.Zero.HasPose ? $"   初期値からの差 {g.RawAccel - Vector3Int.RoundToInt(aim.Zero.Accel0)}" : ""), small);
            }
            if (aim.AxisFix != null) GUILayout.Label("軸の修正モードを使用中は、キャリブレーションも下の手動の軸設定も使われません", warn);
            if (aim.PoseCalib != null)
            {
                GUILayout.Label("キャリブレーション中は、下の手動の軸設定は使われません", warn);
                if (GUILayout.Button("キャリブレーションを消す（手動設定に戻す）", btn)) aim.SetPoseCalibration(null);
            }
            GUILayout.Label("手動の軸設定（センサー → Unity）", text);
            AxisRow("X（上下）", ref rx.unityX);
            AxisRow("Y（左右）", ref rx.unityY);
            AxisRow("Z（ひねり）", ref rx.unityZ);
            if (!AxesValid(rx)) GUILayout.Label("同じセンサー軸が 2 回使われています", warn);
            GUILayout.BeginHorizontal();
            GUILayout.Label($"銃口の軸 {AxisName(aim.barrelAxis)}", text, GUILayout.Width(200));
            if (GUILayout.Button("切り替え", btn)) aim.barrelAxis = NextBarrel(aim.barrelAxis);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            aim.invertYaw = GUILayout.Toggle(aim.invertYaw, " 左右反転", GUILayout.Width(140));
            aim.invertPitch = GUILayout.Toggle(aim.invertPitch, " 上下反転");
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("手動設定を保存", btn)) { aim.SaveCalibration(); Session.Hud.Toast("軸の設定を保存しました"); }
            if (GUILayout.Button("確定値に戻す", btn)) { aim.ResetCalibration(); aim.Recenter(); }
            GUILayout.EndHorizontal();
        }

        void AxisRow(string label, ref SensorAxis axis)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, text, GUILayout.Width(130));
            if (GUILayout.Button("◀", btn, GUILayout.Width(44))) axis = (SensorAxis)(((int)axis + 5) % 6);
            GUILayout.Label($"<b>{AxisLabel(axis)}</b>", text, GUILayout.Width(70));
            if (GUILayout.Button("▶", btn, GUILayout.Width(44))) axis = (SensorAxis)(((int)axis + 1) % 6);
            if (GUILayout.Button("符号", btn, GUILayout.Width(70))) axis = (SensorAxis)((int)axis ^ 1);
            GUILayout.EndHorizontal();
        }

        static string AxisLabel(SensorAxis a) => a switch
        {
            SensorAxis.PlusX => "+X", SensorAxis.MinusX => "-X", SensorAxis.PlusY => "+Y",
            SensorAxis.MinusY => "-Y", SensorAxis.PlusZ => "+Z", _ => "-Z",
        };

        static bool AxesValid(GunReceiver rx)
        {
            int a = (int)rx.unityX / 2, b = (int)rx.unityY / 2, c = (int)rx.unityZ / 2;
            return a != b && b != c && a != c;
        }

        static readonly Vector3[] Barrels = { Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back };
        static Vector3 NextBarrel(Vector3 v)
        {
            int i = System.Array.FindIndex(Barrels, b => (b - v).sqrMagnitude < 0.01f);
            return Barrels[(i + 1) % Barrels.Length];
        }

        static string AxisName(Vector3 v)
        {
            string[] names = { "+X", "-X", "+Y", "-Y", "+Z", "-Z" };
            int i = System.Array.FindIndex(Barrels, b => (b - v).sqrMagnitude < 0.01f);
            return i >= 0 ? names[i] : v.ToString();
        }
    }
}
