using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using MscMp.Shared;

namespace MscMp.Client.Net
{
    /// <summary>Событие от сервера: тип + payload (без первого байта-типа).</summary>
    public delegate void ServerMessageHandler(MsgType type, PacketReader reader);

    /// <summary>
    /// Клиентское сетевое ядро: TCP — надёжные события и сейв, UDP — частые состояния.
    /// </summary>
    public sealed class MpConnection
    {
        private TcpClient _tcp;
        private NetworkStream _stream;
        private UdpClient _udp;
        private Thread _tcpThread;
        private Thread _udpThread;
        private volatile bool _running;

        private uint _token;
        private int _playerId = -1;

        public bool IsConnected { get; private set; }
        public int PlayerId { get { return _playerId; } }
        public int Slot { get; private set; }
        public float ServerClock { get; private set; }
        public int ClockAuthorityId { get; private set; }
        public int NpcAuthorityId { get; private set; }
        public byte FeatureFlags { get; private set; }
        public float WelcomeWallet { get; private set; }

        public event ServerMessageHandler OnMessage;
        public event Action<string> OnDisconnected;

        public bool HasFeature(int bit) { return (FeatureFlags & (1 << bit)) != 0; }
        public bool IsClockAuthority { get { return _playerId >= 0 && _playerId == ClockAuthorityId; } }
        public bool IsNpcAuthority { get { return _playerId >= 0 && _playerId == NpcAuthorityId; } }

        public void Connect(string host, int tcpPort, int udpPort, string name, string password)
        {
            Disconnect();

            _tcp = new TcpClient { NoDelay = true };
            _tcp.Connect(host, tcpPort);
            _stream = _tcp.GetStream();
            _udp = new UdpClient(0);
            _udp.Connect(((IPEndPoint)_tcp.Client.RemoteEndPoint).Address, udpPort);
            _running = true;

            _tcpThread = new Thread(TcpLoop) { IsBackground = true, Name = "mscmp-tcp" };
            _udpThread = new Thread(UdpLoop) { IsBackground = true, Name = "mscmp-udp" };
            _tcpThread.Start();
            _udpThread.Start();

            SendTcp(MsgType.Hello, w =>
            {
                w.WriteString(Protocol.Version.ToString());
                w.WriteString(name);
                w.WriteString(password ?? string.Empty);
            });
        }

        public void Disconnect()
        {
            _running = false;
            IsConnected = false;
            try { _tcp?.Close(); } catch { }
            try { _udp?.Close(); } catch { }
            _tcp = null; _udp = null; _stream = null;
            _playerId = -1;
        }

        private void TcpLoop()
        {
            try
            {
                var lenBuf = new byte[4];
                while (_running)
                {
                    ReadExact(lenBuf, 4);
                    int len = BitConverter.ToInt32(lenBuf, 0);
                    if (len <= 0 || len > 64 * 1024 * 1024) throw new InvalidDataException("bad len " + len);
                    var buf = new byte[len];
                    ReadExact(buf, len);
                    HandleTcpPacket(buf);
                }
            }
            catch (Exception e)
            {
                if (_running && OnDisconnected != null)
                    OnDisconnected(e.Message);
            }
            finally
            {
                IsConnected = false;
                if (OnDisconnected != null) OnDisconnected("отключено");
            }
        }

        private void HandleTcpPacket(byte[] body)
        {
            if (body.Length < 1) return;
            var type = (MsgType)body[0];
            using (var r = new PacketReader(body, 1, body.Length - 1))
            {
                switch (type)
                {
                    case MsgType.Welcome:
                        _playerId = r.ReadInt32();
                        Slot = r.ReadInt32();
                        _token = r.ReadUInt32();
                        ServerClock = r.ReadSingle();
                        ClockAuthorityId = r.ReadInt32();
                        NpcAuthorityId = r.ReadInt32();
                        WelcomeWallet = r.ReadSingle();
                        FeatureFlags = r.ReadByte();
                        IsConnected = true;
                        // Сразу привязываем UDP
                        SendUdp(MsgType.UdpBind, w => w.WriteUInt32(_token));
                        if (OnMessage != null) OnMessage(type, r);
                        return;
                    case MsgType.Kick:
                        string reason = r.ReadString();
                        _running = false;
                        if (OnDisconnected != null) OnDisconnected("кикнут: " + reason);
                        return;
                    case MsgType.Clock:
                        ServerClock = r.ReadSingle();
                        break;
                }
                if (OnMessage != null) OnMessage(type, r);
            }
        }

        private void UdpLoop()
        {
            var ep = new IPEndPoint(IPAddress.Any, 0);
            while (_running)
            {
                try
                {
                    byte[] data = _udp.Receive(ref ep);
                    if (data.Length < 6) continue;
                    var type = (MsgType)data[4];
                    using (var r = new PacketReader(data, 5, data.Length - 5))
                    {
                        if (OnMessage != null) OnMessage(type, r);
                    }
                }
                catch { break; }
            }
        }

        private void ReadExact(byte[] buf, int count)
        {
            int got = 0;
            while (got < count)
            {
                int n = _stream.Read(buf, got, count - got);
                if (n <= 0) throw new IOException("closed");
                got += n;
            }
        }

        public void SendTcp(MsgType type, Action<PacketWriter> fill)
        {
            if (_stream == null) return;
            try
            {
                using (var w = new PacketWriter())
                {
                    fill(w);
                    var body = w.ToArray((byte)type);
                    var frame = new byte[body.Length + 4];
                    BitConverter.GetBytes(body.Length).CopyTo(frame, 0);
                    body.CopyTo(frame, 4);
                    lock (_stream) { _stream.Write(frame, 0, frame.Length); _stream.Flush(); }
                }
            }
            catch { }
        }

        public void SendUdp(MsgType type, Action<PacketWriter> fill)
        {
            if (_udp == null || _token == 0) return;
            try
            {
                using (var w = new PacketWriter())
                {
                    fill(w);
                    var payload = w.ToArray((byte)type);
                    var frame = new byte[payload.Length + 4];
                    BitConverter.GetBytes(_token).CopyTo(frame, 0);
                    payload.CopyTo(frame, 4);
                    _udp.Send(frame, frame.Length);
                }
            }
            catch { }
        }
    }
}
