using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using MscMp.Shared;

namespace MscMp.Server
{
    /// <summary>
    /// Ядро сервера: TCP (надёжные события, сейв) + UDP (частые состояния, relay).
    /// Здесь же — вся авторитетная логика мира (часы, сон, кошельки, владение).
    /// </summary>
    public sealed class GameServer
    {
        private readonly ServerOptions _options;
        private readonly WorldState _world;
        private readonly SaveManager _saves;

        private TcpListener _tcpListener;
        private UdpClient _udp;
        private Thread _tcpThread;
        private Thread _udpThread;
        private Thread _clockThread;
        private volatile bool _running;

        /// <summary>uploads[playerId][fileIndex] -> собираемый файл.</summary>
        private readonly Dictionary<int, Dictionary<int, PendingFile>> _uploads = new Dictionary<int, Dictionary<int, PendingFile>>();
        private readonly object _uploadGate = new object();

        private sealed class PendingFile
        {
            public string Name;
            public int Size;
            public int Count;
            public byte[] Hash;
            public MemoryStream Data = new MemoryStream();
        }

        public GameServer(ServerOptions options)
        {
            _options = options;
            _saves = new SaveManager(options.DataDir, options.WorldName);
            _world = new WorldState(options);
        }

        public void Start()
        {
            _running = true;
            IPAddress address = _options.LocalHost ? IPAddress.Loopback : IPAddress.Any;
            _tcpListener = new TcpListener(address, _options.TcpPort);
            _tcpListener.Start();
            _udp = new UdpClient(new IPEndPoint(address, _options.UdpPort));

            _tcpThread = new Thread(AcceptLoop) { IsBackground = true, Name = "tcp-accept" };
            _udpThread = new Thread(UdpLoop) { IsBackground = true, Name = "udp-recv" };
            _clockThread = new Thread(ClockLoop) { IsBackground = true, Name = "clock" };
            _tcpThread.Start();
            _udpThread.Start();
            _clockThread.Start();

            Log.Info(string.Format("MscMp.Server запущен: TCP={0} UDP={1}, мир='{2}', сейв: {3}",
                _options.TcpPort, _options.UdpPort, _options.WorldName,
                _saves.HasSave() ? "есть" : "пустой (первый вошедший зальёт свой)"));
        }

        public void Stop()
        {
            _running = false;
            try { _tcpListener.Stop(); } catch { }
            try { _udp.Close(); } catch { }
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                try
                {
                    var tcp = _tcpListener.AcceptTcpClient();
                    var session = new ClientSession(this, tcp);
                    session.Start();
                    Log.Info("Входящее TCP-соединение: " + tcp.Client.RemoteEndPoint);
                }
                catch (SocketException) { break; }
                catch (Exception e)
                {
                    if (_running) Log.Error("AcceptLoop: " + e.Message);
                }
            }
        }

        // ==================== TCP ====================

        public void DispatchTcp(ClientSession session, byte[] body)
        {
            if (body.Length < 1) return;
            var type = (MsgType)body[0];
            using (var r = new PacketReader(body, 1, body.Length - 1))
            {
                switch (type)
                {
                    case MsgType.Hello: OnHello(session, r); break;
                    case MsgType.Ping: session.Send((byte)MsgType.Pong, BitConverter.GetBytes(r.ReadInt64())); break;
                    case MsgType.SaveRequest: OnSaveRequest(session); break;
                    case MsgType.SaveBegin: OnSaveBegin(session, r); break;
                    case MsgType.SaveChunk: OnSaveChunk(session, r); break;
                    case MsgType.SaveEnd: OnSaveEnd(session, r); break;
                    case MsgType.Chat: OnChat(session, r); break;
                    case MsgType.Vitals: OnVitals(session, r); break;
                    case MsgType.WalletDelta: OnWalletDelta(session, r); break;
                    case MsgType.Clock: OnClockFromAuthority(session, r); break;
                    case MsgType.SleepRequest: OnSleepRequest(session); break;
                    case MsgType.Death: OnDeath(session, r); break;
                    case MsgType.Respawn: OnRespawn(session); break;
                    case MsgType.EnterVehicle: OnEnterVehicle(session, r); break;
                    case MsgType.ExitVehicle: OnExitVehicle(session, r); break;
                    case MsgType.ItemClaim: OnItemClaim(session, r); break;
                    case MsgType.ItemRelease: OnItemRelease(session, r); break;
                    case MsgType.ItemTransform: RelayToOthers(session, type, r, true); break;
                    case MsgType.NpcBatch: OnNpcBatch(session, r); break;
                    default:
                        Log.Warn("Неизвестный TCP-пакет: " + type);
                        break;
                }
            }
        }

        private void OnHello(ClientSession session, PacketReader r)
        {
            string version = r.ReadString();
            string name = r.ReadString();
            string password = r.ReadString();

            if (version != Protocol.Version.ToString())
            {
                session.Send((byte)MsgType.Kick, KickPayload("Несовместимая версия протокола. Сервер: " + Protocol.Version + ", клиент: " + version));
                session.Close();
                return;
            }
            if (!string.IsNullOrEmpty(_options.Password) && password != _options.Password)
            {
                session.Send((byte)MsgType.Kick, KickPayload("Неверный пароль."));
                session.Close();
                return;
            }
            if (_world.PlayerCount >= _options.MaxPlayers)
            {
                session.Send((byte)MsgType.Kick, KickPayload("Сервер полон."));
                session.Close();
                return;
            }

            var player = _world.AddPlayer(name, session);
            if (player == null)
            {
                session.Send((byte)MsgType.Kick, KickPayload("Сервер полон."));
                session.Close();
                return;
            }
            session.AttachPlayer(player.Id);

            // Welcome
            using (var w = new PacketWriter())
            {
                w.WriteInt32(player.Id);
                w.WriteInt32(player.Slot);
                w.WriteUInt32(player.UdpToken);
                w.WriteSingle(_world.ClockMinutes);
                w.WriteInt32(_world.ClockAuthorityId);
                w.WriteInt32(_world.NpcAuthorityId);
                w.WriteSingle(player.Wallet);
                w.WriteByte((byte)((1 << 0) | (1 << 1))); // фичи: две сатсумы + двойные запчасти
                session.Send((byte)MsgType.Welcome, w.ToRawArray());
            }

            // Существующим игрокам — о новичке
            Broadcast((byte)MsgType.PlayerJoined, PlayerJoinedPayload(player), player.Id);
            // Новичку — о существующих
            foreach (var other in _world.Snapshot())
            {
                if (other.Id == player.Id || !other.IsConnected) continue;
                session.Send((byte)MsgType.PlayerJoined, PlayerJoinedPayload(other));
                using (var w = new PacketWriter())
                {
                    w.WriteInt32(other.Id);
                    var v = other.Vitals;
                    w.WriteSingle(v.Fatigue).WriteSingle(v.Stress).WriteSingle(v.Hunger);
                    w.WriteSingle(v.Thirst).WriteSingle(v.Urine).WriteSingle(v.Dirtiness);
                    session.Send((byte)MsgType.Vitals, w.ToRawArray());
                }
            }

            // Кто чем владеет
            lock (_world)
            {
                foreach (var kv in _world.VehicleOwners)
                {
                    if (kv.Value < 0) continue;
                    session.Send((byte)MsgType.VehicleOwnership, VehicleOwnerPayload(kv.Key, kv.Value));
                }
            }

            Log.Info(string.Format("Handshake завершён: '{0}' id={1} slot={2}", player.Name, player.Id, player.Slot));
        }

        private static byte[] KickPayload(string reason)
        {
            using (var w = new PacketWriter()) { w.WriteString(reason); return w.ToRawArray(); }
        }

        private static byte[] PlayerJoinedPayload(ServerPlayer p)
        {
            using (var w = new PacketWriter())
            {
                w.WriteInt32(p.Id);
                w.WriteString(p.Name);
                w.WriteInt32(p.Slot);
                return w.ToRawArray();
            }
        }

        private static byte[] VehicleOwnerPayload(int vehicleId, int playerId)
        {
            using (var w = new PacketWriter())
            {
                w.WriteInt32(vehicleId);
                w.WriteInt32(playerId);
                return w.ToRawArray();
            }
        }

        // ---------- сейв ----------

        private void OnSaveRequest(ClientSession session)
        {
            var player = PlayerOf(session);
            if (player == null) return;

            var files = _saves.LoadAll();
            int total = files.Count;
            for (int i = 0; i < total; i++)
            {
                var f = files[i];
                using (var w = new PacketWriter())
                {
                    w.WriteInt32(i);
                    w.WriteInt32(total);
                    w.WriteString(f.Name);
                    w.WriteInt32(f.Data.Length);
                    w.WriteBytes(f.Sha256);
                    session.Send((byte)MsgType.SaveBegin, w.ToRawArray());
                }
                for (int off = 0; off < f.Data.Length; off += Protocol.SaveChunkSize)
                {
                    int n = Math.Min(Protocol.SaveChunkSize, f.Data.Length - off);
                    var chunk = new byte[n];
                    Buffer.BlockCopy(f.Data, off, chunk, 0, n);
                    using (var w = new PacketWriter())
                    {
                        w.WriteInt32(i);
                        w.WriteBytes(chunk);
                        session.Send((byte)MsgType.SaveChunk, w.ToRawArray());
                    }
                }
            }
            using (var w = new PacketWriter()) { w.WriteInt32(-1); session.Send((byte)MsgType.SaveEnd, w.ToRawArray()); }
            Log.Info(string.Format("Сейв мира ({0} файлов) отправлен игроку {1}.", total, player.Id));
        }

        private void OnSaveBegin(ClientSession session, PacketReader r)
        {
            var player = PlayerOf(session);
            if (player == null || player.Id != _world.ClockAuthorityId) return;
            int fileIndex = r.ReadInt32();
            int fileCount = r.ReadInt32();
            string name = r.ReadString();
            int size = r.ReadInt32();
            byte[] sha = r.ReadBytes();

            if (fileCount <= 0 || fileCount > 64 || fileIndex < 0 || fileIndex >= fileCount)
                return;
            string safeName = Path.GetFileName(name);
            if (safeName != name || string.IsNullOrEmpty(safeName) || size < 0 || size > 64 * 1024 * 1024 || sha.Length != 32)
                return;

            lock (_uploadGate)
            {
                Dictionary<int, PendingFile> dict;
                if (fileIndex == 0 || !_uploads.TryGetValue(player.Id, out dict))
                {
                    dict = new Dictionary<int, PendingFile>();
                    _uploads[player.Id] = dict;
                }
                dict[fileIndex] = new PendingFile { Name = safeName, Size = size, Count = fileCount, Hash = sha };
            }
        }

        private void OnSaveChunk(ClientSession session, PacketReader r)
        {
            var player = PlayerOf(session);
            if (player == null || player.Id != _world.ClockAuthorityId) return;
            int fileIndex = r.ReadInt32();
            byte[] chunk = r.ReadBytes();

            lock (_uploadGate)
            {
                Dictionary<int, PendingFile> dict;
                if (!_uploads.TryGetValue(player.Id, out dict)) return;
                PendingFile f;
                if (!dict.TryGetValue(fileIndex, out f)) return;
                if (chunk.Length > f.Size - f.Data.Length)
                {
                    _uploads.Remove(player.Id);
                    return;
                }
                f.Data.Write(chunk, 0, chunk.Length);
            }
        }

        private void OnSaveEnd(ClientSession session, PacketReader r)
        {
            var player = PlayerOf(session);
            if (player == null || player.Id != _world.ClockAuthorityId) return;
            int fileIndex = r.ReadInt32();

            if (fileIndex == -1)
            {
                List<SaveManager.SaveFile> files;
                lock (_uploadGate)
                {
                    Dictionary<int, PendingFile> dict;
                    if (!_uploads.TryGetValue(player.Id, out dict)) return;
                    _uploads.Remove(player.Id);
                    if (!dict.TryGetValue(0, out var first) || dict.Count != first.Count) return;
                    var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    files = new List<SaveManager.SaveFile>();
                    foreach (var kv in dict)
                    {
                        var file = kv.Value;
                        if (kv.Key >= first.Count || file.Count != first.Count || file.Data.Length != file.Size || !names.Add(file.Name)) return;
                        byte[] data = file.Data.ToArray();
                        if (!System.Security.Cryptography.SHA256.HashData(data).AsSpan().SequenceEqual(file.Hash)) return;
                        files.Add(new SaveManager.SaveFile
                        {
                            Name = kv.Value.Name,
                            Data = data,
                        });
                    }
                }
                if (player.Id == _world.ClockAuthorityId && _saves.StoreAll(files))
                {
                    player.SaveUploaded = true;
                }
            }
        }

        // ---------- события мира ----------

        private void OnChat(ClientSession session, PacketReader r)
        {
            var player = PlayerOf(session);
            if (player == null) return;
            string text = r.ReadString();
            if (string.IsNullOrEmpty(text) || text.Length > 300) return;
            Log.Info(string.Format("[chat] {0}: {1}", player.Name, text));
            using (var w = new PacketWriter())
            {
                w.WriteInt32(player.Id);
                w.WriteString(text);
                Broadcast((byte)MsgType.Chat, w.ToRawArray(), -1);
            }
        }

        private void OnVitals(ClientSession session, PacketReader r)
        {
            var player = PlayerOf(session);
            if (player == null) return;
            player.Vitals = VitalsState.Deserialize(r);
            // рассылаем остальным (для отображения/поведения удалённого персонажа)
            using (var w = new PacketWriter())
            {
                w.WriteInt32(player.Id);
                var v = player.Vitals;
                w.WriteSingle(v.Fatigue).WriteSingle(v.Stress).WriteSingle(v.Hunger);
                w.WriteSingle(v.Thirst).WriteSingle(v.Urine).WriteSingle(v.Dirtiness);
                Broadcast((byte)MsgType.Vitals, w.ToRawArray(), player.Id);
            }
        }

        private void OnWalletDelta(ClientSession session, PacketReader r)
        {
            var player = PlayerOf(session);
            if (player == null) return;
            float delta = r.ReadSingle();
            byte reason = r.ReadByte();
            _world.ApplyWalletDelta(player.Id, delta);
            Log.Info(string.Format("[wallet] {0} {1:+#.##;-#.##;0} mk (причина {2}) -> баланс {3:0.##}",
                player.Name, delta, reason, player.Wallet));
            SendWalletTo(player);
        }

        private void SendWalletTo(ServerPlayer player)
        {
            using (var w = new PacketWriter())
            {
                w.WriteInt32(player.Id);
                w.WriteSingle(player.Wallet);
                if (player.Session != null) player.Session.Send((byte)MsgType.WalletSet, w.ToRawArray());
            }
        }

        private void OnClockFromAuthority(ClientSession session, PacketReader r)
        {
            var player = PlayerOf(session);
            if (player == null || player.Id != _world.ClockAuthorityId) return;
            float minutes = r.ReadSingle();
            if (minutes < 0 || minutes >= 1440) return;
            _world.ClockMinutes = minutes;
            Broadcast((byte)MsgType.Clock, ClockPayload(minutes), -1);
        }

        private static byte[] ClockPayload(float minutes)
        {
            using (var w = new PacketWriter()) { w.WriteSingle(minutes); return w.ToRawArray(); }
        }

        private void OnSleepRequest(ClientSession session)
        {
            var player = PlayerOf(session);
            if (player == null) return;
            player.Sleeping = true;
            Log.Info(string.Format("Игрок {0} лёг спать.", player.Name));
            if (_world.CheckAllSleeping())
            {
                // Утро. MSC: сон длится до ~07:00 следующего дня.
                _world.ClockMinutes = 7f * 60f;
                _world.WakeEveryone();
                Broadcast((byte)MsgType.WakeUp, ClockPayload(_world.ClockMinutes), -1);
                Log.Info("Все спят — наступило утро (07:00).");
            }
        }

        private void OnDeath(ClientSession session, PacketReader r)
        {
            var player = PlayerOf(session);
            if (player == null) return;
            player.Dead = r.ReadBool();
            Log.Warn(string.Format("Игрок {0} {1}.", player.Name, player.Dead ? "умер" : "ожил"));
            using (var w = new PacketWriter())
            {
                w.WriteInt32(player.Id);
                w.WriteBool(player.Dead);
                Broadcast((byte)MsgType.Death, w.ToRawArray(), -1);
            }
        }

        private void OnRespawn(ClientSession session)
        {
            var player = PlayerOf(session);
            if (player == null) return;
            player.Dead = false;
            player.Sleeping = false;
        }

        private void OnEnterVehicle(ClientSession session, PacketReader r)
        {
            var player = PlayerOf(session);
            if (player == null) return;
            int vehicleId = r.ReadInt32();
            var seat = (SeatKind)r.ReadByte();

            bool ok = _world.TrySetVehicleOwner(vehicleId, player.Id, seat);
            using (var w = new PacketWriter())
            {
                w.WriteInt32(vehicleId);
                w.WriteInt32(ok ? player.Id : (_world.VehicleOwners.ContainsKey(vehicleId) ? _world.VehicleOwners[vehicleId] : -1));
                w.WriteByte((byte)seat);
                // Подтверждение тому, кто сел
                session.Send((byte)MsgType.EnterVehicle, w.ToRawArray());
                // Остальным — кто сел
                Broadcast((byte)MsgType.EnterVehicle, w.ToRawArray(), player.Id);
            }
        }

        private void OnExitVehicle(ClientSession session, PacketReader r)
        {
            var player = PlayerOf(session);
            if (player == null) return;
            int vehicleId = r.ReadInt32();
            if (!_world.ReleaseVehicle(vehicleId, player.Id)) return;
            using (var w = new PacketWriter())
            {
                w.WriteInt32(vehicleId);
                w.WriteInt32(player.Id);
                Broadcast((byte)MsgType.ExitVehicle, w.ToRawArray(), -1);
            }
        }

        private void OnItemClaim(ClientSession session, PacketReader r)
        {
            var player = PlayerOf(session);
            if (player == null) return;
            string key = r.ReadString();
            bool ok = _world.TryClaimItem(key, player.Id);
            using (var w = new PacketWriter())
            {
                w.WriteString(key);
                w.WriteBool(ok);
                session.Send((byte)MsgType.ItemClaim, w.ToRawArray());
            }
        }

        private void OnItemRelease(ClientSession session, PacketReader r)
        {
            var player = PlayerOf(session);
            if (player == null) return;
            string key = r.ReadString();
            if (!_world.ReleaseItem(key, player.Id)) return;
            using (var w = new PacketWriter())
            {
                w.WriteString(key);
                if (r.Remaining == 28) w.WriteRaw(GetRemaining(r));
                Broadcast((byte)MsgType.ItemRelease, w.ToRawArray(), player.Id);
            }
        }

        private void OnNpcBatch(ClientSession session, PacketReader r)
        {
            var player = PlayerOf(session);
            if (player == null || player.Id != _world.NpcAuthorityId) return;
            // Весь остальной payload — как есть, ретранслируем.
            int rest = r.Remaining;
            byte[] body = new byte[rest];
            Buffer.BlockCopy(GetRemaining(r), 0, body, 0, rest);
            Broadcast((byte)MsgType.NpcBatch, body, player.Id);
        }

        private byte[] GetRemaining(PacketReader r)
        {
            // PacketReader не экспонирует raw bytes; читаем побайтово.
            // NpcBatch шлётся в компактном виде, так что это приемлемо.
            var ms = new MemoryStream();
            while (r.Remaining > 0) ms.WriteByte(r.ReadByte());
            return ms.ToArray();
        }

        private void RelayToOthers(ClientSession session, MsgType type, PacketReader r, bool includeSender)
        {
            var player = PlayerOf(session);
            if (player == null) return;
            var body = GetRemaining(r);
            if (includeSender)
            {
                // всем, включая отправителя (например подтверждения)
                Broadcast((byte)type, body, -1);
            }
            else
            {
                Broadcast((byte)type, body, player.Id);
            }
        }

        // ==================== UDP ====================

        private void UdpLoop()
        {
            var ep = new IPEndPoint(IPAddress.Any, 0);
            while (_running)
            {
                try
                {
                    byte[] data = _udp.Receive(ref ep);
                    if (data.Length < 5) continue;
                    uint token = BitConverter.ToUInt32(data, 0);
                    var type = (MsgType)data[4];

                    if (type == MsgType.UdpBind)
                    {
                        var player = FindByToken(token);
                        if (player != null)
                        {
                            player.UdpEndPoint = ep;
                            Log.Info(string.Format("UDP привязан для игрока {0} ({1}).", player.Id, ep));
                        }
                        continue;
                    }

                    var owner = FindByToken(token);
                    if (owner == null || owner.UdpEndPoint == null || !owner.UdpEndPoint.Equals(ep)) continue;

                    switch (type)
                    {
                        case MsgType.UdpPlayerState:
                        case MsgType.UdpVehicleState:
                        case MsgType.UdpItemState:
                            RelayUdp(owner, type, data);
                            break;
                    }
                }
                catch (SocketException) { break; }
                catch (Exception e)
                {
                    if (_running) Log.Warn("UdpLoop: " + e.Message);
                }
            }
        }

        private ServerPlayer FindByToken(uint token)
        {
            if (token == 0) return null;
            foreach (var p in _world.Snapshot())
                if (p.UdpToken == token) return p;
            return null;
        }

        private void RelayUdp(ServerPlayer owner, MsgType type, byte[] data)
        {
            // Формат S->C: [token=0][type][ownerId int32][payload]
            var frame = new byte[data.Length + 4];
            Buffer.BlockCopy(data, 0, frame, 4, data.Length);
            frame[0] = 0; frame[1] = 0; frame[2] = 0; frame[3] = 0;
            frame[4] = (byte)type;
            BitConverter.GetBytes(owner.Id).CopyTo(frame, 5);

            foreach (var p in _world.Snapshot())
            {
                if (p.Id == owner.Id || !p.IsConnected || p.UdpEndPoint == null) continue;
                try { _udp.Send(frame, frame.Length, p.UdpEndPoint); }
                catch { }
            }
        }

        // ==================== часы ====================

        private void ClockLoop()
        {
            // Раз в 5 секунд — синхронизация часов для всех (подстраховка рассинхрона).
            while (_running)
            {
                Thread.Sleep(5000);
                if (!_running) break;
                try
                {
                    Broadcast((byte)MsgType.Clock, ClockPayload(_world.ClockMinutes), -1);
                }
                catch { }
            }
        }

        // ==================== утилиты ====================

        private ServerPlayer PlayerOf(ClientSession session)
        {
            foreach (var p in _world.Snapshot())
                if (p.Session == session) return p;
            return null;
        }

        private void Broadcast(byte msgType, byte[] payload, int exceptId)
        {
            foreach (var p in _world.Snapshot())
            {
                if (p.Id == exceptId || !p.IsConnected || p.Session == null) continue;
                p.Session.Send(msgType, payload);
            }
        }

        public void OnPlayerDisconnected(int playerId)
        {
            _world.RemovePlayer(playerId);
            lock (_uploadGate) _uploads.Remove(playerId);
            using (var w = new PacketWriter())
            {
                w.WriteInt32(playerId);
                w.WriteInt32(_world.ClockAuthorityId);
                w.WriteInt32(_world.NpcAuthorityId);
                Broadcast((byte)MsgType.PlayerLeft, w.ToRawArray(), -1);
            }
        }

        public void OnSessionClosed(ClientSession session)
        {
            // Сессия без игрока (отвалилась до Hello) — ничего не надо.
        }
    }
}
