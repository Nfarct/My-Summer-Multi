using System;
using System.Collections.Generic;
using HutongGames.PlayMaker;
using UnityEngine;
using MscMp.Client.Net;
using MscMp.Shared;

namespace MscMp.Client.Game
{
    // The cash register, price and wallet are local. Only share the shelf counts.
    internal sealed class StoreSync
    {
        private PlayMakerHashTableProxy _bought;
        private sealed class Shelf
        {
            internal string Name;
            internal GameObject Display;
            internal FsmInt Bought;
            internal int Last;
        }
        private readonly Dictionary<string, Shelf> _shelves = new Dictionary<string, Shelf>();
        private readonly Dictionary<string, int> _pending = new Dictionary<string, int>();
        private float _next;
        internal void Reset() { _pending.Clear(); _shelves.Clear(); _bought = null; }
        internal void Receive(PacketReader r)
        {
            string key = r.ReadString();
            _pending[key] = r.ReadInt32();
        }
        internal void Bind()
        {
            _bought = null;
            _shelves.Clear();
            _next = Time.time + 1f;
            var shop = GameObject.Find("STORE");
            if (shop == null) return;
            var inventory = shop.transform.Find("Inventory");
            if (inventory == null) return;
            foreach (var table in inventory.GetComponents<PlayMakerHashTableProxy>())
                if (table.referenceName == "Bought") _bought = table;
            if (_bought == null) return;
            foreach (var f in shop.GetComponentsInChildren<PlayMakerFSM>(true))
            {
                if (f.FsmName != "Buy") continue;
                var v = f.Fsm.Variables;
                var list = v.FindFsmGameObject("ProductList");
                var name = v.FindFsmString("Name");
                var bought = v.FindFsmInt("Bought");
                if (list == null || list.Value == null || bought == null) continue;
                string key = name == null || String.IsNullOrEmpty(name.Value) ? f.name : name.Value;
                _shelves[key] = new Shelf { Name = key, Display = list.Value, Bought = bought, Last = -1 };
            }
        }
        internal void Update(MpConnection net)
        {
            if (_bought == null || _bought.hashTable == null || Time.time < _next) return;
            _next = Time.time + .15f;
            foreach (var shelf in _shelves.Values)
            {
                object value = _bought.hashTable[shelf.Name];
                if (!(value is int)) continue;
                int current = (int)value;
                if (shelf.Last >= 0 && current != shelf.Last)
                {
                    int old = shelf.Last;
                    net.SendTcp(MsgType.Stock, w => w.WriteString(shelf.Name).WriteInt32(old).WriteInt32(current));
                }
                int remote;
                if (_pending.TryGetValue(shelf.Name, out remote))
                {
                    _pending.Remove(shelf.Name);
                    if (current != remote && remote >= 0 && remote <= 512)
                    {
                        current = remote;
                        _bought.hashTable[shelf.Name] = current;
                        shelf.Bought.Value = current;
                        if (shelf.Display != null)
                            foreach (Transform child in shelf.Display.transform)
                            {
                                int id;
                                if (int.TryParse(child.name, out id) && id > 0) child.gameObject.SetActive(id > current);
                            }
                    }
                }
                shelf.Last = current;
            }
        }
    }
}
