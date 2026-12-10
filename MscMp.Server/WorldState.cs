using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using MscMp.Shared;

namespace MscMp.Server
{
    /// <summary>Игрок на сервере.</summary>
    public sealed class ServerPlayer
    {
        public int Id;
        public string Name = string.Empty;
        public int Slot;                    // 0,1,... — определяет «свою» сатсуму и т.п.
        public float Wallet;                // раздельный кошелёк
        public bool WalletKnown;            // кошелёк восстановлен из сохранённого профиля
        public VitalsState Vitals;          // раздельные виталсы (сервер — источник истины)
        public bool Sleeping;
        public bool Dead;
        public bool SaveUploaded;           // залил актуальный сейв при выходе
        public uint UdpToken;               // токен привязки UDP
        public System.Net.IPEndPoint UdpEndPoint;
        public ClientSession Session;       // null = только что отвалился

        public bool IsConnected { get { var s = Session; return s != null && s.IsAlive; } }
    }

    /// <summary>Что освободилось после ухода игрока — надо разослать остальным.</summary>
    public sealed class ReleasedObjects
    {
        public readonly List<int> Vehicles = new List<int>();
        public readonly List<string> Items = new List<string>();
    }

    /// <summary>
    /// Авторитетное состояние мира на сервере. Сервер — единственный источник истины
    /// для: часов, кошельков, виталсов, владения техникой, порядка сейва.
    /// Трансформы техники/игроков — relay с владельца на остальных.
    /// Профили игроков (кошелёк, слот) хранятся по имени и переживают переподключение
    /// и рестарт сервера.
    /// </summary>
    public sealed class WorldState
    {
        private readonly ServerOptions _options;
        private readonly object _gate = new object();
        private readonly List<ServerPlayer> _players = new List<ServerPlayer>();
        private int _nextPlayerId = 1;

        private sealed class Profile
        {
            public float Wallet { get; set; }
            public int Slot { get; set; } = -1;
        }

        private readonly Dictionary<string, Profile> _profiles =
            new Dictionary<string, Profile>(StringComparer.OrdinalIgnoreCase);
        private readonly string _profilesPath;

        private float _clockMinutes;
        /// <summary>Время суток в минутах (0..1440).</summary>
        public float ClockMinutes
        {
            get { lock (_gate) return _clockMinutes; }
            set { lock (_gate) _clockMinutes = value; }
        }
        /// <summary>Кто продвигает часы (обычно первый вошедший).</summary>
        public int ClockAuthorityId = -1;
        /// <summary>Кто симулирует NPC для остальных.</summary>
        public int NpcAuthorityId = -1;
        /// <summary>Кто владеет состоянием техники (vehicleId -> playerId), -1 = никто. Доступ только под блокировкой.</summary>
        private readonly Dictionary<int, int> _vehicleOwners = new Dictionary<int, int>();
        /// <summary>Кто держит предмет (itemKey -> playerId).</summary>
        private readonly Dictionary<string, int> _itemHolders = new Dictionary<string, int>();

        public WorldState(ServerOptions options)
        {
            _options = options;
            _clockMinutes = options.StartClockMinutes;
            for (int i = 0; i < (int)VehicleId.Count; i++)
                _vehicleOwners[i] = -1;

            _profilesPath = Path.Combine(options.DataDir, options.WorldName + ".players.json");
            LoadProfiles();
        }

        public int PlayerCount
        {
            get { lock (_gate) return _players.Count(p => p.IsConnected); }
        }

        public List<ServerPlayer> Snapshot()
        {
            lock (_gate) return _players.ToList();
        }

        public ServerPlayer GetPlayer(int id)
        {
            lock (_gate) return _players.FirstOrDefault(p => p.Id == id);
        }

        public List<KeyValuePair<int, int>> SnapshotVehicleOwners()
        {
            lock (_gate) return _vehicleOwners.Where(kv => kv.Value >= 0).ToList();
        }

        public int GetVehicleOwner(int vehicleId)
        {
            lock (_gate)
            {
                int cur;
                return _vehicleOwners.TryGetValue(vehicleId, out cur) ? cur : -1;
            }
        }

        /// <summary>Добавить игрока. null + reason — отказ (сервер полон, имя занято).</summary>
        public ServerPlayer AddPlayer(string name, ClientSession session, out string reason)
        {
            reason = null;
            name = string.IsNullOrEmpty(name) ? "Player" : name.Trim();
            if (name.Length > 32) name = name.Substring(0, 32);
            lock (_gate)
            {
                int usedSlots = _players.Count(p => p.IsConnected);
                if (usedSlots >= _options.MaxPlayers) { reason = "Сервер полон."; return null; }
                if (_players.Any(p => p.IsConnected && string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
                {
                    reason = "Игрок с именем '" + name + "' уже на сервере.";
                    return null;
                }

                Profile profile;
                bool known = _profiles.TryGetValue(name, out profile);
                int slot = -1;
                if (known && profile.Slot >= 0 && profile.Slot < _options.MaxPlayers
                    && !_players.Any(p => p.IsConnected && p.Slot == profile.Slot))
                    slot = profile.Slot;
                if (slot < 0)
                    slot = Enumerable.Range(0, _options.MaxPlayers).First(s => !_players.Any(p => p.IsConnected && p.Slot == s));

                var player = new ServerPlayer
                {
                    Id = _nextPlayerId++,
                    Name = name,
                    Slot = slot,
                    Wallet = known ? profile.Wallet : 0f,
                    WalletKnown = known,
                    Session = session,
                    UdpToken = (uint)System.Security.Cryptography.RandomNumberGenerator.GetInt32(1, int.MaxValue),
                };
                _players.Add(player);
                RememberProfile(player);

                if (ClockAuthorityId < 0) ClockAuthorityId = player.Id;
                if (NpcAuthorityId < 0) NpcAuthorityId = player.Id;

                Log.Info(string.Format("Игрок '{0}' (id={1}, slot={2}{3}) вошёл. Всего: {4}.",
                    player.Name, player.Id, player.Slot, known ? ", профиль восстановлен" : "", usedSlots + 1));
                return player;
            }
        }

        /// <summary>Убрать игрока и вернуть освобождённые им объекты.</summary>
        public ReleasedObjects RemovePlayer(int id)
        {
            var released = new ReleasedObjects();
            lock (_gate)
            {
                var p = _players.FirstOrDefault(x => x.Id == id);
                if (p == null) return released;
                RememberProfile(p);
                p.Session = null;
                _players.Remove(p); // запись больше не нужна: профиль хранится по имени

                foreach (var kv in _vehicleOwners.Where(kv => kv.Value == id).ToList())
                {
                    _vehicleOwners[kv.Key] = -1;
                    released.Vehicles.Add(kv.Key);
                }
                foreach (var kv in _itemHolders.Where(kv => kv.Value == id).ToList())
                {
                    _itemHolders.Remove(kv.Key);
                    released.Items.Add(kv.Key);
                }

                if (ClockAuthorityId == id) ClockAuthorityId = _players.FirstOrDefault(q => q.IsConnected)?.Id ?? -1;
                if (NpcAuthorityId == id) NpcAuthorityId = _players.FirstOrDefault(q => q.IsConnected)?.Id ?? -1;
            }
            return released;
        }

        public bool TrySetVehicleOwner(int vehicleId, int playerId, SeatKind seat, out int owner)
        {
            lock (_gate)
            {
                owner = -1;
                if (vehicleId < 0 || vehicleId >= (int)VehicleId.Count) return false;
                int cur = _vehicleOwners[vehicleId];
                owner = cur;
                if (seat == SeatKind.Driver && (cur == -1 || cur == playerId))
                {
                    _vehicleOwners[vehicleId] = playerId;
                    owner = playerId;
                    return true;
                }
                // Пассажир не отбирает владение у водителя
                return cur == playerId;
            }
        }

        public bool ReleaseVehicle(int vehicleId, int playerId)
        {
            lock (_gate)
            {
                if (!(_vehicleOwners.TryGetValue(vehicleId, out int cur) && cur == playerId)) return false;
                _vehicleOwners[vehicleId] = -1;
                return true;
            }
        }

        public bool TryClaimItem(string itemKey, int playerId)
        {
            lock (_gate)
            {
                if (string.IsNullOrEmpty(itemKey)) return false;
                int cur;
                if (_itemHolders.TryGetValue(itemKey, out cur))
                    return cur == playerId; // занят другим — отказ
                _itemHolders[itemKey] = playerId;
                return true;
            }
        }

        public bool ReleaseItem(string itemKey, int playerId)
        {
            lock (_gate)
            {
                if (!(_itemHolders.TryGetValue(itemKey, out int cur) && cur == playerId)) return false;
                _itemHolders.Remove(itemKey);
                return true;
            }
        }

        public bool IsItemHolder(string itemKey, int playerId)
        {
            lock (_gate)
            {
                int cur;
                return _itemHolders.TryGetValue(itemKey, out cur) && cur == playerId;
            }
        }

        public void SetSleeping(ServerPlayer p, bool sleeping) { lock (_gate) p.Sleeping = sleeping; }
        public void SetDead(ServerPlayer p, bool dead) { lock (_gate) p.Dead = dead; }

        /// <summary>Если все онлайн-игроки спят — будим всех и возвращаем true (атомарно).</summary>
        public bool TryWakeIfAllSleeping(float morningMinutes)
        {
            lock (_gate)
            {
                var online = _players.Where(p => p.IsConnected && !p.Dead).ToList();
                if (online.Count == 0 || !online.All(p => p.Sleeping)) return false;
                foreach (var p in _players) p.Sleeping = false;
                _clockMinutes = morningMinutes;
                return true;
            }
        }

        /// <summary>Дельта денег засчитывается ТОЛЬКО кошельку указанного игрока.</summary>
        public void ApplyWalletDelta(int playerId, float delta)
        {
            if (float.IsNaN(delta) || float.IsInfinity(delta) || Math.Abs(delta) > 1000000f)
            {
                Log.Info(string.Format("[wallet] Игрок id={0}: отклонена недопустимая дельта {1}", playerId, delta));
                return;
            }
            lock (_gate)
            {
                var p = _players.FirstOrDefault(x => x.Id == playerId);
                if (p == null) return;
                p.Wallet = Math.Max(0f, p.Wallet + delta);
                p.WalletKnown = true;
                RememberProfile(p);
            }
        }

        // ---------- профили ----------

        private void RememberProfile(ServerPlayer p)
        {
            _profiles[p.Name] = new Profile { Wallet = p.Wallet, Slot = p.Slot };
            SaveProfiles();
        }

        private void LoadProfiles()
        {
            try
            {
                if (!File.Exists(_profilesPath)) return;
                var data = JsonSerializer.Deserialize<Dictionary<string, Profile>>(File.ReadAllText(_profilesPath));
                if (data == null) return;
                foreach (var kv in data) _profiles[kv.Key] = kv.Value;
                Log.Info("Профили игроков загружены: " + _profiles.Count);
            }
            catch (Exception e)
            {
                Log.Warn("Не удалось прочитать профили игроков: " + e.Message);
            }
        }

        private void SaveProfiles()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_profilesPath)));
                string tmp = _profilesPath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(_profiles));
                File.Move(tmp, _profilesPath, true);
            }
            catch (Exception e)
            {
                Log.Warn("Не удалось сохранить профили игроков: " + e.Message);
            }
        }
    }
}
