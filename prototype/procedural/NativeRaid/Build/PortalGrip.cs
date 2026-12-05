using Contour4.NativeRaid.Runtime;
using HarmonyLib;
using UnityEngine;

namespace Contour4.NativeRaid;

internal static class PortalGrip
{
    internal const float RangeGrace = .10f;
    private static readonly AccessTools.FieldRef<PhysGrabber, PhysGrabObject> HeldObject =
        AccessTools.FieldRefAccess<PhysGrabber, PhysGrabObject>("grabbedPhysGrabObject");
    private static readonly AccessTools.FieldRef<PhysGrabCart, bool> CartPulled =
        AccessTools.FieldRefAccess<PhysGrabCart, bool>("cartBeingPulled");
    private static readonly AccessTools.FieldRef<PhysGrabber, Vector3> LocalGrabPoint =
        AccessTools.FieldRefAccess<PhysGrabber, Vector3>("localGrabPosition");
    private static readonly AccessTools.FieldRef<PhysGrabber, Vector3> GrabForce =
        AccessTools.FieldRefAccess<PhysGrabber, Vector3>("currentGrabForce");
    private static readonly AccessTools.FieldRef<PhysGrabber, Vector3> GrabTorque =
        AccessTools.FieldRefAccess<PhysGrabber, Vector3>("currentTorqueForce");

    internal static bool TryHeld(PhysGrabber hand, out PhysGrabObject item, bool requireDynamic = true)
    {
        item = hand && hand.grabbed ? HeldObject(hand) : null;
        return item && PortalCargoDoor.IsMovableActor(item, requireDynamic) &&
            hand.physGrabPoint && hand.physGrabPointPuller && hand.physGrabPointPlane;
    }

    internal static bool AreOpposite(Transform firstEntry, Transform firstExit, Transform secondEntry, Transform secondExit) =>
        firstEntry && firstExit && firstEntry == secondExit && firstExit == secondEntry;

    internal static Vector3 BodyPoint(Rigidbody body, Transform anchor, Vector3 localPoint) =>
        body.position + body.rotation * Quaternion.Inverse(body.transform.rotation) *
        (anchor.TransformPoint(localPoint) - body.transform.position);

    internal static Vector3 TargetCenter(Rigidbody body, Vector3 grip, Vector3 mappedPull) =>
        mappedPull + body.worldCenterOfMass - grip;

    internal static Vector3 GripPoint(PhysGrabber hand, Rigidbody body) => BodyPoint(body, body.transform, LocalGrabPoint(hand));

    internal static void RefreshCargoGrip(PhysGrabber hand, Rigidbody body, Quaternion turn)
    {
        if (hand.physGrabPoint)
            hand.physGrabPointPosition = hand.physGrabPoint.position = GripPoint(hand, body);
        GrabForce(hand) = turn * GrabForce(hand);
        GrabTorque(hand) = turn * GrabTorque(hand);
    }

    internal static void SteerCart(PhysGrabCart cart, Rigidbody body, PhysGrabber hand, Vector3 up,
        Vector3 mappedPull, Vector3? mappedHolder)
    {
        Vector3 anchor = BodyPoint(body, cart.cartGrabPoint, Vector3.zero);
        Vector3 correction = Vector3.ProjectOnPlane(mappedPull - anchor, up);
        Vector3 desired = Vector3.ClampMagnitude(correction * 2.4f, 4.5f);
        Vector3 planar = Vector3.ProjectOnPlane(body.linearVelocity, up);
        float step = Time.fixedDeltaTime * 8f;
        hand.OverridePhysGrabForcesDisable(RangeGrace);
        body.linearVelocity += Vector3.MoveTowards(planar, desired, step) - planar;
        if (mappedHolder is Vector3 holder)
        {
            // Stock cart steering points the nose away from the holder.
            Vector3 forward = Vector3.ProjectOnPlane(body.rotation * Vector3.forward, up);
            Vector3 away = Vector3.ProjectOnPlane(body.position - holder, up);
            if (forward.sqrMagnitude > .001f && away.sqrMagnitude > .001f)
            {
                float angle = Vector3.SignedAngle(forward, away, up);
                float yaw = Vector3.Dot(body.angularVelocity, up);
                float desiredYaw = Mathf.Clamp(angle * Mathf.Deg2Rad * 4f, -4f, 4f);
                body.angularVelocity += up * (Mathf.MoveTowards(yaw, desiredYaw, step) - yaw);
            }
        }

        CartPulled(cart) = true;
    }

    internal static bool TryRayDestination(PortalMapping map, Vector3 origin, Vector3 direction, float entryDistance,
        float range, int mask, QueryTriggerInteraction triggers, out RaycastHit hit)
    {
        hit = default;
        Vector3 exit = map.MapPoint(origin + direction * entryDistance);
        // PhysX skips a ray origin already enclosed by a convex obstruction.
        foreach (Collider collider in Physics.OverlapSphere(exit, .001f, mask, triggers))
            if (collider is BoxCollider or SphereCollider or CapsuleCollider or MeshCollider { convex: true } &&
                (collider.ClosestPoint(exit) - exit).sqrMagnitude < 1e-10f)
                return false;
        if (!Physics.Raycast(exit, map.Rotation * direction, out hit, range - entryDistance, mask, triggers))
            return false;
        hit.distance += entryDistance;
        return true;
    }

    internal static bool CanReachThrough(NativeRaidPortal portal, Vector3 origin, Vector3 contact, Collider target,
        float range, int mask)
    {
        if (!target || !portal.Entrance || !portal.Exit || !portal.Door) return false;
        var map = portal.OpticalMapping;
        Vector3 ray = map.Inverse().MapPoint(contact) - origin;
        float length = ray.magnitude;
        if (length <= .001f || length > range) return false;
        Vector3 direction = ray / length;
        var mouth = CargoMouth.ForPortal(portal, 0f);
        float reach = Mathf.Min(range, length + .06f);
        bool nearHit = Physics.Raycast(origin, direction, out var nearest, reach, mask, QueryTriggerInteraction.Ignore);
        if (CoopPortalStopContact.ExposedHit(portal, origin, direction, nearHit ? nearest.distance : reach, mask, out var exposed))
            return exposed.collider == target && (exposed.point - contact).sqrMagnitude <= .06f * .06f;
        return mouth.TryRay(origin, direction, reach, out float entryDistance) &&
            !Physics.Raycast(origin, direction, entryDistance, mask, QueryTriggerInteraction.Ignore) &&
            TryRayDestination(map, origin, direction, entryDistance, reach, mask, QueryTriggerInteraction.Ignore, out var hit) &&
            hit.collider == target && (hit.point - contact).sqrMagnitude <= .06f * .06f;
    }
}
