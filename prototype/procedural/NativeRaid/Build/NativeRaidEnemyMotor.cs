using System;
using System.Collections.Generic;
using Contour4.NativeRaid.Runtime;
using Contour4.Procedural.Navigation;
using UnityEngine;
using UnityEngine.AI;
using CurrentRaid = Contour4.NativeRaid.Runtime.RaidNavigation;
using Navigation = Contour4.Procedural.Navigation.RaidNavigation;

namespace Contour4.NativeRaid.Enemies;

[DefaultExecutionOrder(150)]
internal sealed class NativeRaidEnemyMotor : MonoBehaviour
{
    private const float PlanInterval = .28f;
    private const float PlayerGrace = .60f;
    private const float TransitionSightGrace = 2f;
    private const float ProgressGrace = .25f;
    private const float PositionStep = .12f;
    private const float AtPoint = .012f;
    private static readonly int ActorLayers = (1 << 10) | (1 << 11) | (1 << 18);
    private readonly Collider[] occupied = new Collider[24];
    private readonly List<(Collider Shape, Collider Stop)> portalStopPairs = new();
    private Navigation.Edge portalStopEdge;
    private Collider portalEntryStop, portalExitStop;

    private RaidNavigationContext raid;
    private Enemy enemy;
    private EnemyRigidbody native;
    private Rigidbody body;
    private EnemyNavMeshAgent wrapper;
    private NavMeshAgent agent;
    private RaidEnemyProfile profile, pursuitProfile;
    private bool plannedForPlayer;
    private bool agentEnabled;
    private Vector3 bodyOffset;
    private Quaternion bodyRotation;
    private RaidFloor homeFloor, goalFloor;
    private Vector3 homeLocal, goalLocal;
    private PlayerAvatar player;
    private EnemyState destinationState;
    private bool destinationIntent;
    private float requestedAt, buildAfter, lastProgressAt;
    private float rememberedTransitionUntil;
    private bool transitionRoute, awaitingPassageReplan;
    private float stockCheckAfter;
    private double rotaryCarryStep = double.NegativeInfinity;
    private bool cabinDrive, standingRotaryRider;
    private Vector3 standingRotaryFeet;
    private Vector3? cabinTargetLocal;
    private int goalRevision, passageRevision;

    private Navigation.Edge edge, passage;
    private Navigation.Edge reversePortal;
    private float reverseAfter;
    private bool throughPortal;
    private Vector3 portalApproach, passageLanding;
    private Vector3[] corners;
    private Vector3[] stairCourse;
    private int index;
    internal RaidFloor Floor { get; private set; }
    internal Vector3 Up => transform.up;
    private Vector3 FixedGoal => goalFloor == null ? transform.position : goalFloor.World(goalLocal);
    private Vector3? CabinTarget => cabinTargetLocal is Vector3 local ? NativeRaidEnemyCabin.For(raid)?.ToWorld(local) : null;
    internal Vector3 Goal => CabinTarget ?? FixedGoal;
    internal bool Reachable => corners != null || passage != null || cabinDrive;
    internal bool ChaseReachable => Reachable ||
        TransitionRouteAdvancing(transitionRoute, false, awaitingPassageReplan, Time.time - lastProgressAt) &&
        PlayerIntent && NativeRaidEnemyGravity.HasAuthority(raid, enemy);
    internal bool PlayerIntent => enemy.CurrentState == destinationState &&
        NativeRaidEnemyGravity.IsLivePlayer(player) && Time.time - requestedAt <= PlayerGrace;
    internal bool AcceptsStockDestination => !PlayerIntent;
    internal bool Progressing => PlayerIntent && Reachable && Time.time - lastProgressAt <= ProgressGrace;
    internal bool RidingWithTarget => standingRotaryRider && PlayerIntent &&
        RecentRotaryCarry(Time.fixedTimeAsDouble, rotaryCarryStep, Time.fixedDeltaTime) &&
        NativeRaidEnemyCabin.For(raid)?.ContainsDuringTurn(transform.position) == true;
    internal Vector3 Velocity { get; private set; }
    internal int OrientedCrossings { get; private set; }
    internal int PhysicalCrossings { get; private set; }
    internal int PortalCrossings { get; private set; }
    internal bool OwnsGravity => raid != null && body && native && native.gravity && body.useGravity &&
        !body.isKinematic && !NativeMobiusPursuit.Grabbed(native) && enemy && enemy.FreezeTimer <= 0;

    internal bool OwnsFollow => raid != null && native && native.gravity &&
        NativeRaidEnemyGravity.CanMove(enemy, native, body);

    internal void Begin(RaidNavigationContext context, Enemy actor, EnemyRigidbody stockBody, Rigidbody rb,
        EnemyNavMeshAgent stockNav, NavMeshAgent nav, RaidEnemyProfile local, RaidEnemyProfile pursuit,
        RaidFloor from, Vector3 start, Navigation.Plan plan, bool plannedForPlayer, bool aboard = false)
    {
        raid = context;
        enemy = actor;
        native = stockBody;
        body = rb;
        wrapper = stockNav;
        agent = nav;
        profile = local;
        pursuitProfile = pursuit;
        this.plannedForPlayer = plannedForPlayer;
        agentEnabled = agent.enabled;
        Floor = homeFloor = from;
        homeLocal = homeFloor.Local(start);
        OrientedCrossings = PhysicalCrossings = PortalCrossings = 0;
        lastProgressAt = Time.time;
        stockCheckAfter = 0;
        goalRevision = passageRevision = 0;
        reversePortal = null;
        reverseAfter = 0;
        rememberedTransitionUntil = 0f;
        rotaryCarryStep = double.NegativeInfinity;
        cabinDrive = aboard;
        standingRotaryRider = false;
        cabinTargetLocal = null;
        awaitingPassageReplan = false;
        // Enemy's AI feet and its grab body's pivot can be distinct objects.
        // Keep the authored height and orientation offset, while dropping any
        // temporary horizontal lag behind the stock follow target.
        var offset = Quaternion.Inverse(transform.rotation) * (body.position - start);
        bodyOffset = new Vector3(0, offset.y, 0);
        bodyRotation = Quaternion.Inverse(transform.rotation) * body.rotation;

        if (agent.isActiveAndEnabled && agent.isOnNavMesh) agent.ResetPath();
        agent.enabled = false;
        transform.position = start;
        if (!aboard) Save(plan);
    }

    internal bool Retains(PlayerAvatar avatar) => avatar && avatar == player && PlayerIntent;

    internal bool ContinueCabinRide(PlayerAvatar avatar)
    {
        if (!cabinTargetLocal.HasValue || !Retains(avatar) ||
            !RecentRotaryCarry(Time.fixedTimeAsDouble, rotaryCarryStep, Time.fixedDeltaTime) ||
            !NativeRaidEnemyGravity.HasAuthority(raid, enemy))
            return false;
        var cabin = NativeRaidEnemyCabin.For(raid);
        if (cabin == null || !cabin.ContainsDuringTurn(transform.position) ||
            !CoopPortalPursuit.TryFeet(raid, avatar, out var feet) || !cabin.Contains(feet))
            return false;
        // The confirmed feet are only a same-cabin check. The remembered aim
        // remains the last visible point in the rotor frame throughout the ride.
        requestedAt = Time.time;
        return true;
    }

    internal bool AcceptActiveRotaryPursuit(PlayerAvatar avatar)
    {
        // Called from an active stock chase callback. A variant can publish
        // its own known target after the rotor starts; the occluded-target
        // path never calls this and an existing aim is not replaced.
        if (!standingRotaryRider || cabinTargetLocal.HasValue || player && player != avatar ||
            !RecentRotaryCarry(Time.fixedTimeAsDouble, rotaryCarryStep, Time.fixedDeltaTime) ||
            !NativeRaidEnemyGravity.HasAuthority(raid, enemy) || !NativeRaidEnemyGravity.IsLivePlayer(avatar))
            return false;
        var cabin = NativeRaidEnemyCabin.For(raid);
        if (cabin == null || !cabin.ContainsDuringTurn(transform.position) ||
            !CoopPortalPursuit.TryFeet(raid, avatar, out var feet) || !cabin.Contains(feet))
            return false;
        RememberRotaryTarget(avatar, feet);
        return PlayerIntent;
    }

    internal static bool RecentRotaryCarry(double now, double carriedAt, float fixedStep) =>
        fixedStep > 0f && now >= carriedAt && now - carriedAt <= 2f * fixedStep;

    internal bool ContinueRememberedTransition(PlayerAvatar avatar)
    {
        float now = Time.time;
        if (!Retains(avatar) || !TransitionRouteAdvancing(transitionRoute, Reachable, awaitingPassageReplan,
                now - lastProgressAt) ||
            !NativeRaidEnemyGravity.HasAuthority(raid, enemy)) return false;

        if (!TransitionSightActive(now, ref rememberedTransitionUntil)) return false;
        requestedAt = now;
        return true;
    }

    internal static bool TransitionRouteAdvancing(bool transition, bool reachable, bool awaitingReplan, float sinceProgress) =>
        transition && (reachable || awaitingReplan) && sinceProgress <= ProgressGrace;

    internal static bool TransitionSightActive(float now, ref float until)
    {
        if (until == 0f) until = now + TransitionSightGrace;
        return now < until;
    }

    internal void ForgetPursuit()
    {
        if (ReferenceEquals(player, null)) return;
        player = null;
        cabinTargetLocal = null;
        requestedAt = float.NegativeInfinity;
        goalRevision++;
        buildAfter = 0;
    }

    internal void Request(RaidFloor targetFloor, Vector3 point, PlayerAvatar avatar, Vector3? targetInCabin = null)
    {
        var targetLocal = targetFloor.Local(point);
        if (goalFloor != targetFloor || player != avatar)
        {
            goalRevision++;
            // After a gravity change the old floor can lose sight immediately.
            // Build the new route on the next physics step while intent is live.
            buildAfter = 0;
        }
        else if ((targetLocal - goalLocal).sqrMagnitude > .45f * .45f)
            buildAfter = Mathf.Min(buildAfter, Time.time + PlanInterval);
        goalFloor = targetFloor;
        goalLocal = targetLocal;
        cabinTargetLocal = targetInCabin is Vector3 world ? NativeRaidEnemyCabin.For(raid)?.ToRotor(world) : null;
        RefreshIntent(avatar);
    }

    private void RefreshIntent(PlayerAvatar avatar)
    {
        player = avatar;
        requestedAt = Time.time;
        rememberedTransitionUntil = 0f;
        destinationState = enemy.CurrentState;
        destinationIntent = !avatar;
    }

    private bool LocalIntent => destinationIntent && enemy.CurrentState == destinationState;
    private bool HasIntent => PlayerIntent || LocalIntent;

    internal bool TryStandForRotaryCarry(NativeRaidEnemyCabin cabin)
    {
        var physicalFeet = body.position - transform.rotation * bodyOffset;
        bool continuing = standingRotaryRider &&
            RecentRotaryCarry(Time.fixedTimeAsDouble, rotaryCarryStep, Time.fixedDeltaTime);
        if (continuing)
        {
            standingRotaryFeet = transform.position;
            standingRotaryRider = OwnsFollow && (physicalFeet - standingRotaryFeet).sqrMagnitude <= .35f * .35f;
            return standingRotaryRider;
        }

        // The stock AI root can lead the physical feet on the approach.
        // Admit the actual body only where it stands on the departure deck.
        standingRotaryRider = OwnsFollow && NativeRaidEnemyGravity.HasStockGroundContact(enemy) &&
            cabin.TryStartOnDeck(physicalFeet, profile, out _, out standingRotaryFeet, departure: true) &&
            NativeRaidEnemyCabin.IsDepartureContact(
                Vector3.Dot(physicalFeet - standingRotaryFeet, cabin.Up),
                Vector3.Dot(body.linearVelocity, cabin.Up));
        return standingRotaryRider;
    }

    internal void RememberRotaryTarget(PlayerAvatar avatar, Vector3 feet)
    {
        // The stock AI picked this target. Once under way, retain its last aim
        // in rotor space instead of tracking a hidden player continuously.
        if (cabinTargetLocal.HasValue || player && player != avatar) return;
        Request(goalFloor ?? Floor, goalFloor != null ? FixedGoal : transform.position, avatar, feet);
    }

    internal bool CarryStandingRotaryRider(Vector3 pivot, Quaternion turn)
    {
        if (!standingRotaryRider) return false;
        ApplyStandingRotaryPose(CaptureRotaryRebase(pivot, turn));
        return true;
    }

    internal Pose CaptureRotaryRebase(Vector3 pivot, Quaternion turn) =>
        new Pose(pivot + turn * ((standingRotaryRider ? standingRotaryFeet : transform.position) - pivot),
            turn * transform.rotation);

    private void ApplyStandingRotaryPose(Pose root)
    {
        // The walking controller owns both pivots while supported. Carry the
        // pose once per turn step and consume its old world-frame momentum.
        // Falling, grabbed and stunned enemies keep the normal physics path.
        ApplyRebase(root);
        var position = root.position + root.rotation * bodyOffset;
        var rotation = root.rotation * bodyRotation;
        body.position = position;
        body.rotation = rotation;
        body.transform.SetPositionAndRotation(position, rotation);
        body.linearVelocity = Vector3.zero;
        body.angularVelocity = Vector3.zero;
        NotifyRotaryCarry();
    }

    internal void NotifyRotaryCarry()
    {
        double now = Time.fixedTimeAsDouble;
        if (cabinTargetLocal.HasValue)
        {
            if (!RecentRotaryCarry(now, rotaryCarryStep, Time.fixedDeltaTime)) rememberedTransitionUntil = 0f;
            transitionRoute = true;
            lastProgressAt = Time.time;
        }
        rotaryCarryStep = now;
        cabinDrive = true;
        // The old course stores positions on a fixed floor. Reacquire support
        // from the carried feet after the rotor leaves this physics step.
        AbandonPassage();
        corners = null;
        buildAfter = 0;
    }

    private void FixedUpdate()
    {
        Velocity = default;
        if (raid == null) return;
        if (!body || !native || !native.gravity || !wrapper || !agent || raid != CurrentRaid.Current ||
            !NativeRaidEnemyGravity.HasAuthority(raid, enemy))
        {
            End();
            return;
        }

        Vector3 pos = transform.position;
        if (rotaryCarryStep == Time.fixedTimeAsDouble)
        {
            CorrectGravity();
            return;
        }
        var physicalFeet = body.position - transform.rotation * bodyOffset;
        bool displaced = (physicalFeet - pos).sqrMagnitude >= .35f * .35f;
        if (!OwnsFollow || NativeRaidEnemyGravity.NavPaused(wrapper))
        {
            RestorePortalStops();
            if (!displaced) CorrectGravity();
            return;
        }

        float speed = Mathf.Clamp(agent.speed > .1f ? agent.speed : profile.Speed, .1f, 10f);
        if (StepRotaryLane(pos, physicalFeet, displaced, speed * Time.fixedDeltaTime))
        {
            CorrectGravity();
            Velocity = (transform.position - pos) / Time.fixedDeltaTime;
            if (Velocity.sqrMagnitude >= .04f) lastProgressAt = Time.time;
            return;
        }

        if (displaced && !RecoverDrift(physicalFeet))
        {
            RestorePortalStops();
            CorrectGravity();
            return;
        }

        if (passage == null && TryHandoff(out var stock))
        {
            if (TryReleaseToStock(stock, resume: true)) return;
        }

        bool pursuingPlayer = PlayerIntent;
        if (passage == null && ReplanDue(pursuingPlayer, Time.time))
            Replan(pursuingPlayer);
        Advance(speed * Time.fixedDeltaTime);
        CorrectGravity();
        Velocity = portalCrossedThisStep ? Vector3.zero : (transform.position - pos) / Time.fixedDeltaTime;
        portalCrossedThisStep = false;
        if (Velocity.sqrMagnitude >= .04f) lastProgressAt = Time.time;
    }

    private bool StepRotaryLane(Vector3 feet, Vector3 physicalFeet, bool displaced, float distance)
    {
        var cabin = NativeRaidEnemyCabin.For(raid);
        Vector3? boarding = PlayerIntent ? CabinTarget : null;
        if (!cabinDrive && (cabin == null || !cabin.Contains(feet) &&
            (!boarding.HasValue || !cabin.IsAtGate(feet, goalFloor))))
            return false;

        cabinDrive = true;
        AbandonPassage();
        corners = null;
        if (!displaced && cabin != null &&
            cabin.TryStep(raid, body, profile, feet, boarding, distance, out var step, out var landed) && Write(step))
        {
            if (landed != null) ReleaseRotaryLane(landed);
            return true;
        }

        // A collision can push the body clear of the lane. Verify real support
        // before allowing a regular path again, without pulling it through a wall.
        if ((cabin == null || !cabin.Contains(physicalFeet)) &&
            raid.TryGetFloor(physicalFeet, out var floor) && Vector3.Dot(floor.Up, Up) > .999f &&
            raid.Navigation.TryStand(floor, physicalFeet, profile, out var supported) &&
            LocalRecovery(physicalFeet, supported) &&
            raid.Navigation.BodyTravelFor(physicalFeet, supported, floor.Up, profile, body) &&
            Write(new Pose(supported, Heading(supported - physicalFeet, floor.Up))))
        {
            ReleaseRotaryLane(floor);
            return false;
        }
        return true;
    }

    private void ReleaseRotaryLane(RaidFloor landed)
    {
        Floor = landed;
        cabinDrive = false;
        standingRotaryRider = false;
        rotaryCarryStep = double.NegativeInfinity;
        buildAfter = 0f;
    }

    private bool RecoverDrift(Vector3 feet)
    {
        // Resume from live support after a grab, stun or collision moves the body.
        if (!raid.TryGetFloor(feet, out var floor) ||
            !raid.Navigation.TryStand(floor, feet, profile, out var supported) ||
            !LocalRecovery(feet, supported) ||
            !raid.Navigation.BodyTravelFor(feet, supported, floor.Up, profile, body)) return false;
        NativeRaidEnemyGravity.Align(transform, floor.Up);
        transform.position = supported;
        Floor = floor;
        AbandonPassage();
        corners = null;
        awaitingPassageReplan = false;
        buildAfter = 0;
        return true;
    }

    private static bool LocalRecovery(Vector3 feet, Vector3 supported) =>
        (supported - feet).sqrMagnitude <= .17f * .17f;

    private void CorrectGravity()
    {
        if (!OwnsGravity) return;
        Vector3 gravity = Physics.gravity;
        Vector3 correction = -Up * gravity.magnitude - gravity;
        if (correction.sqrMagnitude > .00001f) body.AddForce(correction, ForceMode.Acceleration);
    }

    private bool ReplanDue(bool pursuingPlayer, float now) =>
        plannedForPlayer != pursuingPlayer || now >= buildAfter;

    private RaidEnemyProfile RouteProfile(bool pursuingPlayer) => pursuingPlayer ? pursuitProfile : profile;

    private void Replan(bool pursuingPlayer)
    {
        awaitingPassageReplan = false;
        plannedForPlayer = pursuingPlayer;
        buildAfter = Time.time + PlanInterval;
        corners = null;
        var nav = raid.Navigation;
        var routeProfile = RouteProfile(pursuingPlayer);
        bool intent = pursuingPlayer || LocalIntent;
        var goal = intent ? FixedGoal : homeFloor.World(homeLocal);
        var target = intent ? goalFloor : homeFloor;
        bool hasGoal = pursuingPlayer ? nav.TryProjectChaseGoal(target, goal, routeProfile, out var supported)
            : nav.TryProjectPursuitGoal(target, goal, routeProfile, out supported);
        if (hasGoal &&
            nav.TryPlan(Floor, transform.position, target, supported, routeProfile,
                Time.time < reverseAfter ? reversePortal : null, out var plan, body))
            Save(plan);
    }

    private void Save(Navigation.Plan plan)
    {
        edge = plan.Edge;
        transitionRoute = plan.NeedsLocalMotor;
        corners = Array.ConvertAll(plan.Corners, Floor.Local);
        index = 0;
        buildAfter = Time.time + PlanInterval;
    }

    private void Advance(float distance)
    {
        if (passage != null)
        {
            Traverse(distance);
            return;
        }
        if (corners == null) return;
        var nav = raid.Navigation;
        while (index < corners.Length && distance > 0)
        {
            Vector3 position = transform.position;
            Vector3 corner = Floor.World(corners[index]);
            if (Vector3.Distance(position, corner) <= AtPoint)
            {
                index++;
                continue;
            }
            var next = Vector3.MoveTowards(position, corner, Mathf.Min(distance, PositionStep));
            if (!nav.TryStand(Floor, next, profile, out var supported) ||
                !nav.BodyTravelFor(position, supported, Floor.Up, profile, body) ||
                !Write(new Pose(supported, Heading(supported - position, Floor.Up))))
                return;
            float progress = Vector3.Distance(position, supported);
            if (progress < .001f) return;
            distance -= progress;
        }
        if (index < corners.Length || edge == null) return;

        if (nav.TryTransition(edge, RouteProfile(PlayerIntent), out var approach, out var landing, out stairCourse, body) &&
            Vector3.Distance(transform.position, approach) <= AtPoint)
        {
            passage = edge;
            passageRevision = goalRevision;
            index = 0;
            passageLanding = passage.To.Local(landing);
            if (passage.Kind == RaidRouteKind.Portal)
            {
                portalApproach = passage.From.Local(approach);
                throughPortal = false;
            }
        }
        corners = null;
    }

    private void Traverse(float distance)
    {
        var nav = raid.Navigation;
        if (passage.Kind == RaidRouteKind.Portal)
        {
            TraversePortal(distance);
            return;
        }
        if (passage.Kind == RaidRouteKind.PhysicalPassage)
        {
            var position = transform.position;
            var landing = passage.To.World(passageLanding);
            var next = Vector3.MoveTowards(position, landing, Mathf.Min(distance, PositionStep));
            if (!nav.PhysicalIsClearFor(passage, position, next, profile, body) ||
                !Write(new Pose(next, Heading(next - position, Floor.Up)))) return;
            if (Vector3.Distance(next, landing) > AtPoint) return;
            PhysicalCrossings++;
        }
        else
        {
            var deck = passage.Deck;
            int count = stairCourse?.Length ?? deck.Count;
            while (index < count && distance > 0)
            {
                var position = transform.position;
                var target = stairCourse != null ?
                    new Pose(deck.World(stairCourse[index]), transform.rotation) : deck.World(index);
                float remaining = Vector3.Distance(position, target.position);
                float travel = Mathf.Min(distance, PositionStep, remaining);
                float amount = remaining > .001f ? travel / remaining : 1f;
                Vector3 point = Vector3.Lerp(position, target.position, amount);
                var next = new Pose(point, stairCourse != null ? Heading(point - position, Floor.Up) :
                    Quaternion.Slerp(transform.rotation, target.rotation, amount));
                bool clear = stairCourse != null ? nav.StairTravel(deck, position, point, Floor.Up, profile) :
                    nav.DeckIsClearFor(deck, next, profile, body);
                if (!clear || !Write(next)) return;
                distance -= travel;
                if (amount >= 1f) index++;
            }
            if (index < count) return;
            if (passage.Kind == RaidRouteKind.OrientedDeck) OrientedCrossings++;
        }

        FinishPassage(passage.To);
    }

    private bool portalCrossedThisStep;

    private enum PortalStep { Enter, Retreat, Land }

    private PortalStep NextPortalStep(bool pursuingPlayer)
    {
        if (throughPortal) return PortalStep.Land;
        return pursuingPlayer && passageRevision == goalRevision ? PortalStep.Enter : PortalStep.Retreat;
    }

    private void TraversePortal(float distance)
    {
        var nav = raid.Navigation;
        var position = transform.position;
        var step = NextPortalStep(PlayerIntent);
        if (step == PortalStep.Land)
        {
            if (!PreparePortalStops()) return;
            Vector3 landing = passage.To.World(passageLanding);
            if (StepPortalLeg(position, landing, distance, passage.To.Up)) FinishPassage(passage.To);
            return;
        }
        if (step == PortalStep.Retreat)
        {
            if (!PreparePortalStops()) return;
            Vector3 approach = passage.From.World(portalApproach);
            if (StepPortalLeg(position, approach, distance, passage.From.Up)) FinishPassage(passage.From);
            return;
        }
        if (!nav.TryPortalTraversal(passage, pursuitProfile, body, out var course))
        {
            RestorePortalStops();
            return;
        }
        if (!PreparePortalStops() || !StepPortalLeg(position, course.Entry, distance, passage.From.Up)) return;

        var source = new Pose(transform.position, transform.rotation);
        if (!nav.TryPortalArrival(passage, course, source, pursuitProfile, body, out var arrival) ||
            !Unoccupied(new Pose(course.Landing, arrival.rotation)) || !Write(arrival)) return;
        Floor = passage.To;
        throughPortal = portalCrossedThisStep = true;
        passageLanding = passage.To.Local(course.Landing);
        reversePortal = passage.Reverse;
        reverseAfter = Time.time + .60f;
        PortalCrossings++;
        lastProgressAt = Time.time;
        NativeRaidEnemyGravity.PublishPortal(raid, enemy, body, passage, arrival);
    }

    private bool StepPortalLeg(Vector3 from, Vector3 to, float distance, Vector3 up)
    {
        if ((from - to).sqrMagnitude <= .000001f) return true;
        Vector3 next = Vector3.MoveTowards(from, to, Mathf.Min(distance, PositionStep));
        return raid.Navigation.BodyTravelFor(from, next, up, profile, body) &&
            Write(new Pose(next, Heading(next - from, up))) && next == to;
    }

    private void AbandonPassage()
    {
        RestorePortalStops();
        passage = null;
        throughPortal = false;
        stairCourse = null;
    }

    private void FinishPassage(RaidFloor landing)
    {
        Floor = landing;
        AbandonPassage();
        // Update can inspect the target before the next FixedUpdate builds
        // the course from this landing. Preserve the current sight budget.
        awaitingPassageReplan = true;
        buildAfter = 0;
    }

    private bool PreparePortalStops()
    {
        if (!SemiFunc.IsMultiplayer())
        {
            RestorePortalStops();
            return true;
        }
        var portal = passage is { Kind: RaidRouteKind.Portal } && CoopPortalPursuit.IsHostRaid(raid)
            ? CoopPortalPursuit.FindWalkingPortal(raid, passage) : null;
        if (portal == null || !TryStop(portal.Entrance, out var entry) || !TryStop(portal.Exit, out var exit))
        {
            RestorePortalStops();
            return false;
        }
        if (portalStopEdge == passage && portalEntryStop == entry && portalExitStop == exit) return true;

        RestorePortalStops();
        // The co-op stop also collides with enemies. Only this body may pass
        // while the local motor verifies the portal course and its landing.
        foreach (var shape in body.GetComponentsInChildren<Collider>())
        {
            if (!shape.enabled || shape.isTrigger || shape.attachedRigidbody != body) continue;
            Ignore(shape, entry);
            Ignore(shape, exit);
        }
        portalStopEdge = passage;
        portalEntryStop = entry;
        portalExitStop = exit;
        return true;

        static bool TryStop(Transform frame, out Collider stop)
        {
            var contact = frame.GetComponentInChildren<CoopPortalStopContact>();
            stop = contact ? contact.GetComponent<Collider>() : null;
            return stop && stop.enabled && stop.gameObject.activeInHierarchy && CoopPortalStopContact.IsStop(stop);
        }

        void Ignore(Collider shape, Collider stop)
        {
            if (Physics.GetIgnoreCollision(shape, stop)) return;
            Physics.IgnoreCollision(shape, stop);
            portalStopPairs.Add((shape, stop));
        }
    }

    private void RestorePortalStops()
    {
        foreach (var (shape, stop) in portalStopPairs)
            if (shape && stop && shape.enabled && shape.gameObject.activeInHierarchy)
                Physics.IgnoreCollision(shape, stop, false);
        portalStopPairs.Clear();
        portalStopEdge = null;
        portalEntryStop = portalExitStop = null;
    }

    private Quaternion Heading(Vector3 delta, Vector3 up)
    {
        var forward = Vector3.ProjectOnPlane(delta, up);
        return forward.sqrMagnitude > .000001f ? Quaternion.LookRotation(forward, up) : transform.rotation;
    }

    private bool Write(Pose pose)
    {
        if (!OwnsFollow || !Unoccupied(pose)) return false;
        transform.SetPositionAndRotation(pose.position, pose.rotation);
        body.position = pose.position + pose.rotation * bodyOffset;
        body.rotation = pose.rotation * bodyRotation;
        body.linearVelocity = Vector3.zero;
        body.angularVelocity = Vector3.zero;
        return true;
    }

    private bool Unoccupied(Pose pose)
    {
        Vector3 lower = pose.position + pose.up * (profile.Radius + RaidGeometry.Skin);
        Vector3 upper = pose.position + pose.up * (profile.Height - profile.Radius + RaidGeometry.Skin);
        int count = Physics.OverlapCapsuleNonAlloc(lower, upper, profile.Radius, occupied, ActorLayers,
            QueryTriggerInteraction.Ignore);
        bool blocked = count == occupied.Length;
        var parent = body.transform.parent;
        for (int i = 0; i < count && !blocked; i++)
        {
            var hit = occupied[i];
            blocked = hit && hit.attachedRigidbody != body && !hit.transform.IsChildOf(transform) &&
                (!parent || !hit.transform.IsChildOf(parent));
        }
        Array.Clear(occupied, 0, count);
        return !blocked;
    }

    private bool CanHandoff(out Vector3 stock)
    {
        stock = default;
        return agent && body && StockPortalPursuit.WorldUp(Floor) && Vector3.Dot(Up, Vector3.up) > .9999f &&
            StockPortalPursuit.TryNativePoint(transform.position, agent.agentTypeID, agent.areaMask & 1, out stock) &&
            raid.Navigation.TryStand(Floor, stock, profile, out var supported) &&
            raid.Navigation.BodyClearFor(supported, Vector3.up, profile, body);
    }

    private bool TryHandoff(out Vector3 source)
    {
        if (!HasIntent) return CanHandoff(out source);
        source = default;
        if (cabinTargetLocal.HasValue || !StockPortalPursuit.WorldUp(goalFloor) || Time.time < stockCheckAfter) return false;
        stockCheckAfter = Time.time + PlanInterval;
        return CanHandoff(out source) && NativeRaidEnemyGravity.StockPathContinues(agent, source, Goal);
    }

    internal void End()
    {
        if (raid == null) return;
        if (!CanHandoff(out var stock) || !TryReleaseToStock(stock, resume: false)) ClearLease();
    }

    private bool TryReleaseToStock(Vector3 supported, bool resume)
    {
        if (!agent || !agentEnabled) return false;
        var pose = new Pose(transform.position, transform.rotation);
        agent.enabled = true;
        if (!agent.isOnNavMesh || !NativeRaidEnemyGravity.TryStockFeet(agent, out var feet) ||
            (feet - supported).sqrMagnitude > .15f * .15f)
        {
            agent.enabled = false;
            transform.SetPositionAndRotation(pose.position, pose.rotation);
            return false;
        }
        if (resume && HasIntent) wrapper.SetDestination(Goal);
        ClearLease();
        return true;
    }

    private void ClearLease()
    {
        AbandonPassage();
        NativeRaidEnemyGravity.Remove(wrapper, body, this);
        raid = null;
        goalFloor = null;
        player = null;
        destinationIntent = false;
        corners = null;
        edge = null;
        reversePortal = null;
        transitionRoute = false;
        awaitingPassageReplan = false;
        rememberedTransitionUntil = 0f;
        cabinDrive = false;
        standingRotaryRider = false;
        cabinTargetLocal = null;
        Velocity = default;
    }

    private void OnDisable() => End();
    private void OnDestroy() => End();

    internal Pose CaptureRebase(Vector3 source, Vector3 destination, Quaternion turn) =>
        new Pose(destination + turn * (transform.position - source), turn * transform.rotation);

    internal void ApplyRebase(Pose pose) => transform.SetPositionAndRotation(pose.position, pose.rotation);

    internal void ApplySoloRotaryCarry(Pose root)
    {
        if (raid == null || !body) return;
        if (standingRotaryRider)
        {
            ApplyStandingRotaryPose(root);
            return;
        }
        // The cabin has already transported the rigidbody. Setting the AI root
        // must not transport a child rigidbody again.
        var position = body.position;
        var rotation = body.rotation;
        var velocity = body.linearVelocity;
        var spin = body.angularVelocity;
        bool asleep = body.IsSleeping();
        ApplyRebase(root);
        body.position = position;
        body.rotation = rotation;
        body.transform.SetPositionAndRotation(position, rotation);
        body.linearVelocity = velocity;
        body.angularVelocity = spin;
        if (asleep) body.Sleep();
        NotifyRotaryCarry();
    }
}
