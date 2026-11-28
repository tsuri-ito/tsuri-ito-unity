using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace TsuriIto
{
    public enum GamePhase : byte { Lobby, Countdown, Playing, Result }
    public enum GameEventType : byte { Hit, Catch, MaguroAppear, RoundStart, RoundEnd, SardineStorm, SardineLeave, StageChange, Miss, Junk }

    /// <summary>ラウンドの流れ（Balance.CalmUntil など）</summary>
    public enum RoundStage : byte { Calm, Normal, Storm, Finale }

    public class FishData
    {
        public ushort Id;
        public byte Species;
        public byte Hp;
        public Vector3 Pos;
        public sbyte Dir;     // +1 = 右へ、-1 = 左へ
        // ホストだけが使う
        public float Speed, BaseY, Phase;
        /// <summary>上へ進む速さ（m/s。イワシの大群が右下から左上へ流れるとき）</summary>
        public float Rise;
    }

    public class NetData
    {
        public ushort Id;
        public byte Owner;
        public Vector3 Pos;
        public float Age;
        // ホストだけが使う
        public Vector3 Vel;
        public float Travelled;
    }

    public class PlayerData
    {
        public byte Id;
        public string Name = "";
        public int Score;
        public ushort Catches;
        public byte Combo;
        public Vector3 Aim = Vector3.forward;
        // ホストだけが使う
        /// <summary>このラウンドで外した回数（外すたびに引かれる点が増える）</summary>
        public int Misses;
        public float LastCatchTime = -99f, LastFireTime = -99f, LastFireTime2 = -99f, LastSeen;   // LastFireTime2 = 二丁拳銃の左手
    }

    public class GameEvent
    {
        public ushort Seq;
        public GameEventType Type;
        public byte Player;
        public byte Species;
        public ushort FishId;
        public int Points;
        public Vector3 Pos;
        public float Time;   // ホストの時刻（再送の期限に使う）
    }

    /// <summary>
    /// 全員が見る「海の状態」。ホストが GameSimulation で更新し、ゲストへはスナップショットとして送る。
    /// </summary>
    public class WorldState
    {
        public GamePhase Phase = GamePhase.Lobby;
        public float TimeLeft = Balance.RoundSeconds;
        public float Countdown;
        /// <summary>ラウンドの段階（おだやか / ふつう / イワシの大群 / マグロ）。演出に使う</summary>
        public RoundStage Stage = RoundStage.Normal;
        public string RoomName = "";
        public readonly List<FishData> Fish = new List<FishData>();
        public readonly List<NetData> Nets = new List<NetData>();
        public readonly List<PlayerData> Players = new List<PlayerData>();
        public readonly List<GameEvent> Events = new List<GameEvent>();

        public PlayerData GetPlayer(int id) => Players.Find(p => p.Id == id);

        // ---------------------------------------------------------------- 送受信
        public void Write(BinaryWriter w)
        {
            w.Write((byte)Phase);
            w.Write(TimeLeft);
            w.Write(Countdown);
            w.Write((byte)Stage);
            w.Write(RoomName ?? "");
            w.Write((byte)Fish.Count);
            foreach (var f in Fish)
            {
                w.Write(f.Id); w.Write(f.Species); w.Write(f.Hp); WriteV(w, f.Pos); w.Write(f.Dir);
            }
            w.Write((byte)Nets.Count);
            foreach (var n in Nets)
            {
                w.Write(n.Id); w.Write(n.Owner); WriteV(w, n.Pos); w.Write(n.Age);
            }
            w.Write((byte)Players.Count);
            foreach (var p in Players)
            {
                w.Write(p.Id); w.Write(p.Name ?? ""); w.Write(p.Score); w.Write(p.Catches); w.Write(p.Combo); WriteV(w, p.Aim);
            }
            w.Write((byte)Events.Count);
            foreach (var e in Events)
            {
                w.Write(e.Seq); w.Write((byte)e.Type); w.Write(e.Player); w.Write(e.Species); w.Write(e.FishId); w.Write(e.Points); WriteV(w, e.Pos);
            }
        }

        public void Read(BinaryReader r)
        {
            Phase = (GamePhase)r.ReadByte();
            TimeLeft = r.ReadSingle();
            Countdown = r.ReadSingle();
            Stage = (RoundStage)r.ReadByte();
            RoomName = r.ReadString();
            Fish.Clear();
            int n = r.ReadByte();
            for (int i = 0; i < n; i++)
                Fish.Add(new FishData { Id = r.ReadUInt16(), Species = r.ReadByte(), Hp = r.ReadByte(), Pos = ReadV(r), Dir = r.ReadSByte() });
            Nets.Clear();
            n = r.ReadByte();
            for (int i = 0; i < n; i++)
                Nets.Add(new NetData { Id = r.ReadUInt16(), Owner = r.ReadByte(), Pos = ReadV(r), Age = r.ReadSingle() });
            Players.Clear();
            n = r.ReadByte();
            for (int i = 0; i < n; i++)
                Players.Add(new PlayerData { Id = r.ReadByte(), Name = r.ReadString(), Score = r.ReadInt32(), Catches = r.ReadUInt16(), Combo = r.ReadByte(), Aim = ReadV(r) });
            Events.Clear();
            n = r.ReadByte();
            for (int i = 0; i < n; i++)
                Events.Add(new GameEvent { Seq = r.ReadUInt16(), Type = (GameEventType)r.ReadByte(), Player = r.ReadByte(), Species = r.ReadByte(), FishId = r.ReadUInt16(), Points = r.ReadInt32(), Pos = ReadV(r) });
        }

        static void WriteV(BinaryWriter w, Vector3 v) { w.Write(v.x); w.Write(v.y); w.Write(v.z); }
        static Vector3 ReadV(BinaryReader r) => new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
    }
}
