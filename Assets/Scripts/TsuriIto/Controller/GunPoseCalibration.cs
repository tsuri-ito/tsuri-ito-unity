using UnityEngine;

namespace TsuriIto
{
    /// <summary>
    /// 3 つの姿勢（正面・真上・右）を記録して、センサーの取り付け向きを計算で求めるキャリブレーション。
    /// 軸の組み合わせ（-Y, -X, -Z など）や反転を手で探さなくても、銃口・上・右がそのまま決まる。
    ///
    /// 考え方（生のクォータニオン q でベクトルを回す。q の向きの約束が逆でも両方試して合うほうを選ぶ）:
    ///   正面 → 右 は「世界の上」まわりの回転。銃の上 = 世界の上なので、その回転軸が「銃の上（本体座標）」
    ///   正面 → 真上 は「銃の右」まわりの回転。その回転軸が「銃の右（本体座標）」
    ///   銃口 = 上 × 右（符号は、記録した 3 姿勢に一番合う組み合わせを選ぶ）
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

        /// <summary>記録した 3 姿勢から求める。回し方が小さすぎるなど失敗したら null と理由</summary>
        public static (GunPoseCalibration calib, string error) Solve(Quaternion front, Quaternion up, Quaternion right)
        {
            GunPoseCalibration best = null;
            float bestScore = float.MinValue;
            string error = null;
            foreach (bool conj in new[] { false, true })
            {
                Quaternion qf = conj ? Quaternion.Inverse(front) : front;
                Quaternion qu = conj ? Quaternion.Inverse(up) : up;
                Quaternion qr = conj ? Quaternion.Inverse(right) : right;
                (Quaternion.Inverse(qf) * qr).ToAngleAxis(out float angTurn, out Vector3 upAxis);
                (Quaternion.Inverse(qf) * qu).ToAngleAxis(out float angPitch, out Vector3 rightAxis);
                if (Mathf.Abs(Mathf.DeltaAngle(0, angTurn)) < 40f) { error = "「右」の回し方が小さすぎます（90° くらい右に向けてください）"; continue; }
                if (Mathf.Abs(Mathf.DeltaAngle(0, angPitch)) < 40f) { error = "「真上」の回し方が小さすぎます（銃口を天井に向けてください）"; continue; }
                upAxis.Normalize();
                rightAxis = Vector3.ProjectOnPlane(rightAxis, upAxis);
                if (rightAxis.sqrMagnitude < 0.2f) { error = "「右」と「真上」の回転が同じ向きになっています。記録し直してください"; continue; }
                rightAxis.Normalize();

                for (int s = 0; s < 8; s++)
                {
                    Vector3 ub = upAxis * ((s & 1) == 0 ? 1 : -1);
                    Vector3 rb = rightAxis * ((s & 2) == 0 ? 1 : -1);
                    Vector3 bb = Vector3.Cross(ub, rb).normalized * ((s & 4) == 0 ? 1 : -1);
                    Vector3 F = qf * bb, U = qf * ub, R = qf * rb;
                    float score = Vector3.Dot(qu * bb, U)      // 真上: 銃口が上
                                + Vector3.Dot(qr * bb, R)      // 右: 銃口が右
                                + Vector3.Dot(qu * ub, -F)     // 真上: 銃の上が手前
                                + Vector3.Dot(qr * ub, U);     // 右: 銃の上は上のまま
                    if (score <= bestScore) continue;
                    bestScore = score;
                    best = new GunPoseCalibration
                    {
                        BarrelBody = bb, UpBody = ub, Forward = F, Up = U, Conjugate = conj,
                        Handed = Mathf.Sign(Vector3.Dot(R, Vector3.Cross(F, U))), Quality = score / 4f,
                    };
                }
            }
            if (best == null) return (null, error ?? "計算できませんでした");
            if (best.Quality < 0.8f) return (null, $"記録した姿勢がばらばらです（一致度 {best.Quality:0.00}）。ゆっくり正確に向けてやり直してください");
            return (best, null);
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
        const string Pref = "gunPose.";

        public void Save()
        {
            Put("barrel", BarrelBody); Put("upBody", UpBody); Put("forward", Forward); Put("up", Up);
            PlayerPrefs.SetFloat(Pref + "handed", Handed);
            PlayerPrefs.SetInt(Pref + "conj", Conjugate ? 1 : 0);
            PlayerPrefs.SetFloat(Pref + "quality", Quality);
            PlayerPrefs.Save();
        }

        public static GunPoseCalibration Load()
        {
            if (!PlayerPrefs.HasKey(Pref + "handed")) return null;
            return new GunPoseCalibration
            {
                BarrelBody = Get("barrel"), UpBody = Get("upBody"), Forward = Get("forward"), Up = Get("up"),
                Handed = PlayerPrefs.GetFloat(Pref + "handed"), Conjugate = PlayerPrefs.GetInt(Pref + "conj") != 0,
                Quality = PlayerPrefs.GetFloat(Pref + "quality"),
            };
        }

        public static void Delete()
        {
            foreach (var k in new[] { "barrel", "upBody", "forward", "up" })
                foreach (var c in "xyz") PlayerPrefs.DeleteKey(Pref + k + c);
            PlayerPrefs.DeleteKey(Pref + "handed"); PlayerPrefs.DeleteKey(Pref + "conj"); PlayerPrefs.DeleteKey(Pref + "quality");
        }

        static void Put(string k, Vector3 v) { PlayerPrefs.SetFloat(Pref + k + "x", v.x); PlayerPrefs.SetFloat(Pref + k + "y", v.y); PlayerPrefs.SetFloat(Pref + k + "z", v.z); }
        static Vector3 Get(string k) => new Vector3(PlayerPrefs.GetFloat(Pref + k + "x"), PlayerPrefs.GetFloat(Pref + k + "y"), PlayerPrefs.GetFloat(Pref + k + "z"));
    }
}
