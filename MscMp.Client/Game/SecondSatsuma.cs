using UnityEngine;
using MscMp.Shared;

namespace MscMp.Client.Game
{
    /// <summary>Создаёт вторую Satsuma на свободном участке подъездной дорожки.</summary>
    public static class SecondSatsuma
    {
        public static GameObject Instance { get; private set; }

        public static bool EnsureCreated()
        {
            if (Instance != null) return true;
            var original = VehicleRegistry.Get((int)VehicleId.Satsuma);
            if (original == null) return false;

            Vector3 position;
            if (!TryFindParkingSpot(original.transform.position, out position))
            {
                MscMpClient.LogLine("Нет свободного места для второй Satsuma на подъездной дорожке.");
                return false;
            }

            // Сразу создаём всю иерархию вдали от оригинала, включая дочерние Rigidbody.
            var clone = (GameObject)Object.Instantiate(original, position, Quaternion.Euler(0f, 180f, 0f));
            try
            {
                clone.name = "SATSUMA_MP2";
                IsolateSetup(clone);
                IsolateMeshSaves(clone);

                // При загрузке сцены оригинал временно прикреплён к миру.
                // Скопированное крепление удерживает копию над землёй.
                foreach (var joint in clone.GetComponents<FixedJoint>())
                    if (joint.connectedBody == null) Object.Destroy(joint);

                var rb = clone.GetComponent<Rigidbody>();
                if (rb != null)
                {
                    rb.isKinematic = false;
                    rb.velocity = Vector3.zero;
                    rb.angularVelocity = Vector3.zero;
                }
                VehicleRegistry.RegisterSecondSatsuma(clone);
                Instance = clone;
            }
            catch
            {
                clone.SetActive(false);
                Object.Destroy(clone);
                throw;
            }

            MscMpClient.LogLine("Satsuma: " + original.transform.position + ", Satsuma 2: " + position);
            return true;
        }

        // A cloned panel has no independent ES2 save path. Otherwise both
        // copies try to write the same mesh on application exit.
        internal static void IsolateMeshSaves(GameObject clone)
        {
            foreach (var save in clone.GetComponentsInChildren<ES2Auto>(true))
                save.saveMesh = false;
        }

        private static void IsolateSetup(GameObject clone)
        {
            // До первого Start: Setup иначе загрузит координаты первой машины,
            // а при сохранении перезапишет их. Оставляем работу колёс и LOD.
            foreach (var fsm in clone.GetComponents<PlayMakerFSM>())
            {
                if (fsm.FsmName != "Setup") continue;
                foreach (var state in fsm.Fsm.States)
                {
                    foreach (var action in state.Actions)
                    {
                        if (action == null) continue;
                        var name = action.GetType().Name;
                        if (name == "LoadTransform" || name == "SaveTransform")
                            action.Enabled = false;

                        // State 1 назначает TheCar/Car и добавляет новый FixedJoint.
                        if (state.Name == "State 1" && (name == "SetGameObject" ||
                            name == "SetObjectValue" || name == "AddComponent"))
                            action.Enabled = false;
                    }
                }
            }
        }

        internal static bool TryFindParkingSpot(Vector3 original, out Vector3 position)
        {
            // Вдоль гравийной дорожки от гаража. Направление -Z ведёт в смотровую яму.
            for (int i = 0; i < 4; i++)
            {
                var point = new Vector3(-16.23f, 0f, 17.37f + 6f * i);
                var delta = point - original;
                if (delta.x * delta.x + delta.z * delta.z < 25f) continue;

                bool blocked = false;
                foreach (var c in Physics.OverlapSphere(point, 2.4f))
                    if (!c.isTrigger && c.attachedRigidbody != null) { blocked = true; break; }
                if (blocked) continue;

                // Проверяем центр и углы кузова. На этой части двора гравий на Y = -0.59.
                float highest = -1f;
                for (int j = 0; j < 5; j++)
                {
                    var offset = j == 4 ? Vector3.zero :
                        new Vector3((j & 1) == 0 ? -0.85f : 0.85f, 0f, j < 2 ? -1.9f : 1.9f);
                    float ground = float.NegativeInfinity;
                    foreach (var hit in Physics.RaycastAll(point + offset + Vector3.up * 2f, Vector3.down, 3f))
                        if (!hit.collider.isTrigger) ground = Mathf.Max(ground, hit.point.y);
                    if (ground < -0.75f || ground > -0.45f) { blocked = true; break; }
                    highest = Mathf.Max(highest, ground);
                }
                if (blocked) continue;

                position = point + Vector3.up * (highest + 0.6f);
                return true;
            }
            position = Vector3.zero;
            return false;
        }

        public static void Reset() { Instance = null; }
    }
}
