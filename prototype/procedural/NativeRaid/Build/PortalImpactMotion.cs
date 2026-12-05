using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Photon.Pun;
using UnityEngine;

namespace Contour4.NativeRaid;

internal static class PortalImpactMotion
{
    private static readonly AccessTools.FieldRef<PhysGrabObject, PhysGrabObjectImpactDetector> Detector =
        AccessTools.FieldRefAccess<PhysGrabObject, PhysGrabObjectImpactDetector>("impactDetector");
    private static readonly AccessTools.FieldRef<PhysGrabObjectImpactDetector, Vector3> PreviousVelocity =
        AccessTools.FieldRefAccess<PhysGrabObjectImpactDetector, Vector3>("previousVelocity");
    private static readonly AccessTools.FieldRef<PhysGrabObjectImpactDetector, Vector3> PreviousAngularVelocity =
        AccessTools.FieldRefAccess<PhysGrabObjectImpactDetector, Vector3>("previousAngularVelocity");
    private static readonly AccessTools.FieldRef<PhysGrabObjectImpactDetector, Vector3> PreviousVelocityRaw =
        AccessTools.FieldRefAccess<PhysGrabObjectImpactDetector, Vector3>("previousVelocityRaw");
    private static readonly AccessTools.FieldRef<PhysGrabObjectImpactDetector, Vector3> EarlierVelocityRaw =
        AccessTools.FieldRefAccess<PhysGrabObjectImpactDetector, Vector3>("previousPreviousVelocityRaw");
    private static readonly AccessTools.FieldRef<PhysGrabObjectImpactDetector, Vector3> PreviousPosition =
        AccessTools.FieldRefAccess<PhysGrabObjectImpactDetector, Vector3>("prevPos");
    private static readonly AccessTools.FieldRef<PhysGrabObjectImpactDetector, Quaternion> PreviousRotation =
        AccessTools.FieldRefAccess<PhysGrabObjectImpactDetector, Quaternion>("prevRot");
    private static readonly AccessTools.FieldRef<PhysGrabObjectImpactDetector, Vector3> PreviousSlidingPosition =
        AccessTools.FieldRefAccess<PhysGrabObjectImpactDetector, Vector3>("previousSlidingPosition");

    private sealed class SyntheticMotion
    {
        internal double Step;
        internal Vector3 Velocity, Spin;
    }

    private sealed class StopTrace
    {
        internal double Time;
        internal int View;
        internal Vector3 Frame;
    }

    private static readonly ConditionalWeakTable<PhysGrabObjectImpactDetector, SyntheticMotion> Changes = new();
    private static readonly ConditionalWeakTable<PhysGrabObjectImpactDetector, StopTrace> StopTraces = new();

    internal static void Install(Harmony harmony)
    {
        harmony.CreateClassProcessor(typeof(MeasureImpact)).Patch();
        harmony.CreateClassProcessor(typeof(StopContact)).Patch();
        harmony.CreateClassProcessor(typeof(TraceBreak)).Patch();
    }

    // The stock detector spends its measured impact on OnCollisionStay. A
    // refused transfer still holds the object against a real PhysX collider,
    // but that synthetic surface must never spend the impact. The separate
    // stay callback for a simultaneous jamb, floor or object remains native.
    [HarmonyPatch(typeof(PhysGrabObjectImpactDetector), "OnCollisionStay")]
    private static class StopContact
    {
        private static bool Prefix(Collision __0) => !CoopPortalStopContact.IsStop(__0.collider);
    }

    private static PhysGrabObjectImpactDetector For(Rigidbody body) =>
        body && body.TryGetComponent<PhysGrabObject>(out var actor) && actor.rb == body ? Detector(actor) : null;

    internal static void TraceStop(Rigidbody body, Transform frame, Vector3 impulse)
    {
        if (NativeRaidFeature.MapDiagnostics is not { } diagnostics || !frame ||
            !body.TryGetComponent<ValuableObject>(out _) || !body.TryGetComponent<PhotonView>(out var view) ||
            view.ViewID <= 0 || For(body) is not { } detector || !detector) return;

        var trace = StopTraces.GetValue(detector, static _ => new StopTrace());
        trace.Time = Time.timeAsDouble;
        trace.View = view.ViewID;
        trace.Frame = frame.position;
        diagnostics.LogInfo($"[Contour4 Portal Impact] stop actor={PhotonNetwork.LocalPlayer?.ActorNumber} " +
            $"view={trace.View} photonOwner={view.OwnerActorNr} frame={trace.Frame:F3} impulse={impulse:F3} " +
            $"serverTime={PhotonNetwork.ServerTimestamp}");
    }

    [HarmonyPatch(typeof(PhysGrabObjectImpactDetector), "BreakRPC")]
    private static class TraceBreak
    {
        private static void Postfix(PhysGrabObjectImpactDetector __instance, float __0, Vector3 __1, int __2,
            bool __3, PhotonMessageInfo __4)
        {
            if (!__3 || !PhotonNetwork.InRoom || __4.Sender != PhotonNetwork.MasterClient ||
                NativeRaidFeature.MapDiagnostics is not { } diagnostics ||
                !StopTraces.TryGetValue(__instance, out var trace)) return;

            double elapsed = Time.timeAsDouble - trace.Time;
            if (elapsed > .5d) return;
            diagnostics.LogInfo($"[Contour4 Portal Impact] BreakRPC actor={PhotonNetwork.LocalPlayer?.ActorNumber} " +
                $"view={trace.View} lastStopFrame={trace.Frame:F3} sinceStop={elapsed:F3}s contact={__1:F3} " +
                $"level={__2} valueLost={__0:F0} serverTime={PhotonNetwork.ServerTimestamp}");
        }
    }

    internal static void Reframe(Rigidbody body, NativeRaidPortalCargo.Motion motion)
    {
        var detector = For(body);
        if (!detector) return;

        Quaternion turn = motion.Rotation;
        PreviousVelocity(detector) = turn * PreviousVelocity(detector);
        PreviousAngularVelocity(detector) = turn * PreviousAngularVelocity(detector);
        PreviousVelocityRaw(detector) = turn * PreviousVelocityRaw(detector);
        EarlierVelocityRaw(detector) = turn * EarlierVelocityRaw(detector);
        PreviousPosition(detector) = motion.Map(PreviousPosition(detector));
        PreviousRotation(detector) = turn * PreviousRotation(detector);
        PreviousSlidingPosition(detector) = motion.Map(PreviousSlidingPosition(detector));
        if (Changes.TryGetValue(detector, out var change))
        {
            change.Velocity = turn * change.Velocity;
            change.Spin = turn * change.Spin;
        }
    }

    internal static void RecordSyntheticMotion(Rigidbody body, Vector3 velocity, Vector3 spin)
    {
        if (velocity == Vector3.zero && spin == Vector3.zero) return;
        var detector = For(body);
        if (!detector) return;
        var change = Changes.GetValue(detector, static _ => new SyntheticMotion());
        double now = Time.fixedTimeAsDouble;
        if (now - change.Step > Time.fixedDeltaTime * 1.5)
        {
            change.Velocity = Vector3.zero;
            change.Spin = Vector3.zero;
        }
        change.Step = now;
        change.Velocity += velocity;
        change.Spin += spin;
    }

    private static bool HasCurrentChange(PhysGrabObjectImpactDetector detector, out SyntheticMotion change) =>
        Changes.TryGetValue(detector, out change) && Time.fixedTimeAsDouble - change.Step <= Time.fixedDeltaTime * 1.5;

    private static Vector3 ImpactVelocity(Vector3 native, PhysGrabObjectImpactDetector detector) =>
        HasCurrentChange(detector, out var change) ? native - change.Velocity : native;

    private static Vector3 ImpactSpin(Vector3 native, PhysGrabObjectImpactDetector detector) =>
        HasCurrentChange(detector, out var change) ? native - change.Spin : native;

    [HarmonyPatch(typeof(PhysGrabObjectImpactDetector), "FixedUpdate")]
    private static class MeasureImpact
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var dt = AccessTools.PropertyGetter(typeof(Time), nameof(Time.fixedDeltaTime));
            var previous = AccessTools.Field(typeof(PhysGrabObjectImpactDetector), "previousVelocity");
            var angular = AccessTools.PropertyGetter(typeof(Rigidbody), nameof(Rigidbody.angularVelocity));
            var linear = AccessTools.PropertyGetter(typeof(Rigidbody), nameof(Rigidbody.linearVelocity));
            int linearSample = -1;
            int angularSample = -1;
            for (int i = 0; i + 1 < code.Count; i++)
            {
                // The native impact calculation precedes the write of the unmodified
                // rigidbody samples for the next tick. The basket's own motion is stock.
                if (code[i].LoadsField(previous, byAddress: true)) break;
                if (!code[i + 1].Calls(dt)) continue;
                if (code[i].Calls(linear)) linearSample = i;
                if (code[i].Calls(angular)) angularSample = i;
            }
            if (linearSample < 0 || angularSample <= linearSample)
                throw new InvalidOperationException("Stock impact velocity measurements are unavailable.");

            code.InsertRange(angularSample + 1, new[] { new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Call, AccessTools.DeclaredMethod(typeof(PortalImpactMotion), nameof(ImpactSpin))) });
            code.InsertRange(linearSample + 1, new[] { new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Call, AccessTools.DeclaredMethod(typeof(PortalImpactMotion), nameof(ImpactVelocity))) });
            return code;
        }

        private static void Postfix(PhysGrabObjectImpactDetector __instance) => Changes.Remove(__instance);
    }
}
