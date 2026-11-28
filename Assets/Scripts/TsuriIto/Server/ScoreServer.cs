using System;
using System.Collections.Generic;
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

    /// <summary>ランキングの 1 行</summary>
    [Serializable]
    public class RankingEntry
    {
        public string name = "";
        public int score;
        /// <summary>"solo" / "dual" / "versus"</summary>
        public string mode = "";
        /// <summary>遊んだ時刻（ISO 8601、UTC）</summary>
        public string at = "";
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

        /// <summary>
        /// ランキング（上位 count 件、点数の高い順）を受け取る。done(entries, note)。
        /// entries が null / 空でもエラーにしない（note に「まだ記録がありません」など、画面の隅に小さく出す一言）
        /// </summary>
        void RequestRanking(int count, Action<RankingEntry[], string> done);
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

        public static string OutboxDir => ScoreOutbox.Dir;

        public void RequestPlayers(int count, Action<ServerPlayer[]> done) => done?.Invoke(null);

        /// <summary>サーバーが無いので、この端末で遊んだ記録からランキングを作る</summary>
        public void RequestRanking(int count, Action<RankingEntry[], string> done)
        {
            var top = LocalScores.Top(count);
            done?.Invoke(top, top.Length == 0 ? "まだ記録がありません" : "サーバー未接続のため、この端末の記録です");
        }

        public void SubmitResult(RoundResult result, Action<bool, string> done)
        {
            bool saved = ScoreOutbox.Save(result);
            done?.Invoke(false, saved ? "サーバー未接続（結果は端末に保存しました）" : "保存できませんでした");
        }
    }

    /// <summary>
    /// 送信待ちの結果（送れなかったもの）。端末に 1 ラウンド 1 ファイルの JSON で置いておき、あとで一括送信する。
    /// 一括送信: デベロッパーツールの「送信待ちを一括送信」、または起動引数 -resendoutbox
    /// </summary>
    public static class ScoreOutbox
    {
        public static string Dir => Path.Combine(Application.persistentDataPath, "score_outbox");

        public static int Count
        {
            get { try { return Directory.Exists(Dir) ? Directory.GetFiles(Dir, "*.json").Length : 0; } catch { return 0; } }
        }

        /// <summary>送れなかった結果を保存する（同じ roundId は上書き）</summary>
        public static bool Save(RoundResult result)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                string path = Path.Combine(Dir, $"{result.endedAt.Replace(":", "").Replace("-", "")}_{result.roundId}.json");
                File.WriteAllText(path, JsonUtility.ToJson(result, true));
                Debug.Log($"[ScoreServer] 送信待ちに保存しました: {path}");
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[ScoreServer] 保存できませんでした: " + e.Message);
                return false;
            }
        }

        /// <summary>
        /// 送信待ちを 1 件ずつ順に送り、送れたものは消す。終わったら done(送れた数, 送れなかった数)。
        /// サーバーが OfflineScoreServer のときは何もしない（done(0, 件数)）
        /// </summary>
        public static void ResendAll(IScoreServer server, Action<int, int> done)
        {
            string[] files;
            try { files = Directory.Exists(Dir) ? Directory.GetFiles(Dir, "*.json") : Array.Empty<string>(); }
            catch { files = Array.Empty<string>(); }
            if (server == null || server is OfflineScoreServer) { done?.Invoke(0, files.Length); return; }
            int ok = 0, ng = 0;
            void Next(int i)
            {
                if (i >= files.Length) { Debug.Log($"[ScoreServer] 一括送信: 送れた {ok} 件、送れなかった {ng} 件"); done?.Invoke(ok, ng); return; }
                RoundResult r = null;
                try { r = JsonUtility.FromJson<RoundResult>(File.ReadAllText(files[i])); } catch { }
                if (r == null) { ng++; Next(i + 1); return; }
                // 送信待ちから送るときは、保存し直さない（失敗したらファイルを残すだけ）
                server.SubmitResult(r, (sent, error) =>
                {
                    if (sent) { ok++; try { File.Delete(files[i]); } catch { } }
                    else ng++;
                    Next(i + 1);
                });
            }
            Next(0);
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

        public void RequestRanking(int count, Action<RankingEntry[], string> done)
        {
            var top = LocalScores.Top(count);
            done?.Invoke(top, top.Length == 0 ? "まだ記録がありません（仮サーバー）" : null);
        }

        public void SubmitResult(RoundResult result, Action<bool, string> done)
        {
            Debug.Log("[ScoreServer] 仮サーバーへ送信: " + JsonUtility.ToJson(result));
            done?.Invoke(true, null);
        }
    }

    /// <summary>
    /// この端末で遊んだ記録（サーバーがあってもなくても、毎ラウンド保存する）。サーバーが無いときのランキングに使う。
    /// 保存先: persistentDataPath/local_scores.json（最大 500 件）
    /// </summary>
    public static class LocalScores
    {
        [Serializable] class Store { public List<RankingEntry> entries = new List<RankingEntry>(); }
        static string PathOf => Path.Combine(Application.persistentDataPath, "local_scores.json");
        const int Keep = 500;

        static Store Load()
        {
            try { return File.Exists(PathOf) ? JsonUtility.FromJson<Store>(File.ReadAllText(PathOf)) ?? new Store() : new Store(); }
            catch { return new Store(); }
        }

        public static void Add(RoundResult r)
        {
            try
            {
                var st = Load();
                foreach (var p in r.players) st.entries.Add(new RankingEntry { name = p.name, score = p.score, mode = r.mode, at = r.endedAt });
                st.entries.Sort((a, b) => b.score.CompareTo(a.score));
                if (st.entries.Count > Keep) st.entries.RemoveRange(Keep, st.entries.Count - Keep);
                File.WriteAllText(PathOf, JsonUtility.ToJson(st));
            }
            catch (Exception e) { Debug.LogWarning("[ScoreServer] この端末の記録を保存できませんでした: " + e.Message); }
        }

        public static RankingEntry[] Top(int n)
        {
            var st = Load();
            st.entries.Sort((a, b) => b.score.CompareTo(a.score));
            return st.entries.GetRange(0, Mathf.Min(n, st.entries.Count)).ToArray();
        }
    }
}
