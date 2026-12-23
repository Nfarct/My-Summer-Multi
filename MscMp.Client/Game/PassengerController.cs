using System;
using UnityEngine;
using MscMp.Shared;

namespace MscMp.Client.Game
{
    /// <summary>
    /// Посадка в технику как пассажир: рядом с техникой, в которой едет
    /// удалённый игрок, жмём клавишу — телепорт на место пассажира и следование
    /// за машиной. Второй игрок может ехать с водителем (лодка, мотоцикл,
    /// трактор, фургон и т.д.).
    /// </summary>
    public sealed class PassengerController
    {
        private readonly VehicleSync _vehicles;
        private int _pending = -1;

        private Transform _preParent;
        private int _seatVehicle = -1;

        public PassengerController(VehicleSync vehicles)
        {
            _vehicles = vehicles;
        }

        public bool IsPassenger { get { return _seatVehicle >= 0; } }
        public int CurrentVehicle { get { return _seatVehicle; } }

        /// <summary>Предложение «сесть пассажиром» — ближайшая техника с водителем-чужаком.</summary>
        public int GetOffer()
        {
            var player = GameAccess.Player;
            if (player == null || IsPassenger || _pending >= 0 || _vehicles.LocalVehicleId >= 0) return -1;

            Vector3 pos = player.transform.position;
            int best = -1;
            float bestDist = 4f; // метров
            for (int id = 0; id < 16; id++)
            {
                var go = VehicleRegistry.Get(id);
                if (go == null) continue;
                // водитель должен быть удалённым игроком
                if (!IsRemoteDriven(id)) continue;
                float d = Vector3.Distance(pos, go.transform.position);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = id;
                }
            }
            return best;
        }

        private bool IsRemoteDriven(int vehicleId)
        {
            return _vehicles.Driver(vehicleId) >= 0 && !_vehicles.IsOwnedByUs(vehicleId);
        }

        public void EnterAsPassenger(int vehicleId)
        {
            if (IsPassenger || _pending >= 0 || GameAccess.Player == null || !IsRemoteDriven(vehicleId)) return;
            _pending = vehicleId;
            _vehicles.NotifyEnter(vehicleId, SeatKind.Passenger);
        }

        public void Confirm(int id, bool accepted)
        {
            if (id != _pending) return;
            _pending = -1;
            var player = GameAccess.Player;
            if (!accepted || player == null || !IsRemoteDriven(id))
            {
                _vehicles.CancelSeat(id);
                if (accepted) _vehicles.NotifyExit(id);
                return;
            }
            _preParent = player.transform.parent;
            _seatVehicle = id;
        }

        public void Exit()
        {
            if (_pending >= 0)
            {
                _vehicles.NotifyExit(_pending);
                _pending = -1;
            }
            if (!IsPassenger) return;
            var player = GameAccess.Player;
            if (player != null)
            {
                player.transform.SetParent(_preParent, true);
            }
            _vehicles.NotifyExit(_seatVehicle);
            _seatVehicle = -1;
            _preParent = null;
        }

        public void Update()
        {
            if (!IsPassenger) return;
            var player = GameAccess.Player;
            if (player == null) return;

            Vector3 seat;
            if (!IsRemoteDriven(_seatVehicle) || !SeatData.GetPassengerSeat(_seatVehicle, out seat))
            {
                Exit();
                return;
            }

            // Держим игрока на месте пассажира (физику движения игрушим минимально)
            player.transform.position = seat;

            // Вышли из зоны техники (машина пропала/удалилась) — выходим
            var go = VehicleRegistry.Get(_seatVehicle);
            if (go == null)
                Exit();
        }
    }
}
