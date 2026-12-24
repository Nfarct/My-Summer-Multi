using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using MscMp.Shared;

namespace MscMp.Server
{
    public sealed partial class GameServer
    {
        private readonly object _checkpointGate = new object();
        private Timer _checkpointTimer;
        private readonly Dictionary<string, CargoState> _cargo = new Dictionary<string, CargoState>();
        private readonly Dictionary<int, (int Driver, ushort Seq)> _motion = new Dictionary<int, (int, ushort)>();
        private volatile bool _hasSession;
        private readonly Dictionary<int, VehicleNetState> _lastShared = new Dictionary<int, VehicleNetState>();

        // Serialize the entire capture + replace with native uploads. A slow
        // periodic write must not overwrite a newer disconnect checkpoint.
        private void Checkpoint(bool force)
        {
            lock (_checkpointGate)
            {
                if (!_hasSession || (!force && (!_running || _world.PlayerCount == 0))) return;
                try
                {
                    _world.CheckpointProfiles();
                    _saves.StoreNetwork(CaptureNetwork());
                }
                catch (Exception ex) { Log.Error("Ошибка автосохранения: " + ex.Message); }
            }
        }

        private static bool ValidSample(PlayerNetState s) =>
            ValidPosition(s.Position) && InteractionState.Valid(s.Rotation) &&
            float.IsFinite(s.Speed) && s.Speed >= 0 && s.Seat <= (byte)VehicleId.Count;

        private static void SendResume(ClientSession session, float[] p)
        {
            if (p == null || p.Length != 8 || p[7] < 0 || p[7] > (int)VehicleId.Count) return;
            var state = PlayerNetState.Create();
            state.Position = new NetVector3(p[0], p[1], p[2]);
            state.Rotation = new NetQuaternion(p[3], p[4], p[5], p[6]);
            state.Seat = (byte)p[7];
            if (ValidSample(state)) session.Send((byte)MsgType.Resume, state.SerializePayload());
        }

        private static VehicleNetState AtRest(VehicleNetState s)
        {
            s.Velocity = s.AngularVelocity = default;
            s.Rpm = 0;
            s.Flags &= ~(VehicleFlags.EngineOn | VehicleFlags.Starter);
            return s;
        }

        private bool RecordMotion(int driver, VehicleNetState s, bool towing)
        {
            lock (_itemGate)
            {
                if (s.Vehicle >= (byte)VehicleId.Count ||
                    !(towing ? AcceptTowPose(driver, s) : _world.GetVehicleOwner(s.Vehicle) == driver)) return false;
                if (_motion.TryGetValue(s.Vehicle, out var prev) && prev.Driver == driver &&
                    (short)(s.Sequence - prev.Seq) <= 0) return false;
                _motion[s.Vehicle] = (driver, s.Sequence);
                _parked[s.Vehicle] = AtRest(s);
                return true;
            }
        }

        private void OnParking(ClientSession session, PacketReader r)
        {
            var player = PlayerOf(session);
            if (player == null || player.Dead || (r.Remaining != 60 && r.Remaining != 69)) return;
            var state = VehicleNetState.Deserialize(r);
            if (state.Vehicle >= (byte)VehicleId.Count || !ValidVehicle(state)) return;
            int owner = _world.GetVehicleOwner(state.Vehicle);
            if (owner == player.Id) RecordMotion(player.Id, state, false);
            else if (owner < 0 && player.Id == _world.ClockAuthorityId && _tow.Other(state.Vehicle) < 0)
            {
                _parked[state.Vehicle] = AtRest(state);
                // Accumulate small changes against the last broadcast. Sending
                // every wave of the boat would constantly reset peer physics.
                if (_lastShared.TryGetValue(state.Vehicle, out var previous) && !Moved(previous, state)) return;
                _lastShared[state.Vehicle] = state;
                Broadcast((byte)MsgType.Parking, state.SerializePayload(), player.Id);
                ShareCargo(state.Vehicle, player.Id);
            }
        }

        private void ShareCargo(int vehicle, int except)
        {
            foreach (var cargo in _cargo.Values)
                if (cargo.Vehicle == vehicle)
                    Broadcast((byte)MsgType.Cargo, EncodeCargo(cargo), except);
        }

        private static bool Moved(VehicleNetState previous, VehicleNetState state)
        {
            var a = previous.Position;
            var b = state.Position;
            var p = previous.Rotation;
            var q = state.Rotation;
            return Math.Abs(a.X-b.X) > .25f || Math.Abs(a.Y-b.Y) > .25f || Math.Abs(a.Z-b.Z) > .25f ||
                Math.Abs(p.X*q.X + p.Y*q.Y + p.Z*q.Z + p.W*q.W) < .999f;
        }

        private void OnCargo(ClientSession session, PacketReader r)
        {
            var player = PlayerOf(session);
            if (player == null || player.Dead) return;
            var cargo = CargoState.Read(r);
            if (cargo == null || _world.HasItemHolder(cargo.Key) || _consumed.Contains(cargo.Key)) return;
            if (cargo.Key.StartsWith("mp/", StringComparison.Ordinal) &&
                (!_products.TryGetValue(cargo.Key, out var product) || product.Socket != 0)) return;
            int driver = cargo.Vehicle == CargoState.World ? -1 : _world.GetVehicleOwner(cargo.Vehicle);
            if (_cargo.TryGetValue(cargo.Key, out var old) && old.Vehicle != CargoState.World)
            {
                int previous = _world.GetVehicleOwner(old.Vehicle);
                if (previous >= 0 && previous != player.Id) return;
                if (cargo.Vehicle == CargoState.World) driver = previous;
            }
            if (player.Id != (driver < 0 ? _world.ClockAuthorityId : driver)) return;
            if (_cargo.Count >= MaxSettledItems && old == null) return;
            _cargo[cargo.Key] = cargo;
            if (cargo.Vehicle != CargoState.World || (old != null && old.Vehicle != CargoState.World))
                Broadcast((byte)MsgType.Cargo, EncodeCargo(cargo), player.Id);
        }

        private readonly Dictionary<string, int> _carrySequence = new Dictionary<string, int>();

        // A crash while carrying an object has no reliable drop message.
        // Persist the last validated pose without granting a future session a claim.
        private bool RecordCarry(int player, string key, int seq, byte[] packet)
        {
            lock (_itemGate)
            {
                if (!_world.IsItemHolder(key, player)) return false;
                if (seq >= 0)
                {
                    if (_carrySequence.TryGetValue(key, out int last) && (short)(seq - last) <= 0) return false;
                    _carrySequence[key] = seq;
                }
                int length = packet.Length - 5 - (seq < 0 ? 0 : 2);
                // A delayed movement packet must not undo an installation.
                if (_settled.TryGetValue(key, out var saved) && saved.Body.Length >= length + 3 &&
                    saved.Body[length + 1] != 0) return false;
                var pose = new byte[length];
                Buffer.BlockCopy(packet, 5, pose, 0, length);
                RememberLoosePose(key, pose);
                return true;
            }
        }

        private byte[] RememberLoosePose(string key, byte[] body)
        {
            if (key.StartsWith("mp/", StringComparison.Ordinal) &&
                (!_products.TryGetValue(key, out var item) || item.Socket != 0)) return body;
            // Keep the detach record so a part still installed in the native
            // save can be detached before the last world pose is applied.
            if (_settled.TryGetValue(key, out var previous))
            {
                int prefix = body.Length;
                byte[] data = previous.Body;
                if (data.Length >= prefix + 3 && data[prefix] == 1 && data[prefix + 1] == 0 &&
                    data[prefix + 2] <= 64 && data.Length == prefix + 3 + data[prefix + 2])
                {
                    Array.Resize(ref body, data.Length);
                    Buffer.BlockCopy(data, prefix, body, prefix, data.Length - prefix);
                }
            }
            RememberItem(key, MsgType.ItemRelease, body);
            return body;
        }

        private static byte[] EncodeCargo(CargoState cargo)
        {
            using var w = new PacketWriter();
            cargo.Write(w);
            return w.ToRawArray();
        }
    }
}
