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
    /// Все обработчики (OnMessage/OnDisconnected) вызываются только из Pump(), т.е. из
    /// игрового потока Unity.
    /// </summary>
    public sealed class MpConnection
    {
        // Unity and MSCLoader callbacks must run on the game thread.
        private readonly Queue<Action> _events = new Queue<Action>();

        private void Post(Action action)
        {
            lock (_events)
            {
                if (_events.Count >= 512) { _events.Dequeue(); Dropped++; }
                _events.Enqueue(action);
            }
        }

        public int Pending { get { lock (_events) return _events.Count; } }
        public int Dropped { get; private set; }
        private DateTime _lastUdp;
        public bool UdpHealthy
        {
            get { return IsConnected && (DateTime.UtcNow - _lastUdp).TotalSeconds < 6; }
        }
        public int PingMs { get; private set; }
        public int JitterMs { get; private set; }
        public WeatherState Weather { get; private set; }
        public int ServerDay { get; private set; }
        private long _tx, _rx;
        public long Sent { get { return Interlocked.Read(ref _tx); } }
        public long Received { get { return Interlocked.Read(ref _rx); } }

        public void Pump()
        {
            PumpConnect();
            PumpTcp();
            PumpUdpBind();
            for (int i = 0; i < 256; i++)
            {
                Action action;
                lock (_events)
                {
                    if (_events.Count == 0) return;
                    action = _events.Dequeue();
                }
                // Ошибка в одном обработчике не должна ронять Update мода (MSCLoader его отключит).
                try { action(); }
                catch (Exception e) { LogHandlerError("UDP", e); }
            }
        }

        private TcpClient _tcp;
        private NetworkStream _stream;
        private UdpClient _udp;
        private IAsyncResult _connectResult;
        private int _udpPort;
        private string _helloName;
        private string _helloPassword;
        private readonly byte[] _header = new byte[4];
        private byte[] _incoming;
        private int _offset;
        private DateTime _welcomeDeadline;
        private DateTime _nextUdpBind;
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
        /// <summary>Растёт при каждом пакете Clock/WakeUp — чтобы применять время только по факту прихода.</summary>
        public int ClockVersion { get; private set; }
        public int ClockAuthorityId { get; private set; }
        public int NpcAuthorityId { get; private set; }
        public byte FeatureFlags { get; private set; }
        public float WelcomeWallet { get; private set; }

        private ServerMessageHandler _handlers;
        private Delegate[] _subscribers;
        public event ServerMessageHandler OnMessage
        {
            add { _handlers += value; _subscribers = _handlers.GetInvocationList(); }
            remove { _handlers -= value; _subscribers = _handlers == null ? null : _handlers.GetInvocationList(); }
        }
        public event Action<string> OnDisconnected;
        /// <summary>Логгер ошибок обработчиков (задаёт мод).</summary>
        public Action<string> Log;

        public bool HasFeature(int bit) { return (FeatureFlags & (1 << bit)) != 0; }
        public bool IsClockAuthority { get { return _playerId >= 0 && _playerId == ClockAuthorityId; } }
        public bool IsNpcAuthority { get { return _playerId >= 0 && _playerId == NpcAuthorityId; } }

        /// <summary>
        /// Начать подключение. TCP-connect идёт асинхронно (не морозит игру на недоступном хосте),
        /// завершается в Pump().
        /// </summary>
        public void Connect(string host, int tcpPort, int udpPort, string name, string password)
        {
            Disconnect();

            if (tcpPort < 1 || tcpPort > 65535) throw new ArgumentOutOfRangeException("tcpPort");
            if (udpPort < 1 || udpPort > 65535) throw new ArgumentOutOfRangeException("udpPort");
            // GameServer listens on IPv4. Use the same family for TCP and UDP.
            _tcp = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
            _udpPort = udpPort;
            _helloName = name;
            _helloPassword = password ?? string.Empty;
            _incoming = _header;
            _offset = 0;
            _welcomeDeadline = DateTime.UtcNow.AddSeconds(30);
            HandshakeStatus = "Соединяюсь с " + host + ":" + tcpPort + "…";
            _running = true;
            try { _connectResult = _tcp.BeginConnect(host, tcpPort, null, null); }
            catch { Disconnect(); throw; }
        }

        private void PumpConnect()
        {
            if (!_running || _connectResult == null) return;
            if (!_connectResult.IsCompleted)
            {
                if (DateTime.UtcNow > _welcomeDeadline) Fail("Connect timeout (30 s)");
                return;
            }
            var ar = _connectResult;
            _connectResult = null;
            try
            {
                _tcp.EndConnect(ar);
                _tcp.SendTimeout = 4000;
                _stream = _tcp.GetStream();
                HandshakeStatus = "TCP подключён. Ожидаю ответ сервера…";

                var udp = new UdpClient(0);
                _udp = udp;
                // Mono ждёт заблокированный Receive при выходе из игры с открытым соединением.
                udp.Client.ReceiveTimeout = 500;
                DisableUdpConnReset(udp);
                udp.Connect(((IPEndPoint)_tcp.Client.RemoteEndPoint).Address, _udpPort);
                _udpThread = new Thread(() => UdpLoop(udp)) { IsBackground = true, Name = "mscmp-udp" };
                _udpThread.Start();

                SendTcp(MsgType.Hello, w =>
                {
                    w.WriteString(Protocol.Version.ToString());
                    w.WriteString(_helloName);
                    w.WriteString(_helloPassword);
                });
            }
            catch (Exception e)
            {
                Fail(e.Message);
            }
        }

        private static void DisableUdpConnReset(UdpClient udp)
        {
            // Windows: иначе ICMP «port unreachable» роняет Receive с ошибкой 10054.
            try { udp.Client.IOControl(-1744830452, new byte[] { 0, 0, 0, 0 }, null); }
            catch { }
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
            _connectResult = null;
            try { if (_tcp != null) _tcp.Close(); } catch { }
            try { if (_udp != null) _udp.Close(); } catch { }
            _tcp = null; _udp = null; _stream = null;
            _playerId = -1;
            _token = 0;
            Weather = null;
            _lastUdp = DateTime.MinValue;
            ServerDay = PingMs = JitterMs = Dropped = 0;
            Interlocked.Exchange(ref _tx, 0);
            Interlocked.Exchange(ref _rx, 0);
            HandshakeStatus = null;
            _incoming = _header;
            _offset = 0;
            lock (_events) _events.Clear();
        }

        private void Fail(string reason)
        {
            Disconnect();
            if (OnDisconnected != null) OnDisconnected(reason);
        }

        /// <summary>
        /// UdpBind — один датаграмм; если он потерялся, сервер навсегда игнорирует наш UDP.
        /// Поэтому повторяем его всё время соединения (сервер просто перезаписывает endpoint).
        /// </summary>
        private void PumpUdpBind()
        {
            if (!IsConnected || _token == 0 || DateTime.UtcNow < _nextUdpBind) return;
            _nextUdpBind = DateTime.UtcNow.AddSeconds(2);
            SendUdp(MsgType.UdpBind, w => w.WriteUInt32(_token));
            SendTcp(MsgType.Ping, w => w.WriteInt64(DateTime.UtcNow.Ticks));
        }

        private void PumpTcp()
        {
            if (!_running || _stream == null) return;
            try
            {
                for (int i = 0; i < 64; i++)
                {
                    int available = _tcp.Available;
                    if (available == 0)
                    {
                        // Between Available and Poll a packet may arrive. Readability alone
                        // means either data or EOF, so confirm the receive buffer is empty.
                        if (_tcp.Client.Poll(0, SelectMode.SelectRead) && _tcp.Available == 0)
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
                // Сюда попадают только ошибки сокета/фрейминга: ошибки обработчиков
                // перехватываются в HandleTcpPacket и соединение не рвут.
                Fail(error.Message);
            }
        }

        private void HandleTcpPacket(byte[] body)
        {
            if (body.Length < 1) return;
            Interlocked.Add(ref _rx, body.Length + 4);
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
                        ClockVersion++;
                        ClockAuthorityId = r.ReadInt32();
                        NpcAuthorityId = r.ReadInt32();
                        WelcomeWallet = r.ReadSingle();
                        FeatureFlags = r.ReadByte();
                        ServerDay = r.Remaining > 0 ? r.ReadByte() : 0;
                        IsConnected = true;
                        _nextUdpBind = DateTime.MinValue; // привязать UDP сразу
                        PumpUdpBind();
                        break;
                    case MsgType.Kick:
                        string reason = r.ReadString();
                        Fail("кикнут: " + reason);
                        return;
                    case MsgType.Pong:
                        long ms = (DateTime.UtcNow.Ticks - r.ReadInt64()) / TimeSpan.TicksPerMillisecond;
                        if (ms >= 0 && ms < 60000)
                        {
                            if (PingMs > 0) JitterMs = (3 * JitterMs + Math.Abs(PingMs - (int)ms)) / 4;
                            PingMs = (int)ms;
                        }
                        Dispatch(type, body);
                        return;
                    case MsgType.Clock:
                    case MsgType.WakeUp:
                        ServerClock = r.ReadSingle();
                        if (r.Remaining > 0) ServerDay = r.ReadByte();
                        if (r.Remaining > 0) Weather=WeatherState.Read(r);
                        ClockVersion++;
                        // payload нужен и обработчику — перечитаем с начала
                        Dispatch(type, body);
                        return;
                }
                Dispatch(type, r);
            }
        }

        private void Dispatch(MsgType type, byte[] body)
        {
            using (var r = new PacketReader(body, 1, body.Length - 1))
                Dispatch(type, r);
        }

        private void Dispatch(MsgType type, PacketReader r)
        {
            var handlers = _subscribers;
            if (handlers == null) return;
            long offset = r.Position;
            foreach (ServerMessageHandler handler in handlers)
            {
                r.Position = offset;
                try { handler(type, r); }
                catch (Exception e) { LogHandlerError(type.ToString(), e); }
            }
        }

        private void LogHandlerError(string what, Exception e)
        {
            try { if (Log != null) Log("ошибка обработчика " + what + ": " + e); }
            catch { }
        }

        private void UdpLoop(UdpClient udp)
        {
            // Сокет передаётся параметром: после переподключения старый поток не должен
            // подхватить новый сокет из поля _udp.
            var ep = new IPEndPoint(IPAddress.Any, 0);
            while (_running && _udp == udp)
            {
                try
                {
                    byte[] data = udp.Receive(ref ep);
                    Interlocked.Add(ref _rx, data.Length);
                    if (data.Length < 5) continue;
                    var type = (MsgType)data[4];
                    if (data.Length == 5 && type != MsgType.UdpBind) continue;
                    Post(() =>
                    {
                        if (_udp != udp) return;
                        _lastUdp = DateTime.UtcNow;
                        if (type == MsgType.UdpBind) return;
                        using (var r = new PacketReader(data, 5, data.Length - 5))
                            Dispatch(type, r);
                    });
                }
                catch (ObjectDisposedException) { break; }
                catch (SocketException) { if (!_running || _udp != udp) break; }
                catch { break; }
            }
        }

        public void SendTcp(MsgType type, Action<PacketWriter> fill)
        {
            SendFrame(_stream, type, fill);
        }

        // Retain the original stream for the entire upload, even across a reconnect.
        internal Action<MsgType, Action<PacketWriter>> CaptureSender()
        {
            var stream = _stream;
            return (type, fill) =>
            {
                if (stream == null || stream != _stream) throw new IOException("Сеанс завершён");
                SendFrame(stream, type, fill, true);
            };
        }

        private void SendFrame(NetworkStream stream, MsgType type, Action<PacketWriter> fill, bool upload = false)
        {
            if (stream == null) return;
            try
            {
                using (var w = new PacketWriter())
                {
                    fill(w);
                    var frame = w.Frame((byte)type,null);
                    lock (stream) { stream.Write(frame, 0, frame.Length); stream.Flush(); Interlocked.Add(ref _tx, frame.Length); }
                }
            }
            catch (Exception e)
            {
                // Разрыв увидит PumpTcp; здесь только не теряем Hello молча.
                if (upload)
                {
                    Post(() => { if (_stream == stream) Fail(e.Message); });
                    throw;
                }
                if (type == MsgType.Hello) Fail(e.Message);
            }
        }

        public void SendUdp(MsgType type, Action<PacketWriter> fill)
        {
            var udp = _udp;
            if (udp == null || _token == 0) return;
            try
            {
                using (var w = new PacketWriter())
                {
                    fill(w);
                    var frame = w.Frame((byte)type,_token);
                    udp.Send(frame, frame.Length);
                    Interlocked.Add(ref _tx, frame.Length);
                }
            }
            catch { }
        }
    }
}
