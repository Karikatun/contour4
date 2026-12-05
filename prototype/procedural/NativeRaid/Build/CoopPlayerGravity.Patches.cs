using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace Contour4.NativeRaid;

internal sealed partial class CoopPlayerGravity
{
    internal static void Install(Harmony harmony)
    {
        foreach (var patch in new[] { typeof(ControllerStep), typeof(ControllerLanding), typeof(PlatformVelocity),
            typeof(PlatformCarry), typeof(CollisionProbe), typeof(StandProbe), typeof(CameraFollow), typeof(CameraLook),
            typeof(NativeRaidPlayerPose.PortalHorizon), typeof(NativeRaidPlayerPose.ClearPortalHorizon),
            typeof(AvatarGroundProbe), typeof(AvatarVisuals), typeof(DeathHeadSpawn), typeof(DeathCamera) })
            harmony.CreateClassProcessor(patch).Patch();
    }

    private bool Tilted => (frame.Up - Vector3.up).sqrMagnitude >= 1e-8f;

    private static float Vertical(Vector3 value, PlayerController controller) =>
        For(controller) is { } local && local.Tilted ? local.frame.Vertical(value) : value.y;

    private static Vector3 VerticalForce(Vector3 force, PlayerController controller) =>
        For(controller) is { } local && local.Tilted ? local.frame.ReorientVertical(force) : force;

    private static Quaternion Turn(Quaternion yaw, PlayerController controller)
    {
        if (For(controller) is not { } local || !local.Tilted) return yaw;
        Quaternion rotation = local.frame.Rotation * yaw;
        local.body.rotation = rotation;
        return rotation;
    }

    private static Vector3 Down(PlayerController controller) =>
        For(controller) is { } local && local.Tilted ? -local.frame.Up : Vector3.down;

    private static MethodInfo Helper(string name) => AccessTools.Method(typeof(CoopPlayerGravity), name);

    private static bool IsFloat(CodeInstruction instruction, float expected) =>
        instruction.opcode == OpCodes.Ldc_R4 && instruction.operand is float value && value == expected;

    private static void InstallAdapters(List<CodeInstruction> code,
        IEnumerable<(int Index, string Helper, bool Replace)> adapters)
    {
        foreach (var (index, helper, replace) in adapters.OrderByDescending(adapter => adapter.Index))
        {
            var load = new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(code[index]).MoveBlocksFrom(code[index]);
            var call = new CodeInstruction(OpCodes.Call, Helper(helper));
            if (replace) code[index] = call;
            else code.Insert(index, call);
            code.Insert(index, load);
        }
    }

    [HarmonyPatch(typeof(PlayerController), "FixedUpdate")]
    private static class ControllerStep
    {
        // The solo ring and spherical patches recognize the original jump/force
        // sequences. Insert the co-op basis conversions after those patches bind.
        [HarmonyPriority(Priority.Last)]
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var custom = AccessTools.Field(typeof(PlayerController), "CustomGravity");
            var up = AccessTools.PropertyGetter(typeof(Vector3), nameof(Vector3.up));
            var down = AccessTools.PropertyGetter(typeof(Vector3), nameof(Vector3.down));
            var y = AccessTools.Field(typeof(Vector3), nameof(Vector3.y));
            var velocity = AccessTools.PropertyGetter(typeof(Rigidbody), nameof(Rigidbody.linearVelocity));
            var rotate = AccessTools.PropertySetter(typeof(Transform), nameof(Transform.rotation));
            var subtract = AccessTools.Method(typeof(Vector3), "op_Subtraction");
            var vector = AccessTools.Constructor(typeof(Vector3), new[] { typeof(float), typeof(float), typeof(float) });
            var capture = AccessTools.Method(typeof(NativeRaidGravity), nameof(NativeRaidGravity.CaptureFallImpulse));
            var adapters = new List<(int Index, string Helper, bool Replace)>();

            for (int i = 1; i < code.Count; i++)
            {
                if (code[i - 1].opcode == OpCodes.Ldloc_0 &&
                    (code[i].Calls(rotate) || code[i].operand is MethodInfo { Name: "TurnController", DeclaringType.Name: "NativeJumpMotion" }))
                    adapters.Add((i, nameof(Turn), false));
                if (code[i - 1].Calls(velocity) && code[i].LoadsField(y))
                    adapters.Add((i, nameof(Vertical), true));
                if (code[i].Calls(down))
                    adapters.Add((i, nameof(Down), true));
                if (i + 5 < code.Count && code[i].Calls(up) && code[i + 4].Calls(subtract) &&
                    code[i + 5].opcode == OpCodes.Ldc_I4_1)
                    adapters.Add((i + 5, nameof(VerticalForce), false));
                if (i < 3 || i + 3 >= code.Count || code[i].opcode != OpCodes.Newobj ||
                    !Equals(code[i].operand, vector)) continue;
                if (IsFloat(code[i - 3], 0) && IsFloat(code[i - 2], -15) && IsFloat(code[i - 1], 0) &&
                    code[i + 1].opcode == OpCodes.Ldc_I4_0)
                    adapters.Add((i + 1, nameof(VerticalForce), false));
                // Match both the normal and reduced native fall impulses, on
                // either side of installation of the solo spherical patch.
                if (i >= 9 && IsFloat(code[i - 1], 0) &&
                    (code[i - 5].LoadsField(custom) || code[i - 7].LoadsField(custom)))
                {
                    int mode = i + (code[i + 2].Calls(capture) ? 3 : 1);
                    if (code[mode].opcode == OpCodes.Ldc_I4_1)
                        adapters.Add((mode, nameof(VerticalForce), false));
                }
            }

            if (adapters.Count != 7 || adapters.GroupBy(adapter => adapter.Index).Any(group => group.Count() != 1))
                throw new InvalidOperationException("Could not bind the co-op player controller's stock force and rotation sites.");
            InstallAdapters(code, adapters);
            return code;
        }

        private static void Postfix(PlayerController __instance)
        {
            if (For(__instance) is not { } local || !local.Tilted || local.body.isKinematic || !local.body.useGravity) return;
            local.body.AddForce(local.frame.CorrectAcceleration(Physics.gravity), ForceMode.Acceleration);
        }
    }

    [HarmonyPatch(typeof(PlayerController), "Update")]
    private static class ControllerLanding
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var y = AccessTools.Field(typeof(Vector3), nameof(Vector3.y));
            var tumbleVelocity = AccessTools.Field(typeof(PhysGrabObject), "rbVelocity");
            var velocity = AccessTools.PropertyGetter(typeof(Rigidbody), nameof(Rigidbody.linearVelocity));
            var adapters = new List<(int Index, string Helper, bool Replace)>();
            for (int i = 1; i < code.Count; i++)
            {
                if (!code[i].LoadsField(y)) continue;
                if (code[i - 1].LoadsField(tumbleVelocity, true)) code[i - 1].opcode = OpCodes.Ldfld;
                else if (!code[i - 1].Calls(velocity)) continue;
                adapters.Add((i, nameof(Vertical), true));
            }
            if (adapters.Count != 2)
                throw new InvalidOperationException("Could not bind the co-op player landing velocity.");
            InstallAdapters(code, adapters);
            return code;
        }
    }

    [HarmonyPatch(typeof(PlayerController), "PlatformVelocityHorizontal")]
    private static class PlatformVelocity
    {
        private static bool Prefix(PlayerController __instance, float ___platformVelocityTimer,
            Vector3 ___platformVelocity, ref Vector3 __result)
        {
            if (For(__instance) is not { } local || !local.Tilted) return true;
            __result = ___platformVelocityTimer > 0f
                ? Vector3.ProjectOnPlane(___platformVelocity, local.frame.Up) : Vector3.zero;
            return false;
        }
    }

    [HarmonyPatch(typeof(PlayerController), "PlatformCarryIdle")]
    private static class PlatformCarry
    {
        private static bool Prefix(PlayerController __instance, Vector3 __0, float ___platformVelocityTimer)
        {
            if (For(__instance) is not { } local || !local.Tilted) return true;
            if (___platformVelocityTimer > 0f)
                local.body.AddForce(__0 - Vector3.ProjectOnPlane(local.body.linearVelocity, local.frame.Up),
                    ForceMode.VelocityChange);
            return false;
        }
    }

    [HarmonyPatch(typeof(PlayerCollisionController), "Update")]
    private static class CollisionProbe
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var y = AccessTools.Field(typeof(Vector3), nameof(Vector3.y));
            var position = AccessTools.PropertyGetter(typeof(Transform), nameof(Transform.position));
            var offset = AccessTools.Field(typeof(PlayerCollisionController), "Offset");
            var adapters = new List<(int Index, string Helper, bool Replace)>();
            for (int i = 1; i < code.Count; i++)
            {
                if (code[i].LoadsField(y) && code[i - 1].Calls(position))
                    adapters.Add((i, nameof(FallHeight), true));
                if (code[i].LoadsField(offset))
                    adapters.Add((i + 1, nameof(ProbeOffset), false));
            }
            if (adapters.Count != 5)
                throw new InvalidOperationException("Could not bind the co-op player's stock collision and fall probes.");
            InstallAdapters(code, adapters);
            return code;
        }
    }

    private static CoopPlayerGravity ForCollision(PlayerCollisionController collision)
    {
        var local = For(PlayerController.instance);
        return local && local.owner.CollisionController == collision && local.Tilted ? local : null;
    }
    private static float FallHeight(Vector3 position, PlayerCollisionController collision) =>
        ForCollision(collision) is { } local ? local.frame.Vertical(position) : position.y;
    private static Vector3 ProbeOffset(Vector3 offset, PlayerCollisionController collision) =>
        ForCollision(collision) is { } local ? local.frame.Rotation * offset : offset;

    [HarmonyPatch(typeof(PlayerCollisionStand), "CheckBlocked")]
    private static class StandProbe
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var up = AccessTools.PropertyGetter(typeof(Vector3), nameof(Vector3.up));
            var offset = AccessTools.Field(typeof(PlayerCollisionStand), "Offset");
            var axes = code.Select((instruction, index) => (instruction, index)).Where(site => site.instruction.Calls(up))
                .Select(site => (site.index, nameof(StandUp), true)).ToArray();
            var origins = code.Select((instruction, index) => (instruction, index)).Where(site => site.instruction.LoadsField(offset))
                .Select(site => (site.index + 1, nameof(StandOffset), false)).ToArray();
            if (axes.Length != 3 || origins.Length != 2)
                throw new InvalidOperationException("Could not bind the stock standing capsule's up axis.");
            InstallAdapters(code, axes.Concat(origins));
            return code;
        }
    }

    private static Vector3 StandUp(PlayerCollisionStand stand) =>
        stand == PlayerCollisionStand.instance && For(PlayerController.instance) is { } local ? local.frame.Up : Vector3.up;

    private static Vector3 StandOffset(Vector3 offset, PlayerCollisionStand stand) =>
        stand == PlayerCollisionStand.instance && For(PlayerController.instance) is { } local ? local.frame.Rotation * offset : offset;

    [HarmonyPatch(typeof(CameraPosition), "PlayerPositionGet")]
    private static class CameraFollow
    {
        private static void Postfix(CameraPosition __instance, Transform ___playerTransform, ref Vector3 __result)
        {
            var local = For(PlayerController.instance);
            if (local && local.Tilted && local.cameraPosition == __instance && local.cameraRoot && ___playerTransform)
                __result = local.cameraRoot.InverseTransformPoint(___playerTransform.position);
        }
    }

    [HarmonyPatch]
    private static class CameraLook
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(CameraAim), "Update");
            yield return AccessTools.Method(typeof(CameraAim), "AimTargetSoftRotationGet");
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var look = AccessTools.Method(typeof(Quaternion), nameof(Quaternion.LookRotation), new[] { typeof(Vector3) });
            var adapters = code.Select((instruction, index) => (instruction, index))
                .Where(site => site.instruction.Calls(look))
                .Select(site => (site.index, nameof(Look), true)).ToArray();
            if (adapters.Length != 1)
                throw new InvalidOperationException("Could not bind a stock camera's world target to the co-op camera frame.");
            InstallAdapters(code, adapters);
            return code;
        }
    }

    private static Quaternion Look(Vector3 direction, CameraAim aim)
    {
        var local = For(PlayerController.instance);
        if (local && local.Tilted && local.cameraRoot && aim == local.owner.cameraAim && aim.transform.parent)
            direction = aim.transform.parent.InverseTransformDirection(direction);
        return Quaternion.LookRotation(direction);
    }

    // Owner rotation is already in the stock Photon packet. The receiver uses
    // that same quaternion to move the avatar collider and drive its body spring.
    private static readonly AccessTools.FieldRef<PlayerAvatar, Quaternion> ReceivedRotation =
        AccessTools.FieldRefAccess<PlayerAvatar, Quaternion>("clientRotationCurrent");
    private static readonly AccessTools.FieldRef<PlayerAvatarVisuals, PlayerAvatar> VisualAvatar =
        AccessTools.FieldRefAccess<PlayerAvatarVisuals, PlayerAvatar>("playerAvatar");

    internal static Vector3 AvatarUp(PlayerAvatar avatar)
    {
        if (!active || !active.isActiveAndEnabled || !avatar || !avatar.photonView) return Vector3.up;
        if (avatar.photonView.IsMine)
            return For(PlayerController.instance) is { } local && local.avatar == avatar ? local.frame.Up : Vector3.up;
        return ReceivedRotation(avatar) * Vector3.up;
    }

    private static Vector3 AvatarDown(PlayerAvatar avatar) => -AvatarUp(avatar);
    private static Vector3 SlideUp(PlayerAvatarVisuals visuals) => AvatarUp(VisualAvatar(visuals));

    private SpectateCamera deathCamera;
    private Quaternion deathFrame = Quaternion.identity;

    [HarmonyPatch]
    private static class DeathCamera
    {
        [HarmonyPrefix, HarmonyPatch(typeof(SpectateCamera), "SetDeath")]
        private static void Capture(SpectateCamera __instance, Transform __0)
        {
            var step = active;
            if (!step || !step.isActiveAndEnabled || !step.raid || step.raid.Context == null || !__0) return;
            step.deathCamera = __instance;
            Vector3 previousUp = step.owner ? step.frame.Up : __0.up;
            var up = step.raid.TryPlayerUp(__0.position, previousUp, out var support) ? support : previousUp;
            step.deathFrame = Quaternion.FromToRotation(Vector3.up, up);
        }

        [HarmonyTranspiler, HarmonyPatch(typeof(SpectateCamera), "StateDeath")]
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var orbit = AccessTools.Field(typeof(SpectateCamera), "deathSmoothOrbit");
            var lookAt = AccessTools.Method(typeof(Transform), nameof(Transform.LookAt), new[] { typeof(Vector3) });
            var smoothing = code.Select((instruction, index) => (instruction, index))
                .Where(site => site.instruction.LoadsField(orbit)).Select(site => site.index).ToArray();
            int look = code.FindIndex(instruction => instruction.Calls(lookAt));
            if (smoothing.Length != 2 || look <= smoothing[1] || code.Count(instruction => instruction.Calls(lookAt)) != 1)
                throw new InvalidOperationException("Could not bind the stock death camera's orbit and look-at.");
            // Leave yaw and smoothing in stock local coordinates. Rotate the final
            // orbit and use the same axis for the camera's roll and background.
            InstallAdapters(code, new[] { (smoothing[1] + 1, nameof(DeathOrbit), false), (look, nameof(DeathLook), true) });
            return code;
        }
    }

    private static Quaternion DeathFrame(SpectateCamera camera) =>
        active && active.isActiveAndEnabled && active.raid && active.raid.Context != null && active.deathCamera == camera
            ? active.deathFrame : Quaternion.identity;

    private static Quaternion DeathOrbit(Quaternion orbit, SpectateCamera camera) => DeathFrame(camera) * orbit;

    private static void DeathLook(Transform transform, Vector3 point, SpectateCamera camera) =>
        transform.LookAt(point, DeathFrame(camera) * Vector3.up);

    [HarmonyPatch(typeof(PlayerDeathHead), "Trigger")]
    private static class DeathHeadSpawn
    {
        private static readonly AccessTools.FieldRef<PlayerAvatarCollision, PlayerAvatar> CollisionAvatar =
            AccessTools.FieldRefAccess<PlayerAvatarCollision, PlayerAvatar>("PlayerAvatar");
        private static readonly AccessTools.FieldRef<PlayerAvatarCollision, Transform> Shape =
            AccessTools.FieldRefAccess<PlayerAvatarCollision, Transform>("CollisionTransform");
        private static readonly AccessTools.FieldRef<PlayerAvatarCollision, CapsuleCollider> Capsule =
            AccessTools.FieldRefAccess<PlayerAvatarCollision, CapsuleCollider>("Collider");
        private static readonly AccessTools.FieldRef<PlayerAvatarCollision, Vector3> StockPosition =
            AccessTools.FieldRefAccess<PlayerAvatarCollision, Vector3>("deathHeadPosition");

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var cache = AccessTools.Field(typeof(PlayerAvatarCollision), "deathHeadPosition");
            var capture = AccessTools.Field(typeof(PlayerDeathHead), "triggeredPosition");
            int index = code.FindIndex(instruction => instruction.LoadsField(cache));
            if (index < 0 || index + 1 >= code.Count || !code[index + 1].StoresField(capture) ||
                code.Count(instruction => instruction.LoadsField(cache)) != 1)
                throw new InvalidOperationException("Could not bind the stock death head's trigger position.");
            code[index].opcode = OpCodes.Call;
            code[index].operand = AccessTools.DeclaredMethod(typeof(DeathHeadSpawn), nameof(PositionAtDeath));
            return code;
        }

        private static Vector3 PositionAtDeath(PlayerAvatarCollision collision)
        {
            // Trigger already runs this position capture on the host. At this point
            // PlayerDeathDone has disabled the avatar, so its active controller frame
            // is unavailable. Re-sample the deceased's own support at this pose.
            var step = active;
            if (step && step.isActiveAndEnabled && step.raid && step.raid.Context != null &&
                collision.gameObject.scene == step.gameObject.scene)
            {
                var deceased = CollisionAvatar(collision);
                var shape = Shape(collision);
                var capsule = Capsule(collision);
                if (deceased && shape && capsule)
                {
                    Vector3 origin = shape.position;
                    // For remote avatars this pose has already been applied by
                    // stock Photon synchronization on the host.
                    if (step.raid.TryPlayerUp(origin, deceased.transform.up, out var up) &&
                        (up - Vector3.up).sqrMagnitude >= 1e-8f)
                        return origin + up * (capsule.height * shape.localScale.y - .18f);
                }
            }
            return StockPosition(collision);
        }
    }

    private static Quaternion HeadLook(Vector3 direction, PlayerAvatarVisuals visuals) =>
        Quaternion.LookRotation(direction, AvatarUp(VisualAvatar(visuals)));

    private static Vector3 HeadPitch(Transform eye, PlayerAvatarVisuals visuals)
    {
        Vector3 up = AvatarUp(VisualAvatar(visuals));
        Vector3 angles = eye.eulerAngles;
        if ((up - Vector3.up).sqrMagnitude >= 1e-6f)
            angles.x = Mathf.Repeat(-Mathf.Asin(Mathf.Clamp(Vector3.Dot(eye.forward, up), -1f, 1f)) *
                Mathf.Rad2Deg, 360f);
        return angles;
    }

    [HarmonyPatch(typeof(PlayerAvatar), "Update")]
    private static class AvatarGroundProbe
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var up = AccessTools.PropertyGetter(typeof(Vector3), nameof(Vector3.up));
            var down = AccessTools.PropertyGetter(typeof(Vector3), nameof(Vector3.down));
            var adapters = new List<(int Index, string Helper, bool Replace)>();
            for (int i = 0; i < code.Count; i++)
            {
                if (code[i].Calls(up)) adapters.Add((i, nameof(AvatarUp), true));
                if (code[i].Calls(down)) adapters.Add((i, nameof(AvatarDown), true));
            }
            if (adapters.Count != 2)
                throw new InvalidOperationException("Could not bind the stock avatar's floor probe.");
            InstallAdapters(code, adapters);
            return code;
        }
    }

    [HarmonyPatch(typeof(PlayerAvatarVisuals), "Update")]
    private static class AvatarVisuals
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var up = AccessTools.PropertyGetter(typeof(Vector3), nameof(Vector3.up));
            var springTarget = AccessTools.Field(typeof(PlayerAvatarVisuals), "bodySpringTarget");
            var look = AccessTools.Method(typeof(Quaternion), nameof(Quaternion.LookRotation), new[] { typeof(Vector3) });
            var camera = AccessTools.Method(typeof(PlayerLocalCamera), nameof(PlayerLocalCamera.GetOverrideTransform));
            var euler = AccessTools.PropertyGetter(typeof(Transform), nameof(Transform.eulerAngles));
            var adapters = new List<(int Index, string Helper, bool Replace)>();
            for (int i = 1; i + 2 < code.Count; i++)
            {
                if (code[i].Calls(up) && code[i + 2].StoresField(springTarget))
                    adapters.Add((i, nameof(SlideUp), true));
                if (code[i].Calls(look)) adapters.Add((i, nameof(HeadLook), true));
                if (code[i].Calls(euler) && code[i - 1].Calls(camera))
                    adapters.Add((i, nameof(HeadPitch), true));
            }
            if (adapters.Count != 3)
                throw new InvalidOperationException("Could not bind the stock avatar's sliding and head orientation.");
            InstallAdapters(code, adapters);
            return code;
        }
    }
}
