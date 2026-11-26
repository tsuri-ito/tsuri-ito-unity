using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using UnityEngine;

namespace TsuriIto.Net
{
    public enum Msg : byte { Discover = 1, RoomInfo, Join, Welcome, Reject, Input, Snapshot, Leave }

    /// <summary>
    /// LAN 用の UDP 送受信（ノンブロッキング、メインスレッドで Poll する）。
    /// 全メッセージ: 'T' 'I' version type | 本文
    /// </summary>
    public class LanTransport : IDisposable
    {
        public const int HostPort = 47777;
        const byte Version = 1;

        readonly Socket sock;
        readonly byte[] rxBuf = new byte[64 * 1024];
        public int LocalPort { get; }

        public LanTransport(int port)
        {
            sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { Blocking = false, EnableBroadcast = true };
            sock.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            sock.Bind(new IPEndPoint(IPAddress.Any, port));
            LocalPort = ((IPEndPoint)sock.LocalEndPoint).Port;
        }

        public static (MemoryStream ms, BinaryWriter w) Begin(Msg type)
        {
            var ms = new MemoryStream(256);
            var w = new BinaryWriter(ms);
            w.Write((byte)'T'); w.Write((byte)'I'); w.Write(Version); w.Write((byte)type);
            return (ms, w);
        }

        public void Send(MemoryStream ms, EndPoint to)
        {
            try { sock.SendTo(ms.GetBuffer(), 0, (int)ms.Length, SocketFlags.None, to); }
            catch (Exception e) { Debug.LogWarning($"UDP send to {to} failed: {e.Message}"); }
        }

        /// <summary>同じ LAN 全体へ送る（255.255.255.255 と、各ネットワークのブロードキャストアドレス）</summary>
        public void Broadcast(MemoryStream ms, int port)
        {
            foreach (var addr in BroadcastAddresses()) Send(ms, new IPEndPoint(addr, port));
        }

        static List<IPAddress> BroadcastAddresses()
        {
            var list = new List<IPAddress> { IPAddress.Broadcast };
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.IPv4Mask == null) continue;
                        var ip = ua.Address.GetAddressBytes();
                        var mask = ua.IPv4Mask.GetAddressBytes();
                        var b = new byte[4];
                        for (int i = 0; i < 4; i++) b[i] = (byte)(ip[i] | ~mask[i]);
                        var a = new IPAddress(b);
                        if (!list.Contains(a)) list.Add(a);
                    }
                }
            }
            catch (Exception e) { Debug.LogWarning("Interface scan failed: " + e.Message); }
            list.Add(IPAddress.Loopback);   // 同じ Mac で 2 つ起動してテストするとき用
            return list;
        }

        /// <summary>届いているメッセージを 1 つ取り出す。無ければ false</summary>
        public bool TryReceive(out Msg type, out BinaryReader reader, out EndPoint from)
        {
            type = 0; reader = null; from = new IPEndPoint(IPAddress.Any, 0);
            while (true)
            {
                int n;
                try
                {
                    if (sock.Available <= 0) return false;
                    n = sock.ReceiveFrom(rxBuf, ref from);
                }
                catch (SocketException) { return false; }   // 相手のポートが閉じている（ICMP）などは無視
                if (n < 4 || rxBuf[0] != 'T' || rxBuf[1] != 'I' || rxBuf[2] != Version) continue;
                type = (Msg)rxBuf[3];
                var copy = new byte[n - 4];
                Buffer.BlockCopy(rxBuf, 4, copy, 0, copy.Length);
                reader = new BinaryReader(new MemoryStream(copy));
                return true;
            }
        }

        public static string LocalIp()
        {
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork) return ua.Address.ToString();
                }
            }
            catch { }
            return "?";
        }

        public void Dispose() { try { sock.Close(); } catch { } }
    }
}
