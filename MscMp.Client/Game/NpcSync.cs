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
        // Индексы соответствуют идентификаторам в пакетах NPC.
        private static readonly string[] NpcNames =
        {
            // Legacy slots 0..3 matched audio emitters and entire job/traffic
            // controllers by short name. Never move them, even on mixed clients.
            null, null, null, null, "ChurchGrandma",
            "HUMANS/Randomizer/Walkers/Kale","HUMANS/Randomizer/Walkers/Alpo",
            "HUMANS/Randomizer/Walkers/Julli","HUMANS/Randomizer/Walkers/Rauno",
            "HUMANS/Randomizer/Walkers/Kristian","HUMANS/Randomizer/Walkers/Unto",
            "NPC_CARS/BusSpawnRykipohja/BUS","TRAIN/SpawnEast/TRAIN",
            "STORE/TeimoInShop", "STORE/TeimoInBike",
            "TRAFFIC/Police/Checkpoints/Cops/POLICECAR1",
            "TRAFFIC/Police/Checkpoints/Cops/POLICECAR2",
            "TRAFFIC/Lake/AIboat1"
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
        private float _scanTimer, _refresh, _lastBatch;
        private readonly Vector3[] _lastPos = new Vector3[NpcNames.Length];
        private readonly Quaternion[] _lastRot = new Quaternion[NpcNames.Length];
        private int _lastMask = -1;

        public NpcSync(MpConnection conn)
        {
            _conn = conn;
        }

        public bool IsAuthority { get { return _conn.IsNpcAuthority; } }

        public void Reset()
        {
            Array.Clear(_npcs, 0, _npcs.Length);
            _remote.Clear();
            _lastMask = -1;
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
                if (NpcNames[i] == null) continue;
                // The east and west train spawners reuse an ID. A disabled
                // train can remain alive in the scene after its run ends.
                if (_npcs[i] != null && _npcs[i].gameObject.activeInHierarchy) continue;
                _npcs[i] = null;
                var go = GameObject.Find(NpcNames[i]);
                if (go==null && NpcNames[i]=="TRAIN/SpawnEast/TRAIN") go=GameObject.Find("TRAIN/SpawnWest/TRAIN");
                if (go != null && go != GameAccess.Player) _npcs[i] = go.transform;
            }
        }

        public void Update(float dt)
        {
            if (!_conn.IsConnected) return;
            Scan(dt);

            if (_conn.IsNpcAuthority)
            {
                _refresh -= dt;
                _sendTimer -= dt;
                if (_sendTimer > 0f) return;
                _sendTimer = 0.1f;

                // count должен совпадать с числом записей: раньше уничтоженные NPC пропускались,
                // но учитывались в count, и приёмник читал за концом пакета.
                int alive = 0, mask = 0;
                bool changed = _refresh <= 0f;
                for(int i=0;i<_npcs.Length;i++)
                {
                    var npc=_npcs[i];
                    if (npc == null || !npc.gameObject.activeInHierarchy) continue;
                    mask |= 1<<i;
                    alive++;
                    var q=npc.rotation;
                    var prev=_lastRot[i];
                    if (Vector3.Distance(npc.position,_lastPos[i])>.015f ||
                        Mathf.Abs(q.x*prev.x+q.y*prev.y+q.z*prev.z+q.w*prev.w)<.99996f) changed=true;
                }
                if (!changed && mask==_lastMask) return;
                _lastMask=mask;
                _refresh=1.5f;
                _conn.SendTcp(MsgType.NpcBatch, w =>
                {
                    w.WriteByte((byte)alive);
                    for (int i = 0; i < _npcs.Length; i++)
                    {
                        var npc = _npcs[i];
                        if ((mask & (1<<i)) == 0) continue;
                        _lastPos[i]=npc.position; _lastRot[i]=npc.rotation;
                        w.WriteByte((byte)i);
                        w.WriteSingle(npc.position.x).WriteSingle(npc.position.y).WriteSingle(npc.position.z);
                        w.WriteSingle(npc.rotation.x).WriteSingle(npc.rotation.y).WriteSingle(npc.rotation.z).WriteSingle(npc.rotation.w);
                        w.WriteSingle(0f); // reserved: скорость/состояние FSM
                    }
                });
            }
            else
            {
                if (Time.time-_lastBatch > 2.5f) return;
                // Применяем удалённые состояния
                for (int i = 0; i < _npcs.Length; i++)
                {
                    if (_npcs[i] == null || !_npcs[i].gameObject.activeInHierarchy) continue;
                    NpcSnapshot s;
                    if (!_remote.TryGetValue(i, out s)) continue;
                    var npc=_npcs[i];
                    float t = Vector3.Distance(npc.position,s.Pos)>3 ? 1f : Mathf.Clamp01(14f*dt);
                    npc.position = npc.position - (npc.position-s.Pos)*t;
                    npc.rotation = Quaternion.Slerp(npc.rotation,s.Rot,t);
                }
            }
        }

        /// <summary>NpcBatch от authority (через сервер, без ownerId в TCP relay).</summary>
        public void HandleBatch(PacketReader r)
        {
            _remote.Clear();
            _lastBatch=Time.time;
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
