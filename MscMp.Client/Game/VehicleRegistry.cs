using System;
using System.Collections.Generic;
using UnityEngine;
using MscMp.Shared;

namespace MscMp.Client.Game
{
    /// <summary>
    /// Сопоставляет сетевой VehicleId с объектами в сцене.
    /// Имена объектов техники в MSC (уточняются аудитом, см. docs/AUDIT.md).
    /// </summary>
    public static class VehicleRegistry
    {
        private struct Entry
        {
            public VehicleId Id;
            public string[] Names; // кандидаты имени корневого объекта
            public bool AllowSecondInstance;
        }

        private static readonly Entry[] Entries =
        {
            // Точные имена из сцены level2 (сборка игры 08.09.2025)
            new Entry { Id = VehicleId.Satsuma,  Names = new[] { "SATSUMA(557kg, 248)" }, AllowSecondInstance = true },
            new Entry { Id = VehicleId.Satsuma2, Names = new[] { "SATSUMA_MP2" }, AllowSecondInstance = false },
            new Entry { Id = VehicleId.Jonnez,   Names = new[] { "JONNEZ ES(Clone)", "JONNEZ ES" } },
            new Entry { Id = VehicleId.Kekmet,   Names = new[] { "KEKMET(350-400psi)", "KEKMET" } },
            new Entry { Id = VehicleId.Gifu,     Names = new[] { "GIFU(750/450psi)", "GIFU" } },
            new Entry { Id = VehicleId.Hayosiko, Names = new[] { "HAYOSIKO(1500kg, 250)" } },
            new Entry { Id = VehicleId.Ferndale, Names = new[] { "FERNDALE(1630kg)", "FERNDALE" } },
            new Entry { Id = VehicleId.Ruscko,   Names = new[] { "RCO_RUSCKO12(270)", "RUSCKO" } },
            new Entry { Id = VehicleId.Boat,     Names = new[] { "BOAT" } },
            new Entry { Id = VehicleId.Flatbed,  Names = new[] { "FLATBED" } },
            new Entry { Id = VehicleId.Fittan,   Names = new[] { "FITTAN" } },
        };

        private static readonly Dictionary<int, GameObject> _byId = new Dictionary<int, GameObject>();
        private static readonly Dictionary<int, Rigidbody> _rigid = new Dictionary<int, Rigidbody>();

        /// <summary>Перерегистрировать технику (вызывать при загрузке сцены).</summary>
        public static void Scan()
        {
            SeatData.Clear();
            _byId.Clear();
            _rigid.Clear();
            foreach (var e in Entries)
            {
                foreach (var name in e.Names)
                {
                    var go = GameObject.Find(name);
                    if (go != null)
                    {
                        _byId[(int)e.Id] = go;
                        var rb = go.GetComponent<Rigidbody>();
                        if (rb == null) rb = Compat.GetComponentInChildren<Rigidbody>(go, true);
                        _rigid[(int)e.Id] = rb;
                        break;
                    }
                }
            }
        }

        public static GameObject Get(int vehicleId)
        {
            GameObject go;
            return _byId.TryGetValue(vehicleId, out go) ? go : null;
        }

        public static Rigidbody GetRigidbody(int vehicleId)
        {
            Rigidbody rb;
            return _rigid.TryGetValue(vehicleId, out rb) ? rb : null;
        }

        /// <summary>Зарегистрировать вторую сатсуму после клонирования.</summary>
        public static void RegisterSecondSatsuma(GameObject go)
        {
            _byId[(int)VehicleId.Satsuma2] = go;
            var rb = go.GetComponent<Rigidbody>();
            if (rb == null) rb = Compat.GetComponentInChildren<Rigidbody>(go, true);
            _rigid[(int)VehicleId.Satsuma2] = rb;
        }

        public static int RegisterDynamic(string name, GameObject go)
        {
            int id = 64 + _dynamicCount++;
            _byId[id] = go;
            var rb = go.GetComponent<Rigidbody>();
            if (rb != null) _rigid[id] = rb;
            return id;
        }
        private static int _dynamicCount;
    }
}
