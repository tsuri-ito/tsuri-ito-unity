using System;
using GunController;
using UnityEngine;
using UnityEngine.InputSystem;

namespace TsuriIto
{
    /// <summary>
    /// マグロ銃（GunReceiver）またはマウスから、照準方向と発射を作る。
    /// 照準の計算は HardWare-Study の GunShooterGame と同じ（docs/hardware-reference.md 5章）。
    /// </summary>
    public class AimInput : MonoBehaviour
    {
        [Header("Gun (docs/hardware-reference.md 5)")]
        public Vector3 barrelAxis = Vector3.right;
        public bool invertYaw = true;
        public bool invertPitch = false;
        public float sensitivity = 1.5f;
        public float smoothing = 15f;
        public float deadzone = 0.3f;
        [Tooltip("引き金・キャリブボタンの長押しで初期値を確定するまでの秒数")]
        public float recenterHoldTime = 1f;
        [Tooltip("照準の動ける範囲（度）")]
        public Vector2 maxAngle = new Vector2(28f, 45f);

        public GunReceiver Receiver { get; private set; }
        public Camera Cam { get; set; }

        /// <summary>カメラから見た照準方向（ワールド座標）</summary>
        public Vector3 AimDirection { get; private set; } = Vector3.forward;
        /// <summary>このフレームで発射したか</summary>
        public bool FireDown { get; private set; }
        /// <summary>今照準に使っているのが本物の銃か</summary>
        public bool UsingGun => Receiver != null && !Receiver.IsFake && GunId >= 0;
        public int GunId { get; private set; } = -1;
        public string StatusText => Receiver == null ? "no receiver" : Receiver.Status;
        public event System.Action Recentered;
        /// <summary>引き金・キャリブボタンの長押しで初期値を確定したとき</summary>
        public event System.Action ZeroSetByHold;

        float centerYaw;
        /// <summary>正面リセットしたときの銃口の水平方位（度）</summary>
        public float CenterYaw => centerYaw;
        /// <summary>銃の姿勢（ToUnity 済み）。銃がつながっていなければ null</summary>
        public Quaternion? GunRotation => UsingGun ? Receiver.ToUnity(Receiver.GetGun(GunId).RawQuat) : (Quaternion?)null;

        /// <summary>3 姿勢キャリブレーションの結果（null なら従来の軸設定を使う）</summary>
        public GunPoseCalibration PoseCalib { get; private set; }
        public void SetPoseCalibration(GunPoseCalibration c)
        {
            PoseCalib = c;
            ClearZeroPose();   // 姿勢の求め方が変わったので、初期値は決め直す
            if (c != null) { SetAxisFix(null); c.Save(SlotKey); Recenter(); } else GunPoseCalibration.Delete(SlotKey);
        }

        /// <summary>軸の修正モードの結果（null なら使わない）。あれば的のキャリブレーション・手動の軸設定より優先する</summary>
        public GunAxisFix AxisFix { get; private set; }
        public void SetAxisFix(GunAxisFix f)
        {
            AxisFix = f;
            ClearZeroPose();
            if (f != null) { f.Save(SlotKey); Recenter(); } else GunAxisFix.Delete(SlotKey);
        }

        /// <summary>トリガーを押したとき（デベロッパーツールのキャリブレーションで使う）</summary>
        public event System.Action TriggerPressed;

        /// <summary>
        /// ゲームが解釈している銃の姿勢（+Z = 銃口、+Y = 銃の上。世界は +Z = 画面の正面、+Y = 上）。
        /// 正面リセット・反転も反映済み。照準はこの銃口の向きから決まる。銃が無ければ null
        /// </summary>
        public Quaternion? GunPose
        {
            get
            {
                var b = BasePose;
                return b.HasValue ? Zero.Apply(b.Value) : (Quaternion?)null;
            }
        }

        /// <summary>初期値（0,0,0）をかける前の姿勢（軸の修正 / キャリブレーション / 手動の軸設定）</summary>
        public Quaternion? BasePose
        {
            get
            {
                if (!UsingGun) return null;
                if (AxisFix != null) return AxisFix.Apply(CompensatedRaw);
                return PoseWithoutAxisFix;
            }
        }

        // ---------------------------------------------------------------- 初期値（0,0,0）と回り続けの補正
        /// <summary>初期値と回り続けの補正（使わないときも空のものが入っている）</summary>
        public GunZero Zero { get; private set; } = new GunZero();

        /// <summary>回り続けた分を取り除いた生のクォータニオン（キャリブレーションや軸の修正の記録にもこれを使う）</summary>
        public Quaternion CompensatedRaw => Zero.Compensate(Receiver.GetGun(GunId).RawQuat, Time.realtimeSinceStartup);

        /// <summary>今の向きを 上下 0・左右 0・ひねり 0 にして保存する</summary>
        public void SetZeroNow()
        {
            var b = BasePose;
            if (!b.HasValue) return;
            Zero.Pose0 = b.Value; Zero.Accel0 = Receiver.GetGun(GunId).RawAccel; Zero.Yaw = 0; Zero.HasPose = true;
            Zero.Save(SlotKey);
            centered = true; smoothAim = Vector2.zero;
            Recentered?.Invoke();
        }

        public void ClearZeroPose() { if (!Zero.HasPose) return; Zero.HasPose = false; Zero.Save(SlotKey); }

        /// <summary>回り続ける速さを設定する（今の向きが飛ばないよう、初期値も合わせて直す）</summary>
        public void SetDrift(Vector3 degPerSec, bool enabled)
        {
            var before = BasePose;
            Zero.DriftDegPerSec = enabled ? degPerSec : Vector3.zero; Zero.HasDrift = enabled; Zero.DriftRefTime = Time.realtimeSinceStartup;
            var after = BasePose;
            if (Zero.HasPose && before.HasValue && after.HasValue) Zero.Pose0 = Zero.Pose0 * Quaternion.Inverse(before.Value) * after.Value;
            Zero.Save(SlotKey);
        }

        /// <summary>軸の修正を使わないときの姿勢（的のキャリブレーション、または手動の軸設定）。軸の修正モードで「いままでの読み方」を調べるのに使う</summary>
        public Quaternion? PoseWithoutAxisFix
        {
            get
            {
                if (!UsingGun) return null;
                var raw = CompensatedRaw;
                if (PoseCalib != null) return PoseCalib.Pose(raw);
                // 従来の方法：ToUnity → 銃口の軸 → 正面リセット → 反転（反転は鏡に映すのと同じ）
                Vector3 barrel = barrelAxis.sqrMagnitude > 0 ? barrelAxis.normalized : Vector3.right;
                Vector3 bodyUp = Mathf.Abs(Vector3.Dot(barrel, Vector3.up)) < 0.9f ? Vector3.up : Vector3.forward;
                var pose = Quaternion.Euler(0, -centerYaw, 0) * Receiver.ToUnity(raw) * Quaternion.LookRotation(barrel, bodyUp);
                if (invertYaw) pose = new Quaternion(pose.x, -pose.y, -pose.z, pose.w);
                if (invertPitch) pose = new Quaternion(-pose.x, pose.y, -pose.z, pose.w);
                return pose;
            }
        }
        /// <summary>照準の角度（度、x = 上下, y = 左右）。感度・反転・範囲を反映した値</summary>
        public Vector2 AimAngles => smoothAim;
        bool centered;
        float connectTime;
        Vector2 smoothAim;   // x = pitch, y = yaw（度）
        int pendingFires;
        float holdTimer;
        bool holdDone;
        bool triggerHeld;
        bool calibHeld;

        // ---------------------------------------------------------------- 二丁拳銃
        /// <summary>0 = 1 丁目（右手・ふだん使う銃）、1 = 二丁拳銃の 2 丁目（左手）</summary>
        public int Slot { get; private set; }
        /// <summary>もう片方の手の銃（二丁拳銃のとき）。同じ銃を両手に割り当てないために見る</summary>
        public AimInput Partner { get; private set; }
        string SlotKey => Slot == 0 ? "" : ".2";
        public string HandName => Slot == 0 ? "右手" : "左手";

        void Awake()
        {
            // 2 丁目も同じドングル（GunReceiver）を使う
            Receiver = GetComponent<GunReceiver>();
            if (Receiver == null) Receiver = gameObject.AddComponent<GunReceiver>();
            LoadCalibration();
            PoseCalib = GunPoseCalibration.Load(SlotKey);
            AxisFix = GunAxisFix.Load(SlotKey);
            Zero = GunZero.Load(SlotKey);
            Receiver.ButtonEvent += OnButton;
            BoundMac = PlayerPrefs.GetString(BindPref, "");
            Receiver.GunDisconnected += id => { if (id == GunId) GunId = -1; };
        }

        /// <summary>この AimInput を二丁拳銃の 2 丁目にする（AddComponent の直後に呼ぶ）</summary>
        public void MakeSecondGun(AimInput first)
        {
            Slot = 1; Partner = first; first.Partner = this;
            PoseCalib = GunPoseCalibration.Load(SlotKey);
            AxisFix = GunAxisFix.Load(SlotKey);
            Zero = GunZero.Load(SlotKey);
            BoundMac = PlayerPrefs.GetString(BindPref, "");
            GunId = -1;
        }

        int PartnerGunId => Partner != null ? Partner.GunId : -1;

        // ---------------------------------------------------------------- どの銃を使うか
        // 近くに友だちの銃があると、ドングルはその電波も拾う。なので「自分の銃」を MAC で覚えておき、それだけを使う。
        // - 覚えた MAC があれば、その銃だけを使う
        // - 覚えていなければ、見えている銃が 1 丁だけのとき自動で使う（2 丁以上なら「銃を選ぶ」で引き金を引いてもらう）
        string BindPref => "gun.boundMac" + SlotKey;
        /// <summary>自分の銃として覚えている MAC（空 = まだ決めていない）</summary>
        public string BoundMac { get; private set; }
        /// <summary>「銃を選ぶ」中：次に引き金を引いた銃を自分の銃にする</summary>
        public bool Picking { get; private set; }
        public event Action<string> GunBound;

        public void StartPicking() { Picking = true; GunId = -1; }
        public void CancelPicking() => Picking = false;

        /// <summary>画面のボタンで銃を選ぶ（引き金が壊れていても選べる）。選んだ銃を覚える</summary>
        public void PickByClick(int id)
        {
            if (id < 0 || id >= GunReceiver.MaxGuns || !Receiver.IsConnected(id) || id == PartnerGunId) return;
            Bind(id, true);
        }

        /// <summary>この手に選べる銃（見えていて、もう片方の手に使っていないもの）の番号</summary>
        public System.Collections.Generic.List<int> PickableGunIds()
        {
            var list = new System.Collections.Generic.List<int>();
            for (int i = 0; i < GunReceiver.MaxGuns; i++) if (Receiver.IsConnected(i) && i != PartnerGunId) list.Add(i);
            return list;
        }

        /// <summary>覚えている銃が見えず、ほかの銃だけが見えている（覚えた銃の選び直しが必要）</summary>
        public bool BoundGunMissing => GunId < 0 && !string.IsNullOrEmpty(BoundMac) && !Receiver.IsFake && FreeGunCount > 0;

        /// <summary>見えている銃の数（他の人の銃も含む）</summary>
        public int VisibleGunCount
        {
            get { int n = 0; for (int i = 0; i < GunReceiver.MaxGuns; i++) if (Receiver.IsConnected(i)) n++; return n; }
        }

        /// <summary>見えている銃のうち、もう片方の手に割り当てていないものの数</summary>
        int FreeGunCount
        {
            get { int n = 0; for (int i = 0; i < GunReceiver.MaxGuns; i++) if (Receiver.IsConnected(i) && i != PartnerGunId) n++; return n; }
        }

        bool ShouldAutoBind(int id)
        {
            if (id == PartnerGunId) return false;
            string mac = Receiver.GetGun(id).Mac;
            if (!string.IsNullOrEmpty(BoundMac)) return mac == BoundMac;
            if (Slot == 1) return false;   // 2 丁目は「銃を選ぶ」で決める
            return FreeGunCount == 1 && Receiver.IsConnected(id);
        }

        void Bind(int id, bool remember)
        {
            GunId = id; connectTime = Time.time; centered = false; Picking = false;
            string mac = Receiver.GetGun(id).Mac;
            if (remember && !string.IsNullOrEmpty(mac))
            {
                BoundMac = mac;
                PlayerPrefs.SetString(BindPref, mac); PlayerPrefs.Save();
            }
            GunBound?.Invoke(Receiver.GetGun(id).BoardName);
            LedBlink(2);
        }

        /// <summary>覚えている銃を忘れる（次につながった銃 / 引き金を引いた銃を使う）</summary>
        public void ForgetGun()
        {
            BoundMac = ""; PlayerPrefs.DeleteKey(BindPref); PlayerPrefs.Save();
            GunId = -1;
        }

        /// <summary>まだ銃を決めていないとき、毎フレーム見直す（同じフレームに 2 丁見えた場合も取り違えない）</summary>
        void TryAutoBind()
        {
            if (GunId >= 0 || Picking || Receiver.IsFake) return;
            for (int i = 0; i < GunReceiver.MaxGuns; i++)
                if (Receiver.IsConnected(i) && ShouldAutoBind(i)) { Bind(i, false); return; }
        }

        void OnButton(GunButtonEvent e)
        {
            if (Receiver.IsFake) return;   // 仮データ（Space キー）はマウス側で扱う
            if (Picking)
            {
                if (e.Pressed && e.GunId != PartnerGunId) Bind(e.GunId, true);
                return;   // 選んだときの引き金では撃たない
            }
            if (e.GunId != GunId) return;   // 他の人の銃
            // 引き金もキャリブボタンも、押したら撃つ。長押し（recenterHoldTime 秒）で初期値を確定（今の向き = 0,0,0）
            if (e.Button == GunButton.Trigger) triggerHeld = e.Pressed;
            else calibHeld = e.Pressed;
            if (e.Pressed) { pendingFires++; TriggerPressed?.Invoke(); }
        }

        // ---------------------------------------------------------------- 軸設定の保存（ビルドしたアプリでも残る）
        const string Pref = "gunCalib.";

        /// <summary>デベロッパーツールで決めた軸設定を読み込む（保存が無ければ確定値＝docs/hardware-reference.md 5章のまま）</summary>
        public void LoadCalibration()
        {
            if (!PlayerPrefs.HasKey(Pref + "unityX")) return;
            Receiver.unityX = (SensorAxis)PlayerPrefs.GetInt(Pref + "unityX");
            Receiver.unityY = (SensorAxis)PlayerPrefs.GetInt(Pref + "unityY");
            Receiver.unityZ = (SensorAxis)PlayerPrefs.GetInt(Pref + "unityZ");
            barrelAxis = new Vector3(PlayerPrefs.GetFloat(Pref + "barrelX"), PlayerPrefs.GetFloat(Pref + "barrelY"), PlayerPrefs.GetFloat(Pref + "barrelZ"));
            invertYaw = PlayerPrefs.GetInt(Pref + "invertYaw") != 0;
            invertPitch = PlayerPrefs.GetInt(Pref + "invertPitch") != 0;
            sensitivity = PlayerPrefs.GetFloat(Pref + "sensitivity", sensitivity);
        }

        public void SaveCalibration()
        {
            PlayerPrefs.SetInt(Pref + "unityX", (int)Receiver.unityX);
            PlayerPrefs.SetInt(Pref + "unityY", (int)Receiver.unityY);
            PlayerPrefs.SetInt(Pref + "unityZ", (int)Receiver.unityZ);
            PlayerPrefs.SetFloat(Pref + "barrelX", barrelAxis.x);
            PlayerPrefs.SetFloat(Pref + "barrelY", barrelAxis.y);
            PlayerPrefs.SetFloat(Pref + "barrelZ", barrelAxis.z);
            PlayerPrefs.SetInt(Pref + "invertYaw", invertYaw ? 1 : 0);
            PlayerPrefs.SetInt(Pref + "invertPitch", invertPitch ? 1 : 0);
            PlayerPrefs.SetFloat(Pref + "sensitivity", sensitivity);
            PlayerPrefs.Save();
        }

        /// <summary>保存した設定を消して、確定値（2026-11-26）に戻す</summary>
        public void ResetCalibration()
        {
            foreach (var k in new[] { "unityX", "unityY", "unityZ", "barrelX", "barrelY", "barrelZ", "invertYaw", "invertPitch", "sensitivity" })
                PlayerPrefs.DeleteKey(Pref + k);
            Receiver.unityX = SensorAxis.MinusY; Receiver.unityY = SensorAxis.MinusX; Receiver.unityZ = SensorAxis.MinusZ;
            barrelAxis = Vector3.right; invertYaw = true; invertPitch = false; sensitivity = 1.5f;
        }

        public void Recenter()
        {
            if (UsingGun)
            {
                // 初期値を決めてあれば、初期値の左右だけを合わせる（上下・ひねりの 0 はそのまま）
                if (Zero.HasPose) Zero.Recenter(BasePose.Value);
                else if (AxisFix != null) AxisFix.Recenter(CompensatedRaw);
                else if (PoseCalib != null) PoseCalib.Recenter(CompensatedRaw);
                else centerYaw = BarrelYawPitch().yaw;
            }
            centered = true;
            smoothAim = Vector2.zero;
            Recentered?.Invoke();
        }

        (float pitch, float yaw) BarrelYawPitch()
        {
            var q = Receiver.ToUnity(CompensatedRaw);
            Vector3 d = q * (barrelAxis.sqrMagnitude > 0 ? barrelAxis.normalized : Vector3.right);
            return (Mathf.Asin(Mathf.Clamp(d.y, -1f, 1f)) * Mathf.Rad2Deg, Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg);
        }

        void Update()
        {
            FireDown = false;
            if (Cam == null) return;
            var kb = Keyboard.current;
            var mouse = Mouse.current;
            if (kb != null && kb.rKey.wasPressedThisFrame) Recenter();
            TryAutoBind();
            if (Slot == 1 && !(UsingGun && Receiver.IsConnected(GunId)))
            {
                // 2 丁目の銃が無いとき：右クリックで、マウスの位置へ撃つ（試す用）
                pendingFires = 0;
                if (mouse != null)
                {
                    AimDirection = Cam.ScreenPointToRay(mouse.position.ReadValue() + new Vector2(-Screen.width * 0.12f, 0)).direction;
                    if (mouse.rightButton.wasPressedThisFrame) FireDown = true;
                }
                return;
            }

            if (UsingGun && Receiver.IsConnected(GunId))
            {
                if (!centered && Time.time - connectTime > 3f) Recenter();
                // 照準は「銃口の向き」だけから決める（ひねりが混ざらない）
                Vector3 d = GunPose.Value * Vector3.forward;
                float pitch = Mathf.Asin(Mathf.Clamp(d.y, -1f, 1f)) * Mathf.Rad2Deg;
                float yaw = Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg;
                var target = new Vector2(Mathf.Clamp(pitch * sensitivity, -maxAngle.x, maxAngle.x),
                                         Mathf.Clamp(yaw * sensitivity, -maxAngle.y, maxAngle.y));
                if ((target - smoothAim).magnitude > deadzone)
                    smoothAim = Vector2.Lerp(smoothAim, target, 1f - Mathf.Exp(-smoothing * Time.deltaTime));
                AimDirection = Cam.transform.rotation * Quaternion.Euler(-smoothAim.x, smoothAim.y, 0f) * Vector3.forward;

                // 長押し = 初期値を確定（今の向きを 上下 0・左右 0・ひねり 0 にして保存）
                if (triggerHeld || calibHeld) { holdTimer += Time.deltaTime; if (holdTimer > recenterHoldTime && !holdDone) { SetZeroNow(); LedBlink(2); ZeroSetByHold?.Invoke(); holdDone = true; } }
                else { holdTimer = 0f; holdDone = false; }

                if (pendingFires > 0) { FireDown = true; pendingFires = 0; }
            }
            else
            {
                pendingFires = 0;
                if (mouse != null)
                {
                    AimDirection = Cam.ScreenPointToRay(mouse.position.ReadValue()).direction;
                    if (mouse.leftButton.wasPressedThisFrame) FireDown = true;
                }
                if (kb != null && kb.spaceKey.wasPressedThisFrame) FireDown = true;
            }
        }

        /// <summary>銃の LED を 1 回光らせる（発射の合図）</summary>
        public void LedPulse() { if (UsingGun) Receiver.LedPulse(80, 40, GunId); }
        /// <summary>銃の LED を数回点滅（捕獲の合図）</summary>
        public void LedBlink(int times) { if (UsingGun) Receiver.LedBlinkTimes(times, GunId); }
    }
}
