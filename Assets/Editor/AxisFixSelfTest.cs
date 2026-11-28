using TsuriIto;
using UnityEditor;
using UnityEngine;

/// <summary>
/// 軸の修正（GunAxisFix）の計算の自己テスト。メニュー TsuriIto > Self Test Axis Fix、
/// またはコマンドラインの -executeMethod AxisFixSelfTest.Run（失敗すると終了コード 1）。
/// センサーの取り付け向き・世界の向き・クォータニオンの約束をランダムに変えて、
/// 「4 つの動きを記録 → 修正後の姿勢が実際の銃の姿勢と同じになるか」を確かめる。
/// </summary>
public static class AxisFixSelfTest
{
    [MenuItem("TsuriIto/Self Test Axis Fix")]
    public static void Run()
    {
        var rng = new System.Random(1);
        Quaternion RandRot() => Quaternion.Euler((float)rng.NextDouble() * 360f, (float)rng.NextDouble() * 360f, (float)rng.NextDouble() * 360f);
        float RandAng(float a) => ((float)rng.NextDouble() * 2f - 1f) * a;

        int fails = 0;
        // ブレなし（計算が正しいか: ほぼ 0° のはず）と、手で持ったくらいのブレ（記録ごとに ±1.5°）
        foreach (var (wobble, limit) in new[] { (0f, 0.5f), (1.5f, 8f) })
        {
        int cases = 0;
        float worst = 0;
        for (int c = 0; c < 200; c++)
        {
            bool conj = c % 2 == 1;            // クォータニオンの約束が逆（本体 → 世界）
            Quaternion sw = RandRot(), sb = RandRot();   // センサーの世界の向き・取り付け向き
            float drift = 0;
            Quaternion Raw(Quaternion g)
            {
                var q = sw * Quaternion.Euler(0, drift, 0) * g * sb;
                return conj ? Quaternion.Inverse(q) : q;
            }
            // 記録（少しブレを入れる）
            Quaternion Wobble() => Quaternion.Euler(RandAng(wobble), RandAng(wobble), RandAng(wobble));
            var raw = new[]
            {
                Raw(Wobble()),
                Raw(Quaternion.Euler(-45, 0, 0) * Wobble()),   // 銃口を上へ
                Raw(Quaternion.Euler(0, 45, 0) * Wobble()),    // 銃口を右へ
                Raw(Quaternion.Euler(0, 0, -45) * Wobble()),   // 右へひねる（上が右へ倒れる）
            };
            var (fix, err, _) = GunAxisFix.Solve(raw);
            cases++;
            if (fix == null) { fails++; Debug.LogError($"case {c}: solve failed: {err}"); continue; }

            // 向きがずれたあと（ヨーのドリフト）に正面リセットしても合うか
            drift = RandAng(60f);
            fix.Recenter(Raw(Quaternion.identity));
            for (int k = 0; k < 20; k++)
            {
                var g = Quaternion.Euler(RandAng(35f), RandAng(50f), RandAng(40f));
                var got = fix.Apply(Raw(g));
                float errDeg = Mathf.Max(Vector3.Angle(got * Vector3.forward, g * Vector3.forward), Vector3.Angle(got * Vector3.up, g * Vector3.up));
                worst = Mathf.Max(worst, errDeg);
                if (errDeg > limit) { fails++; Debug.LogError($"wobble {wobble}: case {c} (conj={conj}): pose off by {errDeg:0.0}°"); break; }
            }
        }
        Debug.Log($"AxisFixSelfTest: wobble ±{wobble}°: {cases} cases, worst error {worst:0.0}°");
        }

        // まぜた動きは失敗として扱うか
        var bad = GunAxisFix.Solve(new[] { Quaternion.identity, Quaternion.Euler(-20, 20, 0), Quaternion.Euler(0, 30, 0), Quaternion.Euler(0, 0, -30) });
        bool rejectsMixed = bad.fix == null;
        if (!rejectsMixed) { fails++; Debug.LogError("mixed motion was accepted"); }

        fails += ZeroTest(rng);
        Debug.Log($"AxisFixSelfTest: mixed rejected={rejectsMixed}, fails={fails}");
        if (Application.isBatchMode) EditorApplication.Exit(fails == 0 ? 0 : 1);
    }

    /// <summary>回り続け（一定の速さのドリフト）を測って打ち消し、初期値からの差が正しく出るか</summary>
    static int ZeroTest(System.Random rng)
    {
        int fails = 0;
        float worst = 0;
        for (int c = 0; c < 50; c++)
        {
            var axis = new Vector3((float)rng.NextDouble() - 0.5f, (float)rng.NextDouble() - 0.5f, (float)rng.NextDouble() - 0.5f).normalized;
            float speed = 0.05f + (float)rng.NextDouble() * 2f;   // °/秒
            var sw = Quaternion.Euler((float)rng.NextDouble() * 360f, (float)rng.NextDouble() * 360f, 0);
            Quaternion Raw(Quaternion g, float t) => Quaternion.AngleAxis(speed * t, axis) * sw * g;

            // 置いたまま 5 秒（60 回/秒）
            var q = new Quaternion[300]; var t = new float[300];
            var desk = Quaternion.Euler(10, 70, 5);
            for (int i = 0; i < 300; i++) { t[i] = 3f + i / 60f; q[i] = Raw(desk, t[i]); }
            var (rate, err) = GunZero.MeasureDrift(q, t, 300);
            if (err != null) { fails++; Debug.LogError($"zero case {c}: {err}"); continue; }
            var z = new GunZero { HasDrift = true, DriftDegPerSec = rate, DriftRefTime = 8f };

            // 初期値を確定（銃は正面）→ 以降の姿勢は、正面からの差になるか（時間がたっても回らないか）
            z.Pose0 = z.Compensate(Raw(Quaternion.identity, 10f), 10f); z.HasPose = true;
            for (int k = 0; k < 20; k++)
            {
                float time = 10f + k * 30f;   // 10 分まで
                var g = Quaternion.Euler(((float)rng.NextDouble() - 0.5f) * 60f, ((float)rng.NextDouble() - 0.5f) * 90f, ((float)rng.NextDouble() - 0.5f) * 60f);
                // ここでの「ゲームの姿勢」= 補正後の生の値そのもの（軸の設定がちょうど合っている場合）
                var got = z.Apply(z.Compensate(Raw(g, time), time));
                // 正面を基準にした差。補正は「基準の時刻（8 秒）のセンサーの向き」にそろえるので、その向きで見た回転になる
                var w = Quaternion.AngleAxis(speed * 8f, axis) * sw;
                var want = w * g * Quaternion.Inverse(w);
                float e = Quaternion.Angle(got, want);
                worst = Mathf.Max(worst, e);
                if (e > 0.5f) { fails++; Debug.LogError($"zero case {c}: off by {e:0.00}° at {time:0}s (drift {speed:0.00}°/s)"); break; }
            }
        }
        // 動かしたら失敗になるか
        var mq = new Quaternion[300]; var mt = new float[300];
        for (int i = 0; i < 300; i++) { mt[i] = i / 60f; mq[i] = Quaternion.Euler(0, Mathf.Sin(i / 30f) * 10f, 0); }
        bool rejectsMoving = GunZero.MeasureDrift(mq, mt, 300).error != null;
        if (!rejectsMoving) { fails++; Debug.LogError("moving gun was accepted as drift"); }
        Debug.Log($"AxisFixSelfTest: zero/drift worst error {worst:0.00}°, moving rejected={rejectsMoving}");
        return fails;
    }
}
