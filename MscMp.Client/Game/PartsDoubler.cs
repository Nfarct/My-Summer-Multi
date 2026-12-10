using System;
using System.Collections.Generic;
using UnityEngine;
using MscMp.Shared;

namespace MscMp.Client.Game
{
    /// <summary>
    /// Удвоение запчастей при старте: клонируем всех детей корневого объекта
    /// CARPARTS (подтверждено аудитом сцены — там игра держит свободные
    /// запчасти). Каждый игрок собирает свою сатсуму из своего набора.
    /// </summary>
    public static class PartsDoubler
    {
        private static bool _done;

        public static int DuplicatedCount { get; private set; }

        public static void Run()
        {
            if (_done) return;
            _done = true;
            DuplicatedCount = 0;

            var partsRoot = GameObject.Find("CARPARTS");
            if (partsRoot == null)
            {
                MscMpClient.LogLine("CARPARTS не найден — дублирование запчастей пропущено.");
                return;
            }

            // Копия списка: Instantiate меняет childCount.
            // CARPARTS -> (PartsCar|PartsMotor|PartsExtra|PartsGT) -> сами запчасти,
            // поэтому идём на 2 уровня вглубь (подтверждено аудитом).
            var toDup = new List<GameObject>();
            CollectParts(partsRoot.transform, 0, toDup);

            foreach (var go in toDup)
                Duplicate(go);

            MscMpClient.LogLine("Удвоено запчастей: " + DuplicatedCount + " (из " + toDup.Count + ")");
        }

        private static void CollectParts(Transform t, int depth, List<GameObject> result)
        {
            if (depth >= 2)
            {
                result.Add(t.gameObject);
                return;
            }
            foreach (Transform child in t)
                CollectParts(child, depth + 1, result);
        }

        private static void Duplicate(GameObject original)
        {
            var clone = UnityEngine.Object.Instantiate(original);
            clone.name = original.name + "_MP2";
            Vector3 offset = new Vector3(1.2f, 0f, UnityEngine.Random.Range(-0.5f, 0.5f));
            clone.transform.position = original.transform.position + offset;

            var rb = clone.GetComponent<Rigidbody>();
            if (rb != null)
            {
                rb.position = clone.transform.position;
                rb.velocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
            }

            DuplicatedCount++;
        }

        public static void Reset() { _done = false; }
    }
}
