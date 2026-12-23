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
        private readonly object _sendGate = new object();
        private Thread _readThread;
        private int _playerId = -1;
        private int _closed;

        public bool IsAlive { get { return Volatile.Read(ref _closed) == 0; } }
        internal int PlayerId => _playerId;
        public bool HasPlayer { get { return _playerId >= 0; } }

        public ClientSession(GameServer server, TcpClient tcp)
        {
            _server = server;
            _tcp = tcp;
            _tcp.NoDelay = true;
            _tcp.ReceiveTimeout = 15000;
            _tcp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            // Зависший клиент (загрузка сцены, фриз) не должен блокировать рассылку всем остальным.
            _tcp.SendTimeout = 5000;
            _stream = tcp.GetStream();
        }

        public void Start()
        {
            _readThread = new Thread(ReadLoop) { IsBackground = true, Name = "session-reader" };
            _readThread.Start();
        }

        internal void StopReading()
        {
            try { _tcp.Close(); } catch (SocketException) { }
            catch (ObjectDisposedException) { }
        }

        internal void WaitForExit()
        {
            if (_readThread != Thread.CurrentThread) _readThread.Join();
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
                    try
                    {
                        _server.DispatchTcp(this, buf);
                    }
                    catch (EndOfStreamException)
                    {
                        // Короткий/битый пакет — пропускаем его, соединение не рвём.
                        Log.Warn(string.Format("Игрок {0}: усечённый пакет типа {1}", _playerId, buf[0]));
                    }
                }
            }
            catch (Exception e)
            {
                if (IsAlive)
                    Log.Warn(string.Format("Соединение с игроком {0}: {1}", _playerId, e.Message));
            }
            finally
            {
                try { Close(); }
                finally { _server.ReaderExited(this); }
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
            // Permit slow scene loads. Even in the main menu clients ping every 2s.
            _tcp.ReceiveTimeout = 120000;
            _playerId = playerId;
        }

        public void Close()
        {
            // Атомарно: Close может прийти одновременно из потока чтения и из Send.
            if (Interlocked.Exchange(ref _closed, 1) != 0) return;
            try { _tcp.Close(); } catch { }
            if (_playerId >= 0)
                _server.OnPlayerDisconnected(_playerId);
            else
                _server.OnSessionClosed(this);
        }

        /// <summary>Отправить надёжный пакет. Потокобезопасно.</summary>
        public void Send(byte msgType, byte[] payload)
        {
            if (!IsAlive) return;
            var frame = new byte[payload.Length + 5];
            Buffer.BlockCopy(BitConverter.GetBytes(payload.Length + 1), 0, frame, 0, 4);
            frame[4] = msgType;
            Buffer.BlockCopy(payload, 0, frame, 5, payload.Length);

            bool failed = false;
            lock (_sendGate)
            {
                if (!IsAlive) return;
                try { _stream.Write(frame, 0, frame.Length); _stream.Flush(); }
                catch { failed = true; }
            }
            // Close() вызывает рассылку другим сессиям — только вне своей блокировки,
            // иначе две одновременно отвалившиеся сессии ждут друг друга (deadlock).
            if (failed) Close();
        }
    }
}
