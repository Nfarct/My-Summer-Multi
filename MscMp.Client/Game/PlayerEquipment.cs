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
        // The first-person mesh already exists in every client. Only the id travels.
        private static readonly string[] Props =
        {
            "Drink/Hand/BeerBottle","Drink/Hand/HandMilk/Milk","Drink/Hand/HandJuice/JuiceCan",
            "Drink/Hand/Coffee","Drink/Hand/MilkGlass","Drink/Hand/ShotGlass",
            "Drink/Hand/SpiritBottle","Drink/Hand/BoozeBottle","Drink/Hand/CoffeeGranny",
            "Hello","Fist","MiddleFinger","Hand Push","Lift","SleepEyes","SaunaThrow"
        };
        private static readonly Transform[] ActiveProps=new Transform[Props.Length];
        private static FsmFloat _hunger;
        private static float _lastHunger,_eatUntil;

        internal static void Bind()
        {
            _joint = null;
            _picked = _item = _inHand = null;
            _empty = null;
            _usingUntil = _eatUntil = -1;
            System.Array.Clear(ActiveProps,0,ActiveProps.Length);
            _hunger=PlayMakerGlobals.Instance.Variables.FindFsmFloat("PlayerHunger");
            _lastHunger=_hunger==null?0:_hunger.Value;
            System.Array.Clear(Models, 0, Models.Length);
            var player = GameAccess.Player;
            if (player == null) return;
            var camera = player.transform.Find("Pivot/AnimPivot/Camera/FPSCamera");
            if (camera == null) return;
            for (int i = 0; i < Models.Length; i++)
                Models[i] = camera.Find("2Spanner/Pivot/" + Tools[i]);

            for(int i=0;i<Props.Length;i++) ActiveProps[i]=camera.Find("FPSCamera/"+Props[i]);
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
            if (_hunger!=null)
            {
                if (_lastHunger-_hunger.Value>1f) _eatUntil=Time.time+1.15f;
                _lastHunger=_hunger.Value;
            }
            if (Input.GetAxis("Mouse ScrollWheel") != 0f || Input.GetMouseButtonDown(0))
                _usingUntil = Time.time + 0.28f;
        }

        // Свободный байт AnimationId. Ноль — пустая рука, старший бит — работа инструментом.
        internal static byte ToolCode()
        {
            for (int i = 0; i < Models.Length; i++)
                if (Models[i] != null && Models[i].gameObject.activeInHierarchy)
                    return (byte)((i + 1) | (Time.time < _usingUntil ? 128 : 0));
            for(int i=0;i<ActiveProps.Length;i++)
                if (ActiveProps[i]!=null && ActiveProps[i].gameObject.activeInHierarchy) return (byte)(10+i);
            return (byte)(Time.time<_eatUntil ? 26 : 0);
        }

        internal static GameObject ShowTool(Transform hand, int id)
        {
            bool drink=id>=10 && id<=18;
            if (hand == null || !drink && (id < 1 || id > Models.Length)) return null;
            var source = drink?ActiveProps[id-10]:Models[id - 1];
            if (source == null) return null;
            var filter = source.GetComponent<MeshFilter>();
            var renderer = source.GetComponent<MeshRenderer>();
            if (filter == null || filter.sharedMesh == null || renderer == null) return null;

            // Только графика, без копирования камеры, FSM, звуков и коллайдеров.
            var grip = new GameObject("HeldTool");
            grip.transform.SetParent(hand, false);
            var mesh = new GameObject(drink ? source.name : Tools[id - 1]);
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
