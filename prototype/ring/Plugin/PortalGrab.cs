using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using Contour4.NativeRaid;
using Contour4.NativeRaid.Runtime;
using HarmonyLib;
using UnityEngine;
using GrabContext = SpaceJourney.ProceduralPortalPresentation.GrabContext;

namespace SpaceJourney;

internal static class PortalGrab
{
    // This state belongs to the synchronous local RayCheck call, including its native grab start.
    private static PhysGrabber rayOwner;
    private static GrabCrossing? rayCrossing;
    private static Rigidbody rayBody;
    private static Vector3 rayOrigin;
    private static RaycastHit rayHit;
    private static GrabContext rayRaid;
    private static readonly AccessTools.FieldRef<PhysGrabber, Vector3> CameraForward =
        AccessTools.FieldRefAccess<PhysGrabber, Vector3>("cameraRelativeGrabbedForward");
    private static readonly AccessTools.FieldRef<PhysGrabber, Vector3> CameraUp =
        AccessTools.FieldRefAccess<PhysGrabber, Vector3>("cameraRelativeGrabbedUp");
    private static readonly AccessTools.FieldRef<PhysGrabber, Vector3> CameraRight =
        AccessTools.FieldRefAccess<PhysGrabber, Vector3>("cameraRelativeGrabbedRight");
    private static readonly AccessTools.FieldRef<PhysGrabber, Quaternion> PhysicsRotation =
        AccessTools.FieldRefAccess<PhysGrabber, Quaternion>("physRotation");
    private static readonly Func<PhysGrabber, Quaternion> GamepadRotation =
        AccessTools.MethodDelegate<Func<PhysGrabber, Quaternion>>(
            AccessTools.Method(typeof(PhysGrabber), "GamepadMeleeRotationGet"));

    [HarmonyPatch(typeof(PhysGrabber), "RayCheck")]
    private static class NativeRay
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var ray = AccessTools.Method(typeof(Physics), nameof(Physics.Raycast), new[]
            {
                typeof(Vector3), typeof(Vector3), typeof(RaycastHit).MakeByRefType(), typeof(float), typeof(int),
                typeof(QueryTriggerInteraction)
            });
            bool replaced = false;
            foreach (var instruction in instructions)
            {
                // The first ray selects a PhysGrabObject. The later ray implements climbing.
                if (!replaced && instruction.Calls(ray))
                {
                    var owner = new CodeInstruction(OpCodes.Ldarg_0);
                    instruction.MoveLabelsTo(owner);
                    yield return owner;
                    instruction.operand = AccessTools.Method(typeof(PortalGrab), nameof(Cast));
                    replaced = true;
                }
                yield return instruction;
            }
            if (!replaced)
                throw new InvalidOperationException("Contour-4 could not locate the native physics grab ray.");
        }

        private static void Finalizer()
        {
            rayOwner = null;
            rayCrossing = null;
            rayBody = null;
            rayHit = default;
            rayRaid = null;
        }
    }

    [HarmonyPatch(typeof(PhysGrabber), "StartGrabbingPhysObject")]
    private static class NativeGrabStart
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var distance = AccessTools.Method(typeof(Vector3), nameof(Vector3.Distance), new[] { typeof(Vector3), typeof(Vector3) });
            bool replaced = false;
            foreach (var instruction in instructions)
            {
                if (instruction.Calls(distance))
                {
                    instruction.operand = AccessTools.Method(typeof(PortalGrab), nameof(PullDistance));
                    replaced = true;
                }
                yield return instruction;
            }
            if (!replaced)
                throw new InvalidOperationException("Contour-4 could not locate the native initial pull distance.");
        }

        private static void Postfix(PhysGrabber __instance, PhysGrabObject ___grabbedPhysGrabObject)
        {
            if (rayOwner != __instance || rayCrossing is not GrabCrossing crossing || !__instance.grabbed ||
                !___grabbedPhysGrabObject || ___grabbedPhysGrabObject.rb != rayBody)
                return;

            if (crossing.Raid != null && rayRaid != null && rayRaid == ProceduralPortalPresentation.Grab && IsCurrentRaid(rayRaid))
            {
                if (rayRaid.Coop)
                {
                    if (CoopPortalCargo.BeginFarHold(__instance, ___grabbedPhysGrabObject, crossing.Raid, rayHit))
                        PreserveFarSideOrientation(__instance, ___grabbedPhysGrabObject, crossing.Rotation);
                    return;
                }
                PreserveFarSideOrientation(__instance, ___grabbedPhysGrabObject, crossing.Rotation);
                rayRaid.Hold.Begin(__instance, ___grabbedPhysGrabObject, crossing);
                rayRaid.Hold.Remap(__instance, retainExpiredRoute: true);
            }
            else if (crossing.Ring is Crossing ringCrossing && RingRuntime.Active)
                RingRuntime.Active.BeginMappedHold(__instance, ___grabbedPhysGrabObject, ringCrossing);
        }
    }

    internal static void PreserveFarSideOrientation(PhysGrabber grabber, PhysGrabObject item, Quaternion rotation)
    {
        Transform camera = grabber.playerAvatar && grabber.playerAvatar.localCamera ?
            grabber.playerAvatar.localCamera.GetOverrideTransform() : null;
        if (!camera)
            return;
        Quaternion relative = Quaternion.Inverse(rotation * camera.rotation *
            GamepadRotation(grabber) * PhysicsRotation(grabber)) * item.rb.rotation;
        CameraForward(grabber) = relative * Vector3.forward;
        CameraUp(grabber) = relative * Vector3.up;
        CameraRight(grabber) = relative * Vector3.right;
    }

    [HarmonyPatch(typeof(PhysGrabObject), "PhysicsGrabbingManipulation")]
    private static class MappedHandForce
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var direction = AccessTools.Method(typeof(Transform), nameof(Transform.TransformDirection), new[] { typeof(Vector3) });
            var up = AccessTools.PropertyGetter(typeof(Transform), nameof(Transform.up));
            var right = AccessTools.PropertyGetter(typeof(Transform), nameof(Transform.right));
            var mapStock = AccessTools.Method(typeof(MappedHandForce), nameof(MapCameraDirectionFromItem));
            var mapHand = AccessTools.Method(typeof(MappedHandForce), nameof(MapCameraDirection));
            bool coop = NativeRaidFeature.SupportsCoopGame;
            var pull = AccessTools.Field(typeof(PhysGrabber), nameof(PhysGrabber.physGrabPointPullerPosition));
            var mapPull = AccessTools.Method(typeof(CoopPortalCargo), nameof(CoopPortalCargo.MapPull));
            int replaced = 0;
            int pullers = 0;
            CodeInstruction previous = null, holderLoad = null;
            foreach (var instruction in instructions)
            {
                if (coop && instruction.LoadsField(pull))
                {
                    if (previous?.operand is not LocalBuilder holder || holder.LocalType != typeof(PhysGrabber) ||
                        previous.opcode != OpCodes.Ldloc && previous.opcode != OpCodes.Ldloc_S)
                        throw new InvalidOperationException("Contour-4 could not identify the native grip owner.");
                    holderLoad = previous;
                    var duplicate = new CodeInstruction(OpCodes.Dup);
                    instruction.MoveLabelsTo(duplicate);
                    yield return duplicate;
                    yield return instruction;
                    yield return new CodeInstruction(OpCodes.Call, mapPull);
                    pullers++;
                    previous = instruction;
                    continue;
                }
                yield return instruction;
                previous = instruction;
                if (!instruction.Calls(direction) && !instruction.Calls(up) && !instruction.Calls(right))
                    continue;
                // These are the stock spring's two camera offsets and its target orientation.
                if (coop && holderLoad == null)
                    throw new InvalidOperationException("Contour-4 found a grip direction before its owner.");
                yield return coop ? new CodeInstruction(holderLoad.opcode, holderLoad.operand) : new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Call, coop ? mapHand : mapStock);
                replaced++;
            }
            if (replaced != 4 || coop && pullers != 1)
                throw new InvalidOperationException("Contour-4 could not locate the native grab target and directions.");
        }

        private static Vector3 MapCameraDirectionFromItem(Vector3 direction, PhysGrabObject item)
        {
            var hand = PhysGrabber.instance;
            return LocalHold(hand) is { } hold && hold.Held == item &&
                hold.Door is GrabCrossing crossing && crossing.Entry && crossing.Exit ? crossing.Rotation * direction : direction;
        }

        private static Vector3 MapCameraDirection(Vector3 direction, PhysGrabber hand)
        {
            Quaternion rotation = CoopPortalCargo.HoldRotation(hand);
            if (rotation != Quaternion.identity) return rotation * direction;
            return LocalHold(hand)?.Door is GrabCrossing crossing && crossing.Entry && crossing.Exit
                ? crossing.Rotation * direction : direction;
        }
    }

    private static bool Cast(Vector3 origin, Vector3 direction, out RaycastHit hit, float range, int mask,
        QueryTriggerInteraction triggers, PhysGrabber grabber)
    {
        if (!grabber.isLocal)
            return Physics.Raycast(origin, direction, out hit, range, mask, triggers);

        var ring = RingRuntime.Active;
        var raid = CurrentRaid();
        if (!ring && (raid == null || raid.Doors.Count == 0))
            return Physics.Raycast(origin, direction, out hit, range, mask, triggers);

        if (!Trace(origin, direction, out hit, range, mask, triggers, ring, raid, out var crossing, out var pullOrigin))
            return false;

        if (crossing?.Raid is { } mapped &&
            (!hit.rigidbody || !hit.rigidbody.TryGetComponent<PhysGrabObject>(out var item) ||
                !(raid.Coop ? CoopPortalCargo.FarHoldAllowed(item, mapped) : PortalCargoDoor.CanGuide(item, mapped.IsFloorAlignedDoor))))
        {
            hit = default;
            return false;
        }

        if (crossing.HasValue && hit.rigidbody)
        {
            rayOwner = grabber;
            rayCrossing = crossing;
            rayBody = hit.rigidbody;
            rayOrigin = pullOrigin;
            rayHit = hit;
            rayRaid = raid;
        }
        return true;
    }

    internal static bool IsHandCargo(Rigidbody body) => PortalCargoDoor.IsHandCargo(body);

    private static GrabContext CurrentRaid()
    {
        var raid = ProceduralPortalPresentation.Grab;
        return IsCurrentRaid(raid) ? raid : null;
    }

    private static bool IsCurrentRaid(GrabContext raid)
    {
        if (raid == null || !raid.Module || !raid.Module.isActiveAndEnabled)
            return false;
        var generator = LevelGenerator.Instance;
        return generator && generator.Level && NativeRaidFeature.IsActiveRaidLevel(generator.Level) && generator.LevelParent &&
            raid.Module.transform.IsChildOf(generator.LevelParent.transform);
    }

    internal static bool RemapRaidPull(PhysGrabber grabber)
    {
        var raid = ProceduralPortalPresentation.Grab;
        if (raid == null || !raid.Hold.Door.HasValue)
            return false;
        if (IsCurrentRaid(raid))
        {
            raid.Hold.Remap(grabber, retainExpiredRoute: true);
            return raid.Hold.IsHeldBy(grabber);
        }

        raid.Hold.Clear();
        return false;
    }

    private static float PullDistance(Vector3 camera, Vector3 target) =>
        Vector3.Distance(rayCrossing is GrabCrossing crossing ? crossing.MapPoint(rayOrigin) : camera, target);

    private static bool Trace(Vector3 origin, Vector3 direction, out RaycastHit hit, float range, int mask,
        QueryTriggerInteraction triggers, RingRuntime ring, GrabContext raid, out GrabCrossing? mapped,
        out Vector3 pullOrigin)
    {
        GrabCrossing? eyeDoor = null;
        if (GameDirector.instance && SemiFunc.MainCamera() is Camera camera && camera)
        {
            // VisionTransform can lag behind the rendered eye at a jamb.
            float nearCorner = RingRuntime.NearCorner(camera);
            Vector3 rendered = ring ? ring.UnshiftedGrabEye(camera) : raid.Views.UnshiftedEye(camera);
            eyeDoor = CameraSide(ring, raid, rendered, nearCorner);
            if (eyeDoor?.Entry != CameraSide(ring, raid, origin, nearCorner)?.Entry)
                origin = rendered;
        }

        pullOrigin = origin;
        if (eyeDoor is GrabCrossing eye)
        {
            origin = eye.MapPoint(origin);
            direction = eye.Rotation * direction;
        }
        mapped = eyeDoor;

        GrabCrossing? nearest = null;
        float reach = range;
        void Consider(GrabCrossing door)
        {
            if (door.TryRay(origin, direction, reach, out float distance))
            {
                nearest = door;
                reach = distance;
            }
        }
        if (ring)
            for (int index = 0; index < ring.GrabDoors.Count; index++)
                Consider(new GrabCrossing(ring.GrabDoors[index]));
        if (raid != null)
            for (int index = 0; index < raid.Doors.Count; index++)
                Consider(new GrabCrossing(raid.Doors[index]));

        bool local = Physics.Raycast(origin, direction, out hit, reach, mask, triggers);
        if (raid?.Coop == true)
        {
            NativeRaidPortal exposedDoor = null;
            float free = local ? hit.distance : reach;
            foreach (var door in raid.Doors)
                if ((eyeDoor == null || eyeDoor.Value.Exit == door.Entrance) &&
                    CoopPortalStopContact.ExposedHit(door, origin, direction, free, mask, out var candidate))
                {
                    hit = candidate;
                    free = hit.distance;
                    exposedDoor = door;
                }
            if (exposedDoor != null)
            {
                mapped = ResolveGrabSide(eyeDoor, new GrabCrossing(exposedDoor));
                return true;
            }
        }
        if (ring && eyeDoor?.Raid == null && ring.TryHitExposedForGrab(origin, direction, local ? hit.distance : reach, mask, triggers,
            out var exposed, out var exposedCrossing))
        {
            hit = exposed;
            mapped = ResolveGrabSide(eyeDoor, new GrabCrossing(exposedCrossing));
            return true;
        }
        if (local || nearest is not GrabCrossing crossing)
            return local;

        // A near-plane handoff already used one link. Only its reverse can cancel that mapping.
        if (eyeDoor is GrabCrossing previous && previous.Exit != crossing.Entry &&
            (previous.Raid != null || crossing.Raid != null))
            return false;

        if (!PortalGrip.TryRayDestination(crossing.OpticalMapping, origin, direction, reach, range, mask, triggers, out hit))
            return false;

        mapped = ResolveGrabSide(eyeDoor, crossing);
        return true;
    }

    private static GrabCrossing? CameraSide(RingRuntime ring, GrabContext raid, Vector3 eye, float nearCorner)
    {
        if (ring && ring.CameraSide(eye, nearCorner) is Crossing ringDoor)
            return new GrabCrossing(ringDoor);
        if (raid?.Module.CameraSide(eye, nearCorner) is NativeRaidPortal raidDoor && raid.Doors.Contains(raidDoor))
            return new GrabCrossing(raidDoor);
        return null;
    }

    private static GrabCrossing? ResolveGrabSide(GrabCrossing? eyeDoor, GrabCrossing hitDoor) =>
        eyeDoor is GrabCrossing eye && eye.Reverses(hitDoor) ? null : hitDoor;

    private static MappedHold LocalHold(PhysGrabber hand)
    {
        var raid = CurrentRaid()?.Hold;
        if (raid != null && !raid.Expired && raid.IsHeldBy(hand)) return raid;
        var ring = RingRuntime.Active;
        return ring && ring.MappedGrab.IsHeldBy(hand) ? ring.MappedGrab : null;
    }

    [HarmonyPatch(typeof(PhysGrabber), "PhysGrabLogic")]
    private static class MappedGrabRange
    {
        private static void Prefix(PhysGrabber __instance)
        {
            if (!__instance.isLocal || LocalHold(__instance) is not { } hold ||
                hold.Door?.Ring is Crossing crossing && crossing.Exit.Upper ||
                !hold.Remap(__instance, retainExpiredRoute: hold.Door?.Raid != null)) return;

            // Stock spends this frame's delta before checking the unmapped distance.
            __instance.OverrideAlwaysGrabbable(Time.deltaTime + PortalGrip.RangeGrace);
        }
    }

    [HarmonyPatch(typeof(PhysGrabCart), "CartSteer")]
    private static class ProceduralCartSteering
    {
        private static bool Prefix(PhysGrabCart __instance)
        {
            var hand = PhysGrabber.instance;
            var hold = CurrentRaid()?.Hold;
            if (hold?.Door?.Raid is not { IsFloorAlignedDoor: true } route || hold.Expired ||
                !hold.IsHeldBy(hand) || !__instance.cartGrabPoint || !hand.physGrabPointPuller ||
                PortalCargoDoor.CartFor(hold.Held) != __instance) return true;

            Vector3? holder = hand.playerAvatar ? route.MapGripPoint(hand.playerAvatar.transform.position) : null;
            PortalGrip.SteerCart(__instance, hold.Held.rb, hand, route.ExitFloor.Up,
                route.MapGripPoint(hand.physGrabPointPuller.position), holder);
            return false;
        }
    }

    internal readonly struct GrabCrossing
    {
        internal Crossing? Ring { get; }
        internal NativeRaidPortal Raid { get; }
        internal Transform Entry => Ring is Crossing ring ? ring.Entry.Marker : Raid.Entrance;
        internal Transform Exit => Ring is Crossing ring ? ring.Exit.Marker : Raid.Exit;
        internal PortalMapping OpticalMapping => Ring is Crossing ring ? ring.OpticalMapping : Raid.OpticalMapping;
        internal Vector3 Center => OpticalMapping.Source;
        internal Quaternion Rotation => OpticalMapping.Rotation;

        internal GrabCrossing(Crossing ring) { Ring = ring; Raid = null; }
        internal GrabCrossing(NativeRaidPortal raid) { Ring = null; Raid = raid; }

        internal Vector3 MapPoint(Vector3 point) => OpticalMapping.MapPoint(point);
        internal Vector3 MapGripPoint(Vector3 point) => Raid != null ? Raid.MapGripPoint(point) : MapPoint(point);
        internal bool Reverses(GrabCrossing other) => PortalGrip.AreOpposite(Entry, Exit, other.Entry, other.Exit);

        internal bool TryRay(Vector3 origin, Vector3 direction, float range, out float distance)
        {
            if (Ring is Crossing ring)
                return ring.Entry.TryRay(origin, direction, range, out distance);

            return CargoMouth.ForPortal(Raid, 0f).TryRay(origin, direction, range, out distance);
        }
    }

    internal sealed class MappedHold
    {
        private static readonly AccessTools.FieldRef<PhysGrabber, int> GrabRevision =
            AccessTools.FieldRefAccess<PhysGrabber, int>("grabRevision");

        private PhysGrabber owner;
        private bool mapped;
        private int revision;
        internal PhysGrabObject Held { get; private set; }
        internal GrabCrossing? Door { get; private set; }
        internal bool Expired { get; private set; }

        internal void Begin(PhysGrabber grabber, PhysGrabObject held, GrabCrossing crossing)
        {
            if (owner != grabber || Held != held || revision != GrabRevision(grabber))
                Clear();
            owner = grabber;
            Held = held;
            revision = GrabRevision(grabber);
            Door = crossing;
            mapped = false;
            Expired = false;
            grabber.OverrideAlwaysGrabbable(PortalGrip.RangeGrace);
        }

        internal bool IsHeldBy(PhysGrabber grabber) =>
            owner && owner == grabber && GrabRevision(owner) == revision && PortalGrip.TryHeld(owner, out var held) && held == Held;

        internal void CargoCrossed(PhysGrabber grabber, PhysGrabObject item, GrabCrossing crossing)
        {
            PortalGrip.RefreshCargoGrip(grabber, item.rb, crossing.Rotation);
            if (IsHeldBy(grabber) && Door is GrabCrossing previous && previous.Reverses(crossing))
                Clear();
            else
            {
                Begin(grabber, item, crossing);
                Remap(grabber, retainExpiredRoute: crossing.Raid != null);
            }
        }

        internal bool Remap(PhysGrabber grabber, bool retainExpiredRoute = false)
        {
            if (Door is not GrabCrossing crossing)
                return false;

            var player = PlayerController.instance;
            if (!IsHeldBy(grabber) || !player || !player.rb || !grabber.physGrabPointPuller ||
                !crossing.Entry || !crossing.Exit)
            {
                Clear();
                return false;
            }

            if (Expired)
                return false;

            Vector3 playerCenter = player.rb.worldCenterOfMass;
            Vector3 virtualPlayer = crossing.MapGripPoint(playerCenter);
            if (Vector3.Distance(playerCenter, crossing.Center) > grabber.grabReleaseDistance ||
                Vector3.Distance(Held.rb.worldCenterOfMass, virtualPlayer) > grabber.grabReleaseDistance)
            {
                if (retainExpiredRoute)
                {
                    // Stock may take another Update to release. Until then this is still far-side cargo.
                    RestoreNativePull();
                    Expired = true;
                }
                else
                    Clear();
                return false;
            }

            // Keep the native transform in the controller frame.
            grabber.physGrabPointPullerPosition = crossing.MapGripPoint(grabber.physGrabPointPuller.position);
            grabber.OverrideAlwaysGrabbable(PortalGrip.RangeGrace);
            mapped = true;
            return true;
        }

        internal void Clear(bool preservePullPoint = false)
        {
            if (!preservePullPoint)
                RestoreNativePull();
            owner = null;
            Held = null;
            Door = null;
            mapped = false;
            Expired = false;
        }

        private void RestoreNativePull()
        {
            if (mapped && owner && owner.physGrabPointPuller)
                owner.physGrabPointPullerPosition = owner.physGrabPointPuller.position;
            mapped = false;
        }
    }
}
