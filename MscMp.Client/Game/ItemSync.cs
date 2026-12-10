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
            public int Holder = -1;   // -1 = никто, -2 = удалённый игрок держит
        }

        private readonly MpConnection _conn;
        private readonly List<ItemEntry> _items = new List<ItemEntry>();
        private float _sendTimer;

        public ItemSync(MpConnection conn)
        {
            _conn = conn;
        }

        public void Reset()
        {
            _items.Clear();
        }

        /// <summary>Зарегистрировать предмет (дубли запчастей, важные объекты).</summary>
        public void Register(GameObject go, string key)
        {
            if (go == null) return;
            foreach (var e in _items)
                if (e.Key == key) { e.Object = go; return; }
            _items.Add(new ItemEntry { Key = key, Object = go });
        }

        /// <summary>Регистрация всех дублированных запчастей PartsDoubler.</summary>
        public void RegisterDoubledParts()
        {
            // PartsDoubler клонирует с суффиксом _MP2; ищем их для синхронизации.
            var all = UnityEngine.Object.FindObjectsOfType<Transform>();
            foreach (var t in all)
            {
                if (t.name.EndsWith("_MP2", StringComparison.Ordinal))
                    Register(t.gameObject, t.name);
            }
        }

        public void HandleClaim(string key, bool ok, int myPlayerId)
        {
            foreach (var e in _items)
            {
                if (e.Key != key) continue;
                e.Holder = ok ? myPlayerId : -2;
            }
        }

        public void HandleRemoteClaim(string key, int remotePlayerId)
        {
            foreach (var e in _items)
                if (e.Key == key) e.Holder = remotePlayerId;
        }

        public void HandleRemoteRelease(string key)
        {
            foreach (var e in _items)
                if (e.Key == key) e.Holder = -1;
        }

        public void HandleRemoteTransform(string key, Vector3 pos, Quaternion rot)
        {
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
                bool heldByMe = e.Object.transform.root == GameAccess.Player;
                if (heldByMe && e.Holder != _conn.PlayerId)
                {
                    _conn.SendTcp(MsgType.ItemClaim, w => w.WriteString(e.Key));
                    e.Holder = _conn.PlayerId;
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
