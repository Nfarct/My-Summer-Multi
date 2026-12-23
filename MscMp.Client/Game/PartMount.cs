using System.Collections.Generic;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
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
        private PlayMakerFSM[] _engineTriggers;

        private float _deadline, _readAfter;
        private byte _car;
        private Socket _pending;
        private GameObject _previous;
        private bool _wasKinematic;
        private Vector3 _position;
        private Quaternion _rotation;
        private float _pendingUntil;
        private bool _removeAfterMount;
        private Joint _settlingJoint;
        private float _force, _torque, _restoreAt;
        internal bool Dirty { get; private set; }
        internal bool Pending { get { return _pending != null; } }
        internal bool Installed { get { return CurrentCar() != 0; } }

        // The block has no Removal FSM. Its three screws live on the
        // subframe. Turning the first screw makes BoltCheck attach the engine.
        private static PartMount Engine(GameObject block, PlayMakerFSM check)
        {
            var pivot = Variable(check, "Pivot");
            var car = VehicleRegistry.Get((int)VehicleId.Satsuma);
            if (pivot == null || car == null || !pivot.transform.IsChildOf(car.transform)) return null;
            var frame = pivot.transform.parent.Find("_Motor");
            if (frame == null) return null;
            var mount = new PartMount(block, check);
            var triggers = new List<PlayMakerFSM>();
            foreach (var f in frame.GetComponentsInChildren<PlayMakerFSM>(true))
            {
                if (f.FsmName == "Assembly") triggers.Add(f);
                if (f.FsmName != "Screw" || Variable(f, "PartAssembled") != block) continue;
                var stage = f.Fsm.Variables.FindFsmInt("Stage");
                if (stage == null) return null;
                mount._bolts.Add(f);
                mount._stages.Add(stage);
            }
            if (mount._bolts.Count != 3 || triggers.Count != 3) return null;
            mount._values = new byte[3];
            mount._engineTriggers = triggers.ToArray();
            mount._sockets[1] = new Socket { Car = 1, Parent = pivot, Assembly = check };
            return mount;
        }

        private void AlignEngine()
        {
            var pivot = _pending.Parent.transform;
            _part.transform.position = pivot.position;
            _part.transform.rotation = pivot.rotation;
            foreach (var trigger in _engineTriggers)
                if (trigger.isActiveAndEnabled && trigger.ActiveStateName != "Ready") trigger.SendEvent("ASSEMBLE");
            for (int i = 0; i < _bolts.Count && _pending != null; i++)
                if (_target[i] > 0 && _stages[i].Value == 0 && _bolts[i].isActiveAndEnabled &&
                    _bolts[i].ActiveStateName == "Idle") _bolts[i].SendEvent("TIGHTEN");
        }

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
            var car = VehicleRegistry.Get((int)VehicleId.Satsuma2);
            if (car == null || !slot.Assembly.isActiveAndEnabled) return;
            var original = VehicleRegistry.Get((int)VehicleId.Satsuma);
            foreach (var fsm in _part.GetComponents<PlayMakerFSM>())
            {
                foreach (var variable in fsm.Fsm.Variables.GameObjectVariables)
                {
                    if (variable.Value == null || original == null) continue;
                    var child = variable.Value.transform;
                    if (!child.IsChildOf(original.transform)) continue;
                    var target = Counterpart(child, original.transform, car.transform);
                    if (target != null) variable.Value = target.gameObject;
                }
            }
            BindJoints(slot.Assembly, car);
            foreach (var f in _part.GetComponentsInChildren<PlayMakerFSM>(true))
            {
                if (f.FsmName != "Use") continue;
                if (!f.Fsm.Initialized) f.Fsm.Init(f);
                var lid = f.Fsm.Variables.FindFsmGameObject("Bootlid");
                if (lid != null && _part.name.StartsWith("bootlid(")) lid.Value = _part;
                BindJoints(f, car);
            }
            foreach (var state in slot.Assembly.Fsm.States)
            {
                foreach (var action in state.Actions)
                {
                    // The boot lid trigger directly references the original Handles.
                    var activate = action as ActivateGameObject;
                    if (activate != null && activate.gameObject != null)
                    {
                        var target = activate.gameObject.GameObject;
                        if (target != null && !target.UseVariable && target.Value != null)
                        {
                            var childTransform = target.Value.transform;
                            for (var root = childTransform; root != null; root = root.parent)
                            {
                                if (root.name + "_MP2" != _part.name) continue;
                                var copy = Counterpart(childTransform, root, _part.transform);
                                if (copy != null) target.Value = copy.gameObject;
                                break;
                            }
                        }
                    }
                    // The hood uses a direct object comparison instead of a name.
                    var compare = action as GameObjectCompare;
                    if (compare != null && compare.compareTo != null && compare.compareTo.Value != null &&
                        compare.compareTo.Value.name + "_MP2" == _part.name)
                        compare.compareTo = new FsmGameObject { Value = _part };
                    var child = action as HutongGames.PlayMaker.Actions.GetChild;
                    if (child != null && child.childName != null && child.childName.Value + "_MP2" == _part.name)
                        child.childName.Value = _part.name;
                }
            }
        }

        private static Transform Counterpart(Transform child, Transform source, Transform destination)
        {
            if (child == source) return destination;
            var parent = Counterpart(child.parent, source, destination);
            return parent == null ? null : parent.Find(child.name);
        }

        // Never mutate TheCar itself: it is a shared PlayMaker global.
        private static void BindJoints(PlayMakerFSM fsm, GameObject car)
        {
            foreach (var state in fsm.Fsm.States)
                foreach (var action in state.Actions)
                {
                    // Door locks add another FixedJoint through SetProperty.
                    var set = action as SetProperty;
                    if (set != null && set.targetProperty != null && set.targetProperty.PropertyName == "connectedBody")
                    {
                        var value = set.targetProperty.ObjectParameter;
                        if (value != null && value.Value == VehicleRegistry.GetRigidbody((int)VehicleId.Satsuma))
                            set.targetProperty.ObjectParameter = new FsmObject { Value = car.GetComponent<Rigidbody>() };
                    }
                    var joint = action as SetJointConnectedBody;
                    if (joint != null && joint.rigidBody != null && joint.rigidBody.Name == "TheCar")
                        joint.rigidBody = new FsmGameObject { Value = car };
                }
        }

        internal static IEnumerable<GameObject> DatabaseParts()
        {
            // Several scenes also contain a different root named Database.
            var group = GameObject.Find("Database/DatabaseMotor");
            if (group == null) yield break;
            var db = group.transform.parent.gameObject;
            foreach (var f in db.GetComponentsInChildren<PlayMakerFSM>(true))
            {
                if (f.FsmName != "Data" || f.transform.parent == null || f.transform.parent.parent != db.transform) continue;
                var part = Variable(f, "ThisPart");
                if (part != null && part.GetComponent<PlayMakerFSM>() != null) yield return part;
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

        // A loose engine is a tree of parts. Its sockets are under the block,
        // crankshaft, head etc., outside both car hierarchies. Follow only the
        // removal FSM's local trigger, with a pivot on a registered component.
        private static Socket ComponentSocket(GameObject part, PlayMakerFSM removal,
            HashSet<GameObject> registered, Dictionary<GameObject, GameObject> copies)
        {
            var trigger = Variable(removal, "Trigger");
            if (trigger == null) return null;
            var root = trigger.transform;
            while (root != null && !registered.Contains(root.gameObject)) root = root.parent;
            if (root == null || root.gameObject == part) return null;
            bool second = part.name.EndsWith("_MP2", System.StringComparison.Ordinal);
            if (second && !root.name.EndsWith("_MP2", System.StringComparison.Ordinal))
            {
                GameObject copy;
                if (!copies.TryGetValue(root.gameObject, out copy) || copy == null) return null;
                var counterpart = Counterpart(trigger.transform, root, copy.transform);
                if (counterpart == null) return null;
                root = copy.transform;
                trigger = counterpart.gameObject;
            }
            if (second != root.name.EndsWith("_MP2", System.StringComparison.Ordinal)) return null;
            var db = Variable(removal, "db_ThisPart");
            // Headers and the carburetor reference a group of mutually
            // exclusive triggers. Select only the child for this database row.
            foreach (var f in trigger.GetComponentsInChildren<PlayMakerFSM>(true))
            {
                if (f.FsmName != "Assembly") continue;
                var parent = Variable(f, "Parent");
                var value = f.Fsm.Variables.FindFsmGameObject("Part");
                if (parent == null || value == null || !parent.transform.IsChildOf(root)) continue;
                if (db == null || (db != Variable(f, "db_ThisPart") &&
                    db != Variable(f, "db_ThisPart1") && db != Variable(f, "db_ThisPart2"))) continue;
                if (second)
                {
                    // A cloned cover may still point to the original flywheel's
                    // masked bolts. Remap local references, not database globals.
                    foreach (var owner in part.GetComponents<PlayMakerFSM>())
                        foreach (var local in owner.Fsm.Variables.GameObjectVariables)
                        {
                            if (local.Value == null) continue;
                            var node = local.Value.transform;
                            for (var ancestor = node; ancestor != null; ancestor = ancestor.parent)
                            {
                                GameObject destination;
                                if (!copies.TryGetValue(ancestor.gameObject, out destination)) continue;
                                var mapped = Counterpart(node, ancestor, destination.transform);
                                if (mapped != null) local.Value = mapped.gameObject;
                                break;
                            }
                        }
                    removal.Fsm.Variables.FindFsmGameObject("Trigger").Value = trigger;
                    foreach (var name in new[] { "Part1", "Part2" })
                    {
                        var variant = f.Fsm.Variables.FindFsmGameObject(name);
                        GameObject copy;
                        if (variant != null && variant.Value != null && copies.TryGetValue(variant.Value, out copy))
                            variant.Value = copy;
                    }
                }
                return new Socket { Assembly=f, Parent=parent, Part=value,
                    Database=db, Car=(byte)(second ? 2 : 1) };
            }
            return null;
        }

        internal static Dictionary<GameObject, PartMount> Scan(IEnumerable<GameObject> objects)
        {
            var list = new List<Socket>();
            ScanCar(list, VehicleRegistry.Get((int)VehicleId.Satsuma), 1);
            ScanCar(list, VehicleRegistry.Get((int)VehicleId.Satsuma2), 2);
            var results = new Dictionary<GameObject, PartMount>();
            var registered = new HashSet<GameObject>(objects);
            var copies = new Dictionary<GameObject, GameObject>();
            for (int i = 0; i < PartsDoubler.Originals.Count && i < PartsDoubler.Clones.Count; i++)
            {
                var original = PartsDoubler.Originals[i].Value;
                var copy = PartsDoubler.Clones[i].Value;
                if (original != null && copy != null && copy.name == original.name + "_MP2")
                    copies[original] = copy;
            }
            foreach (var go in registered)
            {
                if (go == null) continue;
                foreach (var removal in go.GetComponents<PlayMakerFSM>())
                {
                    if (go.name == "block(Clone)" && removal.FsmName == "BoltCheck")
                    {
                        var engine = Engine(go, removal);
                        if (engine == null) continue;
                        var watcher = go.GetComponent<MountListener>() ?? go.AddComponent<MountListener>();
                        watcher.Mount = engine;
                        engine._car = engine.CurrentCar();
                        engine.ReadStages();
                        results[go] = engine;
                        break;
                    }
                    if (removal.FsmName != "Removal") continue;
                    var db = Variable(removal, "db_ThisPart");
                    PartMount mount = null;
                    foreach (var slot in list)
                    {
                        if (slot.Part.Value != go && (db == null || db != slot.Database)) continue;
                        if (mount == null) mount = new PartMount(go, removal);
                        mount._sockets[slot.Car] = slot;
                    }
                    if (mount == null)
                    {
                        var component = ComponentSocket(go, removal, registered, copies);
                        if (component == null) continue;
                        mount = new PartMount(go, removal);
                        mount._sockets[component.Car] = component;
                    }
                    mount.BindSecondCar();
                    var listener = go.GetComponent<MountListener>();
                    if (listener == null) listener = go.AddComponent<MountListener>();
                    listener.Mount = mount;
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

        // Для деталей с шарниром PlayMaker создаёт joint, затем через Wait
        // читает Part и только тогда меняет родителя и включает Removal.
        private void Rollback()
        {
            RestoreJoint();
            var slot = _pending;
            _pending = null;
            _target = null;
            if (_part == null || CurrentCar() != 0) return;
            if (_engineTriggers == null)
            {
                if (slot.Part.Value != _part) return;
                slot.Part.Value = _previous;
            }
            var rb = _part.GetComponent<Rigidbody>();
            if (rb == null) return;
            _part.transform.position = rb.position = _position;
            _part.transform.rotation = rb.rotation = _rotation;
            rb.isKinematic = _wasKinematic;
        }

        internal void ParentChanged()
        {
            // Local assembly reparents inside PlayMaker, before the next physics
            // step. The 15 Hz network poll can miss a joint broken in that step.
            var parent = _part.transform.parent;
            for (int i = 1; i <= 2; i++)
                if (_sockets[i] != null && _sockets[i].Parent != null && parent == _sockets[i].Parent.transform)
                {
                    StabilizeJoint();
                    return;
                }
        }

        private void StabilizeJoint()
        {
            var joint = _part.GetComponent<Joint>();
            if (joint == null || joint == _settlingJoint) return;
            RestoreJoint();
            _settlingJoint = joint;
            _force = joint.breakForce;
            _torque = joint.breakTorque;
            _restoreAt = Time.time + 1.25f;
            joint.breakForce = joint.breakTorque = float.PositiveInfinity;
        }

        internal void CheckJoint()
        {
            if (_settlingJoint != null && Time.time >= _restoreAt) RestoreJoint();
        }

        // Absorb the initial impulse when snapping a remote rigidbody into a
        // socket (especially under a car resting directly on the ground).
        internal void RestoreJoint()
        {
            if (_settlingJoint == null) return;
            if (float.IsPositiveInfinity(_settlingJoint.breakForce)) _settlingJoint.breakForce = _force;
            if (float.IsPositiveInfinity(_settlingJoint.breakTorque)) _settlingJoint.breakTorque = _torque;
            _settlingJoint = null;
        }

        private void Detach()
        {
            RestoreJoint();
            var car = CurrentCar();
            // The clutch cover interprets REMOVE outside "Mouse over" as
            // a request to check the gearbox. Replay the native removal state
            // when the other player has already detached this specific part.
            if (!_part.name.StartsWith("clutch cover plate(", System.StringComparison.Ordinal) ||
                _removal.Fsm.GetState("Gearbox 2") == null ||
                !SceneState.Enter(_removal, "Remove part"))
                _removal.SendEvent("REMOVE");
            if (CurrentCar() == 0) ReleaseLatch(car);
        }

        private void ReleaseLatch(byte car)
        {
            if (car == 0 || _sockets[car] == null || _sockets[car].Parent == null) return;
            var pivot = _sockets[car].Parent.transform;
            // A closed door has a latch as well as a hinge. The native REMOVE
            // event can leave the latch attached to the car after unparenting.
            foreach (var latch in _part.GetComponents<FixedJoint>())
                if (latch.connectedBody != null && pivot.IsChildOf(latch.connectedBody.transform))
                    Object.Destroy(latch);
        }

        internal void Poll()
        {
            byte car = CurrentCar();
            if (_pending != null)
            {
                if (car != _pending.Car)
                {
                    if (Time.time >= _pendingUntil || _removeAfterMount && _engineTriggers != null) Rollback();
                    else if (_engineTriggers != null) AlignEngine();
                    return;
                }
                _pending = null;
                if (_removeAfterMount && _engineTriggers != null)
                    _target = new byte[_values.Length];
                else if (_removeAfterMount)
                {
                    Detach();
                    _target = null;
                    car = CurrentCar();
                }
                _car = car;
            }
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
                if (car == 0) ReleaseLatch(_car);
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
            if (_pending != null)
            {
                if (car == 0 || car == _pending.Car)
                {
                    _removeAfterMount = car == 0;
                    _target = stages;
                    _deadline = Time.time + 5f;
                }
                return;
            }
            byte current = CurrentCar();
            if (car == 0)
            {
                if (current != 0 && _engineTriggers != null)
                {
                    // BoltCheck removes the assembly after the last screw.
                    _target = new byte[_values.Length];
                    _deadline = Time.time + 5f;
                    Dirty = false;
                    return;
                }
                if (current != 0) Detach();
            }
            else if (current != car)
            {
                var slot = _sockets[car];
                if (current != 0 || GameAccess.Player == null || slot == null || slot.Parent == null || slot.Assembly == null ||
                    !slot.Assembly.isActiveAndEnabled || _part.transform.IsChildOf(GameAccess.Player.transform)) return;
                var rb = _part.GetComponent<Rigidbody>();
                if (rb == null) return;
                _pending = slot;
                _removeAfterMount = false;
                _pendingUntil = Time.time + 1f;
                _wasKinematic = rb.isKinematic;
                _position = rb.position;
                _rotation = rb.rotation;
                if (_engineTriggers == null) _previous = slot.Part.Value;
                if (!rb.isKinematic) rb.velocity = rb.angularVelocity = Vector3.zero;
                rb.isKinematic = true;
                var pivot = slot.Parent.transform;
                _part.transform.position = rb.position = pivot.position;
                _part.transform.rotation = rb.rotation = pivot.rotation;
                if (_engineTriggers != null)
                {
                    _target = stages;
                    _pendingUntil = Time.time + 3f;
                    _deadline = Time.time + 6f;
                    Dirty = false;
                    AlignEngine();
                    return;
                }
                slot.Part.Value = _part;
                slot.Assembly.SendEvent("ASSEMBLE");
                StabilizeJoint();
                if (CurrentCar() != car)
                {
                    _target = stages;
                    _deadline = Time.time + 5f;
                    Dirty = false;
                    return;
                }
                _pending = null;
            }
            _car = CurrentCar();
            _target = _car == 0 ? null : stages;
            _deadline = Time.time + 5f;
            Dirty = false;
        }
    }

    internal sealed class MountListener : MonoBehaviour
    {
        internal PartMount Mount;
        private void OnTransformParentChanged() { if (Mount != null) Mount.ParentChanged(); }
        private void FixedUpdate() { if (Mount != null) Mount.CheckJoint(); }
        private void OnDisable() { if (Mount != null) Mount.RestoreJoint(); }
    }
}
