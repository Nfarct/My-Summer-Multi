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
        public bool VitalsKnown;
        public float[] Resume;
        public int LastPositionSequence = -1;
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
            // Legacy profiles have no marker. Preserve their balances, including a real zero.
            public bool WalletKnown { get; set; } = true;
            public float[] Vitals { get; set; }
            public float[] Resume { get; set; }
            public int Slot { get; set; } = -1;
        }

        private readonly Dictionary<string, Profile> _profiles =
            new Dictionary<string, Profile>(StringComparer.OrdinalIgnoreCase);
        private readonly string _profilesPath;
        private readonly object _profileWriter = new object();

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
        // Одно пассажирское место на машину, отдельно от водителя.
        private readonly Dictionary<int, int> _passengers = new Dictionary<int, int>();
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

        public ServerPlayer FindByToken(uint token)
        {
            lock (_gate)
            {
                foreach (var p in _players)
                    if (p.UdpToken == token && p.IsConnected) return p;
                return null;
            }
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

        public KeyValuePair<string, int>[] SnapshotItems()
        {
            lock (_gate) return _itemHolders.ToArray();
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
            ServerPlayer player;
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
                float[] v = known ? profile.Vitals : null;
                int slot = -1;
                if (known && profile.Slot >= 0 && profile.Slot < _options.MaxPlayers
                    && !_players.Any(p => p.IsConnected && p.Slot == profile.Slot))
                    slot = profile.Slot;
                if (slot < 0)
                    slot = Enumerable.Range(0, _options.MaxPlayers).First(s => !_players.Any(p => p.IsConnected && p.Slot == s));

                player = new ServerPlayer
                {
                    Id = _nextPlayerId++,
                    Name = name,
                    Slot = slot,
                    Resume = known ? profile.Resume : null,
                    Wallet = known ? profile.Wallet : 0f,
                    WalletKnown = known && profile.WalletKnown,
                    VitalsKnown = v != null && v.Length == 6,
                    Vitals = v != null && v.Length == 6 ? new VitalsState
                    {
                        Fatigue = v[0], Stress = v[1], Hunger = v[2],
                        Thirst = v[3], Urine = v[4], Dirtiness = v[5],
                    } : default,
                    Session = session,
                    UdpToken = (uint)System.Security.Cryptography.RandomNumberGenerator.GetInt32(1, int.MaxValue),
                };
                _players.Add(player);
                RememberProfile(player);

                if (ClockAuthorityId < 0) ClockAuthorityId = player.Id;
                if (NpcAuthorityId < 0) NpcAuthorityId = player.Id;

                Log.Info(string.Format("Игрок '{0}' (id={1}, slot={2}{3}) вошёл. Всего: {4}.",
                    player.Name, player.Id, player.Slot, known ? ", профиль восстановлен" : "", usedSlots + 1));
            }
            SaveProfiles();
            return player;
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

                ReleaseObjects(id, released);
                if (ClockAuthorityId == id) ClockAuthorityId = _players.FirstOrDefault(q => q.IsConnected)?.Id ?? -1;
                if (NpcAuthorityId == id) NpcAuthorityId = _players.FirstOrDefault(q => q.IsConnected)?.Id ?? -1;
            }
            SaveProfiles();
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
                if (seat == SeatKind.Driver && !_passengers.ContainsValue(playerId) &&
                    (cur == playerId || (cur == -1 && !_vehicleOwners.ContainsValue(playerId))))
                {
                    _vehicleOwners[vehicleId] = playerId;
                    owner = playerId;
                    return true;
                }
                if (seat != SeatKind.Passenger || cur < 0 || cur == playerId ||
                    _vehicleOwners.ContainsValue(playerId) || _passengers.ContainsValue(playerId) ||
                    _passengers.ContainsKey(vehicleId)) return false;
                _passengers[vehicleId] = playerId;
                return true;
            }
        }

        public bool ReleaseVehicle(int vehicleId, int playerId)
        {
            lock (_gate)
            {
                if (_passengers.TryGetValue(vehicleId, out int passenger) && passenger == playerId)
                {
                    _passengers.Remove(vehicleId);
                    return false; // no change of driver
                }
                if (!(_vehicleOwners.TryGetValue(vehicleId, out int cur) && cur == playerId)) return false;
                _passengers.Remove(vehicleId);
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

        public bool HasItemHolder(string itemKey)
        {
            lock (_gate) return _itemHolders.ContainsKey(itemKey);
        }

        public bool IsItemHolder(string itemKey, int playerId)
        {
            lock (_gate)
            {
                int cur;
                return _itemHolders.TryGetValue(itemKey, out cur) && cur == playerId;
            }
        }

        public void SetVitals(ServerPlayer player, VitalsState v)
        {
            if (!float.IsFinite(v.Fatigue) || !float.IsFinite(v.Stress) || !float.IsFinite(v.Hunger)
                || !float.IsFinite(v.Thirst) || !float.IsFinite(v.Urine) || !float.IsFinite(v.Dirtiness)) return;
            lock (_gate)
            {
                player.Vitals = v;
                player.VitalsKnown = true;
            }
        }

        internal void RememberPosition(ServerPlayer player, PlayerNetState state)
        {
            lock (_gate)
            {
                if (player.Dead || !_players.Contains(player) ||
                    (state.Flags & PlayerFlags.Dead) != 0 ||
                    (player.LastPositionSequence >= 0 && (short)(state.Sequence - player.LastPositionSequence) <= 0)) return;
                player.LastPositionSequence = state.Sequence;
                var p = state.Position;
                var q = state.Rotation;
                if (p.Y < -100 || p.Y > 1000 || (p.X == 0 && p.Y == 0 && p.Z == 0)) return;
                player.Resume = new[] { p.X, p.Y, p.Z, q.X, q.Y, q.Z, q.W, (float)state.Seat };
            }
        }

        internal void CheckpointProfiles()
        {
            lock (_gate)
                foreach (var player in _players) RememberProfile(player);
            SaveProfiles();
        }

        public void SetSleeping(ServerPlayer p, bool sleeping) { lock (_gate) p.Sleeping = sleeping; }
        // The player keeps their session and profile when dying, but must
        // relinquish the same seats and objects as on disconnect.
        private void ReleaseObjects(int id, ReleasedObjects released)
        {
            foreach (var kv in _vehicleOwners.Where(kv => kv.Value == id).ToList())
            {
                _vehicleOwners[kv.Key] = -1;
                _passengers.Remove(kv.Key);
                released.Vehicles.Add(kv.Key);
            }
            foreach (var kv in _passengers.Where(kv => kv.Value == id).ToList())
                _passengers.Remove(kv.Key);
            foreach (var kv in _itemHolders.Where(kv => kv.Value == id).ToList())
            {
                _itemHolders.Remove(kv.Key);
                released.Items.Add(kv.Key);
            }
        }

        public ReleasedObjects SetDead(ServerPlayer player, bool dead)
        {
            lock (_gate)
            {
                if (player.Dead == dead || !_players.Contains(player)) return null;
                player.Dead = dead;
                if (dead) player.Resume = null;
                player.Sleeping = false;
                var released = new ReleasedObjects();
                if (dead) ReleaseObjects(player.Id, released);
                return released;
            }
        }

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
            SaveProfiles();
        }

        // ---------- профили ----------

        private void RememberProfile(ServerPlayer p)
        {
            var v = p.Vitals;
            _profiles[p.Name] = new Profile
            {
                Resume = p.Resume, Wallet = p.Wallet, WalletKnown = p.WalletKnown, Slot = p.Slot,
                Vitals = p.VitalsKnown ? new[] { v.Fatigue, v.Stress, v.Hunger, v.Thirst, v.Urine, v.Dirtiness } : null,
            };
        }

        private void LoadProfiles()
        {
            try
            {
                if (!File.Exists(_profilesPath)) return;
                var data = JsonSerializer.Deserialize<Dictionary<string, Profile>>(File.ReadAllText(_profilesPath));
                if (data == null) return;
                foreach (var kv in data) if (kv.Value != null) _profiles[kv.Key] = kv.Value;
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
                // Serialize writers, taking the latest immutable profile values under the world lock.
                lock (_profileWriter)
                {
                    Dictionary<string, Profile> snapshot;
                    lock (_gate) snapshot = new Dictionary<string, Profile>(_profiles);
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_profilesPath)));
                    string tmp = _profilesPath + ".tmp";
                    File.WriteAllText(tmp, JsonSerializer.Serialize(snapshot));
                    File.Move(tmp, _profilesPath, true);
                }
            }
            catch (Exception e)
            {
                Log.Warn("Не удалось сохранить профили игроков: " + e.Message);
            }
        }
    }
}
