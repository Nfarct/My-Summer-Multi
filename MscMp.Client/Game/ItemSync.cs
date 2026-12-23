using System;
using System.Collections.Generic;
using UnityEngine;
using MscMp.Shared;
using MscMp.Client.Net;

namespace MscMp.Client.Game
{
    /// <summary>
    /// Синхронизация предметов «на земле». Кто держит предмет — владеет его
    /// трансформом; остальные повторяют. Ключ предмета — путь имени объекта,
    /// устойчивый между клиентами (имя + позиция при старте).
    /// </summary>
    public sealed class ItemSync
    {
        public sealed class ItemEntry
        {
            public string Key;
            public GameObject Object;
            public int Holder = -1;   // -1 = никто, -2 = отказ сервера, иначе playerId
            public bool ClaimPending; // ждём ответ сервера на ItemClaim
        }

        private readonly MpConnection _conn;
        private readonly List<ItemEntry> _items = new List<ItemEntry>();
        private readonly Dictionary<string, int> _holders = new Dictionary<string, int>();
        private float _sendTimer;

        public ItemSync(MpConnection conn)
        {
            _conn = conn;
        }

        /// <summary>Разрыв соединения: держатели сбрасываются, но реестр предметов сцены сохраняется
        /// (раньше он очищался, и после переподключения без перезагрузки синхронизация предметов пропадала).</summary>
        public void Reset()
        {
            _holders.Clear();
            foreach (var e in _items) { e.Holder = -1; e.ClaimPending = false; }
        }

        /// <summary>Новая сцена — старые объекты уничтожены.</summary>
        public void Clear()
        {
            _items.Clear();
        }

        /// <summary>Зарегистрировать предмет (дубли запчастей, важные объекты).</summary>
        public void Register(GameObject go, string key)
        {
            if (go == null) return;
            foreach (var e in _items)
                if (e.Key == key) { e.Object = go; return; }
            int holder;
            _items.Add(new ItemEntry { Key = key, Object = go, Holder = _holders.TryGetValue(key, out holder) ? holder : -1 });
        }

        /// <summary>Регистрация всех дублированных запчастей PartsDoubler.</summary>
        public void RegisterDoubledParts()
        {
            // Ключи берём из PartsDoubler: одинаковые на всех клиентах и уникальные
            // (по имени объекта ключи совпадали у одноимённых запчастей).
            foreach (var kv in PartsDoubler.Originals) Register(kv.Value, kv.Key);
            foreach (var kv in PartsDoubler.Clones)
                Register(kv.Value, kv.Key);
        }

        public void HandleClaim(string key, bool ok, int myPlayerId)
        {
            foreach (var e in _items)
            {
                if (e.Key != key) continue;
                e.ClaimPending = false;
                if (ok) e.Holder = myPlayerId;
                else if (e.Holder == myPlayerId || e.Holder == -1) e.Holder = -2;
            }
        }

        /// <summary>ItemHeld от сервера: кто держит предмет (-1 = освобождён).</summary>
        public void HandleRemoteClaim(string key, int remotePlayerId)
        {
            _holders[key] = remotePlayerId;
            foreach (var e in _items)
                if (e.Key == key) e.Holder = remotePlayerId;
        }

        public void HandleRemoteRelease(string key)
        {
            _holders.Remove(key);
            foreach (var e in _items)
                if (e.Key == key) e.Holder = -1;
        }

        public void HandleRemoteTransform(string key, Vector3 pos, Quaternion rot, int owner = -1)
        {
            int holder;
            if (owner >= 0 && (!_holders.TryGetValue(key, out holder) || holder != owner)) return;
            foreach (var e in _items)
            {
                if (e.Key != key || e.Object == null) continue;
                if (e.Holder == _conn.PlayerId) continue; // мы держим — не трогаем
                var rb = e.Object.GetComponent<Rigidbody>();
                if (rb != null)
                {
                    rb.MovePosition(pos);
                    rb.MoveRotation(rot);
                }
                else
                {
                    e.Object.transform.position = pos;
                    e.Object.transform.rotation = rot;
                }
            }
        }

        public void Update(float dt)
        {
            if (!_conn.IsConnected) return;

            _sendTimer -= dt;
            if (_sendTimer > 0f) return;
            _sendTimer = 1f / 10f;

            foreach (var e in _items)
            {
                if (e.Object == null) continue;

                // Мы подняли предмет (родителем стал PLAYER)?
                // Раньше Transform сравнивался с GameObject — всегда false, синхронизация не работала.
                var player = GameAccess.Player;
                bool heldByMe = player != null && e.Object.transform.root == player.transform;
                if (!heldByMe && e.Holder == -2) e.Holder = -1; // отпустили после отказа
                if (heldByMe && e.Holder != _conn.PlayerId)
                {
                    // Ждём ответ сервера; при отказе (-2) не спамим запросами каждые 100 мс.
                    if (e.ClaimPending || e.Holder == -2) continue;
                    var key = e.Key;
                    _conn.SendTcp(MsgType.ItemClaim, w => w.WriteString(key));
                    e.ClaimPending = true;
                    continue;
                }

                // Мы владеем — шлём трансформ
                if (e.Holder == _conn.PlayerId && heldByMe)
                {
                    var p = e.Object.transform.position;
                    var q = e.Object.transform.rotation;
                    _conn.SendUdp(MsgType.UdpItemState, w =>
                    {
                        w.WriteString(e.Key);
                        w.WriteSingle(p.x).WriteSingle(p.y).WriteSingle(p.z);
                        w.WriteSingle(q.x).WriteSingle(q.y).WriteSingle(q.z).WriteSingle(q.w);
                    });
                }
                // Мы владеем, но предмет выпал/отпущен
                else if (e.Holder == _conn.PlayerId && !heldByMe)
                {
                    _conn.SendTcp(MsgType.ItemRelease, w =>
                    {
                        w.WriteString(e.Key);
                        var p = e.Object.transform.position;
                        var q = e.Object.transform.rotation;
                        w.WriteSingle(p.x).WriteSingle(p.y).WriteSingle(p.z);
                        w.WriteSingle(q.x).WriteSingle(q.y).WriteSingle(q.z).WriteSingle(q.w);
                    });
                    e.Holder = -1;
                }
            }
        }
    }
}
