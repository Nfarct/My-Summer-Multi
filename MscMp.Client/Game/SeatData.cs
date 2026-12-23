using System;
using System.Collections.Generic;
using UnityEngine;
using MscMp.Shared;

namespace MscMp.Client.Game
{
    /// <summary>
    /// Пассажирские места. Точные якоря подтверждены аудитом сцены:
    /// у большинства машин есть дочерний Rigidbody "MassPassenger"
    /// (SATSUMA, HAYOSIKO, FERNDALE, RUSCKO), у GIFU — "PlayerPivot",
    /// у KEKMET — "seat". Лодка — табличный offset.
    /// </summary>
    public static class SeatData
    {
        // Порядок важен: сначала самые точные.
        private static readonly string[] SeatObjectNames =
        {
            "MassPassenger", "PlayerPivot", "pivot_seat_passenger", "seat"
        };

        // Локальные offset-ы запасные (указаны относительно корня техники).
        private static readonly Dictionary<int, Vector3> FallbackOffsets =
            new Dictionary<int, Vector3>
            {
                { (int)VehicleId.Satsuma,  new Vector3(0.3f, 0.6f, -0.1f) },
                { (int)VehicleId.Satsuma2, new Vector3(0.3f, 0.6f, -0.1f) },
                { (int)VehicleId.Jonnez,   new Vector3(0f, 0.75f, -0.45f) },  // сзади
                { (int)VehicleId.Kekmet,   new Vector3(0f, 1.5f, 0.55f) },
                { (int)VehicleId.Gifu,     new Vector3(-0.7f, 2.0f, 2.7f) },
                { (int)VehicleId.Hayosiko, new Vector3(0.4f, 1.2f, 1.1f) },
                { (int)VehicleId.Ferndale, new Vector3(0.4f, 1.0f, -0.1f) },
                { (int)VehicleId.Ruscko,   new Vector3(0.3f, 0.8f, 0.0f) },
                { (int)VehicleId.Boat,     new Vector3(0f, 0.6f, -1.2f) },   // скамья в корме
            };

        // A null hit is cached as well: boats and mopeds use the fixed offsets.
        private static readonly Dictionary<int,Transform> Anchors = new Dictionary<int,Transform>();
        public static void Clear() { Anchors.Clear(); }

        /// <summary>Мировая точка пассажирского места.</summary>
        public static bool GetPassengerSeat(int vehicleId, out Vector3 worldPos)
        {
            worldPos = default(Vector3);
            var go = VehicleRegistry.Get(vehicleId);
            if (go == null) return false;

            // 1. точный якорь (MassPassenger / PlayerPivot / ...)
            Transform anchor;
            if (!Anchors.TryGetValue(vehicleId,out anchor) || (anchor != null && !anchor.IsChildOf(go.transform)))
            {
                anchor = null;
                if (vehicleId != (int)VehicleId.Boat && vehicleId != (int)VehicleId.Jonnez)
                    foreach (var name in SeatObjectNames)
                    {
                        anchor = FindDeep(go.transform, name);
                        if (anchor != null && anchor != go.transform) break;
                    }
                Anchors[vehicleId] = anchor;
            }
            if (anchor != null && anchor != go.transform)
            {
                worldPos = anchor.position;
                return true;
            }

            // 2. fallback offset
            Vector3 off;
            if (FallbackOffsets.TryGetValue(vehicleId, out off))
            {
                worldPos = go.transform.TransformPoint(off);
                return true;
            }
            return false;
        }

        private static Transform FindDeep(Transform root, string name)
        {
            if (string.Equals(root.name, name, StringComparison.OrdinalIgnoreCase)) return root;
            for (int i = 0; i < root.childCount; i++)
            {
                var r = FindDeep(root.GetChild(i), name);
                if (r != null) return r;
            }
            return null;
        }
    }
}
