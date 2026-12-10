using System;
using UnityEngine;
using MscMp.Shared;

namespace MscMp.Client.Game
{
    /// <summary>
    /// Создаёт вторую сатсуму: клонирует оригинал со всей иерархией,
    /// оттаскивает её во двор и регистрирует как Satsuma2.
    /// Слот 0 «владеет» первой, слот 1 — второй (владение = кто сел за руль).
    /// </summary>
    public static class SecondSatsuma
    {
        private static bool _created;

        public static GameObject Instance { get; private set; }

        /// <summary>
        /// Смещение второй сатсумы от первой, метры. По умолчанию — чуть южнее дома.
        /// Точные координаты двора уточняются аудитом; задать можно в конфиге.
        /// </summary>
        public static Vector3 Offset = new Vector3(0f, 0f, -8f);

        public static bool EnsureCreated()
        {
            if (_created && Instance != null) return true;
            var original = VehicleRegistry.Get((int)VehicleId.Satsuma);
            if (original == null) return false;

            var clone = UnityEngine.Object.Instantiate(original);
            clone.name = "SATSUMA_MP2";
            clone.transform.position = original.transform.position + Offset;

            // Сдвигаем физику, если корень с Rigidbody
            var rb = clone.GetComponent<Rigidbody>();
            if (rb != null)
            {
                rb.position = clone.transform.position;
                rb.velocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
            }

            VehicleRegistry.RegisterSecondSatsuma(clone);
            Instance = clone;
            _created = true;
            MscMpClient.LogLine("Вторая сатсума создана: " + clone.transform.position);
            return true;
        }

        public static void Reset() { _created = false; Instance = null; }
    }
}
