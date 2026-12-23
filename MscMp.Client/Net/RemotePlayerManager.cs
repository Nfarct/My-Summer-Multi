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
            public readonly List<SamplePoint> Buffer = new List<SamplePoint>();
            public VitalsState Vitals;
            public bool Dead;
            public int VehicleId = -1;
        }

        private readonly Dictionary<int, RemotePlayer> _players = new Dictionary<int, RemotePlayer>();

        public int Count { get { return _players.Count; } }

        public void Reset()
        {
            foreach (var p in _players.Values)
                DestroyAvatar(p);
            _players.Clear();
        }

        public void AddPlayer(int id, string name)
        {
            if (_players.ContainsKey(id)) return;
            var rp = new RemotePlayer { Id = id, Name = name };
            _players[id] = rp;
            EnsureAvatar(rp);
        }

        /// <summary>
        /// Аватар создаётся, как только в сцене есть PLAYER. По README подключаются в главном
        /// меню — там PLAYER ещё нет, и раньше аватар не создавался никогда (игрок невидим).
        /// </summary>
        private static void EnsureAvatar(RemotePlayer rp)
        {
            if (rp.Avatar != null || GameAccess.Player == null) return;
            rp.Avatar = CreateAvatar(rp.Name);
            if (rp.Avatar == null) return;
            var r = rp.Avatar.GetComponent<RemotePlayerRef>();
            if (r != null) rp.Animator = r.Animator;
        }

        public string GetName(int id)
        {
            RemotePlayer p;
            return _players.TryGetValue(id, out p) ? p.Name : null;
        }

        public void RemovePlayer(int id)
        {
            RemotePlayer p;
            if (!_players.TryGetValue(id, out p)) return;
            DestroyAvatar(p);
            _players.Remove(id);
        }

        public void NotifyEnterVehicle(int playerId, int vehicleId)
        {
            if (vehicleId < 0) { /* выход */ NotifyExitVehicle(playerId, -1); return; }
            RemotePlayer p;
            if (_players.TryGetValue(playerId, out p)) p.VehicleId = vehicleId;
        }

        public void NotifyExitVehicle(int playerId, int vehicleId)
        {
            RemotePlayer p;
            if (_players.TryGetValue(playerId, out p) && p.VehicleId == vehicleId) p.VehicleId = -1;
        }

        public void HandleState(int playerId, PlayerNetState state)
        {
            RemotePlayer p;
            if (!_players.TryGetValue(playerId, out p)) return;

            int count = p.Buffer.Count;
            if (count != 0 && (short)(state.Sequence - p.Buffer[count - 1].State.Sequence) <= 0) return;
            p.Buffer.Add(new SamplePoint { Time = Time.time, State = state });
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
                EnsureAvatar(p);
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

        internal struct SamplePoint
        {
            public float Time;
            public PlayerNetState State;
        }

        internal static PlayerNetState? Sample(List<SamplePoint> buffer, float renderTime)
        {
            if (buffer.Count == 0) return null;
            if (renderTime <= buffer[0].Time) return buffer[0].State;
            for (int i = 1; i < buffer.Count; i++)
            {
                var b = buffer[i];
                if (renderTime > b.Time) continue;
                var a = buffer[i - 1];
                float t = Mathf.Clamp01((renderTime - a.Time) / Mathf.Max(0.0001f, b.Time - a.Time));
                var state = b.State;
                var start = a.State.Position;
                var end = b.State.Position;
                state.Position = new NetVector3(start.X + (end.X - start.X) * t,
                    start.Y + (end.Y - start.Y) * t, start.Z + (end.Z - start.Z) * t);
                var from = a.State.Rotation;
                var to = b.State.Rotation;
                var q = Quaternion.Slerp(new Quaternion(from.X, from.Y, from.Z, from.W),
                    new Quaternion(to.X, to.Y, to.Z, to.W), t);
                state.Rotation = new NetQuaternion(q.x, q.y, q.z, q.w);
                return state;
            }
            return buffer[buffer.Count - 1].State;
        }

        // ---------- аватар ----------

        /// <summary>Удаляем и контейнер DontDestroyOnLoad — раньше он копился при каждом входе.</summary>
        private static void DestroyAvatar(RemotePlayer p)
        {
            if (p.Avatar == null) return;
            var holder = p.Avatar.transform.parent;
            UnityEngine.Object.Destroy(holder != null ? holder.gameObject : p.Avatar);
            p.Avatar = null;
            p.Animator = null;
        }

        /// <summary>Новая сцена: аватары-клоны старого PLAYER пересоздадим от нового.</summary>
        public void OnSceneReload()
        {
            foreach (var p in _players.Values)
            {
                DestroyAvatar(p);
                p.Buffer.Clear();
            }
        }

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
            // Коллайдеры и физика клона толкали бы машины и предметы локального игрока.
            foreach (var col in clone.GetComponentsInChildren<Collider>(true))
                col.enabled = false;
            foreach (var body in clone.GetComponentsInChildren<Rigidbody>(true))
                body.isKinematic = true;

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
