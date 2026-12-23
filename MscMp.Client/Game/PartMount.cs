using System.Collections.Generic;
using HutongGames.PlayMaker;
using UnityEngine;
using MscMp.Shared;

namespace MscMp.Client.Game
{
    // Пользуемся штатными событиями PlayMaker. Все ссылки берём только из своей сцены.
    internal sealed class PartMount
    {
        private class Socket
        {
            public PlayMakerFSM Assembly;
            public GameObject Parent;
            public FsmGameObject Part;
            public GameObject Database;
            public byte Car;
        }

        private readonly GameObject _part;
        private readonly PlayMakerFSM _removal;
        private readonly Socket[] _sockets = new Socket[3];
        private readonly List<PlayMakerFSM> _bolts = new List<PlayMakerFSM>();
        private readonly List<FsmInt> _stages = new List<FsmInt>();
        private byte[] _values, _target;
        private float _deadline, _readAfter;
        private byte _car;
        internal bool Dirty { get; private set; }
        internal bool Installed { get { return CurrentCar() != 0; } }

        private static GameObject Variable(PlayMakerFSM f, string name)
        {
            var v = f.Fsm.Variables.FindFsmGameObject(name);
            return v == null ? null : v.Value;
        }

        private PartMount(GameObject part, PlayMakerFSM removal)
        {
            _part = part;
            _removal = removal;
            var bolts = part.transform.Find("Bolts");
            if (bolts != null)
                foreach (var f in bolts.gameObject.GetComponentsInChildren<PlayMakerFSM>(true))
                {
                    if (f.FsmName != "Screw") continue;
                    var stage = f.Fsm.Variables.FindFsmInt("Stage");
                    if (stage == null || _bolts.Count >= 64) continue;
                    _bolts.Add(f);
                    _stages.Add(stage);
                }
            _values = new byte[_bolts.Count];
        }

        // Копии запчастей получают суффикс _MP2. Штатный GetChild ищет
        // точное имя в ItemPivot, а Removal на копии ссылается на первый кузов.
        private void BindSecondCar()
        {
            var slot = _sockets[2];
            if (slot == null || !_part.name.EndsWith("_MP2", System.StringComparison.Ordinal)) return;
            var trigger = _removal.Fsm.Variables.FindFsmGameObject("Trigger");
            if (trigger != null && trigger.Value != null)
            {
                var group = Variable(slot.Assembly, "Triggers");
                if (group != null && group.name == trigger.Value.name) trigger.Value = group;
                else if (slot.Assembly.gameObject.name == trigger.Value.name)
                    trigger.Value = slot.Assembly.gameObject;
            }
            if (!slot.Assembly.isActiveAndEnabled) return;
            foreach (var state in slot.Assembly.Fsm.States)
            {
                if (state.Name != "Find correct part") continue;
                foreach (var action in state.Actions)
                {
                    var child = action as HutongGames.PlayMaker.Actions.GetChild;
                    if (child != null && child.childName != null && child.childName.Value + "_MP2" == _part.name)
                        child.childName.Value = _part.name;
                }
            }
        }

        private static void ScanCar(List<Socket> list, GameObject car, byte number)
        {
            if (car == null) return;
            foreach (var f in car.GetComponentsInChildren<PlayMakerFSM>(true))
            {
                if (f.FsmName != "Assembly") continue;
                var parent = Variable(f, "Parent");
                var part = f.Fsm.Variables.FindFsmGameObject("Part");
                if (parent == null || part == null || !parent.transform.IsChildOf(car.transform)) continue;
                list.Add(new Socket { Assembly=f, Parent=parent, Part=part, Car=number,
                    Database=Variable(f, "db_ThisPart") });
            }
        }

        internal static Dictionary<GameObject, PartMount> Scan(IEnumerable<GameObject> objects)
        {
            var list = new List<Socket>();
            ScanCar(list, VehicleRegistry.Get((int)VehicleId.Satsuma), 1);
            ScanCar(list, VehicleRegistry.Get((int)VehicleId.Satsuma2), 2);
            var results = new Dictionary<GameObject, PartMount>();
            foreach (var go in objects)
            {
                if (go == null) continue;
                foreach (var removal in go.GetComponents<PlayMakerFSM>())
                {
                    if (removal.FsmName != "Removal") continue;
                    var db = Variable(removal, "db_ThisPart");
                    PartMount mount = null;
                    foreach (var slot in list)
                    {
                        if (slot.Part.Value != go && (db == null || db != slot.Database)) continue;
                        if (mount == null) mount = new PartMount(go, removal);
                        mount._sockets[slot.Car] = slot;
                    }
                    if (mount == null) continue;
                    mount.BindSecondCar();
                    mount._car = mount.CurrentCar();
                    mount.ReadStages();
                    results[go] = mount;
                    break;
                }
            }
            MscMpClient.LogLine("Деталей с креплением на Satsuma: " + results.Count);
            return results;
        }

        private byte CurrentCar()
        {
            if (_part == null || _removal == null || !_removal.enabled) return 0;
            var parent = _part.transform.parent;
            for (byte i = 1; i <= 2; i++)
                if (_sockets[i] != null && _sockets[i].Parent != null && parent == _sockets[i].Parent.transform)
                    return i;
            return 0;
        }

        private bool ReadStages()
        {
            bool changed = false;
            for (int i = 0; i < _values.Length; i++)
            {
                var stage = (byte)Mathf.Clamp(_stages[i].Value, 0, 32);
                if (stage != _values[i]) changed = true;
                _values[i] = stage;
            }
            return changed;
        }

        internal void Poll()
        {
            byte car = CurrentCar();
            if (_target != null && car != 0 && car == _car)
            {
                bool pending = false;
                for (int i = 0; i < _target.Length; i++)
                {
                    var bolt = _bolts[i];
                    int diff = _target[i] - _stages[i].Value;
                    if (diff == 0 || bolt == null) continue;
                    pending = true;
                    if (bolt.ActiveStateName == "Idle")
                        bolt.SendEvent(diff > 0 ? "TIGHTEN" : "UNTIGHTEN");
                }
                ReadStages();
                if (!pending || Time.time > _deadline) _target = null;
                return;
            }
            _target = null;
            if (car != _car)
            {
                // На первом кадре повторной установки Stage ещё хранит старые значения.
                // Сначала передаём саму установку, затем читаем сброшенные игрой болты.
                _car = car;
                Dirty = true;
                System.Array.Clear(_values, 0, _values.Length);
                _readAfter = Time.time + 0.25f;
            }
            if (Time.time < _readAfter) return;
            if (car != 0 && ReadStages()) Dirty = true;
        }

        // Дополнение к ItemTransform после штатной позы. Старые клиенты читают только позу.
        internal void Write(PacketWriter w)
        {
            w.WriteByte(1).WriteByte(_car).WriteByte((byte)_values.Length);
            foreach (var value in _values) w.WriteByte(value);
            Dirty = false;
        }

        internal void Apply(PacketReader r)
        {
            if (r.Remaining < 3 || r.ReadByte() != 1 || _part == null || _removal == null) return;
            byte car = r.ReadByte(), count = r.ReadByte();
            if (car > 2 || count != _values.Length || r.Remaining != count) return;
            var stages = new byte[count];
            for (int i = 0; i < count; i++)
                if ((stages[i] = r.ReadByte()) > 32) return;
            byte current = CurrentCar();
            if (car == 0)
            {
                if (current != 0) _removal.SendEvent("REMOVE");
            }
            else if (current != car)
            {
                var slot = _sockets[car];
                if (current != 0 || GameAccess.Player == null || slot == null || slot.Parent == null || slot.Assembly == null ||
                    !slot.Assembly.isActiveAndEnabled || _part.transform.IsChildOf(GameAccess.Player.transform)) return;
                var rb = _part.GetComponent<Rigidbody>();
                if (rb == null) return;
                bool wasKinematic = rb.isKinematic;
                var position = rb.position;
                var rotation = rb.rotation;
                var previous = slot.Part.Value;
                rb.isKinematic = true;
                var pivot = slot.Parent.transform;
                _part.transform.position = rb.position = pivot.position;
                _part.transform.rotation = rb.rotation = pivot.rotation;
                slot.Part.Value = _part;
                slot.Assembly.SendEvent("ASSEMBLE");
                if (CurrentCar() != car)
                {
                    slot.Part.Value = previous;
                    _part.transform.position = rb.position = position;
                    _part.transform.rotation = rb.rotation = rotation;
                    rb.isKinematic = wasKinematic;
                    return;
                }
            }
            _car = CurrentCar();
            _target = _car == 0 ? null : stages;
            _deadline = Time.time + 5f;
            Dirty = false;
        }
    }
}
