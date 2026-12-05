using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace Contour4.NativeRaid;

internal static class NativeRaidPlayerPose
{
    private static readonly AccessTools.FieldRef<PlayerAvatar, Rigidbody> AvatarBody =
        AccessTools.FieldRefAccess<PlayerAvatar, Rigidbody>("rb");
    private static readonly AccessTools.FieldRef<PlayerAvatar, Vector3> AvatarRawVelocity =
        AccessTools.FieldRefAccess<PlayerAvatar, Vector3>("rbVelocityRaw");
    private static readonly AccessTools.FieldRef<PlayerController, Vector3> ControllerPrevious =
        AccessTools.FieldRefAccess<PlayerController, Vector3>("positionPrevious");
    private static readonly AccessTools.FieldRef<PlayerController, Vector3> ControllerPlatformVelocity =
        AccessTools.FieldRefAccess<PlayerController, Vector3>("platformVelocity");
    private static readonly AccessTools.FieldRef<PlayerController, Vector3> ControllerVelocityImpulse =
        AccessTools.FieldRefAccess<PlayerController, Vector3>("VelocityImpulse");
    private static readonly AccessTools.FieldRef<PlayerAvatar, Vector3> ClientPosition =
        AccessTools.FieldRefAccess<PlayerAvatar, Vector3>("clientPosition");
    private static readonly AccessTools.FieldRef<PlayerAvatar, Vector3> ClientPositionCurrent =
        AccessTools.FieldRefAccess<PlayerAvatar, Vector3>("clientPositionCurrent");
    private static readonly AccessTools.FieldRef<PlayerAvatar, Quaternion> ClientRotation =
        AccessTools.FieldRefAccess<PlayerAvatar, Quaternion>("clientRotation");
    private static readonly AccessTools.FieldRef<PlayerAvatar, Quaternion> ClientRotationCurrent =
        AccessTools.FieldRefAccess<PlayerAvatar, Quaternion>("clientRotationCurrent");
    private static readonly AccessTools.FieldRef<CameraAim, Quaternion> PlayerAim =
        AccessTools.FieldRefAccess<CameraAim, Quaternion>("playerAim");
    private static readonly AccessTools.FieldRef<PlayerLocalCamera, Vector3> PreviousEye =
        AccessTools.FieldRefAccess<PlayerLocalCamera, Vector3>("previousPosition");
    private static readonly AccessTools.FieldRef<PlayerAvatarVisuals, Vector3> VisualPosition =
        AccessTools.FieldRefAccess<PlayerAvatarVisuals, Vector3>("visualPosition");
    private static readonly AccessTools.FieldRef<PlayerAvatarVisuals, Vector3> VisualPrevious =
        AccessTools.FieldRefAccess<PlayerAvatarVisuals, Vector3>("positionLast");
    private static readonly AccessTools.FieldRef<SpringQuaternion, Quaternion> SpringRotation =
        AccessTools.FieldRefAccess<SpringQuaternion, Quaternion>("lastRotation");
    private static readonly AccessTools.FieldRef<SpringQuaternion, Vector3> SpringVelocity =
        AccessTools.FieldRefAccess<SpringQuaternion, Vector3>("springVelocity");

    internal static void CrossPortal(PlayerController controller, PlayerAvatar avatar, Vector3 landing, Quaternion turn)
    {
        Vector3 previous = landing + turn * (ControllerPrevious(controller) - controller.rb.position);
        Reframe(controller, avatar, SemiFunc.MainCamera(), landing, turn);
        ControllerPrevious(controller) = previous;
        ControllerPlatformVelocity(controller) = turn * ControllerPlatformVelocity(controller);
        ControllerVelocityImpulse(controller) = turn * ControllerVelocityImpulse(controller);
        if (avatar.localCamera) avatar.localCamera.Teleported();
    }

    internal static void MoveWithRotaryCabin(PlayerController controller, PlayerAvatar avatar, Vector3 landing)
    {
        var offset = landing - controller.rb.position;
        var previous = ControllerPrevious(controller) + offset;
        Reframe(controller, avatar, SemiFunc.MainCamera(), landing, Quaternion.identity);
        ControllerPrevious(controller) = previous;
    }

    internal static void SnapReplica(PlayerAvatar avatar, Vector3 position, Quaternion rotation)
    {
        ClientPosition(avatar) = ClientPositionCurrent(avatar) = position;
        ClientRotation(avatar) = ClientRotationCurrent(avatar) = rotation;
        var body = AvatarBody(avatar);
        if (body)
        {
            body.position = position;
            body.rotation = rotation;
        }
        avatar.transform.SetPositionAndRotation(position, rotation);
    }

    internal static void Reframe(PlayerController controller, PlayerAvatar avatar, Camera mainCamera,
        Vector3 landing, Quaternion turn, bool keepStockView = false)
    {
        var body = controller.rb;
        Vector3 source = body.position;
        Vector3 Map(Vector3 point) => landing + turn * (point - source);
        var avatarBody = AvatarBody(avatar);
        Vector3 avatarPosition = avatarBody ? Map(avatarBody.position) : default;
        Quaternion avatarRotation = avatarBody ? turn * avatarBody.rotation : default;
        var visuals = avatar.playerAvatarVisuals;
        var aim = controller.cameraAim;
        Transform positionRig = CameraPosition.instance ? CameraPosition.instance.transform : null;
        Vector3 position = positionRig ? Map(positionRig.position) : default;
        Quaternion targetAim = aim ? turn * ParentRotation(aim.transform) * PlayerAim(aim) : default;

        // Take all samples before moving either hierarchy. The stock camera and the avatar spring
        // keep interpolating from the same lagged poses, expressed in the destination room.
        var avatarPose = new RenderPose(avatar.transform, source, landing, turn);
        var visualsPose = new RenderPose(visuals ? visuals.transform : null, source, landing, turn);
        var aimPose = new RenderPose(aim ? aim.transform : null, source, landing, turn);
        var noisePose = new RenderPose(CameraNoise.Instance ? CameraNoise.Instance.transform : null, source, landing, turn);
        var mainPose = new RenderPose(mainCamera ? mainCamera.transform : null, source, landing, turn);
        var localPose = new RenderPose(avatar.localCamera ? avatar.localCamera.transform : null, source, landing, turn);
        var vision = avatar.PlayerVisionTarget;
        var visionPose = new RenderPose(vision ? vision.VisionTransform : null, source, landing, turn);

        MoveBody(body, landing, turn * body.rotation, turn);
        if (avatarBody && avatarBody != body)
            MoveBody(avatarBody, avatarPosition, avatarRotation, turn);
        else if (avatar.transform != body.transform)
            avatarPose.Apply();
        controller.Velocity = turn * controller.Velocity;
        AvatarRawVelocity(avatar) = turn * AvatarRawVelocity(avatar);
        visualsPose.Apply();
        if (visuals)
        {
            VisualPosition(visuals) = Map(VisualPosition(visuals));
            VisualPrevious(visuals) = Map(VisualPrevious(visuals));
            visuals.bodySpringTarget = turn * visuals.bodySpringTarget;
            if (visuals.bodySpring != null)
            {
                SpringRotation(visuals.bodySpring) = turn * SpringRotation(visuals.bodySpring);
                SpringVelocity(visuals.bodySpring) = turn * SpringVelocity(visuals.bodySpring);
            }
        }

        if (positionRig && !keepStockView) positionRig.position = position;
        if (aim && !keepStockView)
        {
            aim.SetPlayerAim(Quaternion.Inverse(ParentRotation(aim.transform)) * targetAim, false);
            aimPose.Apply();
        }
        if (!keepStockView)
        {
            noisePose.Apply();
            mainPose.Apply();
            localPose.Apply();
        }
        if (avatar.localCamera)
            PreviousEye(avatar.localCamera) = Map(PreviousEye(avatar.localCamera));
        visionPose.Apply();
        Physics.SyncTransforms();
    }

    // A hatch can land at a different angle from the view through it. A change to the
    // camera's parent also needs to transport the original input in the destination basis.
    internal readonly struct PortalLook
    {
        private readonly CameraAim aim;
        private readonly Quaternion turn, input, target, shown;
        private readonly (Transform Transform, Quaternion Rotation)[] views;

        internal PortalLook(PlayerController controller, PlayerAvatar avatar, Quaternion optical, Quaternion physical,
            bool changesCameraBasis = false)
        {
            this = default;
            if ((!changesCameraBasis && optical == physical) || !controller.cameraAim) return;
            turn = optical;
            aim = controller.cameraAim;
            var parent = ParentRotation(aim.transform);
            input = parent * Quaternion.Euler(AimVertical(aim), AimHorizontal(aim), 0f);
            target = parent * PlayerAim(aim);
            shown = aim.transform.rotation;
            var camera = SemiFunc.MainCamera();
            views = new[] {
                Sample(CameraNoise.Instance ? CameraNoise.Instance.transform : null),
                Sample(camera ? camera.transform : null),
                Sample(avatar.localCamera ? avatar.localCamera.transform : null),
                Sample(avatar.PlayerVisionTarget ? avatar.PlayerVisionTarget.VisionTransform : null)
            };
        }

        private static (Transform, Quaternion) Sample(Transform t) => (t, t ? t.rotation : Quaternion.identity);

        private static Quaternion Level(Quaternion rotation)
        {
            var angles = rotation.eulerAngles;
            return Quaternion.Euler(angles.x, angles.y, 0f);
        }

        internal void Apply()
        {
            if (!aim) return;
            var toNewParent = Quaternion.Inverse(ParentRotation(aim.transform)) * turn;
            Quaternion mapped = toNewParent * shown;
            Quaternion leveled = Level(mapped);
            // Remove portal roll on the crossing itself. Use the same correction around
            // each sight ray, including the frame displayed before CameraAim.Update runs.
            Quaternion bankCorrection = Quaternion.Inverse(mapped) * leveled;
            aim.SetPlayerAim(Level(toNewParent * input), false);
            PlayerAim(aim) = Level(toNewParent * target);
            aim.transform.localRotation = leveled;
            foreach (var (t, original) in views)
                if (t) t.rotation = turn * original * bankCorrection;
            PortalHorizon.Begin(aim);
        }
    }

    private static readonly AccessTools.FieldRef<CameraAim, float> AimVertical =
        AccessTools.FieldRefAccess<CameraAim, float>("aimVertical");
    private static readonly AccessTools.FieldRef<CameraAim, float> AimHorizontal =
        AccessTools.FieldRefAccess<CameraAim, float>("aimHorizontal");

    [HarmonyPatch(typeof(CameraAim), "Update")]
    internal static class PortalHorizon
    {
        private static CameraAim transportedAim;
        private static float transportedPitch;

        internal static void Begin(CameraAim aim)
        {
            transportedAim = aim;
            transportedPitch = AimVertical(aim);
        }

        // The normal look limits are asymmetric. Looking 79 degrees into a floor hatch
        // can legitimately produce -79 on arrival, outside stock's -70 lower limit.
        // Hold only that already attained angle. Input toward the normal range consumes
        // the allowance; pushing past the arrival angle cannot extend it.
        private static float ClampPitch(float value, float low, float high, CameraAim aim)
        {
            if (aim != transportedAim) return Mathf.Clamp(value, low, high);
            float pitch = Mathf.Clamp(value, Mathf.Min(low, transportedPitch), Mathf.Max(high, transportedPitch));
            transportedPitch = pitch;
            if (pitch >= low && pitch <= high) transportedAim = null;
            return pitch;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var clamp = AccessTools.Method(typeof(Mathf), nameof(Mathf.Clamp),
                new[] { typeof(float), typeof(float), typeof(float) });
            var vertical = AccessTools.Field(typeof(CameraAim), "aimVertical");
            var sites = Enumerable.Range(0, code.Count - 1)
                .Where(i => code[i].Calls(clamp) && code[i + 1].StoresField(vertical)).ToArray();
            if (sites.Length != 1)
                throw new InvalidOperationException("Could not identify the native camera pitch limit.");
            var call = code[sites[0]];
            var owner = new CodeInstruction(OpCodes.Ldarg_0);
            call.MoveLabelsTo(owner);
            code.Insert(sites[0], owner);
            call.operand = AccessTools.Method(typeof(PortalHorizon), nameof(ClampPitch));
            return code;
        }
        internal static void Clear(CameraAim aim)
        {
            if (aim == transportedAim) transportedAim = null;
        }
    }

    [HarmonyPatch(typeof(CameraAim), "OnDisable")]
    internal static class ClearPortalHorizon
    {
        private static void Prefix(CameraAim __instance) => PortalHorizon.Clear(__instance);
    }

    internal static void OffsetAimYaw(CameraAim aim, Quaternion yaw)
    {
        if (yaw == Quaternion.identity) return;
        Quaternion current = aim.transform.localRotation;
        aim.SetPlayerAim(yaw * PlayerAim(aim), false);
        aim.transform.localRotation = yaw * current;
    }

    private static Quaternion ParentRotation(Transform transform) =>
        transform.parent ? transform.parent.rotation : Quaternion.identity;

    // Keep the native controller, remote body and the existing spring in one pose.
    // Captured recipients prevent an interrupted turn from tilting a replacement rig.
    internal sealed class JumpPose
    {
        private readonly Rigidbody controllerBody, avatarBody;
        private readonly PlayerAvatarVisuals visuals;
        private readonly SpringQuaternion spring;
        internal JumpPose(PlayerController controller, PlayerAvatar avatar)
        {
            controllerBody = controller.rb;
            avatarBody = AvatarBody(avatar);
            visuals = avatar.playerAvatarVisuals;
            spring = visuals ? visuals.bodySpring : null;
        }
        internal bool Matches(PlayerController controller, PlayerAvatar avatar) =>
            controller.rb == controllerBody && AvatarBody(avatar) == avatarBody && avatar.playerAvatarVisuals == visuals &&
            (!visuals || ReferenceEquals(visuals.bodySpring, spring));
        internal void Rotate(Quaternion turn)
        {
            void Body(Rigidbody body)
            {
                if (!body) return;
                body.rotation = turn * body.rotation;
                body.transform.rotation = body.rotation;
            }
            Body(controllerBody);
            if (avatarBody != controllerBody) Body(avatarBody);
            if (visuals)
            {
                visuals.transform.rotation = turn * visuals.transform.rotation;
                visuals.bodySpringTarget = turn * visuals.bodySpringTarget;
            }
            if (spring != null)
            {
                SpringRotation(spring) = turn * SpringRotation(spring);
                SpringVelocity(spring) = turn * SpringVelocity(spring);
            }
        }
    }

    internal static void FinishJump(PlayerController controller, PlayerAvatar avatar, Quaternion turn)
    {
        Vector3 pivot = controller.rb.position;
        var grab = new GrabPose(PhysGrabber.instance, pivot, turn, keepWorldGrip: false);
        Reframe(controller, avatar, null, pivot, turn, keepStockView: true);
        grab.Apply();
    }

    internal static GrabPose RotateLocalGravity(PlayerController controller, PlayerAvatar avatar, Quaternion turn)
    {
        Vector3 pivot = controller.rb.position;
        var grabber = avatar.physGrabber;
        // The target's grip is a contact point in the shared world. Only the
        // camera-side puller follows the player into their new frame.
        var grab = new GrabPose(grabber && grabber.isLocal && grabber == PhysGrabber.instance ? grabber : null,
            pivot, turn, keepWorldGrip: true);
        Reframe(controller, avatar, null, pivot, turn, keepStockView: true);
        return grab;
    }

    internal readonly struct GrabPose
    {
        private readonly PhysGrabber grabber;
        private readonly Vector3 grip, pull;
        private readonly RenderPose gripPose, pullPose;

        internal GrabPose(PhysGrabber grabber, Vector3 pivot, Quaternion turn, bool keepWorldGrip)
        {
            if (!grabber || !grabber.grabbed) return;
            this.grabber = grabber;
            grip = keepWorldGrip ? grabber.physGrabPointPosition : pivot + turn * (grabber.physGrabPointPosition - pivot);
            pull = pivot + turn * (grabber.physGrabPointPullerPosition - pivot);
            gripPose = keepWorldGrip ? new RenderPose(grabber.physGrabPoint) :
                new RenderPose(grabber.physGrabPoint, pivot, pivot, turn);
            pullPose = new RenderPose(grabber.physGrabPointPuller, pivot, pivot, turn);
        }

        internal void Apply()
        {
            if (!grabber) return;
            grabber.physGrabPointPosition = grip;
            grabber.physGrabPointPullerPosition = pull;
            gripPose.Apply();
            pullPose.Apply();
        }
    }

    internal static void SyncJumpEye(PlayerAvatar avatar)
    {
        if (!avatar || !avatar.localCamera || !CameraNoise.Instance) return;
        Transform eye = CameraNoise.Instance.transform;
        avatar.localCamera.transform.SetPositionAndRotation(eye.position, eye.rotation);
        PreviousEye(avatar.localCamera) = eye.position;
    }

    private static void MoveBody(Rigidbody body, Vector3 position, Quaternion rotation, Quaternion turn)
    {
        Vector3 velocity = turn * body.linearVelocity;
        Vector3 spin = turn * body.angularVelocity;
        body.position = position;
        body.rotation = rotation;
        body.transform.SetPositionAndRotation(position, rotation);
        if (body.isKinematic) return;
        body.linearVelocity = velocity;
        body.angularVelocity = spin;
    }

    private readonly struct RenderPose
    {
        private readonly Transform transform;
        private readonly Vector3 position;
        private readonly Quaternion rotation;

        internal RenderPose(Transform transform)
        {
            this.transform = transform;
            position = transform ? transform.position : default;
            rotation = transform ? transform.rotation : default;
        }

        internal RenderPose(Transform transform, Vector3 source, Vector3 destination, Quaternion turn)
        {
            this.transform = transform;
            position = transform ? destination + turn * (transform.position - source) : default;
            rotation = transform ? turn * transform.rotation : default;
        }

        internal void Apply()
        {
            if (transform) transform.SetPositionAndRotation(position, rotation);
        }
    }
}
