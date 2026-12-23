using System;
using System.Collections.Generic;
using UnityEngine;
using MscMp.Shared;
using MscMp.Client.Net;

namespace MscMp.Client.Game
{
    /// <summary>
    /// NPC симулируются НЕ на сервере (игры там нет), а на authority-клиенте —
    /// первом вошедшем. Он шлёт позиции/состояния ключевых NPC; остальные
    /// применяют. Это устраняет главный класс рассинхрона OSC (NPC/трафик
    /// рассчитывались у каждого по-своему).
    /// </summary>
    public sealed class NpcSync
    {
        /// <summary>Ключевые NPC (подтверждено аудитом: корни в сцене).</summary>
        private static readonly string[] NpcNames =
        {
            "Teimo", "Police", "Suski", "Tohvakka", "ChurchGrandma"
        };

        private readonly MpConnection _conn;
        private readonly Transform[] _npcs = new Transform[NpcNames.Length];
        private readonly Dictionary<int, NpcSnapshot> _remote = new Dictionary<int, NpcSnapshot>();

        private struct NpcSnapshot
        {
            public Vector3 Pos;
            public Quaternion Rot;
            public float Speed;
        }

        private float _sendTimer;
        private float _scanTimer;

        public NpcSync(MpConnection conn)
        {
            _conn = conn;
        }

        public bool IsAuthority { get { return _conn.IsNpcAuthority; } }

        public void Reset()
        {
            Array.Clear(_npcs, 0, _npcs.Length);
            _remote.Clear();
            _scanTimer = 0f;
        }

        private void Scan(float dt)
        {
            _scanTimer -= dt;
            if (_scanTimer > 0f || GameAccess.Player == null) return;
            _scanTimer = 2f;
            // Wire IDs are fixed slots, independent of which objects are active in this scene.
            for (int i = 0; i < NpcNames.Length; i++)
            {
                if (_npcs[i] != null) continue;
                var go = GameObject.Find(NpcNames[i]);
                if (go != null && go != GameAccess.Player) _npcs[i] = go.transform;
            }
        }

        public void Update(float dt)
        {
            if (!_conn.IsConnected) return;
            Scan(dt);

            if (_conn.IsNpcAuthority)
            {
                _sendTimer -= dt;
                if (_sendTimer > 0f) return;
                _sendTimer = 0.1f;

                // count должен совпадать с числом записей: раньше уничтоженные NPC пропускались,
                // но учитывались в count, и приёмник читал за концом пакета.
                int alive = 0;
                foreach (var npc in _npcs) if (npc != null) alive++;
                if (alive == 0) return;
                _conn.SendTcp(MsgType.NpcBatch, w =>
                {
                    w.WriteByte((byte)alive);
                    for (int i = 0; i < _npcs.Length; i++)
                    {
                        var npc = _npcs[i];
                        if (npc == null) continue;
                        w.WriteByte((byte)i);
                        w.WriteSingle(npc.position.x).WriteSingle(npc.position.y).WriteSingle(npc.position.z);
                        w.WriteSingle(npc.rotation.x).WriteSingle(npc.rotation.y).WriteSingle(npc.rotation.z).WriteSingle(npc.rotation.w);
                        w.WriteSingle(0f); // reserved: скорость/состояние FSM
                    }
                });
            }
            else
            {
                // Применяем удалённые состояния
                for (int i = 0; i < _npcs.Length; i++)
                {
                    if (_npcs[i] == null) continue;
                    NpcSnapshot s;
                    if (!_remote.TryGetValue(i, out s)) continue;
                    _npcs[i].position = s.Pos;
                    _npcs[i].rotation = s.Rot;
                }
            }
        }

        /// <summary>NpcBatch от authority (через сервер, без ownerId в TCP relay).</summary>
        public void HandleBatch(PacketReader r)
        {
            _remote.Clear();
            byte count = r.ReadByte();
            for (int i = 0; i < count && r.Remaining >= 33; i++)
            {
                byte id = r.ReadByte();
                var s = new NpcSnapshot
                {
                    Pos = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()),
                    Rot = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle()),
                    Speed = r.ReadSingle(),
                };
                _remote[id] = s;
            }
        }
    }
}
