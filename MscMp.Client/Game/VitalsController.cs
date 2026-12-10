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

        public VitalsState RemoteVitals { get; private set; }

        public VitalsController(MpConnection conn)
        {
            _conn = conn;
        }

        public void Update(float dt)
        {
            if (!_conn.IsConnected || !GameAccess.VitalsFound) return;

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

        /// <summary>Виталсы другого игрока (для поведения его аватара).</summary>
        public void HandleRemote(VitalsState v)
        {
            RemoteVitals = v;
        }

        /// <summary>Принудительно выставить свои виталсы (после рестарта/подключения).</summary>
        public void ForceOwn(VitalsState v)
        {
            GameAccess.SetVitals(v.Fatigue, v.Stress, v.Hunger, v.Thirst, v.Urine, v.Dirtiness);
            _lastSent = v;
        }
    }
}
