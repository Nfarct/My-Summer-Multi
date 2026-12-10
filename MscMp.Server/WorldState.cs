using System;
using System.Collections.Generic;
using System.Linq;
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
        public VitalsState Vitals;          // раздельные виталсы (сервер — источник истины)
        public bool Sleeping;
        public bool Dead;
        public bool SaveUploaded;           // залил актуальный сейв при выходе
        public uint UdpToken;               // токен привязки UDP
        public System.Net.IPEndPoint UdpEndPoint;
        public ClientSession Session;       // null = только что отвалился

        public bool IsConnected { get { return Session != null && Session.IsAlive; } }
    }

    /// <summary>
    /// Авторитетное состояние мира на сервере. Сервер — единственный источник истины
    /// для: часов, кошельков, виталсов, владения техникой, порядка сейва.
    /// Трансформы техники/игроков — relay с владельца на остальных (детерминированный
    /// поток через сервер, в отличие от OSC/SummerSync, где мир живёт в игре хоста).
    /// </summary>
    public sealed class WorldState
    {
        private readonly ServerOptions _options;
        private readonly object _gate = new object();
        private readonly List<ServerPlayer> _players = new List<ServerPlayer>();
        private int _nextPlayerId = 1;

        /// <summary>Время суток в минутах (0..1440).</summary>
        public float ClockMinutes;
        /// <summary>Кто продвигает часы (обычно первый вошедший).</summary>
        public int ClockAuthorityId = -1;
        /// <summary>Кто симулирует NPC для остальных.</summary>
        public int NpcAuthorityId = -1;
        /// <summary>Кто владеет состоянием техники (vehicleId -> playerId), -1 = никто.</summary>
        public readonly Dictionary<int, int> VehicleOwners = new Dictionary<int, int>();
        /// <summary>Кто держит предмет (itemKey -> playerId).</summary>
        public readonly Dictionary<string, int> ItemHolders = new Dictionary<string, int>();

        public WorldState(ServerOptions options)
        {
            _options = options;
            ClockMinutes = options.StartClockMinutes;
            for (int i = 0; i < (int)VehicleId.Count; i++)
                VehicleOwners[i] = -1;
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

        public ServerPlayer AddPlayer(string name, ClientSession session)
        {
            lock (_gate)
            {
                int usedSlots = _players.Count(p => p.IsConnected);
                if (usedSlots >= _options.MaxPlayers) return null;

                var player = new ServerPlayer
                {
                    Id = _nextPlayerId++,
                    Name = string.IsNullOrEmpty(name) ? "Player" : name,
                    Slot = Enumerable.Range(0, _options.MaxPlayers).First(slot => !_players.Any(p => p.IsConnected && p.Slot == slot)),
                    Wallet = 0f,
                    Session = session,
                    UdpToken = (uint)System.Security.Cryptography.RandomNumberGenerator.GetInt32(1, int.MaxValue),
                };
                _players.Add(player);

                if (ClockAuthorityId < 0) ClockAuthorityId = player.Id;
                if (NpcAuthorityId < 0) NpcAuthorityId = player.Id;

                Log.Info(string.Format("Игрок '{0}' (id={1}, slot={2}) вошёл. Всего: {3}.",
                    player.Name, player.Id, player.Slot, usedSlots + 1));
                return player;
            }
        }

        public void RemovePlayer(int id)
        {
            lock (_gate)
            {
                var p = _players.FirstOrDefault(x => x.Id == id);
                if (p == null) return;
                p.Session = null;

                foreach (var kv in VehicleOwners.Where(kv => kv.Value == id).ToList())
                    VehicleOwners[kv.Key] = -1;
                foreach (var kv in ItemHolders.Where(kv => kv.Value == id).ToList())
                    ItemHolders.Remove(kv.Key);

                if (ClockAuthorityId == id) ClockAuthorityId = _players.FirstOrDefault(q => q.IsConnected)?.Id ?? -1;
                if (NpcAuthorityId == id) NpcAuthorityId = _players.FirstOrDefault(q => q.IsConnected)?.Id ?? -1;
            }
        }

        public bool TrySetVehicleOwner(int vehicleId, int playerId, SeatKind seat)
        {
            lock (_gate)
            {
                if (vehicleId < 0 || vehicleId >= (int)VehicleId.Count) return false;
                int cur = VehicleOwners[vehicleId];
                if (seat == SeatKind.Driver && (cur == -1 || cur == playerId))
                {
                    VehicleOwners[vehicleId] = playerId;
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
                if (!(VehicleOwners.TryGetValue(vehicleId, out int cur) && cur == playerId)) return false;
                VehicleOwners[vehicleId] = -1;
                return true;
            }
        }

        public bool TryClaimItem(string itemKey, int playerId)
        {
            lock (_gate)
            {
                if (string.IsNullOrEmpty(itemKey)) return false;
                int cur;
                if (ItemHolders.TryGetValue(itemKey, out cur))
                {
                    if (cur == playerId) return true;
                    return false; // занят другим
                }
                ItemHolders[itemKey] = playerId;
                return true;
            }
        }

        public bool ReleaseItem(string itemKey, int playerId)
        {
            lock (_gate)
            {
                if (!(ItemHolders.TryGetValue(itemKey, out int cur) && cur == playerId)) return false;
                ItemHolders.Remove(itemKey);
                return true;
            }
        }

        /// <summary>Все спят -> прыгаем на утро.</summary>
        public bool CheckAllSleeping()
        {
            lock (_gate)
            {
                var online = _players.Where(p => p.IsConnected && !p.Dead).ToList();
                return online.Count > 0 && online.All(p => p.Sleeping);
            }
        }

        public void WakeEveryone()
        {
            lock (_gate)
            {
                foreach (var p in _players.Where(p => p.IsConnected))
                    p.Sleeping = false;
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
                if (p != null) p.Wallet = Math.Max(0f, p.Wallet + delta);
            }
        }
    }
}
