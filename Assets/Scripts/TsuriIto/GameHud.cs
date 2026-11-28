using System.Collections.Generic;
using System.Linq;
using TsuriIto.Net;
using UnityEngine;
using UnityEngine.InputSystem;

namespace TsuriIto
{
    /// <summary>画面の文字・ボタン（IMGUI）。段ボールに手書きしたような色づかい</summary>
    public class GameHud : MonoBehaviour
    {
        public GameSession Session;

        /// <summary>マウスがメニューの上にある（クリックで網を撃たない）</summary>
        public bool MenuOpen { get; private set; }

        class Popup { public Vector3 world; public string text; public Color color; public float t; public float size; }
        readonly List<Popup> popups = new List<Popup>();
        readonly List<Rect> panels = new List<Rect>();
        string banner; float bannerTimer; Color bannerColor;
        string toast; float toastTimer;
        float recenterFlash;
        string recenterText = "正面リセット!";

        // 演出用
        readonly Dictionary<byte, float> shownScore = new Dictionary<byte, float>();
        readonly Dictionary<byte, float> scoreBump = new Dictionary<byte, float>();
        readonly Dictionary<byte, int[]> tally = new Dictionary<byte, int[]>();   // プレイヤーごとの、種類別の捕獲数
        /// <summary>リザルトの内訳（プレイヤーごと）</summary>
        class Breakdown
        {
            public readonly List<byte> order = new List<byte>();   // 捕まえた順（山積みに使う）
            public int catchPoints;   // 捕獲の得点（コンボ込み）
            public int basePoints;    // 捕獲の得点（コンボなし）
            public int hitPoints;     // 何発も要る魚に当てたボーナス
            public int misses, missPoints;
            public int junkPoints;   // ゴミのマイナス
        }
        readonly Dictionary<byte, Breakdown> breakdown = new Dictionary<byte, Breakdown>();
        Breakdown BD(byte id) { if (!breakdown.TryGetValue(id, out var b)) breakdown[id] = b = new Breakdown(); return b; }
        bool pileStarted;
        float junkFlash;   // ゴミを取ったときの赤いふち
        GamePhase lastPhase = GamePhase.Lobby;
        /// <summary>タイトルで「ふたりで対戦」の準備画面を開いている</summary>
        bool versusSetup;
        /// <summary>ふたり対戦：スコアの横に飛び出す「+100」</summary>
        class ScoreFloat { public byte player; public string text; public float t; }
        readonly List<ScoreFloat> scoreFloats = new List<ScoreFloat>();
        int lastLeader = -1;
        // 段階が変わったときのカットイン（斜めの帯 + 集中線 + 大きな文字）
        string cutTitle, cutSub; Color cutColor; float cutT = -1f;
        const float CutLen = 1.7f;   // ふたり対戦：いまリードしている人（逆転の判定）
        float phaseTime, bannerAge;

        GUIStyle box, label, big, button, field, small;
        Texture2D boardTex, boardDarkTex, white;
        static readonly Color Ink = new Color(0.22f, 0.14f, 0.08f);

        void Start()
        {
            Session.Aim.Recentered += () => { recenterFlash = 1.2f; recenterText = "正面リセット!"; };
            // 長押しで初期値を確定したとき（右手・左手とも）
            Session.Aim.ZeroSetByHold += () => { recenterFlash = 1.5f; recenterText = "初期値を確定!"; };
            if (Session.Aim2 != null) Session.Aim2.ZeroSetByHold += () => { recenterFlash = 1.5f; recenterText = "左手 初期値を確定!"; };
        }

        public void Toast(string msg) { toast = msg; toastTimer = 3f; }

        /// <summary>前のゲームの表示（ポップアップ・バナー・スコアの数字など）を全部消す。モードを切り替えるたびに呼ぶ</summary>
        public void ResetForNewMode()
        {
            popups.Clear(); scoreFloats.Clear(); tally.Clear(); breakdown.Clear(); pileStarted = false; Session.Pile?.Clear(); cutT = -1f;
            shownScore.Clear(); scoreBump.Clear();
            bannerTimer = 0; recenterFlash = 0;
            lastPhase = GamePhase.Lobby; phaseTime = 0; lastLeader = -1;
        }
        /// <summary>タイトルの「ふたりで対戦」の準備画面を開く（自動テスト用）</summary>
        public void OpenVersusSetup() => versusSetup = true;

        public void OnGameEvent(GameEvent e)
        {
            var sp = FishSpecies.Get(e.Species);
            var color = GameView.PlayerColors[Mathf.Clamp(e.Player, 0, 3)];
            switch (e.Type)
            {
                case GameEventType.Catch:
                {
                    int combo = Session.State?.GetPlayer(e.Player)?.Combo ?? 0;
                    string mult = combo > 0 ? $"  x{Balance.ComboMultiplier[combo]:0.0}" : "";
                    string who = Session.Versus ? Tag(e.Player) + " " : "";
                    popups.Add(new Popup { world = e.Pos, text = e.Points > 0 ? $"{who}{sp.Name} +{e.Points}{mult}" : sp.Name + " ゲット!", color = color, size = e.Points >= 1000 ? 1.6f : 1f });
                    if (Session.Versus && e.Points > 0) scoreFloats.Add(new ScoreFloat { player = e.Player, text = $"+{e.Points}", t = 0 });
                    if (e.Points > 0)
                    {
                        if (!tally.TryGetValue(e.Player, out var counts)) tally[e.Player] = counts = new int[FishSpecies.All.Length];
                        counts[e.Species]++;
                        var b = BD(e.Player);
                        b.order.Add(e.Species); b.catchPoints += e.Points; b.basePoints += sp.Points;
                    }
                }
                    if (sp.Pattern == FishPattern.Maguro) ShowBanner($"{PlayerName(e.Player)} がマグロを釣り上げた!!", color);
                    break;
                case GameEventType.Hit:
                    popups.Add(new Popup { world = e.Pos, text = $"{(Session.Versus ? Tag(e.Player) + " " : "")}HIT! あと{HpLeftText(e)}", color = color, size = 0.8f });
                    if (Session.Versus && e.Points > 0) scoreFloats.Add(new ScoreFloat { player = e.Player, text = $"+{e.Points}", t = 0 });
                    BD(e.Player).hitPoints += e.Points;
                    break;
                case GameEventType.Junk:
                {
                    // ゴミ：赤く大きく「ゴミ… -300」、画面のふちが赤く光る
                    popups.Add(new Popup { world = e.Pos, text = $"{(Session.Versus ? Tag(e.Player) + " " : "")}{sp.Name}… {e.Points}", color = new Color(1f, 0.25f, 0.2f), size = 1.35f });
                    if (Session.Versus) scoreFloats.Add(new ScoreFloat { player = e.Player, text = $"{e.Points}", t = 0 });
                    if (!tally.TryGetValue(e.Player, out var jc)) tally[e.Player] = jc = new int[FishSpecies.All.Length];
                    jc[e.Species]++;
                    var jb = BD(e.Player); jb.order.Add(e.Species); jb.junkPoints += e.Points;
                    if (Session.IsLocalPlayer(e.Player)) junkFlash = 1f;
                    break;
                }
                case GameEventType.Miss:
                    // 外した：赤い「ミス -20」。回数が増えて大きくひかれるほど文字も大きく
                    popups.Add(new Popup { world = e.Pos, text = $"{(Session.Versus ? Tag(e.Player) + " " : "")}ミス{(e.Points < 0 ? " " + e.Points : "!")}", color = new Color(1f, 0.25f, 0.2f),
                                           size = Mathf.Lerp(0.75f, 1.5f, Mathf.InverseLerp(1f, 15f, e.FishId)) });   // 外した回数が多いほど大きく
                    if (Session.Versus && e.Points < 0) scoreFloats.Add(new ScoreFloat { player = e.Player, text = $"{e.Points}", t = 0 });
                    { var b = BD(e.Player); b.misses++; b.missPoints += e.Points; }
                    break;
                case GameEventType.MaguroAppear: if (cutT < 0 || cutT > CutLen) ShowBanner("マグロ出現! 3発当てろ!", new Color(1f, 0.85f, 0.2f)); break;
                case GameEventType.RoundStart: ShowBanner("スタート!", Color.white); tally.Clear(); breakdown.Clear(); pileStarted = false; Session.Pile?.Clear(); lastLeader = -1; break;
                case GameEventType.RoundEnd: ShowBanner("しゅうりょう!", Color.white); break;
                case GameEventType.SardineStorm: break;   // カットインで知らせる
                case GameEventType.StageChange:
                    switch ((RoundStage)e.Species)
                    {
                        case RoundStage.Storm: CutIn("イワシの大群だーっ!!", "どこを撃っても取れる! 撃ちまくれ!", new Color(0.2f, 0.55f, 0.95f)); break;
                        case RoundStage.Finale: CutIn("マグロ来襲!!", $"{FishSpecies.All[4].Points}点が 2 匹! 3 発当てて釣り上げろ!", new Color(0.95f, 0.7f, 0.1f)); break;
                    }
                    break;
                case GameEventType.SardineLeave: break;   // すぐマグロ出現のバナーが出るので、ここでは出さない
            }
        }

        string HpLeftText(GameEvent e)
        {
            var f = Session.State?.Fish.FirstOrDefault(x => x.Id == e.FishId);
            return f != null ? $"{f.Hp}発" : "少し";
        }

        void CutIn(string title, string sub, Color c) { cutTitle = title; cutSub = sub; cutColor = c; cutT = 0f; }

        string PlayerName(int id) => Session.State?.GetPlayer(id)?.Name ?? $"P{id + 1}";
        /// <summary>ふたり対戦の呼び名（1P / 2P）</summary>
        static string Tag(int id) => $"{id + 1}P";
        static Color PColor(int id) => GameView.PlayerColors[Mathf.Clamp(id, 0, 3)];
        void ShowBanner(string s, Color c)
        {
            if (Session.State?.Phase == GamePhase.Result && s != "しゅうりょう!") return;   // 結果発表の上には出さない
            banner = s; bannerTimer = 2.2f; bannerColor = c; bannerAge = 0;
        }

        /// <summary>出てくるときに大きく → 元の大きさ、と弾む倍率</summary>
        static float PopScale(float t, float overshoot = 1.3f)
        {
            if (t < 0.12f) return Mathf.Lerp(0.3f, overshoot, t / 0.12f);
            return Mathf.Lerp(overshoot, 1f, Mathf.Clamp01((t - 0.12f) / 0.18f));
        }

        void Update()
        {
            foreach (var p in popups) { p.t += Time.deltaTime; p.world += Vector3.up * Time.deltaTime * 1.2f; }
            foreach (var f in scoreFloats) f.t += Time.deltaTime;
            if (cutT >= 0) { cutT += Time.deltaTime; if (cutT > CutLen) cutT = -1f; }
            junkFlash = Mathf.Max(0, junkFlash - Time.deltaTime * 1.6f);
            scoreFloats.RemoveAll(f => f.t > 1.1f);
            if (Session.Mode != SessionMode.Title) versusSetup = false;
            CheckLeadChange();
            popups.RemoveAll(p => p.t > 1.4f);
            bannerTimer -= Time.deltaTime; toastTimer -= Time.deltaTime; recenterFlash -= Time.deltaTime; bannerAge += Time.deltaTime;

            var st = Session.State;
            if (st != null)
            {
                if (st.Phase != lastPhase) { lastPhase = st.Phase; phaseTime = 0; }
                phaseTime += Time.deltaTime;
                // スコアは数字がくるくる増えていくように
                foreach (var p in st.Players)
                {
                    shownScore.TryGetValue(p.Id, out float shown);
                    if (p.Score < shown) shown = p.Score;   // 新しいラウンドで 0 に戻ったとき
                    if (p.Score > shown)
                    {
                        shown = Mathf.MoveTowards(shown, p.Score, Mathf.Max(60f, (p.Score - shown) * 6f) * Time.deltaTime);
                        scoreBump[p.Id] = 1f;
                    }
                    shownScore[p.Id] = shown;
                    if (scoreBump.TryGetValue(p.Id, out float b)) scoreBump[p.Id] = Mathf.MoveTowards(b, 0, Time.deltaTime * 3f);
                }
            }

            var mouse = Mouse.current;
            if (mouse != null)
            {
                var mp = mouse.position.ReadValue();
                var guiPos = new Vector2(mp.x, Screen.height - mp.y) / Scale;
                MenuOpen = Session.Mode == SessionMode.Title || panels.Any(r => r.Contains(guiPos)) || (AttractionFlow.Active && Session.State?.Phase == GamePhase.Result);
                if (MenuOpen && mouse.leftButton.wasPressedThisFrame) Session.Audio?.Play(Session.Audio.Click, 0.6f);
            }
            if (Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame && Session.Mode != SessionMode.Title && !DevTools.IsOpen) Session.BackToTitle();
        }

        /// <summary>ふたり対戦で、リードしている人が入れ替わったら「逆転!」</summary>
        void CheckLeadChange()
        {
            var s = Session.State;
            if (!Session.Versus || s == null || s.Phase != GamePhase.Playing) return;
            var a = s.GetPlayer(0); var b = s.GetPlayer(1);
            if (a == null || b == null || a.Score == b.Score) return;
            int leader = a.Score > b.Score ? 0 : 1;
            if (lastLeader >= 0 && leader != lastLeader) ShowBanner($"{Tag(leader)} {PlayerName(leader)} が逆転!", PColor(leader));
            lastLeader = leader;
        }

        // ---------------------------------------------------------------- 描画
        float Scale => Screen.height / 720f;
        float W => Screen.width / Scale;
        const float H = 720f;

        void Styles()
        {
            if (box != null) return;
            // フォントは Unity 標準（日本語は OS のフォントに自動で切り替わる）。
            // CreateDynamicFontFromOSFont を複数スタイルで使うと文字が化けたため使わない
            white = Tex(Color.white);
            boardTex = Tex(new Color(0.80f, 0.63f, 0.42f, 0.95f));
            boardDarkTex = Tex(new Color(0.55f, 0.40f, 0.25f, 0.95f));
            box = new GUIStyle { normal = { background = boardTex }, border = new RectOffset(2, 2, 2, 2), padding = new RectOffset(16, 16, 12, 12) };
            label = new GUIStyle { fontSize = 22, normal = { textColor = Ink }, wordWrap = true, richText = true };
            small = new GUIStyle(label) { fontSize = 16 };
            big = new GUIStyle(label) { fontSize = 64, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, normal = { textColor = Color.white } };
            button = new GUIStyle { fontSize = 24, alignment = TextAnchor.MiddleCenter, padding = new RectOffset(10, 10, 8, 8),
                normal = { background = boardDarkTex, textColor = Color.white }, hover = { background = Tex(new Color(0.85f, 0.45f, 0.2f)), textColor = Color.white },
                active = { background = Tex(new Color(0.65f, 0.30f, 0.1f)), textColor = Color.white } };
            field = new GUIStyle(GUI.skin.textField) { fontSize = 22, padding = new RectOffset(8, 8, 6, 6) };
        }

        static Texture2D Tex(Color c) { var t = new Texture2D(1, 1); t.SetPixel(0, 0, c); t.Apply(); return t; }

        void OnGUI()
        {
            Styles();
            panels.Clear();
            GUI.matrix = Matrix4x4.Scale(new Vector3(Scale, Scale, 1));

            var s = Session.State;
            if (DevTools.IsOpen) { DrawControllerStatus(); return; }   // 銃モデルが隠れないよう、ゲームの表示は消す
            switch (Session.Mode)
            {
                case SessionMode.Title:
                    // ふだんはアトラクションの流れ（AttractionFlow）がタイトルを描く。係員用メニューのときだけ、いつものメニュー
                    if (AttractionFlow.StaffMenu) { if (versusSetup) DrawVersusSetup(); else DrawTitle(); }
                    break;
                case SessionMode.Client when Session.Client.PlayerId < 0: DrawRoomList(); break;
                default:
                    if (s != null) DrawGame(s);
                    break;
            }

            // ポップアップ（ワールド → 画面）
            foreach (var p in popups)
            {
                var sp = Session.Stage.Cam.WorldToScreenPoint(p.world);
                if (sp.z < 0) continue;
                var pos = new Vector2(sp.x, Screen.height - sp.y) / Scale;
                pos.x = Mathf.Clamp(pos.x, 200, W - 200);
                pos.y = Mathf.Clamp(pos.y, 110, H - 60);
                float a = Mathf.Clamp01((1.4f - p.t) * 2.5f);
                int fs = Mathf.RoundToInt(30 * p.size * PopScale(p.t));
                Outlined(new Rect(pos.x - 250, pos.y - 40, 500, 80), p.text, fs, new Color(p.color.r, p.color.g, p.color.b, a));
            }
            if (bannerTimer > 0)
            {
                float ba = Mathf.Clamp01(bannerTimer * 3f);
                Outlined(new Rect(0, 140, W, 120), banner, Mathf.RoundToInt(56 * PopScale(bannerAge, 1.4f)), new Color(bannerColor.r, bannerColor.g, bannerColor.b, ba));
            }
            if (junkFlash > 0 && Session.Mode != SessionMode.Title)
            {
                GUI.color = new Color(0.9f, 0.1f, 0.05f, 0.35f * junkFlash);
                float t = 26f;
                GUI.DrawTexture(new Rect(0, 0, W, t), white); GUI.DrawTexture(new Rect(0, H - t, W, t), white);
                GUI.DrawTexture(new Rect(0, 0, t, H), white); GUI.DrawTexture(new Rect(W - t, 0, t, H), white);
                GUI.color = new Color(0.9f, 0.1f, 0.05f, 0.12f * junkFlash); GUI.DrawTexture(new Rect(0, 0, W, H), white);
                GUI.color = Color.white;
            }
            if (Session.Mode != SessionMode.Title) DrawCutIn();
            // タイトルでは「引き金を引いてスタート!」と重ならないよう、上に出す
            if (toastTimer > 0) { bool title = Session.Mode == SessionMode.Title; Outlined(new Rect(0, title ? 30 : H - 110, title ? W - 340 : W, 40), toast, title ? 20 : 24, Color.white); }   // タイトルは右上のバッジを避ける
            if (recenterFlash > 0) Outlined(new Rect(0, H * 0.5f + 40, W, 40), recenterText, 28, Color.white);
            DrawControllerStatus();
        }

        // ---------------------------------------------------------------- 見出しの文字（リッチな描き方）
        // 段ボールに貼ったステッカーのような文字：影 → 太い焦げ茶のふち → 白いふち → 上が明るいグラデーション → つや
        static Font headFont;
        static bool headFontTried;
        /// <summary>
        /// 見出しのフォント。Assets/Resources/Fonts/Head.ttf（または .otf）を置くと、それを使う（丸ゴシックの太字がおすすめ）。
        /// 無ければ Unity 標準（日本語は OS のフォント）。
        /// ※ Mac に入っているフォントを Font.CreateDynamicFontFromOSFont で読むと、IMGUI で別の文字列が描かれる不具合が出たので使わない
        /// </summary>
        public static Font HeadFont
        {
            get
            {
                if (headFontTried) return headFont;
                headFontTried = true;
                headFont = Resources.Load<Font>("Fonts/Head");
                return headFont;
            }
        }

        // 大きさごとに 1 つずつ作り、作ったあとは変えない（同じスタイルの大きさや色を描くたびに変えると、文字が化けることがあった）。
        // 色は GUI.color でつける（文字色は白のまま）
        readonly Dictionary<int, GUIStyle> headStyles = new Dictionary<int, GUIStyle>();
        GUIStyle HeadStyle(int size)
        {
            size = Mathf.Clamp(size, 8, 200);
            if (!headStyles.TryGetValue(size, out var st))
            {
                st = new GUIStyle { font = HeadFont, fontSize = size, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter,
                                    richText = false, wordWrap = false, clipping = TextClipping.Overflow, normal = { textColor = Color.white } };
                headStyles[size] = st;
            }
            return st;
        }

        static readonly Vector2[] Ring16 = Enumerable.Range(0, 16).Select(k => new Vector2(Mathf.Cos(k * Mathf.PI / 8f), Mathf.Sin(k * Mathf.PI / 8f))).ToArray();
        static readonly Vector2[] Ring8 = Enumerable.Range(0, 8).Select(k => new Vector2(Mathf.Cos(k * Mathf.PI / 4f), Mathf.Sin(k * Mathf.PI / 4f))).ToArray();

        /// <summary>見出しの文字。小さい文字（26 未満）は軽い描き方にする</summary>
        public void Outlined(Rect r, string text, int size, Color color)
        {
            if (string.IsNullOrEmpty(text)) return;
            if (size < 26) { OutlinedLight(r, text, size, color); return; }
            Sticker(r, text, size, color);
        }

        void OutlinedLight(Rect r, string text, int size, Color color)
        {
            var st = HeadStyle(size);
            var keep = GUI.color;
            GUI.color = new Color(Ink.r, Ink.g, Ink.b, color.a);
            foreach (var d in Ring8) GUI.Label(new Rect(r.x + d.x * 2f, r.y + d.y * 2f, r.width, r.height), text, st);
            GUI.color = color;
            GUI.Label(r, text, st);
            GUI.color = keep;
        }

        /// <summary>ステッカー風の文字を r の中央に描く</summary>
        public void Sticker(Rect r, string text, int size, Color fill)
        {
            var st = HeadStyle(size);
            var keep = GUI.color;
            float a = fill.a;
            float o = Mathf.Max(3f, size / 12f);   // ふちの太さ
            void L(float dx, float dy, Color c) { GUI.color = c; GUI.Label(new Rect(r.x + dx, r.y + dy, r.width, r.height), text, st); }
            // 1. 落ち影
            L(o * 0.5f, o * 1.6f, new Color(0.1f, 0.05f, 0.02f, 0.45f * a));
            // 2. 太い焦げ茶のふち
            var ink = new Color(0.25f, 0.13f, 0.05f, a);
            foreach (var d in Ring16) L(d.x * o, d.y * o, ink);
            // 3. 内側の白いふち（ステッカーの切り抜き）
            var edge = new Color(1f, 0.98f, 0.92f, a);
            foreach (var d in Ring8) L(d.x * o * 0.45f, d.y * o * 0.45f, edge);
            // 4. 中身：下は少し濃く、上半分は明るく（グラデーション）
            var dark = new Color(fill.r * 0.82f, fill.g * 0.78f, fill.b * 0.78f, a);
            var light = Color.Lerp(fill, Color.white, 0.35f); light.a = a;
            L(0, 0, dark);
            float mid = r.height * 0.5f + size * 0.02f;
            GUI.BeginGroup(new Rect(r.x, r.y, r.width, mid));
            GUI.color = light; GUI.Label(new Rect(0, 0, r.width, r.height), text, st);
            GUI.EndGroup();
            // 5. つや（文字の上のほうに細い白い帯）
            float top = r.height * 0.5f - size * 0.36f, band = size * 0.1f;
            GUI.BeginGroup(new Rect(r.x, r.y + top, r.width, band));
            GUI.color = new Color(1, 1, 1, 0.55f * a); GUI.Label(new Rect(0, -top, r.width, r.height), text, st);
            GUI.EndGroup();
            GUI.color = keep;
        }

        /// <summary>1 文字ずつ、ぽんぽんと弾んで出てくるステッカー文字（カットインの見出し用）。t = 出始めてからの秒数</summary>
        public void StickerPop(Rect r, string text, int size, Color fill, float t)
        {
            var st = HeadStyle(size);
            var widths = text.Select(ch => st.CalcSize(new GUIContent(ch.ToString())).x * 0.92f).ToArray();
            float total = widths.Sum();
            float x = r.center.x - total / 2f;
            for (int i = 0; i < text.Length; i++)
            {
                float ti = t - i * 0.035f;
                if (ti < 0) { x += widths[i]; continue; }
                // 下から飛び出して、少し行き過ぎて戻る。そのあとも少しだけ波打つ
                float pop = ti < 0.16f ? Mathf.Lerp(40f, -14f, ti / 0.16f) : Mathf.Lerp(-14f, 0f, Mathf.Clamp01((ti - 0.16f) / 0.12f));
                float wave = Mathf.Sin(Time.time * 6f - i * 0.6f) * 3f;
                float alpha = Mathf.Clamp01(ti * 10f) * fill.a;
                var cr = new Rect(x - size, r.y + pop + wave, widths[i] + size * 2f, r.height);
                Sticker(cr, text[i].ToString(), size, new Color(fill.r, fill.g, fill.b, alpha));
                x += widths[i];
            }
        }

        Rect Panel(Rect r)
        {
            panels.Add(r);
            GUI.Box(r, GUIContent.none, box);
            // 段ボールの波目
            var c = GUI.color; GUI.color = new Color(0, 0, 0, 0.05f);
            for (float x = r.x + 6; x < r.xMax; x += 12) GUI.DrawTexture(new Rect(x, r.y, 3, r.height), white);
            GUI.color = c;
            return new Rect(r.x + 20, r.y + 16, r.width - 40, r.height - 32);
        }

        void DrawTitle()
        {
            Outlined(new Rect(0, 60, W, 110), "マグロ銃 つりいと", 80, new Color(1f, 0.9f, 0.6f));
            Outlined(new Rect(0, 150, W, 40), "段ボールの海で、網を撃って魚をつかまえろ!", 26, Color.white);

            var inner = Panel(new Rect(W * 0.5f - 230, 210, 460, 500));
            GUILayout.BeginArea(inner);
            GUILayout.Label("なまえ", label);
            Session.PlayerName = GUILayout.TextField(Session.PlayerName ?? "", 12, field);
            GUILayout.Space(14);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("ひとりで遊ぶ", button, GUILayout.Height(54))) Session.StartSolo(false);
            if (GUILayout.Button("二丁拳銃", button, GUILayout.Height(54), GUILayout.Width(150))) Session.StartSolo(true);
            GUILayout.EndHorizontal();
            GUILayout.Space(8);
            if (GUILayout.Button("ふたりで対戦（通信なし）", button, GUILayout.Height(54))) versusSetup = true;
            GUILayout.Space(8);
            if (GUILayout.Button("ルームを作る（ホスト）", button, GUILayout.Height(54))) Session.CreateRoom();
            GUILayout.Space(8);
            if (GUILayout.Button("ルームをさがして入る", button, GUILayout.Height(54))) Session.SearchRooms();
            GUILayout.Space(12);
            GUILayout.Label("引き金・キャリブボタンで発射。銃を画面の正面に向けて長押し（1秒）で初期値を確定（R キーは左右だけ正面リセット）", small);
            GUILayout.Space(6);
            if (GUILayout.Button("デベロッパーツール（F1）", button, GUILayout.Height(40))) DevTools.Toggle();
            GUILayout.EndArea();
        }

        /// <summary>ふたり対戦の準備：ふたりの名前と、どの銃を使うか</summary>
        void DrawVersusSetup()
        {
            Outlined(new Rect(0, 50, W, 90), "ふたりで対戦", 64, new Color(1f, 0.9f, 0.6f));
            Outlined(new Rect(0, 125, W, 36), "1 台の Mac で、マグロ銃 2 丁で点数を競う（通信なし）", 24, Color.white);
            var inner = Panel(new Rect(W * 0.5f - 330, 180, 660, 500));
            GUILayout.BeginArea(inner);
            for (int i = 0; i < 2; i++)
            {
                var aim = i == 0 ? Session.Aim : Session.Aim2;
                var col = ColorUtility.ToHtmlStringRGB(PColor(i) * 0.75f);
                GUILayout.BeginHorizontal();
                GUILayout.Label($"<color=#{col}><b>{Tag(i)}</b></color>", new GUIStyle(label) { fontSize = 34 }, GUILayout.Width(70));
                GUILayout.BeginVertical();
                GUILayout.Label("なまえ", small);
                if (i == 0) Session.PlayerName = GUILayout.TextField(Session.PlayerName ?? "", 12, field);
                else Session.PlayerName2 = GUILayout.TextField(Session.PlayerName2 ?? "", 12, field);
                string gun = aim.UsingGun && aim.Receiver.IsConnected(aim.GunId) ? $"マグロ銃 {aim.Receiver.GetGun(aim.GunId).BoardName}"
                    : aim.Picking ? "銃の引き金を引いてください"
                    : i == 0 ? "銃なし（マウス 左クリック / Space で撃つ）" : "銃なし（マウス 右クリックで撃つ）";
                GUILayout.Label("使う銃: " + gun, small);
                GUILayout.EndVertical();
                GUILayout.EndHorizontal();
                GUILayout.Space(12);
            }
            GUILayout.Label("銃の決め方: F1 →「調整する銃」で 1P / 2P →「〜を使う」をクリック", small);
            GUILayout.Label("照準・網・点数の色: 1P = オレンジ、2P = 水色", small);
            GUILayout.Label($"サーバー: {TsuriIto.Server.ScoreServer.Current.Name}（つながっていれば、名前はスタート時にサーバーから受け取る）", small);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button($"対戦スタート（{Balance.RoundSeconds:0}秒）", button, GUILayout.Height(58))) { versusSetup = false; Session.StartVersus(); }
            GUILayout.Space(6);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("デベロッパーツール（F1）", button, GUILayout.Height(40))) DevTools.Toggle();
            if (GUILayout.Button("もどる", button, GUILayout.Height(40), GUILayout.Width(160))) versusSetup = false;
            GUILayout.EndHorizontal();
            GUILayout.EndArea();
        }

        void DrawRoomList()
        {
            var c = Session.Client;
            var inner = Panel(new Rect(W * 0.5f - 280, 120, 560, 480));
            GUILayout.BeginArea(inner);
            GUILayout.Label("<b>近くのルーム</b>（同じ Wi-Fi のホストを探しています…）", label);
            GUILayout.Space(8);
            if (c.Joined != null) GUILayout.Label($"「{c.Joined.Name}」に参加中…", label);
            else if (c.Rooms.Count == 0) GUILayout.Label("まだ見つかりません", small);
            foreach (var room in c.Rooms)
            {
                string phase = room.Phase == GamePhase.Lobby ? "待機中" : room.Phase == GamePhase.Result ? "結果発表中" : "ゲーム中";
                if (GUILayout.Button($"{room.Name}   コード {room.Code}   {room.Players}人  {phase}", button, GUILayout.Height(50)))
                    Session.JoinRoom(room, room.Code);
                GUILayout.Space(6);
            }
            if (!string.IsNullOrEmpty(c.Error)) GUILayout.Label("<color=#a00000>" + c.Error + "</color>", label);
            GUILayout.FlexibleSpace();
            GUILayout.Label("見つからないとき: 同じ Wi-Fi か、macOS のファイアウォールで受信を許可したかを確認", small);
            if (GUILayout.Button("もどる", button, GUILayout.Height(44))) Session.BackToTitle();
            GUILayout.EndArea();
        }

        void DrawGame(WorldState s)
        {
            int me = Session.LocalPlayerId;
            bool isHost = Session.Mode != SessionMode.Client;

            // ---- 上：時間とスコア
            var top = Panel(new Rect(16, 12, W - 32, 64));
            string time = s.Phase == GamePhase.Playing || s.Phase == GamePhase.Countdown ? $"のこり {Mathf.CeilToInt(s.TimeLeft)} 秒" : (s.Phase == GamePhase.Lobby ? "れんしゅう中" : "おわり");
            bool hurry = s.Phase == GamePhase.Playing && s.TimeLeft <= 10f;
            var timeStyle = new GUIStyle(label) { fontSize = 26 };
            if (hurry)
            {
                // 残り 10 秒：赤く、1 秒ごとにどくんと大きくなる
                float beat = 1f - Mathf.Repeat(s.TimeLeft, 1f);
                timeStyle.fontSize = Mathf.RoundToInt(26 + 10 * Mathf.Exp(-beat * 6f));
                timeStyle.normal.textColor = new Color(0.8f, 0.1f, 0.05f);
            }
            GUI.Label(new Rect(top.x, top.y - 6, 230, 46), $"<b>{time}</b>", timeStyle);
            float x = top.x + 240;
            float slot = Mathf.Min(430f, (top.width - 240f) / Mathf.Max(1, s.Players.Count));
            foreach (var p in s.Players.OrderBy(p => p.Id))
            {
                var col = GameView.PlayerColors[Mathf.Clamp(p.Id, 0, 3)];
                GUI.color = col; GUI.DrawTexture(new Rect(x, top.y + 4, 18, 18), white); GUI.color = Color.white;
                string combo = p.Combo > 0 ? $" <color=#b03000>x{Balance.ComboMultiplier[p.Combo]:0.0}</color>" : "";
                string mine = Session.Versus ? $"<b>{Tag(p.Id)}</b> " : p.Id == me ? "(じぶん) " : "";
                shownScore.TryGetValue(p.Id, out float shown);
                scoreBump.TryGetValue(p.Id, out float bump);
                var scoreStyle = new GUIStyle(label) { fontSize = Mathf.RoundToInt(22 + bump * 5) };
                scoreStyle.wordWrap = false;
                scoreStyle.clipping = TextClipping.Clip;
                GUI.Label(new Rect(x + 24, top.y - 4, slot - 30, 44), $"{mine}{p.Name}  <b>{Mathf.RoundToInt(shown)}</b>点{combo}", scoreStyle);
                x += slot;
            }

            if (Session.Versus) DrawVersusExtras(s, top);
            if (s.Phase == GamePhase.Playing) DrawMaguroMarkers();

            // ---- 中央：カウントダウン
            if (s.Phase == GamePhase.Countdown)
            {
                float frac = 1f - Mathf.Repeat(s.Countdown, 1f);   // 数字が変わった直後 = 0
                Outlined(new Rect(0, 200, W, 300), Mathf.CeilToInt(s.Countdown).ToString(), Mathf.RoundToInt(160 * PopScale(frac, 1.5f)),
                         new Color(1f, 1f, 1f, Mathf.Clamp01((1f - frac) * 3f)));
                Outlined(new Rect(0, 470, W, 50), "銃を正面に向けて構えて!", 28, Color.white);
            }

            // ---- コンボ（自分）
            var mePlayer = s.GetPlayer(me);
            if (!Session.Versus && mePlayer != null && mePlayer.Combo > 0 && s.Phase == GamePhase.Playing)
            {
                float pulse = 1f + Mathf.Sin(Time.time * 10f) * 0.06f;
                var cc = Color.Lerp(new Color(1f, 0.85f, 0.3f), new Color(1f, 0.35f, 0.2f), mePlayer.Combo / 3f);
                Outlined(new Rect(0, H - 120, W, 60), $"コンボ x{Balance.ComboMultiplier[mePlayer.Combo]:0.0}!", Mathf.RoundToInt(40 * pulse), cc);
            }

            // ---- ロビー
            if (s.Phase == GamePhase.Lobby)
            {
                var inner = Panel(new Rect(W - 400, 96, 384, 330));
                GUILayout.BeginArea(inner);
                if (Session.Mode == SessionMode.Solo) GUILayout.Label("ひとりで遊ぶ", label);
                else
                {
                    GUILayout.Label($"<b>{s.RoomName}</b>", label);
                    if (isHost && Session.Host != null) GUILayout.Label($"ルームコード <b>{Session.Host.Code}</b>   IP {LanTransport.LocalIp()}", small);
                    GUILayout.Label($"参加者 {s.Players.Count} / {LanHost.MaxPlayers}", small);
                    foreach (var p in s.Players) GUILayout.Label($"・{p.Name}{(p.Id == 0 ? "（ホスト）" : "")}", small);
                }
                GUILayout.FlexibleSpace();
                GUILayout.Label("撃って練習できます（得点は入りません）", small);
                if (isHost) { if (GUILayout.Button($"ゲームスタート（{Balance.RoundSeconds:0}秒）", button, GUILayout.Height(50))) Session.HostStartRound(); }
                else GUILayout.Label("ホストがスタートするのを待っています", label);
                if (GUILayout.Button("タイトルへ", button, GUILayout.Height(40))) Session.BackToTitle();
                GUILayout.EndArea();
            }

            // ---- リザルト：プレイヤーごとに、内訳（左 / 上）と、捕まえた魚の山（右 / 下）
            if (s.Phase == GamePhase.Result && phaseTime > 1.8f)   // 「しゅうりょう!」を見せてから
                DrawResult(s, isHost);

            if (Session.Mode == SessionMode.Client && !Session.Client.Connected)
                Outlined(new Rect(0, H * 0.5f - 30, W, 60), "ホストとの通信が切れています…（Esc でタイトルへ）", 30, new Color(1f, 0.6f, 0.6f));

            // 魚の点数表はゲーム中は出さない（説明画面などで DrawFishLegend を使う）
        }

        // ---------------------------------------------------------------- リザルト
        /// <summary>
        /// ひとり: 左に内訳、右に魚の山。ふたり以上: 横に並べて、上に内訳、下に魚の山。
        /// 内訳は 1 行ずつ「ぽん」と出て、最後に合計が数え上がる
        /// </summary>
        void DrawResult(WorldState s, bool isHost)
        {
            float age = phaseTime - 1.8f;
            var players = s.Players.OrderBy(p => p.Id).ToList();
            int n = players.Count;
            bool solo = n == 1;

            // 見出し：けっか / 〜の勝ち!
            var ranked = players.OrderByDescending(p => Session.FinalScore(p)).ToList();
            string headline = "けっか!";
            Color hc = new Color(1f, 0.9f, 0.55f);
            if (n >= 2 && age > 2.6f)
            {
                bool draw = Session.FinalScore(ranked[0]) == Session.FinalScore(ranked[1]);
                headline = draw ? "引き分け!" : $"{(Session.Versus ? Tag(ranked[0].Id) + " " : "")}{ranked[0].Name} の勝ち!";
                if (!draw) hc = Color.Lerp(PColor(ranked[0].Id), Color.white, 0.2f);
            }
            Outlined(new Rect(0, 84, W, 70), headline, Mathf.RoundToInt(54 * PopScale(n >= 2 && age > 2.6f ? age - 2.6f : age, 1.3f)), hc);

            // 範囲を決める
            var cols = new List<(Rect panel, Rect pile)>();
            if (solo) cols.Add((new Rect(40, 150, W * 0.46f - 40, Session.Dual ? 480 : 450), new Rect(W * 0.5f, 170, W * 0.5f - 50, 440)));
            else
            {
                float cw = (W - 40) / n;
                for (int i = 0; i < n; i++)
                {
                    float x = 20 + cw * i;
                    cols.Add((new Rect(x + 10, 150, cw - 20, 330), new Rect(x + 40, 470, cw - 80, 140)));
                }
            }

            // 魚の山を落とし始める（1 回だけ）
            if (!pileStarted && Session.Pile != null)
            {
                pileStarted = true;
                var list = new List<(Rect, List<byte>)>();
                for (int i = 0; i < n; i++) list.Add((cols[i].pile, BD(players[i].Id).order));
                Session.Pile.Begin(list, Scale);
            }

            for (int i = 0; i < n; i++) DrawBreakdown(players[i], cols[i].panel, age - i * 0.25f, solo);

            // 係員・LAN のとき（アトラクションでないとき）はボタン
            if (!AttractionFlow.Active)
            {
                var inner = Panel(new Rect(W * 0.5f - 200, H - 100, 400, 80));
                GUILayout.BeginArea(inner);
                GUILayout.BeginHorizontal();
                if (isHost) { if (GUILayout.Button("もう一回", button, GUILayout.Height(44))) Session.HostStartRound(); }
                else GUILayout.Label("ホストを待っています", small);
                if (GUILayout.Button("タイトルへ", button, GUILayout.Height(44))) Session.BackToTitle();
                GUILayout.EndHorizontal();
                GUILayout.EndArea();
            }
        }

        /// <summary>1 人ぶんの内訳。age = 出始めてからの秒数</summary>
        void DrawBreakdown(PlayerData p, Rect r, float age, bool solo)
        {
            if (age < 0) return;
            var b = BD(p.Id);
            var col = PColor(p.Id);
            var inner = Panel(r);
            // 名前の帯
            GUI.color = Color.Lerp(col, Color.white, 0.15f);
            GUI.DrawTexture(new Rect(r.x, r.y, r.width, 46), white);
            GUI.color = Color.white;
            Outlined(new Rect(r.x, r.y + 2, r.width, 42), (Session.Versus ? Tag(p.Id) + " " : "") + p.Name + " さん", 28, Color.white);

            // 行：魚の種類ごと → コンボ → 当て → ミス → 合計
            var rows = new List<(Texture2D icon, string name, string detail, int pts, Color c)>();
            tally.TryGetValue(p.Id, out var counts);
            foreach (var sp in FishSpecies.All)
            {
                int c = counts != null ? counts[sp.Id] : 0;
                if (c > 0) rows.Add((CardboardArt.FishTextures(sp)[0], sp.Name, $"{sp.Points} × {c}", sp.Points * c, sp.IsJunk ? new Color(0.75f, 0.1f, 0.05f) : Ink));
            }
            if (rows.Count == 0) rows.Add((null, "魚なし", "", 0, Ink));
            int combo = b.catchPoints - b.basePoints;   // ゴミは catchPoints に入らない
            if (combo != 0) rows.Add((null, "コンボボーナス", "", combo, new Color(0.75f, 0.35f, 0.0f)));
            if (b.hitPoints != 0) rows.Add((null, "当てボーナス", "", b.hitPoints, new Color(0.75f, 0.35f, 0.0f)));
            if (b.misses > 0) rows.Add((null, "ミス", $"{b.misses} 回", b.missPoints, new Color(0.75f, 0.1f, 0.05f)));

            float rowH = solo ? Mathf.Min(34f, (r.height - 46 - (Session.Dual ? 130 : 90)) / Mathf.Max(1, rows.Count)) : Mathf.Min(30f, (r.height - 46 - 90) / Mathf.Max(1, rows.Count));
            float y = r.y + 54;
            int fs = solo ? 22 : 18;
            var st = new GUIStyle(label) { fontSize = fs, wordWrap = false, alignment = TextAnchor.MiddleLeft };
            var stR = new GUIStyle(st) { alignment = TextAnchor.MiddleRight };
            for (int k = 0; k < rows.Count; k++)
            {
                float showAt = 0.25f + k * 0.18f;
                if (age < showAt) break;
                if (age - Time.deltaTime < showAt && Session.Audio != null) Session.Audio.Play(Session.Audio.Click, 0.4f, 1f + k * 0.05f);   // ぽん
                float pop = PopScale(age - showAt, 1.15f);
                var row = rows[k];
                float x = r.x + 18;
                if (row.icon != null)
                {
                    float iw = rowH * 1.9f * pop, ih = Mathf.Min(rowH - 4, iw * row.icon.height / row.icon.width);
                    GUI.DrawTexture(new Rect(x, y + (rowH - ih) * 0.5f, iw, ih), row.icon, ScaleMode.ScaleToFit);
                }
                st.normal.textColor = row.c; stR.normal.textColor = row.c;
                GUI.Label(new Rect(x + rowH * 2f, y, r.width * 0.5f, rowH), row.name + (row.detail != "" ? $"  <size={fs - 4}>{row.detail}</size>" : ""), st);
                GUI.Label(new Rect(r.x, y, r.width - 22, rowH), (row.pts > 0 ? "+" : "") + row.pts + " 点", stR);
                y += rowH;
            }

            // 合計（行が全部出たあと、数え上がる）
            float totalAt = 0.25f + rows.Count * 0.18f + 0.2f;
            if (age < totalAt) return;
            GUI.color = new Color(Ink.r, Ink.g, Ink.b, 0.5f);
            GUI.DrawTexture(new Rect(r.x + 16, y + 4, r.width - 32, 2), white);
            GUI.color = Color.white;
            float k2 = Mathf.Clamp01((age - totalAt) / 0.9f);
            int final = Session.FinalScore(p);
            int shown = Mathf.RoundToInt(Mathf.Lerp(0, p.Score, 1f - (1f - k2) * (1f - k2)));
            string total = $"{shown} 点";
            Outlined(new Rect(r.x, y + 10, r.width, 56), "合計 " + total, solo ? 44 : 34, Color.Lerp(col, Color.white, 0.25f));
            if (Session.Dual && k2 >= 1f)
                Outlined(new Rect(r.x, y + 60, r.width, 40), $"二丁拳銃なので半分 → {final} 点", 26, new Color(1f, 0.9f, 0.5f));
            if (k2 < 1f && Session.Audio != null && Time.frameCount % 4 == 0) Session.Audio.Play(Session.Audio.Tick, 0.25f, 1.6f);
        }

        // ---------------------------------------------------------------- 演出
        /// <summary>
        /// 段階が変わったときのカットイン。斜めの帯がシャッと入ってきて、集中線の中に大きな文字。
        /// 段ボールの世界のまま、ポップに、でも全力で
        /// </summary>
        void DrawCutIn()
        {
            if (cutT < 0 || cutTitle == null) return;
            float t = cutT;
            // 入り 0.18 秒（右から）→ 止まる → 出 0.25 秒（左へ）
            float slide = t < 0.18f ? 1f - EaseOut(t / 0.18f) : t > CutLen - 0.25f ? -EaseIn((t - (CutLen - 0.25f)) / 0.25f) : 0f;
            float dx = slide * (W + 200);
            // 入った瞬間の白いフラッシュ
            if (t < 0.15f) { GUI.color = new Color(1, 1, 1, (0.15f - t) * 3f); GUI.DrawTexture(new Rect(0, 0, W, H), white); GUI.color = Color.white; }

            var m = GUI.matrix;
            GUIUtility.RotateAroundPivot(-6f, new Vector2(W * 0.5f, H * 0.42f) * Scale);
            float cy = H * 0.42f, bh = 170f;
            // 帯（段ボールの色の縁 + ステージの色）
            GUI.color = new Color(0.35f, 0.24f, 0.14f, 0.95f); GUI.DrawTexture(new Rect(dx - 100, cy - bh * 0.5f - 10, W + 200, bh + 20), white);
            GUI.color = cutColor; GUI.DrawTexture(new Rect(dx - 100, cy - bh * 0.5f, W + 200, bh), white);
            // 横に流れる集中線
            var rng = new System.Random(7);
            for (int i = 0; i < 26; i++)
            {
                float ly = cy - bh * 0.5f + (float)rng.NextDouble() * bh;
                float len = 80 + (float)rng.NextDouble() * 260;
                float lx = Mathf.Repeat((float)rng.NextDouble() * (W + 400) - t * (900 + i * 25), W + 400) - 200;
                GUI.color = new Color(1, 1, 1, 0.35f);
                GUI.DrawTexture(new Rect(dx + lx, ly, len, 3), white);
            }
            GUI.color = Color.white;
            // 文字：どん、と大きく出てから少し揺れる
            float pop = PopScale(Mathf.Max(0, t - 0.1f), 1.35f);
            float wob = Mathf.Sin(t * 26f) * Mathf.Exp(-t * 3f) * 4f;
            StickerPop(new Rect(dx, cy - 78 + wob, W, 110), cutTitle, Mathf.RoundToInt(80 * Mathf.Min(pop, 1.1f)), new Color(1f, 0.97f, 0.85f), t);
            Outlined(new Rect(dx, cy + 30, W, 40), cutSub, 28, new Color(1f, 0.97f, 0.8f));
            GUI.matrix = m;
        }

        static float EaseOut(float x) => 1f - (1f - x) * (1f - x) * (1f - x);
        static float EaseIn(float x) => x * x * x;

        /// <summary>マグロの目印：真上に「マグロ! 1000点」、画面の外なら端に矢印。画面のふちも金色に光る</summary>
        void DrawMaguroMarkers()
        {
            var list = Session.View.MaguroOnScreen;
            if (list.Count == 0) return;
            float pulse = 0.5f + 0.5f * Mathf.Sin(Time.time * 7f);
            // 画面のふちを金色に
            var gold = new Color(1f, 0.82f, 0.15f, 0.18f + 0.22f * pulse);
            GUI.color = gold;
            GUI.DrawTexture(new Rect(0, 0, W, 10), white); GUI.DrawTexture(new Rect(0, H - 10, W, 10), white);
            GUI.DrawTexture(new Rect(0, 0, 10, H), white); GUI.DrawTexture(new Rect(W - 10, 0, 10, H), white);
            GUI.color = Color.white;
            var cam = Session.Stage.Cam;
            foreach (var m in list)
            {
                if (m == null) continue;
                var sp = cam.WorldToScreenPoint(m.position);
                var pos = new Vector2(sp.x, Screen.height - sp.y) / Scale;
                bool inside = sp.z > 0 && pos.x > 30 && pos.x < W - 30 && pos.y > 90 && pos.y < H - 30;
                var c = Color.Lerp(new Color(1f, 0.85f, 0.2f), Color.white, pulse * 0.5f);
                if (inside)
                {
                    float bounce = Mathf.Abs(Mathf.Sin(Time.time * 6f)) * 12f;
                    Outlined(new Rect(pos.x - 150, pos.y - 150 - bounce, 300, 44), "マグロ!", Mathf.RoundToInt(34 + pulse * 6), c);
                    Outlined(new Rect(pos.x - 150, pos.y - 112 - bounce, 300, 34), $"▼ {FishSpecies.All[4].Points}点", 24, c);
                }
                else
                {
                    // 画面の外：泳いでくる側の端に矢印
                    bool left = sp.z > 0 ? pos.x < W * 0.5f : pos.x > W * 0.5f;
                    float y = Mathf.Clamp(pos.y, 140, H - 120);
                    float nudge = Mathf.Sin(Time.time * 8f) * 8f;
                    Outlined(new Rect(left ? 14 + nudge : W - 214 - nudge, y - 24, 200, 48), left ? "◀ マグロ!" : "マグロ! ▶", 32, c);
                }
            }
        }

        /// <summary>ふたり対戦の演出：綱引きバー、スコアの「+100」、照準の 1P/2P の札、ふたり分のコンボ</summary>
        void DrawVersusExtras(WorldState s, Rect top)
        {
            var a = s.GetPlayer(0); var b = s.GetPlayer(1);
            if (a == null || b == null) return;
            shownScore.TryGetValue(0, out float sa); shownScore.TryGetValue(1, out float sb);

            if (s.Phase == GamePhase.Result) return;   // 結果発表では内訳を見せる
            // 綱引きバー（上のパネルのすぐ下）：オレンジが多いほど 1P がリード
            float share = sa + sb > 0 ? sa / (sa + sb) : 0.5f;
            var bar = new Rect(W * 0.5f - 260, 84, 520, 16);
            GUI.color = new Color(0, 0, 0, 0.35f); GUI.DrawTexture(new Rect(bar.x - 3, bar.y - 3, bar.width + 6, bar.height + 6), white);
            GUI.color = PColor(0); GUI.DrawTexture(new Rect(bar.x, bar.y, bar.width * share, bar.height), white);
            GUI.color = PColor(1); GUI.DrawTexture(new Rect(bar.x + bar.width * share, bar.y, bar.width * (1 - share), bar.height), white);
            GUI.color = Color.white; GUI.DrawTexture(new Rect(bar.x + bar.width * share - 2, bar.y - 5, 4, bar.height + 10), white);
            GUI.color = Color.white;
            Outlined(new Rect(bar.x - 70, bar.y - 12, 60, 40), Tag(0), 22, PColor(0));
            Outlined(new Rect(bar.xMax + 10, bar.y - 12, 60, 40), Tag(1), 22, PColor(1));

            // スコアの「+100」（その人の点数の右から、上へ飛び出す）
            float slot = Mathf.Min(430f, (top.width - 240f) / Mathf.Max(1, s.Players.Count));
            foreach (var f in scoreFloats)
            {
                float x = top.x + 240 + slot * f.player + 330;
                float alpha = Mathf.Clamp01((1.1f - f.t) * 3f);
                var c = PColor(f.player);
                Outlined(new Rect(x - 80, 14 - f.t * 26f, 160, 40), f.text, Mathf.RoundToInt(28 * PopScale(f.t, 1.5f)), new Color(c.r, c.g, c.b, alpha));
            }

            // 照準の下に 1P / 2P の札
            if (s.Phase != GamePhase.Result)
            {
                var cam = Session.Stage.Cam;
                for (int i = 0; i < 2; i++)
                {
                    var dir = (i == 0 ? Session.Aim : Session.Aim2).AimDirection;
                    var sp = cam.WorldToScreenPoint(cam.transform.position + dir.normalized * 6f);
                    if (sp.z <= 0) continue;
                    var pos = new Vector2(sp.x, Screen.height - sp.y) / Scale;
                    Outlined(new Rect(pos.x - 40, pos.y + 34, 80, 30), Tag(i), 22, PColor(i));
                }
            }

            // ふたり分のコンボ（1P は左下、2P は右下）
            if (s.Phase == GamePhase.Playing)
                for (int i = 0; i < 2; i++)
                {
                    var p = i == 0 ? a : b;
                    if (p.Combo <= 0) continue;
                    float pulse = 1f + Mathf.Sin(Time.time * 10f + i) * 0.06f;
                    var r = i == 0 ? new Rect(350, H - 120, 440, 60) : new Rect(W - 470, H - 120, 440, 60);
                    Outlined(r, $"{Tag(i)} コンボ x{Balance.ComboMultiplier[p.Combo]:0.0}!", Mathf.RoundToInt(36 * pulse), PColor(i));
                }
        }

        /// <summary>魚の点数表（絵・名前・点数）。説明画面などで使う</summary>
        public void DrawFishLegend(Rect r)
        {
            Styles();
            var legend = Panel(r);
            float row = Mathf.Min(34f, legend.height / FishSpecies.All.Length);
            for (int k = 0; k < FishSpecies.All.Length; k++)
            {
                var f = FishSpecies.All[k];
                var tex = CardboardArt.FishTextures(f)[0];
                float iy = legend.y + k * row;
                float iw = 60, ih = Mathf.Min(row - 4, iw * tex.height / tex.width);
                GUI.DrawTexture(new Rect(legend.x, iy + (row - ih) * 0.5f, iw, ih), tex, ScaleMode.ScaleToFit);
                GUI.Label(new Rect(legend.x + 70, iy + 2, legend.width - 70, row), $"{f.Name}  <b>{f.Points}</b>点{(f.Hp > 1 ? $"（{f.Hp}発）" : "")}", label);
            }
        }

        void DrawControllerStatus()
        {
            var a = Session.Aim;
            string st = a.UsingGun ? (a.Receiver.IsConnected(a.GunId) ? $"マグロ銃 接続中 ({a.Receiver.GetGun(a.GunId).BoardName})" : "マグロ銃 切断")
                : a.BoundGunMissing
                    ? $"覚えている銃 {GunController.GunReceiver.BoardNameOf(a.BoundMac)} が見えません（ほかの銃が {a.VisibleGunCount} 丁見えています） → F1 で選び直す"
                : (!a.Receiver.IsFake && a.VisibleGunCount > 0)
                    ? (a.Picking ? "自分のマグロ銃の引き金を引いてください" : $"マグロ銃が {a.VisibleGunCount} 丁見えています → F1「銃を選ぶ」")
                : "マウス操作（ドングル未接続） クリック/Space で発射";
            if (Session.Versus || versusSetup)
            {
                var b2 = Session.Aim2;
                string st2 = b2.UsingGun && b2.Receiver.IsConnected(b2.GunId) ? $"2P {b2.Receiver.GetGun(b2.GunId).BoardName}"
                    : b2.Picking ? "2P の銃の引き金を引いてください"
                    : "2P 銃なし → F1「2P」で銃を選ぶ（右クリックでも撃てます）";
                st = "1P " + st + "   /   " + st2;
            }
            else if (Session.Dual)
            {
                var b2 = Session.Aim2;
                string st2 = b2.UsingGun && b2.Receiver.IsConnected(b2.GunId) ? $"左手 {b2.Receiver.GetGun(b2.GunId).BoardName}"
                    : b2.Picking ? "左手の銃の引き金を引いてください"
                    : "左手の銃なし → F1「左手」で銃を選ぶ（右クリックでも撃てます）";
                st = (a.UsingGun ? "右手 " : "") + st + "   /   " + st2;
            }
            GUI.Label(new Rect(W - 1000, H - 30, 990, 26), st, new GUIStyle(small) { alignment = TextAnchor.LowerRight, normal = { textColor = Color.white } });
        }
    }
}
