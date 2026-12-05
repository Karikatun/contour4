using System;
using System.Collections.Generic;
using Contour4.NativeRaid.Runtime;
using HarmonyLib;
using UnityEngine;

namespace Contour4.NativeRaid;

internal sealed class NativeRaidPortalCargo
{
    private const float JambClearance = .025f;

    private static readonly AccessTools.FieldRef<PhysGrabber, Vector3> GrabForce =
        AccessTools.FieldRefAccess<PhysGrabber, Vector3>("currentGrabForce");
    private static readonly AccessTools.FieldRef<PhysGrabber, Vector3> GrabTorque =
        AccessTools.FieldRefAccess<PhysGrabber, Vector3>("currentTorqueForce");
    private static readonly AccessTools.FieldRef<PhysGrabBeam, Vector3> SmoothPuller =
        AccessTools.FieldRefAccess<PhysGrabBeam, Vector3>("physGrabPointPullerSmoothPosition");

    private readonly PhysGrabCart cart;
    private readonly GrabPose grab;
    private readonly List<BodyPose> poses;
    private readonly Motion motion;
    private readonly float step;
    internal HashSet<Rigidbody> Bodies { get; }

    private NativeRaidPortalCargo(PhysGrabCart cart, PhysGrabber grabber, HashSet<Rigidbody> bodies, Motion motion)
    {
        this.cart = cart;
        this.motion = motion;
        step = Time.fixedDeltaTime;
        Bodies = bodies;
        poses = new List<BodyPose>(bodies.Count);
        foreach (Rigidbody body in bodies)
            poses.Add(new BodyPose(body, motion, step));
        if (grabber) grab = new GrabPose(grabber, motion);
    }

    internal static bool TryPrepareHand(RaidAssembly raid, NativeRaidPortal portal, Rigidbody player, Vector3 previousFeet,
        PhysGrabber grabber, bool rebase, out NativeRaidPortalCargo transfer, out Vector3 landing)
    {
        transfer = null;
        landing = default;
        if (!grabber || !grabber.isLocal || !PortalGrip.TryHeld(grabber, out var held)) return false;
        var avatar = grabber.playerAvatar ? grabber.playerAvatar.transform : null;
        var source = player.position;
        Motion pose = default;
        bool FitsCargo(Vector3 candidate) => TryPlanHand(portal, player, avatar, held, source, candidate, out pose);
        if (!CoopPortalClearance.TryLand(raid, portal, previousFeet, source, out landing, avatar, player,
            held.rb, acceptHatchLanding: FitsCargo) ||
            portal.Door && !FitsCargo(landing)) return false;

        var motion = rebase ? new Motion(player.position, player.position, Quaternion.identity) : pose;
        transfer = CaptureHand(grabber, held, motion);
        return true;
    }

    internal static bool TryPlanHand(NativeRaidPortal portal, Rigidbody player, Transform avatar, PhysGrabObject item,
        Vector3 sourceFeet, Vector3 landing, out Motion motion) =>
        TryPlanHand(CargoMouth.ForPortal(portal), portal.Door ? portal.Entrance.forward : portal.Entrance.up,
            portal.EntryFloor.Up, portal.TravelRotation, player, avatar, item, sourceFeet, landing, out motion,
            portal.Door ? null : CoopPortalClearance.HatchApproach(portal, sourceFeet, landing));

    internal static bool TryPlanHand(CargoMouth aperture, Vector3 forward, Vector3 up, Quaternion turn, Rigidbody player,
        Transform avatar, PhysGrabObject item, Vector3 sourceFeet, Vector3 landing, out Motion motion,
        (Vector3 Start, Vector3 Turn)? approach = null)
    {
        motion = default;
        if (!PortalCargoDoor.CanGuide(item, permitsCart: false, requireDynamic: false) ||
            PortalCargoDoor.IsBasketCargo(item.rb)) return false;
        var body = item.rb;
        var pose = new Motion(sourceFeet, landing, turn);
        var hull = new Bounds();
        var hand = new CargoMouth(sourceFeet, Quaternion.LookRotation(forward, up), 0f, 0f);
        bool first = true;
        foreach (Collider collider in body.GetComponentsInChildren<Collider>())
        {
            if (!collider.enabled || collider.isTrigger || collider.attachedRigidbody != body) continue;
            Bounds mouth = aperture.Local(collider);
            if (Mathf.Abs(mouth.center.x) + mouth.extents.x > aperture.HalfWidth - JambClearance ||
                Mathf.Abs(mouth.center.y) + mouth.extents.y > aperture.HalfHeight - JambClearance) return false;
            Bounds near = hand.Local(collider);
            if (first) { hull = near; first = false; }
            else hull.Encapsulate(near);
            if (approach is { } stage)
            {
                var bend = new Motion(sourceFeet, stage.Turn, turn);
                if (!ClearArrival(collider, bend, player, avatar, stage.Turn - stage.Start) ||
                    !ClearArrival(collider, pose, player, avatar, landing - stage.Turn)) return false;
            }
            else if (!ClearArrival(collider, pose, player, avatar)) return false;
        }
        if (first || hull.size.x > .80f || hull.size.y > 1.88f || hull.size.z > .90f) return false;
        motion = pose;
        return true;
    }

    internal static bool ClearHatchCargo(Rigidbody body, Motion motion, Vector3 travel, CargoMouth? aperture = null)
    {
        bool found = false;
        foreach (Collider collider in body.GetComponentsInChildren<Collider>())
        {
            if (!collider.enabled || collider.isTrigger || collider.attachedRigidbody != body) continue;
            found = true;
            if (aperture is CargoMouth opening)
            {
                Bounds local = opening.Local(collider);
                if (Mathf.Abs(local.center.x) + local.extents.x > opening.HalfWidth - JambClearance ||
                    Mathf.Abs(local.center.y) + local.extents.y > opening.HalfHeight - JambClearance) return false;
            }
            if (!ClearArrival(collider, motion, travel: travel)) return false;
        }
        return found;
    }

    private static bool ClearArrival(Collider collider, Motion motion, Rigidbody player = null, Transform avatar = null,
        Vector3? travel = null)
    {
        var body = collider.attachedRigidbody;
        bool Blocks(Collider hit) => !(player && hit.attachedRigidbody == player) && hit.attachedRigidbody != body &&
            !(avatar && hit.transform.IsChildOf(avatar)) && PortalColliderSweep.Collides(collider, hit);
        return PortalColliderSweep.Clear(collider, motion, travel ?? Vector3.zero, Blocks);
    }

    internal static NativeRaidPortalCargo CaptureHand(PhysGrabber grabber, PhysGrabObject item, Motion motion) =>
        new(null, grabber, new HashSet<Rigidbody> { item.rb }, motion);

    internal static void ApplyIndependent(PhysGrabCart cart, HashSet<Rigidbody> bodies, Vector3 source,
        Vector3 destination, Quaternion turn)
    {
        new NativeRaidPortalCargo(cart, null, bodies, new Motion(source, destination, turn)).Apply();
    }

    internal static void ApplyAuthoritative(PhysGrabObject[] items, PhysGrabCart cart, Motion motion)
    {
        float step = Time.fixedDeltaTime;
        var poses = new BodyPose[items.Length];
        for (int i = 0; i < items.Length; i++) poses[i] = new BodyPose(items[i].rb, motion, step);
        for (int i = 0; i < items.Length; i++) poses[i].Apply(items[i].Teleport);
        if (cart) NativeRaidGravity.TransformCartHistory(cart, motion.Map, motion.Rotation);
        Physics.SyncTransforms();
        foreach (BodyPose pose in poses) pose.ReframeLoad(step);
    }

    internal void Apply()
    {
        foreach (BodyPose pose in poses) pose.Apply();
        if (cart && (motion.Rotation != Quaternion.identity || motion.Source != motion.Destination))
            NativeRaidGravity.TransformCartHistory(cart, motion.Map, motion.Rotation);
        grab.Apply();
        Physics.SyncTransforms();
        foreach (BodyPose pose in poses) pose.ReframeLoad(step);
    }

    internal readonly struct Motion
    {
        private readonly PortalMapping mapping;
        internal Vector3 Source => mapping.Source;
        internal Vector3 Destination => mapping.Destination;
        internal Quaternion Rotation => mapping.Rotation;

        internal Motion(Vector3 source, Vector3 destination, Quaternion rotation)
        {
            mapping = new PortalMapping(source, destination, rotation);
        }

        internal Vector3 Map(Vector3 point) => mapping.MapPoint(point);
    }

    private readonly struct BodyPose
    {
        private readonly Rigidbody body;
        private readonly Vector3 position, velocity, spin;
        private readonly Quaternion rotation;
        private readonly bool asleep;
        private readonly Motion motion;
        private readonly PendingBodyLoad load;

        internal BodyPose(Rigidbody body, Motion motion, float step)
        {
            this.body = body;
            this.motion = motion;
            Quaternion turn = motion.Rotation;
            position = motion.Map(body.position);
            rotation = turn * body.rotation;
            velocity = turn * body.linearVelocity;
            spin = turn * body.angularVelocity;
            load = new PendingBodyLoad(body, turn, step);
            asleep = body.IsSleeping();
        }

        internal void Apply(Action<Vector3, Quaternion> teleport = null)
        {
            if (teleport != null) teleport(position, rotation);
            else
            {
                body.position = position;
                body.rotation = rotation;
                body.transform.SetPositionAndRotation(position, rotation);
            }
            body.linearVelocity = velocity;
            body.angularVelocity = spin;
            if (asleep) body.Sleep();
            PortalImpactMotion.Reframe(body, motion);
        }

        internal void ReframeLoad(float step) => load.Reframe(body, motion.Rotation, step);
    }

    internal readonly struct GrabPose
    {
        private readonly PhysGrabber grabber;
        private readonly TransformPose point, puller, plane;
        private readonly Vector3 pointCache, pullerCache, beamCache, force, torque;
        private readonly PhysGrabBeam beam;

        internal GrabPose(PhysGrabber grabber, Motion motion, bool keepGrip = false)
        {
            this.grabber = grabber;
            point = keepGrip ? default : new TransformPose(grabber.physGrabPoint, motion);
            puller = new TransformPose(grabber.physGrabPointPuller, motion);
            plane = new TransformPose(grabber.physGrabPointPlane, motion);
            pointCache = keepGrip ? grabber.physGrabPoint.position : motion.Map(grabber.physGrabPointPosition);
            pullerCache = motion.Map(grabber.physGrabPointPullerPosition);
            beam = grabber.physGrabBeamComponent;
            beamCache = beam ? motion.Map(SmoothPuller(beam)) : default;
            force = motion.Rotation * GrabForce(grabber);
            torque = motion.Rotation * GrabTorque(grabber);
        }

        internal void Apply()
        {
            // Stock uses a spring force with a body-local grab point and camera-relative
            // orientation, so both relative bases remain valid in the common frame.
            if (!grabber) return;
            plane.Apply();
            puller.Apply();
            point.Apply();
            grabber.physGrabPointPosition = pointCache;
            grabber.physGrabPointPullerPosition = pullerCache;
            if (beam) SmoothPuller(beam) = beamCache;
            GrabForce(grabber) = force;
            GrabTorque(grabber) = torque;
        }
    }

    private readonly struct TransformPose
    {
        private readonly Transform transform;
        private readonly Vector3 position;
        private readonly Quaternion rotation;

        internal TransformPose(Transform transform, Motion motion)
        {
            this.transform = transform;
            position = motion.Map(transform.position);
            rotation = motion.Rotation * transform.rotation;
        }

        internal void Apply()
        {
            if (transform) transform.SetPositionAndRotation(position, rotation);
        }
    }
}
