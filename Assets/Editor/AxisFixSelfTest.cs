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

        Debug.Log($"AxisFixSelfTest: mixed rejected={rejectsMixed}, fails={fails}");
        if (Application.isBatchMode) EditorApplication.Exit(fails == 0 ? 0 : 1);
    }
}
