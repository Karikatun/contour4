using System;
using System.Collections.Generic;
using Contour4.Procedural.Navigation;
using UnityEngine;
using NavigationRuntime = Contour4.Procedural.Navigation.RaidNavigation;

namespace Contour4.NativeRaid.Runtime
{

    public static class RaidNavigation
    {
        public static RaidNavigationContext Current { get; private set; }

        internal static void Publish(RaidNavigationContext context)
        {
            if (Current != null && Current.Navigation && Current.Navigation.Ready)
                throw new InvalidOperationException("A native raid is already active.");
            Current = context;
        }

        internal static void Clear(RaidNavigationContext context)
        {
            if (ReferenceEquals(Current, context)) Current = null;
        }
    }

    public sealed class RaidNavigationContext
    {
        private readonly BakedRoom[] rooms;
        private readonly RaidFloor[] branchFloors;
        private readonly int solidMask;
        public int Seed { get; }
        public NavigationRuntime Navigation { get; }
        public IReadOnlyList<NativeRaidPortal> Portals { get; }

        internal RaidNavigationContext(int seed, NavigationRuntime navigation, BakedRoom[] rooms, RaidFloor[] branchFloors,
            NativeRaidPortal[] portals, int solidMask)
        {
            Seed = seed;
            Navigation = navigation;
            this.rooms = rooms;
            this.branchFloors = branchFloors;
            this.solidMask = solidMask;
            Portals = Array.AsReadOnly(portals);
        }

        public bool Contains(Vector3 position) => TryGetFloor(position, out _);

        public bool TryGetFloor(Vector3 feet, out RaidFloor floor)
        {
            float nearest = float.PositiveInfinity;
            floor = null;
            foreach (var room in rooms)
            {
                RaidFloor candidate = null;
                float distance = float.PositiveInfinity;
                bool found = room.QuotaBridge != null ? room.QuotaBridge.TryNearFloor(feet, solidMask, out candidate, out distance) :
                    room.Prepared && room.PreparedSurfaces.TryNearFloor(feet, 1.65f, solidMask, out candidate, out distance);
                if (!found && room.RotaryFloor is { } rotary && rotary.LocalBakeBounds.Contains(rotary.Local(feet)) &&
                    PreparedRaidSurfaces.Probe(feet, rotary.Up, 1.65f, solidMask, rotary.Support, out distance))
                {
                    candidate = rotary;
                    found = true;
                }
                if (!found || distance >= nearest) continue;
                floor = candidate;
                nearest = distance;
            }
            foreach (var candidate in branchFloors)
            {
                if (!candidate.LocalBakeBounds.Contains(candidate.Local(feet)) ||
                    !PreparedRaidSurfaces.Probe(feet, candidate.Up, 1.65f, solidMask, candidate.Support, out float distance) ||
                    distance >= nearest)
                    continue;
                floor = candidate;
                nearest = distance;
            }
            if (floor != null) return true;
            foreach (var room in rooms)
            {
                if (room.QuotaBridge != null) continue;
                Vector3 local = room.Root.InverseTransformPoint(feet);
                if (room.FloorBounds.Exists(bounds => bounds.Contains(local)))
                {
                    floor = room.Floor;
                    return true;
                }
            }
            floor = null;
            return false;
        }
    }

    public sealed class NativeRaidPortal
    {
        internal delegate bool HatchLandingSelector(Vector3 preferred, out Vector3 feet, Predicate<Vector3> eligible,
            Predicate<Vector3> geometry);

        public string Id { get; }
        public Transform Entrance { get; }
        public Transform Exit { get; }
        public float HalfWidth { get; }
        public float HalfHeight { get; }
        public RaidPortalKind EntryKind { get; }
        public RaidPortalKind ExitKind { get; }
        public bool Door => EntryKind == RaidPortalKind.Door && ExitKind == RaidPortalKind.Door;
        internal bool IsFloorAlignedDoor => Door && Entrance && Exit &&
            Vector3.Dot(Entrance.up, EntryFloor.Up) > .999f &&
            Vector3.Dot(Exit.up, ExitFloor.Up) > .999f &&
            Vector3.Dot(TravelRotation * EntryFloor.Up, ExitFloor.Up) > .999f;
        internal float DoorInset { get; }
        internal float DoorCrossingDepth => -DoorInset;
        public RaidFloor EntryFloor { get; }
        public RaidFloor ExitFloor { get; }
        private readonly Transform entryPad, exitPad;
        private readonly HatchLandingSelector hatchLanding;
        private readonly float hatchSearchDistance;
        internal bool HasAuthoredHatchLanding => hatchLanding != null;
        internal PortalMapping OpticalMapping => PortalMapping.Between(Entrance.position, Entrance.rotation, Exit.position, Exit.rotation);
        public Quaternion Rotation => OpticalMapping.Rotation;
        public Quaternion TravelRotation
        {
            get
            {
                if (Door) return Rotation;

                // Opposed floor hatches land on the approach side of the opening.
                // Reverse the forward axis so continued movement carries the player away.
                Quaternion arrival = exitPad.rotation;
                if (EntryKind == RaidPortalKind.Lower && ExitKind == RaidPortalKind.Lower &&
                    Vector3.Dot(EntryFloor.Up, ExitFloor.Up) < -.999f)
                    arrival *= Quaternion.AngleAxis(180f, Vector3.up);
                return arrival * Quaternion.Inverse(entryPad.rotation);
            }
        }
        public Vector3 EntryPad => entryPad.position;
        public Vector3 ExitPad => exitPad.position;

        internal NativeRaidPortal(string id, Transform entrance, Transform exit, Vector2 size, RaidFloor entryFloor,
            RaidFloor exitFloor, RaidPortalKind entryKind, RaidPortalKind exitKind,
            Transform entryPad, Transform exitPad, float doorInset, HatchLandingSelector hatchLanding = null,
            float hatchSearchDistance = 0f)
        {
            Id = id;
            Entrance = entrance;
            Exit = exit;
            HalfWidth = size.x / 2;
            HalfHeight = size.y / 2;
            EntryFloor = entryFloor;
            ExitFloor = exitFloor;
            EntryKind = entryKind;
            ExitKind = exitKind;
            this.entryPad = entryPad;
            this.exitPad = exitPad;
            DoorInset = doorInset;
            this.hatchLanding = hatchLanding;
            this.hatchSearchDistance = hatchSearchDistance;
        }

        public Vector3 MapPoint(Vector3 point) => OpticalMapping.MapPoint(point);

        internal Vector3 MapGripPoint(Vector3 point) => MapPoint(point) + Exit.forward * (2f * DoorCrossingDepth);

        internal bool Reverses(NativeRaidPortal other) =>
            other != null && Entrance == other.Exit && Exit == other.Entrance;

        internal bool TryHatchLanding(Vector3 desiredExit, out Vector3 feet, Predicate<Vector3> eligible = null,
            Predicate<Vector3> geometry = null)
        {
            if (hatchLanding != null) return hatchLanding(desiredExit, out feet, eligible, geometry);
            Vector3 side = HatchSide;
            feet = ExitPad + side * Vector3.Dot(desiredExit - Exit.position, side);
            Vector3 up = ExitFloor.Up;
            RaycastHit nearest = default;
            foreach (Collider support in ExitFloor.Support)
            {
                if (support.Raycast(new Ray(feet + up * .14f, -up), out var hit, .30f) &&
                    Vector3.Dot(hit.normal, up) >= .8f && (!nearest.collider || hit.distance < nearest.distance))
                    nearest = hit;
            }
            if (!nearest.collider || (eligible != null && !eligible(nearest.point))) return false;
            feet = nearest.point;
            return true;
        }

        private Vector3 HatchSide
        {
            get
            {
                Vector3 up = ExitFloor.Up;
                Vector3 approach = Vector3.ProjectOnPlane(ExitPad - Exit.position, up);
                if (approach.sqrMagnitude < .01f) approach = exitPad.forward;
                return Vector3.Cross(up, approach).normalized;
            }
        }

        internal bool IsHatchArrival(Vector3 feet, Predicate<Vector3> geometry = null)
        {
            if (hatchLanding == null)
            {
                Vector3 side = HatchSide;
                float offset = Vector3.Dot(feet - ExitPad, side);
                return Mathf.Abs(offset) <= new Vector2(HalfWidth, HalfHeight).magnitude &&
                    TryHatchLanding(Exit.position + side * offset, out _, landing => (landing - feet).sqrMagnitude < .0025f);
            }
            float reach = new Vector2(HalfWidth, HalfHeight).magnitude + hatchSearchDistance + .05f;
            return Vector3.ProjectOnPlane(feet - Exit.position, ExitFloor.Up).sqrMagnitude <= reach * reach &&
                TryHatchLanding(feet, out _, landing => (landing - feet).sqrMagnitude < .0025f, geometry);
        }

        internal bool Crossed(Vector3 lastFeet, Vector3 feet, float radius, float height) =>
            CrossedPlayer(lastFeet, feet, radius, height, centerOnly: false);

        internal bool CrossedPlayer(Vector3 lastFeet, Vector3 feet, float radius, float height, bool centerOnly)
        {
            if (EntryKind != RaidPortalKind.Door)
            {
                // The upper hatch accepts a rising head at the mouth. At a lower hatch the
                // feet enter first. Cutting the sensor inward gives PhysX a small skin margin.
                Vector3 lead = EntryKind == RaidPortalKind.Upper ?
                    EntryFloor.Up * (height - .10f) : Vector3.zero;
                float plane = EntryKind == RaidPortalKind.Upper ? -.14f : -.025f;
                Vector3 before = Entrance.InverseTransformPoint(lastFeet + lead);
                Vector3 after = Entrance.InverseTransformPoint(feet + lead);
                if (!PortalMapping.TryCrossing(before, after, plane, out float t)) return false;
                Vector3 center = Vector3.Lerp(before, after, t);
                float edge = centerOnly ? 0f : radius;
                return Mathf.Abs(center.x) + edge < HalfWidth && Mathf.Abs(center.y) + edge < HalfHeight;
            }
            Vector3 last = Entrance.InverseTransformPoint(lastFeet);
            Vector3 current = Entrance.InverseTransformPoint(feet);
            float crossingDepth = DoorCrossingDepth;
            if (!PortalMapping.TryCrossing(last, current, crossingDepth, out float fraction)) return false;
            Vector3 atDoor = Vector3.Lerp(last, current, fraction);
            if (centerOnly) return Mathf.Abs(atDoor.x) < HalfWidth && atDoor.y >= -HalfHeight - .12f && atDoor.y < HalfHeight;
            return Mathf.Abs(atDoor.x) + radius < HalfWidth && atDoor.y >= -HalfHeight - .12f &&
                atDoor.y + height < HalfHeight;
        }
    }
}
