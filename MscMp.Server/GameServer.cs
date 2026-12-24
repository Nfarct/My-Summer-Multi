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
    public sealed partial class GameServer
    {
        private readonly ServerOptions _options;
        private readonly WorldState _world;
        private readonly SaveManager _saves;

        // Only settled poses and reliable attachment events survive late joins.
        // UDP samples from an in-flight throw must never supersede a release.
        private readonly object _itemGate = new object();
        private readonly Dictionary<string, (MsgType Type, byte[] Body)> _settled =
            new Dictionary<string, (MsgType, byte[])>();
        private const int MaxSettledItems = 2048;
        // Last validated position, also for crashes without a reliable exit.
        private readonly Dictionary<int, VehicleNetState> _parked = new Dictionary<int, VehicleNetState>();
        private readonly Dictionary<string,byte[]> _doors = new Dictionary<string,byte[]>();
        private readonly Dictionary<string,ProductState> _products = new Dictionary<string,ProductState>();

        // A late condition update from another client must not recreate a bag
        // or food after consumption. Keep only the recent IDs for this session.
        private readonly HashSet<string> _consumed = new HashSet<string>();
        private readonly Queue<string> _consumptionOrder = new Queue<string>();

        private readonly Dictionary<string,int> _stock = new Dictionary<string,int>();
        private byte[] StockPayload(string key)
        {
            using var w = new PacketWriter();
            return w.WriteString(key).WriteInt32(_stock[key]).ToRawArray();
        }

        private void OnStock(ClientSession session, PacketReader r)
        {
            if (PlayerOf(session)==null || r.Remaining>128) return;
            string key=r.ReadString();
            int previous=r.ReadInt32(), next=r.ReadInt32();
            if (key.Length==0 || key.Length>64 || previous<0 || previous>512 || next<0 || next>512 ||
                !_stock.ContainsKey(key) && _stock.Count>=128) return;
            int current=_stock.TryGetValue(key,out var old)?old:previous;
            _stock[key]=Math.Clamp(current + next - previous,0,512);
            Broadcast((byte)MsgType.Stock,StockPayload(key),-1);
        }

        private void OnSceneChange(ClientSession session, MsgType type, PacketReader r)
        {
            var player = PlayerOf(session);
            if (player == null || r.Remaining > 1024) return;
            using (var w = new PacketWriter())
            {
                if (type == MsgType.Interaction)
                {
                    var state = InteractionState.Read(r);
                    if (state == null || (_doors.Count >= 1024 && !_doors.ContainsKey(state.Key))) return;
                    state.Write(w);
                    var body = w.ToRawArray();
                    _doors[state.Key] = body;
                    // Include the sender so simultaneous toggles converge in TCP order.
                    // Only live messages carry the origin. Persisted/replayed states
                    // must still apply when the server reuses player IDs.
                    Broadcast((byte)type, w.WriteInt32(player.Id).ToRawArray(), -1);
                    return;
                }
                var item = ProductState.Read(r);
                if (item == null) return;
                bool known = _products.TryGetValue(item.Key, out var previous);
                if (_world.HasItemHolder(item.Key) && !_world.IsItemHolder(item.Key, player.Id)) return;
                if (item.Kind.Length == 0)
                {
                    if (!known) return;
                    _cargo.Remove(item.Key);
                    _products.Remove(item.Key);
                    _carrySequence.Remove(item.Key);
                    _world.ReleaseItem(item.Key, player.Id);
                    _consumed.Add(item.Key);
                    _consumptionOrder.Enqueue(item.Key);
                    if (_consumptionOrder.Count > 4096) _consumed.Remove(_consumptionOrder.Dequeue());
                    _settled.Remove(item.Key);
                }
                else
                {
                    if (_consumed.Contains(item.Key)) return;
                    if (known && previous.Kind != item.Kind || !known && _products.Count >= 1024) return;
                    if (item.Socket != 0)
                    {
                        // Two players may fit different purchases to the same
                        // socket before either sees the other player's action.
                        foreach (var other in _products.Values)
                        {
                            if (other.Key == item.Key || other.Socket != item.Socket) continue;
                            if (known) item = previous;
                            else item.Socket = 0;
                            using var correction = new PacketWriter();
                            item.Write(correction);
                            session.Send((byte)type, correction.ToRawArray());
                            break;
                        }
                        if (item.Socket != 0) { _settled.Remove(item.Key); _cargo.Remove(item.Key); }
                    }
                    _products[item.Key] = item;
                }
                item.Write(w);
                Broadcast((byte)type, w.ToRawArray(), player.Id);
            }
        }

        private void RememberItem(string key, MsgType type, byte[] body)
        {
            if (_settled.Count < MaxSettledItems || _settled.ContainsKey(key))
                _settled[key] = (type, body);
        }

        private TcpListener _tcpListener;
        private UdpClient _udp;
        private Thread _tcpThread;
        private Thread _udpThread;
        private volatile bool _running;
        private readonly HashSet<ClientSession> _sessions = new HashSet<ClientSession>();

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
            RestoreNetwork();
        }

        public void Start()
        {
            _running = true;
            IPAddress address = (_options.LocalHost || _options.LoopbackOnly) ? IPAddress.Loopback : IPAddress.Any;
            _tcpListener = new TcpListener(address, _options.TcpPort);
            _tcpListener.Start();
            _udp = new UdpClient(new IPEndPoint(address, _options.UdpPort));
            DisableUdpConnReset(_udp);

            _tcpThread = new Thread(AcceptLoop) { IsBackground = true, Name = "tcp-accept" };
            _udpThread = new Thread(UdpLoop) { IsBackground = true, Name = "udp-recv" };
            _checkpointTimer = new Timer(_ => Checkpoint(false), null, 5000, 5000);
            _tcpThread.Start();
            _udpThread.Start();

            Log.Info(string.Format("MscMp.Server запущен: TCP={0} UDP={1}, мир='{2}', сейв: {3}",
                _options.TcpPort, _options.UdpPort, _options.WorldName,
                _saves.HasSave() ? "есть" : "пустой (первый вошедший зальёт свой)"));
        }

        public void Stop()
        {
            _running = false;
            _checkpointTimer?.Dispose();
            try { _tcpListener.Stop(); } catch { }
            try { _udp.Close(); } catch { }
            // Let the reader finish OnPlayerDisconnected (including the profile
            // write) before another server opens the same world.
            ClientSession[] sessions;
            lock (_sessions)
            {
                sessions = new ClientSession[_sessions.Count];
                _sessions.CopyTo(sessions);
            }
            foreach (var session in sessions) session.StopReading();
            foreach (var session in sessions) session.WaitForExit();
            _udpThread?.Join(2000);
            Checkpoint(true);
        }

        internal void ReaderExited(ClientSession session)
        {
            lock (_sessions) _sessions.Remove(session);
        }

        /// <summary>
        /// Windows: ICMP «port unreachable» от ушедшего клиента превращается в SocketException 10054
        /// на следующем Receive. Отключаем это поведение (SIO_UDP_CONNRESET).
        /// </summary>
        internal static void DisableUdpConnReset(UdpClient udp)
        {
            if (!OperatingSystem.IsWindows()) return;
            try { udp.Client.IOControl(-1744830452, new byte[] { 0, 0, 0, 0 }, null); }
            catch { }
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                try
                {
                    var tcp = _tcpListener.AcceptTcpClient();
                    var session = new ClientSession(this, tcp);
                    lock (_sessions)
                    {
                        if (!_running) { tcp.Close(); break; }
                        session.Start();
                        _sessions.Add(session);
                    }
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
                    case MsgType.Resume:
                        var sender = PlayerOf(session);
                        if (sender != null && (r.Remaining == 36 || r.Remaining == 41))
                        {
                            var sample = PlayerNetState.Deserialize(r);
                            if (ValidSample(sample)) _world.RememberPosition(sender, sample);
                        }
                        break;
                    case MsgType.Parking: lock (_itemGate) OnParking(session, r); break;
                    case MsgType.Cargo: lock (_itemGate) OnCargo(session, r); break;
                    case MsgType.Chat: OnChat(session, r); break;
                    case MsgType.Vitals: OnVitals(session, r); break;
                    case MsgType.WalletDelta: OnWalletDelta(session, r); break;
                    case MsgType.Clock: OnClockFromAuthority(session, r); break;
                    case MsgType.SleepRequest: OnSleepRequest(session); break;
                    case MsgType.Death: OnDeath(session, r); break;
                    case MsgType.Respawn: OnRespawn(session); break;
                    case MsgType.EnterVehicle: lock (_itemGate) OnEnterVehicle(session, r); break;
                    case MsgType.ExitVehicle: lock (_itemGate) OnExitVehicle(session, r); break;
                    case MsgType.ItemClaim: lock (_itemGate) OnItemClaim(session, r); break;
                    case MsgType.ItemRelease: lock (_itemGate) OnItemRelease(session, r); break;
                    case MsgType.ItemTransform: lock (_itemGate) OnItemTransform(session, r); break;
                    case MsgType.Service:
                    case MsgType.BodyPatch:
                    case MsgType.Tow: lock (_itemGate) OnMaintenance(session, type, r); break;
                    case MsgType.Stock: lock (_itemGate) OnStock(session,r); break;
                    case MsgType.Interaction:
                    case MsgType.Product: lock (_itemGate) OnSceneChange(session,type,r); break;
                    case MsgType.NpcBatch: OnNpcBatch(session, r); break;
                    default:
                        Log.Warn("Неизвестный TCP-пакет: " + type);
                        break;
                }
            }
        }

        private void OnHello(ClientSession session, PacketReader r)
        {
            // Повторный Hello на той же сессии создал бы второго «призрачного» игрока.
            if (session.HasPlayer) return;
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
            string reason;
            var player = _world.AddPlayer(name, session, out reason);
            if (player == null)
            {
                session.Send((byte)MsgType.Kick, KickPayload(reason ?? "Сервер полон."));
                session.Close();
                return;
            }
            session.AttachPlayer(player.Id);
            _hasSession = true;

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
                // фичи: bit0 две сатсумы, bit1 двойные запчасти, bit2 кошелёк восстановлен из профиля
                w.WriteByte((byte)((_options.SharedCar ? 0 : 3) | (player.WalletKnown ? 1 << 2 : 0)));
                w.WriteByte(_day);
                session.Send((byte)MsgType.Welcome, w.ToRawArray());
            }

            if (player.VitalsKnown)
            {
                using (var w = new PacketWriter())
                {
                    w.WriteInt32(player.Id).WriteRaw(player.Vitals.SerializePayload());
                    session.Send((byte)MsgType.Vitals, w.ToRawArray());
                }
            }

            SendResume(session, player.Resume);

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

            // Order the initial snapshot with live ownership, parking and item events.
            lock (_itemGate)
            {
                foreach (var kv in _world.SnapshotVehicleOwners())
                    session.Send((byte)MsgType.VehicleOwnership, VehicleOwnerPayload(kv.Key, kv.Value));
                foreach (var kv in _parked)
                {
                    if (_world.GetVehicleOwner(kv.Key) >= 0) continue;
                    using var parked = new PacketWriter();
                    parked.WriteInt32(kv.Key).WriteInt32(-1);
                    kv.Value.WriteTo(parked);
                    session.Send((byte)MsgType.ExitVehicle, parked.ToRawArray());
                }
                foreach (var other in _world.Snapshot())
                    if (other.Id != player.Id && other.IsConnected && other.Dead)
                        session.Send((byte)MsgType.Death, DeathPayload(other));
                ReplayMaintenance(session);
                foreach (string key in _stock.Keys) session.Send((byte)MsgType.Stock,StockPayload(key));
                foreach (var state in _doors.Values)
                    session.Send((byte)MsgType.Interaction, state);
                foreach (var item in _products.Values)
                    using (var w = new PacketWriter())
                    {
                        item.Write(w);
                        session.Send((byte)MsgType.Product, w.ToRawArray());
                    }
                foreach (var state in _settled.Values)
                    session.Send((byte)state.Type, state.Body);
                foreach (var cargo in _cargo.Values)
                    session.Send((byte)MsgType.Cargo, EncodeCargo(cargo));
                foreach (var kv in _world.SnapshotItems())
                    session.Send((byte)MsgType.ItemHeld, ItemHeldPayload(kv.Key, kv.Value));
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

            List<SaveManager.SaveFile> files;
            try { files = _saves.LoadAll(); }
            catch (Exception e)
            {
                Log.Error("Ошибка чтения мира: " + e.Message);
                session.Send((byte)MsgType.SaveError, KickPayload("Не удалось прочитать мир на сервере"));
                return;
            }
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

        /// <summary>Может ли игрок перезаписать мир своим сейвом.</summary>
        private bool CanUploadWorld(ServerPlayer player)
        {
            if (player == null || player.Id != _world.ClockAuthorityId) return false;
            string host = _saves.HostName;
            if (string.IsNullOrEmpty(host) || !_saves.HasSave()) return true;
            if (string.Equals(host, player.Name, StringComparison.OrdinalIgnoreCase)) return true;
            // Не хост: только если он на сервере один (хост ушёл и не вернётся сейчас).
            return _world.PlayerCount <= 1;
        }

        private void OnSaveBegin(ClientSession session, PacketReader r)
        {
            var player = PlayerOf(session);
            if (!CanUploadWorld(player)) return;
            int fileIndex = r.ReadInt32();
            int fileCount = r.ReadInt32();
            string name = r.ReadString();
            int size = r.ReadInt32();
            byte[] sha = r.ReadBytes();

            if (fileCount <= 0 || fileCount > WorldFiles.Names.Count || fileIndex < 0 || fileIndex >= fileCount)
                return;
            string safeName = Path.GetFileName(name);
            if (safeName != name || string.IsNullOrEmpty(safeName) || !WorldFiles.Valid(name, size) || sha.Length != 32)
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
            if (!CanUploadWorld(player)) return;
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
            if (player == null || r.ReadInt32() != -1) return;
            Dictionary<int, PendingFile> pending;
            lock (_uploadGate) _uploads.Remove(player.Id, out pending);
            bool ok = pending != null && CanUploadWorld(player) && CommitSave(player, pending);
            using (var w = new PacketWriter())
            {
                w.WriteBool(ok).WriteString(ok ? "Мир сохранён на сервере" : "Сервер отклонил сохранение мира");
                session.Send((byte)MsgType.SaveResult, w.ToRawArray());
            }
        }

        private bool CommitSave(ServerPlayer player, Dictionary<int, PendingFile> pending)
        {
            var files = new List<SaveManager.SaveFile>();
            for (int i = 0; i < pending.Count; i++)
            {
                if (!pending.TryGetValue(i, out var file) || file.Count != pending.Count ||
                    file.Data.Length != file.Size) return false;
                byte[] data = file.Data.ToArray();
                if (!System.Security.Cryptography.SHA256.HashData(data).AsSpan().SequenceEqual(file.Hash))
                    return false;
                files.Add(new SaveManager.SaveFile { Name = file.Name, Data = data });
            }
            lock (_checkpointGate)
                if (!CanUploadWorld(player) || !_saves.StoreAll(files, CaptureNetwork())) return false;
            player.SaveUploaded = true;
            _saves.HostName = player.Name;
            return true;
        }

        // Committed with exactly the same world files. Never trust a client-supplied sidecar.
        private byte[] CaptureNetwork()
        {
            lock (_itemGate)
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(_world.ClockMinutes);
                writer.Write(_day);
                void Save(MsgType type, byte[] body)
                {
                    writer.Write((byte)type);
                    writer.Write(body.Length);
                    writer.Write(body);
                }
                foreach (var value in _maintenance.Values) Save(MsgType.Service, value);
                foreach (var patch in _body.Values) Save(MsgType.BodyPatch, patch);
                foreach (string key in _stock.Keys) Save(MsgType.Stock,StockPayload(key));
                foreach (var door in _doors.Values) Save(MsgType.Interaction, door);
                foreach (var item in _products.Values)
                    using (var w = new PacketWriter())
                    {
                        item.Write(w);
                        Save(MsgType.Product, w.ToRawArray());
                    }
                foreach (var state in _settled.Values) Save(state.Type,state.Body);
                foreach (var vehicle in _parked.Values) Save(MsgType.Parking, vehicle.SerializePayload());
                foreach (var cargo in _cargo.Values) Save(MsgType.Cargo, EncodeCargo(cargo));
                return stream.ToArray();
            }
        }

        private void RestoreNetwork()
        {
            try
            {
                byte[] data = _saves.ReadNetworkState();
                if (data == null) return;
                using var stream = new MemoryStream(data);
                using var reader = new BinaryReader(stream);
                float clock = reader.ReadSingle();
                byte day = reader.ReadByte();
                if (!(clock >= 0 && clock < 1440) || day > 7) throw new InvalidDataException();
                while (stream.Position < stream.Length)
                {
                    var type = (MsgType)reader.ReadByte();
                    int size = reader.ReadInt32();
                    if (size <= 0 || size > 4096 || size > stream.Length-stream.Position) throw new InvalidDataException();
                    var body = reader.ReadBytes(size);
                    using var r = new PacketReader(body,0,size);
                    if (type == MsgType.Parking)
                    {
                        if (size != 60 && size != 69) throw new InvalidDataException();
                        var state = VehicleNetState.Deserialize(r);
                        if (state.Vehicle >= (byte)VehicleId.Count || !ValidVehicle(state)) throw new InvalidDataException();
                        _parked[state.Vehicle] = AtRest(state);
                    }
                    else if (type == MsgType.Cargo)
                    {
                        var cargo = CargoState.Read(r);
                        if (cargo == null || _cargo.Count >= MaxSettledItems) throw new InvalidDataException();
                        _cargo[cargo.Key] = cargo;
                    }
                    else if (type == MsgType.Product)
                    {
                        var product=ProductState.Read(r);
                        if (product == null || product.Kind.Length == 0) throw new InvalidDataException();
                        _products[product.Key]=product;
                    }
                    else if (type == MsgType.Service || type == MsgType.BodyPatch)
                    {
                        if (!StoreMaintenance(type, r, null)) throw new InvalidDataException();
                    }
                    else if (type == MsgType.Stock)
                    {
                        string key=r.ReadString();
                        _stock[key]=r.ReadInt32();
                    }
                    else if (type == MsgType.Interaction)
                    {
                        var door=InteractionState.Read(r);
                        if (door == null) throw new InvalidDataException();
                        _doors[door.Key]=body;
                    }
                    else if (type == MsgType.ItemTransform || type == MsgType.ItemRelease)
                        RememberItem(r.ReadString(),type,body);
                    else throw new InvalidDataException();
                }
                _world.ClockMinutes=clock;
                _day=day;
            }
            catch (Exception e)
            {
                _cargo.Clear(); _parked.Clear(); _doors.Clear(); _products.Clear(); _settled.Clear(); _stock.Clear(); _maintenance.Clear(); _body.Clear();
                Log.Warn("Не прочитан сетевой снимок: "+e.Message);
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
            _world.SetVitals(player, VitalsState.Deserialize(r));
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
            if (!float.IsFinite(minutes) || minutes < 0 || minutes >= 1440) return;
            if (r.Remaining > 0)
            {
                byte day = r.ReadByte();
                if (day >= 1 && day <= 7) _day = day;
                if (r.Remaining==21)
                {
                    var weather=WeatherState.Read(r);
                    if (weather!=null) _weather=weather;
                }
            }
            _world.ClockMinutes = minutes;
            Broadcast((byte)MsgType.Clock, ClockPayload(minutes), -1);
        }

        private volatile byte _day;
        private volatile WeatherState _weather;
        private byte[] ClockPayload(float minutes)
        {
            using (var w = new PacketWriter()) { w.WriteSingle(minutes).WriteByte(_day); _weather?.Write(w); return w.ToRawArray(); }
        }

        private void OnSleepRequest(ClientSession session)
        {
            var player = PlayerOf(session);
            if (player == null) return;
            if (player.Dead) return;
            _world.SetSleeping(player, true);
            Log.Info(string.Format("Игрок {0} лёг спать.", player.Name));
            TryMorning();
        }

        /// <summary>Все онлайн спят → утро. Вызывается и при уходе игрока: иначе утро не наступит,
        /// если последний бодрствующий просто вышел.</summary>
        private void TryMorning()
        {
            // Утро. MSC: сон длится до ~07:00 следующего дня.
            if (!_world.TryWakeIfAllSleeping(7f * 60f)) return;
            if (_day != 0) _day = (byte)(_day % 7 + 1);
            Broadcast((byte)MsgType.WakeUp, ClockPayload(_world.ClockMinutes), -1);
            Log.Info("Все спят — наступило утро (07:00).");
        }

        private void OnDeath(ClientSession session, PacketReader r)
        {
            var player = PlayerOf(session);
            if (player == null) return;
            SetDeath(player, r.ReadBool());
        }

        private static byte[] DeathPayload(ServerPlayer player)
        {
            using var w = new PacketWriter();
            return w.WriteInt32(player.Id).WriteBool(player.Dead).ToRawArray();
        }

        private void SetDeath(ServerPlayer player, bool dead)
        {
            lock (_itemGate)
            {
                var released = _world.SetDead(player, dead);
                if (released == null) return;
                Log.Info(string.Format("Игрок {0} {1}.", player.Name, dead ? "умер" : "ожил"));
                BroadcastReleased(released);
                Broadcast((byte)MsgType.Death, DeathPayload(player), -1);
                if (dead) TryMorning();
            }
        }

        private void OnRespawn(ClientSession session)
        {
            var player = PlayerOf(session);
            if (player == null) return;
            SetDeath(player, false);
        }

        private void OnEnterVehicle(ClientSession session, PacketReader r)
        {
            var player = PlayerOf(session);
            if (player == null) return;
            int vehicleId = r.ReadInt32();
            var seat = (SeatKind)r.ReadByte();

            int owner = _world.GetVehicleOwner(vehicleId);
            bool ok = !player.Dead && _world.TrySetVehicleOwner(vehicleId, player.Id, seat, out owner);
            if (ok && seat == SeatKind.Driver)
            {
                _motion.Remove(vehicleId);
                _lastShared.Remove(vehicleId);
            }
            using (var w = new PacketWriter())
            {
                w.WriteInt32(vehicleId);
                w.WriteInt32(owner);
                w.WriteByte((byte)seat).WriteBool(ok);
                // Подтверждение тому, кто сел (при отказе — кто на самом деле владеет)
                session.Send((byte)MsgType.EnterVehicle, w.ToRawArray());
                // Остальным — только успешная посадка; отказ им ничего не меняет
                if (ok && seat == SeatKind.Driver) Broadcast((byte)MsgType.EnterVehicle, w.ToRawArray(), player.Id);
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
                if (r.Remaining == 60 || r.Remaining == 69)
                {
                    var state = VehicleNetState.Deserialize(r);
                    if (state.Vehicle == vehicleId && ValidVehicle(state))
                    {
                        _parked[vehicleId] = AtRest(state);
                        if (NearlyStopped(state.Velocity) && NearlyStopped(state.AngularVelocity))
                            state.WriteTo(w);
                    }
                }
                Broadcast((byte)MsgType.ExitVehicle, w.ToRawArray(), -1);
            }
        }

        private void OnItemClaim(ClientSession session, PacketReader r)
        {
            var player = PlayerOf(session);
            if (player == null) return;
            string key = r.ReadString();
            bool ok = !player.Dead && key.Length <= 512 && !_consumed.Contains(key) && _world.TryClaimItem(key, player.Id);
            using (var w = new PacketWriter())
            {
                w.WriteString(key);
                if (ok) { _cargo.Remove(key); _carrySequence.Remove(key); }
                w.WriteBool(ok);
                session.Send((byte)MsgType.ItemClaim, w.ToRawArray());
            }
            // Остальные должны знать держателя, иначе оба клиента двигают один предмет.
            if (ok) Broadcast((byte)MsgType.ItemHeld, ItemHeldPayload(key, player.Id), player.Id);
        }

        private static byte[] ItemHeldPayload(string key, int playerId)
        {
            using (var w = new PacketWriter())
            {
                w.WriteString(key);
                w.WriteInt32(playerId);
                return w.ToRawArray();
            }
        }

        private static bool ReadPose(PacketReader r, out NetVector3 p, out NetQuaternion q)
        {
            p = new NetVector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            q = new NetQuaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            return ValidPosition(p) && InteractionState.Valid(q);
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
                // Always release the holder. A bad final pose must not poison
                // the physics simulation or supersede the last good snapshot.
                bool hasPose = false;
                if (r.Remaining == 28 && ReadPose(r, out var p, out var q))
                {
                    w.WriteSingle(p.X).WriteSingle(p.Y).WriteSingle(p.Z);
                    w.WriteSingle(q.X).WriteSingle(q.Y).WriteSingle(q.Z).WriteSingle(q.W);
                    hasPose = true;
                }
                var body = w.ToRawArray();
                _carrySequence.Remove(key);
                if (hasPose) body = RememberLoosePose(key, body);
                Broadcast((byte)MsgType.ItemRelease, body, player.Id);
            }
        }

        private void OnItemTransform(ClientSession session, PacketReader r)
        {
            var player = PlayerOf(session);
            if (player == null) return;
            if (r.Remaining > 4096) return;
            var body = GetRemaining(r);
            using (var kr = new PacketReader(body, 0, body.Length))
            {
                var key = kr.ReadString();
                if (!_world.IsItemHolder(key, player.Id) || kr.Remaining < 28) return;
                if (!ReadPose(kr, out _, out _)) return;
                if (kr.Remaining > 0)
                {
                    if (kr.Remaining < 3 || kr.ReadByte() != 1 || kr.ReadByte() > 2) return;
                    int count = kr.ReadByte();
                    if (count > 64 || kr.Remaining != count) return;
                    for (int i = 0; i < count; i++) if (kr.ReadByte() > 32) return;
                    RememberItem(key, MsgType.ItemTransform, body);
                }
            }
            Broadcast((byte)MsgType.ItemTransform, body, player.Id);
        }

        private void OnNpcBatch(ClientSession session, PacketReader r)
        {
            var player = PlayerOf(session);
            if (player == null || player.Id != _world.NpcAuthorityId) return;
            if (r.Remaining < 1 || r.Remaining > 1+33*64) return;
            var body=GetRemaining(r);
            using var batch=new PacketReader(body,0,body.Length);
            int count=batch.ReadByte();
            if (batch.Remaining!=33*count) return;
            for(int i=0;i<count;i++)
            {
                if (batch.ReadByte()>=64) return;
                for(int k=0;k<8;k++) if (!float.IsFinite(batch.ReadSingle())) return;
            }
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

        // ==================== UDP ====================

        // An empty reply lets a solo player verify both UDP directions.
        // No token or endpoint is returned. Older v4 clients ignore 5-byte frames.
        private static readonly byte[] BindAck = { 0, 0, 0, 0, (byte)MsgType.UdpBind };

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
                        var player = _world.FindByToken(token);
                        if (player != null)
                        {
                            if (!ep.Equals(player.UdpEndPoint))
                            {
                                player.UdpEndPoint = ep;
                                Log.Info(string.Format("UDP привязан для игрока {0} ({1}).", player.Id, ep));
                            }
                            _udp.Send(BindAck, BindAck.Length, ep);
                        }
                        continue;
                    }

                    var owner = _world.FindByToken(token);
                    if (owner == null || owner.UdpEndPoint == null || !owner.UdpEndPoint.Equals(ep)) continue;

                    switch (type)
                    {
                        case MsgType.UdpPlayerState:
                            if (data.Length != 41 && data.Length != 46) break;
                            using (var sr = new PacketReader(data, 5, data.Length - 5))
                            {
                                var s = PlayerNetState.Deserialize(sr);
                                if (ValidSample(s))
                                {
                                    _world.RememberPosition(owner, s);
                                    RelayUdp(owner, type, data);
                                }
                            }
                            break;
                        case MsgType.UdpTowed:
                        case MsgType.UdpVehicleState:
                            // Состояние техники принимаем только от её владельца:
                            // запоздалые пакеты прошлого водителя дёргали машину.
                            if (data.Length != 65 && data.Length != 74) break;
                            if (type == MsgType.UdpVehicleState && _world.GetVehicleOwner(data[5]) != owner.Id) break;
                            using (var vr = new PacketReader(data, 5, data.Length - 5))
                            {
                                var s = VehicleNetState.Deserialize(vr);
                                if (ValidVehicle(s) && RecordMotion(owner.Id, s, type == MsgType.UdpTowed))
                                    RelayUdp(owner,type,data);
                            }
                            break;
                        case MsgType.UdpItemState:
                            using (var kr = new PacketReader(data, 5, data.Length - 5))
                            {
                                string key = kr.ReadString();
                                if ((kr.Remaining != 28 && kr.Remaining != 30) || !_world.IsItemHolder(key, owner.Id)) break;
                                var pos = new NetVector3(kr.ReadSingle(), kr.ReadSingle(), kr.ReadSingle());
                                var rot = new NetQuaternion(kr.ReadSingle(), kr.ReadSingle(), kr.ReadSingle(), kr.ReadSingle());
                                if (!ValidPosition(pos) || !InteractionState.Valid(rot)) break;
                                int seq = kr.Remaining == 2 ? kr.ReadUInt16() : -1;
                                if (RecordCarry(owner.Id, key, seq, data)) RelayUdp(owner, type, data);
                            }
                            break;
                    }
                }
                catch (ObjectDisposedException) { break; }
                catch (SocketException e)
                {
                    // Один ICMP-ответ от ушедшего клиента не должен убивать UDP для всех.
                    if (!_running) break;
                    Log.Warn("UdpLoop: " + e.SocketErrorCode);
                }
                catch (Exception e)
                {
                    if (_running) Log.Warn("UdpLoop: " + e.Message);
                }
            }
        }

        private static bool NearlyStopped(NetVector3 v) => v.X*v.X + v.Y*v.Y + v.Z*v.Z < .25f;

        private static bool ValidVehicle(VehicleNetState s) =>
            ValidPosition(s.Position) && InteractionState.Valid(s.Rotation) &&
            ValidPosition(s.Velocity) && ValidPosition(s.AngularVelocity) &&
            float.IsFinite(s.Fuel) && Math.Abs(s.Steering) <= 1 && s.Rpm >= 0 && s.Rpm <= 30000;

        private static bool ValidPosition(NetVector3 p) =>
            Math.Abs(p.X) < 10000 && Math.Abs(p.Y) < 10000 && Math.Abs(p.Z) < 10000;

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

        // ==================== утилиты ====================

        private ServerPlayer PlayerOf(ClientSession session)
        {
            return session.HasPlayer ? _world.GetPlayer(session.PlayerId) : null;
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
            var released = _world.RemovePlayer(playerId);
            Checkpoint(true);
            lock (_itemGate)
                if (_world.PlayerCount == 0) { _ignition.Clear(); _tow = TowLink.Empty; }
            lock (_uploadGate) _uploads.Remove(playerId);
            using (var w = new PacketWriter())
            {
                w.WriteInt32(playerId);
                w.WriteInt32(_world.ClockAuthorityId);
                w.WriteInt32(_world.NpcAuthorityId);
                Broadcast((byte)MsgType.PlayerLeft, w.ToRawArray(), -1);
            }
            BroadcastReleased(released, playerId);
            TryMorning();
        }

        private void BroadcastReleased(ReleasedObjects released, int playerId = -1)
        {
            lock (_itemGate)
            {
                foreach (int vid in released.Vehicles)
                    if (_world.GetVehicleOwner(vid) < 0)
                    {
                        if (playerId >= 0 && _parked.TryGetValue(vid, out var state))
                        {
                            using var parked = new PacketWriter();
                            parked.WriteInt32(vid).WriteInt32(playerId);
                            state.WriteTo(parked);
                            Broadcast((byte)MsgType.ExitVehicle, parked.ToRawArray(), -1);
                            ShareCargo(vid, -1);
                        }
                        Broadcast((byte)MsgType.VehicleOwnership, VehicleOwnerPayload(vid, -1), -1);
                    }
                foreach (string key in released.Items)
                    if (!_world.HasItemHolder(key))
                    {
                        _carrySequence.Remove(key);
                        Broadcast((byte)MsgType.ItemHeld, ItemHeldPayload(key, -1), -1);
                    }
            }
        }

        public void OnSessionClosed(ClientSession session)
        {
            // Сессия без игрока (отвалилась до Hello) — ничего не надо.
        }
    }
}
