using UnityEngine;

namespace Contour4.NativeRaid.Runtime
{
    internal readonly struct PendingBodyLoad
    {
        private readonly Vector3 force, torque;

        internal PendingBodyLoad(Rigidbody body, Quaternion turn, float step)
        {
            force = torque = default;
            if ((turn.x == 0f && turn.y == 0f && turn.z == 0f) ||
                !body || body.isKinematic || !body.gameObject.activeInHierarchy) return;

            force = body.GetAccumulatedForce(step);
            torque = body.GetAccumulatedTorque(step);
        }

        internal void Reframe(Rigidbody body, Quaternion turn, float step)
        {
            if ((force.Equals(Vector3.zero) && torque.Equals(Vector3.zero)) ||
                !body || body.isKinematic || !body.gameObject.activeInHierarchy) return;

            // Read back after the pose change because the rotated inertia changes the equivalent torque.
            Vector3 forceCorrection = turn * force - body.GetAccumulatedForce(step);
            Vector3 torqueCorrection = turn * torque - body.GetAccumulatedTorque(step);
            if (!forceCorrection.Equals(Vector3.zero)) body.AddForce(forceCorrection, ForceMode.Force);
            if (!torqueCorrection.Equals(Vector3.zero)) body.AddTorque(torqueCorrection, ForceMode.Force);
        }
    }
}
