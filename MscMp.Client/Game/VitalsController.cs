using System;
using UnityEngine;
using MscMp.Shared;
using MscMp.Client.Net;

namespace MscMp.Client.Game
{
    /// <summary>
    /// Раздельные виталсы (усталость, стресс, жажда...). Каждый игрок шлёт свои;
    /// сервер рассылает чужие. Свои принудительно подтягиваем от сервера при
    /// рассинхроне (например, локальный сейв был с чужими/общими значениями).
    /// </summary>
    public sealed class VitalsController
    {
        private readonly MpConnection _conn;
        private float _sendTimer;
        private VitalsState _lastSent;

        private VitalsState? _own;

        public void Reset()
        {
            _own = null;
            _lastSent = default(VitalsState);
            _sendTimer = 0f;
        }

        public VitalsController(MpConnection conn)
        {
            _conn = conn;
        }

        public void Update(float dt)
        {
            if (!_conn.IsConnected || !GameAccess.VitalsFound) return;

            if (_own.HasValue)
            {
                ForceOwn(_own.Value);
                _own = null;
            }
            _sendTimer -= dt;
            if (_sendTimer > 0f) return;
            _sendTimer = 1f;

            float f, s, h, t, u, d;
            if (!GameAccess.GetVitals(out f, out s, out h, out t, out u, out d)) return;

            var now = new VitalsState
            {
                Fatigue = f, Stress = s, Hunger = h,
                Thirst = t, Urine = u, Dirtiness = d,
            };

            if (!now.Equals(_lastSent))
            {
                _lastSent = now;
                _conn.SendTcp(MsgType.Vitals, w => w.WriteRaw(now.SerializePayload()));
            }
        }

        public void Restore(VitalsState v) { _own = v; }

        /// <summary>Принудительно выставить свои виталсы (после рестарта/подключения).</summary>
        public void ForceOwn(VitalsState v)
        {
            GameAccess.SetVitals(v.Fatigue, v.Stress, v.Hunger, v.Thirst, v.Urine, v.Dirtiness);
            _lastSent = v;
        }
    }
}
