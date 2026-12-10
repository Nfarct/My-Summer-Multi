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
        // Unity and MSCLoader callbacks must run on the game thread.
        private readonly Queue<Action> _events = new Queue<Action>();

        private void Post(Action action)
        {
            lock (_events) _events.Enqueue(action);
        }

        public void Pump()
        {
            PumpTcp();
            for (int i = 0; i < 256; i++)
            {
                Action action;
                lock (_events)
                {
                    if (_events.Count == 0) return;
                    action = _events.Dequeue();
                }
                action();
            }
        }

        private TcpClient _tcp;
        private NetworkStream _stream;
        private UdpClient _udp;
        private readonly byte[] _header = new byte[4];
        private byte[] _incoming;
        private int _offset;
        private DateTime _welcomeDeadline;
        private Thread _udpThread;
        private volatile bool _running;
        public volatile string HandshakeStatus;

        private uint _token;
        private int _playerId = -1;

        public bool IsConnected { get; private set; }
        public bool IsConnecting { get { return _running && !IsConnected; } }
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
            HandshakeStatus = "TCP подключён. Ожидаю ответ сервера…";
            _udp = new UdpClient(0);
            _udp.Connect(((IPEndPoint)_tcp.Client.RemoteEndPoint).Address, udpPort);
            _running = true;

            _incoming = _header;
            _offset = 0;
            _welcomeDeadline = DateTime.UtcNow.AddSeconds(30);
            _udpThread = new Thread(UdpLoop) { IsBackground = true, Name = "mscmp-udp" };
            _udpThread.Start();

            SendTcp(MsgType.Hello, w =>
            {
                w.WriteString(Protocol.Version.ToString());
                w.WriteString(name);
                w.WriteString(password ?? string.Empty);
            });
        }

        public void SetAuthorities(int clockId, int npcId)
        {
            ClockAuthorityId = clockId;
            NpcAuthorityId = npcId;
        }

        public void Disconnect()
        {
            _running = false;
            IsConnected = false;
            try { _tcp?.Close(); } catch { }
            try { _udp?.Close(); } catch { }
            _tcp = null; _udp = null; _stream = null;
            _playerId = -1;
            _token = 0;
            HandshakeStatus = null;
            _incoming = _header;
            _offset = 0;
            lock (_events) _events.Clear();
        }

        private void PumpTcp()
        {
            if (!_running) return;
            try
            {
                for (int i = 0; i < 64; i++)
                {
                    int available = _tcp.Available;
                    if (available == 0)
                    {
                        if (_tcp.Client.Poll(0, SelectMode.SelectRead))
                            throw new IOException("TCP connection closed");
                        if (!IsConnected && DateTime.UtcNow > _welcomeDeadline)
                            throw new IOException("Welcome timeout (30 s)");
                        break;
                    }
                    int count = _stream.Read(_incoming, _offset, Math.Min(_incoming.Length - _offset, available));
                    if (count == 0) throw new IOException("TCP connection closed");
                    _offset += count;
                    if (_offset < _incoming.Length) continue;
                    _offset = 0;
                    if (_incoming == _header)
                    {
                        int length = BitConverter.ToInt32(_header, 0);
                        if (length < 1 || length > 64 * 1024 * 1024) throw new IOException("bad length");
                        _incoming = new byte[length];
                    }
                    else
                    {
                        byte[] packet = _incoming;
                        _incoming = _header;
                        HandleTcpPacket(packet);
                        if (!_running) break;
                    }
                }
            }
            catch (Exception error)
            {
                Disconnect();
                if (OnDisconnected != null) OnDisconnected(error.Message);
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
                        HandshakeStatus = null;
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
                        Disconnect();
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
                    Post(() =>
                    {
                        using (var r = new PacketReader(data, 5, data.Length - 5))
                            if (OnMessage != null) OnMessage(type, r);
                    });
                }
                catch { break; }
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
            catch
            {
                if (type == MsgType.Hello) { Disconnect(); throw; }
            }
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
