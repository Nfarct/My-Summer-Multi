using System;
using System.Collections.Generic;
using System.Reflection;
using HutongGames.PlayMaker;
using UnityEngine;
using MscMp.Shared;
using MscMp.Client.Net;

namespace MscMp.Client.Game
{
    internal static class SceneState
    {
        // This PlayMaker build exposes ChangeState(event), not SetState(name).
        private static readonly MethodInfo Switch = typeof(Fsm).GetMethod("SwitchState",
            BindingFlags.NonPublic | BindingFlags.Instance, null, new[] { typeof(FsmState) }, null);

        internal static bool Enter(PlayMakerFSM f, string name)
        {
            var target = f.Fsm.GetState(name);
            if (target == null || Switch == null || f.Fsm.IsSwitchingState) return false;
            Switch.Invoke(f.Fsm, new object[] { target });
            return true;
        }
    }

    internal sealed class SceneSync
    {
        private class Door
        {
            public string Key, Open, Close;
            public PlayMakerFSM Fsm;
            public FsmBool Flag;
            public Transform Hinge;
            public Quaternion Last;
            public bool Value, Ready, SideDoor, Boot;
            public float Quiet, RelatchAt;
        }

        private readonly MpConnection _net;
        private readonly Dictionary<string, Door> _doors = new Dictionary<string, Door>();
        private readonly Dictionary<string, InteractionState> _pending = new Dictionary<string, InteractionState>();
        private float _timer;
        internal int Count { get { return _doors.Count; } }
        internal SceneSync(MpConnection net) { _net = net; }
        internal void Reset() { _pending.Clear(); _doors.Clear(); }
        internal void Receive(PacketReader r)
        {
            var state = InteractionState.Read(r);
            if (state == null) return;
            // A delayed echo must not pull a moving door back to an old angle.
            // It supersedes any older remote command still waiting in this frame.
            if (state.Origin >= 0 && state.Origin == _net.PlayerId) _pending.Remove(state.Key);
            else _pending[state.Key] = state;
        }

        private static string Key(Transform t)
        {
            string key = t.name;
            // Parts can be reparented to a car after installation.
            while (t.parent != null && !t.name.Contains("(Clone)"))
            {
                t = t.parent;
                key = t.name + "/" + key;
            }
            return key;
        }

        internal void Scan()
        {
            _doors.Clear();
            _timer = .9f;
            foreach (var f in Resources.FindObjectsOfTypeAll<PlayMakerFSM>())
            {
                if (f == null || f.transform.parent == null && !f.gameObject.activeInHierarchy) continue;
                if (f.FsmName == "Switch" || f.FsmName == "Use" && f.name == "Switch")
                {
                    var path = Key(f.transform);
                    bool valve = path == "YARD/Building/BATHROOM/Shower/Valve" && f.FsmName == "Switch";
                    bool diverter = path == "YARD/Building/BATHROOM/Shower/Switch" && f.FsmName == "Use";
                    if (valve || diverter)
                    {
                        var toggle = f.Fsm.Variables.FindFsmBool(valve ? "Valve" : "ShowerSwitch");
                        string on = valve ? "ON" : "Shower", off = valve ? "OFF" : "State 1";
                        if (toggle != null && f.Fsm.GetState(on) != null && f.Fsm.GetState(off) != null)
                            _doors[path] = new Door { Key = path, Fsm = f, Flag = toggle, Open = on, Close = off };
                        continue;
                    }
                }
                if (f.FsmName != "Use") continue;
                var v = f.Fsm.Variables;
                var flag = v.FindFsmBool("DoorOpen") ?? v.FindFsmBool("Open") ?? v.FindFsmBool("SwitchOn") ?? v.FindFsmBool("Switch");
                if (f.name == "flashlight(itemx)") flag = v.FindFsmBool("On");
                bool garage = f.name == "Coll" && Key(f.transform).Contains("GarageDoors/");
                if (flag == null && !garage) continue;
                var entry = new Door { Key = Key(f.transform), Flag = flag, Fsm = f };
                string[] pairs = { "Open door", "Close door", "Open hood", "Close hood", "Open hood 2", "Close hood 2", "ON", "OFF", "Open", "Close" };
                for (int i = 0; i < pairs.Length; i += 2)
                    if (f.Fsm.GetState(pairs[i]) != null && f.Fsm.GetState(pairs[i + 1]) != null)
                    {
                        entry.Open = pairs[i]; entry.Close = pairs[i + 1]; break;
                    }
                if (entry.Open == null || entry.Key.Length > 240) continue;
                var door = v.FindFsmGameObject("Door") ?? v.FindFsmGameObject("Bootlid") ?? v.FindFsmGameObject("Hood");
                var hinge = door != null && door.Value != null ? door.Value.transform : f.transform;
                if (garage || hinge.GetComponent<HingeJoint>() != null || hinge.name.Contains("(Clone)"))
                    entry.Hinge = hinge;
                entry.SideDoor = entry.Open == "Open door" &&
                    (entry.Key.StartsWith("door left(Clone)", StringComparison.Ordinal) ||
                     entry.Key.StartsWith("door right(Clone)", StringComparison.Ordinal));
                entry.Boot = entry.Key.StartsWith("bootlid(Clone)", StringComparison.Ordinal) &&
                    entry.Key.EndsWith("/Handles", StringComparison.Ordinal);
                if (!_doors.ContainsKey(entry.Key)) _doors.Add(entry.Key, entry);
            }
            MscMpClient.LogLine("Двери и выключатели: " + Count);
        }

        private static void Align(Transform hinge, Quaternion rotation)
        {
            hinge.localRotation = rotation;
            var rb = hinge.GetComponent<Rigidbody>();
            if (rb == null || rb.isKinematic) return;
            rb.rotation = hinge.rotation;
            rb.angularVelocity = Vector3.zero;
        }

        private static void ClosePanel(Door door)
        {
            Align(door.Hinge, Quaternion.identity);
            if (!door.SideDoor) return;
            // "Reset 2" can lock an open door at its travel limit. Closing
            // from there must release that stop before adding the new latch.
            foreach (var old in door.Hinge.GetComponents<FixedJoint>())
                if (old.connectedBody != null && door.Hinge.IsChildOf(old.connectedBody.transform))
                    UnityEngine.Object.Destroy(old);
            door.RelatchAt = Time.time + .12f;
        }

        internal void Update(float dt)
        {
            _timer -= dt;
            if (_timer > 0) return;
            _timer = .05f;
            foreach (var d in _doors.Values)
            {
                if (d.Fsm == null || !d.Fsm.enabled || !d.Fsm.gameObject.activeInHierarchy) continue;
                bool physical = d.Hinge != null && d.Hinge.GetComponent<HingeJoint>() != null;
                if (d.Flag == null && !physical) continue;
                // The native door action assumes the hinge is still present.
                // A loose Satsuma door may lose it before Use disables itself.
                bool panel = d.SideDoor || d.Boot;
                if (panel && !physical) continue;
                bool open = d.Flag != null && d.Flag.Value;
                var q = physical ? d.Hinge.localRotation : Quaternion.identity;
                // Drop on the boot lid can finish at the stop without clearing
                // Open. Only infer closure after seeing the lid swing away.
                if (d.Boot && d.Ready && d.Value && open &&
                    Quaternion.Angle(d.Last, Quaternion.identity) > 10f &&
                    Quaternion.Angle(q, Quaternion.identity) < 2f)
                {
                    open = d.Flag.Value = false;
                    SceneState.Enter(d.Fsm, d.Close);
                }
                if (panel && !open)
                {
                    if (d.Ready && d.Value) ClosePanel(d);
                    if (d.RelatchAt > 0f)
                    {
                        Align(d.Hinge, Quaternion.identity);
                        var body = d.Hinge.GetComponent<Rigidbody>();
                        var car = d.Hinge.GetComponent<HingeJoint>().connectedBody;
                        if (car != null && body != null && !body.isKinematic)
                        {
                            body.velocity = car.GetPointVelocity(body.position);
                            body.angularVelocity = car.angularVelocity;
                        }
                        if (Time.time >= d.RelatchAt)
                        {
                            if (d.Hinge.GetComponent<FixedJoint>() == null)
                                SceneState.Enter(d.Fsm, d.Close);
                            d.RelatchAt = 0f;
                        }
                    }
                    q = Quaternion.identity;
                }
                else d.RelatchAt = 0f;
                InteractionState incoming;
                if (_pending.TryGetValue(d.Key, out incoming))
                {
                    if (d.Ready && open == incoming.Open && (!physical || !incoming.Angle ||
                        Quaternion.Angle(q, new Quaternion(incoming.Rotation.X, incoming.Rotation.Y, incoming.Rotation.Z, incoming.Rotation.W)) < .1f))
                    { _pending.Remove(d.Key); continue; }
                    // Seat the closed panel before the native FSM creates
                    // its latch. Otherwise it can lock at the last open angle.
                    if (panel && open && !incoming.Open) ClosePanel(d);
                    if (d.Flag != null && open != incoming.Open &&
                        !SceneState.Enter(d.Fsm, incoming.Open ? d.Open : d.Close)) continue;
                    // Open/Close can be animation-only. Remote replay skips
                    // the earlier BoolFlip on tool cases, traps and the Gifu valve.
                    if (d.Flag != null && (panel || d.Open == "ON" || d.Open == "Open" || d.Open == "Shower"))
                        d.Flag.Value = incoming.Open;
                    if (incoming.Angle && physical)
                    {
                        var a = incoming.Rotation;
                        q = panel && !incoming.Open ? Quaternion.identity : new Quaternion(a.X, a.Y, a.Z, a.W);
                        Align(d.Hinge, q);
                    }
                    _pending.Remove(d.Key);
                    d.Quiet = Time.time + .25f;
                    d.Value = incoming.Open; d.Last = q; d.Ready = true;
                    continue;
                }
                if (d.Ready && open == d.Value && Time.time < d.Quiet) { d.Last = q; continue; }
                if (!d.Ready || d.Value != open || physical && Quaternion.Angle(d.Last, q) > 1.5f)
                {
                    bool publish = d.Ready || _net.IsClockAuthority;
                    d.Ready = true; d.Value = open; d.Last = q;
                    if (publish)
                    {
                        var msg = new InteractionState
                        {
                            Key = d.Key,
                            Open = open,
                            Angle = physical,
                            Rotation = new NetQuaternion(q.x, q.y, q.z, q.w)
                        };
                        _net.SendTcp(MsgType.Interaction, msg.Write);
                    }
                }
            }
        }
    }
}
