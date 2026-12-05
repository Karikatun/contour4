using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using Contour4.NativeRaid.Runtime;
using Contour4.Procedural.Navigation;
using HarmonyLib;
using Photon.Pun;
using UnityEngine;
using UnityEngine.AI;
using CurrentRaid = Contour4.NativeRaid.Runtime.RaidNavigation;
using Navigation = Contour4.Procedural.Navigation.RaidNavigation;

namespace Contour4.NativeRaid.Enemies;

internal static class NativeRaidEnemyGravity
{
    private static readonly AccessTools.FieldRef<Enemy, EnemyParent> Parent =
        AccessTools.FieldRefAccess<Enemy, EnemyParent>("EnemyParent");
    private static readonly AccessTools.FieldRef<EnemyParent, bool> Spawned =
        AccessTools.FieldRefAccess<EnemyParent, bool>("Spawned");
    private static readonly AccessTools.FieldRef<Enemy, bool> Master =
        AccessTools.FieldRefAccess<Enemy, bool>("MasterClient");
    private static readonly AccessTools.FieldRef<Enemy, int> TargetView =
        AccessTools.FieldRefAccess<Enemy, int>("TargetPlayerViewID");
    private static readonly AccessTools.FieldRef<Enemy, EnemyHealth> Health =
        AccessTools.FieldRefAccess<Enemy, EnemyHealth>("Health");
    private static readonly AccessTools.FieldRef<EnemyHealth, bool> Dead =
        AccessTools.FieldRefAccess<EnemyHealth, bool>("dead");
    private static readonly AccessTools.FieldRef<Enemy, EnemyJump> Jump =
        AccessTools.FieldRefAccess<Enemy, EnemyJump>("Jump");
    private static readonly AccessTools.FieldRef<EnemyJump, bool> Jumping =
        AccessTools.FieldRefAccess<EnemyJump, bool>("jumping");
    private static readonly AccessTools.FieldRef<Enemy, EnemyGrounded> GroundedSensor =
        AccessTools.FieldRefAccess<Enemy, EnemyGrounded>("Grounded");
    private static readonly AccessTools.FieldRef<EnemyGrounded, bool> Grounded =
        AccessTools.FieldRefAccess<EnemyGrounded, bool>("grounded");

    internal static bool HasStockGroundContact(Enemy enemy)
    {
        var sensor = GroundedSensor(enemy);
        return sensor && Grounded(sensor);
    }

    private static readonly AccessTools.FieldRef<PlayerAvatar, bool> PlayerDisabled =
        AccessTools.FieldRefAccess<PlayerAvatar, bool>("isDisabled");
    private static readonly AccessTools.FieldRef<EnemyRigidbody, PhotonView> BodyView =
        AccessTools.FieldRefAccess<EnemyRigidbody, PhotonView>("photonView");
    private static readonly AccessTools.FieldRef<EnemyRigidbody, float> FreezeFollow =
        AccessTools.FieldRefAccess<EnemyRigidbody, float>("deactivateFollowTargetPhysicsTimer");
    private static readonly AccessTools.FieldRef<EnemyRigidbody, float> StopFollowing =
        AccessTools.FieldRefAccess<EnemyRigidbody, float>("disableFollowPositionTimer");
    private static readonly AccessTools.FieldRef<EnemyNavMeshAgent, Vector3> AgentVelocity =
        AccessTools.FieldRefAccess<EnemyNavMeshAgent, Vector3>("AgentVelocity");
    private static readonly AccessTools.FieldRef<EnemyNavMeshAgent, float> StopTimer =
        AccessTools.FieldRefAccess<EnemyNavMeshAgent, float>("StopTimer");
    private static readonly AccessTools.FieldRef<EnemyNavMeshAgent, float> DisableTimer =
        AccessTools.FieldRefAccess<EnemyNavMeshAgent, float>("DisableTimer");
    private static readonly AccessTools.FieldRef<EnemyNavMeshAgent, float> OverrideTimer =
        AccessTools.FieldRefAccess<EnemyNavMeshAgent, float>("OverrideTimer");
    private static readonly AccessTools.FieldRef<EnemyNavMeshAgent, float> DefaultSpeed =
        AccessTools.FieldRefAccess<EnemyNavMeshAgent, float>("DefaultSpeed");
    private static readonly AccessTools.FieldRef<EnemyNavMeshAgent, float> DefaultAcceleration =
        AccessTools.FieldRefAccess<EnemyNavMeshAgent, float>("DefaultAcceleration");

    private static readonly AccessTools.FieldRef<EnemyUpscream, Enemy> UpscreamEnemy =
        AccessTools.FieldRefAccess<EnemyUpscream, Enemy>("enemy");
    private static readonly AccessTools.FieldRef<EnemyUpscream, PlayerAvatar> UpscreamTarget =
        AccessTools.FieldRefAccess<EnemyUpscream, PlayerAvatar>("targetPlayer");
    private static readonly AccessTools.FieldRef<EnemyUpscream, float> UpscreamTimer =
        AccessTools.FieldRefAccess<EnemyUpscream, float>("stateTimer");
    private static readonly AccessTools.FieldRef<EnemyDuck, PlayerAvatar> DuckTarget =
        AccessTools.FieldRefAccess<EnemyDuck, PlayerAvatar>("playerTarget");
    private static readonly AccessTools.FieldRef<EnemyShadow, Enemy> ShadowEnemy =
        AccessTools.FieldRefAccess<EnemyShadow, Enemy>("enemy");
    private static readonly AccessTools.FieldRef<EnemyShadow, PlayerAvatar> ShadowTarget =
        AccessTools.FieldRefAccess<EnemyShadow, PlayerAvatar>("playerTarget");
    private static readonly AccessTools.FieldRef<EnemyGnomeDirector, PlayerAvatar> GnomeTarget =
        AccessTools.FieldRefAccess<EnemyGnomeDirector, PlayerAvatar>("playerTarget");
    private static readonly AccessTools.FieldRef<EnemyHidden, PlayerAvatar> HiddenTarget =
        AccessTools.FieldRefAccess<EnemyHidden, PlayerAvatar>("playerTarget");

    private static readonly Dictionary<EnemyNavMeshAgent, NativeRaidEnemyMotor> NavigationOwners = new();
    private static readonly Dictionary<Rigidbody, NativeRaidEnemyMotor> BodyOwners = new();
    private static readonly Dictionary<EnemyNavMeshAgent, (RaidFloor From, RaidFloor To, bool Portals, float Until)> PlanRetries = new();

    internal static void Install(Harmony harmony)
    {
        Patch(typeof(EnemyUpscream), "StateGoToPlayer", prefix: nameof(UpscreamStep));
        Patch(typeof(EnemyDuck), "StateGoToPlayer", prefix: nameof(DuckStep));
        Patch(typeof(EnemyShadow), "StateFollow", prefix: nameof(ShadowStep));
        Patch(typeof(EnemyGnome), "StateAttackMove", prefix: nameof(GnomeStep));
        Patch(typeof(EnemyHidden), "StatePlayerGoTo", prefix: nameof(HiddenStep));
        Patch(typeof(EnemyNavMeshAgent), nameof(EnemyNavMeshAgent.SetDestination), prefix: nameof(SetDestination));
        Patch(typeof(EnemyNavMeshAgent), nameof(EnemyNavMeshAgent.GetDestination), prefix: nameof(StockDestination));
        Patch(typeof(EnemyNavMeshAgent), nameof(EnemyNavMeshAgent.HasPath), prefix: nameof(StockHasPath));
        Patch(typeof(EnemyNavMeshAgent), "Update", prefix: nameof(StockAgentUpdate));
        Patch(typeof(EnemyNavMeshAgent), nameof(EnemyNavMeshAgent.Enable), prefix: nameof(StockEnable));
        Patch(typeof(EnemyNavMeshAgent), nameof(EnemyNavMeshAgent.Stop), prefix: nameof(StockStop));
        Patch(typeof(EnemyNavMeshAgent), nameof(EnemyNavMeshAgent.Warp), prefix: nameof(StockWarp));
        Patch(typeof(EnemyRigidbody), "FixedUpdate", postfix: nameof(BodyGravity), transpiler: nameof(BodyCode));
        Patch(typeof(EnemyGrounded), "GroundedSweep", transpiler: nameof(GroundingCode));
        Patch(typeof(Enemy), "Update", postfix: nameof(ReplicaUpdate));
        Patch(typeof(EnemyHeadController), "Update", postfix: nameof(HeadAim));

        void Patch(Type type, string method, string prefix = null, string postfix = null, string transpiler = null) =>
            harmony.Patch(AccessTools.DeclaredMethod(type, method), Hook(prefix), Hook(postfix), Hook(transpiler));

        HarmonyMethod Hook(string name) => name == null ? null : new HarmonyMethod(typeof(NativeRaidEnemyGravity), name);
    }

    internal static void Clear()
    {
        foreach (var motor in NavigationOwners.Values.ToArray())
            if (motor) motor.End();
        NavigationOwners.Clear();
        BodyOwners.Clear();
        PlanRetries.Clear();
        NativeRaidEnemyCabin.Clear();
    }

    internal static bool HasAuthority(RaidNavigationContext raid, Enemy enemy)
    {
        if (!enemy || !enemy.isActiveAndEnabled || enemy.CurrentState == EnemyState.Despawn ||
            !CoopPortalPursuit.IsAuthoritativeRaid(raid) || !Master(enemy) ||
            enemy.gameObject.scene != raid.Navigation.gameObject.scene)
            return false;
        var parent = Parent(enemy);
        var health = Health(enemy);
        var view = enemy.photonView;
        return parent && Spawned(parent) && (!health || !Dead(health)) &&
            (!SemiFunc.IsMultiplayer() || view && view.IsMine && view.ViewID > 0 && PhotonView.Find(view.ViewID) == view);
    }

    internal static bool CanMove(Enemy enemy, EnemyRigidbody native, Rigidbody body)
    {
        if (!enemy || !native || !body) return false;
        var view = BodyView(native);
        var jump = Jump(enemy);
        return (!SemiFunc.IsMultiplayer() || view && view.IsMine) && !body.isKinematic && native.followTarget &&
            !NativeMobiusPursuit.Grabbed(native) && !enemy.IsStunned() && enemy.FreezeTimer <= 0 &&
            FreezeFollow(native) <= 0 && StopFollowing(native) <= 0 && (!jump || !Jumping(jump));
    }

    // These controllers have their own support or airborne movement. Duck's
    // transformed pursuit also disables its native gravity and uses flight.
    private static bool GroundTraveller(Enemy enemy) =>
        !enemy.GetComponent<EnemyCeilingEye>() && !enemy.GetComponent<EnemyFloater>() &&
        !enemy.GetComponent<EnemySlowMouth>() && !enemy.GetComponent<EnemyBeamer>();

    internal static bool CanSeePortals(Enemy enemy) =>
        enemy.GetComponent<EnemySlowMouth>() || GroundTraveller(enemy) && NativeMobiusPursuit.Body(enemy);

    internal static bool IsLivePlayer(PlayerAvatar player) => CoopMotion.CanUseAvatar(player) && !PlayerDisabled(player);

    private static bool TryGoal(RaidNavigationContext raid, PlayerAvatar player, out RaidFloor floor, out Vector3 feet,
        out Vector3? cabinTarget)
    {
        floor = null;
        feet = default;
        cabinTarget = null;
        if (!IsLivePlayer(player) || !CoopPortalPursuit.TryFeet(raid, player, out feet)) return false;
        var cabin = NativeRaidEnemyCabin.For(raid);
        if (cabin == null || !cabin.Contains(feet)) return raid.TryGetFloor(feet, out floor);
        if (!cabin.TryGate(feet, out floor, out var gate)) return false;
        cabinTarget = feet;
        feet = gate;
        return true;
    }

    internal static bool CommonChase(Enemy enemy, EnemyStateChase state)
    {
        var player = NativeMobiusPursuit.Target(enemy);
        var current = Motor(enemy);
        if (!player || SemiFunc.IsMultiplayer() && (!player.photonView || player.photonView.ViewID != TargetView(enemy)))
        {
            current?.ForgetPursuit();
            return false;
        }
        if (state.VisionTimer <= 0f)
        {
            // A deck or portal can occlude the same target before the motor reaches the far support.
            // Continue the last observed route while the transition is advancing. Do not track new
            // target positions once the stock sight timer has expired.
            if (current && (current.ContinueCabinRide(player) || current.ContinueRememberedTransition(player)))
            {
                state.ChasePosition = current.Goal;
                state.ChaseCanReach = current.ChaseReachable;
                return true;
            }
            current?.ForgetPursuit();
            return false;
        }
        if (!Pursue(enemy, player, state.Speed, out var motor))
            return false;

        state.ChasePosition = motor.Goal;
        state.ChaseCanReach = motor.ChaseReachable;
        return true;
    }

    private static void UpscreamStep(EnemyUpscream __instance)
    {
        if (Pursue(UpscreamEnemy(__instance), UpscreamTarget(__instance), 5f, out var motor) &&
            (motor.Progressing || motor.RidingWithTarget))
        {
            // The stock two-second wait counts down during movement, even though
            // a fold can hide the same target for longer. Keep a short window
            // while a supported course advances. A stalled or lost goal still expires.
            UpscreamTimer(__instance) = Mathf.Max(UpscreamTimer(__instance), .25f);
        }
    }
    private static void DuckStep(EnemyDuck __instance) =>
        Pursue(__instance.enemy, DuckTarget(__instance), 0, out _);
    private static void ShadowStep(EnemyShadow __instance) =>
        Pursue(ShadowEnemy(__instance), ShadowTarget(__instance), 0, out _);
    private static void GnomeStep(EnemyGnome __instance)
    {
        var director = EnemyGnomeDirector.instance;
        if (director && director.currentState == EnemyGnomeDirector.State.AttackPlayer)
            Pursue(__instance.enemy, GnomeTarget(director), 0, out _);
    }
    private static void HiddenStep(EnemyHidden __instance) =>
        Pursue(__instance.enemy, HiddenTarget(__instance), 0, out _);

    private static bool Pursue(Enemy enemy, PlayerAvatar player, float speed, out NativeRaidEnemyMotor motor)
    {
        motor = null;
        var raid = CurrentRaid.Current;
        if (!HasAuthority(raid, enemy)) return false;
        var nav = NativeMobiusPursuit.Nav(enemy);
        if (!nav) return false;
        NavigationOwners.TryGetValue(nav, out motor);
        if (!TryGoal(raid, player, out var floor, out var destination, out var cabinTarget))
        {
            if (motor && (motor.ContinueCabinRide(player) || motor.AcceptActiveRotaryPursuit(player) ||
                motor.Retains(player))) return true;
            if (motor) motor.ForgetPursuit();
            return false;
        }
        if (!motor && !TryLease(raid, enemy, nav, floor, destination, speed, out motor, boarding: cabinTarget.HasValue))
            return false;
        motor.Request(floor, destination, player, cabinTarget);
        return true;
    }

    private static void SetDestination(EnemyNavMeshAgent __instance, Vector3 __0)
    {
        var raid = CurrentRaid.Current;
        if (raid == null || !CoopPortalPursuit.IsAuthoritativeRaid(raid)) return;
        if (NavigationOwners.TryGetValue(__instance, out var motor))
        {
            if (motor.AcceptsStockDestination && raid.TryGetFloor(__0, out var floor))
                motor.Request(floor, __0, null);
            return;
        }

        if (!__instance.TryGetComponent<Enemy>(out var enemy) ||
            enemy.CurrentState is not (EnemyState.Roaming or EnemyState.Investigate or EnemyState.Chase) ||
            !raid.TryGetFloor(__0, out var targetFloor))
            return;
        if (TryLease(raid, enemy, __instance, targetFloor, __0, 0f, out motor, walksPortals: false))
            motor.Request(targetFloor, __0, null);
    }

    private static bool TryLease(RaidNavigationContext raid, Enemy enemy, EnemyNavMeshAgent wrapper,
        RaidFloor to, Vector3 target, float speed, out NativeRaidEnemyMotor motor, bool walksPortals = true, bool boarding = false,
        bool rotaryDeparture = false)
    {
        motor = null;
        if (!HasAuthority(raid, enemy) || !GroundTraveller(enemy) ||
            enemy.GetComponent<NativeMobiusMotor>() is { Leased: true })
            return false;
        var native = NativeMobiusPursuit.Body(enemy);
        var rb = native ? NativeMobiusPursuit.BodyRb(native) : null;
        var agent = NativeMobiusPursuit.Agent(wrapper);
        if (!agent || (agent.areaMask & 1) == 0 ||
            !native || !native.gravity || !CanMove(enemy, native, rb) || StopTimer(wrapper) > 0 || DisableTimer(wrapper) > 0)
            return false;
        bool headman = enemy.GetComponent<EnemyHeadController>();
        float radius = headman ? StockPortalPursuit.Radius : Mathf.Max(.15f, agent.radius);
        float height = headman ? StockPortalPursuit.Height : Mathf.Max(agent.height, radius * 2.01f);
        float walkSpeed = Mathf.Clamp(speed > 0 ? speed : agent.speed, .1f, 10f);
        RaidEnemyProfile Profile(bool portals) => new(radius, height, height * .7f, walkSpeed,
            25f, 360f, 1f, portals, true, .35f);
        var localProfile = Profile(false);
        var pursuitProfile = Profile(true);
        var profile = walksPortals ? pursuitProfile : localProfile;

        var navigation = raid.Navigation;
        // Native agents can put the AI pivot below their polygon through baseOffset.
        // Keep using that genuine stock polygon outside the moving deck.
        RaidFloor from = null;
        Vector3 start = default;
        Navigation.Plan plan = default;
        var cabin = NativeRaidEnemyCabin.For(raid);
        Vector3 feet = enemy.transform.position;
        if (rotaryDeparture)
        {
            if (cabin == null || !HasStockGroundContact(enemy) || !cabin.Contains(rb.worldCenterOfMass))
                return false;
            // Use the physical footprint rather than the forward stock AI
            // root, retaining its calibrated foot height in the dock frame.
            Vector3 up = cabin.Up;
            feet = rb.position - up * Vector3.Dot(rb.position - feet, up);
        }
        bool aboard = cabin != null && cabin.Contains(feet);
        if (aboard)
        {
            if (!cabin.TryStartOnDeck(feet, profile, out from, out start, rotaryDeparture) ||
                !navigation.BodyTravelFor(feet, start, from.Up, profile, rb))
                return false;
        }
        else
        {
            if (rotaryDeparture) return false;
            bool stockStart = TryStockFeet(agent, out var nativeFeet) &&
                raid.TryGetFloor(nativeFeet, out from) && StockPortalPursuit.WorldUp(from) &&
                Vector3.ProjectOnPlane(rb.position - nativeFeet, Vector3.up).sqrMagnitude <= .30f * .30f;
            if (!stockStart && !TryFieldFeet(raid, enemy, native, rb, out from, out nativeFeet))
                return false;
            bool preferStock = stockStart && !boarding && StockPortalPursuit.WorldUp(to);
            if (preferStock && from == to) return false;
            if (PlanRetries.TryGetValue(wrapper, out var retry) && retry.From == from && retry.To == to &&
                retry.Portals == walksPortals && Time.time < retry.Until)
                return false;
            PlanRetries[wrapper] = (from, to, walksPortals, Time.time + .28f);
            Vector3 lateral = Vector3.ProjectOnPlane(rb.position - nativeFeet, from.Up);
            if (lateral.sqrMagnitude > .30f * .30f)
            {
                if (!HasStockGroundContact(enemy) || lateral.sqrMagnitude > .75f * .75f) return false;
                nativeFeet += lateral;
            }
            bool hasGoal = walksPortals
                ? navigation.TryProjectChaseGoal(to, target, profile, out var goal)
                : navigation.TryProjectPursuitGoal(to, target, profile, out goal);
            if (!navigation.TryStand(from, nativeFeet, profile, out start) ||
                !navigation.BodyTravelFor(nativeFeet, start, from.Up, profile, rb) ||
                !navigation.BodyClearFor(start, from.Up, profile, rb) ||
                !hasGoal ||
                preferStock && StockPathContinues(agent, nativeFeet, goal) ||
                !navigation.TryPlan(from, start, to, goal, profile, null, out plan, rb) ||
                preferStock && !plan.NeedsLocalMotor)
                return false;
        }
        if (Vector3.ProjectOnPlane(rb.position - start, from.Up).sqrMagnitude > .30f * .30f) return false;

        motor = enemy.GetComponent<NativeRaidEnemyMotor>();
        if (!motor) motor = enemy.gameObject.AddComponent<NativeRaidEnemyMotor>();
        motor.Begin(raid, enemy, native, rb, wrapper, agent, localProfile, pursuitProfile, from, start, plan, walksPortals, aboard);
        NavigationOwners.Add(wrapper, motor);
        BodyOwners.Add(rb, motor);
        PlanRetries.Remove(wrapper);
        return true;
    }

    private static bool TryFieldFeet(RaidNavigationContext raid, Enemy enemy, EnemyRigidbody native, Rigidbody body,
        out RaidFloor floor, out Vector3 feet)
    {
        feet = enemy.transform.position;
        floor = null;
        return TryFieldUp(raid, native, body, out var up) &&
            (Vector3.Dot(up, Vector3.up) < .9999f || HasStockGroundContact(enemy)) &&
            raid.TryGetFloor(feet, out floor) && Vector3.Dot(up, floor.Up) > .999f;
    }

    internal static bool StockPathContinues(NavMeshAgent agent, Vector3 source, Vector3 goal)
    {
        int walkable = agent.areaMask & 1;
        return walkable != 0 && StockPortalPursuit.TryNativePoint(goal, agent.agentTypeID, walkable, out var landing) &&
            StockPortalPursuit.TryNativePath(source, landing, agent.agentTypeID, walkable, out _);
    }

    internal static bool TryStockFeet(NavMeshAgent agent, out Vector3 feet)
    {
        feet = default;
        if (!agent || !agent.isActiveAndEnabled || !agent.isOnNavMesh) return false;
        var origin = agent.nextPosition - Vector3.up * agent.baseOffset;
        var filter = new NavMeshQueryFilter { agentTypeID = agent.agentTypeID, areaMask = agent.areaMask & 1 };
        if (!NavMesh.SamplePosition(origin, out var hit, .30f, filter)) return false;
        var offset = hit.position - origin;
        if (Mathf.Abs(offset.y) > .22f || Vector3.ProjectOnPlane(offset, Vector3.up).sqrMagnitude > .15f * .15f)
            return false;
        feet = hit.position;
        return true;
    }

    internal static void Remove(EnemyNavMeshAgent wrapper, Rigidbody body, NativeRaidEnemyMotor motor)
    {
        if (!ReferenceEquals(wrapper, null) && NavigationOwners.TryGetValue(wrapper, out var owner) && owner == motor)
            NavigationOwners.Remove(wrapper);
        if (!ReferenceEquals(body, null) && BodyOwners.TryGetValue(body, out owner) && owner == motor)
            BodyOwners.Remove(body);
    }

    internal static bool LeasedBody(Rigidbody body) =>
        BodyOwners.TryGetValue(body, out var motor) && motor;

    internal static bool OwnsBodyGravity(Rigidbody body) =>
        BodyOwners.TryGetValue(body, out var motor) && motor && motor.OwnsGravity;

    internal static bool OwnsRotaryLoad(Rigidbody body, RaidNavigationContext raid) =>
        TryRotaryEnemy(body, raid, out _);

    internal static bool TryCaptureSoloRotaryPassenger(Rigidbody body, RaidNavigationContext raid, Vector3 pivot,
        Quaternion turn, out (NativeRaidEnemyMotor Motor, Pose Root) passenger)
    {
        passenger = default;
        if (SemiFunc.IsMultiplayer() || !TryRotaryEnemy(body, raid, out var native) ||
            PrepareRotaryRider(raid, native) is not { } motor || !motor)
            return false;
        passenger = (motor, motor.CaptureRotaryRebase(pivot, turn));
        return true;
    }

    internal static bool CarryRotaryLoad(Rigidbody body, RaidNavigationContext raid, Vector3 pivot, Quaternion turn)
    {
        if (!TryRotaryEnemy(body, raid, out var native)) return false;
        var enemy = native.enemy;
        var motor = PrepareRotaryRider(raid, native);
        if (motor && motor.CarryStandingRotaryRider(pivot, turn)) return true;
        if (Quaternion.Angle(Quaternion.identity, turn) < .0001f) return true;
        var feet = pivot + turn * (enemy.transform.position - pivot);
        var feetRotation = turn * enemy.transform.rotation;
        var position = pivot + turn * (body.position - pivot);
        var rotation = turn * body.rotation;
        var velocity = turn * body.linearVelocity;
        var spin = turn * body.angularVelocity;
        enemy.transform.SetPositionAndRotation(feet, feetRotation);
        body.position = position;
        body.rotation = rotation;
        body.transform.SetPositionAndRotation(position, rotation);
        body.linearVelocity = velocity;
        body.angularVelocity = spin;
        if (motor) motor.NotifyRotaryCarry();
        return true;
    }

    private static NativeRaidEnemyMotor PrepareRotaryRider(RaidNavigationContext raid, EnemyRigidbody native)
    {
        var enemy = native.enemy;
        var nav = NativeMobiusPursuit.Nav(enemy);
        if (!nav) return null;
        var motor = Motor(enemy);
        if (!motor && !TryLease(raid, enemy, nav, null, default, 0f, out motor, rotaryDeparture: true))
            return null;

        var cabin = NativeRaidEnemyCabin.For(raid);
        if (cabin == null || !motor.TryStandForRotaryCarry(cabin)) return motor;
        // Other variants publish a known target in their stock pursuit callback.
        var player = enemy.TryGetComponent<EnemyUpscream>(out var screamer) &&
            screamer.currentState == EnemyUpscream.State.GoToPlayer ? UpscreamTarget(screamer) : null;
        if (IsLivePlayer(player) && CoopPortalPursuit.TryFeet(raid, player, out var feet) && cabin.Contains(feet))
            motor.RememberRotaryTarget(player, feet);
        return motor;
    }

    private static bool TryRotaryEnemy(Rigidbody body, RaidNavigationContext raid, out EnemyRigidbody native)
    {
        native = body ? body.GetComponentInParent<EnemyRigidbody>() : null;
        return CanApplyField(raid, native, body);
    }

    private static bool CanApplyField(RaidNavigationContext raid, EnemyRigidbody native, Rigidbody body)
    {
        if (!native || !body || body != NativeMobiusPursuit.BodyRb(native) || body.isKinematic ||
            !body.useGravity || !body.detectCollisions || !native.gravity)
            return false;
        var enemy = native.enemy;
        return HasAuthority(raid, enemy) && GroundTraveller(enemy) && enemy.FreezeTimer <= 0 &&
            enemy.GetComponent<NativeMobiusMotor>() is not { Leased: true } &&
            (!SemiFunc.IsMultiplayer() || BodyView(native) is { } view && view && view.IsMine);
    }

    private static bool TryFieldUp(RaidNavigationContext raid, EnemyRigidbody native, Rigidbody body, out Vector3 up)
    {
        up = default;
        if (!CanApplyField(raid, native, body)) return false;
        var assembly = raid.Navigation.GetComponent<RaidAssembly>();
        return assembly && assembly.TryActorUp(body.worldCenterOfMass, allowsHandOnly: false, out up);
    }

    private static void BodyGravity(EnemyRigidbody __instance)
    {
        // Solo already applies ambient gravity during its actor step. In co-op
        // loose-item gravity deliberately excludes EnemyRigidbody, so this is the
        // single fallback for enemies before and after a navigation lease.
        if (!SemiFunc.IsMultiplayer()) return;
        var body = NativeMobiusPursuit.BodyRb(__instance);
        if (!body || LeasedBody(body) || !TryFieldUp(CurrentRaid.Current, __instance, body, out var up)) return;
        Vector3 gravity = Physics.gravity;
        Vector3 correction = -up * gravity.magnitude - gravity;
        if (correction.sqrMagnitude > .00001f) body.AddForce(correction, ForceMode.Acceleration);
    }

    internal static List<(NativeRaidEnemyMotor Motor, Pose Pose)> CaptureRebase(
        RaidNavigationContext raid, List<Rigidbody> actors, ISet<Rigidbody> excluded,
        Vector3 source, Vector3 destination, Quaternion turn)
    {
        if (raid == null || BodyOwners.Count == 0) return null;
        var poses = new List<(NativeRaidEnemyMotor, Pose)>();
        foreach (var (body, motor) in BodyOwners)
        {
            if (!body || !motor || body.gameObject.scene != raid.Navigation.gameObject.scene || excluded?.Contains(body) == true)
                continue;
            // A newly leased body may not have reached the periodic actor scan yet.
            if (!actors.Contains(body)) actors.Add(body);
            poses.Add((motor, motor.CaptureRebase(source, destination, turn)));
        }
        return poses;
    }

    internal static void PublishPortal(RaidNavigationContext raid, Enemy enemy, Rigidbody body, Navigation.Edge edge, Pose pose) =>
        CoopPortalPursuit.PublishEnemyCrossing(raid, enemy, body, edge, pose);

    private static bool StockAgentUpdate(EnemyNavMeshAgent __instance)
    {
        if (!NavigationOwners.TryGetValue(__instance, out var motor)) return true;
        AgentVelocity(__instance) = motor.Velocity;
        StopTimer(__instance) = Mathf.Max(0, StopTimer(__instance) - Time.deltaTime);
        DisableTimer(__instance) = Mathf.Max(0, DisableTimer(__instance) - Time.deltaTime);
        ref float speedTimer = ref OverrideTimer(__instance);
        if (speedTimer > 0)
        {
            speedTimer -= Time.deltaTime;
            if (speedTimer <= 0)
            {
                var agent = NativeMobiusPursuit.Agent(__instance);
                agent.speed = DefaultSpeed(__instance);
                agent.acceleration = DefaultAcceleration(__instance);
            }
        }
        return false;
    }

    internal static bool NavPaused(EnemyNavMeshAgent wrapper) => StopTimer(wrapper) > 0 || DisableTimer(wrapper) > 0;

    private static bool StockWarp(EnemyNavMeshAgent __instance) => !NavigationOwners.ContainsKey(__instance);

    private static bool StockEnable(EnemyNavMeshAgent __instance)
    {
        if (!NavigationOwners.ContainsKey(__instance)) return true;
        DisableTimer(__instance) = 0;
        return false;
    }

    private static bool StockStop(EnemyNavMeshAgent __instance, float __0)
    {
        if (!NavigationOwners.ContainsKey(__instance)) return true;
        StopTimer(__instance) = __0;
        return false;
    }

    private static bool StockDestination(EnemyNavMeshAgent __instance, ref Vector3 __result)
    {
        if (!NavigationOwners.TryGetValue(__instance, out var motor)) return true;
        __result = motor.Goal;
        return false;
    }

    private static bool StockHasPath(EnemyNavMeshAgent __instance, ref bool __result)
    {
        if (!NavigationOwners.TryGetValue(__instance, out var motor)) return true;
        __result = motor.Reachable;
        return false;
    }

    private static NativeRaidEnemyMotor Motor(Enemy enemy)
    {
        var wrapper = enemy ? NativeMobiusPursuit.Nav(enemy) : null;
        return wrapper && NavigationOwners.TryGetValue(wrapper, out var motor) ? motor : null;
    }

    private static bool OwnsFollow(EnemyRigidbody body) => Motor(body.enemy) is { } motor
        ? motor.OwnsFollow : InNonWorldField(body);

    private static bool OwnsNav(EnemyRigidbody body) => Motor(body.enemy) is { } || InNonWorldField(body);

    private static bool InNonWorldField(EnemyRigidbody body) =>
        TryFieldUp(CurrentRaid.Current, body, NativeMobiusPursuit.BodyRb(body), out var up) &&
        Vector3.Dot(up, Vector3.up) < .9999f;

    // Keep stock grab handling, combat and material/freeze branches. Only bypass
    // the world-up follow controller and its stuck recovery while the lease owns them.
    private static IEnumerable<CodeInstruction> BodyCode(IEnumerable<CodeInstruction> instructions, ILGenerator il)
    {
        var code = instructions.ToList();
        var getUp = AccessTools.PropertyGetter(typeof(Vector3), nameof(Vector3.up));
        if (code.Count != 1142 || !code[371].Calls(getUp) || !Loads(592, "deactivateFollowTargetPhysicsTimer") ||
            !Loads(804, "overrideFollowPositionGravityDisableTimer") || !Loads(842, "HasNavMeshAgent", typeof(Enemy)) ||
            !Loads(1045, "warpDisableTimer"))
            throw new InvalidOperationException("Unexpected stock EnemyRigidbody follow and warp layout.");
        Insert(840, 1044, nameof(OwnsNav));
        Insert(591, 803, nameof(OwnsFollow));
        var actor = new CodeInstruction(OpCodes.Ldarg_0);
        EnemyHooks.MoveLabels(code[371], actor);
        code[371] = new CodeInstruction(OpCodes.Call, AccessTools.DeclaredMethod(typeof(NativeRaidEnemyGravity), nameof(BodyUp)));
        code.Insert(371, actor);
        // Each guard grows branches that originally used Mono's short representation.
        return EnemyHooks.LongBranches(code);

        bool Loads(int index, string name, Type type = null) =>
            code[index].LoadsField(AccessTools.Field(type ?? typeof(EnemyRigidbody), name));

        void Insert(int index, int target, string method)
        {
            var skip = il.DefineLabel();
            EnemyHooks.Labels(code[target]).Add(skip);
            var first = new CodeInstruction(OpCodes.Ldarg_0);
            EnemyHooks.MoveLabels(code[index], first);
            code.InsertRange(index, new[] {
                first, new CodeInstruction(OpCodes.Call, AccessTools.DeclaredMethod(typeof(NativeRaidEnemyGravity), method)),
                new CodeInstruction(OpCodes.Brtrue, skip)
            });
        }
    }

    private static Vector3 BodyUp(EnemyRigidbody body)
    {
        if (Motor(body.enemy) is { } motor) return motor.Up;
        return TryFieldUp(CurrentRaid.Current, body, NativeMobiusPursuit.BodyRb(body), out var up) ? up : Vector3.up;
    }

    private static IEnumerable<CodeInstruction> GroundingCode(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var getDown = AccessTools.PropertyGetter(typeof(Vector3), nameof(Vector3.down));
        var getUp = AccessTools.PropertyGetter(typeof(Vector3), nameof(Vector3.up));
        int count = 0;
        for (int i = code.Count - 1; i >= 0; i--)
        {
            bool down = code[i].Calls(getDown);
            if (!down && !code[i].Calls(getUp)) continue;
            count++;
            var actor = new CodeInstruction(OpCodes.Ldarg_0);
            EnemyHooks.MoveLabels(code[i], actor);
            code[i] = new CodeInstruction(OpCodes.Call, AccessTools.DeclaredMethod(typeof(NativeRaidEnemyGravity),
                down ? nameof(GroundDown) : nameof(GroundUp)));
            code.Insert(i, actor);
        }
        if (count != 2) throw new InvalidOperationException("Unexpected stock EnemyGrounded support directions.");
        return EnemyHooks.LongBranches(code);
    }

    private static Vector3 GroundUp(EnemyGrounded grounded)
    {
        var native = NativeMobiusPursuit.Body(grounded.enemy);
        return native ? BodyUp(native) : Vector3.up;
    }
    private static Vector3 GroundDown(EnemyGrounded grounded) => -GroundUp(grounded);

    // Stock Enemy.Update interpolates the replicated feet, and the stock
    // PhysGrabObject stream independently replicates the rigidbody rotation.
    // An observer only frames the feet root from the real local support.
    private static void ReplicaUpdate(Enemy __instance)
    {
        if (TryReplicaUp(__instance, out var up)) Align(__instance.transform, up);
    }

    internal static bool IsReplica(RaidNavigationContext raid, Enemy enemy)
    {
        if (raid == null || !enemy || !enemy.isActiveAndEnabled || enemy.CurrentState == EnemyState.Despawn ||
            !GroundTraveller(enemy) || enemy.gameObject.scene != raid.Navigation.gameObject.scene)
            return false;
        var parent = Parent(enemy);
        var health = Health(enemy);
        var body = NativeMobiusPursuit.Body(enemy);
        return parent && Spawned(parent) && (!health || !Dead(health)) && body && body.gravity;
    }

    private static bool TryReplicaUp(Enemy enemy, out Vector3 up)
    {
        up = default;
        if (!enemy || !PhotonNetwork.InRoom || PhotonNetwork.IsMasterClient || !enemy.photonView ||
            !Parent(enemy) || !Spawned(Parent(enemy)) || !GroundTraveller(enemy))
            return false;
        var wrapper = NativeMobiusPursuit.Nav(enemy);
        var native = NativeMobiusPursuit.Body(enemy);
        var body = native ? NativeMobiusPursuit.BodyRb(native) : null;
        var nav = CurrentRaid.Current?.Navigation;
        if (!wrapper || !body || !native.gravity || !nav || !nav.Ready || enemy.gameObject.scene != nav.gameObject.scene ||
            !nav.TryGetComponent<RaidAssembly>(out var raid) || !raid.Plan.IsCoop)
            return false;
        return raid.TryActorUp(enemy.transform.position, allowsHandOnly: false, out up) &&
            Vector3.Dot(body.rotation * Vector3.up, up) > .80f;
    }

    private static void HeadAim(EnemyHeadController __instance)
    {
        var enemy = __instance.GetComponent<Enemy>();
        if (!enemy || !__instance.LookAtTransform) return;
        if (Motor(enemy) is { OwnsFollow: true } motor)
            Align(__instance.LookAtTransform, motor.Up, preservePitch: true);
        else if (TryReplicaUp(enemy, out var up) && Vector3.Dot(up, Vector3.up) < .9999f)
            Align(__instance.LookAtTransform, up, preservePitch: true);
    }

    internal static void Align(Transform value, Vector3 up, bool preservePitch = false)
    {
        if (Vector3.Dot(value.up, up) > .99999f) return;
        var forward = preservePitch ? value.forward : Vector3.ProjectOnPlane(value.forward, up);
        if (Vector3.Cross(forward, up).sqrMagnitude < .000001f) forward = Vector3.Cross(value.right, up);
        if (forward.sqrMagnitude > .000001f) value.rotation = Quaternion.LookRotation(forward, up);
    }
}
