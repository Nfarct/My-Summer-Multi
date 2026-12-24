using UnityEngine;
using MscMp.Shared;

namespace MscMp.Client.Game
{
    internal static class CheckpointScene
    {
        internal static void Menu()
        {
            Application.LoadLevel("MainMenu");
        }

        internal static bool RestorePlayer(PlayerNetState state)
        {
            var player = GameAccess.Player;
            if (player == null) return false;
            var p = state.Position;
            var q = state.Rotation;
            var position = new Vector3(p.X, p.Y, p.Z);
            if (state.Seat > 0)
            {
                int id = state.Seat - 1;
                var vehicle = VehicleRegistry.GetRigidbody(id);
                // Never re-enter a seat just because its former occupant rejoined.
                // A boat has a deck, while spawning in the cab of a car can launch it.
                if (vehicle != null && Vector3.Distance(vehicle.position, position) < 10f)
                {
                    if (id == (int)VehicleId.Boat)
                        position = vehicle.position + Vector3.up * 1.1f;
                    else
                    {
                        var side = vehicle.transform.right;
                        side.y = 0;
                        position = vehicle.position + side.normalized * 2.3f + Vector3.up;
                        RaycastHit ground;
                        if (Physics.Raycast(position + Vector3.up, Vector3.down, out ground, 6f))
                            position = ground.point + Vector3.up * .15f;
                    }
                }
            }
            var control = player.GetComponent<CharacterController>();
            bool enabled = control != null && control.enabled;
            if (enabled) control.enabled = false;
            try
            {
                player.transform.position = position;
                player.transform.rotation = Quaternion.Euler(0, new Quaternion(q.X,q.Y,q.Z,q.W).eulerAngles.y, 0);
            }
            finally { if (enabled) control.enabled = true; }
            return true;
        }

        // Test actual support rather than attaching every item near a dock.
        // Query only loose objects close to a vehicle, at the snapshot rate.
        internal static CargoState Locate(string key, Rigidbody item)
        {
            var pos = item.position;
            var rot = item.rotation;
            byte carrier = CargoState.World;
            for (byte i = 0; i < (byte)VehicleId.Count; i++)
            {
                var body = VehicleRegistry.GetRigidbody(i);
                if (body == null || body == item || Vector3.Distance(body.position, pos) > 10f) continue;
                bool aboard = item.transform.IsChildOf(body.transform);
                if (!aboard)
                {
                    foreach (var hit in Physics.RaycastAll(pos + Vector3.up * .12f, Vector3.down, 1.8f))
                    {
                        if (hit.collider.isTrigger || hit.rigidbody == item) continue;
                        if (hit.rigidbody == body || hit.transform.IsChildOf(body.transform))
                        {
                            aboard = true;
                            break;
                        }
                    }
                }
                if (!aboard) continue;
                carrier = i;
                var inverse = Quaternion.Inverse(body.rotation);
                pos = inverse * (pos - body.position);
                rot = inverse * rot;
                break;
            }
            return new CargoState { Key = key, Vehicle = carrier,
                Position = new NetVector3(pos.x, pos.y, pos.z),
                Rotation = new NetQuaternion(rot.x, rot.y, rot.z, rot.w) };
        }

        internal static bool Unchanged(CargoState a, CargoState b)
        {
            var p = a.Position;
            var q = b.Position;
            var r = a.Rotation;
            var s = b.Rotation;
            return a.Vehicle == b.Vehicle && Mathf.Abs(p.X-q.X) < .01f && Mathf.Abs(p.Y-q.Y) < .01f &&
                Mathf.Abs(p.Z-q.Z) < .01f && Mathf.Abs(r.X*s.X+r.Y*s.Y+r.Z*s.Z+r.W*s.W) > .9999f;
        }

        internal static bool Place(CargoState state, Rigidbody item)
        {
            var p = state.Position;
            var q = state.Rotation;
            var pos = new Vector3(p.X, p.Y, p.Z);
            var rot = new Quaternion(q.X, q.Y, q.Z, q.W);
            var vehicle = VehicleRegistry.GetRigidbody(state.Vehicle);
            if (state.Vehicle != CargoState.World)
            {
                if (vehicle == null || vehicle == item) return false;
                pos = vehicle.position + vehicle.rotation * pos;
                rot = vehicle.rotation * rot;
            }
            item.transform.position = item.position = pos;
            item.transform.rotation = item.rotation = rot;
            if (!item.isKinematic)
            {
                item.velocity = vehicle == null ? Vector3.zero : vehicle.GetPointVelocity(pos);
                item.angularVelocity = vehicle == null ? Vector3.zero : vehicle.angularVelocity;
            }
            return true;
        }
    }
}
