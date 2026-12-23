using UnityEngine;
using HutongGames.PlayMaker;
using MscMp.Shared;

namespace MscMp.Client.Game
{
    // Only the visual walker is animated. No AI, joint or player controller is copied.
    public sealed class AvatarPose : MonoBehaviour
    {
        private static GameObject _local;
        private static Transform _smoking, _eyes;
        private static FsmFloat _height;
        private static CharacterController _controller;

        internal static void Read(ref PlayerNetState state)
        {
            var player = GameAccess.Player;
            if (player == null) return;
            if (_local != player)
            {
                _local = player;
                _height = null;
                _eyes = player.transform.Find("Pivot/AnimPivot/Camera/FPSCamera/FPSCamera");
                _smoking = _eyes == null ? null : _eyes.Find("Smoking");
                _controller = player.GetComponent<CharacterController>();
                foreach (var f in player.GetComponents<PlayMakerFSM>())
                    if (f.FsmName == "Crouch") _height = f.Fsm.Variables.FindFsmFloat("Position");
            }
            if (_height != null && state.Seat == 0)
            {
                if (_height.Value < 1.18f) state.Flags |= PlayerFlags.Crouch;
                if (_height.Value < .58f) state.Flags |= PlayerFlags.Low;
            }
            if (_smoking != null && _smoking.gameObject.activeInHierarchy) state.Flags |= PlayerFlags.Smoking;
            if (_controller != null && _controller.enabled && !_controller.isGrounded && state.Seat == 0)
                state.Flags |= PlayerFlags.Airborne;
            if (_eyes != null) state.Look = (byte)Mathf.Clamp(90 + Mathf.DeltaAngle(0, _eyes.eulerAngles.x), 1, 179);
        }

        private Transform _body, _head, _upper, _cigarette, _anchor, _car;
        private readonly Transform[] _hips = new Transform[2], _knees = new Transform[2], _feet = new Transform[2],
            _arms = new Transform[2], _elbows = new Transform[2], _hands = new Transform[2];
        private readonly Transform[] _smoke = new Transform[3];
        private Vector3 _base;
        private float _bend, _lift, _pitch;
        private PlayerNetState _state;
        private bool _passenger;
        private int _seat = -1;
        private Material _cloth, _pants, _shoes, _ash, _mist;
        private Mesh _mesh;
        private static readonly Color[] Colors ={ new Color(.32f,.34f,.38f),new Color(.12f,.29f,.63f),
            new Color(.72f,.13f,.08f),new Color(.17f,.42f,.2f),new Color(.86f,.52f,.1f),
            new Color(.55f,.57f,.59f),new Color(.08f,.08f,.08f) };

        private static Transform Shape(Transform parent, string name, PrimitiveType type, Vector3 scale, Material material)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = name;
            var col = go.GetComponent<Collider>();
            col.enabled = false;
            Destroy(col);
            go.transform.SetParent(parent, false);
            go.transform.localScale = scale;
            go.GetComponent<Renderer>().sharedMaterial = material;
            return go.transform;
        }

        internal void Bind(GameObject visual, byte outfit, byte tint)
        {
            _body = visual.transform;
            _base = _body.localPosition;
            var root = _body.Find("skeleton");
            if (root == null) return;
            _upper = root.Find("pelvis/spine_middle/spine_upper");
            if (_upper == null) return;
            _head = _upper.Find("HeadPivot/head");
            for (int i = 0; i < 2; ++i)
            {
                string side = i == 0 ? "left" : "right";
                _hips[i] = root.Find("thig_" + side);
                if (_hips[i] != null) _knees[i] = _hips[i].Find("knee_" + side);
                if (_knees[i] != null) _feet[i] = _knees[i].Find("ankle_" + side);
                _arms[i] = _upper.Find("collar_" + side + "/shoulder_" + side);
                if (_arms[i] != null) _elbows[i] = _arms[i].Find("arm_" + side);
                if (_elbows[i] != null) _hands[i] = _elbows[i].Find("hand_" + side);
            }
            if (outfit == 0 && tint == 0) return;
            int jeans = (outfit >> 2) & 7, shoes = (tint >> 3) & 7;
            outfit = (byte)(outfit & 3); tint = (byte)(tint & 7);
            _cloth = new Material(Shader.Find("Diffuse")) { color = Colors[tint % Colors.Length] };
            _pants = new Material(_cloth) { color = Colors[jeans % Colors.Length] };
            _shoes = new Material(_cloth) { color = Colors[shoes % Colors.Length] };
            foreach (var r in visual.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                // Preserve the original UVs and reassign triangles by dominant bone.
                if (r.name != "bodymesh" || r.sharedMesh == null || !r.sharedMesh.isReadable) continue;
                var mesh = r.sharedMesh;
                var weights = mesh.boneWeights;
                var bones = r.bones;
                if (weights.Length != mesh.vertexCount || bones.Length == 0) continue;
                var fabric = new int[bones.Length];
                for (int i = 0; i < bones.Length; i++)
                {
                    if (bones[i] == null) continue;
                    string b = bones[i].name;
                    if ((tint != 0 || outfit != 0) && (b.StartsWith("spine") || b.StartsWith("collar") ||
                        b.StartsWith("shoulder") || (outfit >= 2 && b.StartsWith("arm_")))) fabric[i] = 1;
                    if (jeans != 0 && (b.StartsWith("thig") || b.StartsWith("knee") || b == "pelvis")) fabric[i] = 2;
                    if (shoes != 0 && b.StartsWith("ankle")) fabric[i] = 3;
                }
                var groups = new[] { new System.Collections.Generic.List<int>(),new System.Collections.Generic.List<int>(),
                    new System.Collections.Generic.List<int>() };
                _mesh = (Mesh)Instantiate(mesh);
                for (int k = 0; k < mesh.subMeshCount; k++)
                {
                    int[] indices = mesh.GetTriangles(k);
                    var keep = new System.Collections.Generic.List<int>();
                    for (int i = 0; i < indices.Length; i += 3)
                    {
                        int a = fabric[weights[indices[i]].boneIndex0], b = fabric[weights[indices[i + 1]].boneIndex0];
                        int c = fabric[weights[indices[i + 2]].boneIndex0];
                        int group = a == b || a == c ? a : b == c ? b : 0;
                        var dst = group > 0 ? groups[group - 1] : keep;
                        dst.Add(indices[i]); dst.Add(indices[i + 1]); dst.Add(indices[i + 2]);
                    }
                    _mesh.SetTriangles(keep.ToArray(), k);
                }
                var mats = r.sharedMaterials;
                var palette = new[] { _cloth, _pants, _shoes };
                for (int i = 0; i < groups.Length; i++)
                {
                    if (groups[i].Count == 0) continue;
                    int slot = _mesh.subMeshCount;
                    System.Array.Resize(ref mats, slot + 1);
                    mats[slot] = palette[i];
                    _mesh.subMeshCount = slot + 1;
                    _mesh.SetTriangles(groups[i].ToArray(), slot);
                }
                r.sharedMesh = _mesh;
                r.sharedMaterials = mats;
                break;
            }
            if (_head != null && outfit == 3)
            {
                var hat = Shape(_head, "Cap", PrimitiveType.Sphere, new Vector3(.21f, .12f, .22f), _cloth);
                hat.position = _head.position + transform.up * .15f;
                var visor = Shape(_head, "Visor", PrimitiveType.Sphere, new Vector3(.18f, .018f, .14f), _cloth);
                visor.position = hat.position + transform.forward * .1f - transform.up * .03f;
            }
        }

        internal void Show(PlayerNetState state, int seat, bool passenger)
        {
            _state = state;
            _passenger = passenger;
            _seat = seat;
            Place();
        }

        private void Place()
        {
            if (_seat >= 0)
            {
                var car = VehicleRegistry.Get(_seat);
                if (car != null)
                {
                    if (_car != car.transform)
                    {
                        _car = car.transform;
                        _anchor = _car.Find("DriverHeadPivot") ?? _car.Find("LOD/DriverHeadPivot") ?? _car.Find("GFX/DriverHeadPivot");
                    }
                    Vector3 pos;
                    if (_passenger && SeatData.GetPassengerSeat(_seat, out pos)) transform.position = pos;
                    if (!_passenger && _anchor != null) transform.position = _anchor.position;
                    transform.rotation = _car.rotation;
                }
            }
        }

        private static void Point(Transform bone, Transform child, Vector3 direction, float blend)
        {
            if (bone == null || child == null || blend < .001f) return;
            var delta = Quaternion.FromToRotation(child.position - bone.position, direction);
            bone.rotation = Quaternion.Slerp(bone.rotation, delta * bone.rotation, blend);
        }

        private void LateUpdate()
        {
            if (_upper == null) return;
            bool seated = _seat >= 0 || _passenger;
            Place();
            var flags = _state.Flags;
            bool smoke = (flags & PlayerFlags.Smoking) != 0;
            int action = _state.AnimationId & 127;
            bool sip = action >= 10 && action <= 18 || action == 26;
            bool wave = action == 19 || action == 21 || action == 25;
            bool punch = action == 20 || action == 22;
            bool carry = (flags & PlayerFlags.Carrying) != 0;
            bool jump = (flags & PlayerFlags.Airborne) != 0;
            float target = seated ? 1f : (flags & PlayerFlags.Low) != 0 ? 1f : (flags & PlayerFlags.Crouch) != 0 ? .61f : jump ? .32f : 0;
            _bend = Mathf.MoveTowards(_bend, target, Time.deltaTime * 4f);
            _lift = Mathf.MoveTowards(_lift, seated || carry || smoke ? 1f : 0f, Time.deltaTime * 6f);
            _pitch = Mathf.Lerp(_pitch, _state.Look == 0 ? 0 : Mathf.Clamp((int)_state.Look - 90, -50, 50), Time.deltaTime * 10);
            var up = transform.up; var forward = transform.forward;
            _body.localPosition = _base - Vector3.up * (seated ? .61f : jump ? 0 : .51f * _bend);
            if (_head != null) _head.rotation = Quaternion.AngleAxis(_pitch, transform.right) * _head.rotation;
            for (int i = 0; i < 2; ++i)
            {
                var outward = transform.right * (i == 0 ? -1 : 1);
                float stride = !seated && _state.Speed > .15f ? .15f * Mathf.Sin(10 * Time.time + i * Mathf.PI) : 0;
                Point(_hips[i], _knees[i], forward + outward * .16f + up * (seated ? -.1f : .05f + stride), _bend);
                Point(_knees[i], _feet[i], -up + forward * (seated ? .38f : -.65f + stride), _bend);
                float arm = !seated && i == 0 && (smoke && !carry || sip || wave || action == 20) ? 0 : _lift;
                if (i == 1 && wave)
                {
                    Point(_arms[i], _elbows[i], outward + forward * .25f, arm);
                    Point(_elbows[i], _hands[i], up + outward * .45f * Mathf.Sin(10 * Time.time), arm);
                    continue;
                }
                if (punch && arm > .01f)
                {
                    Point(_arms[i], _elbows[i], forward - up * .16f, arm);
                    Point(_elbows[i], _hands[i], forward, arm);
                    continue;
                }
                Point(_arms[i], _elbows[i], forward * (seated && _passenger ? .2f : .7f) - up, arm);
                Point(_elbows[i], _hands[i], (smoke || sip) && i == 1 && !seated ? up - outward * .6f : forward + up * (_passenger ? -.35f : .44f), arm);
            }
            Smoke(smoke);
        }

        private void Smoke(bool active)
        {
            if (!active && _cigarette == null || _head == null) return;
            if (_cigarette == null)
            {
                _ash = new Material(Shader.Find("Diffuse")) { color = Color.white };
                _mist = new Material(Shader.Find("Transparent/Diffuse"));
                _mist.color = new Color(.8f, .8f, .8f, .22f);
                _cigarette = Shape(_head, "Cigarette", PrimitiveType.Cylinder, new Vector3(.012f, .048f, .012f), _ash);
                for (int i = 0; i < 3; i++) _smoke[i] = Shape(_cigarette, "Smoke", PrimitiveType.Sphere, Vector3.one, _mist);
            }
            _cigarette.gameObject.SetActive(active);
            if (!active) return;
            _cigarette.position = _head.position + transform.forward * .155f + transform.up * .025f;
            _cigarette.up = transform.forward;
            for (int i = 0; i < 3; i++)
            {
                float u = (Time.time * .7f + i / 3f) % 1f;
                _smoke[i].position = _cigarette.position + transform.forward * .05f + transform.up * u * .28f + transform.right * (.02f * Mathf.Sin(7 * u));
                _smoke[i].localScale = new Vector3(3, .38f, 3) * Mathf.Sin(u * Mathf.PI);
            }
        }

        private void OnDestroy()
        {
            if (_mesh != null) Destroy(_mesh);
            if (_ash != null) Destroy(_ash);
            if (_mist != null) Destroy(_mist);
            if (_cloth != null) Destroy(_cloth);
            if (_pants != null) Destroy(_pants);
            if (_shoes != null) Destroy(_shoes);
        }
    }
}
