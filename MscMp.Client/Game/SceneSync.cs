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
            public bool Value, Ready;
            public float Quiet;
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
                if (f == null || f.FsmName != "Use" || f.transform.parent == null && !f.gameObject.activeInHierarchy) continue;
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
                if (!_doors.ContainsKey(entry.Key)) _doors.Add(entry.Key, entry);
            }
            MscMpClient.LogLine("Двери и выключатели: " + Count);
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
                bool open = d.Flag != null && d.Flag.Value;
                var q = physical ? d.Hinge.localRotation : Quaternion.identity;
                InteractionState incoming;
                if (_pending.TryGetValue(d.Key, out incoming))
                {
                    if (d.Ready && open == incoming.Open && (!physical || !incoming.Angle ||
                        Quaternion.Angle(q, new Quaternion(incoming.Rotation.X, incoming.Rotation.Y, incoming.Rotation.Z, incoming.Rotation.W)) < .1f))
                    { _pending.Remove(d.Key); continue; }
                    if (d.Flag != null && open != incoming.Open &&
                        !SceneState.Enter(d.Fsm, incoming.Open ? d.Open : d.Close)) continue;
                    // Some switches only flip their flag in the preceding Position state.
                    if (d.Flag != null && (d.Open == "ON" || d.Flag.Name == "On")) d.Flag.Value = incoming.Open;
                    if (incoming.Angle && physical)
                    {
                        var a = incoming.Rotation;
                        q = new Quaternion(a.X, a.Y, a.Z, a.W);
                        d.Hinge.localRotation = q;
                        var rb = d.Hinge.GetComponent<Rigidbody>();
                        if (rb != null && !rb.isKinematic) rb.angularVelocity = Vector3.zero;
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
