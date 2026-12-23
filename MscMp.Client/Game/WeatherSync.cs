using UnityEngine;
using HutongGames.PlayMaker;
using MscMp.Shared;

namespace MscMp.Client.Game
{
    internal sealed class WeatherSync
    {
        private PlayMakerFSM _clouds;
        private FsmInt _type;
        private FsmFloat _x, _z, _speed, _rotation, _thunder;
        private bool _ready;
        internal void Bind()
        {
            _clouds = null; _ready = false;
            var go = GameObject.Find("MAP/CloudSystem/Clouds");
            if (go == null) return;
            foreach (var f in go.GetComponents<PlayMakerFSM>())
            {
                if (f.FsmName != "Weather") continue;
                _clouds = f;
                var v = f.Fsm.Variables;
                _type = v.FindFsmInt("WeatherType");
                _x = v.FindFsmFloat("PosX"); _z = v.FindFsmFloat("PosZ");
                _speed = v.FindFsmFloat("Speed"); _rotation = v.FindFsmFloat("Rotation");
                _thunder = v.FindFsmFloat("ThunderForce");
                _ready = _type != null && _x != null && _z != null && _speed != null && _rotation != null && _thunder != null;
            }
        }
        internal void Write(PacketWriter w)
        {
            if (!_ready || _clouds == null || _clouds.ActiveStateName != "Move clouds") return;
            new WeatherState
            {
                Type = (byte)_type.Value,
                X = _x.Value,
                Z = _z.Value,
                Speed = _speed.Value,
                Rotation = _rotation.Value,
                Thunder = _thunder.Value
            }.Write(w);
        }
        internal void Apply(WeatherState s)
        {
            if (!_ready || s == null || _clouds == null || _clouds.ActiveStateName != "Move clouds") return;
            bool change = _type.Value != s.Type;
            var tr = _clouds.transform;
            if (change || Mathf.Abs(_x.Value - s.X) > 8 || Mathf.Abs(_z.Value - s.Z) > 8)
            {
                tr.position = new Vector3(s.X, tr.position.y, s.Z);
                tr.rotation = Quaternion.Euler(0, s.Rotation, 0);
                _type.Value = s.Type;
                if (change) SceneState.Enter(_clouds, "State 2");
                _rotation.Value = s.Rotation; _x.Value = s.X; _z.Value = s.Z;
            }
            _speed.Value = s.Speed;
            _thunder.Value = s.Thunder;
        }
    }
}
