using UnityEngine;

namespace MscMp.Client.Game
{
    internal static class VehiclePlacement
    {
        internal static void Move(Rigidbody root, Vector3 position, Quaternion rotation)
        {
            // In this Unity build Rigidbody.position leaves the Transform behind
            // until the next physics step. The boat's PlayMaker controller then
            // reads the old coordinates and pulls the connected hull halfway back.
            // Set the hierarchy exactly once, including the driver's head pivot.
            root.transform.rotation = rotation;
            root.transform.position = position;
            Stop(root);
            foreach (var joint in root.GetComponentsInChildren<Joint>(true))
            {
                if (joint == null || joint.connectedBody == null ||
                    !joint.connectedBody.transform.IsChildOf(root.transform)) continue;
                var body = joint.GetComponent<Rigidbody>();
                if (body != null && body != root) Stop(body);
            }
        }

        private static void Stop(Rigidbody body)
        {
            if (!body.isKinematic) body.velocity = body.angularVelocity = Vector3.zero;
        }
    }
}
