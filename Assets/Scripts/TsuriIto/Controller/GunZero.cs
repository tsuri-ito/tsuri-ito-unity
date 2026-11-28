using UnityEngine;

namespace TsuriIto
{
    /// <summary>
    /// 初期値（0,0,0）と、回り続け（ドリフト）の補正。
    ///
    /// - 初期値: デベロッパーツールの「初期値を確定」を押した瞬間の姿勢を 上下 0・左右 0・ひねり 0 とし、
    ///   それからの差分だけで照準を決める。押したときの加速度も覚えておき、差分を表示する（照準には使わない）。
    /// - 回り続けの補正: 銃を置いたまま数秒測り、センサーの姿勢が勝手に回る速さ（°/秒）を求めて、時間とともに打ち消す。
    ///   照準は加速度ではなくセンサーの姿勢（ジャイロを積み上げたクォータニオン）から出しているので、
    ///   止めているのに照準が回り続けるのは、このジャイロの積み上げのずれ（ドリフト）。初期値を決めるだけでは止まらない。
    /// </summary>
    public class GunZero
    {
        // ---- 初期値
        public bool HasPose;
        /// <summary>確定したときの姿勢（ゲームの姿勢 = 銃口 +Z。補正前）</summary>
        public Quaternion Pose0 = Quaternion.identity;
        /// <summary>確定したときの加速度（生の値）</summary>
        public Vector3 Accel0;
        /// <summary>正面リセットで決める左右の向き（度、保存しない）</summary>
        public float Yaw;

        // ---- 回り続けの補正
        public bool HasDrift;
        /// <summary>回り続ける速さ（センサーの世界座標での回転ベクトル、°/秒）</summary>
        public Vector3 DriftDegPerSec;
        /// <summary>補正の基準の時刻（Time.realtimeSinceStartup。このセッションの中で固定）</summary>
        public float DriftRefTime;

        /// <summary>生のクォータニオンから、回り続けた分を取り除く</summary>
        public Quaternion Compensate(Quaternion raw, float now)
        {
            if (!HasDrift || DriftDegPerSec.sqrMagnitude < 1e-8f) return raw;
            float ang = DriftDegPerSec.magnitude * (now - DriftRefTime);
            return Quaternion.AngleAxis(-ang, DriftDegPerSec.normalized) * raw;
        }

        /// <summary>補正前の姿勢 → 初期値からの差分の姿勢（確定した向き = 正面・水平・ひねりなし）</summary>
        public Quaternion Apply(Quaternion pose)
        {
            if (!HasPose) return pose;
            return Quaternion.Euler(0, -Yaw, 0) * pose * Quaternion.Inverse(Pose0);
        }

        /// <summary>今の銃口の左右の向きを正面にする（上下・ひねりの 0 はそのまま）</summary>
        public void Recenter(Quaternion pose)
        {
            if (!HasPose) return;
            Vector3 d = pose * Quaternion.Inverse(Pose0) * Vector3.forward;
            if (new Vector2(d.x, d.z).sqrMagnitude > 1e-4f) Yaw = Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg;
        }

        /// <summary>
        /// 止めておいたあいだの生のクォータニオンから、回り続ける速さを求める。
        /// samples は時刻順。動いていたら（まっすぐ一定の速さで回っていなければ）error
        /// </summary>
        public static (Vector3 degPerSec, string error) MeasureDrift(Quaternion[] q, float[] t, int count)
        {
            if (count < 20 || t[count - 1] - t[0] < 2f) return (Vector3.zero, "測る時間が短すぎます");
            float dt = t[count - 1] - t[0];
            var rel = q[count - 1] * Quaternion.Inverse(q[0]);
            rel.ToAngleAxis(out float ang, out Vector3 axis);
            if (ang > 180f) { ang = 360f - ang; axis = -axis; }
            Vector3 rate = ang < 1e-3f || axis.sqrMagnitude < 0.5f ? Vector3.zero : axis.normalized * (ang / dt);
            // 一定の速さで回ったとしたときの姿勢と比べて、ずれが大きければ手で動かしている
            float worst = 0;
            for (int i = 0; i < count; i++)
            {
                float a = rate.magnitude * (t[i] - t[0]);
                var predicted = rate.sqrMagnitude > 0 ? Quaternion.AngleAxis(a, rate.normalized) * q[0] : q[0];
                worst = Mathf.Max(worst, Quaternion.Angle(predicted, q[i]));
            }
            if (worst > 1.5f) return (Vector3.zero, $"測っているあいだに動きました（{worst:0.0}°）。机などに置いて、触らずに測ってください");
            return (rate, null);
        }

        // ---------------------------------------------------------------- 保存（slot = "" が右手、".2" が左手）
        static string K(string slot, string k) => "gunZero." + slot + k;

        public void Save(string slot)
        {
            PlayerPrefs.SetInt(K(slot, "hasPose"), HasPose ? 1 : 0);
            PlayerPrefs.SetFloat(K(slot, "pw"), Pose0.w); PlayerPrefs.SetFloat(K(slot, "px"), Pose0.x);
            PlayerPrefs.SetFloat(K(slot, "py"), Pose0.y); PlayerPrefs.SetFloat(K(slot, "pz"), Pose0.z);
            Put(slot, "accel", Accel0);
            PlayerPrefs.SetInt(K(slot, "hasDrift"), HasDrift ? 1 : 0);
            Put(slot, "drift", DriftDegPerSec);
            PlayerPrefs.Save();
        }

        /// <summary>保存が無くても空の GunZero を返す（補正なし）</summary>
        public static GunZero Load(string slot)
        {
            var z = new GunZero { DriftRefTime = Time.realtimeSinceStartup };
            if (!PlayerPrefs.HasKey(K(slot, "hasPose"))) return z;
            z.HasPose = PlayerPrefs.GetInt(K(slot, "hasPose")) != 0;
            z.Pose0 = new Quaternion(PlayerPrefs.GetFloat(K(slot, "px")), PlayerPrefs.GetFloat(K(slot, "py")), PlayerPrefs.GetFloat(K(slot, "pz")), PlayerPrefs.GetFloat(K(slot, "pw"), 1f));
            z.Accel0 = Get(slot, "accel");
            z.HasDrift = PlayerPrefs.GetInt(K(slot, "hasDrift")) != 0;
            z.DriftDegPerSec = Get(slot, "drift");
            return z;
        }

        static void Put(string slot, string k, Vector3 v) { PlayerPrefs.SetFloat(K(slot, k + "x"), v.x); PlayerPrefs.SetFloat(K(slot, k + "y"), v.y); PlayerPrefs.SetFloat(K(slot, k + "z"), v.z); }
        static Vector3 Get(string slot, string k) => new Vector3(PlayerPrefs.GetFloat(K(slot, k + "x")), PlayerPrefs.GetFloat(K(slot, k + "y")), PlayerPrefs.GetFloat(K(slot, k + "z")));
    }
}
