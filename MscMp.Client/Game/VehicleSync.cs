using System;
using System.Collections.Generic;
using UnityEngine;
using MscMp.Shared;
using MscMp.Client.Net;

namespace MscMp.Client.Game
{
    /// <summary>
    /// Синхронизация техники. Владелец (водитель) шлёт состояние по UDP;
    /// остальные интерполируют. Так лодка/трактор/мотоцикл имеют ОДНО
    /// состояние на обоих клиентах — это лечит «разное расположение лодки» из OSC.
    /// </summary>
    public sealed class VehicleSync
    {
        private readonly MpConnection _conn;

        private readonly Dictionary<int, RemoteVehicleState> _remote =
            new Dictionary<int, RemoteVehicleState>();

        private readonly HashSet<int> _owned = new HashSet<int>();

        // An ExitVehicle replay can arrive in the main menu. Apply the parked
        // transform once when the game is ready, then leave physics to Unity.
        private readonly VehicleNetState?[] _parking = new VehicleNetState?[(int)VehicleId.Count];
        private float _sendTimer;
        private ushort _seq;
        private readonly VehicleControls _controls = new VehicleControls();

        public int LocalVehicleId { get; private set; } = -1;   // в чём сидим мы
        public int LocalSeatVehicleId { get; private set; } = -1; // пассажир

        public event Action<int, int> OnVehicleOwned; // vehicleId, ownerId

        public VehicleSync(MpConnection conn)
        {
            _conn = conn;
        }

        public void Reset()
        {
            Array.Clear(_parking, 0, _parking.Length);
            _remote.Clear();
            _owned.Clear();
            LocalVehicleId = -1;
            LocalSeatVehicleId = -1;
        }

        public void OnSceneReload()
        {
            foreach (var st in _remote.Values) st.Clear();
            LocalVehicleId = LocalSeatVehicleId = -1;
        }

        public int Driver(int vehicleId)
        {
            if (_owned.Contains(vehicleId)) return _conn.PlayerId;
            RemoteVehicleState remote;
            return _remote.TryGetValue(vehicleId, out remote) ? remote.OwnerId : -1;
        }

        public bool IsOwnedByUs(int vehicleId) { return _owned.Contains(vehicleId); }

        /// <summary>Сервер сообщил, кто владеет техникой.</summary>
        public void HandleOwnership(int vehicleId, int ownerId)
        {
            if (vehicleId < 0 || vehicleId >= _parking.Length) return;
            if (ownerId >= 0) _parking[vehicleId] = null;
            if (ownerId >= 0 && ownerId == _conn.PlayerId)
            {
                if (_owned.Add(vehicleId))
                    OnVehicleOwned?.Invoke(vehicleId, ownerId);
            }
            else
            {
                _owned.Remove(vehicleId);
                if (LocalVehicleId == vehicleId) LocalVehicleId = -1;
            }
            // Смена владельца: старые снапшоты прошлого водителя больше не применяем —
            // иначе свободная машина навсегда «приколочена» к последней позиции.
            _remote.Remove(vehicleId);
            if (ownerId >= 0 && ownerId != _conn.PlayerId)
                _remote[vehicleId] = new RemoteVehicleState { VehicleId = vehicleId, OwnerId = ownerId };
        }

        /// <summary>Сетевое состояние от владельца (через сервер).</summary>
        public void HandleState(int vehicleId, VehicleNetState state, int owner)
        {
            RemoteVehicleState st;
            if (!_remote.TryGetValue(vehicleId, out st) || st.OwnerId != owner) return;
            st.Push(state);
        }

        public void NotifyEnter(int vehicleId, SeatKind seat)
        {
            if (seat == SeatKind.Driver) LocalVehicleId = vehicleId;
            else LocalSeatVehicleId = vehicleId;
            _conn.SendTcp(MsgType.EnterVehicle, w =>
            {
                w.WriteInt32(vehicleId);
                w.WriteByte((byte)seat);
            });
        }

        public void CancelSeat(int vehicleId)
        {
            if (LocalSeatVehicleId == vehicleId) LocalSeatVehicleId = -1;
        }

        public void NotifyExit(int vehicleId)
        {
            if (LocalVehicleId == vehicleId) LocalVehicleId = -1;
            if (LocalSeatVehicleId == vehicleId) LocalSeatVehicleId = -1;
            // The last UDP sample may be lost, or still in the interpolation
            // buffer when the TCP ownership release arrives.
            var body = _owned.Contains(vehicleId) ? VehicleRegistry.GetRigidbody(vehicleId) : null;
            _conn.SendTcp(MsgType.ExitVehicle, w =>
            {
                w.WriteInt32(vehicleId);
                if (body != null)
                    Capture(vehicleId, body).WriteTo(w);
            });
        }

        internal void Park(VehicleNetState state)
        {
            if (state.Vehicle < _parking.Length && Driver(state.Vehicle) < 0)
                _parking[state.Vehicle] = state;
        }

        internal void SaveVehicles()
        {
            for (int id = 0; id < _parking.Length; ++id)
            {
                if (_parking[id].HasValue) continue;
                if (!_owned.Contains(id) && (!_conn.IsClockAuthority || Driver(id) >= 0)) continue;
                var body = VehicleRegistry.GetRigidbody(id);
                if (body != null) _conn.SendTcp(MsgType.Parking, Capture(id, body).WriteTo);
            }
        }

        internal void ApplyParking()
        {
            for (int id = 0; id < _parking.Length; ++id)
            {
                if (!_parking[id].HasValue) continue;
                var body = VehicleRegistry.GetRigidbody(id);
                if (body == null) continue;
                var state = _parking[id].Value;
                _parking[id] = null;
                if (Driver(id) >= 0 || LocalVehicleId == id) continue;
                VehiclePlacement.Move(body, ToUnity(state.Position), ToUnity(state.Rotation));
                _controls.Apply(state);
            }
        }

        public void Update(float dt)
        {
            ApplyParking();
            // 1. Владелец — шлём состояние
            _sendTimer -= dt;
            if (_sendTimer <= 0f)
            {
                _sendTimer = 1f / 15f;
                foreach (int vid in _owned)
                    SendVehicleState(vid);
            }

            // 2. Не-владельцы — интерполируем
            foreach (var kv in _remote)
            {
                if (_owned.Contains(kv.Key)) continue;
                ApplyInterpolated(kv.Key, kv.Value);
            }
        }

        internal void SendTowed(int id)
        {
            var body = VehicleRegistry.GetRigidbody(id);
            if (body != null && Driver(id) < 0 && LocalVehicleId != id)
                _conn.SendUdp(MsgType.UdpTowed, Capture(id, body).WriteTo);
        }

        internal void ApplyTowed(RemoteVehicleState state)
        {
            if (Driver(state.VehicleId) < 0 && LocalVehicleId != state.VehicleId)
                ApplyInterpolated(state.VehicleId, state);
        }

        private void SendVehicleState(int vehicleId)
        {
            var rb = VehicleRegistry.GetRigidbody(vehicleId);
            var go = VehicleRegistry.Get(vehicleId);
            if (rb == null || go == null) return;

            _conn.SendUdp(MsgType.UdpVehicleState, Capture(vehicleId, rb).WriteTo);
        }

        private VehicleNetState Capture(int vehicleId, Rigidbody rb)
        {
            var state = new VehicleNetState
            {
                Vehicle = (byte)vehicleId,
                Position = ToNet(rb.position),
                Rotation = ToNet(rb.rotation),
                Velocity = ToNet(rb.velocity),
                AngularVelocity = ToNet(rb.angularVelocity),
                Flags = VehicleFlags.None,
                Fuel = -1f,
                Sequence = _seq++,
            };
            _controls.Capture(ref state);
            return state;
        }

        private void ApplyInterpolated(int vehicleId, RemoteVehicleState st)
        {
            var rb = VehicleRegistry.GetRigidbody(vehicleId);
            if (rb == null) return;

            // Владелец пропал/молчит больше 0.5 с — отпускаем физику, а не держим машину в последней точке.
            if (st.IsStale(Time.time, 0.5f)) return;
            var snap = st.Sample(Time.time);
            if (!snap.HasValue) return;
            var s = snap.Value;

            // Пассажир следует за локальным сиденьем, поэтому и ему нужен трансформ водителя.

            st.Controls.Apply(s);
            var position = ToUnity(s.Position);
            var rotation = ToUnity(s.Rotation);
            if (Vector3.Distance(position, rb.position) > 8f)
                VehiclePlacement.Move(rb, position, rotation);
            else
            {
                rb.MovePosition(position);
                rb.MoveRotation(rotation);
            }
            rb.velocity = ToUnity(s.Velocity);
            rb.angularVelocity = ToUnity(s.AngularVelocity);

            if ((s.Flags & VehicleFlags.Anchored) != 0)
            {
                rb.velocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
            }
        }

        private static NetVector3 ToNet(Vector3 v) { return new NetVector3(v.x, v.y, v.z); }
        private static NetQuaternion ToNet(Quaternion q) { return new NetQuaternion(q.x, q.y, q.z, q.w); }
        private static Vector3 ToUnity(NetVector3 v) { return new Vector3(v.X, v.Y, v.Z); }
        private static Quaternion ToUnity(NetQuaternion q) { return new Quaternion(q.X, q.Y, q.Z, q.W); }
    }

    /// <summary>Кольцевой буфер снапшотов для интерполяции.</summary>
    internal sealed class RemoteVehicleState
    {
        public int VehicleId;
        internal readonly VehicleControls Controls = new VehicleControls();
        public int OwnerId = -1;

        private struct Snap
        {
            public float Time;
            public NetVector3 Position;
            public NetQuaternion Rotation;
            public NetVector3 Velocity;
            public NetVector3 Angular;
            public VehicleNetState State;
        }

        private const int Capacity = 32;
        private readonly Snap[] _snaps = new Snap[Capacity];
        private int _head;      // следующая ячейка
        private int _count;

        private bool _haveSeq;
        private ushort _lastSeq;
        private float _lastPushTime;

        public void Clear()
        {
            _head = _count = 0;
            _haveSeq = false;
        }

        public bool IsStale(float now, float maxAge)
        {
            return _count == 0 || now - _lastPushTime > maxAge;
        }

        public void Push(VehicleNetState s)
        {
            // UDP может переставить пакеты: старые (по 16-битному seq с переполнением) отбрасываем.
            if (IsStale(UnityEngine.Time.time, .5f)) Clear();
            if (_haveSeq && (short)(s.Sequence - _lastSeq) <= 0) return;
            _haveSeq = true;
            _lastSeq = s.Sequence;
            _lastPushTime = UnityEngine.Time.time;
            _snaps[_head] = new Snap
            {
                Time = UnityEngine.Time.time,
                Position = s.Position,
                Rotation = s.Rotation,
                Velocity = s.Velocity,
                Angular = s.AngularVelocity,
                State = s,
            };
            _head = (_head + 1) % Capacity;
            if (_count < Capacity) _count++;
        }

        public VehicleNetState? Sample(float renderTime)
        {
            if (_count < 2) return null;

            float delay = 0.1f; // интерполяция на 100 мс в прошлое
            float target = renderTime - delay;

            // ищем пару снапшотов вокруг target
            int newest = (_head - 1 + Capacity) % Capacity;
            int oldest = (_head - _count + Capacity) % Capacity;

            Snap a = _snaps[oldest], b = _snaps[oldest];
            for (int i = 0; i < _count - 1; i++)
            {
                int idx = (oldest + i) % Capacity;
                int next = (idx + 1) % Capacity;
                if (_snaps[idx].Time <= target && target <= _snaps[next].Time)
                {
                    a = _snaps[idx];
                    b = _snaps[next];
                    break;
                }
            }
            if (target >= _snaps[newest].Time)
            {
                b = _snaps[newest];
                float ahead = (b.State.Flags & VehicleFlags.Anchored) != 0 ? 0f : Mathf.Min(.12f,target - b.Time);
                var latest = b.State;
                latest.Position = new NetVector3(b.Position.X + ahead*b.Velocity.X,
                    b.Position.Y + ahead*b.Velocity.Y, b.Position.Z + ahead*b.Velocity.Z);
                return latest;
            }
            if (target <= _snaps[oldest].Time) return _snaps[oldest].State;

            float t = Mathf.Clamp01((target - a.Time) / Mathf.Max(0.0001f, b.Time - a.Time));
            return new VehicleNetState
            {
                Vehicle = (byte)VehicleId,
                Position = Lerp(a.Position, b.Position, t),
                Rotation = Slerp(a.Rotation, b.Rotation, t),
                Velocity = Lerp(a.Velocity, b.Velocity, t),
                AngularVelocity = Lerp(a.Angular, b.Angular, t),
                Flags = b.State.Flags, Fuel = b.State.Fuel, HasDrive = b.State.HasDrive, Gear = b.State.Gear,
                Rpm = a.State.Rpm + (b.State.Rpm - a.State.Rpm)*t,
                Steering = a.State.Steering + (b.State.Steering - a.State.Steering)*t,
            };
        }

        private static NetVector3 Lerp(NetVector3 a, NetVector3 b, float t)
        {
            return new NetVector3(
                a.X + (b.X - a.X) * t,
                a.Y + (b.Y - a.Y) * t,
                a.Z + (b.Z - a.Z) * t);
        }

        private static NetQuaternion Slerp(NetQuaternion a, NetQuaternion b, float t)
        {
            var qa = new Quaternion(a.X, a.Y, a.Z, a.W);
            var qb = new Quaternion(b.X, b.Y, b.Z, b.W);
            var q = Quaternion.Slerp(qa, qb, t);
            return new NetQuaternion(q.x, q.y, q.z, q.w);
        }
    }
}
