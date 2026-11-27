using System;
using System.IO;
using System.IO.Ports;
using System.Threading;
using UnityEngine;
using UnityEngine.InputSystem;

namespace GunController
{
    /// <summary>銃1丁ぶんの最新状態（docs/spec_A_LED2_IMU.md 6.1）</summary>
    public struct GunState
    {
        public ushort Seq;
        public byte Buttons;          // bit0 = trigger, bit1 = calib
        public Quaternion RawQuat;    // 銃から届いた値そのまま（w,x,y,z を /16384）。座標系の変換は 8A-2 で決める
        public Vector3Int RawAccel;
        public double LastReceiveTime; // Time.realtimeSinceStartupAsDouble 相当（受信スレッドの時刻）
        /// <summary>送ってきた XIAO の MAC（ドングルが付ける。古いドングルのファームでは空）</summary>
        public string Mac;
        /// <summary>MAC から引いた XIAO の呼び名（XIAO-A など）。表にない MAC はそのまま</summary>
        public string BoardName => GunReceiver.BoardNameOf(Mac);

        public bool Trigger => (Buttons & 1) != 0;
        public bool Calib => (Buttons & 2) != 0;
        /// <summary>銃の LED が今どうなっているか（銃から報告された値。命令が届いたかの確認に使う）</summary>
        public GunLedMode LedMode => (GunLedMode)((Buttons >> 2) & 3);
        /// <summary>銃側で IMU（GY-521）が動いているか</summary>
        public bool ImuOk => (Buttons & 0x80) != 0;
    }

    /// <summary>銃の LED（赤・緑は一緒に動く）。docs/spec_A_LED2_IMU.md 6.3</summary>
    public enum GunLedMode : byte { Off = 0, On = 1, Blink = 2, Pulse = 3 }

    public enum GunButton { Trigger, Calib }

    /// <summary>センサーの軸（符号付き）。Unity の各軸にどれを使うかの設定に使う</summary>
    public enum SensorAxis { PlusX, MinusX, PlusY, MinusY, PlusZ, MinusZ }

    /// <summary>ボタンが押された・離されたイベント（受信スレッドで 1 パケットごとに比べるので、短い押しも取りこぼさない）</summary>
    public struct GunButtonEvent
    {
        public int GunId;
        public GunButton Button;
        public bool Pressed;      // true = 押した、false = 離した
        public ushort Seq;        // そのときのパケットの連番
        public DateTime Time;     // 受信した時刻（ローカル時刻）
    }

    /// <summary>
    /// ドングル（SuperMini）から USB シリアルでフレームを受け取り、銃ごとの最新状態を公開する。
    /// フレーム: 0xAA 0x55 | len | payload(len) | XOR(payload)
    /// 受信は別スレッド。メインスレッドへは最新値だけを渡す。
    /// ドングルがない、または useFakeData = true のときは、キーボードで仮のデータを作る（Space = トリガー、C = キャリブレーション）。
    /// 必要設定: Player > Api Compatibility Level = .NET Framework
    /// </summary>
    public class GunReceiver : MonoBehaviour
    {
        public const int MaxGuns = 4;
        const byte PktStateImu = 0x01;
        const byte PktLedCtrl = 0x10;
        /// <summary>全部の銃へ送るときの gunId</summary>
        public const int AllGuns = 0xFF;
        const int StatePayloadSize = 19;
        const int StateWithMacSize = 25;   // ドングルが送信元の MAC（6 バイト）を後ろに付けたもの

        /// <summary>知っている XIAO の MAC と呼び名（docs/bench_test.md 0.1）</summary>
        public static readonly System.Collections.Generic.Dictionary<string, string> KnownBoards =
            new System.Collections.Generic.Dictionary<string, string>
            {
                { "80:F1:B2:61:86:C8", "XIAO-A" },
                { "1C:DB:D4:EC:E1:F4", "XIAO-B" },
                { "1C:DB:D4:EC:E1:BC", "XIAO-C" },
            };

        public static string BoardNameOf(string mac)
        {
            if (string.IsNullOrEmpty(mac)) return "?";
            return KnownBoards.TryGetValue(mac, out var n) ? n : mac;
        }

        /// <summary>ボタンのイベント（メインスレッドの Update で、届いた順に全部呼ばれる）</summary>
        public event Action<GunButtonEvent> ButtonEvent;

        /// <summary>銃からデータが届き始めたとき（起動・電源 ON・再接続）。引数は gunId</summary>
        public event Action<int> GunConnected;
        /// <summary>銃からデータが disconnectSeconds 届かなくなったとき。引数は gunId</summary>
        public event Action<int> GunDisconnected;

        [Header("Axis（センサー → Unity）")]
        [Tooltip("Unity の X 軸（上下に向ける＝ピッチ）に使うセンサーの軸")]
        public SensorAxis unityX = SensorAxis.MinusY;
        [Tooltip("Unity の Y 軸（左右に向ける＝ヨー）に使うセンサーの軸")]
        public SensorAxis unityY = SensorAxis.MinusX;
        [Tooltip("Unity の Z 軸（銃身まわりにひねる＝ロール）に使うセンサーの軸")]
        public SensorAxis unityZ = SensorAxis.MinusZ;

        /// <summary>
        /// 銃から届いたクォータニオンを Unity の回転に直す。軸の組み合わせは上の 3 つで決める。
        /// 試作基板では (-Y, -X, -Z)（2026-11-26 実機で確認、docs/procedure.md 5.4）。
        /// 回る向きが逆の軸があれば、その軸の符号（Plus / Minus）だけを入れ替える。
        /// </summary>
        public Quaternion ToUnity(Quaternion raw) =>
            new Quaternion(Pick(raw, unityX), Pick(raw, unityY), Pick(raw, unityZ), raw.w);

        static float Pick(Quaternion q, SensorAxis a) => a switch
        {
            SensorAxis.PlusX => q.x, SensorAxis.MinusX => -q.x,
            SensorAxis.PlusY => q.y, SensorAxis.MinusY => -q.y,
            SensorAxis.PlusZ => q.z, _ => -q.z,
        };

        [Header("Connection")]
        [Tooltip("この秒数データが来なければ「切れた」とみなす")]
        public float disconnectSeconds = 1.0f;
        [Tooltip("銃とつながったら LED を 3 回点滅させる")]
        public bool blinkOnConnect = true;

        /// <summary>銃とつながっているか（データが disconnectSeconds 以内に届いている）</summary>
        public bool IsConnected(int gunId) => connected[gunId];

        [Header("Serial")]
        [Tooltip("空欄なら /dev/cu.usbmodem* を自動で探す")]
        public string portName = "";
        public int baudRate = 921600;
        [Tooltip("ON 推奨。OFF だと ESP32-C3 の USB がホスト未接続と判断してデータを捨てることがある")]
        public bool dtrEnable = true;

        [Header("Fake data")]
        [Tooltip("ON にするとシリアルを開かず、キーボードで仮データを作る")]
        public bool useFakeData = false;

        // ---- 公開する値（メインスレッドで更新） ----
        public string Status { get; private set; } = "Not started";
        public bool IsFake { get; private set; }
        public int PacketsPerSecond { get; private set; }
        public long TotalPackets { get; private set; }
        public long LostPackets { get; private set; }
        public long ChecksumErrors { get; private set; }

        /// <summary>gunId ごとの最新状態。HasGun が false の銃は未受信</summary>
        public GunState GetGun(int gunId) => guns[gunId];
        public bool HasGun(int gunId) => hasGun[gunId];
        /// <summary>このフレームでトリガーを押した瞬間なら true</summary>
        public bool TriggerDown(int gunId) => triggerDown[gunId];

        // ---- スレッド間で共有 ----
        readonly object lockObj = new object();
        readonly GunState[] rxGuns = new GunState[MaxGuns];
        readonly bool[] rxHasGun = new bool[MaxGuns];
        readonly int[] rxTriggerPress = new int[MaxGuns];
        readonly System.Collections.Generic.Queue<GunButtonEvent> rxEvents = new System.Collections.Generic.Queue<GunButtonEvent>();
        readonly System.Collections.Generic.List<GunButtonEvent> eventBuf = new System.Collections.Generic.List<GunButtonEvent>();
        long rxTotal, rxLost, rxChecksum;
        long rxBytes;          // 受け取ったバイト数（フレームでなくても数える）
        float wrongPortTimer;

        // ---- メインスレッド側 ----
        readonly GunState[] guns = new GunState[MaxGuns];
        readonly bool[] hasGun = new bool[MaxGuns];
        readonly bool[] triggerDown = new bool[MaxGuns];
        readonly bool[] connected = new bool[MaxGuns];
        readonly long[] rxLastRx = new long[MaxGuns];      // 受信スレッド：最後に受けた時刻（Stopwatch の ms）
        readonly long[] lastRx = new long[MaxGuns];
        static readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        readonly int[] consumedPress = new int[MaxGuns];
        long lastTotalForRate;
        float rateTimer;

        SerialPort port;
        FileStream macStream;
        FileStream macWriteStream;
        readonly object writeLock = new object();
        Thread thread;
        volatile bool running;
        ushort fakeSeq;

        void Start() => Connect();

        /// <summary>今開いているポート（未接続なら null）</summary>
        public string OpenPortName { get; private set; }

        /// <summary>ポートを閉じて開き直す（ドングルを挿し直したときなど）。銃との「つながった」も最初からやり直す</summary>
        public void Reconnect()
        {
            Disconnect();
            Connect();
        }

        /// <summary>
        /// ドングルのポートを開いて受信を始める。portName が空なら /dev/cu.usbmodem* を全部試し、
        /// ドングルのフレーム（0xAA 0x55）が流れてくるポートを選ぶ（銃を USB でつないでいても間違えない）。
        /// </summary>
        public void Connect()
        {
            if (Volatile.Read(ref closingCount) > 0)
            {
                connectPending = true;
                Status = "Closing the previous port... (will reconnect automatically)";
                return;
            }
            connectPending = false;
            if (running || IsFake) return;
            if (useFakeData) { StartFake("Fake data (useFakeData = ON)"); return; }

            // 自動テスト（-nogun）：ほかのアプリが使っているドングルを開かない
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-nogun") >= 0) { StartFake("-nogun -> fake data"); return; }
            string name = string.IsNullOrEmpty(portName) ? FindPort() : NormalizePortName(portName);
            if (name == null) { StartFake("Dongle not found -> fake data"); return; }
            try
            {
                if (IsMac)
                {
                    // macOS: Mono の SerialPort はバイナリ（0x11/0x13/0x0D など）を取りこぼすため、
                    // デバイスファイルを直接開き、stty で raw モードにして読む
                    macStream = OpenMacRaw(name);
                    macWriteStream = new FileStream(name, FileMode.Open, FileAccess.Write, FileShare.ReadWrite, 1);
                }
                else
                {
                    port = new SerialPort(name, baudRate) { ReadTimeout = 200, DtrEnable = dtrEnable, RtsEnable = false };
                    port.Open();
                }
                running = true;
                thread = new Thread(ReadLoop) { IsBackground = true, Name = "GunReceiver" };
                thread.Start();
                OpenPortName = name;
                Status = "Connected: " + name;
            }
            catch (Exception e)
            {
                CloseStreams();
                Status = "Open failed (" + e.Message + ")  -> press Reconnect";
                Debug.LogWarning(Status);
            }
        }

        /// <summary>ポートを閉じる。仮データのときは仮データをやめる</summary>
        public void Disconnect()
        {
            StopThreadAndClose();
            thread = null;
            connectPending = false;
            IsFake = false;
            OpenPortName = null;
            Interlocked.Exchange(ref rxBytes, 0);
            wrongPortTimer = 0f;
            lock (lockObj)
            {
                for (int i = 0; i < MaxGuns; i++) { rxHasGun[i] = false; rxLastRx[i] = 0; }
                rxEvents.Clear();
            }
            for (int i = 0; i < MaxGuns; i++) { hasGun[i] = false; connected[i] = false; }
            Status = "Disconnected";
        }

        /// <summary>
        /// 受信スレッドを止めてからポートを閉じる。
        /// macOS では read() 中のポートを別スレッドで close() すると、close() が read() の終わりを待ち、
        /// read() は閉じかけのポートからデータが来ないので終わらない（エディタごと固まる）。
        /// stty の "min 0 time 1" で read() は 0.1 秒ごとに戻るので、running を下げればスレッドはすぐ抜ける。
        /// </summary>
        /// <summary>裏で閉じている途中のポートの数。0 になるまで開き直さない（閉じかけのポートを開くと open() も止まる）</summary>
        static int closingCount;
        int generation;
        bool connectPending;

        void StopThreadAndClose()
        {
            running = false;
            Interlocked.Increment(ref generation);   // 止まりきらなかった古いスレッドが、次に開いたポートを読まないように
            bool stopped = true;
            try { if (thread != null) stopped = thread.Join(2000); } catch { }
            if (stopped) CloseStreams();
            else
            {
                // それでもスレッドが抜けない（古いファームなど）ときは、メインスレッドを止めないよう別スレッドで閉じる
                Debug.LogWarning("GunReceiver: read thread did not stop; closing the port in the background");
                var ms = macStream; var mw = macWriteStream; var sp = port;
                macStream = null; macWriteStream = null; port = null;
                Interlocked.Increment(ref closingCount);
                new Thread(() =>
                {
                    try { mw?.Dispose(); } catch { }
                    try { ms?.Dispose(); } catch { }
                    try { sp?.Close(); } catch { }
                    Interlocked.Decrement(ref closingCount);
                }) { IsBackground = true }.Start();
            }
        }

        void CloseStreams()
        {
            try { macStream?.Dispose(); } catch { }
            try { macWriteStream?.Dispose(); } catch { }
            try { if (port != null && port.IsOpen) port.Close(); } catch { }
            macStream = null; macWriteStream = null; port = null;
        }

        /// <summary>
        /// 入力されたポート名を正しい形にする。空ならそのまま（自動で探す）。
        /// 例: "1101" / ".1101" / "usbmodem1101" / "cu.usbmodem1101" → "/dev/cu.usbmodem1101"、"COM3" はそのまま
        /// </summary>
        public static string NormalizePortName(string s)
        {
            s = (s ?? "").Trim();
            if (s == "" || s.StartsWith("/") || s.StartsWith("COM", StringComparison.OrdinalIgnoreCase)) return s;
            s = s.TrimStart('.');
            if (s.StartsWith("cu.") || s.StartsWith("tty.")) return "/dev/" + s;
            if (s.StartsWith("usbmodem")) return "/dev/cu." + s;
            return "/dev/cu.usbmodem" + s;
        }

        static bool IsMac => Application.platform == RuntimePlatform.OSXEditor || Application.platform == RuntimePlatform.OSXPlayer;

        static FileStream OpenMacRaw(string name)
        {
            var fs = new FileStream(name, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1);
            var psi = new System.Diagnostics.ProcessStartInfo("/bin/stty",
                $"-f {name} raw -echo -ixon -ixoff -icrnl clocal min 0 time 1")   // min 0 time 1: データが無くても 0.1 秒で read() が戻る
            { UseShellExecute = false, CreateNoWindow = true };
            using (var p = System.Diagnostics.Process.Start(psi)) p.WaitForExit(2000);
            return fs;
        }

        /// <summary>このポートからドングルのフレーム（0xAA 0x55）が来るか、0.7 秒だけ読んで調べる</summary>
        static bool LooksLikeDongle(string name)
        {
            FileStream fs = null;
            try
            {
                fs = OpenMacRaw(name);
                var buf = new byte[512];
                var task = System.Threading.Tasks.Task.Run(() =>
                {
                    int total = 0;
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    while (sw.ElapsedMilliseconds < 700)
                    {
                        int n = fs.Read(buf, 0, buf.Length);
                        for (int i = 0; i + 1 < n; i++) if (buf[i] == 0xAA && buf[i + 1] == 0x55) return true;
                        total += n;
                    }
                    return false;
                });
                // 読み込みが終わる前に閉じると固まる（StopThreadAndClose の説明）ので、終わるまで待つ
                return task.Wait(1500) && task.Result;
            }
            catch { return false; }
            finally { try { fs?.Dispose(); } catch { } }
        }

        void StartFake(string why)
        {
            IsFake = true;
            Status = why + "  [Space = trigger, C = calib]";
        }

        static string FindPort()
        {
            try
            {
                var files = Directory.GetFiles("/dev", "cu.usbmodem*");
                Array.Sort(files);
                if (files.Length == 1) return files[0];
                foreach (var f in files) if (LooksLikeDongle(f)) return f;
                if (files.Length > 0) return files[0];
            }
            catch { }
            if (IsMac) return null;                  // macOS で usbmodem が無い = ドングル未接続（/dev/tty.* の別デバイスを開かない）
            var names = SerialPort.GetPortNames();   // Windows 用
            return names.Length > 0 ? names[names.Length - 1] : null;
        }

        // ================= LED 命令（PC → ドングル → 銃） =================

        /// <summary>LED を点けっぱなしにする（起動時の状態。カメラで位置を取るときはこれ）</summary>
        public void LedOn(int gunId = AllGuns) => SendLed(gunId, GunLedMode.On, 0, 0);

        /// <summary>LED を消す（消している間はカメラで位置が取れない）</summary>
        public void LedOff(int gunId = AllGuns) => SendLed(gunId, GunLedMode.Off, 0, 0);

        /// <summary>LED を点滅させる。onMs 点いて offMs 消える、をくり返す。止めるときは LedOn か LedOff</summary>
        public void LedBlink(int onMs, int offMs, int gunId = AllGuns) => SendLed(gunId, GunLedMode.Blink, onMs, offMs);

        /// <summary>LED を times 回点滅させてから、点灯に戻す（つながったときの合図）</summary>
        public void LedBlinkTimes(int times, int gunId = AllGuns) => StartCoroutine(BlinkTimes(gunId, times));

        System.Collections.IEnumerator BlinkTimes(int gunId, int times)
        {
            const int half = 150;
            LedOff(gunId);
            yield return new WaitForSecondsRealtime(0.15f);
            LedBlink(half, half, gunId);
            yield return new WaitForSecondsRealtime(times * half * 2 / 1000f - 0.02f);
            LedOn(gunId);
        }

        /// <summary>1 秒に timesPerSecond 回点滅させる（点いている時間と消えている時間は半分ずつ）</summary>
        public void LedBlinkPerSecond(float timesPerSecond, int gunId = AllGuns)
        {
            int half = Mathf.Max(1, Mathf.RoundToInt(500f / Mathf.Max(0.01f, timesPerSecond)));
            LedBlink(half, half, gunId);
        }

        /// <summary>1 回だけ光らせる（offMs 消えて、onMs 点いて、元の状態に戻る。点灯中でも光ったのがわかる）</summary>
        public void LedPulse(int onMs = 100, int offMs = 50, int gunId = AllGuns) => SendLed(gunId, GunLedMode.Pulse, onMs, offMs);

        /// <summary>LED 命令を送る。フレーム: 0xAA 0x56 | 7 | type gunId mode onMs(2) offMs(2) | XOR</summary>
        public void SendLed(int gunId, GunLedMode mode, int onMs, int offMs)
        {
            ushort on = (ushort)Mathf.Clamp(onMs, 1, 65535), off = (ushort)Mathf.Clamp(offMs, 0, 65535);
            var p = new byte[] { PktLedCtrl, (byte)gunId, (byte)mode, (byte)on, (byte)(on >> 8), (byte)off, (byte)(off >> 8) };
            byte x = 0;
            foreach (var b in p) x ^= b;
            var frame = new byte[p.Length + 4];
            frame[0] = 0xAA; frame[1] = 0x56; frame[2] = (byte)p.Length;
            Array.Copy(p, 0, frame, 3, p.Length);
            frame[frame.Length - 1] = x;

            if (IsFake) { FakeLed(gunId, mode); return; }
            try
            {
                lock (writeLock)
                {
                    if (macWriteStream != null) { macWriteStream.Write(frame, 0, frame.Length); macWriteStream.Flush(); }
                    else if (port != null && port.IsOpen) port.Write(frame, 0, frame.Length);
                }
            }
            catch (Exception e) { Debug.LogWarning("LED command failed: " + e.Message); }
        }

        // 仮データのときは、銃から報告される LED の状態だけ真似する
        GunLedMode fakeLedMode = GunLedMode.On;
        void FakeLed(int gunId, GunLedMode mode) { if ((gunId == 0 || gunId == AllGuns) && mode != GunLedMode.Pulse) fakeLedMode = mode; }

        // ================= 受信スレッド =================
        void ReadLoop()
        {
            var buf = new byte[256];
            var payload = new byte[255];
            int state = 0, len = 0, idx = 0;
            byte xor = 0;
            var lastSeq = new int[MaxGuns];
            for (int i = 0; i < MaxGuns; i++) lastSeq[i] = -1;

            // このスレッドが読むポートを最初に固定する（再接続で入れ替わったポートは読まない）
            var ms = macStream; var sp = port;
            int myGeneration = Volatile.Read(ref generation);
            while (running && myGeneration == Volatile.Read(ref generation))
            {
                int n;
                try { n = ms != null ? ms.Read(buf, 0, buf.Length) : sp.Read(buf, 0, buf.Length); }
                catch (TimeoutException) { continue; }
                catch (Exception) { if (!running) break; Thread.Sleep(100); continue; }
                if (n > 0) Interlocked.Add(ref rxBytes, n);

                for (int i = 0; i < n; i++)
                {
                    byte b = buf[i];
                    switch (state)
                    {
                        case 0: if (b == 0xAA) state = 1; break;
                        case 1: state = b == 0x55 ? 2 : (b == 0xAA ? 1 : 0); break;
                        case 2:
                            len = b; idx = 0; xor = 0;
                            state = len == 0 ? 0 : 3;
                            break;
                        case 3:
                            payload[idx++] = b; xor ^= b;
                            if (idx == len) state = 4;
                            break;
                        case 4:
                            if (b == xor) HandlePayload(payload, len, lastSeq);
                            else lock (lockObj) rxChecksum++;
                            state = 0;
                            break;
                    }
                }
            }
        }

        void HandlePayload(byte[] p, int len, int[] lastSeq)
        {
            if ((len != StatePayloadSize && len != StateWithMacSize) || p[0] != PktStateImu) return;
            ushort seq = (ushort)(p[1] | (p[2] << 8));
            int gunId = p[3];
            if (gunId >= MaxGuns) return;

            var s = new GunState
            {
                Seq = seq,
                Buttons = p[4],
                RawQuat = new Quaternion(I16(p, 7) / 16384f, I16(p, 9) / 16384f, I16(p, 11) / 16384f, I16(p, 5) / 16384f),
                RawAccel = new Vector3Int(I16(p, 13), I16(p, 15), I16(p, 17)),
                LastReceiveTime = DateTime.UtcNow.TimeOfDay.TotalSeconds,
                Mac = len == StateWithMacSize
                    ? $"{p[19]:X2}:{p[20]:X2}:{p[21]:X2}:{p[22]:X2}:{p[23]:X2}:{p[24]:X2}"
                    : null,
            };

            lock (lockObj)
            {
                if (lastSeq[gunId] >= 0)
                {
                    int gap = (ushort)(seq - lastSeq[gunId]);
                    if (gap > 1 && gap < 1000) rxLost += gap - 1;   // 1000 以上は銃の再起動とみなす
                }
                lastSeq[gunId] = seq;
                if (s.Trigger && !(rxHasGun[gunId] && rxGuns[gunId].Trigger)) rxTriggerPress[gunId]++;
                byte before = rxHasGun[gunId] ? rxGuns[gunId].Buttons : (byte)0;
                byte changed = (byte)((before ^ s.Buttons) & 3);
                var now = DateTime.Now;
                if ((changed & 1) != 0) rxEvents.Enqueue(new GunButtonEvent { GunId = gunId, Button = GunButton.Trigger, Pressed = s.Trigger, Seq = seq, Time = now });
                if ((changed & 2) != 0) rxEvents.Enqueue(new GunButtonEvent { GunId = gunId, Button = GunButton.Calib, Pressed = s.Calib, Seq = seq, Time = now });
                while (rxEvents.Count > 256) rxEvents.Dequeue();
                rxGuns[gunId] = s;
                rxHasGun[gunId] = true;
                rxTotal++;
                rxLastRx[gunId] = clock.ElapsedMilliseconds + 1;
            }
        }

        static short I16(byte[] p, int o) => (short)(p[o] | (p[o + 1] << 8));

        // ================= メインスレッド =================
        void Update()
        {
            if (connectPending && Volatile.Read(ref closingCount) == 0) Connect();
            if (IsFake) MakeFakePacket();

            lock (lockObj)
            {
                for (int i = 0; i < MaxGuns; i++)
                {
                    guns[i] = rxGuns[i];
                    hasGun[i] = rxHasGun[i];
                    triggerDown[i] = rxTriggerPress[i] != consumedPress[i];
                    consumedPress[i] = rxTriggerPress[i];
                    lastRx[i] = rxLastRx[i];
                }
                eventBuf.Clear();
                while (rxEvents.Count > 0) eventBuf.Add(rxEvents.Dequeue());
                TotalPackets = rxTotal;
                LostPackets = rxLost;
                ChecksumErrors = rxChecksum;
            }

            // データは来るのにフレームが 1 つもない＝ドングルではないポート（銃を USB でつないだポートなど）
            if (OpenPortName != null && !IsFake && TotalPackets == 0 && Interlocked.Read(ref rxBytes) > 0)
            {
                wrongPortTimer += Time.unscaledDeltaTime;
                if (wrongPortTimer > 2f && !Status.StartsWith("Wrong port"))
                {
                    Status = $"Wrong port? {OpenPortName} sends data but no dongle frames (maybe the gun's USB). Clear the port name and press Reconnect.";
                    Debug.LogWarning(Status);
                }
            }
            else wrongPortTimer = 0f;

            long nowMs = clock.ElapsedMilliseconds;
            for (int i = 0; i < MaxGuns; i++)
            {
                bool alive = lastRx[i] != 0 && nowMs - lastRx[i] < disconnectSeconds * 1000f;
                if (alive == connected[i]) continue;
                connected[i] = alive;
                if (alive)
                {
                    if (blinkOnConnect) StartCoroutine(BlinkTimes(i, 3));
                    try { GunConnected?.Invoke(i); } catch (Exception ex) { Debug.LogException(ex); }
                }
                else
                {
                    try { GunDisconnected?.Invoke(i); } catch (Exception ex) { Debug.LogException(ex); }
                }
            }

            foreach (var e in eventBuf)
            {
                try { ButtonEvent?.Invoke(e); }
                catch (Exception ex) { Debug.LogException(ex); }
            }

            rateTimer += Time.unscaledDeltaTime;
            if (rateTimer >= 1f)
            {
                PacketsPerSecond = (int)((TotalPackets - lastTotalForRate) / rateTimer);
                lastTotalForRate = TotalPackets;
                rateTimer = 0f;
            }
        }

        /// <summary>キーボードから gunId 0 の仮パケットを作り、本物と同じ経路（HandlePayload）に流す</summary>
        void MakeFakePacket()
        {
            var kb = Keyboard.current;
            byte buttons = 0;
            if (kb != null && kb.spaceKey.isPressed) buttons |= 1;
            if (kb != null && kb.cKey.isPressed) buttons |= 2;
            buttons |= (byte)((byte)fakeLedMode << 2);

            float t = Time.time;
            var q = Quaternion.Euler(Mathf.Sin(t) * 20f, Mathf.Sin(t * 0.7f) * 30f, 0f);
            var p = new byte[StatePayloadSize];
            p[0] = PktStateImu;
            p[1] = (byte)fakeSeq; p[2] = (byte)(fakeSeq >> 8);
            p[3] = 0;
            p[4] = buttons;
            Put(p, 5, q.w); Put(p, 7, q.x); Put(p, 9, q.y); Put(p, 11, q.z);
            fakeSeq++;
            HandlePayload(p, p.Length, fakeLastSeq);
        }

        readonly int[] fakeLastSeq = { -1, -1, -1, -1 };

        static void Put(byte[] p, int o, float v)
        {
            short s = (short)Mathf.Clamp(Mathf.RoundToInt(v * 16384f), short.MinValue, short.MaxValue);
            p[o] = (byte)s; p[o + 1] = (byte)(s >> 8);
        }

        void OnDestroy()
        {
            StopThreadAndClose();
        }
    }
}
