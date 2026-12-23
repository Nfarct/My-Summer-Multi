using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using MscMp.Shared;

namespace MscMp.TestClient
{
    /// <summary>
    /// Консольный «фейковый игрок» для смоук-тестов сервера без игры.
    /// Заходит, шлёт состояния, отвечает на пинги, умеет ложиться спать.
    /// </summary>
    public static class Program
    {
        private static TcpClient _tcp;
        private static UdpClient _udp;
        private static NetworkStream _stream;
        private static volatile bool _running = true;
        private static int _playerId = -1;
        private static int _slot = -1;
        private static uint _token;
        private static string _host;
        private static int _tcpPort;
        private static int _udpPort;
        private static string _name;
        private static string _password;
        private static bool _sleep;
        private static bool _requirePeer;
        private static volatile bool _receivedPeer;
        private static int _durationSec = 10;

        public static int Main(string[] args)
        {
            ParseArgs(args);
            try
            {
                Run();
                return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("[fail] " + e.Message);
                return 1;
            }
            finally
            {
                _running = false;
                try { _tcp?.Close(); } catch { }
                try { _udp?.Close(); } catch { }
            }
        }

        private static void ParseArgs(string[] args)
        {
            _host = "127.0.0.1";
            _tcpPort = Protocol.DefaultTcpPort;
            _udpPort = Protocol.DefaultUdpPort;
            _name = "TestClient";
            for (int i = 0; i < args.Length; i++)
            {
                string Next() { return i + 1 < args.Length ? args[++i] : string.Empty; }
                switch (args[i])
                {
                    case "--host": _host = Next(); break;
                    case "--tcp-port": _tcpPort = int.Parse(Next()); break;
                    case "--udp-port": _udpPort = int.Parse(Next()); break;
                    case "--name": _name = Next(); break;
                    case "--password": _password = Next(); break;
                    case "--require-peer": _requirePeer = true; break;
                    case "--sleep": _sleep = true; break;
                    case "--duration": _durationSec = int.Parse(Next()); break;
                }
            }
        }

        private static void Run()
        {
            _tcp = new TcpClient { NoDelay = true };
            _tcp.Connect(_host, _tcpPort);
            _stream = _tcp.GetStream();
            Console.WriteLine("[ok] TCP подключён к " + _host + ":" + _tcpPort);

            // Hello
            SendTcp(MsgType.Hello, w =>
            {
                w.WriteString(Protocol.Version.ToString());
                w.WriteString(_name);
                w.WriteString(_password ?? string.Empty);
            });

            // Ждём Welcome
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (_playerId < 0 && DateTime.UtcNow < deadline)
                PumpTcpOnce(1000);
            if (_playerId < 0) throw new Exception("Нет Welcome от сервера");
            Console.WriteLine(string.Format("[ok] Welcome: id={0} slot={1} token={2}", _playerId, _slot, _token));

            _udp = new UdpClient(0);
            var udpThread = new Thread(UdpLoop) { IsBackground = true };
            udpThread.Start();

            SendUdp(MsgType.UdpBind, w => w.WriteUInt32(_token));

            var rnd = new Random(_playerId);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            float t = 0;
            while (_running && sw.Elapsed.TotalSeconds < _durationSec)
            {
                Thread.Sleep(50);
                t += 0.05f;

                // двигаемся по кругу
                var pos = new NetVector3(
                    1500f + (float)Math.Cos(t) * 10f,
                    5f,
                    1500f + (float)Math.Sin(t) * 10f);
                var st = PlayerNetState.Create();
                st.Position = pos;
                st.Speed = 1.5f;
                st.Sequence = (ushort)(t * 20);

                SendUdp(MsgType.UdpPlayerState, w => w.WriteRaw(st.SerializePayload()));

                if ((int)t % 5 == 0 && t - (int)t < 0.06)
                {
                    SendTcp(MsgType.Vitals, w => w.WriteRaw(new VitalsState
                    {
                        Fatigue = 10 + _playerId, Stress = 20, Hunger = 30,
                        Thirst = 40, Urine = 50, Dirtiness = 60,
                    }.SerializePayload()));
                }

                PumpTcpOnce(0);
            }

            if (_requirePeer && !_receivedPeer) throw new Exception("Нет состояния второго игрока по UDP");

            if (_sleep)
            {
                Console.WriteLine("[ok] Ложусь спать (SleepRequest)");
                SendTcp(MsgType.SleepRequest, w => { });
                for (int i = 0; i < 20; i++) { PumpTcpOnce(500); }
            }

            Console.WriteLine("[ok] Тест завершён за " + sw.Elapsed.TotalSeconds.ToString("0.0") + " сек.");
        }

        private static void UdpLoop()
        {
            var ep = new IPEndPoint(IPAddress.Any, 0);
            while (_running)
            {
                try
                {
                    byte[] data = _udp.Receive(ref ep);
                    if (data.Length < 5) continue;
                    var type = (MsgType)data[4];
                    if (type == MsgType.UdpPlayerState && data.Length >= 9)
                    {
                        using var reader = new PacketReader(data, 5, data.Length - 5);
                        int peer = reader.ReadInt32();
                        PlayerNetState.Deserialize(reader);
                        if (peer > 0 && peer != _playerId && reader.Remaining == 0) _receivedPeer = true;
                    }
                    Console.WriteLine(string.Format("[udp<-] {0} ({1} байт)", type, data.Length));
                }
                catch { break; }
            }
        }

        private static void PumpTcpOnce(int timeoutMs)
        {
            if (_stream == null) return;
            try
            {
                if (timeoutMs > 0 && !_stream.DataAvailable)
                {
                    Thread.Sleep(timeoutMs);
                    return;
                }
                if (!_stream.DataAvailable) return;

                var lenBuf = new byte[4];
                ReadExact(lenBuf, 4);
                int len = BitConverter.ToInt32(lenBuf, 0);
                var buf = new byte[len];
                ReadExact(buf, len);
                var type = (MsgType)buf[0];
                Console.WriteLine(string.Format("[tcp<-] {0} ({1} байт)", type, len));
                using (var r = new PacketReader(buf, 1, buf.Length - 1))
                {
                    switch (type)
                    {
                        case MsgType.Welcome:
                            _playerId = r.ReadInt32();
                            _slot = r.ReadInt32();
                            _token = r.ReadUInt32();
                            break;
                        case MsgType.Kick:
                            throw new Exception("Кикнут сервером: " + r.ReadString());
                        case MsgType.WakeUp:
                            Console.WriteLine("[ok] WakeUp! Новое время: " + r.ReadSingle());
                            break;
                    }
                }
            }
            catch (Exception)
            {
                if (_running) throw;
            }
        }

        private static void ReadExact(byte[] buf, int count)
        {
            int got = 0;
            while (got < count)
            {
                int n = _stream.Read(buf, got, count - got);
                if (n <= 0) throw new IOException("Соединение закрыто");
                got += n;
            }
        }

        private static void SendTcp(MsgType type, Action<PacketWriter> fill)
        {
            using (var w = new PacketWriter())
            {
                fill(w);
                var body = w.ToArray((byte)type);
                var frame = new byte[body.Length + 4];
                BitConverter.GetBytes(body.Length).CopyTo(frame, 0);
                body.CopyTo(frame, 4);
                _stream.Write(frame, 0, frame.Length);
                _stream.Flush();
            }
        }

        private static void SendUdp(MsgType type, Action<PacketWriter> fill)
        {
            using (var w = new PacketWriter())
            {
                fill(w);
                var payload = w.ToArray((byte)type);
                var frame = new byte[payload.Length + 4];
                BitConverter.GetBytes(_token).CopyTo(frame, 0);
                payload.CopyTo(frame, 4);
                _udp.Send(frame, frame.Length, _host, _udpPort);
            }
        }
    }

    public static class PayloadExt
    {
        // Сериализация payload-ей живёт в MscMp.Shared (NetState.SerializePayload).
    }
}
