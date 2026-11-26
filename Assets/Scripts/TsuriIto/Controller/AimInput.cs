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
        [Tooltip("トリガー長押しで正面リセットするまでの秒数")]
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

        float centerYaw;
        bool centered;
        float connectTime;
        Vector2 smoothAim;   // x = pitch, y = yaw（度）
        int pendingFires;
        float holdTimer;
        bool holdDone;
        bool triggerHeld;

        void Awake()
        {
            Receiver = gameObject.AddComponent<GunReceiver>();
            Receiver.ButtonEvent += OnButton;
            Receiver.GunConnected += id => { if (GunId < 0) { GunId = id; connectTime = Time.time; centered = false; } };
            Receiver.GunDisconnected += id => { if (id == GunId) GunId = -1; };
        }

        void OnButton(GunButtonEvent e)
        {
            if (Receiver.IsFake) return;   // 仮データ（Space キー）はマウス側で扱う
            if (GunId < 0) GunId = e.GunId;
            if (e.GunId != GunId) return;
            if (e.Button == GunButton.Trigger)
            {
                triggerHeld = e.Pressed;
                if (e.Pressed) pendingFires++;
            }
            else if (e.Button == GunButton.Calib && e.Pressed) Recenter();
        }

        public void Recenter()
        {
            if (UsingGun) centerYaw = BarrelYawPitch().yaw;
            centered = true;
            smoothAim = Vector2.zero;
            Recentered?.Invoke();
        }

        (float pitch, float yaw) BarrelYawPitch()
        {
            var q = Receiver.ToUnity(Receiver.GetGun(GunId).RawQuat);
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

            if (UsingGun && Receiver.IsConnected(GunId))
            {
                if (!centered && Time.time - connectTime > 3f) Recenter();
                var (p, y) = BarrelYawPitch();
                float yaw = Mathf.DeltaAngle(centerYaw, y);
                float pitch = p;
                if (invertYaw) yaw = -yaw;
                if (invertPitch) pitch = -pitch;
                var target = new Vector2(Mathf.Clamp(pitch * sensitivity, -maxAngle.x, maxAngle.x),
                                         Mathf.Clamp(yaw * sensitivity, -maxAngle.y, maxAngle.y));
                if ((target - smoothAim).magnitude > deadzone)
                    smoothAim = Vector2.Lerp(smoothAim, target, 1f - Mathf.Exp(-smoothing * Time.deltaTime));
                AimDirection = Cam.transform.rotation * Quaternion.Euler(-smoothAim.x, smoothAim.y, 0f) * Vector3.forward;

                // トリガー長押し = 正面リセット
                if (triggerHeld) { holdTimer += Time.deltaTime; if (holdTimer > recenterHoldTime && !holdDone) { Recenter(); holdDone = true; } }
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
