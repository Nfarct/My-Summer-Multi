using System.Collections.Generic;
using HutongGames.PlayMaker;
using MscMp.Client.Net;
using MscMp.Shared;
using UnityEngine;

namespace MscMp.Client.Game
{
    internal sealed class TowSync
    {
        private readonly MpConnection _net;
        private readonly VehicleSync _vehicles;
        private readonly Dictionary<byte, PlayMakerFSM> _hooks = new Dictionary<byte, PlayMakerFSM>();
        private FsmGameObject _first, _second;
        private TowLink _link = TowLink.Empty;
        private RemoteVehicleState _pulled;
        private bool _pending, _received, _applying;
        private float _next, _nextSend;

        internal TowSync(MpConnection net, VehicleSync vehicles)
        {
            _net = net;
            _vehicles = vehicles;
        }

        internal void Scan()
        {
            _hooks.Clear();
            _first = _second = null;
            for (int id = 0; id < (int)VehicleId.Count; id++)
            {
                var root = VehicleRegistry.Get(id);
                if (root == null) continue;
                foreach (var f in root.GetComponentsInChildren<PlayMakerFSM>(true))
                {
                    if (f.FsmName != "Logic" || (f.name != "HookFront" && f.name != "HookRear")) continue;
                    var rope = f.Fsm.Variables.FindFsmGameObject("Rope");
                    if (rope == null || rope.Value == null) continue;
                    _hooks[(byte)(2 * id + (f.name == "HookRear" ? 1 : 0))] = f;
                    if (_first != null) continue;
                    foreach (var status in rope.Value.GetComponents<PlayMakerFSM>())
                    {
                        if (status.FsmName != "Status") continue;
                        _first = status.Fsm.Variables.FindFsmGameObject("Hook1");
                        _second = status.Fsm.Variables.FindFsmGameObject("Hook2");
                    }
                }
            }
            _applying = true;
            _next = Time.time + .4f;
        }

        internal void Receive(TowLink link)
        {
            if (!link.Valid()) return;
            _link = link;
            _received = _applying = true;
            _pending = false;
            _pulled = null;
        }

        internal void Pose(int owner, VehicleNetState state)
        {
            int other = _link.Other(state.Vehicle);
            if (other < 0 || _vehicles.Driver(other) != owner || _vehicles.Driver(state.Vehicle) >= 0) return;
            if (_pulled == null || _pulled.OwnerId != owner || _pulled.VehicleId != state.Vehicle)
                _pulled = new RemoteVehicleState { OwnerId = owner, VehicleId = state.Vehicle };
            _pulled.Push(state);
        }

        private byte Identify(GameObject go)
        {
            if (go != null)
                foreach (var pair in _hooks)
                    if (pair.Value != null && pair.Value.gameObject == go) return pair.Key;
            return 255;
        }

        internal void Update()
        {
            if (!_received || _first == null || _second == null) return;
            int local = _vehicles.LocalVehicleId;
            int target = _link.Other(local);
            if (target >= 0 && _vehicles.IsOwnedByUs(local) && Time.time >= _nextSend)
            {
                _nextSend = Time.time + 1f / 15;
                _vehicles.SendTowed(target);
            }
            if (_pulled != null)
            {
                if (_vehicles.Driver(_link.Other(_pulled.VehicleId)) == _pulled.OwnerId &&
                    _vehicles.Driver(_pulled.VehicleId) < 0) _vehicles.ApplyTowed(_pulled);
                else _pulled = null;
            }
            if (_pending || Time.time < _next) return;
            _next = Time.time + .1f;
            byte a = Identify(_first.Value), b = Identify(_second.Value);
            if (_applying)
            {
                if (a == _link.A && b == _link.B) { _applying = false; return; }
                if (a != 255 && (a != _link.A || b != 255))
                {
                    SceneState.Enter(_hooks[a], "Remove rope");
                    return;
                }
                if (!_link.Attached || !_hooks.ContainsKey(_link.A) || !_hooks.ContainsKey(_link.B)) return;
                var first = _hooks[_link.A];
                var second = _hooks[_link.B];
                // Never stretch a joint across the map on late join. Wait for both poses.
                if (first == null || second == null || !first.isActiveAndEnabled || !second.isActiveAndEnabled ||
                    Vector3.Distance(first.transform.position, second.transform.position) > 10f) return;
                // Status uses GameObjectChanged to detect Hook2. The two
                // transitions must happen on separate PlayMaker updates.
                SceneState.Enter(a == 255 ? first : second, "State 3");
                return;
            }
            // A single end in a player's hand remains local.
            if (a == 255 || b == 255) a = b = 255;
            if (a == _link.A && b == _link.B) return;
            var change = new TowLink { A = a, B = b, Revision = _link.Revision };
            if (!change.Valid()) return;
            _pending = true;
            _net.SendTcp(MsgType.Tow, change.Write);
        }
    }
}
