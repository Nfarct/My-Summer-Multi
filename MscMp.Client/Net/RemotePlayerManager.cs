using System;
using System.Collections.Generic;
using UnityEngine;
using MscMp.Shared;

namespace MscMp.Client.Game
{
    /// <summary>Управляет аватарами удалённых игроков и их состояниями.</summary>
    public sealed class RemotePlayerManager
    {
        private sealed class RemotePlayer
        {
            public int Id;
            public string Name;
            public GameObject Avatar;
            public Animator Animator;
            public readonly List<PlayerNetState> Buffer = new List<PlayerNetState>();
            public VitalsState Vitals;
            public bool Dead;
            public int VehicleId = -1;
        }

        private readonly Dictionary<int, RemotePlayer> _players = new Dictionary<int, RemotePlayer>();
        private readonly Dictionary<int, int> _vehicleDriver = new Dictionary<int, int>(); // vehicle -> playerId

        public int Count { get { return _players.Count; } }

        public void Reset()
        {
            foreach (var p in _players.Values)
                if (p.Avatar != null) UnityEngine.Object.Destroy(p.Avatar);
            _players.Clear();
            _vehicleDriver.Clear();
        }

        public void AddPlayer(int id, string name)
        {
            if (_players.ContainsKey(id)) return;
            var avatar = CreateAvatar(name);
            var rp = new RemotePlayer { Id = id, Name = name, Avatar = avatar };
            if (avatar != null)
            {
                var r = avatar.GetComponent<RemotePlayerRef>();
                if (r != null) rp.Animator = r.Animator;
            }
            _players[id] = rp;
        }

        public void RemovePlayer(int id)
        {
            RemotePlayer p;
            if (!_players.TryGetValue(id, out p)) return;
            if (p.Avatar != null) UnityEngine.Object.Destroy(p.Avatar);
            foreach (var kv in new Dictionary<int, int>(_vehicleDriver))
                if (kv.Value == id) _vehicleDriver.Remove(kv.Key);
            _players.Remove(id);
        }

        public bool IsVehicleDrivenByRemote(int vehicleId)
        {
            int driver;
            return _vehicleDriver.TryGetValue(vehicleId, out driver) && _players.ContainsKey(driver);
        }

        public void NotifyEnterVehicle(int playerId, int vehicleId)
        {
            if (vehicleId < 0) { /* выход */ NotifyExitVehicle(playerId, -1); return; }
            _vehicleDriver[vehicleId] = playerId;
            RemotePlayer p;
            if (_players.TryGetValue(playerId, out p)) p.VehicleId = vehicleId;
        }

        public void NotifyExitVehicle(int playerId, int vehicleId)
        {
            foreach (var kv in new Dictionary<int, int>(_vehicleDriver))
                if (kv.Value == playerId) _vehicleDriver.Remove(kv.Key);
            RemotePlayer p;
            if (_players.TryGetValue(playerId, out p)) p.VehicleId = -1;
        }

        public void HandleState(int playerId, PlayerNetState state)
        {
            RemotePlayer p;
            if (!_players.TryGetValue(playerId, out p) || p.Avatar == null) return;

            p.Buffer.Add(state);
            if (p.Buffer.Count > 20) p.Buffer.RemoveAt(0);
        }

        public void HandleVitals(int playerId, VitalsState vitals)
        {
            RemotePlayer p;
            if (_players.TryGetValue(playerId, out p)) p.Vitals = vitals;
        }

        public void HandleDeath(int playerId, bool dead)
        {
            RemotePlayer p;
            if (!_players.TryGetValue(playerId, out p)) return;
            p.Dead = dead;
            if (p.Avatar != null) p.Avatar.SetActive(!dead); // труп спрятан (рагдолл — аудит TODO)
        }

        public void Update(float dt)
        {
            float renderTime = Time.time - 0.1f;
            foreach (var p in _players.Values)
            {
                if (p.Avatar == null) continue;

                // едет в технике — прячем аватар (игрок «внутри»), позицию не трогаем
                if (p.VehicleId >= 0)
                {
                    p.Avatar.SetActive(false);
                    continue;
                }
                p.Avatar.SetActive(!p.Dead);

                var snap = Sample(p.Buffer, renderTime);
                if (!snap.HasValue) continue;

                var s = snap.Value;
                p.Avatar.transform.position = new Vector3(s.Position.X, s.Position.Y, s.Position.Z);
                p.Avatar.transform.rotation = new Quaternion(s.Rotation.X, s.Rotation.Y, s.Rotation.Z, s.Rotation.W);

                if (p.Animator != null)
                {
                    SafeSetFloat(p.Animator, "Speed", s.Speed);
                    SafeSetBool(p.Animator, "Crouch", (s.Flags & PlayerFlags.Crouch) != 0);
                    SafeSetBool(p.Animator, "Sit", (s.Flags & PlayerFlags.Sit) != 0);
                }
            }
        }

        private static PlayerNetState? Sample(List<PlayerNetState> buffer, float renderTime)
        {
            if (buffer.Count == 0) return null;
            // Берём предпоследний снапшот (~100 мс задержки) — простая и устойчивая стратегия.
            return buffer[buffer.Count > 1 ? buffer.Count - 2 : 0];
        }

        // ---------- аватар ----------

        private static GameObject CreateAvatar(string name)
        {
            var player = GameAccess.Player;
            if (player == null) return null;

            var clone = UnityEngine.Object.Instantiate(player);
            clone.name = "REMOTE_PLAYER_" + name;

            // Выключаем всё управление, оставляем визуал и аниматор
            foreach (var b in clone.GetComponentsInChildren<Behaviour>(true))
            {
                if (b is Animator) continue;
                b.enabled = false;
            }
            foreach (var c in clone.GetComponentsInChildren<Camera>(true))
                UnityEngine.Object.Destroy(c.gameObject);
            foreach (var a in clone.GetComponentsInChildren<AudioListener>(true))
                UnityEngine.Object.Destroy(a);

            var animator = Compat.GetComponentInChildren<Animator>(clone, true);
            var rp = clone.AddComponent<RemoteAvatarTag>();
            rp.PlayerName = name;

            var holder = new GameObject("MscMpRemoteHolder");
            UnityEngine.Object.DontDestroyOnLoad(holder);
            clone.transform.SetParent(holder.transform, false);

            // сохраним ссылку на аниматор
            var manager = clone.GetComponent<RemotePlayerRef>();
            if (manager == null)
            {
                var r = clone.AddComponent<RemotePlayerRef>();
                r.Animator = animator;
            }
            return clone;
        }

        // костыль: нужно передать animator обратно в менеджер
        private static void SafeSetFloat(Animator a, string p, float v) { try { a.SetFloat(p, v); } catch { } }
        private static void SafeSetBool(Animator a, string p, bool v) { try { a.SetBool(p, v); } catch { } }
    }

    /// <summary>Метка удалённого аватара (для отладки/поиска).</summary>
    public sealed class RemoteAvatarTag : MonoBehaviour
    {
        public string PlayerName = string.Empty;
    }

    public sealed class RemotePlayerRef : MonoBehaviour
    {
        public Animator Animator;
    }
}
