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
        private int _appliedVersion = -1;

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
            else if (haveClock && _appliedVersion != _conn.ClockVersion)
            {
                // Следуем за сервером только в момент прихода пакета: между пакетами (5 с)
                // наши часы идут сами, а сравнение со «старым» ServerClock откатывало бы время
                // назад каждый кадр. Разница — по модулю суток (23:59 vs 00:00 — это 1 минута).
                _appliedVersion = _conn.ClockVersion;
                float diff = Math.Abs(gameMinutes - _conn.ServerClock) % 1440f;
                if (diff > 720f) diff = 1440f - diff;
                if (diff > 2f)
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
