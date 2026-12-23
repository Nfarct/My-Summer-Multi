using System.Collections.Generic;
using MscMp.Shared;

namespace MscMp.Server
{
    public sealed partial class GameServer
    {
        // Guarded by _itemGate, including replay and save snapshots.
        private readonly Dictionary<string, byte[]> _maintenance = new();
        private readonly Dictionary<string, byte[]> _ignition = new();
        private readonly Dictionary<int, byte[]> _body = new();
        private TowLink _tow = TowLink.Empty;

        private void ReplayMaintenance(ClientSession session)
        {
            foreach (var data in _maintenance.Values) session.Send((byte)MsgType.Service, data);
            foreach (var data in _ignition.Values) session.Send((byte)MsgType.Service, data);
            foreach (var data in _body.Values) session.Send((byte)MsgType.BodyPatch, data);
            using var w = new PacketWriter();
            _tow.Write(w);
            session.Send((byte)MsgType.Tow, w.ToRawArray());
        }

        private bool CanSimulate(ServerPlayer player, int id)
        {
            int driver = _world.GetVehicleOwner(id);
            return player.Id == (driver >= 0 ? driver : _world.ClockAuthorityId);
        }

        private bool AcceptTowPose(int player, VehicleNetState pose)
        {
            lock (_itemGate)
            {
                int target = pose.Vehicle;
                int source = _tow.Other(target);
                if (source < 0 || _world.GetVehicleOwner(target) >= 0 ||
                    _world.GetVehicleOwner(source) != player) return false;
                // The old parking location becomes invalid even without a new driver.
                if (NearlyStopped(pose.Velocity) && NearlyStopped(pose.AngularVelocity)) _parked[target] = pose;
                else _parked.Remove(target);
                return true;
            }
        }

        private void OnMaintenance(ClientSession session, MsgType type, PacketReader r)
        {
            var player = PlayerOf(session);
            if (player == null) return;
            if (type != MsgType.Tow)
            {
                StoreMaintenance(type, r, player);
                return;
            }
            if (r.Remaining != 6) return;
            var next = TowLink.Read(r);
            bool accept = next.Valid() && next.Revision == _tow.Revision && next.Attached != _tow.Attached;
            if (accept)
            {
                next.Revision++;
                _tow = next;
            }
            using var w = new PacketWriter();
            _tow.Write(w);
            if (accept) Broadcast((byte)type, w.ToRawArray(), -1);
            else session.Send((byte)type, w.ToRawArray());
        }

        private bool StoreMaintenance(MsgType type, PacketReader r, ServerPlayer player)
        {
            using var w = new PacketWriter();
            byte[] data;
            if (type == MsgType.Service)
            {
                var value = ServiceValue.Read(r);
                if (value == null || player == null && value.Running) return false;
                var table = value.Running ? _ignition : _maintenance;
                if (table.Count >= 512 && !table.ContainsKey(value.Id)) return false;
                if (player != null && value.Simulated && !CanSimulate(player, value.Vehicle)) return false;
                value.Write(w);
                data = table[value.Id] = w.ToRawArray();
            }
            else
            {
                var patch = BodyPatch.Read(r);
                if (patch == null || player != null && !CanSimulate(player, patch.Vehicle)) return false;
                patch.Write(w);
                data = _body[patch.Id] = w.ToRawArray();
            }
            if (player != null)
            {
                // Acknowledge shared edits in server order, including simultaneous
                // changes from two mechanics. Simulation has a single writer.
                if (type == MsgType.Service) w.WriteInt32(player.Id);
                Broadcast((byte)type, type == MsgType.Service ? w.ToRawArray() : data,
                    type == MsgType.Service ? -1 : player.Id);
            }
            return true;
        }
    }
}
