using System;
using System.Collections.Generic;
using Contour4.NativeRaid.Runtime;
using HarmonyLib;
using UnityEngine;

namespace Contour4.NativeRaid;

internal readonly struct CargoMouth(Vector3 center, Quaternion rotation, float halfWidth, float halfHeight, float depth = 0f)
{
    internal Vector3 Center => center;
    internal Quaternion Rotation => rotation;
    internal Vector3 Forward => rotation * Vector3.forward;
    internal Vector3 Up => rotation * Vector3.up;
    internal float HalfWidth => halfWidth;
    internal float HalfHeight => halfHeight;
    internal float Depth => depth;

    internal static CargoMouth ForPortal(NativeRaidPortal portal, float? depth = null) =>
        new(portal.Entrance.position, portal.Entrance.rotation, portal.HalfWidth, portal.HalfHeight,
            depth ?? portal.DoorCrossingDepth);

    internal bool Contains(Vector3 point)
    {
        Vector3 local = Local(point);
        return Mathf.Abs(local.x) < halfWidth && Mathf.Abs(local.y) < halfHeight;
    }

    internal bool StillAcross(Vector3 point)
    {
        Vector3 local = Local(point);
        return local.z >= depth && Mathf.Abs(local.x) < halfWidth && Mathf.Abs(local.y) < halfHeight;
    }

    internal bool NearSupport(Vector3 point)
    {
        Vector3 local = Local(point);
        return Mathf.Abs(local.x) <= halfWidth + .75f && Mathf.Abs(local.y) <= halfHeight + .75f &&
            Mathf.Abs(local.z - depth) <= 2.5f;
    }

    internal bool TryRay(Vector3 origin, Vector3 direction, float range, out float distance)
    {
        float facing = Vector3.Dot(direction, Forward);
        distance = facing > .00001f ? -Local(origin).z / facing : -1f;
        return distance >= 0f && distance < range && Contains(origin + direction * distance);
    }

    internal Vector3 Point(Vector3 local) => center + rotation * local;
    internal Vector3 Local(Vector3 point) => Quaternion.Inverse(rotation) * (point - center);
    internal Bounds Local(Bounds bounds) => new(Local(bounds.center), 2f * new Vector3(
        PortalCargoDoor.Extent(bounds, rotation * Vector3.right), PortalCargoDoor.Extent(bounds, Up),
        PortalCargoDoor.Extent(bounds, Forward)));

    internal Bounds Local(Collider collider)
    {
        if (collider is BoxCollider box) return Local(box, new Bounds(box.center, box.size));
        Pose pose = PortalColliderSweep.At(collider, new NativeRaidPortalCargo.Motion(Vector3.zero,
            Vector3.zero, Quaternion.identity));
        if (collider is CapsuleCollider capsule)
        {
            var (start, end, radius) = PortalColliderSweep.Capsule(capsule, pose);
            Vector3 low = Local(start), high = Local(end);
            var capsuleBounds = new Bounds();
            capsuleBounds.SetMinMax(Vector3.Min(low, high) - Vector3.one * radius,
                Vector3.Max(low, high) + Vector3.one * radius);
            return capsuleBounds;
        }
        if (collider is SphereCollider sphere)
        {
            Vector3 point = pose.position + pose.rotation * Vector3.Scale(sphere.center, sphere.transform.lossyScale);
            return new Bounds(Local(point), Vector3.one * 2f * PortalColliderSweep.SphereRadius(sphere));
        }
        if (collider is MeshCollider { convex: true } mesh && mesh.sharedMesh)
        {
            Bounds broad = Local(mesh, mesh.sharedMesh.bounds);
            Vector3 origin = Point(broad.center);
            float reach = Mathf.Max(1f, broad.size.magnitude * 64f);
            Vector3 low = default, high = default;
            for (int i = 0; i < 3; ++i)
            {
                Vector3 axis = default;
                axis[i] = reach;
                Vector3 offset = rotation * axis;
                low[i] = Local(Physics.ClosestPoint(origin - offset, mesh, pose.position, pose.rotation))[i];
                high[i] = Local(Physics.ClosestPoint(origin + offset, mesh, pose.position, pose.rotation))[i];
            }
            broad.SetMinMax(low, high);
            return broad;
        }
        return Local(collider.bounds);
    }

    private Bounds Local(Collider collider, Bounds shape)
    {
        var transform = collider.transform;
        var body = collider.attachedRigidbody;
        Vector3 worldCenter = transform.TransformPoint(shape.center);
        Quaternion correction = Quaternion.identity;
        if (body)
        {
            // FixedUpdate validates the simulated pose. An interpolated or just moved root
            // can still expose its previous presentation transform to child colliders.
            var root = body.transform;
            correction = body.rotation * Quaternion.Inverse(root.rotation);
            worldCenter = body.position + correction * (worldCenter - root.position);
        }
        Quaternion toMouth = Quaternion.Inverse(rotation) * correction;
        Vector3 x = toMouth * transform.TransformVector(Vector3.right * shape.extents.x);
        Vector3 y = toMouth * transform.TransformVector(Vector3.up * shape.extents.y);
        Vector3 z = toMouth * transform.TransformVector(Vector3.forward * shape.extents.z);
        var size = new Vector3(Mathf.Abs(x.x) + Mathf.Abs(y.x) + Mathf.Abs(z.x),
            Mathf.Abs(x.y) + Mathf.Abs(y.y) + Mathf.Abs(z.y),
            Mathf.Abs(x.z) + Mathf.Abs(y.z) + Mathf.Abs(z.z)) * 2f;
        return new Bounds(Local(worldCenter), size);
    }

    internal bool CrossingFraction(Vector3 start, Vector3 finish, out float fraction)
    {
        Vector3 before = Local(start);
        Vector3 after = Local(finish);
        fraction = float.PositiveInfinity;
        if (!PortalMapping.TryCrossing(before, after, depth, out float t)) return false;
        Vector3 at = Vector3.LerpUnclamped(before, after, t);
        if (Mathf.Abs(at.x) >= halfWidth || Mathf.Abs(at.y) >= halfHeight) return false;
        fraction = t;
        return true;
    }
}

internal enum CargoTraversalResult
{
    Moved,
    Retreated,
    Blocked
}

internal static class PortalCargoDoor
{
    private const float Clearance = .025f;
    private const float ContactSkin = .04f;
    private const float LipSkin = .16f;
    internal const float ContactTolerance = .025f;
    internal const float StopThickness = .08f;
    internal const float MaxStep = 5f;

    private static readonly AccessTools.FieldRef<PhysGrabber, PhysGrabObject> HeldObject =
        AccessTools.FieldRefAccess<PhysGrabber, PhysGrabObject>("grabbedPhysGrabObject");
    private static readonly AccessTools.FieldRef<PhysGrabCart, Transform> Basket =
        AccessTools.FieldRefAccess<PhysGrabCart, Transform>("inCart");
    private static readonly AccessTools.FieldRef<PhysGrabCart, Rigidbody> CartBody =
        AccessTools.FieldRefAccess<PhysGrabCart, Rigidbody>("rb");
    private static readonly AccessTools.FieldRef<PhysGrabObject, bool> IsPlayer =
        AccessTools.FieldRefAccess<PhysGrabObject, bool>("isPlayer");
    private static readonly AccessTools.FieldRef<PhysGrabObject, bool> IsEnemy =
        AccessTools.FieldRefAccess<PhysGrabObject, bool>("isEnemy");
    private static readonly AccessTools.FieldRef<PhysGrabObject, bool> Frozen =
        AccessTools.FieldRefAccess<PhysGrabObject, bool>("frozen");

    internal static int ActorMask => LayerMask.GetMask("PhysGrabObject", "PhysGrabObjectCart");
    internal static float Extent(Bounds bounds, Vector3 axis) =>
        Vector3.Dot(bounds.extents, new Vector3(Mathf.Abs(axis.x), Mathf.Abs(axis.y), Mathf.Abs(axis.z)));

    internal static bool Continuous(Transform frame, Vector3 previousLocal, Vector3 worldFinish, out Vector3 worldStart)
    {
        worldStart = frame.TransformPoint(previousLocal);
        return (worldFinish - worldStart).sqrMagnitude <= MaxStep * MaxStep;
    }

    internal static bool TryFirstCrossing<T>(IEnumerable<T> directions, Vector3 start, Vector3 finish,
        Func<T, CargoMouth> entry, out T first, out float fraction, Predicate<T> eligible = null)
    {
        first = default;
        fraction = float.PositiveInfinity;
        foreach (T direction in directions)
        {
            if (eligible != null && !eligible(direction) ||
                !entry(direction).CrossingFraction(start, finish, out float crossing) || !(crossing < fraction)) continue;
            first = direction;
            fraction = crossing;
        }
        return float.IsFinite(fraction);
    }

    internal static bool TryActor(Rigidbody body, out PhysGrabObject actor)
    {
        actor = null;
        return body && body.gameObject.activeInHierarchy && !body.isKinematic && body.detectCollisions &&
            body.TryGetComponent(out actor) && actor.isActiveAndEnabled && actor.rb == body && !actor.dead;
    }

    internal static bool IsMovableActor(PhysGrabObject actor, bool requireDynamic = true) =>
        actor && actor.isActiveAndEnabled && !actor.dead && actor.rb && actor.rb.detectCollisions &&
        (!requireDynamic || !actor.rb.isKinematic) && !IsPlayer(actor) && !IsEnemy(actor);

    internal static bool IsHandCargo(Rigidbody body) =>
        TryActor(body, out var actor) && IsMovableActor(actor) && !CartFor(actor) && !actor.GetComponent<Joint>();

    internal static bool CanGuide(PhysGrabObject actor, bool permitsCart, bool requireDynamic = true)
    {
        if (!IsMovableActor(actor, requireDynamic)) return false;
        var cart = CartFor(actor);
        return cart ? permitsCart && IsValidCart(cart, actor.rb) : !actor.GetComponent<Joint>();
    }

    internal static bool IsHeld(PhysGrabObject actor)
    {
        var grabber = PhysGrabber.instance;
        return actor.grabbed || actor.grabbedLocal || actor.playerGrabbing.Count > 0 ||
            (grabber && grabber.grabbed && HeldObject(grabber) == actor);
    }

    internal static bool IsLocalHold(PhysGrabObject actor)
    {
        var grabber = PhysGrabber.instance;
        return grabber && grabber.isLocal && grabber.grabbed && HeldObject(grabber) == actor;
    }

    internal static PhysGrabCart CartFor(PhysGrabObject actor) => actor.GetComponentInChildren<PhysGrabCart>();

    internal static bool IsValidCart(PhysGrabCart cart, Rigidbody body) =>
        cart && cart.isActiveAndEnabled && CartBody(cart) == body && Basket(cart);

    internal static bool TryCaptureLoad(PhysGrabObject lead, HashSet<Rigidbody> bodies, out PhysGrabCart cart)
    {
        cart = null;
        if (!IsMovableActor(lead)) return false;
        cart = CartFor(lead);
        if (cart && !IsValidCart(cart, lead.rb)) return false;
        bodies.Add(lead.rb);
        if (cart) CaptureBasket(cart, lead.rb, bodies);
        return HasClosedJoints(bodies);
    }

    internal static void CaptureBasket(PhysGrabCart cart, Rigidbody cartBody, HashSet<Rigidbody> cargo,
        Collider[] buffer = null)
    {
        var colliders = BasketColliders(cart, cartBody, buffer, out int count);
        for (int i = 0; i < count; i++)
        {
            Rigidbody body = colliders[i].attachedRigidbody;
            if (!body || body == cartBody || body.gameObject.scene != cartBody.gameObject.scene ||
                !body.TryGetComponent<PhysGrabObject>(out var item) ||
                item.rb != body || !IsMovableActor(item, requireDynamic: false) || CartFor(item)) continue;
            cargo.Add(body);
        }
    }

    internal static bool IsBasketCargo(Rigidbody body)
    {
        foreach (var cart in UnityEngine.Object.FindObjectsByType<PhysGrabCart>(FindObjectsSortMode.None))
        {
            Rigidbody cartBody = CartBody(cart);
            if (!cartBody || cartBody == body || cartBody.gameObject.scene != body.gameObject.scene ||
                !IsValidCart(cart, cartBody)) continue;
            foreach (Collider collider in BasketColliders(cart, cartBody))
                if (collider.attachedRigidbody == body) return true;
        }
        return false;
    }

    internal static bool BasketTouchesLip(PhysGrabCart cart, Rigidbody cartBody, CargoMouth mouth)
    {
        foreach (var shape in BasketColliders(cart, cartBody))
        {
            var body = shape.attachedRigidbody;
            if (!body || body == cartBody || body.gameObject.scene != cartBody.gameObject.scene ||
                !body.TryGetComponent<PhysGrabObject>(out var item) || item.rb != body ||
                !IsMovableActor(item, requireDynamic: false) || CartFor(item))
                continue;
            if (TryLipHull(body, mouth, out _)) return true;
        }
        return false;
    }

    private static Collider[] BasketColliders(PhysGrabCart cart, Rigidbody body) =>
        BasketColliders(cart, body, null, out _);

    private static Collider[] BasketColliders(PhysGrabCart cart, Rigidbody body, Collider[] buffer, out int count)
    {
        // The stock price list is refreshed on a timer. Query the same box at the
        // current simulated pose, including members that would prevent a transfer.
        Transform basket = Basket(cart);
        var root = body.transform;
        Quaternion correction = body.rotation * Quaternion.Inverse(root.rotation);
        Vector3 position = body.position + correction * (basket.position - root.position);
        Vector3 extents = basket.localScale * .5f;
        Quaternion rotation = correction * basket.rotation;
        int mask = LayerMask.GetMask("PhysGrabObject");
        if (buffer != null)
        {
            count = Physics.OverlapBoxNonAlloc(position, extents, buffer, rotation, mask, QueryTriggerInteraction.Ignore);
            if (count < buffer.Length) return buffer;
        }
        var all = Physics.OverlapBox(position, extents, rotation, mask, QueryTriggerInteraction.Ignore);
        count = all.Length;
        return all;
    }

    private static bool CanMoveBasketMember(Rigidbody body) => TryActor(body, out var actor) &&
        !Frozen(actor) && !IsHeld(actor);

    internal static bool HasClosedJoints(HashSet<Rigidbody> bodies)
    {
        foreach (Rigidbody body in bodies)
        foreach (Joint joint in body.GetComponents<Joint>())
            if (!joint.connectedBody || !bodies.Contains(joint.connectedBody)) return false;
        return true;
    }

    internal static bool Fits(Bounds bounds, CargoMouth mouth, float edgeSkin = Clearance) =>
        Mathf.Abs(bounds.center.x) + bounds.extents.x <= mouth.HalfWidth - edgeSkin &&
        bounds.min.y >= -mouth.HalfHeight - .12f && bounds.max.y <= mouth.HalfHeight - edgeSkin;

    private static bool RunwayClear(Collider source, NativeRaidPortalCargo.Motion motion, Vector3 travel,
        HashSet<Rigidbody> transferring, Rigidbody player, Transform avatar, Collider ignored,
        CargoMouth mouth, bool receiving = false, Action<Collider, Collider> blockedBy = null)
    {
        return PortalColliderSweep.Clear(source, motion, travel, Blocks, blockedBy: blockedBy);

        bool Blocks(Collider hit)
        {
            Rigidbody other = hit.attachedRigidbody;
            if (hit == ignored || (player && other == player) || transferring.Contains(other) ||
                (avatar && hit.transform.IsChildOf(avatar))) return false;
            if (other && other.TryGetComponent<CoopCargoContactImage>(out var image) && transferring.Contains(image.Source))
                return false;
            Bounds local = mouth.Local(hit.bounds);
            if (receiving && local.min.z >= mouth.Depth - .001f)
                return false;
            // The stock solver keeps rolling colliders in slight contact with the
            // sill. Its authored top can become an edge in a capsule/mesh sweep.
            // Treat geometry entirely at or below the runway plane as support.
            if (!other && local.max.y <= -mouth.HalfHeight + .003f) return false;
            return PortalColliderSweep.Collides(source, hit);
        }
    }

    internal static bool HasSupport(CargoMouth mouth, Bounds hull, Func<Vector3, bool> supported)
    {
        hull.Expand(-.08f);
        foreach (float x in new[] { hull.min.x, hull.max.x })
        foreach (float z in new[] { hull.min.z, hull.max.z })
            if (!supported(mouth.Point(new Vector3(x, -mouth.HalfHeight, z)))) return false;
        return true;
    }

    internal static bool TryLipHull(Rigidbody body, CargoMouth mouth, out Bounds hull)
    {
        hull = default;
        if (!body || !body.TryGetComponent<PhysGrabObject>(out var actor) || actor.rb != body ||
            !IsMovableActor(actor, requireDynamic: false)) return false;
        bool hasHull = false;
        foreach (var shape in body.GetComponentsInChildren<Collider>())
        {
            if (!shape.enabled || shape.isTrigger || shape.attachedRigidbody != body) continue;
            Bounds part = mouth.Local(shape);
            if (!Fits(part, mouth, edgeSkin: .001f)) return false;
            if (hasHull) hull.Encapsulate(part);
            else { hull = part; hasHull = true; }
        }
        return hasHull && TouchesLip(hull.min.z, hull.max.z, mouth.Depth);
    }

    internal static bool TouchesLip(float rear, float front, float plane) =>
        front >= plane - LipSkin && rear <= plane + LipSkin;

    internal static bool PullsThroughLip(CargoMouth mouth, Rigidbody body, Vector3 target, bool cart)
    {
        Vector3 center = body.worldCenterOfMass;
        if (!cart) return mouth.CrossingFraction(center, target, out _);

        // The front of the cart or its load reaches the stop before the center.
        // Use the direction of the held cart's spring at that physical contact.
        return mouth.Local(center).z < mouth.Depth &&
            Vector3.Dot(target - center, mouth.Forward) > .035f;
    }

    internal static Vector3 ApproachStep(CargoMouth mouth, Rigidbody body) =>
        Quaternion.Inverse(mouth.Rotation) * body.linearVelocity * Time.fixedDeltaTime;

    internal static bool ApproachesLip(Vector3 step, bool pushed) =>
        (pushed || step.z > 0f) && step.z >= -.001f && step.sqrMagnitude <= MaxStep * MaxStep;

    internal static bool TryPlanAtLip(CargoMouth entry, CargoMouth exit, Quaternion turn, Rigidbody lead,
        PhysGrabCart cart, HashSet<Rigidbody> bodies, Collider entryStop, Collider exitStop, bool pushed,
        Vector3? heldTarget, Func<Vector3, bool> entrySupport, Func<Vector3, bool> exitSupport,
        out NativeRaidPortalCargo.Motion motion, out string rejection, Func<Vector3, bool> exitCenterSupport = null)
    {
        motion = default;
        rejection = "body or target moved away from the threshold";
        Vector3 step = ApproachStep(entry, lead);
        var receiving = entryStop ? entryStop.GetComponent<CoopPortalStopContact>() : null;
        bool returning = receiving && receiving.Contains(lead);
        if (heldTarget is Vector3 target)
        {
            bool directed = returning ? Vector3.Dot(target - lead.worldCenterOfMass, entry.Forward) > .035f :
                PullsThroughLip(entry, lead, target, cart);
            if (!directed || step.z < -.015f) return false;
            step = Vector3.zero;
        }
        else if (!ApproachesLip(step, pushed))
            return false;

        rejection = "disabled stop or ineligible load";
        if (!entryStop || !entryStop.enabled || !exitStop || !exitStop.enabled ||
            !TryCaptureHulls(entry, lead, bodies, out LoadHulls load))
            return false;

        float fraction = returning ? 0f : float.PositiveInfinity;
        float exitClearance = 0f;
        foreach (var (shape, hull) in load.Parts)
        {
            exitClearance = Mathf.Max(exitClearance, ContactSkin + shape.contactOffset + exitStop.contactOffset);
            if ((shape.attachedRigidbody != lead && (!cart || !heldTarget.HasValue)) ||
                !PortalColliderSweep.Collides(shape, entryStop))
                continue;
            float margin = ContactSkin + shape.contactOffset + entryStop.contactOffset;
            if (TryReachLip(hull.max.z, entry.Depth, margin, step.z, pushed || heldTarget.HasValue, out float reached))
                fraction = Mathf.Min(fraction, reached);
        }

        rejection = "leading collider has not reached the solid threshold";
        if (float.IsPositiveInfinity(fraction) || !returning && load.Rear >= entry.Depth) return false;

        Vector3 toThreshold = step * fraction;
        float advance = ExitAdvance(load.Rear + toThreshold.z, exit.Depth, exitClearance);
        float lift = entry.HalfHeight - exit.HalfHeight;
        Vector3 entryTravel = entry.Rotation * toThreshold;
        bool fullyReceived = UsesFullReceivingPose(cart, bodies.Count, entry.Depth, exit.Depth);
        var trace = NativeRaidFeature.MapDiagnostics != null ? new ReceivingTrace() : null;
        if (TryReceive(0f, out motion, out rejection)) return true;

        // At an inset hand opening, a matched hull near the jamb can enter while
        // centering. Start from the same unshifted ingress and sweep every shape.
        float offset = CenteringShift(-load.Lead.center.x - toThreshold.x);
        if (fullyReceived && offset != 0f && rejection is "exit runway occupied" or "receiving pocket occupied")
        {
            string firstRejection = trace?.Describe(rejection) ?? rejection;
            trace?.Reset();
            if (TryReceive(offset, out motion, out _)) return true;
            rejection = firstRejection;
        }
        else if (trace != null)
            rejection = trace.Describe(rejection);
        return false;

        bool TryReceive(float sideStep, out NativeRaidPortalCargo.Motion arrival, out string reason)
        {
            arrival = default;
            Vector3 lateral = exit.Rotation * new Vector3(sideStep, 0f, 0f);
            var candidate = new NativeRaidPortalCargo.Motion(entry.Center - entryTravel,
                ArrivalCenter(exit, advance, lift) + lateral, turn);
            Vector3 sill = exit.Local(candidate.Map(lead.worldCenterOfMass));
            sill.y = -exit.HalfHeight;
            reason = "destination or cart has no supported floor";
            Bounds approach = new(load.Lead.center + toThreshold, load.Lead.size);
            if (!(exitCenterSupport ?? exitSupport)(exit.Point(sill)) ||
                cart && !HasCartSupport(entry, exit, approach, advance, lift, ContactSkin, entrySupport, exitSupport))
                return false;

            // The foremost mapped point starts at the reverse threshold. All parts
            // then share that body's diagonal until they reach the receiving pose.
            float bodyIngress = Mathf.Max(0f, exit.Depth + advance + load.Front + toThreshold.z);
            var centeredTravel = new Vector3(sideStep, 0f, -bodyIngress);
            if (!CheckPassage(entry, exit, load.Parts, toThreshold, advance, advance, lift, bodies, candidate,
                out reason, edgeSkin: .001f, entryStop: entryStop, exitStop: exitStop, centeredTravel: centeredTravel,
                blockedBy: trace?.Witness))
                return false;

            // The full body arrives past the real stop on inset hand doors. Carts and
            // other doors still check the complete path back to their straddling pose.
            var receivingPose = fullyReceived ? candidate : new NativeRaidPortalCargo.Motion(entry.Center, exit.Center, turn);
            Vector3 pocketTravel = candidate.Map(entry.Center) - receivingPose.Map(entry.Center);
            Collider ignored = fullyReceived ? null : exitStop;
            foreach (var (shape, _) in load.Parts)
                if (!RunwayClear(shape, candidate, pocketTravel, bodies, null, null, ignored, exit, blockedBy: trace?.Witness))
                {
                    reason = "receiving pocket occupied";
                    return false;
                }
            arrival = receivingPose;
            return true;
        }
    }

    private static float CenteringShift(float center) => Mathf.Abs(center) < .04f ? 0f : -Mathf.Clamp(center, -.18f, .18f);

    private sealed class ReceivingTrace
    {
        internal readonly Action<Collider, Collider> Witness;
        private Collider shape, blocker;

        internal ReceivingTrace() => Witness = Record;

        private void Record(Collider source, Collider hit) => (shape, blocker) = (source, hit);

        internal void Reset() => (shape, blocker) = (null, null);

        internal string Describe(string reason) => !blocker ? reason :
            FormattableString.Invariant($"{reason}; shape={shape.name}/{shape.GetType().Name} shapeBounds={shape.bounds:F4} blocker={blocker.name}/{blocker.GetType().Name}#{blocker.GetInstanceID()} blockerBounds={blocker.bounds:F4}");
    }

    private static bool UsesFullReceivingPose(bool cart, int bodies, float entryDepth, float exitDepth) =>
        !cart && bodies == 1 && entryDepth < 0f && exitDepth < 0f;

    internal static bool TryReachLip(float front, float depth, float margin, float step, bool pushed, out float fraction)
    {
        fraction = 0f;
        if (pushed && float.IsFinite(front) && float.IsFinite(step) && step >= -.001f &&
            front >= depth - margin && front <= depth + StopThickness + ContactTolerance) return true;
        if (!float.IsFinite(front) || !float.IsFinite(step) || step <= 0f || front >= depth) return false;
        fraction = Mathf.Max(0f, depth - margin - front) / step;
        return fraction <= 1f;
    }

    internal static float ExitAdvance(float rear, float exitDepth, float margin) =>
        Mathf.Max(0f, -rear - exitDepth + margin);

    private static Vector3 ArrivalCenter(CargoMouth exit, float advance, float lift) =>
        exit.Center + exit.Up * lift - exit.Forward * advance;

    private sealed class LoadHulls
    {
        internal readonly List<(Collider Collider, Bounds Hull)> Parts = new();
        internal Bounds Lead;
        internal float Rear = float.PositiveInfinity;
        internal float Front = float.NegativeInfinity;
    }

    private static bool TryCaptureHulls(CargoMouth entry, Rigidbody lead, HashSet<Rigidbody> bodies, out LoadHulls load)
    {
        load = new LoadHulls();
        bool leadFound = false;
        if (!bodies.Contains(lead) || !HasClosedJoints(bodies)) return false;
        foreach (Rigidbody body in bodies)
        {
            if (body != lead && !CanMoveBasketMember(body)) return false;
            int first = load.Parts.Count;
            foreach (Collider collider in body.GetComponentsInChildren<Collider>())
            {
                if (!collider.enabled || collider.isTrigger || collider.attachedRigidbody != body) continue;
                Bounds hull = entry.Local(collider);
                load.Rear = Mathf.Min(load.Rear, hull.min.z);
                load.Front = Mathf.Max(load.Front, hull.max.z);
                load.Parts.Add((collider, hull));
                if (body != lead) continue;
                if (leadFound) load.Lead.Encapsulate(hull);
                else { load.Lead = hull; leadFound = true; }
            }
            if (load.Parts.Count == first) return false;
        }
        return leadFound;
    }

    private static bool HasCartSupport(CargoMouth entry, CargoMouth exit, Bounds hull, float advance, float lift,
        float approachSkin, Func<Vector3, bool> entrySupport, Func<Vector3, bool> exitSupport)
    {
        Bounds approach = hull;
        approach.center -= Vector3.forward * Mathf.Max(0f, approach.max.z - entry.Depth + approachSkin);
        return entrySupport != null && exitSupport != null && HasSupport(entry, approach, entrySupport) &&
            HasSupport(exit, Across(hull, advance, lift), exitSupport);
    }

    private static bool CheckPassage(CargoMouth entry, CargoMouth exit,
        List<(Collider Collider, Bounds Hull)> parts, Vector3 stepToThreshold, float advance, float exitThresholdOffset,
        float lift, HashSet<Rigidbody> bodies, NativeRaidPortalCargo.Motion motion, out string rejection,
        Rigidbody holder = null, Transform avatar = null,
        float edgeSkin = Clearance, Collider entryStop = null, Collider exitStop = null, Vector3 centeredTravel = default,
        Action<Collider, Collider> blockedBy = null)
    {
        foreach (var (shape, hull) in parts)
        {
            Bounds threshold = new(hull.center + stepToThreshold, hull.size);
            Bounds arrival = Across(exitStop ? threshold : hull, advance, lift);
            Bounds exitThreshold = exitStop ? arrival : Across(threshold, exitThresholdOffset, lift);
            arrival.center += Vector3.right * centeredTravel.x;
            rejection = "load colliders exceed the swept aperture";
            if (hull.max.z >= entry.Depth && !Fits(hull, entry, edgeSkin))
                return DescribeApertureRejection(shape, hull, entry, "entry current pose", ref rejection);
            if (!Fits(threshold, entry, edgeSkin))
                return DescribeApertureRejection(shape, threshold, entry, "entry threshold", ref rejection);
            if (!Fits(exitThreshold, exit, edgeSkin))
                return DescribeApertureRejection(shape, exitThreshold, exit, "exit threshold", ref rejection);
            if (!Fits(arrival, exit, edgeSkin))
                return DescribeApertureRejection(shape, arrival, exit, "exit arrival", ref rejection);
            rejection = "entry runway occupied";
            Vector3 entryTravel = entry.Rotation * stepToThreshold;
            var entryPose = new NativeRaidPortalCargo.Motion(Vector3.zero, entryStop ? entryTravel : Vector3.zero,
                Quaternion.identity);
            if (!RunwayClear(shape, entryPose, entryStop ? entryTravel : -entryTravel, bodies, holder, avatar, entryStop, entry,
                blockedBy: blockedBy))
                return false;
            rejection = "exit runway occupied";
            // Check the first part of the shape entering the exit as well as its final pose.
            // During ingress, the portion beyond the reverse threshold is still in the source room.
            Vector3 exitTravel = exitStop ? Vector3.zero : exit.Rotation * (arrival.center - exitThreshold.center);
            Vector3 ingress = exit.Rotation * ReceivingIngress(centeredTravel, exit.Depth - exitThreshold.min.z);
            var exitPose = new NativeRaidPortalCargo.Motion(motion.Source, motion.Destination - exitTravel, motion.Rotation);
            if (!RunwayClear(shape, exitPose, ingress, bodies, holder, avatar, exitStop, exit, receiving: true, blockedBy: blockedBy) ||
                exitTravel.sqrMagnitude > .000001f &&
                !RunwayClear(shape, motion, exitTravel, bodies, holder, avatar, exitStop, exit, receiving: true, blockedBy: blockedBy))
                return false;
        }

        rejection = null;
        return true;
    }

    private static bool DescribeApertureRejection(Collider shape, Bounds hull, CargoMouth mouth, string stage,
        ref string rejection)
    {
        if (NativeRaidFeature.MapDiagnostics != null)
            rejection = FormattableString.Invariant($"{rejection}; stage={stage} shape={shape.name}/{shape.GetType().Name} x=[{hull.min.x:F3},{hull.max.x:F3}] y=[{hull.min.y:F3},{hull.max.y:F3}] mouthHalf=({mouth.HalfWidth:F3},{mouth.HalfHeight:F3})");
        return false;
    }

    private static Vector3 ReceivingIngress(Vector3 centeredTravel, float partIngress)
    {
        float depth = Mathf.Max(0f, partIngress);
        if (centeredTravel.x == 0f) return Vector3.back * depth;

        // Ignore the source-room part of the path, while keeping the remaining
        // segment on the common rigid-body trajectory in both axes.
        float bodyDepth = -centeredTravel.z;
        return bodyDepth > 0f ? centeredTravel * Mathf.Clamp01(depth / bodyDepth) : centeredTravel;
    }

    internal static CargoTraversalResult Traverse(CargoMouth entry, CargoMouth exit, Quaternion turn, Rigidbody lead,
        PhysGrabCart cart, HashSet<Rigidbody> bodies, Vector3 crossingPoint, bool permitsCart,
        Func<Vector3, bool> entrySupport = null, Func<Vector3, bool> exitSupport = null,
        Rigidbody holder = null, Transform avatar = null)
    {
        if (!cart && IsBasketCargo(lead)) return CargoTraversalResult.Blocked;
        if (!TryCaptureHulls(entry, lead, bodies, out LoadHulls load))
        {
            StopOutwardMotion(lead, entry.Forward);
            return CargoTraversalResult.Blocked;
        }

        Vector3 toCrossing = entry.Local(crossingPoint) - entry.Local(lead.worldCenterOfMass);
        float downToExitSill = cart ? entry.HalfHeight - exit.HalfHeight : 0f;
        // Held bodies continue along the mapped spring. Their air gap is provided by
        // crossing outside the visual plane in either direction.
        float advance = holder ? 0f : ExitAdvance(load.Rear, exit.Depth, Clearance);
        Vector3 arrivalCenter = ArrivalCenter(exit, advance, downToExitSill);
        var motion = new NativeRaidPortalCargo.Motion(entry.Center, arrivalCenter, turn);
        bool fits = (!cart || permitsCart) && CheckPassage(entry, exit, load.Parts, toCrossing, advance,
            holder ? 0f : -entry.Depth - exit.Depth, downToExitSill, bodies, motion, out _, holder, avatar) &&
            (!cart || HasCartSupport(entry, exit, load.Lead, advance, downToExitSill, Clearance * 2f, entrySupport, exitSupport));
        if (!fits)
        {
            float setback = Mathf.Max(0f, load.Front - entry.Depth) + Clearance;
            var offset = Vector3.back * setback;
            bool clear = true;
            Vector3 travel = -entry.Forward * setback;
            var retreat = new NativeRaidPortalCargo.Motion(Vector3.zero, travel, Quaternion.identity);
            foreach (var (collider, _) in load.Parts)
            {
                if (RunwayClear(collider, retreat, travel, bodies, holder, avatar, null, entry)) continue;
                clear = false;
                break;
            }
            if (clear && cart)
            {
                Bounds cartHull = load.Lead;
                cartHull.center += offset;
                clear = entrySupport != null && HasSupport(entry, cartHull, entrySupport);
            }
            if (clear)
                NativeRaidPortalCargo.ApplyIndependent(cart, bodies, Vector3.zero, -entry.Forward * setback, Quaternion.identity);
            Vector3 brake = OutwardBrake(lead, entry.Forward);
            foreach (Rigidbody body in bodies) ApplyBrake(body, brake);
            return clear ? CargoTraversalResult.Retreated : CargoTraversalResult.Blocked;
        }

        NativeRaidPortalCargo.ApplyIndependent(cart, bodies, entry.Center, arrivalCenter, turn);
        return CargoTraversalResult.Moved;
    }

    internal static void StopOutwardMotion(Rigidbody body, Vector3 outward) => ApplyBrake(body, OutwardBrake(body, outward));

    private static Vector3 OutwardBrake(Rigidbody body, Vector3 outward) =>
        -outward * Mathf.Max(0f, Vector3.Dot(body.linearVelocity, outward));

    private static void ApplyBrake(Rigidbody body, Vector3 change)
    {
        body.linearVelocity += change;
        PortalImpactMotion.RecordSyntheticMotion(body, change, Vector3.zero);
    }

    internal static Bounds Across(Bounds entry, float advance, float lift = 0f) =>
        new(new Vector3(-entry.center.x, entry.center.y + lift, -entry.center.z - advance), entry.size);

}
