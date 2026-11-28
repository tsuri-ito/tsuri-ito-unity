using System;
using System.Collections.Generic;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace TsuriIto.Server
{
    // ============================================================================================
    // 展示の API（turi-ito-api）に、ゲームPC（ステーション）として常時つなぐクライアント。
    // 仕様: turi-ito-api の docs/game/ゲームAPI.md / ゲームPC向けプロトコル早見表 / つなぎ込み手順.md
    //   - WebSocket: {wsBaseUrl}/api/v1/stations/{key}/ws?token=...
    //   - 接続直後に hello。player_joined / player_left / round_started / round_aborted / round_saved / error / pong
    //   - ゲーム → サーバー: round_result（全員分を 1 通）、ping（30 秒ごと）
    //   - 切れたら 1, 2, 4 … 30 秒で再接続。再接続したら hello で全部作り直す
    // サンプル（docs/game/unity）は NativeWebSocket と Newtonsoft.Json を使うが、ここでは追加の依存を入れないため
    // .NET の ClientWebSocket と JsonUtility で同じことをしている。
    // 設定ファイル station.json が無ければ何もしない（クライアントだけで動く）。
    // ============================================================================================

    /// <summary>station.json（リポジトリ・ビルドには入れない。トークンは秘密）</summary>
    [Serializable]
    public class StationSettings
    {
        public string wsBaseUrl = "";
        public string apiBaseUrl = "";
        public string stationKey = "";
        public string token = "";

        public const string FileName = "station.json";
        public const string CommandLineFlag = "-station-config";
        public static string DefaultPath => Path.Combine(Application.persistentDataPath, FileName);

        /// <summary>起動引数 -station-config &lt;path&gt; があればそのパス、無ければ persistentDataPath/station.json</summary>
        public static string ResolvePath()
        {
            var args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, CommandLineFlag);
            return i >= 0 && i + 1 < args.Length && !string.IsNullOrWhiteSpace(args[i + 1]) ? args[i + 1] : DefaultPath;
        }

        /// <summary>読み込んで確かめる。ファイルが無いときは exists = false（エラーではない：クライアントだけで動く）</summary>
        public static bool TryLoad(out StationSettings s, out bool exists, out string error)
        {
            s = null; error = null;
            var path = ResolvePath();
            exists = File.Exists(path);
            if (!exists) { error = "設定ファイルがありません: " + path; return false; }
            try { s = JsonUtility.FromJson<StationSettings>(File.ReadAllText(path)); }
            catch (Exception e) { error = "station.json を読めません: " + e.Message; return false; }
            if (s == null) { error = "station.json が空です"; return false; }
            s.wsBaseUrl = (s.wsBaseUrl ?? "").Trim().TrimEnd('/');
            // 接続先の URL をまるごと（wss://ホスト/api/v1/stations/{key}/ws）入れてしまったときは、ホストまでにする
            int apiAt = s.wsBaseUrl.IndexOf("/api/", StringComparison.Ordinal);
            if (apiAt > 0) { s.wsBaseUrl = s.wsBaseUrl.Substring(0, apiAt); Debug.Log("[Station] wsBaseUrl の /api/… を取り除きました（ホストまでで書いてください）"); }
            int queryAt = s.wsBaseUrl.IndexOf('?');
            if (queryAt > 0) s.wsBaseUrl = s.wsBaseUrl.Substring(0, queryAt).TrimEnd('/');
            s.apiBaseUrl = (s.apiBaseUrl ?? "").Trim().TrimEnd('/');
            s.stationKey = (s.stationKey ?? "").Trim();
            s.token = (s.token ?? "").Trim();
            if (!s.wsBaseUrl.StartsWith("ws://") && !s.wsBaseUrl.StartsWith("wss://")) { error = "station.json の wsBaseUrl は ws:// か wss:// で始めてください"; return false; }
            if (s.stationKey.Length == 0) { error = "station.json の stationKey が空です"; return false; }
            if (s.token.Length == 0) { error = "station.json の token が空です"; return false; }
            if (s.apiBaseUrl.Length == 0)
                s.apiBaseUrl = s.wsBaseUrl.StartsWith("wss://") ? "https://" + s.wsBaseUrl.Substring(6) : "http://" + s.wsBaseUrl.Substring(5);
            return true;
        }
    }

    // ---------------------------------------------------------------- メッセージ（JsonUtility で読む形）
    [Serializable] public class StationGameRef { public string key = "", name = ""; }
    [Serializable] public class StationRef { public string key = "", name = ""; public StationGameRef game = new StationGameRef(); }
    [Serializable] public class RoundPlayer { public string userId = "", displayName = ""; }
    [Serializable] public class RoundState { public string id = "", status = "", startedAt = ""; public int count, max; public List<RoundPlayer> players = new List<RoundPlayer>(); }
    [Serializable] class TypeOnly { public string type = ""; }
    [Serializable] class HelloMessage { public string type = ""; public StationRef station = new StationRef(); public RoundState round = new RoundState(); }
    [Serializable] class PlayerJoinedMessage { public string type = "", roundId = ""; public RoundPlayer player = new RoundPlayer(); }
    [Serializable] class PlayerLeftMessage { public string type = "", roundId = "", userId = ""; }
    [Serializable] class RoundStartedMessage { public string type = "", roundId = ""; public List<RoundPlayer> players = new List<RoundPlayer>(); }
    [Serializable] class RoundAbortedMessage { public string type = "", roundId = ""; }
    [Serializable] public class RoundResultEntry { public int rank; public string userId = "", displayName = ""; public int score; public string trophy = ""; }
    [Serializable] public class RoundSavedMessage { public string type = "", roundId = ""; public List<RoundResultEntry> results = new List<RoundResultEntry>(); }
    [Serializable] public class StationError { public string type = "", code = "", message = ""; }
    [Serializable] class PublicRankingEntry { public int rank; public string displayName = ""; public int score; public string achievedAt = ""; }
    [Serializable] class PublicRankingResponse { public StationGameRef game = new StationGameRef(); public string scope = "", day = ""; public List<PublicRankingEntry> entries = new List<PublicRankingEntry>(); }

    public class StationClient : MonoBehaviour
    {
        public static StationClient I { get; private set; }

        public StationSettings Settings { get; private set; }
        /// <summary>station.json があるか（無ければクライアントだけで動く）</summary>
        public bool Configured => Settings != null;
        /// <summary>設定の問題（無い / 読めない）。画面の隅に小さく出す</summary>
        public string SettingsNote { get; private set; }
        public bool HasHello { get; private set; }
        public bool Connected => connected && HasHello;
        /// <summary>このステーションのゲーム（hello.station.game）。ランキング API に使う</summary>
        public string GameKey { get; private set; } = "";
        public string StationName { get; private set; } = "";

        /// <summary>進行中の回（無ければ null）。status = "open"（受付中）/ "playing"</summary>
        public RoundState Round { get; private set; }
        /// <summary>受付中・プレイ中の参加者（hello / player_joined / player_left / round_started で更新）</summary>
        public readonly List<RoundPlayer> Players = new List<RoundPlayer>();
        /// <summary>最後に受け取った round_saved（リザルトで順位・トロフィーを出す）</summary>
        public RoundSavedMessage LastSaved { get; private set; }

        public event Action<RoundState> RoundStarted;
        public event Action<string> RoundAborted;
        public event Action<RoundSavedMessage> RoundSaved;
        public event Action<StationError> ServerError;

        const float PingInterval = 30f, ResendInterval = 5f, BackoffStart = 1f, BackoffMax = 30f;

        volatile bool connected;
        bool quitting;
        ClientWebSocket ws;
        readonly Queue<string> inbox = new Queue<string>();
        readonly SemaphoreSlim sendLock = new SemaphoreSlim(1, 1);
        CancellationTokenSource cts;
        float nextPing, nextResend;
        // 送信中の round_result（round_saved か error が来るまで 5 秒ごとに再送。サーバー側で二重登録されない）
        string pendingRoundId, pendingJson;
        readonly List<Action<bool, string>> pendingCallbacks = new List<Action<bool, string>>();

        void Awake()
        {
            I = this;
            if (StationSettings.TryLoad(out var s, out bool exists, out var err)) { Settings = s; SettingsNote = null; }
            else
            {
                SettingsNote = exists ? err : null;   // ファイルが無いのは普通（クライアントだけで動く）
                if (exists) Debug.LogWarning("[Station] " + err);
                return;
            }
            cts = new CancellationTokenSource();
            _ = ConnectLoop(cts.Token);
        }

        void OnDestroy() { quitting = true; cts?.Cancel(); try { ws?.Dispose(); } catch { } }

        // ---------------------------------------------------------------- 接続（別スレッド）
        async Task ConnectLoop(CancellationToken ct)
        {
            float backoff = BackoffStart;
            while (!quitting && !ct.IsCancellationRequested)
            {
                try
                {
                    ws = new ClientWebSocket();
                    var url = $"{Settings.wsBaseUrl}/api/v1/stations/{Uri.EscapeDataString(Settings.stationKey)}/ws?token={Uri.EscapeDataString(Settings.token)}";
                    await ws.ConnectAsync(new Uri(url), ct);
                    connected = true;
                    backoff = BackoffStart;   // つながったら待ち時間を戻す
                    var buf = new byte[16 * 1024];
                    var sb = new StringBuilder();
                    while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
                    {
                        var r = await ws.ReceiveAsync(new ArraySegment<byte>(buf), ct);
                        if (r.MessageType == WebSocketMessageType.Close) break;
                        sb.Append(Encoding.UTF8.GetString(buf, 0, r.Count));
                        if (!r.EndOfMessage) continue;
                        lock (inbox) inbox.Enqueue(sb.ToString());
                        sb.Clear();
                    }
                }
                catch (Exception e)
                {
                    if (!quitting) Debug.LogWarning("[Station] 接続できません: " + e.Message);
                }
                connected = false;
                try { ws?.Dispose(); } catch { }
                if (quitting || ct.IsCancellationRequested) return;
                try { await Task.Delay(TimeSpan.FromSeconds(backoff), ct); } catch { return; }
                backoff = Mathf.Min(backoff * 2f, BackoffMax);
            }
        }

        async void Send(string json)
        {
            var w = ws;
            if (w == null || w.State != WebSocketState.Open) return;
            await sendLock.WaitAsync();
            try { await w.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(json)), WebSocketMessageType.Text, true, CancellationToken.None); }
            catch (Exception e) { Debug.LogWarning("[Station] 送信できません: " + e.Message); }
            finally { sendLock.Release(); }
        }

        // ---------------------------------------------------------------- メインスレッド
        bool wasConnected;
        void Update()
        {
            if (!Configured) return;
            if (connected != wasConnected)
            {
                wasConnected = connected;
                if (!connected) HasHello = false;
                nextPing = Time.unscaledTime + PingInterval;
            }
            while (true)
            {
                string json = null;
                lock (inbox) if (inbox.Count > 0) json = inbox.Dequeue();
                if (json == null) break;
                try { Dispatch(json); } catch (Exception e) { Debug.LogWarning("[Station] 読めないメッセージ: " + e.Message); }
            }
            if (!connected) return;
            if (Time.unscaledTime >= nextPing) { nextPing = Time.unscaledTime + PingInterval; Send("{\"type\":\"ping\"}"); }
            if (pendingJson != null && HasHello && Time.unscaledTime >= nextResend) { nextResend = Time.unscaledTime + ResendInterval; Send(pendingJson); }
        }

        void Dispatch(string json)
        {
            var type = JsonUtility.FromJson<TypeOnly>(json)?.type ?? "";
            switch (type)
            {
                case "hello":
                {
                    var m = JsonUtility.FromJson<HelloMessage>(json);
                    HasHello = true;
                    GameKey = m.station?.game?.key ?? "";
                    StationName = m.station?.name ?? "";
                    // hello で全部作り直す（JsonUtility は null を空のオブジェクトにするので、id で判定）
                    Round = m.round != null && !string.IsNullOrEmpty(m.round.id) ? m.round : null;
                    Players.Clear();
                    if (Round?.players != null) Players.AddRange(Round.players);
                    if (Round != null && Round.status == "playing") RoundStarted?.Invoke(Round);
                    break;
                }
                case "player_joined":
                {
                    var m = JsonUtility.FromJson<PlayerJoinedMessage>(json);
                    if (string.IsNullOrEmpty(m.player?.userId)) return;
                    if (!Players.Exists(p => p.userId == m.player.userId)) Players.Add(m.player);
                    if (Round == null) Round = new RoundState { id = m.roundId, status = "open" };
                    Round.count = Players.Count;
                    break;
                }
                case "player_left":
                {
                    var m = JsonUtility.FromJson<PlayerLeftMessage>(json);
                    Players.RemoveAll(p => p.userId == m.userId);
                    if (Round != null) Round.count = Players.Count;
                    break;
                }
                case "round_started":
                {
                    var m = JsonUtility.FromJson<RoundStartedMessage>(json);
                    Players.Clear();
                    if (m.players != null) Players.AddRange(m.players);
                    Round = new RoundState { id = m.roundId, status = "playing", count = Players.Count, players = new List<RoundPlayer>(Players) };
                    RoundStarted?.Invoke(Round);
                    break;
                }
                case "round_aborted":
                {
                    var m = JsonUtility.FromJson<RoundAbortedMessage>(json);
                    if (pendingRoundId == m.roundId) FinishPending(false, "final:中止された回です");
                    Round = null; Players.Clear();
                    RoundAborted?.Invoke(m.roundId);
                    break;
                }
                case "round_saved":
                {
                    var m = JsonUtility.FromJson<RoundSavedMessage>(json);
                    LastSaved = m;
                    if (pendingRoundId == m.roundId) FinishPending(true, null);
                    if (Round != null && Round.id == m.roundId) { Round = null; Players.Clear(); }
                    RoundSaved?.Invoke(m);
                    break;
                }
                case "error":
                {
                    var m = JsonUtility.FromJson<StationError>(json);
                    Debug.LogWarning($"[Station] error: {m.code} {m.message}");
                    // round_result の拒否は 1 件も保存されていない。同じ内容を送り直しても通らないので諦める
                    if (pendingJson != null) FinishPending(false, "final:" + m.code);
                    ServerError?.Invoke(m);
                    break;
                }
                // pong・知らない type は無視
            }
        }

        // ---------------------------------------------------------------- 結果を送る
        /// <summary>
        /// round_result を送る。round_saved が来るまで 5 秒ごとに再送（冪等）。
        /// done(true) = 保存された、done(false, "final:…") = 拒否（送り直しても無駄）、done(false, …) = 届かない（あとで送り直す）
        /// </summary>
        public void SubmitRoundResult(string roundId, string json, Action<bool, string> done, float timeout = 10f)
        {
            if (pendingRoundId != null && pendingRoundId != roundId) FinishPending(false, "別の回を送るため中断");
            pendingRoundId = roundId; pendingJson = json;
            pendingCallbacks.Add(done);
            nextResend = Time.unscaledTime + ResendInterval;
            if (Connected) Send(json);
            StartCoroutine(Timeout(roundId, timeout));
        }

        System.Collections.IEnumerator Timeout(string roundId, float seconds)
        {
            yield return new WaitForSecondsRealtime(seconds);
            // まだ返事が無い：呼び出し側には「届かない」と答える（端末に保存される）。送信中の再送は続ける
            if (pendingRoundId == roundId && pendingCallbacks.Count > 0)
            {
                var cbs = new List<Action<bool, string>>(pendingCallbacks);
                pendingCallbacks.Clear();
                foreach (var cb in cbs) cb?.Invoke(false, Connected ? "サーバーの返事がありません" : "サーバーにつながっていません");
            }
        }

        void FinishPending(bool ok, string error)
        {
            var cbs = new List<Action<bool, string>>(pendingCallbacks);
            pendingCallbacks.Clear();
            pendingRoundId = null; pendingJson = null;
            foreach (var cb in cbs) cb?.Invoke(ok, error);
        }

        /// <summary>round_result の JSON を作る（meta は任意の JSON。順位には使われない）</summary>
        public static string BuildRoundResult(string roundId, List<(string userId, int score, string metaJson)> scores)
        {
            var sb = new StringBuilder();
            sb.Append("{\"type\":\"round_result\",\"roundId\":").Append(Q(roundId)).Append(",\"scores\":[");
            for (int i = 0; i < scores.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append("{\"userId\":").Append(Q(scores[i].userId)).Append(",\"score\":").Append(scores[i].score)
                  .Append(",\"meta\":").Append(string.IsNullOrEmpty(scores[i].metaJson) ? "null" : scores[i].metaJson).Append('}');
            }
            return sb.Append("]}").ToString();
        }

        public static string Q(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (var c in s ?? "")
            {
                if (c == '"' || c == '\\') sb.Append('\\').Append(c);
                else if (c < 0x20) sb.Append($"\\u{(int)c:x4}");
                else sb.Append(c);
            }
            return sb.Append('"').ToString();
        }

        // ---------------------------------------------------------------- ランキング API（認証不要）
        /// <summary>GET /api/v1/games/{gameKey}/ranking?scope=daily&amp;limit=n。done(entries, note)</summary>
        public void RequestDailyRanking(int limit, Action<RankingEntry[], string> done)
        {
            if (!Configured) { done?.Invoke(null, "サーバー未設定"); return; }
            if (string.IsNullOrEmpty(GameKey)) { done?.Invoke(null, Connected ? "ゲームの情報がありません" : "サーバーにつながっていません"); return; }
            StartCoroutine(GetRanking(limit, done));
        }

        System.Collections.IEnumerator GetRanking(int limit, Action<RankingEntry[], string> done)
        {
            var url = $"{Settings.apiBaseUrl}/api/v1/games/{Uri.EscapeDataString(GameKey)}/ranking?scope=daily&limit={Mathf.Clamp(limit, 1, 50)}";
            using (var req = UnityWebRequest.Get(url))
            {
                req.timeout = 6;
                yield return req.SendWebRequest();
                if (req.result != UnityWebRequest.Result.Success) { done?.Invoke(null, "ランキングを取得できませんでした"); yield break; }
                PublicRankingResponse r = null;
                try { r = JsonUtility.FromJson<PublicRankingResponse>(req.downloadHandler.text); } catch { }
                if (r?.entries == null) { done?.Invoke(null, "ランキングを読めませんでした"); yield break; }
                var list = new List<RankingEntry>();
                foreach (var e in r.entries) list.Add(new RankingEntry { name = e.displayName, score = e.score, mode = "", at = e.achievedAt });
                done?.Invoke(list.ToArray(), list.Count == 0 ? "今日はまだ記録がありません" : "今日のランキング");
            }
        }
    }

    /// <summary>
    /// ステーション（展示の API）を IScoreServer として使う。名前・ID は round_started の players、結果は round_result
    /// </summary>
    public class StationScoreServer : IScoreServer
    {
        readonly StationClient c;
        public StationScoreServer(StationClient client) { c = client; }
        public string Name => c.Connected ? $"展示サーバー（{c.StationName}）" : "展示サーバー（接続待ち）";

        public void RequestPlayers(int count, Action<ServerPlayer[]> done)
        {
            var list = new List<ServerPlayer>();
            foreach (var p in c.Players) { if (list.Count >= count) break; list.Add(new ServerPlayer { id = p.userId, name = p.displayName }); }
            done?.Invoke(list.Count > 0 ? list.ToArray() : null);
        }

        public void SubmitResult(RoundResult r, Action<bool, string> done)
        {
            // ステーションの回でない（roundId がサーバーのものでない・参加者 ID が無い）ときは送らない
            var scores = new List<(string, int, string)>();
            foreach (var p in r.players)
            {
                if (string.IsNullOrEmpty(p.id)) continue;
                var fish = new StringBuilder("{");
                for (int i = 0; i < p.fish.Length; i++) { if (i > 0) fish.Append(','); fish.Append(StationClient.Q(p.fish[i].species)).Append(':').Append(p.fish[i].count); }
                fish.Append('}');
                scores.Add((p.id, p.score, $"{{\"fish\":{fish},\"catches\":{p.catches},\"mode\":{StationClient.Q(r.mode)}}}"));
            }
            if (scores.Count == 0) { done?.Invoke(false, "final:ステーションの参加者がいません"); return; }
            c.SubmitRoundResult(r.roundId, StationClient.BuildRoundResult(r.roundId, scores), done);
        }

        public void RequestRanking(int count, Action<RankingEntry[], string> done) => c.RequestDailyRanking(count, done);
    }
}
