using UnityEngine;
using MscMp.Shared;

namespace MscMp.Client.Game
{
    internal sealed class VehicleControls
    {
        private Drivetrain _drive;
        private CarController _controls;
        private GameObject _root;

        private void Bind(int id)
        {
            var root = VehicleRegistry.Get(id);
            if (root == _root) return;
            _root = root;
            _drive = root == null ? null : root.GetComponent<Drivetrain>();
            _controls = root == null ? null : root.GetComponent<CarController>();
        }

        private FuelTank Tank
        {
            get
            {
                return _drive != null && _drive.fuelTanks != null && _drive.fuelTanks.Length > 0 ?
                _drive.fuelTanks[0] : null;
            }
        }

        internal void Capture(ref VehicleNetState state)
        {
            Bind(state.Vehicle);
            if (_drive == null) return;
            state.HasDrive = true;
            state.Rpm = Mathf.Clamp(_drive.rpm, 0, 30000);
            state.Gear = (byte)Mathf.Clamp(_drive.gear, 0, 255);
            if (state.Rpm > 300f) state.Flags |= VehicleFlags.EngineOn;
            if (_controls != null)
            {
                state.Steering = Mathf.Clamp(_controls.steering, -1, 1);
                if (_controls.handbrakeInput > .5f) state.Flags |= VehicleFlags.Handbrake;
            }
            if (Tank != null) state.Fuel = Tank.currentFuel;
        }

        internal void Apply(VehicleNetState state)
        {
            if (!state.HasDrive) return;
            Bind(state.Vehicle);
            if (_drive == null) return;
            if (_drive.gearRatios != null && state.Gear < _drive.gearRatios.Length) _drive.gear = state.Gear;
            if (state.Rpm >= 0 && state.Rpm <= 30000) _drive.rpm = state.Rpm;
            if (_controls != null)
            {
                _controls.steering = Mathf.Clamp(state.Steering, -1, 1);
                _controls.handbrakeInput = (state.Flags & VehicleFlags.Handbrake) != 0 ? 1f : 0f;
            }
            if (Tank != null && state.Fuel >= 0 && state.Fuel <= Tank.tankCapacity) Tank.currentFuel = state.Fuel;
        }
    }
}
