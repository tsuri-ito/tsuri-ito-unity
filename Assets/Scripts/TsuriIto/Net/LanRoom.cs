using System.Collections.Generic;
using System.IO;
using System.Net;
using UnityEngine;

namespace TsuriIto.Net
{
    /// <summary>見つかったルーム</summary>
    public class RoomInfo
    {
        public string Name, Code;
        public int Players;
        public GamePhase Phase;
        public IPEndPoint Host;
        public float LastSeen;
    }

    /// <summary>
    /// ホスト側：探索に答え、参加を受け付け、ゲストの入力を GameSimulation に渡し、スナップショットを配る。
    /// </summary>
    public class LanHost : System.IDisposable
    {
        public const int MaxPlayers = 4;
        const float SnapshotInterval = 0.05f;   // 20Hz
        const float ClientTimeout = 5f;

        class Client { public byte Id; public EndPoint Ep; public ushort FireSeq; public float LastSeen; }

        readonly LanTransport net = new LanTransport(LanTransport.HostPort);
        readonly GameSimulation sim;
        readonly List<Client> clients = new List<Client>();
        public readonly string RoomName, Code;
        float snapTimer;

        public int ClientCount => clients.Count;

        public LanHost(GameSimulation sim, string roomName)
        {
            this.sim = sim;
            RoomName = roomName;
            Code = Random.Range(1000, 10000).ToString();
            sim.State.RoomName = roomName;
        }

        public void Update(float dt)
        {
            while (net.TryReceive(out var type, out var r, out var from))
            {
                try { Handle(type, r, from); }
                catch (System.Exception e) { Debug.LogWarning("Bad packet: " + e.Message); }
            }

            // 来なくなったゲストを外す
            for (int i = clients.Count - 1; i >= 0; i--)
                if (Time.unscaledTime - clients[i].LastSeen > ClientTimeout)
                {
                    sim.RemovePlayer(clients[i].Id);
                    clients.RemoveAt(i);
                }

            snapTimer -= dt;
            if (snapTimer <= 0 && clients.Count > 0)
            {
                snapTimer = SnapshotInterval;
                var (ms, w) = LanTransport.Begin(Msg.Snapshot);
                sim.State.Write(w);
                foreach (var c in clients) net.Send(ms, c.Ep);
            }
        }

        void Handle(Msg type, BinaryReader r, EndPoint from)
        {
            switch (type)
            {
                case Msg.Discover:
                {
                    var (ms, w) = LanTransport.Begin(Msg.RoomInfo);
                    w.Write(RoomName); w.Write(Code); w.Write((byte)sim.State.Players.Count); w.Write((byte)sim.State.Phase);
                    net.Send(ms, from);
                    break;
                }
                case Msg.Join:
                {
                    string name = r.ReadString(), code = r.ReadString();
                    var existing = clients.Find(c => c.Ep.Equals(from));
                    string reject = null;
                    if (code != Code) reject = "ルームコードが違います";
                    else if (existing == null && sim.State.Players.Count >= MaxPlayers) reject = "満員です";
                    if (reject != null)
                    {
                        var (rm, rw) = LanTransport.Begin(Msg.Reject); rw.Write(reject); net.Send(rm, from);
                        return;
                    }
                    if (existing == null)
                    {
                        existing = new Client { Id = FreeId(), Ep = from };
                        clients.Add(existing);
                    }
                    existing.LastSeen = Time.unscaledTime;
                    sim.AddPlayer(existing.Id, string.IsNullOrWhiteSpace(name) ? $"Player{existing.Id + 1}" : name);
                    var (wm, ww) = LanTransport.Begin(Msg.Welcome); ww.Write(existing.Id); net.Send(wm, from);
                    break;
                }
                case Msg.Input:
                {
                    var c = clients.Find(x => x.Ep.Equals(from));
                    byte id = r.ReadByte();
                    if (c == null || c.Id != id) return;
                    var aim = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                    ushort fireSeq = r.ReadUInt16();
                    c.LastSeen = Time.unscaledTime;
                    sim.SetAim(id, aim);
                    // 発射は連番の差で数える（パケットが落ちても撃った回数は失われない）
                    int shots = (ushort)(fireSeq - c.FireSeq);
                    if (shots > 0 && shots < 10) sim.Fire(id, aim);
                    c.FireSeq = fireSeq;
                    break;
                }
                case Msg.Leave:
                {
                    var c = clients.Find(x => x.Ep.Equals(from));
                    if (c != null) { sim.RemovePlayer(c.Id); clients.Remove(c); }
                    break;
                }
            }
        }

        byte FreeId()
        {
            for (byte id = 1; id < MaxPlayers; id++)
                if (sim.State.GetPlayer(id) == null) return id;
            return MaxPlayers - 1;
        }

        public void Dispose() => net.Dispose();
    }

    /// <summary>
    /// ゲスト側：ルームを探し、参加し、入力を送り、スナップショットを受け取る。
    /// </summary>
    public class LanClient : System.IDisposable
    {
        const float InputInterval = 1f / 30f;
        const float DiscoverInterval = 1f;

        readonly LanTransport net = new LanTransport(0);
        public readonly List<RoomInfo> Rooms = new List<RoomInfo>();
        public readonly WorldState State = new WorldState();

        public RoomInfo Joined { get; private set; }
        public int PlayerId { get; private set; } = -1;
        public string Error { get; private set; }
        public bool HasSnapshot { get; private set; }
        public float LastSnapshotTime { get; private set; }
        public bool Connected => PlayerId >= 0 && Time.unscaledTime - LastSnapshotTime < 3f;

        string myName, joinCode;
        float discoverTimer, inputTimer, joinTimer;
        ushort fireSeq;
        Vector3 aim = Vector3.forward;

        /// <summary>このフレームで撃ったら呼ぶ</summary>
        public void Fire() => fireSeq++;
        public void SetAim(Vector3 a) => aim = a;

        /// <summary>ルームに入る（参加できるまで数回送り直す）</summary>
        public void Join(RoomInfo room, string name, string code)
        {
            Joined = room; myName = name; joinCode = code; Error = null; PlayerId = -1; joinTimer = 0;
        }

        public void Update(float dt)
        {
            while (net.TryReceive(out var type, out var r, out var from))
            {
                try { Handle(type, r, (IPEndPoint)from); }
                catch (System.Exception e) { Debug.LogWarning("Bad packet: " + e.Message); }
            }

            if (Joined == null)
            {
                discoverTimer -= dt;
                if (discoverTimer <= 0)
                {
                    discoverTimer = DiscoverInterval;
                    var (ms, _) = LanTransport.Begin(Msg.Discover);
                    net.Broadcast(ms, LanTransport.HostPort);
                }
                Rooms.RemoveAll(x => Time.unscaledTime - x.LastSeen > 3.5f);
                return;
            }

            if (PlayerId < 0)
            {
                joinTimer -= dt;
                if (joinTimer <= 0)
                {
                    joinTimer = 0.5f;
                    var (ms, w) = LanTransport.Begin(Msg.Join);
                    w.Write(myName ?? ""); w.Write(joinCode ?? "");
                    net.Send(ms, Joined.Host);
                }
                return;
            }

            inputTimer -= dt;
            if (inputTimer <= 0)
            {
                inputTimer = InputInterval;
                var (ms, w) = LanTransport.Begin(Msg.Input);
                w.Write((byte)PlayerId); w.Write(aim.x); w.Write(aim.y); w.Write(aim.z); w.Write(fireSeq);
                net.Send(ms, Joined.Host);
            }
        }

        void Handle(Msg type, BinaryReader r, IPEndPoint from)
        {
            switch (type)
            {
                case Msg.RoomInfo:
                {
                    var info = new RoomInfo { Name = r.ReadString(), Code = r.ReadString(), Players = r.ReadByte(), Phase = (GamePhase)r.ReadByte(), Host = from, LastSeen = Time.unscaledTime };
                    // 同じホストが複数のアドレス（ループバックなど）から見えたら 1 つにまとめる
                    var same = Rooms.Find(x => x.Code == info.Code && x.Name == info.Name);
                    if (same == null) Rooms.Add(info);
                    else { same.Players = info.Players; same.Phase = info.Phase; same.LastSeen = info.LastSeen; }
                    break;
                }
                case Msg.Welcome:
                    if (Joined != null && PlayerId < 0) { PlayerId = r.ReadByte(); Joined.Host = from; LastSnapshotTime = Time.unscaledTime; }
                    break;
                case Msg.Reject:
                    Error = r.ReadString();
                    Joined = null;
                    break;
                case Msg.Snapshot:
                    if (PlayerId < 0) return;
                    State.Read(r);
                    HasSnapshot = true;
                    LastSnapshotTime = Time.unscaledTime;
                    break;
            }
        }

        public void Leave()
        {
            if (Joined != null && PlayerId >= 0)
            {
                var (ms, _) = LanTransport.Begin(Msg.Leave);
                for (int i = 0; i < 3; i++) net.Send(ms, Joined.Host);
            }
            Joined = null; PlayerId = -1; HasSnapshot = false;
        }

        public void Dispose() { Leave(); net.Dispose(); }
    }
}
