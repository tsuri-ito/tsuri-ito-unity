using UnityEngine;

namespace TsuriIto
{
    /// <summary>
    /// 画面の的（中央・上・右）を狙った姿勢から、センサーの取り付け向きを計算で求めるキャリブレーション。
    /// 軸の組み合わせ（-Y, -X, -Z など）や反転を手で探さなくても、銃口・上・右がそのまま決まる。
    /// </summary>
    public class GunPoseCalibration
    {
        public Vector3 BarrelBody, UpBody;   // 銃本体の座標での 銃口・上
        public Vector3 Forward, Up;          // センサーの世界座標での 正面（画面の方向）・上
        public float Handed = 1f;            // 右 = Handed * (Forward × Up)
        public bool Conjugate;               // q の約束が逆（世界 → 本体）だった
        /// <summary>記録した 3 姿勢への当てはまり（1 = 完全）</summary>
        public float Quality;

        Quaternion Q(Quaternion raw) => Conjugate ? Quaternion.Inverse(raw) : raw;
        Vector3 Right => Handed * Vector3.Cross(Forward, Up);

        /// <summary>生のクォータニオンから、Unity の姿勢（+Z = 銃口、+Y = 銃の上。世界は +Z = 画面、+Y = 上）を作る</summary>
        public Quaternion Pose(Quaternion raw)
        {
            var q = Q(raw);
            Vector3 d = ToUnity(q * BarrelBody), u = ToUnity(q * UpBody);
            return Quaternion.LookRotation(d, u);
        }

        Vector3 ToUnity(Vector3 v)
        {
            var r = Right;
            return new Vector3(Vector3.Dot(v, r), Vector3.Dot(v, Up), Vector3.Dot(v, Forward));
        }

        /// <summary>今の銃口の水平方向を「正面」にする（左右のずれ直し）</summary>
        public void Recenter(Quaternion raw)
        {
            Vector3 d = Vector3.ProjectOnPlane(Q(raw) * BarrelBody, Up);
            if (d.sqrMagnitude > 1e-4f) Forward = d.normalized;
        }

        /// <summary>
        /// 画面の的を狙う方式（おすすめ）。中央・上・右の的を狙ったときの 姿勢 と 加速度 から求める。
        ///   静止時の加速度 = 重力の反対 = 「上」の向き（本体座標）→ 銃の上
        ///   上の的を狙うと、本体座標で見た「上」が銃口側へ傾く → その傾きの向きが銃口
        ///   クォータニオンの向きの約束は、加速度を世界座標に回して「上」になるほうを選ぶ
        ///   右の的で、右がどちら回りか（座標系の右手・左手）を決める
        /// 小さな角度（上に 15°、右に 20° くらい）でも求まる。
        /// </summary>
        public static (GunPoseCalibration calib, string error) SolveFromTargets(
            Quaternion center, Vector3 accelCenter, Quaternion up, Vector3 accelUp, Quaternion right)
        {
            if (accelCenter.magnitude < 1000f || accelUp.magnitude < 1000f)
                return (null, "加速度が届いていません（銃のファームが加速度を送っているか確認してください）");
            Vector3 ub = accelCenter.normalized;
            Vector3 tilt = Vector3.ProjectOnPlane(accelUp.normalized, ub);
            if (tilt.magnitude < Mathf.Sin(6f * Mathf.Deg2Rad))
                return (null, "「上の的」で銃口がほとんど上がっていません。もう少し上に向けてください");
            Vector3 bb = tilt.normalized;

            GunPoseCalibration best = null;
            float bestScore = float.MinValue;
            foreach (bool conj in new[] { false, true })
            {
                Quaternion qc = conj ? Quaternion.Inverse(center) : center;
                Quaternion qu = conj ? Quaternion.Inverse(up) : up;
                Quaternion qr = conj ? Quaternion.Inverse(right) : right;
                Vector3 U = (qc * ub).normalized;
                Vector3 F = Vector3.ProjectOnPlane(qc * bb, U);
                if (F.sqrMagnitude < 1e-4f) continue;
                F.Normalize();
                Vector3 dr = Vector3.ProjectOnPlane(qr * bb, U);
                Vector3 R = Vector3.ProjectOnPlane(dr, F);
                if (R.magnitude < Mathf.Sin(6f * Mathf.Deg2Rad) || Vector3.Dot(dr.normalized, F) < 0f) continue;   // 右の的で向きが変わっていない
                float score = Vector3.Dot(qu * accelUp.normalized, U) + Vector3.Dot(qr * ub, U);
                if (score <= bestScore) continue;
                bestScore = score;
                best = new GunPoseCalibration
                {
                    BarrelBody = bb, UpBody = ub, Forward = F, Up = U, Conjugate = conj,
                    Handed = Mathf.Sign(Vector3.Dot(R.normalized, Vector3.Cross(F, U))), Quality = score / 2f,
                };
            }
            if (best == null) return (null, "「右の的」で銃口がほとんど右に向いていません。もう少し右に向けてください");
            if (best.Quality < 0.85f) return (null, $"記録のあいだに銃が動いたようです（一致度 {best.Quality:0.00}）。止めてからトリガーを引いてください");
            return (best, null);
        }

        // ---------------------------------------------------------------- 保存
        // slot = "" が 1 丁目（右手）、".2" が二丁拳銃の 2 丁目（左手）。銃ごとに別々に覚える
        static string K(string slot, string k) => "gunPose." + slot + k;

        public void Save(string slot = "")
        {
            Put(slot, "barrel", BarrelBody); Put(slot, "upBody", UpBody); Put(slot, "forward", Forward); Put(slot, "up", Up);
            PlayerPrefs.SetFloat(K(slot, "handed"), Handed);
            PlayerPrefs.SetInt(K(slot, "conj"), Conjugate ? 1 : 0);
            PlayerPrefs.SetFloat(K(slot, "quality"), Quality);
            PlayerPrefs.Save();
        }

        public static GunPoseCalibration Load(string slot = "")
        {
            if (!PlayerPrefs.HasKey(K(slot, "handed"))) return null;
            return new GunPoseCalibration
            {
                BarrelBody = Get(slot, "barrel"), UpBody = Get(slot, "upBody"), Forward = Get(slot, "forward"), Up = Get(slot, "up"),
                Handed = PlayerPrefs.GetFloat(K(slot, "handed")), Conjugate = PlayerPrefs.GetInt(K(slot, "conj")) != 0,
                Quality = PlayerPrefs.GetFloat(K(slot, "quality")),
            };
        }

        public static void Delete(string slot = "")
        {
            foreach (var k in new[] { "barrel", "upBody", "forward", "up" })
                foreach (var c in "xyz") PlayerPrefs.DeleteKey(K(slot, k + c));
            PlayerPrefs.DeleteKey(K(slot, "handed")); PlayerPrefs.DeleteKey(K(slot, "conj")); PlayerPrefs.DeleteKey(K(slot, "quality"));
        }

        static void Put(string slot, string k, Vector3 v) { PlayerPrefs.SetFloat(K(slot, k + "x"), v.x); PlayerPrefs.SetFloat(K(slot, k + "y"), v.y); PlayerPrefs.SetFloat(K(slot, k + "z"), v.z); }
        static Vector3 Get(string slot, string k) => new Vector3(PlayerPrefs.GetFloat(K(slot, k + "x")), PlayerPrefs.GetFloat(K(slot, k + "y")), PlayerPrefs.GetFloat(K(slot, k + "z")));
    }
}
