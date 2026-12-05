using Contour4.NativeRaid.Runtime;
using Contour4.Procedural.Navigation;
using HarmonyLib;
using UnityEngine;

namespace Contour4.NativeRaid;

// Each client owns this frame for its own controller. Geometry and Photon poses
// always use the same world coordinates, even when two players walk on different floors.
[DefaultExecutionOrder(-150)]
internal sealed partial class CoopPlayerGravity : MonoBehaviour
{
    private static readonly AccessTools.FieldRef<PlayerAvatar, bool> AvatarDisabled =
        AccessTools.FieldRefAccess<PlayerAvatar, bool>("isDisabled");
    private static readonly AccessTools.FieldRef<PlayerCollisionController, float> FallLastHeight =
        AccessTools.FieldRefAccess<PlayerCollisionController, float>("fallLastY");
    private static readonly AccessTools.FieldRef<PlayerCollisionController, Transform> CollisionTarget =
        AccessTools.FieldRefAccess<PlayerCollisionController, Transform>("FollowTarget");
    private static readonly AccessTools.FieldRef<PlayerCollisionController, Vector3> CollisionOffset =
        AccessTools.FieldRefAccess<PlayerCollisionController, Vector3>("Offset");
    private static readonly AccessTools.FieldRef<PlayerAvatar, PlayerTumble> TumbleBody =
        AccessTools.FieldRefAccess<PlayerAvatar, PlayerTumble>("tumble");
    private static readonly AccessTools.FieldRef<PlayerAvatar, bool> IsTumbling =
        AccessTools.FieldRefAccess<PlayerAvatar, bool>("isTumbling");
    private static CoopPlayerGravity active;
    private RaidAssembly raid;
    private PlayerController owner;
    private PlayerAvatar avatar;
    private Rigidbody body;
    private CameraPosition cameraPosition;
    private Transform cameraRoot;
    private Quaternion stockCameraRotation;
    private CoopPlayerFrame frame = new();
    private Vector3 lastFeet;
    private bool haveFeet;
    private Vector3 portalLanding;
    private Vector3? portalUp;

    internal static void Attach(RaidAssembly raid)
    {
        var gravity = raid.gameObject.AddComponent<CoopPlayerGravity>();
        gravity.raid = raid;
        active = gravity;
    }

    private void OnEnable()
    {
        if (raid) active = this;
    }

    private void OnDisable()
    {
        ResetOwner();
        if (active == this) active = null;
    }

    private void FixedUpdate()
    {
        var controller = PlayerController.instance;
        var local = controller ? controller.playerAvatarScript : null;
        if (!raid || raid.Context == null || !GameDirector.instance ||
            GameDirector.instance.currentState != GameDirector.gameState.Main || !SemiFunc.LevelGenDone() ||
            !CoopMotion.IsLocalPlayer(controller, local) || AvatarDisabled(local))
        {
            ResetOwner();
            return;
        }

        if (owner != controller || avatar != local || body != controller.rb)
        {
            ResetOwner();
            owner = controller;
            avatar = local;
            body = controller.rb;
        }

        Vector3 feet = body.position;
        var tumble = TumbleBody(avatar);
        bool tumbling = tumble && IsTumbling(avatar);
        if (tumbling) feet = tumble.transform.position - frame.Up * .3f;
        bool tracking = haveFeet;
        Vector3 before = lastFeet;
        bool continuous = !tracking || (feet - before).sqrMagnitude <= 25f;
        lastFeet = feet;
        haveFeet = true;
        if (tumbling || (feet - portalLanding).sqrMagnitude > .25f) portalUp = null;
        // Module traversal runs later in this fixed step. Keep the incoming capsule
        // basis across a door step or inside the shared slab of opposed floor hatches.
        // A successful transit commits its landing basis in CrossPortal.
        if (tracking && continuous && !tumbling && !body.isKinematic)
            foreach (var portal in raid.Context.Portals)
                if (portal.Door && portal.CrossedPlayer(before, feet, 0f, 0f, centerOnly: true) ||
                    RetainsLowerHatchGravity(portal, before, feet, frame.Up)) return;
        Vector3 up = Vector3.up;
        if (portalUp is Vector3 landingUp) up = landingUp;
        else if ((!body.isKinematic || tumbling) && raid.TryPlayerUp(feet, frame.Up, out var support)) up = support;
        bool changed = frame.Step(up, out Quaternion turn, out Quaternion yaw);
        bool bindCamera = Tilted && !cameraRoot;
        if (bindCamera) CaptureCamera();
        if (!changed)
        {
            if (bindCamera) SetCamera(Quaternion.identity, Quaternion.identity, feet, false);
            return;
        }

        // Native yaw/pitch, its smoothed pose and the physics probe advance in the
        // same tick. Keep teleport and spawn velocity in its authored world coordinates.
        bool rotateBody = continuous && !body.isKinematic;
        var grab = rotateBody ? NativeRaidPlayerPose.RotateLocalGravity(owner, avatar, turn) : default;
        SetCamera(turn, yaw, feet, rotateBody);
        grab.Apply();
        SyncCollision();
        NativeRaidPlayerPose.SyncJumpEye(avatar);
    }

    private static bool RetainsLowerHatchGravity(NativeRaidPortal portal, Vector3 before, Vector3 feet, Vector3 up)
    {
        if (portal.EntryKind != RaidPortalKind.Lower || portal.ExitKind != RaidPortalKind.Lower ||
            Vector3.Dot(portal.EntryFloor.Up, portal.ExitFloor.Up) >= -.999f ||
            Vector3.Dot(up, portal.EntryFloor.Up) <= .999f) return false;
        if (portal.CrossedPlayer(before, feet, 0f, 0f, centerOnly: true)) return true;

        var entry = portal.Entrance;
        Vector3 local = entry.InverseTransformPoint(feet);
        float slabDepth = Mathf.Abs(entry.InverseTransformPoint(portal.Exit.position).z);
        // The pad belongs to the source floor. Only the opening and the slab need
        // a hold while their overlapping gravity volumes disagree over ownership.
        return local.z >= -slabDepth - RaidAssembly.StockPlayerRadius &&
            local.z <= RaidAssembly.StockPlayerRadius &&
            Mathf.Abs(local.x) < portal.HalfWidth && Mathf.Abs(local.y) < portal.HalfHeight;
    }

    internal static void CrossPortal(PlayerController controller, PlayerAvatar avatar, NativeRaidPortal portal, Vector3 landing)
    {
        var local = For(controller);
        var body = controller.rb;
        Quaternion turn = portal.TravelRotation;
        float step = Time.fixedDeltaTime;
        var pending = new PendingBodyLoad(body, turn, step);
        bool changesGravity = Vector3.Dot(portal.EntryFloor.Up, portal.ExitFloor.Up) < .9999f;
        var look = new NativeRaidPlayerPose.PortalLook(controller, avatar, portal.Rotation, turn,
            changesCameraBasis: changesGravity);
        NativeRaidPlayerPose.CrossPortal(controller, avatar, landing, turn);
        pending.Reframe(body, turn, step);
        if (!local || local.avatar != avatar)
        {
            look.Apply();
            return;
        }

        // The controller has already queued this tick's forces. PhysX adds
        // built-in gravity later in world coordinates, so rotate its share too.
        if (!body.isKinematic && body.useGravity)
        {
            Vector3 correction = turn * Physics.gravity - Physics.gravity;
            if (correction.sqrMagnitude > 1e-8f) body.AddForce(correction, ForceMode.Acceleration);
        }

        // The portal already rotates the body and view. Advance the local gravity basis
        // now so the next support sample doesn't rotate that new pose a second time.
        local.lastFeet = local.portalLanding = landing;
        local.haveFeet = true;
        local.portalUp = portal.ExitFloor.Up;
        if (local.frame.Step(portal.ExitFloor.Up, out _, out _))
        {
            local.CaptureCamera();
            // Preserve the mapped eye position and carry the camera rig's local
            // rotations into the new basis. CameraPosition.Update would smooth
            // any departure-basis rotation left on the position rig.
            local.SetCamera(Quaternion.identity, Quaternion.identity, landing, false);
            NativeRaidPlayerPose.SyncJumpEye(avatar);
        }
        look.Apply();
        local.SyncCollision();
    }

    private void CaptureCamera()
    {
        if (cameraRoot || !CameraPosition.instance || !owner.cameraAim) return;
        var position = CameraPosition.instance;
        var root = position.transform.parent;
        if (!root || !owner.cameraAim.transform.IsChildOf(root) || owner.transform.IsChildOf(root) ||
            avatar.transform.IsChildOf(root) || raid.transform.IsChildOf(root)) return;
        cameraPosition = position;
        cameraRoot = root;
        stockCameraRotation = root.localRotation;
    }

    private void SetCamera(Quaternion turn, Quaternion yaw, Vector3 feet, bool moveEye)
    {
        if (!cameraRoot || !cameraPosition) return;
        var position = cameraPosition.transform;
        Vector3 eyePosition = position.position;
        Quaternion stock = cameraRoot.parent ? cameraRoot.parent.rotation * stockCameraRotation : stockCameraRotation;
        cameraRoot.rotation = frame.Rotation * stock;
        if (moveEye) position.position = feet + turn * (eyePosition - feet);
        else position.position = eyePosition;
        if (owner && owner.cameraAim && owner.cameraAim.transform.IsChildOf(cameraRoot))
            NativeRaidPlayerPose.OffsetAimYaw(owner.cameraAim, yaw);
    }

    private void ResetOwner()
    {
        if (cameraRoot)
        {
            Vector3 position = cameraPosition ? cameraPosition.transform.position : default;
            cameraRoot.localRotation = stockCameraRotation;
            if (cameraPosition) cameraPosition.transform.position = position;
        }
        if (Tilted && owner && owner.CollisionController)
        {
            var collision = owner.CollisionController;
            FallLastHeight(collision) = collision.transform.position.y;
        }
        frame = new CoopPlayerFrame();
        cameraRoot = null;
        cameraPosition = null;
        owner = null;
        avatar = null;
        body = null;
        haveFeet = false;
        portalUp = null;
    }

    private void SyncCollision()
    {
        var collision = owner.CollisionController;
        if (!collision || !CollisionTarget(collision)) return;
        var target = CollisionTarget(collision);
        collision.transform.SetPositionAndRotation(target.position + frame.Rotation * CollisionOffset(collision),
            target.rotation);
        FallLastHeight(collision) = Vector3.Dot(collision.transform.position, frame.Up);
        Physics.SyncTransforms();
    }

    private static CoopPlayerGravity For(PlayerController controller)
    {
        var local = active;
        return local && local.isActiveAndEnabled && controller && controller == local.owner &&
            controller.rb == local.body && CoopMotion.IsLocalPlayer(controller, local.avatar) &&
            !AvatarDisabled(local.avatar) ? local : null;
    }
}

internal struct CoopPlayerFrame()
{
    internal Vector3 Up { get; private set; } = Vector3.up;
    internal Quaternion Rotation { get; private set; } = Quaternion.identity;

    internal bool Step(Vector3 up, out Quaternion turn, out Quaternion yaw)
    {
        if ((up - Vector3.up).sqrMagnitude < 1e-8f) up = Vector3.up;
        turn = yaw = Quaternion.identity;
        if ((up - Up).sqrMagnitude < 1e-8f) return false;

        // Transport yaw without introducing twist along a curve. Near an exact half
        // turn retain the established forward direction as the unambiguous turn axis.
        turn = Vector3.Dot(Up, up) < 0f && Vector3.Cross(Up, up).sqrMagnitude < 1e-8f
            ? Quaternion.AngleAxis(180f, Rotation * Vector3.forward)
            : Quaternion.FromToRotation(Up, up);
        Quaternion transported = (turn * Rotation).normalized;
        Rotation = up == Vector3.up ? Quaternion.identity : transported;
        Up = up;
        yaw = Quaternion.Inverse(Rotation) * transported;
        return true;
    }

    internal Vector3 CorrectAcceleration(Vector3 stock) => -Up * stock.magnitude - stock;
    internal Vector3 ReorientVertical(Vector3 native) => Up * native.y;
    internal float Vertical(Vector3 world) => Vector3.Dot(world, Up);
}
