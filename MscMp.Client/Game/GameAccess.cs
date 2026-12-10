using System;
using System.Collections.Generic;
using UnityEngine;
using HutongGames.PlayMaker;

namespace MscMp.Client.Game
{
    /// <summary>
    /// Доступ к внутренностям игры. Подтверждено аудитом (см. MscMpAudit.txt):
    /// - Деньги и виталсы — ГЛОБАЛЬНЫЕ переменные PlayMaker (ключи сейва ES2:
    ///   PlayerMoney, PlayerFatigue, PlayerStress, PlayerHunger, PlayerThirst,
    ///   PlayerUrine, PlayerDirtiness).
    /// - Часы — объект SUN/MAP, FSM "Clock" на дочернем объекте SUN:
    ///   float Hours (0..24) + float Minutes (0..1 — ДОЛЯ часа).
    /// </summary>
    public static class GameAccess
    {
        public static GameObject Player { get; private set; }

        // ---------- деньги ----------
        private static FsmFloat _money;

        public static bool MoneyFound { get; private set; }

        public static float GetMoney()
        {
            return _money != null ? _money.Value : 0f;
        }

        public static void SetMoney(float value)
        {
            if (_money != null) _money.Value = value;
        }

        // ---------- виталсы ----------
        private static FsmFloat _fatigue, _stress, _hunger, _thirst, _urine, _dirtiness;

        public static bool VitalsFound { get; private set; }

        public static bool GetVitals(out float fatigue, out float stress, out float hunger,
            out float thirst, out float urine, out float dirtiness)
        {
            fatigue = _fatigue != null ? _fatigue.Value : 0f;
            stress = _stress != null ? _stress.Value : 0f;
            hunger = _hunger != null ? _hunger.Value : 0f;
            thirst = _thirst != null ? _thirst.Value : 0f;
            urine = _urine != null ? _urine.Value : 0f;
            dirtiness = _dirtiness != null ? _dirtiness.Value : 0f;
            return VitalsFound;
        }

        public static bool SetVitals(float fatigue, float stress, float hunger,
            float thirst, float urine, float dirtiness)
        {
            if (!VitalsFound) return false;
            if (_fatigue != null) _fatigue.Value = fatigue;
            if (_stress != null) _stress.Value = stress;
            if (_hunger != null) _hunger.Value = hunger;
            if (_thirst != null) _thirst.Value = thirst;
            if (_urine != null) _urine.Value = urine;
            if (_dirtiness != null) _dirtiness.Value = dirtiness;
            return true;
        }

        // ---------- часы ----------
        private static PlayMakerFSM _clockFsm;   // SUN/.../SUN, FSM "Clock"
        private static FsmFloat _clockHours;     // 0..24
        private static FsmFloat _clockMinutes;   // 0..1 (доля часа!)

        public static bool ClockFound { get; private set; }

        /// <summary>Минуты суток 0..1440.</summary>
        public static bool GetClock(out float minutes)
        {
            minutes = 0f;
            if (_clockFsm == null) return false;
            minutes = _clockHours.Value * 60f + _clockMinutes.Value * 60f;
            return true;
        }

        public static bool SetClock(float minutes)
        {
            if (_clockFsm == null) return false;
            float h = Mathf.Floor(minutes / 60f) % 24f;
            float m = (minutes - Mathf.Floor(minutes / 60f) * 60f) / 60f;
            _clockHours.Value = h;
            _clockMinutes.Value = m;
            return true;
        }

        // ---------- инициализация ----------

        /// <summary>Вызывать после загрузки сцены игры.</summary>
        public static void Probe()
        {
            Player = GameObject.Find("PLAYER");
            ProbeGlobals();
            ProbeClock();
        }

        private static void ProbeGlobals()
        {
            MoneyFound = false;
            VitalsFound = false;
            try
            {
                var g = PlayMakerGlobals.Instance.Variables;
                _money = g.FindFsmFloat("PlayerMoney");
                _fatigue = g.FindFsmFloat("PlayerFatigue");
                _stress = g.FindFsmFloat("PlayerStress");
                _hunger = g.FindFsmFloat("PlayerHunger");
                _thirst = g.FindFsmFloat("PlayerThirst");
                _urine = g.FindFsmFloat("PlayerUrine");
                _dirtiness = g.FindFsmFloat("PlayerDirtiness");

                MoneyFound = _money != null;
                VitalsFound = _fatigue != null && _thirst != null;
            }
            catch { }
        }

        private static void ProbeClock()
        {
            ClockFound = false;
            _clockFsm = null;
            _clockHours = null;
            _clockMinutes = null;

            var sun = GameObject.Find("SUN");
            if (sun == null) return;
            foreach (var fsm in sun.GetComponentsInChildren<PlayMakerFSM>(true))
            {
                try
                {
                    if (fsm.FsmName != "Clock") continue;
                    var h = fsm.Fsm.Variables.FindFsmFloat("Hours");
                    var m = fsm.Fsm.Variables.FindFsmFloat("Minutes");
                    if (h != null && m != null)
                    {
                        _clockFsm = fsm;
                        _clockHours = h;
                        _clockMinutes = m;
                        ClockFound = true;
                        return;
                    }
                }
                catch { }
            }
        }

        public static string ProbeReport()
        {
            float m;
            return string.Format(
                "player={0} money={1}({2}) vitals={3} clock={4}({5}, {6:0.0} мин)",
                Player != null,
                MoneyFound ? "global" : "NOT FOUND", MoneyFound ? GetMoney().ToString("0") : "-",
                VitalsFound ? "globals" : "NOT FOUND",
                ClockFound ? "SUN/Clock" : "NOT FOUND",
                _clockFsm != null ? _clockFsm.gameObject.name : "-",
                GetClock(out m) ? m : -1f);
        }
    }
}
