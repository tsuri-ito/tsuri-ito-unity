# セットアップ手順（つりいと / tsuri-ito-unity）

このリポジトリを clone してから、マグロ銃で遊べるようになるまでに必要な設定をまとめたもの。
ゲームの中身は [game-design.md](game-design.md)、銃のハードとデータ形式は [hardware-reference.md](hardware-reference.md) を参照。

---

## 1. 必要なもの

| もの | 内容 |
|---|---|
| Mac | macOS（動作確認は Apple Silicon）。Windows は未確認（シリアル読み取りが Mac 向けの実装を含む） |
| Unity | **6000.3.28f1**（Unity Hub からインストール。モジュールは Mac Build Support があれば OK） |
| マグロ銃 | XIAO ESP32C3 + GY-521（MPU-6050）+ 引き金 + キャリブボタン + LED。**無くてもマウスで遊べる** |
| ドングル | ESP32-C3 SuperMini（銃の電波を受けて USB で Mac に渡す）。Mac 1 台につき 1 個 |
| ファームを書く場合 | arduino-cli（または Arduino IDE）、ESP32 コア、MPU6050 ライブラリ（→ 5 章） |

---

## 2. プロジェクトを開く

```bash
git clone git@github.com:tsuri-ito/tsuri-ito-unity.git
```

1. Unity Hub →「追加」→ clone したフォルダを選ぶ → Unity **6000.3.28f1** で開く
   - 初回は `Library/` を作るので数分かかる（`Library/` `Temp/` `Logs/` `UserSettings/` `Builds/` は git に入れていない）
   - パッケージ（URP 17.3.0、Input System 1.20.1 など）は `Packages/manifest.json` から自動で入る
2. `Assets/Scenes/SampleScene.unity` を開いて ▶ Play
   - シーンの編集は不要。`GameSession` が起動時にステージ・UI・音を全部作る
   - 絵や音のファイルは無い（段ボール風の絵も効果音もコードで作っている）

### Unity の設定（リポジトリに入っているので、普通は触らなくてよい）

| 設定 | 値 | 理由 |
|---|---|---|
| Player > Api Compatibility Level | **.NET Framework**（`NET_Unity_4_8`） | ドングルのシリアル通信（`System.IO.Ports`）に必要。`BuildMac` がビルド時にも設定する |
| Player > Active Input Handling | Input System Package（new） | キーボード・マウスは Input System で読む |
| Player > Run In Background | ON | 対戦中に別ウィンドウを触っても通信が止まらないように |
| レンダーパイプライン | URP（`Assets/Settings`） | |

もし「`System.IO.Ports` が見つからない」というコンパイルエラーが出たら、
Edit > Project Settings > Player > Other Settings > **Api Compatibility Level を .NET Framework** にする。

---

## 3. ビルド（他の Mac に配る）

- メニュー **TsuriIto > Build macOS** → `Builds/TsuriIto.app`
- コマンドラインなら:

```bash
/Applications/Unity/Hub/Editor/6000.3.28f1/Unity.app/Contents/MacOS/Unity -batchmode -quit -projectPath . -executeMethod BuildMac.Build -logFile build.log
```

- 友だちの Mac には `TsuriIto.app` をコピーして渡す。初回は「開発元が未確認」で止まるので、右クリック →「開く」
- ブラウザ版（WebGL / unityroom）は**未対応**。ドングルのシリアル読み取りと LAN 対戦（UDP）がブラウザでは使えないため

---

## 4. マグロ銃をつなぐ

1. ドングルを Mac の USB に挿す（`/dev/cu.usbmodem*` として見える）
2. 銃の電源を入れる（電池でも USB でもよい。LED が光れば送信している）
3. Play（またはアプリを起動）→ 画面右下に「マグロ銃 接続中 (XIAO-A)」のように出れば OK
   - ドングルのポートは自動で探す。銃を USB で同時につないでいても、ドングルのデータが流れているポートを選ぶ

### 自分の銃を決める（近くに他の人の銃があるとき）

銃は電波をブロードキャストするので、近くの他人の銃のデータも届く。Unity は「自分の銃」を MAC で覚えて、その銃だけを使う。

- 見えている銃が 1 丁だけなら、自動でその銃を使う
- 2 丁以上見えたら **F1（デベロッパーツール）→「自分の銃」**
  - 「XIAO-A を使う」などのボタンを**クリック**して選ぶ（引き金が反応しない銃でも選べる）
  - または「銃を選ぶ」→ 自分の銃の引き金を引く
- 別の銃に替えたときに反応しなければ、「覚えている銃 … が見えません」と画面右下に出る → F1 で選び直すか「忘れる」

### キャリブレーション

- F1 →「キャリブレーション（的を 3 つ狙うだけ）」。画面の的を順に狙って引き金を引く
- **上下・左右・ひねりが入れ替わる / 逆になる**とき（上に向けたのに左右が動く、など）は F1 →「**軸の修正モード**」
  1. 銃を画面の正面に向けて止める → 引き金（または Enter / 画面の「記録」ボタン）
  2. 銃口だけを 45° くらい上げて止める → 記録
  3. 正面に戻して、銃口を右へ 45° くらい向けて止める → 記録
  4. 正面に戻して、右へ 45° くらいひねって止める → 記録
  - 4 つの動きから「どの軸がどの動きか・向きはどちらか」を計算して付け替える。結果に「いままでどう読まれていたか」も出る
  - 姿勢のデータ（クォータニオン）だけで決めるので、加速度とクォータニオンの軸が食い違っていても直せる
  - この結果は、的のキャリブレーション・手動の軸設定より優先される。「消す」で元に戻る。的のキャリブレーションをし直すと、そちらに切り替わる
  - 1 回に 1 つの動きだけにする。2 つの動きがまざると「動きがまざっています」と出てやり直しになる
- **止めているのに照準が回り続ける**ときは F1 →「初期値（0,0,0）と回り続けの補正」
  1. 銃を机などに置き、「**回り続けを測る**」を押して 5 秒触らない → 勝手に回る速さ（°/秒）を測って保存し、以後は時間とともに打ち消す
  2. 銃を画面の正面に向けて止め、「**初期値を確定**」→ その向きが 上下 0・左右 0・ひねり 0 になり、以後はそこからの差で照準が動く（保存される）
  - パネルの「今の回転の速さ」で、止めているときに 0 に近いか確かめられる（0.05°/秒より大きければ回り続けている）
  - 照準は加速度ではなく、センサーがジャイロから計算した姿勢（クォータニオン）で決まる。回り続けるのはこのジャイロの積み上げのずれ（ドリフト）なので、初期値を決めるだけでは止まらず、1 の補正が要る
  - 初期値を決めたときの加速度も保存し、詳細の「加速度」の横に差を表示する（照準には使わない）
  - 的のキャリブレーションや軸の修正をやり直すと、初期値は消える（決め直す）。回り続けの補正は残る
- 遊んでいて照準がずれてきたら、銃を画面の正面に向けて**引き金かキャリブボタンを 1 秒長押し** → 初期値を確定（今の向きが 上下 0・左右 0・ひねり 0 になって保存される。LED が 2 回点滅）
  - R キーは左右の向きだけを合わせ直す（正面リセット）
- 引き金・キャリブボタンを押すと網を撃つ

### 二丁拳銃モード

- タイトルの「二丁拳銃」で開始。左手の銃は F1 →「左手」に切り替えてから、上と同じ手順で選ぶ・キャリブレーションする
- 詳しくは [game-design.md](game-design.md) の「二丁拳銃モード」

### 保存される設定（PlayerPrefs）

保存先は `~/Library/Preferences/unity.DefaultCompany.TsuriIto.plist`（エディタもビルドも同じ）。

| キー | 中身 |
|---|---|
| `gun.boundMac` / `gun.boundMac.2` | 自分の銃（右手 / 左手）の MAC |
| `gunPose.*` / `gunPose..2*` | キャリブレーション結果（右手 / 左手） |
| `axisFix.*` / `axisFix..2*` | 軸の修正モードの結果（右手 / 左手） |
| `gunZero.*` / `gunZero..2*` | 初期値（0,0,0）と回り続けの補正（右手 / 左手） |
| `gunCalib.*` | 軸の向き・感度（デベロッパーツールの詳細設定） |

全部消して最初からやり直すには（Unity とアプリを閉じてから）:

```bash
defaults delete unity.DefaultCompany.TsuriIto
```

---

## 5. 銃・ドングルのファームウェア

ファームのソースはこのリポジトリには入っていない。`~/Project/Unity/HardWare-Study/Arduino` にある（別フォルダ・git 管理外）。

| スケッチ | 書き込む先 |
|---|---|
| `Gun/Gun.ino` | マグロ銃の XIAO ESP32C3（どの銃にも同じものを書く。MAC から GUN_ID を自動で決める） |
| `Dongle/Dongle.ino` | ドングルの ESP32-C3 SuperMini |
| `libraries/GunPacket` | 銃とドングルで共通のパケット定義 |

必要なもの:

| もの | バージョン |
|---|---|
| ESP32 コア（`esp32:esp32`） | 3.3.12 |
| MPU6050 ライブラリ（Electronic Cats / i2cdevlib） | 1.4.5 |

```bash
arduino-cli core install esp32:esp32
```

```bash
arduino-cli lib install MPU6050
```

書き込み（`HardWare-Study/Arduino` で実行。`<port>` は `ls /dev/cu.usbmodem*` で確認）:

```bash
arduino-cli compile --upload -p <port> --fqbn esp32:esp32:XIAO_ESP32C3 --libraries libraries Gun
```

- **書き込む前に、そのポートが本当に銃（またはドングル）か確かめる。** XIAO と SuperMini は同じようなポート名になる。
  `ioreg -p IOUSB -l -w0 | grep "USB Serial Number"` で MAC が見える
- 既知のボード: XIAO-A `80:F1:B2:61:86:C8`（GUN_ID 1）/ XIAO-B `1C:DB:D4:EC:E1:F4`（2）/ XIAO-C `1C:DB:D4:EC:E1:BC`（0、試作銃）/ ドングル `88:56:A6:7B:B0:64`
  新しい XIAO を増やしたら `Gun.ino` の `KNOWN_GUNS` と、Unity の `GunReceiver` の `KnownBoards` に足す

ピン: D1 = LED、D2 = 引き金、D3 = キャリブボタン（どちらも押すと GND につながる）、D4 = SDA、D5 = SCL（GY-521）。

---

## 6. 通信対戦（LAN）

- 全員が**同じ Wi-Fi**。片方が「ルームを作る」、もう片方が「ルームをさがして入る」→ ホストが「ゲームスタート」
- UDP **47777** 番を使う。初回起動で macOS が「受信を許可しますか」と聞いてきたら**許可**
  - 聞かれずにつながらないときは、システム設定 > ネットワーク > ファイアウォール でアプリを許可
- 学校・会社の Wi-Fi は端末どうしの通信（ブロードキャスト）を止めていることがある。そのときはスマホのテザリングなどで試す
- 同じ Mac でアプリを 2 つ起動してもテストできる

---

## 7. 開発用のオプション

ビルドしたアプリに付けるコマンドライン引数（`TsuriIto.app/Contents/MacOS/TsuriIto <引数>`）:

| 引数 | 動き |
|---|---|
| `-autotest <保存先>` | ボットが自動で遊び、スクリーンショットを保存して終了 |
| `-autohost` / `-autojoin` | 自動テストでルームを作る / 入る |
| `-autoreconnect` | 自動テストで切断・再接続も試す |
| `-dual` | 二丁拳銃で始める |
| `-fullround` | 30 秒のラウンドを最後まで遊び、各段階と結果を撮る |
| `-attraction` | アトラクションの流れ（タイトル → … → ありがとう → タイトル）を係員のキー操作の代わりに進めて、各画面を撮る（`-versus` でふたり対戦） |
| `-resendoutbox` | 送信待ちの結果を、起動時にサーバーへ一括送信する |
| `-offline` | 展示の API の設定があっても、クライアント完結で起動する（その回だけ） |
| `-station-config <path>` | 展示の API の設定ファイル（station.json）の場所（既定は persistentDataPath/station.json。[server-integration.md](server-integration.md) 0 章） |
| `-replay` | ラウンドのあとタイトルに戻り、もう一度始める（前のゲームの表示が残らないかの確認） |
| `-versus` | 通信なしのふたり対戦で始める（ボットが 1P と 2P で撃つ） |
| `-shortround` | 1 ラウンドを 10 秒にする |
| `-wizard` | キャリブレーション画面を試す |
| `-devtools` | 起動時にデベロッパーツールを開く |
| `-nogun` | ドングルを使わず、仮のデータで動かす |

エディタのメニュー **TsuriIto > Self Test Axis Fix**（または `-executeMethod AxisFixSelfTest.Run`）で、軸の修正・回り続けの補正の計算を自己テストできる。

キー操作: F1 = デベロッパーツール、R = 正面リセット、クリック / Space = 発射（マウス操作時）。

---

## 8. うまくいかないとき

| 症状 | 見るところ |
|---|---|
| 画面右下が「マウス操作（ドングル未接続）」 | ドングルが挿さっているか。F1 →「再接続」 |
| 銃は見えているのに照準もボタンも動かない | 別の銃を「自分の銃」として覚えている。F1 → クリックで選び直す / 「忘れる」 |
| 照準は動くが引き金で撃てない | 引き金・ボタンの配線（D2・D3 と GND）。銃を USB でつなぎ、シリアルモニタ（115200）で `trig=` `calib=` が 1 になるか見る |
| `imu=NG`（照準が動かない） | GY-521 の配線（3V3・GND・D4・D5）。シリアルモニタに `MPU WHO_AM_I=0x68` が出れば正常 |
| 上に向けると左右が動く・ひねると照準が動く・向きが逆 | F1 →「軸の修正モード」（4 章） |
| 止めているのに照準が回り続ける | F1 →「回り続けを測る」→「初期値を確定」（4 章） |
| 照準がだんだんずれる | 銃を正面に向けて長押し 1 秒（初期値を確定）。回り続けるなら「回り続けを測る」 |
| 対戦相手が見つからない | 同じ Wi-Fi か、ファイアウォールで許可したか（6 章） |
