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

        /// <summary>
        /// Клоны с сетевыми ключами. Ключ = имя + порядковый номер в обходе CARPARTS:
        /// имена запчастей не уникальны, а обход иерархии одинаков на всех клиентах.
        /// </summary>
        public static readonly List<KeyValuePair<string, GameObject>> Clones = new List<KeyValuePair<string, GameObject>>();

        public static readonly List<KeyValuePair<string, GameObject>> Originals = new List<KeyValuePair<string, GameObject>>();

        public static void Run()
        {
            if (_done) return;
            Originals.Clear();
            DuplicatedCount = 0;
            Clones.Clear();

            var partsRoot = GameObject.Find("CARPARTS");
            if (partsRoot == null)
            {
                MscMpClient.LogLine("CARPARTS не найден — дублирование запчастей пропущено.");
                return;
            }

            _done = true;
            // Копия списка: Instantiate меняет childCount.
            // CARPARTS -> (PartsCar|PartsMotor|PartsExtra|PartsGT) -> сами запчасти,
            // поэтому идём на 2 уровня вглубь (подтверждено аудитом).
            var toDup = new List<GameObject>();
            CollectParts(partsRoot.transform, 0, toDup);

            for (int i = 0; i < toDup.Count; i++)
            {
                var part = toDup[i];
                int index = ItemSync.PartIndex(part.name, i);
                Originals.Add(new KeyValuePair<string, GameObject>(part.name + "#" + index, part));
                Duplicate(part, index);
            }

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

        private static void Duplicate(GameObject original, int index)
        {
            var clone = UnityEngine.Object.Instantiate(original);
            clone.name = original.name + "_MP2";
            SecondSatsuma.IsolateMeshSaves(clone);
            // Смещение детерминированное: со случайным клоны лежали у игроков в разных местах.
            Vector3 offset = new Vector3(1.2f, 0f, ((index % 5) - 2) * 0.25f);
            clone.transform.position = original.transform.position + offset;

            var rb = clone.GetComponent<Rigidbody>();
            if (rb != null)
            {
                rb.position = clone.transform.position;
                rb.velocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
            }

            Clones.Add(new KeyValuePair<string, GameObject>(clone.name + "#" + index, clone));
            DuplicatedCount++;
        }

        public static void Reset() { _done = false; Clones.Clear(); Originals.Clear(); }
    }
}
