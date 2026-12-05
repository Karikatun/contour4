using System.Collections.Generic;
using Contour4.NativeRaid;
using Contour4.NativeRaid.Runtime;
using HarmonyLib;
using UnityEngine;

namespace SpaceJourney;

internal sealed class PortalHeldCargo(IReadOnlyList<NativeRaidPortal> doors, PortalGrab.MappedHold hold)
{
    // Each side has its own threshold beyond the aperture. The mapped arrival stays
    // that far inside the exit, leaving a 16 cm gap before a deliberate return.
    private const float CrossingDepth = .08f;
    private static readonly AccessTools.FieldRef<PhysGrabber, int> GrabRevision =
        AccessTools.FieldRefAccess<PhysGrabber, int>("grabRevision");

    private readonly HashSet<Rigidbody> moving = new();
    private Rigidbody tracked;
    private int revision;
    private Vector3 previous;
    private NativeRaidPortal pending;
    private Vector3 pendingPoint;
    private bool eligible;

    internal void Step(RaidAssembly raid, Rigidbody player)
    {
        PhysGrabber grabber = PhysGrabber.instance;
        if (!player || !grabber || !grabber.isLocal || !PortalGrip.TryHeld(grabber, out var item))
        {
            tracked = null;
            pending = null;
            return;
        }

        Rigidbody body = item.rb;
        Vector3 center = body.worldCenterOfMass;
        int stockRevision = GrabRevision(grabber);
        if (tracked != body || revision != stockRevision)
        {
            tracked = body;
            revision = stockRevision;
            previous = raid.transform.InverseTransformPoint(center);
            pending = null;
            eligible = PortalGrab.IsHandCargo(body);
            return;
        }
        Vector3 last = previous;
        previous = raid.transform.InverseTransformPoint(center);
        if (!eligible || body.isKinematic || !body.detectCollisions ||
            !PortalCargoDoor.Continuous(raid.transform, last, center, out Vector3 start))
        {
            pending = null;
            return;
        }

        bool mapped = hold.IsHeldBy(grabber) && hold.Door?.Raid != null;
        if (mapped && hold.Expired)
        {
            pending = null;
            return;
        }
        NativeRaidPortal route = mapped ? hold.Door.Value.Raid : null;
        Vector3 pull = grabber.physGrabPointPuller.position;
        Vector3 target = PortalGrip.TargetCenter(body, PortalGrip.GripPoint(grabber, body),
            mapped ? route.MapGripPoint(pull) : pull);
        if (pending != null && !CanUse(pending, route, player.worldCenterOfMass))
            pending = null;
        if (pending == null)
        {
            pending = FindCrossing(player.worldCenterOfMass, start, center, route, out float fraction);
            if (pending == null)
                return;
            pendingPoint = pending.Entrance.InverseTransformPoint(Vector3.LerpUnclamped(start, center, fraction));
        }

        var entry = pending;
        Vector3 lane = entry.Entrance.InverseTransformPoint(center);
        var disposition = ResolvePending(lane.z,
            entry.Entrance.InverseTransformPoint(target).z);
        if (disposition == PendingDisposition.Wait)
        {
            pendingPoint = new Vector3(lane.x, lane.y, CrossingDepth);
            return;
        }
        pending = null;
        if (disposition == PendingDisposition.Retreat || FindReverse(entry) is not { } exit)
            return;

        moving.Add(body);
        var result = PortalCargoDoor.Traverse(Mouth(entry, 0f), Mouth(exit, 0f), entry.Rotation,
            body, null, moving, entry.Entrance.TransformPoint(pendingPoint), false,
            holder: player, avatar: grabber.playerAvatar ? grabber.playerAvatar.transform : null);
        moving.Clear();
        previous = raid.transform.InverseTransformPoint(body.worldCenterOfMass);
        if (result != CargoTraversalResult.Moved)
        {
            PortalGrip.RefreshCargoGrip(grabber, body, Quaternion.identity);
            if (result == CargoTraversalResult.Blocked)
            {
                // The body is still at the threshold. A shifted load or cleared
                // obstruction must be tested again without releasing the stock grip.
                pending = entry;
                pendingPoint = new Vector3(lane.x, lane.y, CrossingDepth);
            }
            return;
        }

        NativeRaidGravity.RefreshActorFromRing(raid, body, false);
        hold.CargoCrossed(grabber, item, new PortalGrab.GrabCrossing(entry));
    }

    internal enum PendingDisposition { Retreat, Wait, Traverse }

    internal static PendingDisposition ResolvePending(float bodyDepth, float targetDepth) =>
        bodyDepth < CrossingDepth ? PendingDisposition.Retreat :
        targetDepth < CrossingDepth ? PendingDisposition.Wait : PendingDisposition.Traverse;

    private NativeRaidPortal FindCrossing(Vector3 player, Vector3 start, Vector3 end, NativeRaidPortal route, out float fraction)
    {
        PortalCargoDoor.TryFirstCrossing(doors, start, end, static portal => Mouth(portal, CrossingDepth),
            out var entry, out fraction, portal => CanUse(portal, route, player));
        return entry;
    }

    private bool CanUse(NativeRaidPortal portal, NativeRaidPortal route, Vector3 player) =>
        portal.Entrance && portal.Exit && (route == null ?
            portal.Entrance.InverseTransformPoint(player).z < 0f :
            portal.Reverses(route));

    private NativeRaidPortal FindReverse(NativeRaidPortal entry)
    {
        foreach (var portal in doors)
            if (portal.Reverses(entry))
                return portal;
        return null;
    }

    private static CargoMouth Mouth(NativeRaidPortal portal, float depth) =>
        CargoMouth.ForPortal(portal, depth);
}
