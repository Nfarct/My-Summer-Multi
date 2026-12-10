using System;
using UnityEngine;
using MscMp.Client.Net;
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
        private readonly MpConnection _conn;
        private readonly VehicleSync _vehicles;
        private readonly RemotePlayerManager _remotes;

        private Transform _preParent;
        private Vector3 _prePosition;
        private int _seatVehicle = -1;

        public PassengerController(MpConnection conn, VehicleSync vehicles, RemotePlayerManager remotes)
        {
            _conn = conn;
            _vehicles = vehicles;
            _remotes = remotes;
        }

        public bool IsPassenger { get { return _seatVehicle >= 0; } }
        public int CurrentVehicle { get { return _seatVehicle; } }

        /// <summary>Предложение «сесть пассажиром» — ближайшая техника с водителем-чужаком.</summary>
        public int GetOffer()
        {
            var player = GameAccess.Player;
            if (player == null || IsPassenger) return -1;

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
            // техника не наша и не «свободна» (есть чужой владелец)
            if (_vehicles.IsOwnedByUs(vehicleId)) return false;
            // считаем владельцем удалённого — реальный чек по EnterVehicle relay
            return _remotes.IsVehicleDrivenByRemote(vehicleId);
        }

        public void EnterAsPassenger(int vehicleId)
        {
            if (IsPassenger) return;
            var player = GameAccess.Player;
            if (player == null) return;

            _preParent = player.transform.parent;
            _prePosition = player.transform.position;
            _seatVehicle = vehicleId;

            _vehicles.NotifyEnter(vehicleId, SeatKind.Passenger);
        }

        public void Exit()
        {
            if (!IsPassenger) return;
            var player = GameAccess.Player;
            if (player != null)
            {
                player.transform.SetParent(_preParent, false);
                player.transform.position = _prePosition;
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
            if (!SeatData.GetPassengerSeat(_seatVehicle, out seat))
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
