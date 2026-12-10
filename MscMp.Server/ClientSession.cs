using System;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using MscMp.Shared;

namespace MscMp.Server
{
    /// <summary>Одно TCP-соединение с клиентом (модом в игре или тестовым клиентом).</summary>
    public sealed class ClientSession
    {
        private readonly GameServer _server;
        private readonly TcpClient _tcp;
        private readonly NetworkStream _stream;
        private Thread _readThread;
        private int _playerId = -1;

        public bool IsAlive { get; private set; }

        public ClientSession(GameServer server, TcpClient tcp)
        {
            _server = server;
            _tcp = tcp;
            _tcp.NoDelay = true;
            _stream = tcp.GetStream();
            IsAlive = true;
        }

        public void Start()
        {
            _readThread = new Thread(ReadLoop) { IsBackground = true, Name = "session-reader" };
            _readThread.Start();
        }

        private void ReadLoop()
        {
            try
            {
                var lenBuf = new byte[4];
                while (IsAlive)
                {
                    ReadExact(lenBuf, 4);
                    int len = BitConverter.ToInt32(lenBuf, 0);
                    if (len <= 0 || len > 8 * 1024 * 1024)
                        throw new InvalidDataException("Недопустимая длина пакета: " + len);

                    var buf = new byte[len];
                    ReadExact(buf, len);
                    _server.DispatchTcp(this, buf);
                }
            }
            catch (Exception e)
            {
                if (IsAlive)
                    Log.Warn(string.Format("Соединение с игроком {0}: {1}", _playerId, e.Message));
            }
            finally
            {
                Close();
            }
        }

        private void ReadExact(byte[] buf, int count)
        {
            int got = 0;
            while (got < count)
            {
                int n = _stream.Read(buf, got, count - got);
                if (n <= 0) throw new IOException("Соединение закрыто");
                got += n;
            }
        }

        public void AttachPlayer(int playerId)
        {
            _playerId = playerId;
        }

        public void Close()
        {
            if (!IsAlive) return;
            IsAlive = false;
            try { _tcp.Close(); } catch { }
            if (_playerId >= 0)
                _server.OnPlayerDisconnected(_playerId);
            else
                _server.OnSessionClosed(this);
        }

        /// <summary>Отправить надёжный пакет. Потокобезопасно.</summary>
        public void Send(byte msgType, byte[] payload)
        {
            var body = new byte[payload.Length + 1];
            body[0] = msgType;
            Buffer.BlockCopy(payload, 0, body, 1, payload.Length);

            var frame = new byte[body.Length + 4];
            Buffer.BlockCopy(BitConverter.GetBytes(body.Length), 0, frame, 0, 4);
            Buffer.BlockCopy(body, 0, frame, 4, body.Length);

            lock (_stream)
            {
                if (!IsAlive) return;
                try { _stream.Write(frame, 0, frame.Length); _stream.Flush(); }
                catch { Close(); }
            }
        }
    }
}
