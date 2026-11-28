using UnityEngine;

namespace TsuriIto
{
    /// <summary>
    /// 軸の修正（上下・左右・ひねりが入れ替わっている / 逆になっているときに直す）。
    /// 銃の生のクォータニオンから、直接 銃の姿勢を作る（的のキャリブレーション・手動の軸設定より優先される）。
    ///
    /// 手順: 正面で止める → 銃口を上へ → 銃口を右へ → 右へひねる、の 4 つを記録する。
    /// それぞれの動きが「センサーのどの軸のまわりの回転か」を測り、
    /// 上 = 上下（+）、右 = 左右（+）、右ひねり = ひねり（+）になるように軸を付け替える。
    /// クォータニオンの向きの約束（世界→本体 / 本体→世界）や左右の手の違いも、ひねりの向きで自動で吸収する。
    /// 加速度は使わない（姿勢のクォータニオンだけ）ので、加速度とクォータニオンの軸が食い違っていても直せる。
    /// </summary>
    public class GunAxisFix
    {
        /// <summary>正面で止めたときの生のクォータニオン。ここからの回転を付け替える</summary>
        public Quaternion Rest = Quaternion.identity;
        /// <summary>回転の軸の付け替え（行 = 修正後の X, Y, Z を、センサーの軸で表したもの）</summary>
        public Vector3 RowX = Vector3.right, RowY = Vector3.up, RowZ = Vector3.forward;
        /// <summary>記録した 3 つの動きへの当てはまり（1 = 完全）</summary>
        public float Quality;
        /// <summary>正面リセットの向き（修正後の左右の角度、度）</summary>
        public float CenterYaw;

        // 動き → 修正後の回転軸（Unity: 上に向ける = -X まわり、右に向ける = +Y まわり、右にひねる = -Z まわり）
        static readonly Vector3 TargetUp = Vector3.left, TargetRight = Vector3.up, TargetRoll = Vector3.back;

        /// <summary>生のクォータニオン → 銃の姿勢（+Z = 銃口、+Y = 銃の上。正面で止めた姿勢が +Z を向く）</summary>
        public Quaternion Apply(Quaternion raw)
        {
            var rel = raw * Quaternion.Inverse(Rest);
            var v = new Vector3(rel.x, rel.y, rel.z);
            var fixedRel = new Quaternion(Vector3.Dot(RowX, v), Vector3.Dot(RowY, v), Vector3.Dot(RowZ, v), rel.w);
            return Quaternion.Euler(0, -CenterYaw, 0) * fixedRel;
        }

        /// <summary>今の銃口の左右の向きを正面にする</summary>
        public void Recenter(Quaternion raw)
        {
            float keep = CenterYaw;
            CenterYaw = 0;
            Vector3 d = Apply(raw) * Vector3.forward;
            CenterYaw = new Vector2(d.x, d.z).sqrMagnitude > 1e-4f ? Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg : keep;
        }

        /// <summary>
        /// 4 つの記録から求める。raw = 生のクォータニオン（0 正面 / 1 銃口を上へ / 2 銃口を右へ / 3 右へひねる）。
        /// shown = 同じときに、いままでの設定で表示されていた姿勢（あれば「いままでどう読まれていたか」を report に書く）。
        /// 失敗したら error に理由
        /// </summary>
        public static (GunAxisFix fix, string error, string report) Solve(Quaternion[] raw, Quaternion[] shown = null)
        {
            string report = shown == null ? null : Report(shown);
            Quaternion rest = raw[0];
            if (!Motion(rest, raw[1], out var aUp, out _)) return (null, "「上」でほとんど動いていません。銃口を 45° くらい上げてください", report);
            if (!Motion(rest, raw[2], out var aRight, out _)) return (null, "「右」でほとんど動いていません。銃口を 45° くらい右へ向けてください", report);
            if (!Motion(rest, raw[3], out var aRoll, out _)) return (null, "「ひねり」でほとんど動いていません。45° くらい右へひねってください", report);

            // 修正後の軸をセンサーの軸で表す: X = 上に向けたときの回転軸の逆、Y = 右に向けたときの軸、Z = 右にひねったときの軸の逆。
            // 3 つとも少しずつブレるので、いちばん近い「直交する 3 軸」に直す（どれか 1 つを信じるより誤差が小さい）。
            // 行列式が負（左右の手が逆）のときは、クォータニオンの約束が逆。そのままで正しく直る
            if (Vector3.Cross(aUp, aRight).magnitude < 0.5f) return (null, "「上」と「右」が同じ動きに見えます。上はまっすぐ上、右はまっすぐ右へ向けてください", report);
            // 3 つの動きの回転軸は、ほぼ直角のはず。大きくずれていたら、1 回に 2 つの動きがまざっている
            float mix = Mathf.Max(Mathf.Abs(Vector3.Dot(aUp, aRight)), Mathf.Max(Mathf.Abs(Vector3.Dot(aRight, aRoll)), Mathf.Abs(Vector3.Dot(aRoll, aUp))));
            if (mix > 0.35f)
                return (null, $"動きがまざっています（直角からのずれ {Mathf.Asin(Mathf.Min(mix, 1f)) * Mathf.Rad2Deg:0}°）。1 回に 1 つの動きだけ、ほかは動かさないでやり直してください", report);
            var (x, y, z) = NearestOrthonormal(-aUp, aRight, -aRoll);
            var fix = new GunAxisFix { Rest = rest, RowX = x, RowY = y, RowZ = z };
            float qUp = Vector3.Dot(fix.Map(aUp), TargetUp);
            float qRight = Vector3.Dot(fix.Map(aRight), TargetRight);
            float qRoll = Vector3.Dot(fix.Map(aRoll), TargetRoll);
            fix.Quality = Mathf.Min(qUp, Mathf.Min(qRight, qRoll));
            if (fix.Quality < 0.75f)
                return (null, $"動きがまざっています（一致度 {fix.Quality:0.00}）。1 回に 1 つの動きだけ、ほかは動かさないでやり直してください", report);
            return (fix, null, report);
        }

        /// <summary>それぞれの動きが、いままでの設定ではどの動きとして読まれていたか</summary>
        static string Report(Quaternion[] shown)
        {
            string Line(string what, int i) =>
                Motion(shown[0], shown[i], out var a, out float ang) ? $"{what}（{ang:0}°） → いままでは「{ReadAs(a)}」" : $"{what} → いままでは ほとんど動いていなかった";
            return Line("上に向けた", 1) + "\n" + Line("右に向けた", 2) + "\n" + Line("右にひねった", 3);
        }

        /// <summary>3 つの行ベクトルを、いちばん近い直交行列に直す（極分解の反復: A ← (A + A⁻ᵀ) / 2）。行列式の符号はそのまま</summary>
        static (Vector3, Vector3, Vector3) NearestOrthonormal(Vector3 r0, Vector3 r1, Vector3 r2)
        {
            var m = Matrix4x4.identity;
            m.SetRow(0, r0); m.SetRow(1, r1); m.SetRow(2, r2); m.SetRow(3, new Vector4(0, 0, 0, 1));
            for (int i = 0; i < 12; i++)
            {
                var it = m.inverse.transpose;
                for (int r = 0; r < 3; r++) m.SetRow(r, (m.GetRow(r) + it.GetRow(r)) * 0.5f);
                m.SetRow(3, new Vector4(0, 0, 0, 1));
            }
            return (((Vector3)m.GetRow(0)).normalized, ((Vector3)m.GetRow(1)).normalized, ((Vector3)m.GetRow(2)).normalized);
        }

        Vector3 Map(Vector3 v) => new Vector3(Vector3.Dot(RowX, v), Vector3.Dot(RowY, v), Vector3.Dot(RowZ, v));

        /// <summary>正面からの回転を「軸（単位ベクトル、回転は正の向き）」と角度にする。8° 未満なら false</summary>
        static bool Motion(Quaternion rest, Quaternion q, out Vector3 axis, out float angle)
        {
            var rel = q * Quaternion.Inverse(rest);
            rel.ToAngleAxis(out angle, out axis);
            if (angle > 180f) { angle = 360f - angle; axis = -axis; }
            return angle >= 8f && axis.sqrMagnitude > 0.5f;
        }

        /// <summary>回転軸が、いままでの読み方ではどの動きだったか（上下 / 左右 / ひねり と向き）</summary>
        static string ReadAs(Vector3 a)
        {
            float ax = Mathf.Abs(a.x), ay = Mathf.Abs(a.y), az = Mathf.Abs(a.z);
            string name; bool plus;
            if (ax >= ay && ax >= az) { name = "上下"; plus = a.x < 0; }
            else if (ay >= az) { name = "左右"; plus = a.y > 0; }
            else { name = "ひねり"; plus = a.z < 0; }
            float main = Mathf.Max(ax, Mathf.Max(ay, az));
            return $"{name}の{(plus ? "＋" : "－")}" + (main < 0.85f ? "（ななめ）" : "");
        }

        // ---------------------------------------------------------------- 保存（slot = "" が右手、".2" が左手）
        static string K(string slot, string k) => "axisFix." + slot + k;

        public void Save(string slot)
        {
            PlayerPrefs.SetFloat(K(slot, "rw"), Rest.w); PlayerPrefs.SetFloat(K(slot, "rx"), Rest.x);
            PlayerPrefs.SetFloat(K(slot, "ry"), Rest.y); PlayerPrefs.SetFloat(K(slot, "rz"), Rest.z);
            Put(slot, "X", RowX); Put(slot, "Y", RowY); Put(slot, "Z", RowZ);
            PlayerPrefs.SetFloat(K(slot, "quality"), Quality);
            PlayerPrefs.Save();
        }

        public static GunAxisFix Load(string slot)
        {
            if (!PlayerPrefs.HasKey(K(slot, "quality"))) return null;
            return new GunAxisFix
            {
                Rest = new Quaternion(PlayerPrefs.GetFloat(K(slot, "rx")), PlayerPrefs.GetFloat(K(slot, "ry")), PlayerPrefs.GetFloat(K(slot, "rz")), PlayerPrefs.GetFloat(K(slot, "rw"))),
                RowX = Get(slot, "X"), RowY = Get(slot, "Y"), RowZ = Get(slot, "Z"),
                Quality = PlayerPrefs.GetFloat(K(slot, "quality")),
            };
        }

        public static void Delete(string slot)
        {
            foreach (var k in new[] { "rw", "rx", "ry", "rz", "quality" }) PlayerPrefs.DeleteKey(K(slot, k));
            foreach (var r in new[] { "X", "Y", "Z" }) foreach (var c in "xyz") PlayerPrefs.DeleteKey(K(slot, r + c));
            PlayerPrefs.Save();
        }

        static void Put(string slot, string k, Vector3 v) { PlayerPrefs.SetFloat(K(slot, k + "x"), v.x); PlayerPrefs.SetFloat(K(slot, k + "y"), v.y); PlayerPrefs.SetFloat(K(slot, k + "z"), v.z); }
        static Vector3 Get(string slot, string k) => new Vector3(PlayerPrefs.GetFloat(K(slot, k + "x")), PlayerPrefs.GetFloat(K(slot, k + "y")), PlayerPrefs.GetFloat(K(slot, k + "z")));
    }
}
