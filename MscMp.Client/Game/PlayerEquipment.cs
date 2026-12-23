using UnityEngine;
using HutongGames.PlayMaker;

namespace MscMp.Client.Game
{
    // Локальное состояние руки. Инструменты в режиме 2 — отдельные объекты камеры.
    internal static class PlayerEquipment
    {
        private static FixedJoint _joint;
        private static FsmGameObject _picked, _item, _inHand;
        private static FsmBool _empty;
        private static readonly string[] Tools = { "Spanner", "Screwdriver", "Ratchet", "SparkplugWrench", "Ruler/Pivot/mesh" };
        private static readonly Transform[] Models = new Transform[Tools.Length];
        private static float _usingUntil;

        internal static void Bind()
        {
            _joint = null;
            _picked = _item = _inHand = null;
            _empty = null;
            _usingUntil = -1;
            System.Array.Clear(Models, 0, Models.Length);
            var player = GameAccess.Player;
            if (player == null) return;
            var camera = player.transform.Find("Pivot/AnimPivot/Camera/FPSCamera");
            if (camera == null) return;
            for (int i = 0; i < Models.Length; i++)
                Models[i] = camera.Find("2Spanner/Pivot/" + Tools[i]);

            var hand = camera.Find("1Hand_Assemble/Hand");
            if (hand == null) return;
            _joint = hand.GetComponent<FixedJoint>();
            foreach (var fsm in hand.GetComponents<PlayMakerFSM>())
            {
                if (fsm.FsmName != "PickUp") continue;
                var vars = fsm.Fsm.Variables;
                _empty = vars.FindFsmBool("HandEmpty");
                _picked = vars.FindFsmGameObject("PickedObject");
                _item = vars.FindFsmGameObject("Item");
                _inHand = PlayMakerGlobals.Instance.Variables.FindFsmGameObject("ItemInHand");
                break;
            }
        }

        internal static GameObject HeldObject()
        {
            if (_joint != null && _joint.gameObject.activeInHierarchy && _joint.connectedBody != null)
                return _joint.connectedBody.gameObject;
            if (_empty == null || _empty.Value) return null;
            if (_inHand != null && _inHand.Value != null) return _inHand.Value;
            if (_item != null && _item.Value != null) return _item.Value;
            if (_picked == null) return null;
            return _picked.Value;
        }

        internal static void Poll()
        {
            if (Input.GetAxis("Mouse ScrollWheel") != 0f || Input.GetMouseButtonDown(0))
                _usingUntil = Time.time + 0.28f;
        }

        // Свободный байт AnimationId. Ноль — пустая рука, старший бит — работа инструментом.
        internal static byte ToolCode()
        {
            for (int i = 0; i < Models.Length; i++)
                if (Models[i] != null && Models[i].gameObject.activeInHierarchy)
                    return (byte)((i + 1) | (Time.time < _usingUntil ? 128 : 0));
            return 0;
        }

        internal static GameObject ShowTool(Transform hand, int id)
        {
            if (hand == null || id < 1 || id > Models.Length) return null;
            var source = Models[id - 1];
            if (source == null) return null;
            var filter = source.GetComponent<MeshFilter>();
            var renderer = source.GetComponent<MeshRenderer>();
            if (filter == null || filter.sharedMesh == null || renderer == null) return null;

            // Только графика, без копирования камеры, FSM, звуков и коллайдеров.
            var grip = new GameObject("HeldTool");
            grip.transform.SetParent(hand, false);
            var mesh = new GameObject(Tools[id - 1]);
            mesh.transform.SetParent(grip.transform, false);
            mesh.AddComponent<MeshFilter>().sharedMesh = filter.sharedMesh;
            mesh.AddComponent<MeshRenderer>().sharedMaterials = renderer.sharedMaterials;
            var bounds = filter.sharedMesh.bounds;
            float size = Mathf.Max(bounds.size.x, Mathf.Max(bounds.size.y, bounds.size.z));
            float scale = 0.24f / Mathf.Max(size, 0.001f);
            mesh.transform.localScale = Vector3.one * scale;
            mesh.transform.localPosition = bounds.center * -scale;
            return grip;
        }
    }
}
