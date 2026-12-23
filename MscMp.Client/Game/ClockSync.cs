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
        private readonly WeatherSync _weather=new WeatherSync();
        private float _sendTimer;
        private int _appliedVersion = -1;
        private int _session = -1;
        internal void Reset() { _session = _appliedVersion = -1; _sendTimer = 0f; }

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

            if (haveClock && _session != _conn.PlayerId)
            {
                _session = _conn.PlayerId;
                _weather.Bind();
                if (_conn.IsClockAuthority && _conn.ServerDay > 0)
                {
                    GameAccess.Day = _conn.ServerDay;
                    GameAccess.SetClock(_conn.ServerClock);
                    gameMinutes = _conn.ServerClock;
                }
            }

            if (_conn.IsClockAuthority)
            {
                // Шлём наше время серверу
                _sendTimer -= dt;
                if (_sendTimer <= 0f && haveClock)
                {
                    _sendTimer = 1f;
                    _conn.SendTcp(MsgType.Clock, w =>
                    {
                        w.WriteSingle(gameMinutes).WriteByte((byte)GameAccess.Day);
                        _weather.Write(w);
                    });
                }
            }
            else if (haveClock && _appliedVersion != _conn.ClockVersion)
            {
                // Следуем за сервером только в момент прихода пакета: между пакетами
                // наши часы идут сами, а сравнение со «старым» ServerClock откатывало бы время
                // назад каждый кадр. Разница — по модулю суток (23:59 vs 00:00 — это 1 минута).
                _appliedVersion = _conn.ClockVersion;
                _weather.Apply(_conn.Weather);
                GameAccess.Day = _conn.ServerDay;
                float corrected = (_conn.ServerClock + Math.Min(_conn.PingMs, 1000) * .0001f) % 1440f;
                float diff = Math.Abs(gameMinutes - corrected) % 1440f;
                if (diff > 720f) diff = 1440f - diff;
                if (diff > .45f) GameAccess.SetClock(corrected);
            }
        }

        /// <summary>Утро наступило (все поспали) — сервер уже прыгнул на 07:00.</summary>
        public void HandleWakeUp()
        {
            // Игра сама просыпает игрока по своему циклу сна; подстраховываем часы.
            GameAccess.Day = _conn.ServerDay;
            GameAccess.SetClock(_conn.ServerClock);
        }
    }
}
