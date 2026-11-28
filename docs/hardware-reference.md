# マグロ銃コントローラー 参照資料（HardWare-Study からの抽出）

出典: `~/Project/Unity/HardWare-Study`（2026-11-26 時点で実機動作確認済みの状態）
本プロジェクト（tsuri-ito-unity）で銃を使うのに必要な情報だけを抜き出したもの。
ハードの詳細・はんだ付け・ファームの書き込みは HardWare-Study 側の資料を見ること。

| 元資料 | 内容 |
|---|---|
| `docs/spec_A_LED2_IMU.md` | 採用中の仕様（LED 2個 + IMU） |
| `docs/procedure.md` 5.4 | 試作銃の確定設定 |
| `Arduino/libraries/GunPacket/GunPacket.h` | パケット定義（銃・ドングル共通） |
| `Assets/Scripts/Gun/GunReceiver.cs` | Unity 側の受信クラス（本プロジェクトへコピー済み） |
| `Assets/Scripts/GunShooterGame.cs` | 照準計算・正面リセットの実装例 |
| `Models/tuna_gun/` | マグロ銃の 3D モデル・基板・組み立てガイド |

---

## 1. 構成

```
[マグロ銃]  XIAO ESP32C3 + GY-521(MPU-6050, DMP) + トリガー + キャリブボタン + LED(赤・緑)
    │ ESP-NOW（2.4GHz, ch1, ~134 パケット/秒）
    ▼
[ドングル]  ESP32-C3 SuperMini（Mac の USB に挿す）
    │ USB CDC シリアル（/dev/cu.usbmodem*、921600bps 指定）
    ▼
[Mac]  Unity（GunReceiver）
```

- **1台の Mac に 銃1丁 + ドングル1個**。対戦時は Mac ごとにそれぞれのセットを使う（本ゲームの前提）。
- ドングルは複数の銃を受けられる（gunId 0〜3）。本ゲームでは「最初に見つかった銃」を使う。
- 銃の電源は USB（モバイルバッテリー等）。電池駆動は未解決（落ちることがある）。

## 2. 銃 → PC のデータ

フレーム: `0xAA 0x55 | len | payload | XOR(payload)`

payload（リトルエンディアン, 19 バイト + ドングルが付ける送信元 MAC 6 バイト = 25 バイト）

| フィールド | 型 | 内容 |
|---|---|---|
| type | uint8 | 0x01 = IMU 付き状態 |
| seq | uint16 | 連番（欠落検知） |
| gunId | uint8 | 0〜 |
| buttons | uint8 | bit0 トリガー / bit1 キャリブ / bit2-3 現在の LED 状態 / bit7 IMU 動作中 |
| quat[4] | int16 | w,x,y,z ×16384（DMP の姿勢） |
| accel[3] | int16 | 加速度の生値（振り・反動検知に使える） |

## 3. PC → 銃（LED 制御）

フレーム: `0xAA 0x56 | 7 | type(0x10) gunId mode onMs(u16) offMs(u16) | XOR`

| mode | 動作 |
|---|---|
| 0 Off | 消灯 |
| 1 On | 点灯（起動時の状態） |
| 2 Blink | onMs 点灯 / offMs 消灯 を繰り返す |
| 3 Pulse | 1回だけ光って元に戻る |

Unity からは `GunReceiver.LedOn() / LedOff() / LedBlink(on,off) / LedBlinkTimes(n) / LedPulse()`。
→ 本ゲームでは「発射でパルス」「捕獲で3回点滅」の演出に使う。

## 4. Unity 側 API（GunReceiver）

| API | 用途 |
|---|---|
| `HasGun(id)` / `IsConnected(id)` | 銃からデータが来ているか |
| `GetGun(id).RawQuat` | 生のクォータニオン |
| `ToUnity(q)` | センサー軸 → Unity 軸変換。**試作基板は (-Y, -X, -Z)** |
| `TriggerDown(id)` | このフレームでトリガーを押したか |
| `ButtonEvent` | 押した/離したを取りこぼさず受け取るイベント |
| `GunConnected` / `GunDisconnected` | 接続・切断 |
| `IsFake` | ドングルが無いときは仮データモード（Space=トリガー, C=キャリブ） |

必須設定:
- **Player > Api Compatibility Level = .NET Framework**（System.IO.Ports を使うため）
- macOS では Mono の SerialPort がバイナリを取りこぼすため、`/dev/cu.*` を直接開いて `stty raw` している（GunReceiver 内で処理済み）
- ポート名は空欄で自動検出（0xAA 0x55 が流れてくるポートを選ぶ）

## 5. 照準の計算（確定済みの方法）

- 銃口方向 = `ToUnity(rawQuat) * barrelAxis`、**barrelAxis = (1,0,0)**
- 照準は **銃口ベクトルだけ** から求める（オイラー角分解すると roll が pitch に混ざる）
  - pitch = asin(d.y)（重力基準なのでそのまま使える）
  - yaw = atan2(d.x, d.z) − 正面リセット時の yaw
- **Invert Yaw = ON**、Invert Pitch / Roll = OFF、感度 1.5、スムージング 15、デッドゾーン 0.3°
- yaw は DMP の基準が電源投入ごとに変わり、少しずつ流れる → **正面リセットが必須**
  - 起動 約3秒後に自動リセット
  - キャリブボタンは押すと発射（引き金と同じ）。キャリブボタンかトリガーの1秒長押しで初期値を確定（今の向き = 0,0,0、保存）。R キーは左右だけの正面リセット

## 6. 既知の問題・注意

| 問題 | 対処 |
|---|---|
| トリガーが反応しないことがある（D2 の接触） | `ButtonEvent` で取りこぼしを防ぐ。キーボード/マウスでも撃てるようにしておく |
| yaw ドリフト | 正面リセットを UI で案内する |
| 銃の USB シリアルを誰も読まないと詰まる | ファーム側で対策済み（`Serial.setTxTimeoutMs(0)`） |
| XIAO と SuperMini は同じポート名になりうる | 書き込み前に MAC で確認（HardWare-Study の CLAUDE.md） |

### 複数の銃（2 台の Mac で対戦するとき）

- 銃もドングルも ESP-NOW のブロードキャストなので、近くにある**他人の銃のデータも自分のドングルに届く**。
- 銃のファーム（`Arduino/Gun/Gun.ino`）は、自分の MAC から GUN_ID を決める。どの XIAO にも同じスケッチを書き込めばよい。
  XIAO-C = 0、XIAO-A = 1、XIAO-B = 2、それ以外 = 3。LED の命令はこの ID 宛てに送るので、他人の銃は光らない。
- Unity 側（`AimInput`）は「自分の銃」の MAC を PlayerPrefs `gun.boundMac` に覚え、その銃だけを使う。
  覚えていないときは、見えている銃が 1 丁だけなら自動で使う。2 丁以上見えたら F1 →「銃を選ぶ」→ 自分の銃の引き金を引く。

既知のボード: XIAO-A `80:F1:B2:61:86:C8` / XIAO-B `1C:DB:D4:EC:E1:F4` / XIAO-C `1C:DB:D4:EC:E1:BC`（試作銃）/ ドングル `88:56:A6:7B:B0:64`
