# エンジニア向けガイド（コードの地図）

どこに何があって、どの処理をどこでどう動かしているかをまとめたもの。
遊び方・ルールは [game-design.md](game-design.md)、開き方・ビルド・起動オプションは [setup.md](setup.md)、
展示サーバーとの通信は [server-integration.md](server-integration.md)、銃のハードとデータ形式は [hardware-reference.md](hardware-reference.md)。

- Unity **6000.3.28f1** / URP。追加パッケージなし（Input System・URP など標準のものだけ）
- **シーンは空**。`Assets/Scenes/SampleScene.unity` を Play すると、`GameSession.Boot()`（`RuntimeInitializeOnLoadMethod`）がカメラ・海・UI・音を全部コードで組み立てる
- **絵・音のファイルは無い**。段ボール風の絵（`CardboardArt`）も効果音・BGM（`SoundSynth`）も起動時にコードで作る
- UI は全部 **IMGUI**（`OnGUI`）。画面は「高さ 720」基準の座標で描き、`GUI.matrix` で拡大している（`Scale = Screen.height / 720`）

---

## 1. フォルダ

```
Assets/
  Scenes/SampleScene.unity        空のシーン（Play するだけ）
  Editor/
    BuildMac.cs                   メニュー TsuriIto > Build macOS / -executeMethod BuildMac.Build
    AxisFixSelfTest.cs            軸の修正・回り続け補正の計算の自己テスト（TsuriIto > Self Test Axis Fix）
  Resources/
    Shaders/CardboardUnlit.shader 段ボールの板（カットアウト・半透明）用
    Shaders/DevLit.shader         デベロッパーツールの銃モデル用
    （Fonts/Head.ttf を置くと見出しのフォントになる。FishPhotos/<key>.png を置くと魚の絵が写真になる）
  Scripts/TsuriIto/
    GameSession.cs                ゲーム全体の進行役（モード・毎フレームの更新・イベントの振り分け）
    AttractionFlow.cs             アトラクションの画面の流れ（タイトル → … → ありがとう）
    GameHud.cs                    ゲーム中・リザルトの画面（IMGUI）
    DevTools.cs                   デベロッパーツール（F1）
    CalibrationWizard.cs          的を 3 つ狙うキャリブレーション
    DevAutoTest.cs                起動引数で動く自動テスト（-autotest …）
    Game/                         ゲームのルール（表示や入力に依存しない）
      WorldState.cs               海の状態（魚・網・プレイヤー・イベント）＋ 通信用のシリアライズ
      GameSimulation.cs           ルールの計算（出現・移動・当たり判定・得点・時間・段階）
      FishSpecies.cs              魚・ゴミの種類と、バランスの数値（Balance）
      GameView.cs                 WorldState → GameObject（魚・網・照準・イワシの群れの演出）
    Controller/                   マグロ銃
      GunReceiver.cs              ドングルから USB シリアルで受信、銃ごとの状態・ボタンイベント・LED 命令
      AimInput.cs                 銃（またはマウス）→ 照準方向と発射。銃の割り当て・補正の重ね合わせ
      GunPoseCalibration.cs       的のキャリブレーション（加速度 + 姿勢）
      GunAxisFix.cs               軸の修正モード（4 つの動き → 軸の付け替え）
      GunZero.cs                  初期値（0,0,0）と回り続け（ドリフト）の補正
    Art/                          見た目
      CardboardArt.cs             段ボール風のテクスチャ・魚 / ゴミの絵・板（Card）の手続き生成
      OceanStage.cs               海の背景・カメラ
      CameraFx.cs                 画面のゆれ・ズーム
      Fx.cs                       パーティクル（紙吹雪・泡など。500 個のプール）
      ResultPile.cs               リザルトの「捕った魚の山積み」（物理）
    Audio/
      SoundSynth.cs               効果音・BGM の合成
      GameAudio.cs                鳴らす・BGM の切り替え
    Net/                          LAN 対戦（同じ Wi-Fi）
      LanTransport.cs             UDP（ポート 47777）
      LanRoom.cs                  ホスト（LanHost）・ゲスト（LanClient）・ルーム探索
    Server/                       外部サーバー
      ScoreServer.cs              IScoreServer（名前・結果・ランキング）、オフライン実装、送信待ち、端末の記録
      StationClient.cs            展示の API（WebSocket のステーション）と、その IScoreServer 実装
docs/                             このファイルを含むドキュメント
```

---

## 2. 全体の構造

```mermaid
flowchart LR
  subgraph 入力
    Dongle[ドングル USB] --> GR[GunReceiver]
    Mouse[マウス / キーボード]
    GR --> AI1[AimInput 1丁目]
    GR --> AI2[AimInput 2丁目]
    Mouse --> AI1
  end
  subgraph 進行
    GS[GameSession]
    AF[AttractionFlow]
  end
  subgraph ルール
    SIM[GameSimulation] --> WS[(WorldState)]
  end
  subgraph 表示
    GV[GameView] --> FX[Fx / CameraFx / ResultPile]
    HUD[GameHud]
    AUD[GameAudio]
  end
  subgraph 通信
    LAN[LanHost / LanClient]
    SRV[IScoreServer: Offline / Station]
  end
  AI1 --> GS
  AI2 --> GS
  AF -->|StartSolo / StartVersus / BackToTitle| GS
  GS -->|Fire / SetAim / Tick| SIM
  WS --> GV
  GV -->|イベント| GS
  GS --> HUD
  GS --> AUD
  WS <--> LAN
  GS -->|結果| SRV
  AF -->|参加者・ランキング| SRV
```

**ポイント**

- **ルール（`Game/`）は表示に依存しない**。`GameSimulation` が `WorldState` を書き換え、`GameView` はそれを読んで GameObject を作る・動かすだけ
- 同じ `WorldState` を、ひとり / ふたり対戦では手元の `GameSimulation` が、LAN のゲストではホストから届いたスナップショットが持つ。**表示はどちらも同じコード**
- 演出・音・HUD のきっかけは `WorldState.Events`（捕獲・ヒット・ゴミ・段階の切り替えなど）。`GameView.Apply` が連番で 1 回ずつ処理し、`GameView.EventReceived` → `GameSession.OnGameEvent` → `GameHud.OnGameEvent` / 音 / LED に配る

---

## 3. 1 フレームの流れ

`GameSession.Update()`（`SessionMode` で分岐）

| モード | やること |
|---|---|
| `Title` | 何も動かさない（空の海 `titleState` を表示） |
| `Solo`（ひとり・二丁拳銃・ふたり対戦） / `Host` | `AimInput.FireDown` → `Sim.Fire()`、`Sim.SetAim()` → `Sim.Tick(dt)` → `Host?.Update()` → `View.Apply(Sim.State)` |
| `Client`（LAN のゲスト） | 照準と発射をホストへ送る → `Client.Update()` → 届いたスナップショットを `View.Apply(…, interpolate: true)` |

ほかに毎フレーム動くもの（それぞれの `Update`）:

- `GunReceiver` … 受信スレッドが溜めたパケット・ボタンイベントをメインスレッドで配る
- `AimInput` … 銃の姿勢 → 照準方向（`AimDirection`）、発射（`FireDown`）、長押しで初期値を確定
- `AttractionFlow` … 画面の流れ（下の 5 章）
- `StationClient` … 受信したメッセージを配る・ping・結果の再送
- `GameView.Update` … 魚の振り子・網・イワシの手前の群れ・マグロのオーラ
- `GameHud.Update` … ポップアップ・スコアの数え上がり・逆転判定

---

## 4. ゲームのルール（`Game/`）

### WorldState（`WorldState.cs`）

| 型 | 中身 |
|---|---|
| `FishData` | 魚（とゴミ）。`Id` `Species` `Hp` `Pos` `Dir`。ホストだけが使う `Speed` `BaseY` `Phase` `Rise`（上下の速さ） |
| `NetData` | 網。`Owner`（プレイヤー番号）`Pos` `Age`、ホストだけ `Vel` `Travelled` |
| `PlayerData` | `Id` `Name` `Score` `Catches` `Combo` `Aim`、ホストだけクールダウン・コンボの時刻 |
| `GameEvent` | `Type`（Hit / Catch / Junk / MaguroAppear / RoundStart / RoundEnd / StageChange / SardineStorm …）・連番・誰が・何を・何点・どこで |
| `WorldState` | `Phase`（Lobby / Countdown / Playing / Result）`TimeLeft` `Stage`（Calm / Normal / Storm / Finale）と上の一覧。`Write` / `Read` で LAN のスナップショットにする |

### GameSimulation（`GameSimulation.cs`）

- `StartRound()` → 3 秒のカウントダウン → `Balance.RoundSeconds`（30 秒）
- `Tick(dt)`: 段階の判定（`Stage` = 経過時間の割合）→ 出現（`SpawnFish` / `SpawnSardineStream` / `SpawnJunk`）→ 移動（`MoveFish`）→ 網の移動と当たり判定（`MoveNets` → `FindHit` → `OnHit`）
- 当たり判定: 網が前のフレームから今のフレームまでに、魚の板（z）を横切ったかを見て、その位置で楕円の中か判定。いちばん手前の魚に当たる
- `OnHit`: ゴミ = 一律マイナス（`Balance.JunkPoints`）。何発も要る魚 = HP を減らして当てボーナス。捕獲 = 点数 × コンボ倍率
- 段階（`OnStageChange`）: イワシの大群の開始で最初の波を画面全体に置く。マグロの段階でイワシを走り去らせ、マグロを 1 匹 → 2.5 秒後にもう 1 匹（逆向き）
- 外しても減点しない（`OnMiss` は回数を数えるだけ）

### バランスの数値（`FishSpecies.cs`）

- `FishSpecies.All`: 魚 6 種 + ゴミ 3 種（点数・HP・速さ・大きさ・色・出やすさ）。`IsJunk` = 点数がマイナス
- `Balance`: ラウンドの長さ・段階の区切り（割合）・魚の最大数・出現間隔・イワシの大群・ゴミの量（`JunkRate`）・マグロの数・コンボ倍率など。**ゲームの調整はほぼここだけ**

---

## 5. 画面の流れ（`AttractionFlow.cs`）

`enum Step { Title, Server, Calib1, Mode, SoloStyle, Calib2, Explain, Game, Result, Thanks, Staff }`

```mermaid
stateDiagram-v2
  [*] --> Title
  Title --> Server: 引き金（引いた銃が 1P）
  Server --> Title: ← もどる
  Server --> Calib1: 参加者が来た / クライアント完結
  Calib1 --> Mode: クライアント完結
  Calib1 --> SoloStyle: 展示 1 人
  Calib1 --> Calib2: 展示 2 人以上
  Mode --> SoloStyle: ひとり
  Mode --> Calib2: ふたり
  SoloStyle --> Explain: 1 丁
  SoloStyle --> Calib2: 二丁拳銃
  Calib2 --> Explain
  Explain --> Game: 引き金（展示は round_started も待つ）
  Game --> Result
  Result --> Thanks: 3 秒以上 + 全員が引き金
  Thanks --> Title
```

- 進み方は `Update()` の `switch (Current)`、描画は `OnGUI()` の `switch`。各画面は `DrawTitle` / `DrawServer` / `DrawCalib` / `DrawChoice` / `DrawExplain` / `DrawResultPrompt` / `DrawThanks`
- 入力: 銃のボタン（`GunReceiver.ButtonEvent` を `pressedGuns` に溜める）、係員用に Space / Enter・マウス・数字キー・M（モード切り替え）・Backspace（もどる）・Tab（係員用メニュー）
- 銃合わせ = `AimInput.SetZeroNow()`（初期値を確定）。2 丁目は `AimInput.StartPicking()` → 引き金を引いた銃に決まった瞬間に初期値を確定
- ゲームの開始は `GameSession.StartSolo(dual)` / `StartVersus()`。参加者の名前・ID は `GameSession.SetParticipants()` で先に渡す
- 流れの外（係員用メニュー・自動テスト）からゲームが始まったら `Step.Staff` で脇に寄る。タイトルに戻ったら最初から
- 右上のバッジ（`DrawModeBadge`）: サーバー接続中 / 接続待ち / クライアント完結
- **モードが変わるときの後片付けは `GameSession.Cleanup()` に集約**（表示・ポップアップ・パーティクル・山積み・画面のゆれを全部消す）

---

## 6. マグロ銃（`Controller/`）

### 受信（`GunReceiver.cs`）

- ドングル（ESP32-C3）が USB シリアル（921600bps）で流すフレーム `0xAA 0x55 | len | payload | XOR` を、受信スレッドで読む。銃は最大 4 丁（`GUN_ID` 0〜3）、送信元の MAC 付き
- 銃ごとの最新状態 `GunState`（`RawQuat` 姿勢、`RawAccel` 加速度、ボタン、LED の状態、IMU OK）と、ボタンの押した / 離したイベント（`ButtonEvent`。1 パケットごとに比べるので短い押しも取りこぼさない）
- LED の命令（`LedOn` / `LedBlink` / `LedPulse`）を、フレーム `0xAA 0x56` でドングルへ書く
- macOS では Mono の `SerialPort` がバイナリを取りこぼすので、`/dev/cu.*` をファイルとして開いて読む。ドングルのポートは自動で探す（フレームが流れてくるポートを選ぶ）
- `-nogun` で仮のデータ（キーボード）

### 照準（`AimInput.cs`）

姿勢は次の順に重ねて求める（`GunPose`）:

```
生のクォータニオン
  → GunZero.Compensate（回り続けの補正）          … CompensatedRaw
  → GunAxisFix.Apply（軸の修正モード）
     または GunPoseCalibration.Pose（的のキャリブレーション）
     または 手動の軸設定（ToUnity・銃口の軸・反転）   … BasePose
  → GunZero.Apply（初期値 0,0,0 からの差）          … GunPose
```

- 照準は `GunPose` の銃口の向き（+Z）の上下・左右の角度 × 感度 → カメラから見た方向（`AimDirection`）
- 銃の割り当て: MAC を `PlayerPrefs` に覚えて、その銃だけを使う（近くの他人の銃を拾わない）。2 丁目（`Slot = 1`）は二丁拳銃の左手 / ふたり対戦の 2P
- 引き金・キャリブボタン = 発射。1 秒長押し = 初期値を確定
- 設定はすべて `PlayerPrefs`（キーは [setup.md](setup.md) 4 章）。1 丁目と 2 丁目で別々

### 補正のクラス

| クラス | 何を | 計算 |
|---|---|---|
| `GunPoseCalibration` | 的を 3 つ狙う（`CalibrationWizard`） | 静止時の加速度 = 上、上の的で傾いた向き = 銃口、右の的で左右の手を決める |
| `GunAxisFix` | 上下・左右・ひねりの入れ替わり / 逆 | 正面・上・右・ひねりの 4 姿勢の回転軸から、いちばん近い直交行列（極分解）。加速度を使わない |
| `GunZero` | 初期値と回り続け | 置いたまま 5 秒の回転から一定速度のドリフトを求め、時間とともに打ち消す |

計算は `AxisFixSelfTest` で、ランダムな取り付け向き・クォータニオンの約束・ドリフトを作って確かめられる。

---

## 7. 表示（`Game/GameView.cs`・`Art/`）

- 魚 = 割りばしで吊るした段ボールの板（`CardboardArt.Card`）。振り子のゆれ・ぱたぱた・当たったときの光り・影。イワシとゴミは棒なし
- 補間: ホスト・ひとりは毎フレームの位置、ゲストは 20Hz のスナップショットをなめらかに補間
- 捕まった魚は `CaughtFishAnim`（網に絡まって落ちる）、外れた網は `NetVanish`
- イワシの大群の「手前の群れ」は見た目だけ（`UpdateSwarm`、カメラ基準で右下 → 左上）
- マグロとゴミは後ろに輪（オーラ）。`MaguroOnScreen` を HUD の目印に渡す
- 絵の生成（`CardboardArt`）: 魚は `InsideFish`（形）+ `PaintFish`（模様）、ゴミは `InsideJunk` + `PaintJunk`。段ボールのふち・厚みも作る。結果はキャッシュ
- リザルトの山積み（`ResultPile`）: 画面の範囲の手前に箱（床・壁の当たり判定）を置き、魚の板に `Rigidbody`（Z 固定・回転は Z だけ）を付けて落とす

---

## 8. 画面の文字（`GameHud.cs`）

- `DrawGame`: 上のバー（時間・スコア）、カウントダウン、コンボ、ふたり対戦の綱引きバー・「+100」・逆転、マグロの目印、カットイン（`DrawCutIn`）
- `DrawResult` / `DrawBreakdown`: リザルトの内訳（`Breakdown` をイベントから集計）と山積みの開始
- 見出しの文字は `Sticker()`（影 → 太いふち → 白いふち → グラデーション → つや）。カットインは `StickerPop()`（1 文字ずつ弾む）。26 未満の大きさは軽い描き方
- **注意**: `GUIStyle` は大きさごとに作って使い回し、描くたびに大きさ・色を変えない（変えると文字が化けた）。色は `GUI.color` で付ける。Mac に入っているフォントを `CreateDynamicFontFromOSFont` で読むと別の文字列が描かれる不具合があったので使わない（`Resources/Fonts/Head.ttf` を置く方式）

---

## 9. 音（`Audio/`）

- `SoundSynth`: 起動時に `AudioClip` を合成（マリンバ・ラッパ・太鼓・ノイズ）。効果音（発射・ヒット・捕獲・ファンファーレ・カットインのジャーン・イワシのザザーッ・マグロのテーマ・ゴミの残念なラッパ…）と BGM 3 曲（ふつう・急かす・イワシの大群）
- `GameAudio.SetMood`: BGM をクロスフェードで切り替え。段階ごとに `GameSession.UpdateMoodAndCues` が選ぶ
- `GameAudio.PanOf`: 画面上の位置で左右に振る

---

## 10. 通信

### LAN 対戦（`Net/`）

- 自前の UDP（`LanTransport`、ポート 47777）。ホスト権威型: ホストが `GameSimulation` を動かし、20Hz で `WorldState` のスナップショットを送る。ゲストは 30Hz で照準と発射を送る
- ルーム探索はブロードキャスト。4 桁のルームコード。最大 4 人
- イベントはスナップショットに 1.2 秒入れ続けて、取りこぼしを防ぐ（連番で 1 回だけ処理）

### 外部サーバー（`Server/`）

- ゲームは `ScoreServer.Current`（`IScoreServer`）だけを使う: `RequestPlayers`（名前）・`SubmitResult`（結果）・`RequestRanking`（ランキング）
- 実装: `OfflineScoreServer`（クライアント完結。名前なし・端末の記録からランキング）、`StationScoreServer`（展示の API）、`FakeScoreServer`（テスト用 `-fakeserver`）
- **端末の記録**: 毎ラウンド `LocalScores`（`local_scores.json`）に必ず残す。**送信待ち**: 送れなかった結果は `ScoreOutbox`（`score_outbox/*.json`）に残し、DevTools / `-resendoutbox` で一括送信
- 展示の API（`StationClient`）: `ClientWebSocket` + `JsonUtility`（追加の依存なし）。`station.json` があれば接続、無ければ何もしない。メッセージ・再接続・再送の詳細は [server-integration.md](server-integration.md) 0 章
- サーバーを使うか / クライアント完結かは `AttractionFlow.ClientOnly`（タイトル・じゅんび中で M / ボタン、`-offline`）

---

## 11. 保存しているもの

| 何 | どこ |
|---|---|
| 銃の割り当て・キャリブレーション・軸の修正・初期値・軸設定・名前・モード | `PlayerPrefs`（`~/Library/Preferences/unity.DefaultCompany.TsuriIto.plist`） |
| この端末で遊んだ記録（ランキング用） | `persistentDataPath/local_scores.json` |
| 送れなかった結果 | `persistentDataPath/score_outbox/*.json` |
| 展示の API の設定（秘密） | `persistentDataPath/station.json`（`.gitignore` 済み） |

`persistentDataPath` = `~/Library/Application Support/DefaultCompany/TsuriIto`

---

## 12. 確かめ方

- **自動テスト**（ビルドしたアプリに起動引数）: `-autotest <保存先>` にいろいろ組み合わせる。各画面のスクリーンショットが保存される。一覧は [setup.md](setup.md) 7 章と `DevAutoTest.cs` の先頭
  - `-attraction`（流れを一周）、`-versus` / `-dual`、`-fullround`（30 秒の各段階）、`-replay`（表示が残らないか）、`-flowbuttons`（切り替え・もどる）、`-shortround`（10 秒）、`-nogun`、`-fakeserver`、`-station-config <path>`
- **計算の自己テスト**: Editor メニュー TsuriIto > Self Test Axis Fix（`-executeMethod AxisFixSelfTest.Run`）
- **ビルド**: TsuriIto > Build macOS（`-executeMethod BuildMac.Build`）→ `Builds/TsuriIto.app`
- エディタを開いたままバッチでビルドしたいときは、プロジェクトをコピーしてそちらでビルドする（同じプロジェクトを 2 つの Unity で開けないため）

---

## 13. 変えたいとき（よくある場所）

| やりたいこと | 場所 |
|---|---|
| 点数・魚の速さ・出現量・ラウンドの長さ・段階の区切り・ゴミの量 | `FishSpecies.cs`（`FishSpecies.All`、`Balance`） |
| 新しい魚 / ゴミ | `FishSpecies.All` に追加 → `FishPattern` と `CardboardArt.InsideFish/PaintFish`（ゴミは `InsideJunk/PaintJunk`） |
| 画面の流れ・文言 | `AttractionFlow.cs`（進み方は `Update`、描画は `Draw…`） |
| ゲーム中・リザルトの表示 | `GameHud.cs` |
| 演出（魚の動き・群れ・オーラ） | `GameView.cs`、パーティクルは `Fx.cs` |
| 効果音・BGM | `SoundSynth.cs`（作る）、`GameSession.OnGameEvent`（いつ鳴らすか） |
| 照準の感度・動ける範囲・長押しの秒数 | `AimInput` のフィールド（`sensitivity` `maxAngle` `recenterHoldTime`） |
| サーバーの実装を替える | `IScoreServer` を実装して `ScoreServer.Current` に入れる（[server-integration.md](server-integration.md)） |
