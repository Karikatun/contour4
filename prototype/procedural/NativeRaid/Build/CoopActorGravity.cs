using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Bootstrap;
using Contour4.NativeRaid.Runtime;
using HarmonyLib;
using Photon.Pun;
using UnityEngine;

namespace Contour4.NativeRaid;

// Resolve the final body position after the portal step at order 1000. The level,
// Photon poses and native zero-gravity overrides all retain their stock semantics.
[DefaultExecutionOrder(1200)]
internal sealed class CoopActorGravity : MonoBehaviour
{
    private static readonly AccessTools.FieldRef<PhysGrabObject, PhotonView> View =
        AccessTools.FieldRefAccess<PhysGrabObject, PhotonView>("photonView");
    private static readonly AccessTools.FieldRef<PhysGrabObject, bool> IsEnemy =
        AccessTools.FieldRefAccess<PhysGrabObject, bool>("isEnemy");
    private static readonly AccessTools.FieldRef<PhysGrabObject, bool> IsPlayer =
        AccessTools.FieldRefAccess<PhysGrabObject, bool>("isPlayer");
    private static readonly AccessTools.FieldRef<PhysGrabObject, bool> IsCart =
        AccessTools.FieldRefAccess<PhysGrabObject, bool>("isCart");
    private static readonly AccessTools.FieldRef<PhysGrabObject, float> FrozenTimer =
        AccessTools.FieldRefAccess<PhysGrabObject, float>("frozenTimer");
    private static readonly AccessTools.FieldRef<PlayerTumble, PhysGrabObject> TumbleObject =
        AccessTools.FieldRefAccess<PlayerTumble, PhysGrabObject>("physGrabObject");
    private static readonly AccessTools.FieldRef<PlayerTumble, PlayerAvatar> TumbleAvatar =
        AccessTools.FieldRefAccess<PlayerTumble, PlayerAvatar>("playerAvatar");
    private static readonly AccessTools.FieldRef<PlayerTumble, bool> IsTumbling =
        AccessTools.FieldRefAccess<PlayerTumble, bool>("isTumbling");

    private static CoopActorGravity active;
    private RaidAssembly raid;
    private Func<PhysGrabObject, bool> localObjectSimulator;
    private Action<PhysGrabObject, string> reclaimHostObject;
    private readonly List<PhysGrabObject> pending = new();
    private readonly List<Rigidbody> auxiliaryCabinBodies = new();
    private RaidQuotaRotaryCabin rotaryCabin;

    internal static void Attach(RaidAssembly raid)
    {
        var step = raid.gameObject.AddComponent<CoopActorGravity>();
        step.raid = raid;
        step.BindObjectAuthority();
        if (step.isActiveAndEnabled) active = step;
    }

    private void BindObjectAuthority()
    {
        if (!Chainloader.PluginInfos.TryGetValue("networksync.repo", out var plugin) || !plugin.Instance) return;
        var assembly = plugin.Instance.GetType().Assembly;
        var authority = assembly.GetType("NetworkSync.Authority.Auth");
        var core = assembly.GetType("NetworkSync.Authority.AuthorityCore");
        var isLocal = authority?.GetMethod("IsLocalSim", new[] { typeof(PhysGrabObject) });
        var reclaim = core?.GetMethod("HostReclaim", new[] { typeof(PhysGrabObject), typeof(string) });
        if (isLocal is { IsStatic: true } && isLocal.ReturnType == typeof(bool))
            localObjectSimulator = (Func<PhysGrabObject, bool>)isLocal.CreateDelegate(typeof(Func<PhysGrabObject, bool>));
        if (reclaim is { IsStatic: true } && reclaim.ReturnType == typeof(void))
            reclaimHostObject = (Action<PhysGrabObject, string>)reclaim.CreateDelegate(typeof(Action<PhysGrabObject, string>));
    }

    internal static void Install(Harmony harmony)
    {
        harmony.CreateClassProcessor(typeof(ObjectStep)).Patch();
        harmony.CreateClassProcessor(typeof(TumbleStep)).Patch();
        harmony.CreateClassProcessor(typeof(TumblePose)).Patch();
        harmony.CreateClassProcessor(typeof(ClimbGravity)).Patch();
        harmony.CreateClassProcessor(typeof(ClimbProjection)).Patch();
        harmony.CreateClassProcessor(typeof(ClimbOrbit)).Patch();
        harmony.CreateClassProcessor(typeof(GrabHoldGravity)).Patch();
        harmony.CreateClassProcessor(typeof(GrabAntiLift)).Patch();
        harmony.CreateClassProcessor(typeof(CoopCartSteering)).Patch();
    }

    private void OnEnable()
    {
        if (raid) active = this;
    }

    private void OnDisable()
    {
        if (active == this) active = null;
        pending.Clear();
        auxiliaryCabinBodies.Clear();
    }

    private static bool InRoom => GameManager.instance && GameManager.Multiplayer() && PhotonNetwork.InRoom;
    private static bool HasAuthority => InRoom && PhotonNetwork.IsMasterClient;

    private static bool CanStep(PhysGrabObject actor)
    {
        if (!actor || !actor.isActiveAndEnabled || actor.dead || FrozenTimer(actor) > 0f) return false;
        var body = actor.rb;
        return body && !body.isKinematic && body.useGravity && !body.IsSleeping() && body.detectCollisions;
    }

    internal static bool OwnsLooseObject(PhysGrabObject actor) => active && InRoom && actor &&
        !IsEnemy(actor) && !IsPlayer(actor) && View(actor) &&
        (active.localObjectSimulator?.Invoke(actor) ?? (PhotonNetwork.IsMasterClient && View(actor).IsMine));

    internal static bool OwnsAuxiliaryCabinBody(Rigidbody body)
    {
        var step = active;
        if (!step || !InRoom || !body || body.isKinematic || !body.useGravity || !body.detectCollisions ||
            body.gameObject.scene != step.gameObject.scene || body.GetComponentInParent<EnemyRigidbody>() ||
            body.GetComponentInParent<PlayerAvatar>() || body.GetComponentInParent<PlayerController>() ||
            body.GetComponentInParent<PlayerTumble>())
            return false;

        var actor = body.GetComponentInParent<PhysGrabObject>();
        if (actor)
            return actor.rb != body && !actor.dead && OwnsLooseObject(actor);
        var view = body.GetComponentInParent<PhotonView>();
        return view ? view.IsMine && view.ViewID > 0 : HasAuthority;
    }

    internal static void BindRotaryCabin(RaidAssembly owner, RaidQuotaRotaryCabin cabin)
    {
        var step = owner.GetComponent<CoopActorGravity>();
        if (step && step.raid == owner) step.rotaryCabin = cabin;
    }

    internal static void ReclaimForPortal(PhysGrabObject actor)
    {
        if (!active || !HasAuthority || !actor || !actor.rb || !actor.rb.isKinematic ||
            active.localObjectSimulator == null || active.localObjectSimulator(actor)) return;
        // NetworkSync retains its own ownership epoch and hand link. Use its host
        // transition only once a held body has reached this raid's real portal lip.
        active.reclaimHostObject?.Invoke(actor, "Contour-4 portal");
    }

    private static bool TryUp(Rigidbody body, bool allowsHandOnly, out Vector3 up)
    {
        var step = active;
        if (step && step.raid && InRoom && body && body.gameObject.scene == step.gameObject.scene)
            return CoopPortalStopContact.TryPassageUp(body, out up) ||
                step.raid.TryActorUp(body.worldCenterOfMass, allowsHandOnly, out up);
        up = default;
        return false;
    }

    internal static bool TryGetCartUp(Rigidbody body, out Vector3 up)
    {
        if (active && body && !body.isKinematic && body.TryGetComponent<PhysGrabObject>(out var actor) &&
            OwnsLooseObject(actor)) return TryUp(body, allowsHandOnly: false, out up);
        up = default;
        return false;
    }

    internal static bool InsideLowRoom(PhysGrabObject actor, float stockFallHeight) =>
        active && actor.transform.position.y < stockFallHeight && (OwnsLooseObject(actor) || IsPlayer(actor)) &&
        TryUp(actor.rb, !IsCart(actor), out _);

    private void FixedUpdate()
    {
        if (this == active && InRoom)
        {
            foreach (var actor in pending)
            {
                if (!CanStep(actor) || !(IsPlayer(actor) ? HasAuthority : OwnsLooseObject(actor)) ||
                    !TryUp(actor.rb, !IsCart(actor), out var up)) continue;
                ApplyGravity(actor.rb, up);
            }
            StepAuxiliaryCabinBodies();
        }
        pending.Clear();
    }

    private void StepAuxiliaryCabinBodies()
    {
        if (!rotaryCabin || raid.Context == null || !SemiFunc.LevelGenDone()) return;
        rotaryCabin.TrackEntrants(auxiliaryCabinBodies, OwnsAuxiliaryCabinBody);
        foreach (var body in auxiliaryCabinBodies)
        {
            var center = body.worldCenterOfMass;
            if (rotaryCabin.ContainsCabin(center) && rotaryCabin.TryCabinOrDockUp(center, out var up))
                ApplyGravity(body, up);
        }
        auxiliaryCabinBodies.Clear();
    }

    private static void ApplyGravity(Rigidbody body, Vector3 up)
    {
        Vector3 correction = MobiusWalk.TakeoffGravityCorrection(up, Physics.gravity);
        if (correction.sqrMagnitude > .00001f) body.AddForce(correction, ForceMode.Acceleration);
    }

    [HarmonyPatch(typeof(PhysGrabObject), "FixedUpdate")]
    private static class ObjectStep
    {
        private static void Prefix(PhysGrabObject __instance, out bool __state) =>
            __state = active && InRoom && FrozenTimer(__instance) <= 0f;

        private static void Postfix(PhysGrabObject __instance, bool __state)
        {
            // The stock fixed step runs when the generation coroutine releases a spawn body.
            if (__state && active && CanStep(__instance) && OwnsLooseObject(__instance))
                active.pending.Add(__instance);
        }
    }

    [HarmonyPatch(typeof(PlayerTumble), "FixedUpdate")]
    private static class TumbleStep
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
            BindActorArgument(instructions, AccessTools.PropertyGetter(typeof(Vector3), nameof(Vector3.up)),
                AccessTools.DeclaredMethod(typeof(TumbleStep), nameof(UpForNativeForce)));

        private static Vector3 UpForNativeForce(PlayerTumble tumble)
        {
            var actor = TumbleObject(tumble);
            return HasAuthority && actor && TryUp(actor.rb, allowsHandOnly: true, out var up) ? up : Vector3.up;
        }

        private static void Postfix(PlayerTumble __instance)
        {
            if (!active || !HasAuthority || !IsTumbling(__instance)) return;
            var actor = TumbleObject(__instance);
            // This body is simulated by the stock host regardless of the avatar's pose owner.
            if (CanStep(actor)) active.pending.Add(actor);
        }
    }

    [HarmonyPatch(typeof(PhysGrabObject), "GrabHoldRotationTryGet")]
    private static class GrabHoldGravity
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
            BindActorArgument(instructions, AccessTools.PropertyGetter(typeof(Physics), nameof(Physics.gravity)),
                AccessTools.DeclaredMethod(typeof(GrabHoldGravity), nameof(GravityForHold)));

        private static Vector3 GravityForHold(PhysGrabObject actor)
        {
            Vector3 stock = Physics.gravity;
            return OwnsLooseObject(actor) && TryUp(actor.rb, !IsCart(actor), out var up)
                ? -up * stock.magnitude : stock;
        }
    }

    [HarmonyPatch]
    private static class TumblePose
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.DeclaredMethod(typeof(PlayerTumble), "TumbleSetRPC");
            yield return AccessTools.DeclaredMethod(typeof(PlayerTumble), "Update");
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original) =>
            BindActorArgument(instructions, AccessTools.PropertyGetter(typeof(Vector3), nameof(Vector3.up)),
                AccessTools.DeclaredMethod(typeof(TumblePose), nameof(UpForTumblePose)), original.Name == "Update" ? 2 : 1);

        private static Vector3 UpForTumblePose(PlayerTumble tumble) =>
            active ? CoopPlayerGravity.AvatarUp(TumbleAvatar(tumble)) : Vector3.up;
    }

    [HarmonyPatch(typeof(PlayerTumble), "GravityAccelerationGet")]
    private static class ClimbGravity
    {
        private static void Postfix(PlayerTumble __instance, ref Vector3 __result)
        {
            var actor = TumbleObject(__instance);
            if (!HasAuthority || !actor || !TryUp(actor.rb, allowsHandOnly: true, out var up) || !actor.rb.useGravity) return;

            // Native climbing subtracts the body's combined gravity. Keep its existing
            // custom-gravity magnitude and override conditions, with the same axis as the body.
            Vector3 stockGravity = Physics.gravity;
            float customVertical = Vector3.Dot(__result - stockGravity, Vector3.up);
            __result = up * (customVertical - stockGravity.magnitude);
        }
    }

    [HarmonyPatch(typeof(PhysGrabber), "ClimbPhysLogic")]
    private static class ClimbProjection
    {
        private delegate Vector3 ClimbSolver(Vector3 offset, Vector3 velocity, Vector3 steering, Vector3 gravity,
            float holdLength, float strength, float fullStrength, float coastDamping, float deltaTime, Vector3 vaultSteering);
        private static readonly ClimbSolver Solve = AccessTools.MethodDelegate<ClimbSolver>(
            AccessTools.DeclaredMethod(typeof(PhysGrabber), "ClimbAccelerationGet"));

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            var code = instructions.ToList();
            var y = AccessTools.Field(typeof(Vector3), nameof(Vector3.y));
            var center = AccessTools.PropertyGetter(typeof(Rigidbody), nameof(Rigidbody.worldCenterOfMass));
            var vertical = AccessTools.DeclaredMethod(typeof(CoopActorGravity), nameof(Vertical));
            var solver = AccessTools.DeclaredMethod(typeof(PhysGrabber), "ClimbAccelerationGet");
            int sample = code.FindIndex(instruction => instruction.Calls(center));
            int finish = code.FindIndex(instruction => instruction.Calls(solver));
            var sites = Enumerable.Range(0, code.Count).Where(index => code[index].LoadsField(y)).ToArray();
            if (sample < 1 || code[sample - 1].opcode != OpCodes.Ldloc_0 || sites.Length != 4 ||
                sites[0] <= sample + 2 || finish <= sites[3] || code.Count(instruction => instruction.Calls(solver)) != 1)
                throw new InvalidOperationException("Could not bind the stock climbing projections.");
            var axis = generator.DeclareLocal(typeof(Vector3));
            // The native host has checked the tumble rigidbody before sampling
            // its center of mass. All four swing inputs share that body's axis.
            ReplaceWithAxis(code, finish, axis, AccessTools.DeclaredMethod(typeof(ClimbProjection), nameof(SolveInGravity)));
            foreach (int index in sites.Reverse())
                ReplaceWithAxis(code, index, axis, vertical);
            InsertAxis(code, sample - 1, axis, OpCodes.Ldloc_0,
                AccessTools.DeclaredMethod(typeof(ClimbProjection), nameof(ClimberUp)));
            return code;
        }

        private static Vector3 ClimberUp(Rigidbody body) =>
            HasAuthority && TryUp(body, allowsHandOnly: true, out var up) ? up : Vector3.up;

        private static Vector3 SolveInGravity(Vector3 offset, Vector3 velocity, Vector3 steering, Vector3 gravity,
            float holdLength, float strength, float fullStrength, float coastDamping, float deltaTime, Vector3 vaultSteering,
            Vector3 up)
        {
            if (up.Equals(Vector3.up))
                return Solve(offset, velocity, steering, gravity, holdLength, strength, fullStrength, coastDamping, deltaTime, vaultSteering);

            // The solver works on free vectors. Present local up as +Y for
            // both vault-steering tests, then return its world-space acceleration.
            Quaternion frame = Quaternion.FromToRotation(Vector3.up, up);
            Quaternion inverse = Quaternion.Inverse(frame);
            return frame * Solve(inverse * offset, inverse * velocity, inverse * steering, inverse * gravity,
                holdLength, strength, fullStrength, coastDamping, deltaTime, inverse * vaultSteering);
        }
    }

    [HarmonyPatch(typeof(PhysGrabber), "ClimbOrbitRotationGet")]
    private static class ClimbOrbit
    {
        private static readonly AccessTools.FieldRef<PlayerAvatar, PlayerTumble> AvatarTumble =
            AccessTools.FieldRefAccess<PlayerAvatar, PlayerTumble>("tumble");

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var look = AccessTools.Method(typeof(Quaternion), nameof(Quaternion.LookRotation),
                new[] { typeof(Vector3), typeof(Vector3) });
            int index = code.FindIndex(instruction => instruction.Calls(look));
            if (index < 1 || code.Count(instruction => instruction.Calls(look)) != 1 ||
                !code[index - 1].Calls(AccessTools.PropertyGetter(typeof(Vector3), nameof(Vector3.up))))
                throw new InvalidOperationException("Could not bind the stock climb orbit rotation.");
            var grabber = new CodeInstruction(OpCodes.Ldarg_0);
            code[index].MoveLabelsTo(grabber);
            code[index].MoveBlocksTo(grabber);
            code[index].opcode = OpCodes.Call;
            code[index].operand = AccessTools.DeclaredMethod(typeof(ClimbOrbit), nameof(LookForClimber));
            code.InsertRange(index, new[] { grabber, new CodeInstruction(OpCodes.Ldarg_1) });
            return code;
        }

        private static Quaternion LookForClimber(Vector3 stockDirection, Vector3 stockUp, PhysGrabber grabber, Quaternion fallback)
        {
            var tumble = active ? AvatarTumble(grabber.playerAvatar) : null;
            var actor = tumble ? TumbleObject(tumble) : null;
            Vector3 up = HasAuthority && actor && TryUp(actor.rb, allowsHandOnly: true, out var support) ? support : stockUp;
            return LookInGravity(stockDirection, stockUp, up, fallback);
        }

        private static Quaternion LookInGravity(Vector3 stockDirection, Vector3 stockUp, Vector3 up, Quaternion fallback)
        {
            if (up.Equals(stockUp)) return Quaternion.LookRotation(stockDirection, stockUp);

            // Undo the stock half turn about world Y, then orbit about the
            // tumble body's current up. A vertical stick has no orbit heading.
            Vector3 forward = new(-stockDirection.x, stockDirection.y, -stockDirection.z);
            Vector3 direction = 2f * Vector3.Dot(forward, up) * up - forward;
            return Vector3.Cross(direction, up).sqrMagnitude >= .0001f
                ? Quaternion.LookRotation(direction, up) : fallback;
        }
    }

    [HarmonyPatch(typeof(PhysGrabObject), "PhysicsGrabbingManipulation")]
    private static class GrabAntiLift
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            var code = instructions.ToList();
            var y = AccessTools.Field(typeof(Vector3), nameof(Vector3.y));
            var kinematic = AccessTools.PropertyGetter(typeof(Rigidbody), nameof(Rigidbody.isKinematic));
            var zero = AccessTools.PropertyGetter(typeof(Vector3), nameof(Vector3.zero));
            var stockUp = AccessTools.PropertyGetter(typeof(Vector3), nameof(Vector3.up));
            var vertical = AccessTools.DeclaredMethod(typeof(CoopActorGravity), nameof(Vertical));
            var clear = AccessTools.DeclaredMethod(typeof(GrabAntiLift), nameof(SetVertical));
            int guard = code.FindIndex(instruction => instruction.Calls(kinematic));
            int basket = code.FindIndex(instruction => instruction.Calls(stockUp));
            var sites = Enumerable.Range(0, code.Count)
                .Where(index => code[index].LoadsField(y) || code[index].StoresField(y)).ToArray();
            if (guard < 0 || guard + 2 >= code.Count || !code[guard + 2].Calls(zero) ||
                sites.Length != 4 || basket <= guard + 2 || basket >= sites[0] ||
                code.Count(instruction => instruction.Calls(stockUp)) != 1 ||
                !code[sites[0]].LoadsField(y) || !code[sites[1]].StoresField(y) ||
                !code[sites[2]].LoadsField(y) || !code[sites[3]].StoresField(y))
                throw new InvalidOperationException("Could not bind the stock grab anti-lift limits.");
            var axis = generator.DeclareLocal(typeof(Vector3));
            // Stock clamps the same upward component when standing on the
            // target or riding its cart. Preserve both stock conditions.
            foreach (int index in sites.Reverse())
                ReplaceWithAxis(code, index, axis, code[index].StoresField(y) ? clear : vertical);
            // The stock basket test offsets the puller's feet before testing
            // occupancy. It must offset along the same upright axis.
            code[basket].opcode = OpCodes.Ldloc;
            code[basket].operand = axis;
            InsertAxis(code, guard + 2, axis, OpCodes.Ldarg_0,
                AccessTools.DeclaredMethod(typeof(GrabAntiLift), nameof(GrabUp)));
            return code;
        }

        private static Vector3 GrabUp(PhysGrabObject actor) =>
            active && (OwnsLooseObject(actor) || HasAuthority && IsPlayer(actor)) && TryUp(actor.rb, !IsCart(actor), out var up)
                ? up : Vector3.up;

        private static void SetVertical(ref Vector3 force, float value, Vector3 up)
        {
            if (up.Equals(Vector3.up)) force.y = value;
            else force += up * (value - Vector3.Dot(force, up));
        }
    }

    private static float Vertical(Vector3 value, Vector3 up) =>
        up.Equals(Vector3.up) ? value.y : Vector3.Dot(value, up);

    private static void ReplaceWithAxis(List<CodeInstruction> code, int index, LocalBuilder axis, MethodInfo replacement)
    {
        var load = new CodeInstruction(OpCodes.Ldloc, axis);
        code[index].MoveLabelsTo(load);
        code[index].MoveBlocksTo(load);
        code[index].opcode = OpCodes.Call;
        code[index].operand = replacement;
        code.Insert(index, load);
    }

    private static void InsertAxis(List<CodeInstruction> code, int index, LocalBuilder axis, OpCode loadBody, MethodInfo sample)
    {
        var load = new CodeInstruction(loadBody);
        code[index].MoveLabelsTo(load);
        code[index].MoveBlocksTo(load);
        code.InsertRange(index, new[] { load, new CodeInstruction(OpCodes.Call, sample), new CodeInstruction(OpCodes.Stloc, axis) });
    }

    private static IEnumerable<CodeInstruction> BindActorArgument(IEnumerable<CodeInstruction> instructions,
        MethodInfo stock, MethodInfo replacement, int expected = 1)
    {
        var code = instructions.ToList();
        if (code.Count(instruction => instruction.Calls(stock)) != expected)
            throw new InvalidOperationException($"The native gravity binding for {replacement.Name} changed.");

        for (int index = code.Count - 1; index >= 0; index--)
        {
            if (!code[index].Calls(stock)) continue;
            var actor = new CodeInstruction(OpCodes.Ldarg_0);
            code[index].MoveLabelsTo(actor);
            code[index].opcode = OpCodes.Call;
            code[index].operand = replacement;
            code.Insert(index, actor);
        }
        return code;
    }
}

[HarmonyPatch(typeof(PhysGrabCart), "CartSteer")]
internal static class CoopCartSteering
{
    private static readonly AccessTools.FieldRef<PhysGrabCart, Rigidbody> Body =
        AccessTools.FieldRefAccess<PhysGrabCart, Rigidbody>("rb");

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        var code = instructions.ToList();
        var frame = generator.DeclareLocal(typeof(Quaternion));
        var stockUp = AccessTools.PropertyGetter(typeof(Vector3), nameof(Vector3.up));
        var y = AccessTools.Field(typeof(Vector3), nameof(Vector3.y));
        var linear = AccessTools.PropertySetter(typeof(Rigidbody), nameof(Rigidbody.linearVelocity));
        var look = AccessTools.Method(typeof(Quaternion), nameof(Quaternion.LookRotation), new[] { typeof(Vector3), typeof(Vector3) });
        var rotation = AccessTools.PropertyGetter(typeof(Rigidbody), nameof(Rigidbody.rotation));
        var move = AccessTools.Method(typeof(Vector3), nameof(Vector3.MoveTowards), new[] { typeof(Vector3), typeof(Vector3), typeof(float) });
        var holder = AccessTools.Field(typeof(PhysGrabber), nameof(PhysGrabber.playerAvatar));
        var transform = AccessTools.PropertyGetter(typeof(Component), nameof(Component.transform));
        var position = AccessTools.PropertyGetter(typeof(Transform), nameof(Transform.position));

        // The stock basket and follow-target checks take the avatar's render pose,
        // which can trail the remote tug input on a climb. Read the received feet
        // sample before interpolation for both, and leave the local path native.
        var feetReads = Enumerable.Range(2, code.Count - 2).Where(index => code[index].Calls(position) &&
            code[index - 1].Calls(transform) && code[index - 2].LoadsField(holder)).ToArray();
        if (feetReads.Length != 2)
            throw new InvalidOperationException("Could not bind the stock cart holder's received feet.");
        foreach (int index in feetReads)
        {
            code[index - 1].opcode = OpCodes.Nop;
            code[index - 1].operand = null;
            code[index].opcode = OpCodes.Call;
            code[index].operand = AccessTools.DeclaredMethod(typeof(CoopPortalCargo), nameof(CoopPortalCargo.CartHolderFeet));
        }

        void Replace(Func<CodeInstruction, bool> matches, int expectedCount, int occurrence, string helper)
        {
            var indices = Enumerable.Range(0, code.Count).Where(index => matches(code[index])).ToArray();
            if (indices.Length != expectedCount)
                throw new InvalidOperationException($"The native cart steering binding for {helper} changed.");
            int index = indices[occurrence];
            var frameArgument = new CodeInstruction(OpCodes.Ldloc, frame);
            code[index].MoveLabelsTo(frameArgument);
            code[index].opcode = OpCodes.Call;
            code[index].operand = AccessTools.DeclaredMethod(typeof(CoopCartSteering), helper);
            code.Insert(index, frameArgument);
        }

        // The first up offsets the player point used by the stock basket test. The
        // second is the reference for LookRotation after its direction is framed.
        Replace(instruction => instruction.Calls(stockUp), 2, 0, nameof(UpAxis));
        Replace(instruction => instruction.LoadsField(y), 3, 0, nameof(VerticalSpeed));
        // This is the stock write that restores vertical speed after moving toward
        // the puller. The other writes move towards the puller and clamp speed.
        Replace(instruction => instruction.Calls(linear), 3, 1, nameof(RestoreVerticalSpeed));
        Replace(instruction => instruction.Calls(look), 1, 0, nameof(LookInFrame));
        Replace(instruction => instruction.Calls(rotation), 1, 0, nameof(RotationInFrame));
        Replace(instruction => instruction.Calls(move), 2, 1, nameof(MoveSpinInWorld));

        code.InsertRange(0, new[]
        {
            new CodeInstruction(OpCodes.Ldarg_0),
            new CodeInstruction(OpCodes.Call, AccessTools.DeclaredMethod(typeof(CoopCartSteering), nameof(SteerFrame))),
            new CodeInstruction(OpCodes.Stloc, frame)
        });
        return code;
    }

    private static Quaternion SteerFrame(PhysGrabCart cart) =>
        CoopActorGravity.TryGetCartUp(Body(cart), out var up) && Vector3.Dot(up, Vector3.up) < .99999f
            ? Quaternion.FromToRotation(Vector3.up, up) : Quaternion.identity;

    private static Vector3 UpAxis(Quaternion frame) => frame * Vector3.up;

    private static float VerticalSpeed(Vector3 velocity, Quaternion frame) => Vector3.Dot(velocity, UpAxis(frame));

    private static void RestoreVerticalSpeed(Rigidbody body, Vector3 stockVelocity, Quaternion frame)
    {
        Vector3 up = UpAxis(frame);
        body.linearVelocity = frame.Equals(Quaternion.identity) ? stockVelocity :
            Vector3.ProjectOnPlane(body.linearVelocity, up) + up * stockVelocity.y;
    }

    private static Quaternion LookInFrame(Vector3 direction, Vector3 up, Quaternion frame)
    {
        Vector3 heading = Quaternion.Inverse(frame) * direction;
        if (!frame.Equals(Quaternion.identity))
        {
            Vector3 planar = Vector3.ProjectOnPlane(heading, up);
            if (planar.sqrMagnitude > .000001f) heading = planar;
        }
        return Quaternion.LookRotation(heading, up);
    }

    private static Quaternion RotationInFrame(Rigidbody body, Quaternion frame) => Quaternion.Inverse(frame) * body.rotation;

    private static Vector3 MoveSpinInWorld(Vector3 current, Vector3 target, float delta, Quaternion frame) =>
        Vector3.MoveTowards(current, frame * target, delta);
}
