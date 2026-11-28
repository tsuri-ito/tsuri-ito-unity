using UnityEngine;
using UnityEngine.InputSystem;

namespace TsuriIto
{
    /// <summary>
    /// 的を狙うキャリブレーション。画面に出る 3 つの的（中央・上・右）を順に銃で狙い、トリガーを引くだけ。
    /// 計算は GunPoseCalibration.SolveFromTargets（加速度で重力＝上を測るので、小さな動きで決まる）。
    /// </summary>
    public class CalibrationWizard : MonoBehaviour
    {
        public static bool Active { get; private set; }
        public GameSession Session;
        /// <summary>結果のメッセージ（DevTools のパネルにも出す）</summary>
        public string ResultMessage { get; private set; }

        struct Step { public string title, hint; public float pitch, yaw; }
        static readonly Step[] Steps =
        {
            new Step { title = "まんなかの的を狙って", hint = "いつもの構え方で、銃をまっすぐ持つ", pitch = 0f, yaw = 0f },
            new Step { title = "上の的を狙って", hint = "ひねらずに、銃口だけ少し上げる", pitch = 18f, yaw = 0f },
            new Step { title = "右の的を狙って", hint = "高さはそのまま、右へ向ける", pitch = 0f, yaw = 26f },
        };

        const int Buffer = 15;
        readonly Quaternion[] qBuf = new Quaternion[Buffer];
        readonly Vector3[] aBuf = new Vector3[Buffer];
        int bufCount, bufHead;
        int step;
        readonly Quaternion[] q = new Quaternion[3];
        readonly Vector3[] a = new Vector3[3];
        string warning;
        float flash, warningTimer;
        bool subscribed;
        GUIStyle title, hint, small, btn;
        Texture2D ring, dot, white;

        public void Begin()
        {
            target = Session.DevAim;
            Active = true; step = 0; warning = null; bufCount = 0; ResultMessage = null;
        }

        AimInput target;   // キャリブレーションする銃（右手 / 左手）

        public void Cancel() { Active = false; }

        void Update()
        {
            if (!subscribed && Session != null) { Session.Aim.TriggerPressed += () => { if (Active && target == Session.Aim) Capture(); };
                                                          Session.Aim2.TriggerPressed += () => { if (Active && target == Session.Aim2) Capture(); }; subscribed = true; }
            flash -= Time.deltaTime; warningTimer -= Time.deltaTime;
            if (!Active) return;
            var aim = target;
            if (!aim.UsingGun) { Active = false; ResultMessage = "<color=#f97>銃がつながっていません</color>"; return; }

            var g = aim.Receiver.GetGun(aim.GunId);
            qBuf[bufHead] = aim.CompensatedRaw;   // 回り続けの補正をかけた値で記録する
            aBuf[bufHead] = g.RawAccel;
            bufHead = (bufHead + 1) % Buffer;
            bufCount = Mathf.Min(bufCount + 1, Buffer);

            var kb = Keyboard.current;
            if (kb != null && (kb.enterKey.wasPressedThisFrame || kb.spaceKey.wasPressedThisFrame)) Capture();
            if (kb != null && kb.escapeKey.wasPressedThisFrame) Cancel();
        }

        /// <summary>この 15 サンプル（約 0.15〜0.25 秒）でどれだけ動いたか（度）</summary>
        float Motion()
        {
            float max = 0;
            for (int i = 0; i < bufCount; i++) max = Mathf.Max(max, Quaternion.Angle(qBuf[i], qBuf[(bufHead + Buffer - 1) % Buffer]));
            return max;
        }

        void Capture()
        {
            if (!Active || bufCount < Buffer) return;
            if (Motion() > 2.5f) { warning = "動いています。止めてからトリガーを引いてください"; warningTimer = 2.5f; return; }
            Vector3 acc = Vector3.zero;
            for (int i = 0; i < bufCount; i++) acc += aBuf[i];
            q[step] = qBuf[(bufHead + Buffer - 1) % Buffer];
            a[step] = acc / bufCount;
            target.LedBlink(1);
            flash = 0.4f;
            warning = null;
            if (++step < Steps.Length) return;

            Active = false;
            var (c, err) = GunPoseCalibration.SolveFromTargets(q[0], a[0], q[1], a[1], q[2]);
            if (c == null) { ResultMessage = "<color=#f97>失敗: " + err + "</color>"; return; }
            target.SetPoseCalibration(c);   // 保存して、まんなかの的の向きを正面にする
            target.LedBlink(3);
            ResultMessage = $"<color=#7f7>キャリブレーション完了（一致度 {c.Quality:0.00}）。保存しました。</color>\n銃を動かして、モデルと照準がついてくるか確かめてください";
            Session.Hud.Toast("キャリブレーション完了!");
        }

        // ---------------------------------------------------------------- 画面
        void Styles()
        {
            if (title != null) return;
            title = new GUIStyle { fontSize = 44, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, normal = { textColor = Color.white }, richText = true };
            hint = new GUIStyle(title) { fontSize = 24, fontStyle = FontStyle.Normal };
            small = new GUIStyle(hint) { fontSize = 20, normal = { textColor = new Color(1f, 0.85f, 0.5f) } };
            btn = new GUIStyle(GUI.skin.button) { fontSize = 20 };
            ring = CardboardArt.Circle(new Color(1, 1, 1, 0.15f), new Color(1f, 0.3f, 0.2f), 0.14f);
            dot = CardboardArt.Circle(new Color(1f, 0.3f, 0.2f), new Color(1f, 1f, 1f), 0.3f);
            white = Texture2D.whiteTexture;
        }

        void OnGUI()
        {
            if (!Active) return;
            Styles();
            GUI.depth = -20;
            float s = Screen.height / 720f;
            float W = Screen.width / s;
            GUI.matrix = Matrix4x4.Scale(new Vector3(s, s, 1));

            // 背景を少し暗く
            GUI.color = new Color(0, 0, 0, 0.35f);
            GUI.DrawTexture(new Rect(0, 0, W, 720), white);
            GUI.color = Color.white;

            // 的
            var cam = Session.Stage.Cam;
            for (int i = 0; i < Steps.Length; i++)
            {
                var dir = cam.transform.rotation * Quaternion.Euler(-Steps[i].pitch, Steps[i].yaw, 0) * Vector3.forward;
                var sp = cam.WorldToScreenPoint(cam.transform.position + dir * 10f);
                var p = new Vector2(sp.x, Screen.height - sp.y) / s;
                bool current = i == step, done = i < step;
                float size = current ? 150f + Mathf.Sin(Time.time * 4f) * 8f : 70f;
                GUI.color = done ? new Color(0.4f, 1f, 0.5f, 0.8f) : current ? Color.white : new Color(1, 1, 1, 0.3f);
                GUI.DrawTexture(new Rect(p.x - size / 2, p.y - size / 2, size, size), ring);
                GUI.DrawTexture(new Rect(p.x - size * 0.12f, p.y - size * 0.12f, size * 0.24f, size * 0.24f), dot);
                if (done) GUI.Label(new Rect(p.x - 40, p.y - 20, 80, 40), "OK", hint);
            }
            GUI.color = Color.white;

            // 説明
            var st = Steps[step];
            // 説明は下側に置く（上の的と重ならないように）
            GUI.Label(new Rect(0, 470, W, 60), $"{step + 1} / {Steps.Length}   {st.title}", title);
            GUI.Label(new Rect(0, 530, W, 36), st.hint, hint);
            GUI.Label(new Rect(0, 566, W, 36), "銃を止めて <b>トリガー</b>（または Enter）", hint);
            if (warningTimer > 0 && warning != null) GUI.Label(new Rect(0, 604, W, 34), warning, small);
            float motion = Motion();
            GUI.Label(new Rect(0, 640, W, 30), motion > 2.5f ? "● 動いています" : "● 止まっています", new GUIStyle(small) { normal = { textColor = motion > 2.5f ? new Color(1f, 0.6f, 0.5f) : new Color(0.5f, 1f, 0.6f) } });
            if (GUI.Button(new Rect(W / 2 - 90, 672, 180, 40), "やめる (Esc)", btn)) Cancel();

            if (flash > 0)
            {
                GUI.color = new Color(1, 1, 1, flash);
                GUI.DrawTexture(new Rect(0, 0, W, 720), white);
                GUI.color = Color.white;
            }
        }
    }
}
