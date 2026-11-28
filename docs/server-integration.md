# 外部サーバーとの連携（受け皿）

ゲームは、外部のサーバーと次の 2 つをやりとりする予定。**プロトコルと API はまだ決まっていない**ので、今は受け皿だけ用意している。

1. **ラウンドを始めるとき**、遊ぶ人の名前をサーバーから受け取る
   - ひとりで遊ぶ・二丁拳銃: 1 人ぶん → 1P
   - ふたりで対戦（通信なし）: 2 人ぶん → 1P・2P
2. **ラウンドが終わったとき**、それぞれのスコアを名前と一緒にサーバーへ送る

LAN 対戦（ルームを作る・入る）では使わない。

---

## 1. コードの場所

| ファイル | 中身 |
|---|---|
| `Assets/Scripts/TsuriIto/Server/ScoreServer.cs` | やりとりのインターフェース `IScoreServer`、送受信するデータの形、今使っている実装 |
| `Assets/Scripts/TsuriIto/GameSession.cs` の「外部サーバー」の段 | いつ名前を聞くか・いつ結果を送るか（`OnLocalRoundStarted` / `SubmitLocalRoundResult`） |

ゲーム側は `ScoreServer.Current`（`IScoreServer`）だけを使う。

| 実装 | 使うとき | 動き |
|---|---|---|
| `OfflineScoreServer` | 今（既定） | 名前は受け取らない（ゲームで入力した名前のまま）。送る内容は端末に JSON で保存する |
| `FakeScoreServer` | 起動引数 `-fakeserver` | 名前「テスト太郎」「テスト花子」を返す。送る内容をログに出し、JSON でも保存して「送れた」と答える |

---

## 2. サーバーができたらやること

1. `IScoreServer` を実装したクラスを作る（例: `HttpScoreServer`）
2. 起動時に `ScoreServer.Current = new HttpScoreServer(...);` を入れる（`GameSession.Awake` の最初など）
3. 必要なら、送信待ちフォルダにたまっている JSON を送り直す処理を足す（下の 4 章）

```csharp
public interface IScoreServer
{
    string Name { get; }                                          // 画面に出す名前（例: "大会サーバー"）
    void RequestPlayers(int count, Action<ServerPlayer[]> done);  // 名前を count 人ぶん
    void SubmitResult(RoundResult result, Action<bool, string> done);   // 結果を送る（成功 / 失敗と理由）
    void RequestRanking(int count, Action<RankingEntry[], string> done); // ランキング（上位 count 件）
}
```

**約束**

- どのメソッドもメインスレッドから呼ばれる。**コールバックもメインスレッドで呼ぶこと。** HTTP なら `UnityWebRequest` とコルーチンを使えばよい。
- `RequestPlayers` は、受け取れない・使わないときは `done(null)`。そのときはゲームで入力した名前で遊ぶ。
  - 人数が足りない・名前が空の人は、その人だけゲームの名前を使う。
- 返事が遅れてもかまわない。カウントダウン中やゲームの途中で届いても、その時点で名前が置き換わる。
  - ただし、次のラウンドを始めたあとに届いた古い返事は捨てる。
- 名前を受け取ると、画面に「サーバーから名前を受け取りました: 1P ○○ / 2P △△」と出る。
- `SubmitResult` が `done(false, 理由)` を返すと、画面に「結果を送れませんでした: 理由」と出る（オフラインのときは出さない）。

---

## 3. データの形

### 受け取る: `ServerPlayer`（1 人ぶん。`RequestPlayers` で配列を返す。順番が 1P、2P）

| 項目 | 型 | 内容 |
|---|---|---|
| `id` | string | サーバー側の ID（あれば）。結果を送るときにそのまま返す |
| `name` | string | 画面に出す名前 |

### 送る: `RoundResult`（1 ラウンドぶん）

| 項目 | 型 | 内容 |
|---|---|---|
| `roundId` | string | 端末で作るラウンドの ID（12 文字）。送り直したときの重複チェックに使える |
| `mode` | string | `"solo"`（ひとり）/ `"dual"`（二丁拳銃）/ `"versus"`（ふたり対戦） |
| `startedAt` / `endedAt` | string | 始めた・終わった時刻（ISO 8601、UTC） |
| `roundSeconds` | number | 制限時間（秒） |
| `device` | string | 端末の呼び名（PlayerPrefs `deviceLabel`。決めていなければ空。Mac の名前は持ち主の名前が入ることがあるので使っていない） |
| `players` | `PlayerResult[]` | プレイヤーごとの結果（1P、2P の順） |

`PlayerResult`

| 項目 | 型 | 内容 |
|---|---|---|
| `slot` | number | 1 = 1P、2 = 2P |
| `id` | string | サーバーから受け取った ID（受け取っていなければ空） |
| `name` | string | 名前 |
| `score` | number | 点数 |
| `catches` | number | 捕まえた匹数 |
| `rank` | number | 順位（同点は同じ順位） |
| `fish` | `{species, count}[]` | 種類ごとの匹数（`species` は tai / shimaaji / buri / okoze / maguro。0 匹の種類は入らない） |

例（`-fakeserver` でふたり対戦したときに実際に出たもの）:

```json
{
  "roundId": "755d8cf1abb7",
  "mode": "versus",
  "startedAt": "2026-11-28T15:24:06.9622090Z",
  "endedAt": "2026-11-28T15:24:20.3587110Z",
  "roundSeconds": 10.0,
  "device": "",
  "players": [
    { "slot": 1, "id": "test-001", "name": "テスト太郎", "score": 1550, "catches": 7, "rank": 2,
      "fish": [ { "species": "tai", "count": 4 }, { "species": "shimaaji", "count": 2 }, { "species": "buri", "count": 1 } ] },
    { "slot": 2, "id": "test-002", "name": "テスト花子", "score": 3185, "catches": 10, "rank": 1,
      "fish": [ { "species": "tai", "count": 2 }, { "species": "shimaaji", "count": 4 }, { "species": "buri", "count": 2 }, { "species": "okoze", "count": 2 } ] }
  ]
}
```

JSON にするときは `JsonUtility.ToJson(result)` で、この形になる。

---

## 3.5 アトラクションの流れでのタイミング

- 名前: タイトルで引き金が引かれると「じゅんび中」の画面で `RequestPlayers(2, …)` を呼ぶ（次の参加者を最大 2 人）。モードが決まる前なので、ひとりで遊ぶときは 1 人目だけを使う。ゲーム開始時には聞き直さない
- 結果: リザルト画面に入ったとき（ラウンド終了時）に `SubmitResult`。リザルトは最低 3 秒出るので、そのあいだに送る
- 送れなかったとき（`done(false, …)`）は、ゲーム側が `ScoreOutbox` に保存する（実装側で保存しなくてよい）

## 4. 送信待ちの JSON（サーバーができるまでの結果）

オフラインのあいだ、ラウンドの結果は次のフォルダに 1 ラウンド 1 ファイルで保存される。

```
~/Library/Application Support/DefaultCompany/TsuriIto/score_outbox/<終わった時刻>_<roundId>.json
```

送れなかった結果（オフラインのときも、サーバーがエラーを返したときも）はここに保存される。
**一括送信**は `ScoreOutbox.ResendAll(server, done)` で、送れたファイルから消す。次のどちらかで実行できる:

- デベロッパーツール（F1）の「送信待ちの結果 n 件 → 一括送信」
- 起動引数 `-resendoutbox`（起動時に送る）

手動で送る場合は、このフォルダの JSON をそのままサーバーへ渡せばよい（1 ファイル = 1 ラウンドの `RoundResult`）。
`roundId` で重複をはじけるので、同じものを 2 回送っても困らないようにしておくとよい。

---

## 5. 確かめ方

```bash
Builds/TsuriIto.app/Contents/MacOS/TsuriIto -autotest /tmp/shots -versus -shortround -nogun -fakeserver
```

- ボットが 1P・2P で 10 秒遊び、名前が「テスト太郎」「テスト花子」になる
- 終わると、ログ（`~/Library/Logs/DefaultCompany/TsuriIto/Player.log`）に `[ScoreServer] 仮サーバーへ送信: {...}` が出る

## 6. ランキング

- タイトルに来るたびに 1 回 `RequestRanking(5, done)` を呼ぶ。`done(entries, note)` の `entries` は点数の高い順（`RankingEntry`: `name` / `score` / `mode`（solo・dual・versus）/ `at`）
- `entries` が空・null でもエラーにしない。`note` に一言（例「まだ記録がありません」）を入れると、ランキングの枠の隅に小さく出る
- 例外を投げた・返事が無いときも、タイトルは普通に出る（「ランキングを取得できませんでした」と小さく出す）
- サーバーが無いとき（`OfflineScoreServer`）は、この端末の記録（`LocalScores`、`persistentDataPath/local_scores.json`、最大 500 件）から作る。ゲーム側はサーバーの有無に関係なく、毎ラウンドこの端末にも記録している
- スコアは最終スコア（二丁拳銃は半分）。ゴミを取ると −300 なので、マイナスのスコアもありうる

