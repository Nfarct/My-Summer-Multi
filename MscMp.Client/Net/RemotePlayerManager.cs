using System;
using System.Collections.Generic;
using UnityEngine;
using MscMp.Shared;

namespace MscMp.Client.Game
{
    /// <summary>Управляет аватарами удалённых игроков и их состояниями.</summary>
    public sealed class RemotePlayerManager
    {
        internal static readonly string[] Models = { "Авто", "Kale", "Alpo", "Julli", "Rauno", "Kristian", "Unto" };

        private sealed class RemotePlayer
        {
            public int Id;
            public string Name;
            public GameObject Avatar;
            public Animation Motion;
            public AvatarPose Pose;
            public byte Model, Outfit, Tint;
            public float Delay = .1f;
            public bool? Walking;
            public Transform Hand;
            public GameObject Tool;
            public int ToolId;
            public readonly List<SamplePoint> Buffer = new List<SamplePoint>();
            public VitalsState Vitals;
            public bool Dead;
            public int VehicleId = -1;
        }

        private readonly Dictionary<int, RemotePlayer> _players = new Dictionary<int, RemotePlayer>();

        public int Missing { get; private set; }
        public int Received { get; private set; }
        public int Count { get { return _players.Count; } }

        public void Reset()
        {
            foreach (var p in _players.Values)
                DestroyAvatar(p);
            _players.Clear();
            Received = Missing = 0;
        }

        public void AddPlayer(int id, string name)
        {
            if (_players.ContainsKey(id)) return;
            var rp = new RemotePlayer { Id = id, Name = name };
            _players[id] = rp;
        }

        public string GetName(int id)
        {
            RemotePlayer p;
            return _players.TryGetValue(id, out p) ? p.Name : null;
        }

        // Called once per second while F8 is open, never in the render loop.
        internal string DescribePeers()
        {
            var text = new System.Text.StringBuilder();
            int rows = 0;
            foreach (var p in _players.Values)
            {
                if (++rows > 7) break;
                text.Append("\n").Append(p.Name).Append("   ");
                if (p.Dead) { text.Append("погиб"); continue; }
                if (p.Buffer.Count == 0) { text.Append("ждём координаты"); continue; }
                var last = p.Buffer[p.Buffer.Count - 1];
                float age = Time.time - last.Time;
                if (age >= 1f)
                {
                    text.AppendFormat("нет новых координат {0:0.0} с", age);
                    continue;
                }
                var pos = last.State.Position;
                if (GameAccess.Player != null)
                    text.AppendFormat("{0:0} м   ", Vector3.Distance(GameAccess.Player.transform.position,
                        new Vector3(pos.X, pos.Y, pos.Z)));
                bool passenger = (last.State.Flags & PlayerFlags.Sit) != 0;
                int seat = passenger ? last.State.Seat - 1 : p.VehicleId;
                if (seat >= 0) text.Append(passenger ? "пассажир " : "водитель ").Append((VehicleId)seat);
                else text.Append((last.State.Flags & PlayerFlags.Crouch) != 0 ? "присел" : "пешком");
            }
            return text.ToString();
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
            if (_players.TryGetValue(playerId, out p) && (vehicleId < 0 || p.VehicleId == vehicleId)) p.VehicleId = -1;
        }

        public void HandleState(int playerId, PlayerNetState state)
        {
            RemotePlayer p;
            if (!_players.TryGetValue(playerId, out p)) return;

            if (p.Dead) return;
            int count = p.Buffer.Count;
            if (count != 0 && Time.time - p.Buffer[count - 1].Time > 1f)
            {
                p.Buffer.Clear();
                count = 0;
            }
            if (count != 0 && (short)(state.Sequence - p.Buffer[count - 1].State.Sequence) <= 0) return;
            if (count != 0)
            {
                var prev = p.Buffer[count-1];
                int delta = (ushort)(state.Sequence - prev.State.Sequence);
                if (delta > 1 && delta < 200) Missing += delta - 1;
                float gap = Time.time - prev.Time;
                var a = prev.State.Position;
                var b = state.Position;
                float dx = b.X - a.X, dy = b.Y - a.Y, dz = b.Z - a.Z;
                // Don't animate a respawn or teleport through walls.
                if (dx*dx + dy*dy + dz*dz > 25f*25f) p.Buffer.Clear();
                else p.Delay += .08f * (Mathf.Min(.2f, .09f + Mathf.Abs(gap - 1f/15f)) - p.Delay);
            }
            Received++;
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
            if (p.Dead == dead) return;
            p.Dead = dead;
            p.Buffer.Clear();
            if (p.Avatar != null) p.Avatar.SetActive(false);
        }

        public void Update(float dt)
        {
            foreach (var p in _players.Values)
            {
                // Не показываем аватар в точке локального игрока до первого пакета.
                if (p.Dead || GameAccess.Player == null)
                {
                    if (p.Avatar != null) p.Avatar.SetActive(false);
                    continue;
                }

                var snap = Sample(p.Buffer, Time.time - p.Delay);
                if (!snap.HasValue) continue;
                var s = snap.Value;
                if (Time.time - p.Buffer[p.Buffer.Count - 1].Time > .6f)
                {
                    // Hold the last position on a stalled link without looping
                    // walking, mid-air or wrench-turn animations indefinitely.
                    s.Speed = 0;
                    s.Flags &= ~PlayerFlags.Airborne;
                    s.AnimationId &= 127;
                }
                if (p.Avatar != null && (p.Model != s.Model || p.Outfit != s.Outfit || p.Tint != s.Tint))
                    DestroyAvatar(p);
                p.Model = s.Model; p.Outfit = s.Outfit; p.Tint = s.Tint;
                if (p.Avatar == null) CreateAvatar(p);
                p.Avatar.transform.position = new Vector3(s.Position.X, s.Position.Y, s.Position.Z);
                p.Avatar.transform.rotation = new Quaternion(s.Rotation.X, s.Rotation.Y, s.Rotation.Z, s.Rotation.W);

                if (!p.Avatar.activeSelf)
                {
                    p.Avatar.SetActive(true);
                    p.Walking = null;
                }
                int tool = s.AnimationId & 127;
                if (tool != p.ToolId)
                {
                    if (p.Tool != null) UnityEngine.Object.Destroy(p.Tool);
                    p.Tool = PlayerEquipment.ShowTool(p.Hand, tool);
                    p.ToolId = tool;
                }
                if (p.Tool != null)
                {
                    float turn = (s.AnimationId & 128) != 0 ? 35f * Mathf.Sin(Time.time * 22f) : 0f;
                    p.Tool.transform.localRotation = Quaternion.Euler(0, 0, turn);
                }
                bool passenger = (s.Flags & PlayerFlags.Sit) != 0;
                int seat = passenger ? s.Seat - 1 : p.VehicleId;
                bool sitting = passenger || seat >= 0;
                if (p.Pose != null) p.Pose.Show(s, seat, passenger);
                bool walking = !sitting && s.Speed > 0.15f && (s.Flags & PlayerFlags.Airborne) == 0;
                if (p.Motion != null && walking && p.Motion.GetClip("fat_walk")!=null)
                    p.Motion["fat_walk"].speed = Mathf.Min(2.1f,Mathf.Max(.65f,s.Speed*.52f));
                if (p.Motion != null && p.Walking != walking)
                {
                    p.Walking = walking;
                    string clip = walking ? "fat_walk" : "fat_standing";
                    if (p.Motion.GetClip(clip) != null) p.Motion.CrossFade(clip, 0.15f);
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

        private static void DestroyAvatar(RemotePlayer p)
        {
            if (p.Avatar != null)
            {
                p.Avatar.SetActive(false);
                UnityEngine.Object.Destroy(p.Avatar);
            }
            p.Avatar = null;
            p.Pose = null;
            p.Motion = null;
            p.Hand = null;
            p.Tool = null;
            p.ToolId = 0;
            p.Walking = null;
        }

        public void OnSceneReload()
        {
            foreach (var p in _players.Values)
            {
                DestroyAvatar(p);
                p.Buffer.Clear();
            }
        }

        internal static GameObject Preview(byte model, byte outfit, byte tint, int id)
        {
            var p = new RemotePlayer { Model=model, Outfit=outfit, Tint=tint, Name="Preview", Id=Math.Max(id,0) };
            CreateAvatar(p);
            p.Avatar.SetActive(true);
            return p.Avatar;
        }

        private static void CreateAvatar(RemotePlayer p)
        {
            // PLAYER — контроллер от первого лица. Инструменты (2Spanner и др.)
            // находятся вне камеры и оставались видимыми даже после её удаления.
            // Берём только визуальную часть пешехода из текущей сцены, без AI и физики.
            var humans = GameObject.Find("HUMANS");
            var walkers = humans == null ? null : humans.transform.Find("Randomizer/Walkers");
            Transform model = null;
            if (walkers != null)
            {
                if (p.Model > 0 && p.Model < Models.Length)
                    model = walkers.Find(Models[p.Model] + "/Pivot/Char");
                for (int i = 0; model == null && i < walkers.childCount; i++)
                {
                    int index = p.Model == 0 ? p.Id : p.Model - 1;
                    model = walkers.GetChild((index + i) % walkers.childCount).Find("Pivot/Char");
                    if (model != null && model.Find("bodymesh") != null) break;
                    model = null;
                }
            }

            var root = new GameObject("REMOTE_PLAYER_" + p.Name);
            root.SetActive(false);
            root.AddComponent<RemoteAvatarTag>().PlayerName = p.Name;
            p.Avatar = root;
            if (model == null)
            {
                // На сценах без пешеходов оставляем видимый маркер без коллизий.
                MscMpClient.LogLine("Для игрока " + p.Id + " не найдена модель пешехода, показан маркер.");
                var marker = GameObject.CreatePrimitive(PrimitiveType.Capsule);
                marker.transform.SetParent(root.transform, false);
                marker.GetComponent<Collider>().enabled = false;
                marker.transform.localScale = new Vector3(0.48f, 0.85f, 0.48f);
                marker.transform.localPosition = new Vector3(0f, 0.6f, 0f);
                return;
            }

            var visual = UnityEngine.Object.Instantiate(model.gameObject);
            visual.transform.SetParent(root.transform, false);
            visual.transform.localRotation = model.localRotation;
            // Координаты PLAYER приходят от центра контроллера высотой 0.5 м.
            visual.transform.localPosition = model.localPosition - new Vector3(0f, 0.25f, 0f);
            foreach (var b in visual.GetComponentsInChildren<Behaviour>(true))
                b.enabled = b is Animation;
            foreach (var r in visual.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                // У исходного пешехода модель может быть отключена из-за расстояния.
                r.gameObject.SetActive(true);
                r.enabled = true;
            }
            p.Hand = visual.transform.Find("skeleton/pelvis/spine_middle/spine_upper/collar_right/shoulder_right/arm_right/hand_right");
            var skeleton = visual.transform.Find("skeleton");
            p.Motion = skeleton == null ? null : skeleton.gameObject.GetComponent<Animation>();
            p.Pose = root.AddComponent<AvatarPose>();
            p.Pose.Bind(visual, p.Outfit, p.Tint);
            visual.SetActive(true);
            MscMpClient.LogLine("Аватар игрока " + p.Id + " создан по сетевым координатам.");
        }
    }

    /// <summary>Метка удалённого аватара (для отладки/поиска).</summary>
    public sealed class RemoteAvatarTag : MonoBehaviour
    {
        public string PlayerName = string.Empty;
    }
}
