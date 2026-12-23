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
    ///   float Hours (0..24) + float Minutes (0..59).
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
        private static FsmFloat _clockMinutes;   // 0..59

        public static bool ClockFound { get; private set; }

        /// <summary>Минуты суток 0..1440.</summary>
        public static bool GetClock(out float minutes)
        {
            minutes = 0f;
            if (_clockFsm == null) return false;
            minutes = (_clockHours.Value * 60f + _clockMinutes.Value) % 1440f;
            return true;
        }

        public static bool SetClock(float minutes)
        {
            if (_clockFsm == null) return false;
            if (!(minutes >= 0f && minutes < 1440f)) return false;
            int hour = (int)(minutes / 60f);
            float minute = minutes - hour * 60f;
            int block = hour / 2 * 2;
            float elapsed = minutes - block * 60f;
            foreach (var f in _clockFsm.gameObject.GetComponents<PlayMakerFSM>())
            {
                if (f.FsmName != "Color") continue;
                string state = block.ToString("00") + "-" + ((block + 2) % 24).ToString("00");
                if (f.ActiveStateName != state) SceneState.Enter(f, state);
                f.Fsm.Variables.FindFsmFloat("Minutes").Value = elapsed;
                var night = f.Fsm.Variables.FindFsmBool("Night");
                if (night != null) night.Value = hour >= 22 || hour < 6;
                AlignTimer(f, "EaseColor", elapsed);
            }
            string target = (hour == 0 ? 24 : hour).ToString();
            if (_clockFsm.ActiveStateName != target) SceneState.Enter(_clockFsm, target);
            _clockHours.Value = hour == 0 ? 24 : hour;
            _clockMinutes.Value = minute;
            AlignTimer(_clockFsm, "Wait", minute);
            var pivot = _clockFsm.transform.parent;
            if (pivot != null)
                foreach (var f in pivot.GetComponents<PlayMakerFSM>())
                    if (f.FsmName == "Rotation")
                        f.Fsm.Variables.FindFsmFloat("Rotation").Value = (minutes + 600f) % 1440f * .25f;
            return true;
        }

        // Wait and EaseColor have their own time origin, independent of Minutes.
        private static void AlignTimer(PlayMakerFSM f, string action, float minutes)
        {
            var rate = f.Fsm.Variables.FindFsmFloat("MinutesAdd");
            if (rate == null || rate.Value <= 0f) return;
            foreach (var a in f.Fsm.ActiveState.Actions)
            {
                if (a == null || a.GetType().Name != action) continue;
                for (var type = a.GetType(); type != null; type = type.BaseType)
                {
                    var field = type.GetField("startTime", System.Reflection.BindingFlags.Instance |
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
                    if (field == null || field.FieldType != typeof(float)) continue;
                    var timer = type.GetField(action == "Wait" ? "timer" : "runningTime",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic |
                        System.Reflection.BindingFlags.Public);
                    float now = (float)field.GetValue(a);
                    if (timer != null && timer.FieldType == typeof(float))
                    {
                        float elapsed = (float)timer.GetValue(a);
                        if (Math.Abs(now - Time.realtimeSinceStartup) > .05f && Math.Abs(now - Time.time) > .05f)
                            now += elapsed;
                        timer.SetValue(a, minutes / rate.Value);
                    }
                    field.SetValue(a, now - minutes / rate.Value);
                    break;
                }
            }
        }

        public static int Day
        {
            get { var d = PlayMakerGlobals.Instance.Variables.FindFsmInt("GlobalDay"); return d == null ? 0 : d.Value; }
            set
            {
                var d = PlayMakerGlobals.Instance.Variables.FindFsmInt("GlobalDay");
                if (d != null && value >= 1 && value <= 7 && d.Value != value) d.Value = value;
            }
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
