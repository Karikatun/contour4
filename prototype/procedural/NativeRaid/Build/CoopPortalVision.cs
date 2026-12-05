using Contour4.NativeRaid.Runtime;
using Contour4.Procedural.Navigation;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Contour4.NativeRaid.Enemies;

internal static class CoopPortalVision
{
    private const float PlaneMargin = .005f;
    private const float PointRadius = .002f;
    private static readonly int RaidObstructions =
        LayerMask.GetMask("Default", "PhysGrabObject", "PhysGrabObjectCart", "PhysGrabObjectHinge");
    private static readonly RaycastHit[] Hits = new RaycastHit[32];
    private static readonly Collider[] Overlaps = new Collider[16];

    internal static bool TryDirection(RaidNavigationContext raid, Transform observer, Transform eye,
        PlayerAvatar player, int mask, float range, out Vector3 direction, out NativeRaidPortal visiblePortal)
    {
        direction = default;
        visiblePortal = null;
        var physics = raid.Navigation.gameObject.scene.GetPhysicsScene();
        Vector3 origin = observer.position;
        Vector3 target = eye.position;
        if (!physics.IsValid() || !RaidGeometry.Finite(origin) || !RaidGeometry.Finite(target) || range <= 0f)
            return false;
        // Keep blockers from both the native vision layers and the assembled rooms.
        mask |= RaidObstructions;
        float bestDistance = range * range;
        foreach (var portal in raid.Portals)
        {
            if (!CoopMotion.AllowsPortal(portal))
                continue;

            var entry = portal.Entrance;
            var exit = portal.Exit;
            float depth = Vector3.Dot(origin - entry.position, entry.forward);
            if (depth >= -PlaneMargin || depth < -range ||
                Vector3.Dot(target - exit.position, exit.forward) >= -PlaneMargin)
                continue;

            Vector3 apparent = entry.position + Quaternion.Inverse(portal.Rotation) * (target - exit.position);
            Vector3 delta = apparent - origin;
            float distance = delta.sqrMagnitude;
            float towardPlane = Vector3.Dot(delta, entry.forward);
            if (distance > bestDistance || towardPlane <= -depth)
                continue;

            Vector3 first = origin - delta * (depth / towardPlane);
            Vector3 second = portal.MapPoint(first);
            if (!Contains(portal, first) || !ExitContains(raid, portal, second) ||
                !Clear(physics, origin, first, mask, player, false) ||
                !Clear(physics, second, target, mask, player, true))
                continue;

            direction = delta;
            bestDistance = distance;
            visiblePortal = portal;
        }
        return visiblePortal != null;
    }

    private static bool ExitContains(RaidNavigationContext raid, NativeRaidPortal portal, Vector3 point)
    {
        foreach (var reverse in raid.Portals)
            if (reverse.Entrance == portal.Exit && reverse.Exit == portal.Entrance)
                return Contains(reverse, point);
        return false;
    }

    private static bool Contains(NativeRaidPortal portal, Vector3 point)
    {
        Vector3 local = portal.Entrance.InverseTransformPoint(point);
        return Mathf.Abs(local.x) < portal.HalfWidth && Mathf.Abs(local.y) < portal.HalfHeight;
    }

    private static bool Clear(PhysicsScene physics, Vector3 start, Vector3 end, int mask,
        PlayerAvatar player, bool endsAtPlayer)
    {
        if (Obstructed(physics, start, mask, player, false) || Obstructed(physics, end, mask, player, endsAtPlayer))
            return false;
        Vector3 leg = end - start;
        int count = physics.Raycast(start, leg.normalized, Hits, leg.magnitude, mask, QueryTriggerInteraction.UseGlobal);
        if (count == Hits.Length)
            return false;
        for (int i = 0; i < count; i++)
            if (Blocks(Hits[i].collider, player, endsAtPlayer))
                return false;
        return true;
    }

    private static bool Obstructed(PhysicsScene physics, Vector3 point, int mask, PlayerAvatar player,
        bool endsAtPlayer)
    {
        int count = physics.OverlapSphere(point, PointRadius, Overlaps, mask, QueryTriggerInteraction.UseGlobal);
        if (count == Overlaps.Length)
            return true;
        for (int i = 0; i < count; i++)
            if (Blocks(Overlaps[i], player, endsAtPlayer))
                return true;
        return false;
    }

    private static bool Blocks(Collider collider, PlayerAvatar player, bool endsAtPlayer)
    {
        if (!collider)
            return true;
        var transform = collider.attachedRigidbody ? collider.attachedRigidbody.transform : collider.transform;
        if (transform.CompareTag("Enemy") || transform.GetComponentInParent<EnemyRigidbody>())
            return false;
        if (!endsAtPlayer)
            return true;
        if (transform == player.transform || transform.IsChildOf(player.transform))
            return false;
        var controller = PlayerController.instance;
        return !controller || controller.playerAvatarScript != player ||
            transform != controller.transform && !transform.IsChildOf(controller.transform) &&
            (!controller.rb || collider.attachedRigidbody != controller.rb);
    }
}
