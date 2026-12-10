using System;
using UnityEngine;
using MscMp.Shared;
using MscMp.Client.Net;

namespace MscMp.Client.Game
{
    /// <summary>
    /// Синхронизация времени суток. Authority-клиент (первый вошедший) шлёт
    /// серверу игровые минуты; остальные выставляют у себя. Если authority
    /// вышел — сервер передаёт право следующему (Welcome новым игрокам + relay).
    /// </summary>
    public sealed class ClockSync
    {
        private readonly MpConnection _conn;
        private float _sendTimer;

        public bool IsAuthority { get { return _conn.IsClockAuthority; } }

        public ClockSync(MpConnection conn)
        {
            _conn = conn;
        }

        public void Update(float dt)
        {
            if (!_conn.IsConnected) return;

            float gameMinutes;
            bool haveClock = GameAccess.GetClock(out gameMinutes);

            if (_conn.IsClockAuthority)
            {
                // Шлём наше время серверу
                _sendTimer -= dt;
                if (_sendTimer <= 0f && haveClock)
                {
                    _sendTimer = 5f;
                    _conn.SendTcp(MsgType.Clock, w => w.WriteSingle(gameMinutes));
                }
            }
            else
            {
                // Следуем за сервером
                if (haveClock && Math.Abs(gameMinutes - _conn.ServerClock) > 1f)
                    GameAccess.SetClock(_conn.ServerClock);
            }
        }

        /// <summary>Утро наступило (все поспали) — сервер уже прыгнул на 07:00.</summary>
        public void HandleWakeUp()
        {
            // Игра сама просыпает игрока по своему циклу сна; подстраховываем часы.
            GameAccess.SetClock(_conn.ServerClock);
        }
    }
}
