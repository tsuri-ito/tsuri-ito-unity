using System;
using System.IO;
using UnityEngine;

namespace TsuriIto.Server
{
    // ============================================================================================
    // 外部サーバーとのやりとりの受け皿（プロトコル・API はまだ決まっていない）。
    //
    //   1. ラウンドを始めるとき: 遊ぶ人の名前をサーバーから受け取る（ひとり = 1 人、ふたり対戦 = 2 人）
    //   2. ラウンドが終わったとき: それぞれのスコアを名前と一緒にサーバーへ送る
    //
    // ゲーム側（GameSession）は IScoreServer だけを使う。サーバーができたら、IScoreServer を実装したクラスを作り、
    // ScoreServer.Current に入れるだけでよい（docs/server-integration.md）。
    // いまは OfflineScoreServer（どこにもつながない。送る内容は JSON ファイルに保存しておく）を使っている。
    // ============================================================================================

    /// <summary>サーバーから受け取る、遊ぶ人 1 人ぶん</summary>
    [Serializable]
    public class ServerPlayer
    {
        /// <summary>サーバー側の ID（あれば。結果を送るときにそのまま返す）</summary>
        public string id = "";
        public string name = "";
    }

    /// <summary>ラウンドの結果のうち、1 人ぶん</summary>
    [Serializable]
    public class PlayerResult
    {
        /// <summary>1 = 1P、2 = 2P</summary>
        public int slot;
        /// <summary>サーバーから受け取った ID（受け取っていなければ空）</summary>
        public string id = "";
        public string name = "";
        public int score;
        /// <summary>捕まえた匹数</summary>
        public int catches;
        /// <summary>順位（1 から。同点は同じ順位）</summary>
        public int rank;
        /// <summary>種類ごとの匹数</summary>
        public SpeciesCount[] fish = Array.Empty<SpeciesCount>();
    }

    [Serializable]
    public class SpeciesCount
    {
        /// <summary>魚の種類（tai, shimaaji, buri, okoze, maguro）</summary>
        public string species = "";
        public int count;
    }

    /// <summary>ラウンドの結果（サーバーへ送る内容）</summary>
    [Serializable]
    public class RoundResult
    {
        /// <summary>このラウンドの ID（端末で作る。送り直したときに重複をはじくのに使える）</summary>
        public string roundId = "";
        /// <summary>"solo"（ひとり）/ "dual"（二丁拳銃）/ "versus"（ふたり対戦）</summary>
        public string mode = "";
        /// <summary>始めた・終わった時刻（ISO 8601、UTC）</summary>
        public string startedAt = "", endedAt = "";
        public float roundSeconds;
        /// <summary>端末の呼び名（どの Mac で遊んだか。PlayerPrefs "deviceLabel"。決めていなければ空）</summary>
        public string device = "";
        public PlayerResult[] players = Array.Empty<PlayerResult>();
    }

    /// <summary>外部サーバーとのやりとり。どのメソッドも Unity のメインスレッドで呼ばれ、コールバックもメインスレッドで呼ぶこと</summary>
    public interface IScoreServer
    {
        /// <summary>表示用の名前（「オフライン」など）</summary>
        string Name { get; }

        /// <summary>
        /// 遊ぶ人の名前を count 人ぶん受け取る（ひとり = 1、ふたり対戦 = 2）。
        /// 受け取れたら done(players)、受け取れない・使わないときは done(null)。null ならゲームで入力した名前のまま遊ぶ。
        /// 人数が足りないときは、足りない人だけゲームの名前を使う
        /// </summary>
        void RequestPlayers(int count, Action<ServerPlayer[]> done);

        /// <summary>ラウンドの結果を送る。done(true) = 送れた、done(false) = 送れなかった（error に理由）</summary>
        void SubmitResult(RoundResult result, Action<bool, string> done);
    }

    /// <summary>今使うサーバー。サーバーができたら、起動時にここへ本物の実装を入れる</summary>
    public static class ScoreServer
    {
        public static IScoreServer Current = new OfflineScoreServer();
    }

    /// <summary>
    /// サーバーがまだ無いあいだの実装。名前は受け取らない（ゲームで入力した名前を使う）。
    /// 送る内容は「送信待ち」フォルダに JSON で保存する（サーバーができたら、まとめて送り直せる）
    /// </summary>
    public class OfflineScoreServer : IScoreServer
    {
        public string Name => "オフライン（サーバー未接続）";

        /// <summary>送信待ちの JSON を置くフォルダ</summary>
        public static string OutboxDir => Path.Combine(Application.persistentDataPath, "score_outbox");

        public void RequestPlayers(int count, Action<ServerPlayer[]> done) => done?.Invoke(null);

        public void SubmitResult(RoundResult result, Action<bool, string> done)
        {
            try
            {
                Directory.CreateDirectory(OutboxDir);
                string path = Path.Combine(OutboxDir, $"{result.endedAt.Replace(":", "").Replace("-", "")}_{result.roundId}.json");
                File.WriteAllText(path, JsonUtility.ToJson(result, true));
                Debug.Log($"[ScoreServer] サーバー未接続のため保存しました: {path}");
                done?.Invoke(false, "サーバー未接続（結果は端末に保存しました）");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[ScoreServer] 保存できませんでした: " + e.Message);
                done?.Invoke(false, e.Message);
            }
        }
    }

    /// <summary>
    /// 動作確認用の仮サーバー（起動引数 -fakeserver）。決まった名前を返し、送った結果は送信待ちフォルダに保存して「送れた」と答える
    /// </summary>
    public class FakeScoreServer : IScoreServer
    {
        public string Name => "仮サーバー（テスト用）";
        static readonly ServerPlayer[] Players =
        {
            new ServerPlayer { id = "test-001", name = "テスト太郎" },
            new ServerPlayer { id = "test-002", name = "テスト花子" },
        };

        public void RequestPlayers(int count, Action<ServerPlayer[]> done)
        {
            var list = new ServerPlayer[Mathf.Min(count, Players.Length)];
            Array.Copy(Players, list, list.Length);
            done?.Invoke(list);
        }

        public void SubmitResult(RoundResult result, Action<bool, string> done)
        {
            new OfflineScoreServer().SubmitResult(result, null);
            Debug.Log("[ScoreServer] 仮サーバーへ送信: " + JsonUtility.ToJson(result));
            done?.Invoke(true, null);
        }
    }
}
