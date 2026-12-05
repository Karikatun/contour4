using System;
using System.Linq;
using Contour4.NativeRaid;
using Contour4.NativeRaid.Runtime;
using UnityEngine;

namespace SpaceJourney;

internal readonly struct Crossing
{
    internal PortalEnd Entry { get; }
    internal PortalEnd Exit { get; }
    internal PortalMapping OpticalMapping => PortalMapping.Between(Entry.Center, Entry.Orientation, Exit.Center, Exit.Orientation);
    internal Quaternion Rotation => OpticalMapping.Rotation;

    internal Crossing(PortalEnd entry, PortalEnd exit)
    {
        Entry = entry;
        Exit = exit;
    }

    internal Vector3 TransformPoint(Vector3 point) => OpticalMapping.MapPoint(point);
    internal Crossing Reverse() => new(Exit, Entry);
}

internal sealed class PortalEnd
{
    private const float LandingStep = .17f;
    private const int LandingRadius = 8;
    internal const float HatchSearchDistance = LandingStep * LandingRadius;
    private static readonly int[] LandingOffsets = Enumerable.Range(-LandingRadius, LandingRadius * 2 + 1)
        .OrderBy(offset => Mathf.Abs(offset)).ToArray();
    internal Transform Room { get; }
    internal Transform Marker { get; }
    internal bool Upper { get; }
    internal float Width => (Upper ? 3.5f : 3.6f) * Marker.lossyScale.x;
    internal float Height => (Upper ? 2.75f : 3.2f) * Marker.lossyScale.y;
    internal Vector3 Normal => Upper ? Room.up : Marker.forward;
    internal Vector3 ScreenUp => Upper ? Marker.forward : Room.up;
    internal Quaternion Orientation => Quaternion.LookRotation(Normal, ScreenUp);
    internal Vector3 Center => Marker.position + (Upper ? Vector3.zero : ScreenUp * Height * .5f);

    internal PortalEnd(Transform room, string target, bool upper)
    {
        Room = room;
        Upper = upper;
        Marker = room.Find("Markers").Cast<Transform>().Single(marker =>
            marker.name.EndsWith("_" + target, StringComparison.Ordinal) &&
            marker.name.Contains("__Upper_") == upper);
    }

    internal CargoMouth CargoMouth => new(Center, Orientation, Width * .5f, Height * .5f);

    internal bool Crossed(Vector3 start, Vector3 finish) => CargoMouth.CrossingFraction(start, finish, out _);

    internal bool HasCargoSupport(Vector3 sill)
    {
        return Physics.Raycast(sill + ScreenUp * .14f, -ScreenUp, out var hit, .30f,
            LayerMask.GetMask("Default"), QueryTriggerInteraction.Ignore) &&
            (hit.collider.transform.IsChildOf(Room) || hit.collider.transform.IsChildOf(Marker)) &&
            Vector3.Dot(hit.normal, ScreenUp) >= .8f;
    }

    internal bool IsLandingSurface(Collider shape) => shape.transform.IsChildOf(Room) &&
        (shape.name == Room.name + "__Floor" || shape.name == Room.name + "__Upper_Ramp" || shape.name == "Doorway support");

    internal bool InAperture(Vector3 point) => CargoMouth.Contains(point);

    internal bool TryRay(Vector3 origin, Vector3 direction, float range, out float distance) =>
        CargoMouth.TryRay(origin, direction, range, out distance);

    internal bool Straddles(Bounds bounds)
    {
        Quaternion frame = Orientation;
        Vector3 local = Quaternion.Inverse(frame) * (bounds.center - Center);
        return Mathf.Abs(local.z) <= ExtentAlong(bounds, Normal) &&
            Mathf.Abs(local.x) <= Width * .5f + ExtentAlong(bounds, frame * Vector3.right) &&
            Mathf.Abs(local.y) <= Height * .5f + ExtentAlong(bounds, ScreenUp);
    }

    private static float ExtentAlong(Bounds bounds, Vector3 axis) => Vector3.Dot(bounds.extents,
        new Vector3(Mathf.Abs(axis.x), Mathf.Abs(axis.y), Mathf.Abs(axis.z)));

    internal float DistanceFromPlane(Vector3 point) => Vector3.Dot(point - Center, Normal);

    internal bool NearAperture(Vector3 point) => CargoMouth.NearSupport(point);

    internal bool TryFindHatchLanding(Vector3 preferred, out Vector3 feet, Predicate<Vector3> eligible = null,
        Predicate<Vector3> geometry = null)
    {
        feet = default;
        Vector3 up = Room.up;
        Vector3 floorPlane = preferred - up * Vector3.Dot(preferred - Room.position, up);
        int mask = LayerMask.GetMask("Default");
        foreach (var offset in LandingOffsets)
        {
            // Ramp geometry can require a setback, along the approach direction only.
            // Determine the lane from room geometry before testing movable obstructions.
            Vector3 sample = floorPlane + LandingStep * offset * ScreenUp;
            RaycastHit hit = Physics.RaycastAll(sample + up * 1.4f, -up, 4f, mask, QueryTriggerInteraction.Ignore)
                .Where(contact => IsLandingSurface(contact.collider))
                .OrderBy(contact => contact.distance).FirstOrDefault();
            if (!hit.collider || Vector3.Dot(hit.normal, up) < .8f) continue;
            Vector3 candidate = hit.point + up * .035f;
            if (!(geometry?.Invoke(candidate) ?? CoopPortalClearance.PlayerTravelClear(candidate, candidate, up,
                Quaternion.identity, null, null, support: IsLandingSurface, relevant: Authored))) continue;
            if (eligible != null && !eligible(candidate)) return false;
            feet = candidate;
            return true;
        }
        return false;

        bool Authored(Collider shape) => CoopPortalClearance.AuthoredHatchGeometry(shape, Room);
    }
}

internal sealed class Portal
{
    internal PortalEnd A { get; }
    internal PortalEnd B { get; }

    private Portal(PortalEnd a, PortalEnd b)
    {
        A = a;
        B = b;
    }

    internal static Portal Pair(Transform a, string aTarget, Transform b, string bTarget, bool upper) =>
        new(new PortalEnd(a, aTarget, upper), new PortalEnd(b, bTarget, upper));

    internal bool TryCross(Vector3 start, Vector3 finish, PortalEnd blockedEnd, out Crossing crossing)
    {
        if (A != blockedEnd && A.Crossed(start, finish))
        {
            crossing = new Crossing(A, B);
            return true;
        }
        if (B != blockedEnd && B.Crossed(start, finish))
        {
            crossing = new Crossing(B, A);
            return true;
        }
        crossing = default;
        return false;
    }
}
