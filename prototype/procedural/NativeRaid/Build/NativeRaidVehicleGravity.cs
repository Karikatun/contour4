using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Contour4.NativeRaid.Runtime;
using HarmonyLib;
using UnityEngine;

namespace Contour4.NativeRaid;

internal static class NativeRaidVehicleGravity
{
    private static readonly AccessTools.FieldRef<ItemVehicle, Rigidbody> Body =
        AccessTools.FieldRefAccess<ItemVehicle, Rigidbody>("rb");
    private static readonly AccessTools.FieldRef<ItemVehicle, float> LoopTime =
        AccessTools.FieldRefAccess<ItemVehicle, float>("loopModeOverrideTimer");
    private static readonly AccessTools.FieldRef<ItemVehicle, float> WallAheadScale =
        AccessTools.FieldRefAccess<ItemVehicle, float>("wallAheadScale");
    private static readonly FieldInfo VerticalComponent = AccessTools.Field(typeof(Vector3), nameof(Vector3.y));
    private static readonly MethodInfo VectorUp = AccessTools.PropertyGetter(typeof(Vector3), nameof(Vector3.up));
    private static readonly MethodInfo VectorDown = AccessTools.PropertyGetter(typeof(Vector3), nameof(Vector3.down));
    private static readonly MethodInfo WorldGravity = AccessTools.PropertyGetter(typeof(Physics), nameof(Physics.gravity));
    private static readonly MethodInfo LocalScale = AccessTools.PropertyGetter(typeof(Transform), nameof(Transform.localScale));
    private static readonly ConstructorInfo VectorConstructor = AccessTools.Constructor(typeof(Vector3),
        new[] { typeof(float), typeof(float), typeof(float) });
    private static readonly MethodInfo VehicleForce = AccessTools.DeclaredMethod(typeof(ItemVehicle), "VehicleAddForce");
    private static readonly Action<ItemVehicle, Vector3, ForceMode> AddVehicleForce =
        AccessTools.MethodDelegate<Action<ItemVehicle, Vector3, ForceMode>>(VehicleForce);
    private static readonly ConditionalWeakTable<ItemVehicle, SurfaceFrame> Frames = new();

    internal static void Install(Harmony harmony)
    {
        var vehicle = typeof(ItemVehicle);
        foreach (var (name, postfix) in new[] { ("get_VehicleUp", nameof(ApplyUp)), ("get_VehicleDown", nameof(ApplyDown)) })
            harmony.Patch(AccessTools.DeclaredMethod(vehicle, name), postfix: Hook(postfix));
        foreach (var name in new[]
        {
            "UpdatePhysicsState", "ApplyVehicleMovement", "ApplyVehicleStabilization", "ApplyVehicleSteering",
            "ApplyVehicleAirborne", "ApplyVehicleWheelForces", "ApplyWheelGrounding", "ApplySlopeDownforce",
            "ApplyStairApproachAssist", "ApplyLandingAlign", "ApplyRampBoost", "ApplySeatedPlayerForces",
            "UpdateSteering", "PerformGroundCheck", "UpdateWallAheadDetection", "FilterUpwardForce"
        })
            harmony.Patch(AccessTools.DeclaredMethod(vehicle, name), transpiler: Hook(nameof(BindSurfaceAxes)));
        foreach (var name in new[] { "ApplyVelocityLimits", "SetDriftingLocal", "UpdateDriftSpeedSampling", "UpdateDriftExitDelay" })
            harmony.Patch(AccessTools.DeclaredMethod(vehicle, name), transpiler: Hook(nameof(BindLocalVelocity)));
        harmony.Patch(AccessTools.DeclaredMethod(vehicle, "ApplyVehicleDrift"), transpiler: Hook(nameof(BindDriftFrame)));
    }

    private static HarmonyMethod Hook(string name) => new(typeof(NativeRaidVehicleGravity), name);

    private sealed class SurfaceFrame
    {
        internal double Stamp = double.NaN;
        internal RaidNavigationContext Raid;
        internal Vector3 Up;
        internal Quaternion Rotation, Inverse;
    }

    private static SurfaceFrame Frame(ItemVehicle vehicle)
    {
        var current = RaidNavigation.Current;
        if (current == null || !current.Navigation || !vehicle || LoopTime(vehicle) > 0 ||
            vehicle.gameObject.scene != current.Navigation.gameObject.scene || !Body(vehicle))
            return null;

        var frame = Frames.GetValue(vehicle, _ => new SurfaceFrame());
        double stamp = Time.inFixedTimeStep ? Time.fixedTimeAsDouble : -Time.frameCount;
        if (stamp != frame.Stamp || frame.Raid != current)
        {
            frame.Stamp = stamp;
            frame.Raid = current;
            frame.Up = current.Navigation.TryGetComponent(out RaidAssembly raid) &&
                raid.TryActorUp(Body(vehicle).worldCenterOfMass, allowsHandOnly: false, out var up) ? up : Vector3.up;
            if (Vector3.Dot(frame.Up, Vector3.up) < .99999f)
            {
                frame.Rotation = Quaternion.FromToRotation(Vector3.up, frame.Up);
                frame.Inverse = Quaternion.Inverse(frame.Rotation);
            }
        }
        return Vector3.Dot(frame.Up, Vector3.up) < .99999f ? frame : null;
    }

    private static void ApplyUp(ItemVehicle __instance, ref Vector3 __result) =>
        __result = Frame(__instance)?.Up ?? __result;

    private static void ApplyDown(ItemVehicle __instance, ref Vector3 __result)
    {
        if (Frame(__instance) is { } frame) __result = -frame.Up;
    }

    private static Vector3 SurfaceUp(ItemVehicle vehicle) => Frame(vehicle)?.Up ?? Vector3.up;
    private static Vector3 SurfaceDown(ItemVehicle vehicle) => -SurfaceUp(vehicle);
    private static float ReadHeight(Vector3 vector, ItemVehicle vehicle) =>
        Frame(vehicle) is { } frame ? Vector3.Dot(vector, frame.Up) : vector.y;

    private static void SetHeight(ref Vector3 vector, float height, ItemVehicle vehicle)
    {
        if (Frame(vehicle) is { } frame)
            vector += frame.Up * (height - Vector3.Dot(vector, frame.Up));
        else
            vector.y = height;
    }

    private static void ScaleWallPitch(ref Vector3 vector, ItemVehicle vehicle) =>
        SetHeight(ref vector, ReadHeight(vector, vehicle) * WallAheadScale(vehicle), vehicle);

    private static Vector3 ToUpright(Vector3 vector, ItemVehicle vehicle) =>
        Frame(vehicle) is { } frame ? frame.Inverse * vector : vector;

    private static Vector3 ToSurface(Vector3 vector, ItemVehicle vehicle) =>
        Frame(vehicle) is { } frame ? frame.Rotation * vector : vector;

    private static Vector3 SeatEulerAngles(Transform transform, ItemVehicle vehicle) =>
        Frame(vehicle) is { } frame ? (frame.Inverse * transform.rotation).eulerAngles : transform.eulerAngles;

    private static Vector3 AxisVelocity(float x, float y, float z, ItemVehicle vehicle) =>
        ToSurface(new Vector3(x, y, z), vehicle);

    private static Vector3 ReadLinearVelocity(Rigidbody body, ItemVehicle vehicle) =>
        ToUpright(body.linearVelocity, vehicle);

    private static void WriteLinearVelocity(Rigidbody body, Vector3 velocity, ItemVehicle vehicle) =>
        body.linearVelocity = ToSurface(velocity, vehicle);

    private static void RotateTarget(ref Vector3 target, ItemVehicle vehicle) => target = ToSurface(target, vehicle);

    private static void ApplyDriftForce(ItemVehicle vehicle, Vector3 force, ForceMode mode) =>
        AddVehicleForce(vehicle, ToSurface(force, vehicle), mode);

    private static IEnumerable<CodeInstruction> BindSurfaceAxes(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        var code = instructions.ToList();
        var name = original.Name;
        // Preserve the magnitude of global gravity and measurements of local wheel scales.
        var upCalls = code.Where(instruction => instruction.Calls(VectorUp)).ToArray();
        var downCalls = code.Where(instruction => instruction.Calls(VectorDown)).ToArray();
        var writes = code.Where(instruction => instruction.StoresField(VerticalComponent)).ToArray();
        var reads = code.Where((instruction, i) => instruction.LoadsField(VerticalComponent) && i > 0 &&
            !code[i - 1].Calls(WorldGravity) && !code[i - 1].Calls(LocalScale)).ToArray();
        if (name == "ApplyVehicleSteering")
        {
            // Stock computes the camera yaw in the horizontal frame. Bring the
            // synthesized heading back before the steering spring consumes it.
            var aim = AccessTools.DeclaredPropertyGetter(typeof(ItemVehicle), "ControlCameraForward");
            InsertAfter(code, code.Single(instruction => instruction.Calls(aim)), nameof(ToUpright));
            var target = code.Single(instruction => instruction.opcode == OpCodes.Call &&
                Equals(instruction.operand, VectorConstructor));
            var slot = code.Take(code.IndexOf(target)).Last(instruction => instruction.opcode == OpCodes.Ldloca_S);
            int following = code.IndexOf(target) + 1;
            code.InsertRange(following, new[]
            {
                new CodeInstruction(slot.opcode, slot.operand),
                new CodeInstruction(OpCodes.Ldarg_0),
                Call(nameof(RotateTarget))
            });
            writes = writes.Skip(1).ToArray();
        }
        else if (name == "ApplyVehicleMovement")
        {
            // This method also scales the pitch in-place through an address of y.
            var vertical = code.Single(instruction => instruction.LoadsField(VerticalComponent, byAddress: true));
            int index = code.IndexOf(vertical);
            var scale = code.GetRange(index, 7);
            if (scale[1].opcode != OpCodes.Dup || scale[2].opcode != OpCodes.Ldind_R4 ||
                !scale[4].LoadsField(AccessTools.Field(typeof(ItemVehicle), "wallAheadScale")) ||
                scale[5].opcode != OpCodes.Mul || scale[6].opcode != OpCodes.Stind_R4)
                throw new InvalidOperationException("The stock vehicle wall pitch binding changed.");
            code.RemoveRange(index + 1, scale.Count - 1);
            Replace(code, vertical, nameof(ScaleWallPitch));
            foreach (var impulse in code.Where(instruction => instruction.opcode == OpCodes.Newobj &&
                Equals(instruction.operand, VectorConstructor)).ToArray())
                Replace(code, impulse, nameof(AxisVelocity));
        }
        else if (name == "ApplySeatedPlayerForces")
        {
            // The stock mounting gate checks the vehicle's bank against a
            // ten-degree limit. Measure that bank against the current deck.
            var euler = AccessTools.PropertyGetter(typeof(Transform), nameof(Transform.eulerAngles));
            int bank = code.FindIndex(instruction => instruction.Calls(euler));
            var roll = AccessTools.Field(typeof(Vector3), nameof(Vector3.z));
            if (bank < 0 || bank + 1 >= code.Count || !code[bank + 1].LoadsField(roll) ||
                code.Count(instruction => instruction.Calls(euler)) != 1)
                throw new InvalidOperationException("The stock vehicle mounting bank binding changed.");
            Replace(code, code[bank], nameof(SeatEulerAngles));
        }
        foreach (var instruction in upCalls) Replace(code, instruction, nameof(SurfaceUp));
        foreach (var instruction in downCalls) Replace(code, instruction, nameof(SurfaceDown));
        foreach (var instruction in writes) Replace(code, instruction, nameof(SetHeight));
        foreach (var instruction in reads) Replace(code, instruction, nameof(ReadHeight));
        return code;
    }

    private static IEnumerable<CodeInstruction> BindLocalVelocity(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        var code = instructions.ToList();
        var read = AccessTools.PropertyGetter(typeof(Rigidbody), nameof(Rigidbody.linearVelocity));
        var write = AccessTools.PropertySetter(typeof(Rigidbody), nameof(Rigidbody.linearVelocity));
        var forward = AccessTools.PropertyGetter(typeof(Transform), nameof(Transform.forward));
        var up = AccessTools.PropertyGetter(typeof(Transform), nameof(Transform.up));
        bool limits = original.Name == "ApplyVelocityLimits";
        bool driftExit = original.Name == "UpdateDriftExitDelay";
        // Only the speed restoration in drift exit works in local coordinates.
        // The boost direction is a world vector shared with the effect RPC.
        var exitDirection = driftExit ? code.Where((op, i) => op.Calls(forward) && i + 1 < code.Count &&
            code[i + 1].opcode == OpCodes.Stloc_0).Single() : null;
        foreach (var op in code.ToArray())
        {
            if (op.Calls(read)) Replace(code, op, nameof(ReadLinearVelocity));
            else if (op.Calls(write)) Replace(code, op, nameof(WriteLinearVelocity));
            else if (op == exitDirection || limits && (op.Calls(forward) || op.Calls(up)))
                InsertAfter(code, op, nameof(ToUpright));
        }
        return code;
    }

    private static IEnumerable<CodeInstruction> BindDriftFrame(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        var code = instructions.ToList();
        var input = AccessTools.DeclaredPropertyGetter(typeof(ItemVehicle), "ControlCameraForward");
        var read = AccessTools.PropertyGetter(typeof(Rigidbody), nameof(Rigidbody.linearVelocity));
        var write = AccessTools.PropertySetter(typeof(Rigidbody), nameof(Rigidbody.linearVelocity));
        var forward = AccessTools.PropertyGetter(typeof(Transform), nameof(Transform.forward));
        var up = AccessTools.PropertyGetter(typeof(Transform), nameof(Transform.up));
        var measuredVelocity = AccessTools.Field(typeof(FakeVelocities), "velocity");
        var local = generator.DeclareLocal(typeof(Vector3));
        // Drift constructs and edits several horizontal vectors by component.
        // Run that stock math upright and convert only the world-space boundaries.
        foreach (var op in code.ToArray())
        {
            if (op.Calls(read)) Replace(code, op, nameof(ReadLinearVelocity));
            else if (op.Calls(write)) Replace(code, op, nameof(WriteLinearVelocity));
            else if (op.Calls(input) || op.Calls(forward) || op.Calls(up)) InsertAfter(code, op, nameof(ToUpright));
            else if (op.Calls(VehicleForce)) op.operand = Call(nameof(ApplyDriftForce)).operand;
            else if (op.LoadsField(measuredVelocity, byAddress: true))
            {
                op.opcode = OpCodes.Ldfld;
                code.InsertRange(code.IndexOf(op) + 1, new[]
                {
                    new CodeInstruction(OpCodes.Ldarg_0), Call(nameof(ToUpright)),
                    new CodeInstruction(OpCodes.Stloc, local), new CodeInstruction(OpCodes.Ldloca, local)
                });
            }
        }
        return code;
    }

    private static void Replace(List<CodeInstruction> code, CodeInstruction op, string name)
    {
        var argument = new CodeInstruction(OpCodes.Ldarg_0);
        op.MoveLabelsTo(argument);
        code.Insert(code.IndexOf(op), argument);
        op.opcode = OpCodes.Call;
        op.operand = Call(name).operand;
    }

    private static void InsertAfter(List<CodeInstruction> code, CodeInstruction op, string name) =>
        code.InsertRange(code.IndexOf(op) + 1, new[] { new CodeInstruction(OpCodes.Ldarg_0), Call(name) });

    private static CodeInstruction Call(string name) =>
        new(OpCodes.Call, AccessTools.DeclaredMethod(typeof(NativeRaidVehicleGravity), name));
}
