using System.Linq;
using Contour4.NativeRaid.Runtime;
using Contour4.Procedural.Navigation;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Contour4.NativeRaid.Enemies;

// A movable deck is not part of the fixed local NavMesh. Use a short, measured
// lane between its live collider and the current landing, then return to the
// landing's ordinary path. Nothing in this lane changes the rotor's state.
internal sealed class NativeRaidEnemyCabin
{
    private const float Gate = RaidQuotaRotaryRoom.RampLength + 1.1f;
    private const float GateReach = .46f;
    private const float FixedHandoffReach = .18f;
    // The local NavMesh samples above sloped/rotated colliders by up to the
    // existing pursuit goal projection tolerance. It is not physical height.
    private const float FixedHandoffHeight = .16f;
    private const float JointWidth = RaidQuotaRotaryRoom.DockHalfLength - RaidQuotaRotaryRoom.DeckHalfLength;
    private const float JointProbe = JointWidth + .035f;
    private const float HeightTolerance = .065f;
    private static RaidNavigationContext cachedRaid;
    private static NativeRaidEnemyCabin cached;
    private readonly RaidQuotaRotaryCabin cabin;
    private readonly BakedRoom room;
    private readonly Collider deck;
    private readonly PhysicsScene physics;
    private readonly int worldLayer = LayerMask.GetMask("Default");

    private NativeRaidEnemyCabin(RaidQuotaRotaryCabin cabin, BakedRoom room, Collider deck)
    {
        this.cabin = cabin;
        this.room = room;
        this.deck = deck;
        physics = cabin.gameObject.scene.GetPhysicsScene();
    }

    internal static NativeRaidEnemyCabin For(RaidNavigationContext raid)
    {
        if (raid == cachedRaid) return cached;
        cachedRaid = raid;
        cached = null;
        if (raid == null || !raid.Navigation || !raid.Navigation.TryGetComponent<RaidAssembly>(out var scene))
            return null;
        var room = scene.Rooms.FirstOrDefault(item => item.RotaryFloor != null);
        var cabin = room?.Root.GetComponentInChildren<RaidQuotaRotaryCabin>();
        var deck = cabin && cabin.Rotor ? cabin.Rotor.Find(RaidQuotaRotaryRoom.CabinSolids[0].Id) : null;
        if (deck && deck.TryGetComponent<Collider>(out var support))
            cached = new NativeRaidEnemyCabin(cabin, room, support);
        return cached;
    }

    internal static void Clear()
    {
        cachedRaid = null;
        cached = null;
    }

    internal bool Contains(Vector3 feet) => cabin && cabin.ContainsCabin(feet);
    internal bool ContainsDuringTurn(Vector3 feet) => cabin && cabin.IsTurning && cabin.ContainsCabin(feet);
    internal Vector3 Up => cabin.Rotor.up;
    internal Vector3 ToRotor(Vector3 world) => cabin.Rotor.InverseTransformPoint(world);
    internal Vector3 ToWorld(Vector3 local) => cabin.Rotor.TransformPoint(local);

    // Stand within the deck contact tolerance with no launch or fall along its normal.
    internal static bool IsDepartureContact(float separation, float normalSpeed) =>
        Mathf.Abs(separation) <= .035f && Mathf.Abs(normalSpeed) <= .50f;

    internal bool TryGate(Vector3 target, out RaidFloor floor, out Vector3 goal)
    {
        goal = default;
        floor = null;
        if (!Contains(target) || !TryDock(out var frame, out floor, out float sign))
            return false;
        goal = frame.TransformPoint(new Vector3(0, 0, sign * Gate));
        return true;
    }

    internal bool IsAtGate(Vector3 feet, RaidFloor floor) =>
        TryDock(out var frame, out var dock, out float sign) && dock == floor &&
        (feet - frame.TransformPoint(new Vector3(0, 0, sign * Gate))).sqrMagnitude <= GateReach * GateReach;

    internal bool TryStartOnDeck(Vector3 feet, RaidEnemyProfile profile, out RaidFloor dock, out Vector3 supported,
        bool departure = false)
    {
        dock = null;
        supported = default;
        if (!Contains(feet) || !TryDock(out var frame, out var floor, out float sign, departure)) return false;
        Vector3 local = frame.InverseTransformPoint(feet);
        if (!InLane(sign * local.z, local.x, local.y, RaidQuotaRotaryRoom.DeckHalfWidth - profile.Radius) ||
            !HasSupport(frame, floor, sign, local.x, sign * local.z, profile.Radius, out supported)) return false;
        dock = floor;
        return true;
    }

    internal bool TryStep(RaidNavigationContext raid, Rigidbody body, RaidEnemyProfile profile, Vector3 feet,
        Vector3? targetAboard, float distance, out Pose next, out RaidFloor landed)
    {
        next = default;
        landed = null;
        if (!TryDock(out var frame, out var floor, out float sign) || distance <= 0f) return false;

        Vector3 local = frame.InverseTransformPoint(feet);
        float axial = sign * local.z;
        float halfWidth = RaidQuotaRotaryRoom.DeckHalfWidth - profile.Radius - RaidGeometry.Skin - .10f;
        if (halfWidth <= 0f || !InLane(axial, local.x, local.y, halfWidth)) return false;

        bool boarding = targetAboard is Vector3 target && Contains(target);
        float stepDistance = Mathf.Min(distance, .08f);
        if (!boarding && axial >= Gate - GateReach &&
            raid.Navigation.TryStand(floor, feet, profile, out var fixedFeet))
        {
            Vector3 delta = fixedFeet - feet;
            Vector3 tangent = Vector3.ProjectOnPlane(delta, frame.up);
            if (FitsFixedLanding(tangent.sqrMagnitude, Vector3.Dot(delta, frame.up)))
            {
                // Use the fixed nav sample to choose the in-plane adjustment.
                // The live collider still defines the rider's physical feet.
                Vector3 goal = feet + tangent;
                Vector3 adjustment = Vector3.MoveTowards(feet, goal, stepDistance);
                Vector3 adjustedLocal = frame.InverseTransformPoint(adjustment);
                if (HasSupport(frame, floor, sign, adjustedLocal.x, sign * adjustedLocal.z, profile.Radius,
                        out var fixedSupport) &&
                    raid.Navigation.BodyTravelFor(feet, fixedSupport, frame.up, profile, body))
                {
                    if (adjustment == goal) landed = floor;
                    next = new Pose(fixedSupport, Quaternion.LookRotation(frame.forward * sign, frame.up));
                    return true;
                }
            }
        }

        Vector3 destination = boarding ? frame.InverseTransformPoint(targetAboard.Value) : new Vector3(0f, 0f, sign * Gate);
        destination.x = Mathf.Clamp(destination.x, -halfWidth, halfWidth);
        // Move laterally on the deck before reaching the narrower ramp opening.
        Vector2 cross = new Vector2(destination.x, destination.z);
        if (Mathf.Abs(local.x) > halfWidth) cross.y = local.z;
        Vector2 start = new(local.x, local.z);
        Vector2 step = Vector2.MoveTowards(start, cross, stepDistance);
        float nextAxial = sign * step.y;
        if (!HasSupport(frame, floor, sign, step.x, nextAxial, profile.Radius, out var support) ||
            !raid.Navigation.BodyTravelFor(feet, support, frame.up, profile, body))
            return false;

        next = new Pose(support, Quaternion.LookRotation(frame.forward * (boarding ? -sign : sign), frame.up));
        return true;
    }

    internal static bool FitsFixedLanding(float squaredTangentDistance, float height) =>
        squaredTangentDistance <= FixedHandoffReach * FixedHandoffReach && Mathf.Abs(height) <= FixedHandoffHeight;

    private bool TryDock(out Transform frame, out RaidFloor floor, out float sign, bool departure = false)
    {
        frame = null;
        floor = null;
        sign = 0f;
        if (!cabin || !deck || !physics.IsValid()) return false;
        bool far = cabin.AtFar;
        frame = cabin.DockFrame(far);
        // The shared trip marks itself active before applying its first turn.
        // Only a rotor still aligned with the real departure dock can board.
        if (!frame || !Docked(cabin.IsTurning && !departure, Vector3.Dot(cabin.Rotor.up, frame.up))) return false;
        floor = far ? room.RotaryFloor : room.Floor;
        sign = far ? 1f : -1f;
        return floor != null;
    }

    internal static bool Docked(bool turning, float upDot) => !turning && upDot > .9999f;
    internal static float Height(float axial) => RaidQuotaRotaryRoom.RampRise *
        (1f - Mathf.Clamp01(axial / RaidQuotaRotaryRoom.RampLength));
    internal static bool InLane(float axial, float x, float y, float halfWidth) =>
        axial >= -RaidQuotaRotaryRoom.DockHalfLength - RaidQuotaRotaryRoom.DeckHalfLength &&
        axial <= Gate + GateReach &&
        Mathf.Abs(x) <= RaidQuotaRotaryRoom.DeckHalfWidth - .10f &&
        (axial < -JointWidth || Mathf.Abs(x) <= halfWidth + .05f) &&
        Mathf.Abs(y - Height(axial)) < .20f;

    internal static bool TryJointProbes(float axial, out float deckProbe, out float rampProbe)
    {
        deckProbe = axial - JointProbe;
        rampProbe = axial + JointProbe;
        return axial >= -JointWidth - .003f && axial <= .003f;
    }

    private bool HasSupport(Transform frame, RaidFloor floor, float sign, float x, float axial, float radius,
        out Vector3 support)
    {
        if (!ProbeLane(frame, floor, sign, x, axial, out support)) return false;
        float footprint = radius * .42f;
        return ProbeLane(frame, floor, sign, x - footprint, axial, out _) &&
            ProbeLane(frame, floor, sign, x + footprint, axial, out _);
    }

    private bool ProbeLane(Transform frame, RaidFloor floor, float sign, float x, float axial, out Vector3 support)
    {
        bool onDeck = axial < -JointWidth;
        if (Probe(onDeck, axial, out support)) return true;
        if (!TryJointProbes(axial, out float deckProbe, out float rampProbe) ||
            !Probe(true, deckProbe, out _) || !Probe(false, rampProbe, out _))
            return false;
        support = frame.TransformPoint(new Vector3(x, Height(axial), sign * axial));
        return true;

        bool Probe(bool deckOnly, float expected, out Vector3 contact)
        {
            Vector3 at = frame.TransformPoint(new Vector3(x, Height(expected), sign * expected));
            contact = default;
            if (!physics.Raycast(at + frame.up * .18f, -frame.up, out var hit, .36f, worldLayer,
                    QueryTriggerInteraction.Ignore) || Vector3.Dot(hit.normal, frame.up) < .85f ||
                Mathf.Abs(Vector3.Dot(hit.point - at, frame.up)) > HeightTolerance ||
                (deckOnly ? hit.collider != deck : !floor.Support.Contains(hit.collider)))
                return false;
            contact = hit.point;
            return true;
        }
    }
}
