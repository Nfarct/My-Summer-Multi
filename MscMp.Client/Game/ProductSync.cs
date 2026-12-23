using System;
using System.Collections.Generic;
using HutongGames.PlayMaker;
using UnityEngine;
using MscMp.Client.Net;
using MscMp.Shared;

namespace MscMp.Client.Game
{
    // New is set by the game's "Create product" action, including when a bag is unpacked.
    internal sealed class ProductSync
    {
        private class Source
        {
            public string Kind;
            public FsmGameObject New;
            public GameObject Prefab, Last;
            public FsmState Spawn;
            public FsmStateAction[] Original;
            public Watch Listener;
        }

        // The game can create several units of the same kind in one frame.
        // Observe the end of each create action, before New can be overwritten.
        private sealed class Watch : FsmStateAction
        {
            public Action Capture;
            public override void OnEnter() { Capture(); Finish(); }
        }

        private void Observe(Source source)
        {
            var obj = source.New.Value;
            if (obj == null || obj == source.Last) return;
            source.Last = obj;
            Track(obj, new ProductState { Kind = source.Kind, Key = "mp/" + Guid.NewGuid().ToString("N") });
        }

        private void Unbind()
        {
            foreach (var src in _sources.Values)
            {
                if (src.Listener == null || src.Spawn == null) continue;
                var actions = src.Spawn.Actions;
                if (actions.Length == src.Original.Length + 1 && actions[actions.Length - 1] == src.Listener)
                    src.Spawn.Actions = src.Original;
                src.Listener.Capture = delegate { };
            }
            _sources.Clear();
        }

        private class Live
        {
            public GameObject Object;
            public ProductState State;
            public FsmFloat Condition;
            public FsmBool Consumed;
            public PlayMakerArrayListProxy Items, Paint;
            public bool Sent;
            public float Start;
        }

        internal readonly StoreSync Store = new StoreSync();
        private readonly MpConnection _net;
        private readonly ItemSync _items;
        private readonly Dictionary<string, Source> _sources = new Dictionary<string, Source>();
        private readonly Dictionary<string, Live> _live = new Dictionary<string, Live>();
        private readonly Dictionary<string, ProductState> _pending = new Dictionary<string, ProductState>();
        // Disconnecting in the game keeps the same scene. Reuse its purchases
        // on replay so repeatedly reconnecting does not duplicate groceries.
        private readonly Dictionary<string, GameObject> _detached = new Dictionary<string, GameObject>();
        private readonly List<string> _gone = new List<string>();
        private GameObject _productList;
        private float _next;
        internal ProductSync(MpConnection net, ItemSync items) { _net = net; _items = items; }

        internal void Reset()
        {
            Store.Reset();
            _gone.Clear();
            foreach (var old in _detached) if (old.Value == null) _gone.Add(old.Key);
            foreach (var key in _gone) _detached.Remove(key);
            foreach (var entry in _live)
            {
                if (entry.Value.Object != null) _detached[entry.Key] = entry.Value.Object;
                _items.Forget(entry.Key);
            }
            Unbind(); _pending.Clear(); _live.Clear(); _next = 0;
        }

        internal void Scan()
        {
            Store.Bind();
            Unbind(); _live.Clear();
            _productList = GameObject.Find("Spawner/ProductNameList");
            foreach (var path in new[] { "Spawner/CreateItems", "Spawner/CreateShoppingbag", "Spawner/CreateSpraycans" })
            {
                var root = GameObject.Find(path);
                if (root == null) continue;
                foreach (var f in root.GetComponents<PlayMakerFSM>())
                {
                    var v = f.Fsm.Variables;
                    var prefab = v.FindFsmGameObject("CreatePrefab");
                    var output = v.FindFsmGameObject("New");
                    if (prefab == null || prefab.Value == null || output == null) continue;
                    var source = new Source
                    {
                        Kind = f.FsmName,
                        Prefab = prefab.Value,
                        New = output,
                        Last = output.Value,
                        Spawn = f.Fsm.GetState("Create product")
                    };
                    _sources[f.FsmName] = source;
                    if (source.Spawn == null) continue;
                    source.Original = source.Spawn.Actions;
                    source.Listener = new Watch { Capture = delegate { Observe(source); } };
                    source.Listener.Init(source.Spawn);
                    var actions = new List<FsmStateAction>(source.Original);
                    actions.Add(source.Listener);
                    source.Spawn.Actions = actions.ToArray();
                }
            }
            MscMpClient.LogLine("Шаблоны покупок: " + _sources.Count);
        }

        private Live Track(GameObject go, ProductState state)
        {
            var obj = new Live { Object = go, State = state, Start = Time.time };
            foreach (var f in go.GetComponents<PlayMakerFSM>())
                if (f.FsmName == "Use")
                {
                    var v = f.Fsm.Variables;
                    obj.Consumed = v.FindFsmBool("ItemConsumed") ?? v.FindFsmBool("Consumed");
                    obj.Condition = v.FindFsmFloat("Condition");
                    var list = v.FindFsmGameObject("ProductSpawner");
                    if (list != null && _productList != null) list.Value = _productList;
                }
            foreach (var a in go.GetComponents<PlayMakerArrayListProxy>())
            {
                if (a.referenceName == "Items") obj.Items = a;
                if (a.referenceName == "Spraycans") obj.Paint = a;
            }
            _live[state.Key] = obj;
            _items.Register(go, state.Key);
            return obj;
        }

        internal void Receive(PacketReader r)
        {
            var state = ProductState.Read(r);
            if (state != null) _pending[state.Key] = state;
        }

        private static void Restore(PlayMakerArrayListProxy list, byte[] values)
        {
            if (list == null || list.arrayList == null) return;
            list.arrayList.Clear();
            foreach (var value in values) list.arrayList.Add((int)value);
        }

        private void Apply(ProductState state)
        {
            Live obj;
            _live.TryGetValue(state.Key, out obj);
            GameObject existing;
            _detached.TryGetValue(state.Key, out existing);
            _detached.Remove(state.Key);
            if (state.Kind.Length == 0)
            {
                if (existing != null) UnityEngine.Object.Destroy(existing);
                if (obj != null && obj.Object != null) UnityEngine.Object.Destroy(obj.Object);
                _live.Remove(state.Key);
                _items.Forget(state.Key);
                return;
            }
            Source source;
            if (!_sources.TryGetValue(state.Kind, out source)) return;
            if (obj == null || obj.Object == null)
            {
                var p = state.Position; var q = state.Rotation;
                var copy = existing != null ? existing : (GameObject)UnityEngine.Object.Instantiate(source.Prefab,
                    new Vector3(p.X, p.Y, p.Z), new Quaternion(q.X, q.Y, q.Z, q.W));
                if (existing == null) copy.name = "mp" + state.Key.Substring(3);
                copy.SetActive(true);
                obj = Track(copy, state);
            }
            obj.State = state; obj.Sent = true;
            if (obj.Condition != null) obj.Condition.Value = state.Condition;
            Restore(obj.Items, state.Items);
            Restore(obj.Paint, state.Paint);
        }

        private static bool Capture(PlayMakerArrayListProxy list, ref byte[] snapshot)
        {
            if (list == null || list.arrayList == null) return false;
            int n = Math.Min(64, list.arrayList.Count);
            bool changed = snapshot.Length != n;
            if (changed) snapshot = new byte[n];
            for (int i = 0; i < n; i++)
            {
                object entry = list.arrayList[i];
                if (!(entry is int) && !(entry is float)) continue;
                byte value = (byte)Math.Max(0, Math.Min(255, Convert.ToInt32(entry)));
                if (value != snapshot[i]) { changed = true; snapshot[i] = value; }
            }
            return changed;
        }

        internal void Update()
        {
            Store.Update(_net);
            if (_pending.Count != 0)
            {
                foreach (var msg in _pending.Values) Apply(msg);
                _pending.Clear();
            }
            // Tick only starts after the initial SaveEnd. TCP replay precedes it.
            // Anything still detached was consumed while this client was away.
            if (_detached.Count != 0)
            {
                foreach (var entry in _detached)
                {
                    if (entry.Value != null) UnityEngine.Object.Destroy(entry.Value);
                    _items.Forget(entry.Key);
                }
                _detached.Clear();
            }
            foreach (var src in _sources.Values) Observe(src);
            if (Time.time < _next) return;
            _next = Time.time + .1f;
            _gone.Clear();
            foreach (var obj in _live.Values)
            {
                var msg = obj.State;
                if (obj.Object == null || (obj.Consumed != null && obj.Consumed.Value))
                {
                    if (obj.Sent) { msg.Kind = ""; _net.SendTcp(MsgType.Product, msg.Write); }
                    _gone.Add(msg.Key);
                    continue;
                }
                if (!obj.Object.activeInHierarchy || Time.time - obj.Start < .3f) continue;
                bool changed = Capture(obj.Items, ref msg.Items) | Capture(obj.Paint, ref msg.Paint);
                float condition = obj.Condition == null ? 100f : Mathf.Clamp(obj.Condition.Value, 0, 100);
                if (obj.Sent && !changed && Math.Abs(condition - msg.Condition) < 5f) continue;
                var t = obj.Object.transform; var p = t.position; var q = t.rotation;
                msg.Position = new NetVector3(p.x, p.y, p.z);
                msg.Rotation = new NetQuaternion(q.x, q.y, q.z, q.w);
                msg.Condition = condition;
                _net.SendTcp(MsgType.Product, msg.Write);
                obj.Sent = true;
            }
            foreach (var key in _gone) { _live.Remove(key); _items.Forget(key); }
        }
    }
}
