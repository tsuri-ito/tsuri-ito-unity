using GunController;
using UnityEngine;
using UnityEngine.InputSystem;

namespace TsuriIto
{
    /// <summary>
    /// デベロッパーツール（F1 で開閉）。
    /// 画面の手前に銃のモデルを出し、手元のマグロ銃と同じように動くか（回転の軸が合っているか）を確かめる。
    /// モデルはゲームと同じ解釈で回す：ToUnity の軸変換 → 正面リセット → 左右・上下の反転。
    /// つまり「モデルが手元の銃とまったく同じに動く」＝ 照準も正しく動く。
    /// 軸の設定はここで変えて「保存」すると PlayerPrefs に残り、ビルドしたアプリでも使われる。
    /// </summary>
    public class DevTools : MonoBehaviour
    {
        public static bool IsOpen { get; private set; }
        public GameSession Session;

        enum View { Behind, Side, Top }
        View view = View.Behind;

        Transform stage, gunModel;
        Renderer trigger, calib, ledRed, ledGreen;
        GUIStyle panel, text, head, btn, warn;
        Texture2D bg;
        Vector2 scroll;

        static readonly Vector3 StagePos = new Vector3(0.75f, -0.15f, 2.4f);   // カメラから見た位置（右寄り、手前）

        public static void Toggle() => IsOpen = !IsOpen;

        // ---- 3 姿勢キャリブレーション
        static readonly string[] CalStepText =
        {
            "1/3  銃を<b>画面の正面</b>に向けて、水平に構える",
            "2/3  銃口を<b>真上（天井）</b>に向ける（ひねらずに上へ起こす）",
            "3/3  正面から<b>右へ 90°</b> 向ける（水平のまま、体ごと回ってもよい）",
        };
        int calStep = -1;   // -1 = していない
        readonly Quaternion[] calSamples = new Quaternion[3];
        string calMessage;
        bool subscribed;

        void StartCalibration() { calStep = 0; calMessage = null; }

        void CaptureCalibration()
        {
            var aim = Session.Aim;
            if (calStep < 0 || !aim.UsingGun) return;
            calSamples[calStep] = aim.Receiver.GetGun(aim.GunId).RawQuat;
            aim.LedBlink(1);
            if (++calStep < 3) return;
            calStep = -1;
            var (c, err) = GunPoseCalibration.Solve(calSamples[0], calSamples[1], calSamples[2]);
            if (c == null) { calMessage = "<color=#f97>失敗: " + err + "</color>"; return; }
            aim.SetPoseCalibration(c);
            calMessage = $"<color=#7f7>完了（一致度 {c.Quality:0.00}）。保存しました。モデルと手元の銃を見比べてください</color>";
        }

        void Update()
        {
            var kb = Keyboard.current;
            if (kb != null && kb.f1Key.wasPressedThisFrame) Toggle();
            if (stage == null) Build();
            if (!subscribed) { Session.Aim.TriggerPressed += () => { if (IsOpen) CaptureCalibration(); }; subscribed = true; }
            if (IsOpen && calStep >= 0 && kb != null && kb.enterKey.wasPressedThisFrame) CaptureCalibration();
            stage.gameObject.SetActive(IsOpen);
            if (!IsOpen) return;

            var cam = Session.Stage.Cam.transform;
            stage.position = cam.position + cam.rotation * StagePos;
            stage.rotation = cam.rotation * ViewRotation();

            var aim = Session.Aim;
            gunModel.localRotation = DisplayPose(aim) ?? Quaternion.Euler(0, Mathf.Sin(Time.time) * 20f, 0);   // 未接続なら首振りデモ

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

        // ---------------------------------------------------------------- パネル
        void Styles()
        {
            if (panel != null) return;
            bg = new Texture2D(1, 1); bg.SetPixel(0, 0, new Color(0.08f, 0.1f, 0.14f, 0.88f)); bg.Apply();
            panel = new GUIStyle { normal = { background = bg }, padding = new RectOffset(12, 12, 10, 10) };
            text = new GUIStyle { fontSize = 14, normal = { textColor = new Color(0.9f, 0.92f, 0.95f) }, richText = true, wordWrap = true };
            head = new GUIStyle(text) { fontSize = 17, fontStyle = FontStyle.Bold };
            warn = new GUIStyle(text) { normal = { textColor = new Color(1f, 0.5f, 0.4f) } };
            btn = new GUIStyle(GUI.skin.button) { fontSize = 14 };
        }

        void OnGUI()
        {
            if (!IsOpen) return;
            Styles();
            GUI.depth = -10;
            var aim = Session.Aim;
            var rx = aim.Receiver;
            const float w = 400;
            var rect = new Rect(10, 10, w, Screen.height - 20);
            GUILayout.BeginArea(rect, panel);
            scroll = GUILayout.BeginScrollView(scroll);

            GUILayout.Label("デベロッパーツール（F1 で閉じる）", head);
            GUILayout.Label("右の銃モデルが、手元のマグロ銃と<b>同じ向き・同じ回り方</b>をすれば設定は正しい。", text);

            // ---- 接続
            GUILayout.Space(6);
            GUILayout.Label("■ 接続", head);
            GUILayout.Label(rx.Status, text);
            if (aim.UsingGun)
            {
                var g = rx.GetGun(aim.GunId);
                GUILayout.Label($"銃 {aim.GunId}: {g.BoardName}  {(rx.IsConnected(aim.GunId) ? "<color=#7f7>接続中</color>" : "<color=#f77>切断</color>")}  " +
                                $"IMU {(g.ImuOk ? "<color=#7f7>OK</color>" : "<color=#f77>NG</color>")}", text);
                GUILayout.Label($"{rx.PacketsPerSecond} パケット/秒   欠落 {rx.LostPackets}   チェックサム誤り {rx.ChecksumErrors}", text);
                GUILayout.Label($"トリガー {(g.Trigger ? "<color=#ff7>押</color>" : "-")}   キャリブ {(g.Calib ? "<color=#ff7>押</color>" : "-")}   LED {g.LedMode}", text);
                var q = g.RawQuat;
                GUILayout.Label($"生のクォータニオン  w {q.w:+0.000;-0.000}  x {q.x:+0.000;-0.000}  y {q.y:+0.000;-0.000}  z {q.z:+0.000;-0.000}", text);
            }
            else GUILayout.Label("<color=#f97>銃が見つかりません（マウス操作中）。モデルはデモで揺れています</color>", text);
            if (GUILayout.Button("ドングルに再接続", btn)) rx.Reconnect();

            // ---- 角度
            GUILayout.Space(6);
            GUILayout.Label("■ 角度（ゲームの解釈）", head);
            if (DisplayPose(aim) is Quaternion pose)
            {
                Vector3 d = pose * Vector3.forward;
                float pitch = Mathf.Asin(Mathf.Clamp(d.y, -1, 1)) * Mathf.Rad2Deg;
                float yaw = Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg;
                Vector3 up = pose * Vector3.up;
                float roll = Vector3.SignedAngle(Vector3.ProjectOnPlane(Vector3.up, d), Vector3.ProjectOnPlane(up, d), d);
                GUILayout.Label($"上下 {pitch:+0;-0}°   左右 {yaw:+0;-0}°   ひねり {-roll:+0;-0}°（右ひねり = +）", text);
            }
            GUILayout.Label($"照準（感度 ×{aim.sensitivity:0.0} 後）  上下 {aim.AimAngles.x:+0;-0}°  左右 {aim.AimAngles.y:+0;-0}°", text);

            // ---- 自動キャリブレーション
            GUILayout.Space(6);
            GUILayout.Label("■ 自動キャリブレーション（おすすめ）", head);
            GUILayout.Label("3 つの向きを記録するだけで、軸・反転を計算で決めます。", text);
            if (calStep >= 0)
            {
                GUILayout.Label("<size=16>" + CalStepText[calStep] + "</size>", text);
                GUILayout.Label("構えたら <b>トリガー</b>（または Enter）で記録", text);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("記録", btn)) CaptureCalibration();
                if (GUILayout.Button("やめる", btn)) calStep = -1;
                GUILayout.EndHorizontal();
            }
            else
            {
                if (GUILayout.Button(aim.UsingGun ? "キャリブレーション開始" : "キャリブレーション開始（銃が必要）", btn) && aim.UsingGun) StartCalibration();
                if (aim.PoseCalib != null)
                {
                    GUILayout.Label($"<color=#7f7>使用中（一致度 {aim.PoseCalib.Quality:0.00}）</color>  下の手動の軸設定は使われません", text);
                    if (GUILayout.Button("自動キャリブレーションを消す（手動設定に戻す）", btn)) aim.SetPoseCalibration(null);
                }
            }
            if (calMessage != null) GUILayout.Label(calMessage, text);

            // ---- 確認手順
            GUILayout.Space(6);
            GUILayout.Label("■ 確認のしかた", head);
            GUILayout.Label("1. 銃を画面の正面に向けて「正面リセット」\n" +
                            "2. 銃口を<b>上</b>に向ける → モデルの銃口（青）も上へ\n" +
                            "3. 銃口を<b>右</b>に向ける → モデルも右へ\n" +
                            "4. 銃を<b>右にひねる</b> → モデルも右にひねる（緑が右へ倒れる）\n" +
                            "5. 「横から」「上から」でも見比べる", text);
            GUILayout.Label("<color=#aaa>上下だけ逆 → 上下反転 / 左右だけ逆 → 左右反転 / ひねると上下に動く・軸が混ざる → Unity X/Y/Z の割り当てを変える / モデルの向きが 90° ずれている → 銃口の軸</color>", text);

            // ---- 軸の設定
            GUILayout.Space(6);
            GUILayout.Label(aim.PoseCalib != null ? "■ 手動の軸設定（自動キャリブレーション中は無効）" : "■ 手動の軸設定（センサー → Unity）", head);
            AxisRow("Unity X（上下に向ける）", ref rx.unityX);
            AxisRow("Unity Y（左右に向ける）", ref rx.unityY);
            AxisRow("Unity Z（ひねる）", ref rx.unityZ);
            if (!AxesValid(rx)) GUILayout.Label("同じセンサー軸が 2 回使われています。3 つとも別の軸にしてください", warn);
            GUILayout.BeginHorizontal();
            GUILayout.Label($"銃口の軸  {AxisName(aim.barrelAxis)}", text, GUILayout.Width(200));
            if (GUILayout.Button("切り替え", btn)) aim.barrelAxis = NextBarrel(aim.barrelAxis);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            aim.invertYaw = GUILayout.Toggle(aim.invertYaw, " 左右反転", GUILayout.Width(120));
            aim.invertPitch = GUILayout.Toggle(aim.invertPitch, " 上下反転");
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label($"感度 ×{aim.sensitivity:0.0}", text, GUILayout.Width(90));
            aim.sensitivity = Mathf.Round(GUILayout.HorizontalSlider(aim.sensitivity, 0.5f, 3f) * 10f) / 10f;
            GUILayout.EndHorizontal();

            GUILayout.Space(4);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("正面リセット (R)", btn)) aim.Recenter();
            if (GUILayout.Button("LED を光らせる", btn)) aim.LedBlink(2);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("保存", btn)) { aim.SaveCalibration(); Session.Hud.Toast("軸の設定を保存しました"); }
            if (GUILayout.Button("確定値に戻す", btn)) { aim.ResetCalibration(); aim.Recenter(); Session.Hud.Toast("確定値（-Y, -X, -Z / 左右反転）に戻しました"); }
            GUILayout.EndHorizontal();
            GUILayout.Label($"<color=#aaa>コードに書く値: unityX = {rx.unityX}, unityY = {rx.unityY}, unityZ = {rx.unityZ}, barrelAxis = {AxisName(aim.barrelAxis)}, invertYaw = {aim.invertYaw}, invertPitch = {aim.invertPitch}</color>", text);

            // ---- 見る向き
            GUILayout.Space(6);
            GUILayout.Label("■ モデルの見え方", head);
            GUILayout.BeginHorizontal();
            if (GUILayout.Toggle(view == View.Behind, "後ろから", btn)) view = View.Behind;
            if (GUILayout.Toggle(view == View.Side, "右横から", btn)) view = View.Side;
            if (GUILayout.Toggle(view == View.Top, "上から", btn)) view = View.Top;
            GUILayout.EndHorizontal();
            GUILayout.Label("<color=#aaa>細い軸 = 世界（赤 右 / 緑 上 / 青 奥）、太い軸 = 銃（青 銃口 / 緑 上 / 赤 右）。白い目は銃の右側</color>", text);

            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        void AxisRow(string label, ref SensorAxis axis)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, text, GUILayout.Width(170));
            if (GUILayout.Button("◀", btn, GUILayout.Width(30))) axis = (SensorAxis)(((int)axis + 5) % 6);
            GUILayout.Label($"<b>{AxisLabel(axis)}</b>", text, GUILayout.Width(70));
            if (GUILayout.Button("▶", btn, GUILayout.Width(30))) axis = (SensorAxis)(((int)axis + 1) % 6);
            if (GUILayout.Button("符号", btn, GUILayout.Width(50))) axis = (SensorAxis)((int)axis ^ 1);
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
