using System;
using System.Collections.Generic;
using HutongGames.PlayMaker;
using MscMp.Client.Net;
using MscMp.Shared;
using UnityEngine;

namespace MscMp.Client.Game
{
    internal sealed class ServiceSync
    {
        private sealed class Binding
        {
            internal ServiceValue State;
            internal Func<float> Read;
            internal Action<float> Write;
            internal float Epsilon;
            internal bool Seed, Fluid;
            internal float Previous;
        }

        // The game derives Bolted from the Screw FSM. Setting just the database
        // flag is overwritten on the next physics step for terminals and starter.
        private sealed class WireBolt
        {
            internal PlayMakerFSM Fsm;
            internal FsmInt Stage;
            private int _target = -1;
            private float _deadline;

            internal float Read()
            {
                return _target < 0 ? Stage.Value : _target;
            }

            internal void Request(float value)
            {
                _target = (int)value;
                _deadline = 0;
            }

            internal void Update()
            {
                if (_target < 0 || Fsm == null) return;
                // The replay may arrive before the electrical part is active.
                if (!Fsm.isActiveAndEnabled) { _deadline = 0; return; }
                if (_deadline == 0) _deadline = Time.time + 5;
                int diff = _target - Stage.Value;
                if (diff == 0 || Time.time > _deadline) { _target = -1; return; }
                if (Fsm.ActiveStateName == "Idle") Fsm.SendEvent(diff > 0 ? "TIGHTEN" : "UNTIGHTEN");
            }
        }

        private readonly List<WireBolt> _bolts = new List<WireBolt>();

        private void Terminal(GameObject car, byte id, string name, string path)
        {
            var t = car.transform.Find("Wiring/Parts/" + path);
            if (t == null) return;
            foreach (var f in t.GetComponents<PlayMakerFSM>())
            {
                if (f.FsmName != "Screw") continue;
                var stage = f.Fsm.Variables.FindFsmInt("Stage");
                if (stage == null) continue;
                var bolt = new WireBolt { Fsm = f, Stage = stage };
                _bolts.Add(bolt);
                Bind(id, "Terminal/" + name, bolt.Read, bolt.Request, .5f);
            }
        }

        private readonly MpConnection _net;
        private readonly VehicleSync _vehicles;
        private readonly Dictionary<string, Binding> _fields = new Dictionary<string, Binding>();
        private readonly Dictionary<string, ServiceValue> _pending = new Dictionary<string, ServiceValue>();
        private readonly Dictionary<int, BodyPatch> _patches = new Dictionary<int, BodyPatch>();
        private TowSync _tow;
        private BodySync _body;
        private float _next, _nextBody;
        private bool _ready, _loading;

        internal ServiceSync(MpConnection net, VehicleSync vehicles)
        {
            _net = net;
            _vehicles = vehicles;
            Reset();
        }

        internal void Reset()
        {
            _fields.Clear();
            _bolts.Clear();
            _pending.Clear();
            _patches.Clear();
            _tow = new TowSync(_net, _vehicles);
            _body = new BodySync();
            _ready = _loading = false;
        }

        internal void Scan()
        {
            // GameLoad can run before the save FSMs and cloned car have finished Awake.
            _loading = true;
            _next = Time.time + 1.5f;
        }

        internal void Receive(MsgType type, PacketReader r)
        {
            if (type == MsgType.Tow) _tow.Receive(TowLink.Read(r));
            else if (type == MsgType.UdpTowed) _tow.Pose(r.ReadInt32(), VehicleNetState.Deserialize(r));
            else if (type == MsgType.BodyPatch)
            {
                var patch = BodyPatch.Read(r);
                if (patch != null) _patches[patch.Id] = patch;
            }
            else
            {
                var value = ServiceValue.Read(r, true);
                if (value == null) return;
                if (r.Remaining == 4 && r.ReadInt32() == _net.PlayerId) _pending.Remove(value.Id);
                else _pending[value.Id] = value;
            }
        }

        private void Bind(byte id, string key, Func<float> read, Action<float> write, float epsilon)
        {
            var v = new ServiceValue { Vehicle = id, Key = key, Value = read() };
            _fields[v.Id] = new Binding { State = v, Read = read, Write = write, Epsilon = epsilon,
                Seed = _net.IsClockAuthority, Previous = v.Value,
                Fluid = key.StartsWith("Fluid/", StringComparison.Ordinal) || key.StartsWith("Tank/", StringComparison.Ordinal) };
        }

        private void Number(byte id, string key, FsmFloat f, float epsilon)
        {
            if (f != null) Bind(id, key, () => f.Value, x => f.Value = x, epsilon);
        }

        private void Integer(byte id, string key, FsmInt f)
        {
            if (f != null) Bind(id, key, () => f.Value, x => f.Value = (int)x, .5f);
        }

        private void Flag(byte id, string key, FsmBool f, Action<bool> changed = null)
        {
            if (f == null) return;
            Bind(id, key, () => f.Value ? 1f : 0f, x =>
            {
                bool on = x != 0;
                if (on == f.Value) return;
                f.Value = on;
                if (changed != null) changed(on);
            }, .5f);
        }

        private static FsmVariables Variables(GameObject root, string path, string name)
        {
            var t = root.transform.Find(path);
            if (t != null)
                foreach (var f in t.GetComponents<PlayMakerFSM>())
                    if (f.FsmName == name) return f.Fsm.Variables;
            return null;
        }

        private static void Show(FsmGameObject obj, bool on)
        {
            if (obj != null && obj.Value != null) obj.Value.SetActive(on);
        }

        private void Database(GameObject db)
        {
            foreach (var f in db.GetComponentsInChildren<PlayMakerFSM>(true))
            {
                if (f.FsmName != "Data" || f.transform.parent == null || f.transform.parent.parent != db.transform) continue;
                string group = f.transform.parent.name;
                var v = f.Fsm.Variables;
                if (group == "DatabaseWiring")
                {
                    Flag(0, "Wire/" + f.name + "/Bolted", v.FindFsmBool("Bolted"));
                    Flag(0, "Wire/" + f.name + "/Installed", v.FindFsmBool("Installed"), installed =>
                    {
                        if (installed && SceneState.Enter(f, "Installed")) return;
                        Show(v.FindFsmGameObject("ActivateThis"), installed);
                        Show(v.FindFsmGameObject("Triggers"), !installed);
                    });
                    continue;
                }
                if (group != "DatabaseMotor" && group != "DatabaseMechanics" &&
                    group != "DatabaseBody" && group != "DatabaseOrders") continue;
                if (group == "DatabaseMotor" && f.name == "Distributor")
                {
                    var spark = v.FindFsmFloat("SparkAngle");
                    var partRef = v.FindFsmGameObject("ThisPart");
                    if (spark != null)
                        Bind(0, "Timing/Distributor", () => spark.Value, degrees =>
                        {
                            spark.Value = degrees;
                            if (partRef == null || partRef.Value == null) return;
                            foreach (var hand in partRef.Value.GetComponents<PlayMakerFSM>())
                            {
                                if (hand.FsmName != "HandRotate") continue;
                                var rotation = hand.Fsm.Variables.FindFsmFloat("Rotation");
                                if (rotation != null) rotation.Value = degrees;
                            }
                            // HandRotate uses the pivot's local Z as the starting
                            // angle for the next turn. Leave the Data FSM running.
                            var pivot = partRef.Value.transform.Find("Pivot");
                            if (pivot != null) pivot.localRotation = Quaternion.Euler(0f, 0f, degrees);
                        }, .01f);
                }
                if (group == "DatabaseMotor" && f.name == "CamshaftGear")
                {
                    var angle = v.FindFsmFloat("Angle");
                    var index = v.FindFsmInt("Int");
                    var mesh = v.FindFsmGameObject("Mesh");
                    var gear = v.FindFsmGameObject("ThisPart");
                    // Unity's Euler X folds after 90 degrees. The game can
                    // report Angle=0 at both 0 and 180 degrees of mesh rotation.
                    // Preserve the actual turn separately from the simulation.
                    if (mesh != null && mesh.Value != null)
                        Bind(0, "Timing/GearMesh", () =>
                        {
                            if (mesh.Value == null) return 0f;
                            var q = mesh.Value.transform.localRotation;
                            return Mathf.Repeat(Mathf.Atan2(q.x, q.w) * 2f * Mathf.Rad2Deg, 360f);
                        }, degrees =>
                        {
                            if (mesh.Value != null)
                                mesh.Value.transform.localRotation = Quaternion.Euler(degrees, 0f, 0f);
                        }, .1f);
                    if (angle != null && index != null)
                        Bind(0, "Timing/CamshaftGear", () => angle.Value, degrees =>
                        {
                            angle.Value = degrees;
                            index.Value = Mathf.RoundToInt(degrees);
                            // The installed gear only reads the database in its
                            // initial Set angle state. Do not restart BoltCheck
                            // on a tightened gear just to refresh its mesh.
                            if (gear == null || gear.Value == null) return;
                            foreach (var check in gear.Value.GetComponents<PlayMakerFSM>())
                            {
                                if (check.FsmName != "BoltCheck") continue;
                                var current = check.Fsm.Variables.FindFsmFloat("Angle");
                                if (current != null) current.Value = degrees;
                            }
                        }, .01f);
                }
                string part = group.Substring("Database".Length) + "/" + f.name;
                Flag(0, "Damage/" + part, v.FindFsmBool("Damaged"), broken =>
                {
                    Show(v.FindFsmGameObject("DamagedObject"), broken);
                    Show(v.FindFsmGameObject("NewObject"), !broken);
                });
                Number(0, "Wear/" + part, v.FindFsmFloat("Wear"), .02f);
                switch (part)
                {
                    case "Motor/Oilpan": Fluid(v, part, "Oil", "OilGrade", "OilContamination"); break;
                    case "Mechanics/ClutchMasterCylinder": Fluid(v, part, "ClutchFluid"); break;
                    case "Mechanics/BrakeMasterCylinder": Fluid(v, part, "BrakeFluidF", "BrakeFluidR"); break;
                    case "Mechanics/Radiator":
                    case "Orders/Racing Radiator": Fluid(v, part, "Water"); break;
                    case "Mechanics/FuelTank":
                        Fluid(v, part, "FluidGasoline", "FluidDiesel", "FluidOil", "FluidCoolant", "FluidUrine");
                        break;
                }
            }
        }

        private void Fluid(FsmVariables vars, string part, params string[] names)
        {
            foreach (string name in names) Number(0, "Fluid/" + part + "/" + name, vars.FindFsmFloat(name), name.StartsWith("Brake", StringComparison.Ordinal) ? .0001f : .001f);
        }

        private void Engine(byte id, GameObject car)
        {
            var ignition = Variables(car, "Dashboard/Steering/steering_column2/IgnitionSatsuma", "UseNew");
            if (ignition != null)
            {
                Flag(id, "Engine/ACC", ignition.FindFsmBool("ACC"));
                Flag(id, "Engine/MotorOn", ignition.FindFsmBool("MotorOn"));
                Integer(id, "Engine/Key", ignition.FindFsmInt("Key"));
            }
            const string starterPath = "CarSimulation/Car/Starter";
            var starter = Variables(car, starterPath, "Starter");
            if (starter != null)
                foreach (string key in new[] { "ACC", "ElectricsON", "Starting", "ShutOff" })
                    Flag(id, "Engine/Starter/" + key, starter.FindFsmBool(key));
            var push = Variables(car, starterPath, "Pushstart");
            if (push != null) Flag(id, "Engine/Running", push.FindFsmBool("EngineRunning"));
            var wear = Variables(car, "CarSimulation/MechanicalWear", "Data");
            if (wear == null) return;
            Integer(id, "Wear/GearboxDamageType", wear.FindFsmInt("GearboxDamageType"));
            foreach (var f in wear.FloatVariables)
                if (f.Name.StartsWith("Wear", StringComparison.Ordinal)) Number(id, "Wear/" + f.Name, f, .02f);
        }

        private void BindWell(int index)
        {
            var obj = GameObject.Find("JOBS/HouseShit" + index + "/WasteWell_2000litre/Shit/Level" +
                index + "/ShitLevelTrigger");
            if (obj == null) return;
            foreach (var fsm in obj.GetComponents<PlayMakerFSM>())
            {
                if (fsm.FsmName != "Level") continue;
                var vars = fsm.Fsm.Variables;
                var height = vars.FindFsmFloat("ShitLevel");
                var surface = vars.FindFsmGameObject("Level");
                if (height == null || surface == null || surface.Value == null) continue;
                // The normal refill state adds to the stored height and can
                // trigger a phone call. Replaying a level must do neither.
                Bind(ServiceValue.World, "Well/" + index, () => height.Value, value =>
                {
                    height.Value = value;
                    if (surface.Value == null) return;
                    var point = surface.Value.transform.localPosition;
                    point.y = value;
                    surface.Value.transform.localPosition = point;
                }, .01f);
                return;
            }
        }

        private void BindDial(string path, string key, string field)
        {
            var obj = GameObject.Find("YARD/Building/" + path);
            if (obj == null) return;
            foreach (var fsm in obj.GetComponents<PlayMakerFSM>())
            {
                if (fsm.FsmName != "Screw" || fsm.Fsm.GetState("Screw") == null ||
                    fsm.Fsm.GetState("Unscrew") == null) continue;
                var vars = fsm.Fsm.Variables;
                var position = vars.FindFsmFloat(field);
                var step = vars.FindFsmFloat("ScrewAmount");
                if (position == null || step == null) continue;
                Bind(ServiceValue.World, key, () => position.Value, target =>
                {
                    if (fsm == null || !fsm.isActiveAndEnabled || step.Value <= 0f) return;
                    float before = position.Value;
                    if (Mathf.Abs(before - target) < .05f) return;
                    // Re-enter one native step ending at the transmitted angle.
                    // This updates the knob mesh and the stove simulation together.
                    bool increase = target >= step.Value;
                    position.Value = target + (increase ? -step.Value : step.Value);
                    if (!SceneState.Enter(fsm, increase ? "Screw" : "Unscrew")) position.Value = before;
                }, .1f);
                return;
            }
        }

        private void Initialize()
        {
            _loading = false;
            for (int i = 1; i <= 5; i++) BindWell(i);
            BindDial("SAUNA/Sauna/Kiuas/ButtonPower", "Sauna/Power", "Rot");
            BindDial("SAUNA/Sauna/Kiuas/ButtonTime", "Sauna/Timer", "Timer");
            foreach (string knob in new[] { "Power1", "Power2", "Power3", "Power4" })
                BindDial("KITCHEN/OvenStove/Knob" + knob, "Stove/" + knob, "Rot");
            // Find("Database") can also resolve to the house fuse panel.
            var group = GameObject.Find("Database/DatabaseMotor");
            if (group != null) Database(group.transform.parent.gameObject);
            Number(0, "Engine/Temperature", PlayMakerGlobals.Instance.Variables.FindFsmFloat("EngineTemp"), .15f);
            for (byte id = 0; id < (byte)VehicleId.Count; id++)
            {
                var root = VehicleRegistry.Get(id);
                if (root == null) continue;
                if (id <= 1)
                {
                    Engine(id, root);
                    Terminal(root, id, "Positive", "battery_terminal_plus(xxxxx)/Bolts/BoltPM");
                    Terminal(root, id, "Negative", "battery_terminal_minus(xxxxx)/Bolts/BoltPM");
                    Terminal(root, id, "Starter", "wiring_starter(xxxxx)/BoltPM");
                    _body.Scan(root, id);
                    continue;
                }
                var tank = Variables(root, id == (byte)VehicleId.Boat ? "GFX/Motor/Pivot/FuelTank" : "FuelTank", "Data");
                if (tank == null) continue;
                Number(id, "Tank/Level", tank.FindFsmFloat("FuelLevel"), .005f);
                Number(id, "Tank/Oil", tank.FindFsmFloat("FuelOil"), .005f);
            }
            _tow.Scan();
            _ready = true;
            MscMpClient.LogLine("Service bindings: " + _fields.Count);
        }

        private static bool IsEmptyCoolant(Binding b)
        {
            return b.State.Key.EndsWith("/Water", StringComparison.Ordinal) && b.Read() <= .011f;
        }

        internal void Update(float dt)
        {
            if (_loading && Time.time >= _next) Initialize();
            if (!_ready) return;
            _tow.Update();
            foreach (var bolt in _bolts) bolt.Update();
            if (Time.time < _next) return;
            _next = Time.time + .1f;
            foreach (var kv in _pending)
            {
                Binding b;
                if (!_fields.TryGetValue(kv.Key, out b)) continue;
                // A refill or service action may coincide with the driver's
                // next consumption tick. Preserve the local action for sending.
                if (b.Fluid && !b.Seed && Mathf.Abs(b.Read() - b.Previous) >= .02f &&
                    Mathf.Abs(kv.Value.Value - b.State.Value) < .02f && !IsEmptyCoolant(b)) continue;
                b.Seed = false;
                b.Write(kv.Value.Value);
                b.Previous = b.State.Value = b.Read();
            }
            _pending.Clear();
            int budget = 24;
            foreach (var b in _fields.Values)
            {
                var v = b.State;
                float now = b.Read();
                float change = now - b.Previous;
                b.Previous = now;
                if (!b.Seed && Mathf.Abs(now - v.Value) < b.Epsilon) continue;
                int driver = v.Vehicle == ServiceValue.World ? -1 : _vehicles.Driver(v.Vehicle);
                bool passive = driver >= 0 ? driver != _net.PlayerId : !_net.IsClockAuthority;
                // Only one physics simulation spends fuel or drains a leaking part.
                // Keep refills and deliberate servicing by a second player possible.
                bool drain = b.Fluid && change <= 0 && (driver >= 0 || change > -.02f ||
                    IsEmptyCoolant(b));
                // Only the clock authority refills septic tanks. Either
                // player can lower the level using the pump.
                bool refilling = v.Vehicle == ServiceValue.World && v.Key.StartsWith("Well/", StringComparison.Ordinal)
                    && now > v.Value;
                if (passive && (v.Simulated || drain || refilling))
                {
                    b.Seed = false;
                    b.Write(v.Value);
                    b.Previous = v.Value;
                    continue;
                }
                if (b.Seed && budget <= 0) continue;
                b.Seed = false;
                v.Value = now;
                if (!v.Valid()) continue;
                _net.SendTcp(MsgType.Service, v.Write);
                budget--;
            }
            if (Time.time < _nextBody) return;
            _nextBody = Time.time + .25f;
            foreach (var p in _patches.Values) _body.Apply(p);
            _patches.Clear();
            _body.Tick(_net, _vehicles);
        }
    }
}
