using System.Collections.Generic;
using UnityEngine;
using MscMp.Shared;
using MscMp.Client.Net;

namespace MscMp.Client.Game
{
    /// <summary>Предметы мира. Сервер подтверждает захват, поза идёт по UDP, отпускание по TCP.</summary>
    public sealed class ItemSync
    {
        private sealed class ItemEntry
        {
            public string Key;
            public GameObject Object;
            public int Holder = -1;
            public bool ClaimPending, Denied;
            public bool Fitted;
            public CargoState LastCargo;
            public Rigidbody Frozen;
            public PartMount Mount;
            public float DropTime = -1f;
            public int LastSeq = -1;
            public ushort Sequence;
            public Vector3 From, Target;
            public Quaternion StartRotation, EndRotation;
            public float Elapsed, Duration, Arrived;
            public Rigidbody MovingBody;
            public float AwaitingDrop;
        }

        private readonly MpConnection _conn;
        private readonly Dictionary<string, ItemEntry> _items = new Dictionary<string, ItemEntry>();
        // Подтверждение может прийти ещё в меню, когда предметов нет.
        private readonly Dictionary<string, int> _holders = new Dictionary<string, int>();
        private float _sendTimer, _settleTime;
        private readonly List<ItemEntry> _moving = new List<ItemEntry>();
        public int Count { get { return _items.Count; } }

        internal void SetFitted(string key, bool fitted)
        {
            ItemEntry e;
            if (!_items.TryGetValue(key, out e) || e.Fitted == fitted) return;
            e.Fitted = fitted;
            if (fitted) ClearCargo(key);
            if (!fitted) return;
            _moving.Remove(e);
            Thaw(e);
        }

        public void Forget(string key)
        {
            ClearCargo(key);
            ItemEntry e;
            if (_items.TryGetValue(key, out e))
            {
                if (e.Holder == _conn.PlayerId || e.ClaimPending)
                    _conn.SendTcp(MsgType.ItemRelease, w => w.WriteString(key));
                Thaw(e);
                _moving.Remove(e);
                _items.Remove(key);
            }
            _holders.Remove(key);
            _deferred.Remove(key);
        }

        // A reliable update can arrive with Welcome, before the save and the scene.
        // Keep only the last state per key. A live update always takes precedence.
        private sealed class DeferredItem
        {
            public Vector3 Position;
            public Quaternion Rotation;
            public byte[] Mount;
        }
        private readonly Dictionary<string, DeferredItem> _deferred = new Dictionary<string, DeferredItem>();

        public ItemSync(MpConnection conn) { _conn = conn; }

        private static void Thaw(ItemEntry item)
        {
            if (item.Frozen != null) item.Frozen.isKinematic = false;
            item.AwaitingDrop = 0;
            item.Frozen = null;
            item.MovingBody = null;
            item.LastSeq = -1;
            item.Duration = 0;
        }

        public void Reset()
        {
            _pendingCargo.Clear();
            _moving.Clear();
            _holders.Clear();
            _deferred.Clear();
            _sendTimer = _settleTime = 0;
            foreach (var e in _items.Values)
            {
                Thaw(e);
                if (e.Mount != null) e.Mount.RestoreJoint();
                e.Holder = -1;
                e.LastCargo = null;
                e.DropTime = -1f;
                e.ClaimPending = e.Denied = false;
            }
        }

        public void Clear()
        {
            foreach (var e in _items.Values)
            {
                Thaw(e);
                if (e.Mount != null) e.Mount.RestoreJoint();
                if (_conn.IsConnected && (e.Holder == _conn.PlayerId || e.ClaimPending))
                    Release(e);
            }
            _moving.Clear();
            _items.Clear();
            _sendTimer = 0;
        }

        public void Register(GameObject go, string key)
        {
            if (go == null) return;
            ItemEntry existing;
            if (_items.TryGetValue(key, out existing))
            {
                if (existing.Object != go) { Thaw(existing); existing.Object = go; }
                return;
            }
            int holder;
            _items.Add(key, new ItemEntry { Key = key, Object = go,
                Holder = _holders.TryGetValue(key, out holder) ? holder : -1 });
        }

        // Имена могут повторяться (топоры, вёдра). Нумеруем только одноимённых соседей.
        // Внутренние детали предметов (болты, крышки, шарниры) отдельно не перемещаем.
        private void RegisterChildren(Transform parent, string prefix, bool groups)
        {
            var counts = new Dictionary<string, int>();
            for (int i = 0; i < parent.childCount; i++)
            {
                var child = parent.GetChild(i);
                var go = child.gameObject;
                int index;
                counts.TryGetValue(go.name, out index);
                counts[go.name] = index + 1;
                string key = prefix + go.name + "#" + index;
                if (go.GetComponent<Rigidbody>() != null) Register(go, key);
                else if (groups) RegisterChildren(child, key + "/", false);
            }
        }

        private static IEnumerable<Transform> Children(Transform parent)
        {
            for(int i=0;i<parent.childCount;i++) yield return parent.GetChild(i);
        }

        // CARPARTS shrinks and reorders as the save loads. Keep legacy network
        // IDs from the stock scene catalog for uniquely named persistent parts.
        // Null slots are consumables, duplicates or unknown parts: do not guess.
        private static readonly Dictionary<string, int> StockIds = StockCatalog();

        private static Dictionary<string, int> StockCatalog()
        {
            var names = new string[] {
                null, "bumper front", "bumper rear", "door left", "door right", // 0
                "fender left", "fender right", "hood", "bootlid", "grille", // 5
                "seat driver", "seat passenger", "seat rear", "exhaust pipe", "exhaust muffler", // 10
                "fuel tank", "back panel", "subwoofer panel", "dashboard meters", "clock gauge", // 15
                "stock steering wheel", "radio", null, null, null, // 20
                null, "headlight left", "headlight right", null, null, // 25
                "fur dices", null, null, "fuel tank pipe", "brake lining", // 30
                "radiator hose1", "radiator hose3", null, null, "steering rack", // 35
                null, "sub frame", "clutch lining", "steering column", "wishbone fl", // 40
                "wishbone fr", "clutch master cylinder", "brake master cylinder", null, null, // 45
                "strut fl", "strut fr", "trail arm rl", "trail arm rr", "gear linkage", // 50
                "fuel strainer", "steering rod fl", "steering rod fr", "gear stick", "radiator", // 55
                "handbrake", "spindle fr", "spindle fl", null, null, // 60
                "rear light left", "rear light right", "mudflap rr", "mudflap rl", "mudflap fr", // 65
                "mudflap fl", null, null, null, "dashboard", // 70
                null, "alternator", "block", "camshaft gear", "camshaft", // 75
                "carburator", "clutch cover plate", "clutch disc", "clutch pressure plate", "crankshaft pulley", // 80
                "crankshaft", "cylinder head", "distributor", "drive gear", "electrics", // 85
                "engine plate", "flywheel", "fuel pump", "inspection cover", "gearbox", // 90
                "head gasket", "main bearing1", "main bearing2", "main bearing3", "headers", // 95
                "oilpan", "piston1", "piston2", "piston3", "piston4", // 100
                "rocker cover", "rocker shaft", "starter", "timing chain", "timing cover", // 105
                "water pump pulley", "water pump", "radiator hose2", "airfilter", "dash cover suomi", // 110
                "wheel cover suomi", "seat cover suomi", null, null, "gt steering wheel", // 115
                "rocker cover gt", // 120
            };
            var ids = new Dictionary<string, int>();
            for (int i = 0; i < names.Length; i++)
                if (names[i] != null) ids.Add(names[i] + "(Clone)", i);
            return ids;
        }

        internal static int PartIndex(string name, int fallback)
        {
            int id;
            return StockIds.TryGetValue(name, out id) ? id : fallback;
        }

        public void RegisterScene()
        {
            // The cars are released from their spawn anchors during scene setup.
            // Applying saved joints before they settle can break them on landing.
            _settleTime = 0.8f;
            var items = GameObject.Find("ITEMS");
            if (items != null) RegisterChildren(items.transform, "items/", true);
            foreach (var kv in PartsDoubler.Originals) Register(kv.Value, kv.Key);
            foreach (var kv in PartsDoubler.Clones) Register(kv.Value, kv.Key);
            if (PartsDoubler.Originals.Count == 0)
            {
                var parts = GameObject.Find("CARPARTS");
                if (parts != null)
                {
                    int partIndex=0;
                    foreach (var group in Children(parts.transform))
                        foreach (var part in Children(group))
                            Register(part.gameObject, part.gameObject.name + "#" + PartIndex(part.gameObject.name, partIndex++));
                }
            }
            // Mounted components no longer live under CARPARTS. The database
            // keeps the original object references, even on a partially built car.
            foreach (var part in PartMount.DatabaseParts())
            {
                int id = PartIndex(part.name, -1);
                if (id < 0) continue;
                string key = part.name + "#" + id;
                if (!_items.ContainsKey(key)) Register(part, key);
            }
            MscMpClient.LogLine("Предметов для синхронизации: " + _items.Count);
            var objects = new List<GameObject>();
            foreach (var e in _items.Values) if (e.Object != null) objects.Add(e.Object);
            var mounts = PartMount.Scan(objects);
            foreach (var e in _items.Values)
                if (e.Object != null) mounts.TryGetValue(e.Object, out e.Mount);
        }

        public void HandleClaim(string key, bool ok, int myPlayerId)
        {
            ItemEntry e;
            if (!_items.TryGetValue(key, out e) || !e.ClaimPending) return;
            e.ClaimPending = false;
            e.Denied = !ok;
            if (!ok) return;
            Thaw(e);
            _deferred.Remove(key);
            ClearCargo(key);
            e.Holder = myPlayerId;
            e.DropTime = -1f;
            _sendTimer = 0;
        }

        public void HandleRemoteClaim(string key, int remotePlayerId)
        {
            ClearCargo(key);
            _holders[key] = remotePlayerId;
            _deferred.Remove(key);
            ItemEntry e;
            if (_items.TryGetValue(key, out e) && e.Holder != remotePlayerId)
            {
                Thaw(e);
                e.Holder = remotePlayerId;
            }
        }

        public void HandleRemoteRelease(string key)
        {
            _holders.Remove(key);
            ItemEntry e;
            if (!_items.TryGetValue(key, out e)) return;
            Thaw(e);
            e.Holder = -1;
            e.Denied = false;
        }

        public void HandleReliable(string key, Vector3 pos, Quaternion rot, PacketReader reader, bool defer)
        {
            ClearCargo(key);
            if (reader.Remaining > 67) return;
            if (defer)
            {
                if (_deferred.Count >= 2048 && !_deferred.ContainsKey(key)) return;
                var data = new byte[reader.Remaining];
                for (int i = 0; i < data.Length; i++) data[i] = reader.ReadByte();
                _deferred[key] = new DeferredItem { Position = pos, Rotation = rot, Mount = data };
                return;
            }
            _deferred.Remove(key);
            ApplyReliable(key, pos, rot, reader);
        }

        private void ApplyReliable(string key, Vector3 pos, Quaternion rot, PacketReader reader)
        {
            if (reader.Remaining == 0)
            {
                HandleRemoteTransform(key, pos, rot);
                return;
            }
            ItemEntry e;
            // A replay of an installed part has no active holder. Ownership was
            // checked by the server before it recorded the original transform.
            if (!_items.TryGetValue(key, out e) || e.Holder == _conn.PlayerId) return;
            long start = reader.Position;
            bool dropped = e.Holder < 0 && reader.Remaining >= 3 && reader.ReadByte() == 1 && reader.ReadByte() == 0;
            reader.Position = start;
            Thaw(e);
            if (e.Mount != null) e.Mount.Apply(reader);
            if (!dropped) return;
            // Native REMOVE can finish on a later PlayMaker step. Wait for
            // the part to be free rather than moving its parent vehicle.
            e.AwaitingDrop = 2f;
            e.Target = pos;
            e.EndRotation = rot;
            ApplyDrop(e);
        }

        private void ApplyDrop(ItemEntry e)
        {
            if (e.Object == null || e.Holder >= 0) { e.AwaitingDrop = 0; return; }
            if (e.Fitted || e.Mount != null && (e.Mount.Installed || e.Mount.Pending)) return;
            e.AwaitingDrop = 0;
            HandleRemoteTransform(e.Key, e.Target, e.EndRotation);
        }

        private readonly Dictionary<string, CargoState> _pendingCargo = new Dictionary<string, CargoState>();
        private readonly List<string> _placed = new List<string>();

        internal void ReceiveCargo(CargoState state)
        {
            _pendingCargo[state.Key] = state;
        }

        private void ClearCargo(string key)
        {
            _pendingCargo.Remove(key);
            ItemEntry e;
            if (_items.TryGetValue(key, out e)) e.LastCargo = null;
        }

        private static bool Loose(ItemEntry e)
        {
            return e.Object != null && e.Object.activeInHierarchy && e.Holder < 0 && !e.ClaimPending &&
                !e.Fitted && (e.Mount == null || (!e.Mount.Installed && !e.Mount.Pending));
        }

        private void ReplayCargo()
        {
            if (_pendingCargo.Count == 0) return;
            _placed.Clear();
            foreach (var kv in _pendingCargo)
            {
                ItemEntry e;
                if (!_items.TryGetValue(kv.Key, out e) || !Loose(e)) continue;
                var body = e.Object.GetComponent<Rigidbody>();
                if (body == null || !CheckpointScene.Place(kv.Value, body)) continue;
                e.AwaitingDrop = 0;
                e.LastCargo = kv.Value;
                _placed.Add(kv.Key);
            }
            foreach (var key in _placed) _pendingCargo.Remove(key);
        }

        internal void SaveCargo(VehicleSync vehicles, bool leaving)
        {
            foreach (var e in _items.Values)
            {
                if (leaving && (e.Holder == _conn.PlayerId || e.ClaimPending))
                {
                    Release(e);
                    continue;
                }
                if (_settleTime > 0 || !Loose(e) || _pendingCargo.ContainsKey(e.Key)) continue;
                var body = e.Object.GetComponent<Rigidbody>();
                if (body == null) continue;
                var state = CheckpointScene.Locate(e.Key, body);
                var prev = e.LastCargo;
                bool world = state.Vehicle == CargoState.World;
                // Existing parts have their own native mount state. Never override
                // it with a loose pose unless the part actually travelled as cargo.
                if (world && prev == null && !e.Key.StartsWith("mp/", System.StringComparison.Ordinal)) continue;
                int driver = world ? -1 : vehicles.Driver(state.Vehicle);
                if (world && prev != null && prev.Vehicle != CargoState.World)
                    driver = vehicles.Driver(prev.Vehicle);
                if (driver < 0 ? !_conn.IsClockAuthority : driver != _conn.PlayerId) continue;
                // Even at a constant offset, loose cargo on a moving vehicle
                // can drift away on the observing client's physics timeline.
                if (!leaving && driver < 0 && prev != null && CheckpointScene.Unchanged(prev, state)) continue;
                _conn.SendTcp(MsgType.Cargo, state.Write);
                e.LastCargo = state;
            }
        }

        private void ReplayDeferred()
        {
            if (_deferred.Count == 0) return;
            foreach (var kv in _deferred)
            {
                var state = kv.Value;
                using (var reader = new PacketReader(state.Mount, 0, state.Mount.Length))
                    ApplyReliable(kv.Key, state.Position, state.Rotation, reader);
            }
            _deferred.Clear();
        }

        public void HandleRemoteTransform(string key, Vector3 pos, Quaternion rot, int owner = -1, int sequence = -1)
        {
            int holder;
            if (owner >= 0 && (!_holders.TryGetValue(key, out holder) || holder != owner)) return;
            ItemEntry e;
            if (!_items.TryGetValue(key, out e) || e.Object == null || e.Holder == _conn.PlayerId) return;
            // The final hand pose can arrive while PlayMaker is waiting for
            // the next physics step to complete the joint.
            if (e.Fitted || e.Mount != null && (e.Mount.Installed || e.Mount.Pending)) return;
            var rb = e.Object.GetComponent<Rigidbody>();
            if (rb != null)
            {
                // Убираем локальное падение между пакетами, но не снимаем штатную
                // фиксацию предметов, которые уже были кинематическими.
                if (owner >= 0 && !rb.isKinematic)
                {
                    rb.velocity = rb.angularVelocity = Vector3.zero;
                    rb.isKinematic = true;
                    e.Frozen = rb;
                }
                if (owner >= 0 && sequence >= 0)
                {
                    if (e.LastSeq >= 0 && Time.time - e.Arrived < 1f && (short)(sequence - e.LastSeq) <= 0) return;
                    bool smooth = e.LastSeq >= 0 && Time.time - e.Arrived < .35f &&
                        Vector3.Distance(rb.position, pos) < 4f;
                    e.LastSeq = sequence;
                    e.Duration = Mathf.Max(.035f, Mathf.Min(.105f, Time.time - e.Arrived));
                    e.Arrived = Time.time;
                    if (smooth)
                    {
                        e.MovingBody = rb;
                        e.From = rb.position; e.StartRotation = rb.rotation;
                        e.Target = pos; e.EndRotation = rot; e.Elapsed = 0;
                        if (!_moving.Contains(e)) _moving.Add(e);
                        return;
                    }
                }
                _moving.Remove(e);
                rb.position = pos;
                rb.rotation = rot;
            }
            else
            {
                e.Object.transform.position = pos;
                e.Object.transform.rotation = rot;
            }
        }

        private static void WritePose(PacketWriter w, ItemEntry e)
        {
            w.WriteString(e.Key);
            if (e.Object == null) return;
            var t = e.Object.transform;
            var p = t.position;
            var q = t.rotation;
            w.WriteSingle(p.x).WriteSingle(p.y).WriteSingle(p.z);
            w.WriteSingle(q.x).WriteSingle(q.y).WriteSingle(q.z).WriteSingle(q.w);
        }

        private void Release(ItemEntry e)
        {
            _conn.SendTcp(MsgType.ItemRelease, w =>
            {
                if (e.Fitted || e.Mount != null && e.Mount.Installed) w.WriteString(e.Key);
                else WritePose(w, e);
            });
            e.Holder = -1;
            e.DropTime = -1f;
        }

        public void Update(float dt)
        {
            if (!_conn.IsConnected) return;
            for (int i = _moving.Count - 1; i >= 0; --i)
            {
                var e = _moving[i];
                if (e.MovingBody == null || e.Duration <= 0f || e.Holder < 0)
                { _moving.RemoveAt(i); continue; }
                e.Elapsed += dt;
                float t = Mathf.Clamp01(e.Elapsed / e.Duration);
                e.MovingBody.position = e.From - (e.From - e.Target) * t;
                e.MovingBody.rotation = Quaternion.Slerp(e.StartRotation, e.EndRotation, t);
                if (t >= 1f) _moving.RemoveAt(i);
            }
            _settleTime -= dt;
            if (_settleTime <= 0f) { ReplayDeferred(); ReplayCargo(); }
            _sendTimer -= dt;
            if (_sendTimer > 0) return;
            _sendTimer = 1f / 15f;

            var player = GameAccess.Player;
            var hand = PlayerEquipment.HeldObject();
            foreach (var e in _items.Values)
            {
                var obj = e.Object;
                if (obj != null && e.Mount != null) e.Mount.Poll();
                if (e.AwaitingDrop > 0)
                {
                    e.AwaitingDrop -= 1f / 15f;
                    ApplyDrop(e);
                }
                bool changed = obj != null && e.Mount != null && e.Mount.Dirty;
                // Picking up the block also parents installed pistons etc.
                // under the hand. Only the free root needs a movement claim.
                bool attached = e.Fitted || e.Mount != null && (e.Mount.Installed || e.Mount.Pending);
                bool held = !attached && obj != null && player != null &&
                    (obj == hand || obj.transform.IsChildOf(player.transform) ||
                     (hand != null && hand.transform.IsChildOf(obj.transform)));
                if (!held) e.Denied = false;
                if (e.Holder != _conn.PlayerId)
                {
                    if ((changed || held) && !e.ClaimPending && !e.Denied && e.Holder < 0)
                    {
                        _conn.SendTcp(MsgType.ItemClaim, w => w.WriteString(e.Key));
                        e.ClaimPending = true;
                    }
                    continue;
                }

                if (changed)
                    _conn.SendTcp(MsgType.ItemTransform, w => { WritePose(w, e); e.Mount.Write(w); });
                if (e.Fitted || e.Mount != null && e.Mount.Installed) { Release(e); continue; }
                if (held) e.DropTime = -1f;
                else
                {
                    // После броска передаём полёт до остановки, максимум две секунды.
                    var rb = obj == null ? null : obj.GetComponent<Rigidbody>();
                    if (e.DropTime < 0) e.DropTime = Time.time;
                    if (rb == null || rb.isKinematic || !obj.activeInHierarchy ||
                        Time.time - e.DropTime >= 2f ||
                        (rb.velocity.magnitude < 0.1f && rb.angularVelocity.magnitude < 0.1f))
                    {
                        Release(e);
                        continue;
                    }
                }
                _conn.SendUdp(MsgType.UdpItemState, w => { WritePose(w, e); w.WriteUInt16(++e.Sequence); });
            }
        }
    }
}
