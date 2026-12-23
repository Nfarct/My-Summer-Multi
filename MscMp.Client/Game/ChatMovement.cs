using System.Reflection;
using UnityEngine;

namespace MscMp.Client.Game
{
    internal static class ChatMovement
    {
        private static Component _motor;
        private static FieldInfo _control;
        private static bool _original;

        internal static void Set(bool typing)
        {
            if (!typing)
            {
                if (_motor != null && _control != null && _original)
                    _control.SetValue(_motor, true);
                _control = null;
                _motor = null;
                return;
            }
            if (_motor != null || GameAccess.Player == null) return;
            _motor = GameAccess.Player.GetComponent("CharacterMotor");
            if (_motor == null) return;
            _control = _motor.GetType().GetField("canControl");
            if (_control == null || _control.FieldType != typeof(bool)) { _control = null; return; }
            _original = (bool)_control.GetValue(_motor);
            _control.SetValue(_motor, false);
        }
    }
}
