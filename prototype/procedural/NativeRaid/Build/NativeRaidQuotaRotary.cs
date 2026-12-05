using System.Collections.Generic;
using Contour4.NativeRaid.Enemies;
using Contour4.NativeRaid.Runtime;
using HarmonyLib;
using UnityEngine;

namespace Contour4.NativeRaid;

[DefaultExecutionOrder(-125)]
internal sealed class NativeRaidQuotaRotary : MonoBehaviour
{
    private const float InteractionRange = 3.1f;
    private const float AimRadius = .22f;
    private const float ResponseWindow = 2.2f;
    private const float RejectedWindow = .75f;
    private static readonly AccessTools.FieldRef<PlayerAvatar, bool> Disabled =
        AccessTools.FieldRefAccess<PlayerAvatar, bool>("isDisabled");
    private static readonly AccessTools.FieldRef<PlayerAvatar, bool> Tumbling =
        AccessTools.FieldRefAccess<PlayerAvatar, bool>("isTumbling");
    private static readonly AccessTools.FieldRef<PlayerController, float> InputDisableTimer =
        AccessTools.FieldRefAccess<PlayerController, float>("InputDisableTimer");
    private static NativeRaidQuotaRotary active;
    private readonly NativeRaidRotaryCargoTrace cargoTrace = new();
    private RaidQuotaRotaryCabin cabin;
    private NativeRaidGravity gravity;
    private NativeRaidRotaryControls controls;
    private NativeRaidNetworkRotary network;
    private PhysGrabber buttonPress;
    private Transform feedback;
    private float feedbackUntil;
    private bool rejected, requestStartedAtFar;
    private int seed;

    internal static void Install(RaidAssembly raid, BakedRoom room)
    {
        var ground = room.Root.Find("ground").GetComponent<Renderer>();
        float degrees = RaidQuotaRotaryRoom.TurnDegrees(raid.Plan.Seed);
        var cabin = RaidQuotaRotaryCabin.Create(room.Root, RaidQuotaRotaryRoom.Center, RaidQuotaRotaryRoom.NearRotation,
            RaidQuotaRotaryRoom.FarField, degrees, RaidQuotaRotaryRoom.RoomField, RaidQuotaRotaryRoom.FarShaftField);
        RaidQuotaRotaryRoom.BuildCabinDeck(cabin.Rotor, ground.sharedMaterial, ground.gameObject.layer);
        var interaction = cabin.gameObject.AddComponent<NativeRaidQuotaRotary>();
        interaction.cabin = cabin;
        interaction.seed = raid.Plan.Seed;
        if (raid.Plan.IsCoop)
        {
            raid.BindNetworkRotaryCabin(cabin);
            CoopActorGravity.BindRotaryCabin(raid, cabin);
            interaction.network = NativeRaidNetworkRotary.Install(raid, cabin);
        }
        else
        {
            interaction.gravity = raid.GetComponent<NativeRaidGravity>();
            interaction.gravity.BindRotaryCabin(cabin);
        }
        interaction.controls = NativeRaidRotaryControls.Create(cabin, ground.sharedMaterial, ground.gameObject.layer);
        foreach (var (name, mount, position, range, strength, tint, forcePixel) in RaidQuotaRotaryFinish.Lamps)
        {
            Transform parent = mount switch
            {
                RaidQuotaRotaryFinish.Mount.Carriage => cabin.Rotor,
                RaidQuotaRotaryFinish.Mount.FarDock => cabin.DockFrame(true),
                _ => room.Root
            };
            var light = AddLamp(parent, name, new Vector3(position.X, position.Y, position.Z),
                range, strength, new Color(tint.X, tint.Y, tint.Z));
            if (forcePixel) light.renderMode = LightRenderMode.ForcePixel;
        }
        active = interaction;
        Physics.SyncTransforms();
    }

    private static Light AddLamp(Transform parent, string name, Vector3 position, float range, float intensity, Color color)
    {
        var lamp = RaidAssembly.Child(parent, name);
        lamp.localPosition = position;
        var light = lamp.gameObject.AddComponent<Light>();
        light.type = LightType.Point;
        light.range = range;
        light.intensity = intensity;
        light.color = color;
        return light;
    }

    private void Update()
    {
        float now = Time.unscaledTime;
        if (cabin.IsTurning || feedback && cabin.AtFar != requestStartedAtFar)
            feedback = null;
        if (feedback && now >= feedbackUntil)
        {
            if (rejected) feedback = null;
            else SetFeedback(feedback, true, now);
        }
        controls.SetStatus(cabin.IsTurning, cabin.AtFar, feedback, rejected);
        // The older supported game uses its original interaction path. The
        // pinned 0.5.4 input hook below consumes only a successful button press.
        if (!NativeRaidFeature.SupportsCoopGame && SemiFunc.InputDown(InputKey.Interact))
            TryPress();
    }

    private void OnDisable()
    {
        cargoTrace.Clear();
        buttonPress = null;
        if (active == this) active = null;
    }

    private void OnEnable()
    {
        if (cabin && controls) active = this;
    }

    private void FixedUpdate()
    {
        var log = NativeRaidFeature.MapDiagnostics;
        if (log != null && GameDirector.instance &&
            GameDirector.instance.currentState == GameDirector.gameState.Main && SemiFunc.LevelGenDone())
            cargoTrace.Observe(cabin, seed, log);
    }

    private bool TryPress()
    {
        var controller = PlayerController.instance;
        var avatar = controller ? controller.playerAvatarScript : null;
        if (!controller || !controller.rb || controller.rb.isKinematic || InputDisableTimer(controller) > 0f ||
            !CoopMotion.CanUseAvatar(avatar) ||
            Disabled(avatar) || Tumbling(avatar) || network && !CoopMotion.IsLocalPlayer(controller, avatar) ||
            !GameDirector.instance || GameDirector.instance.currentState != GameDirector.gameState.Main ||
            !SemiFunc.LevelGenDone() || !CameraNoise.Instance || cabin.IsTurning) return false;

        Vector3 feet = controller.rb.position;
        var button = AimedButton(CameraNoise.Instance.transform);
        if (!button) return false;
        bool? destination = button == controls.Transfer ? null : button == controls.FarRecall;
        bool validPosition = destination.HasValue ? cabin.CanCall(destination.Value, feet) : cabin.CanBoard(feet);
        bool requested = validPosition && (network ? network.Request(controller, destination) :
            gravity && gravity.RequestRotaryTrip(cabin, destination));
        if (NativeRaidFeature.MapDiagnostics is { } log)
        {
            var held = HeldBody(avatar);
            log.LogInfo($"[Contour4 Rotary] press={(destination.HasValue ? "recall" : "transfer")} " +
                $"actor={(avatar.photonView ? avatar.photonView.OwnerActorNr : 0)} atFar={cabin.AtFar} " +
                $"feet={cabin.Rotor.InverseTransformPoint(feet):F3} held={(held ? held.name : "-")} " +
                $"heldInside={held && cabin.ContainsCabin(held.worldCenterOfMass)} sent={requested}");
        }
        SetFeedback(button, !requested, Time.unscaledTime);
        controls.SetStatus(cabin.IsTurning, cabin.AtFar, feedback, rejected);
        return requested;
    }

    private void SetFeedback(Transform button, bool denied, float now)
    {
        feedback = button;
        rejected = denied;
        requestStartedAtFar = cabin.AtFar;
        feedbackUntil = now + (denied ? RejectedWindow : ResponseWindow);
    }

    private Transform AimedButton(Transform eye)
    {
        var controller = PlayerController.instance;
        Transform selected = null;
        float best = float.PositiveInfinity;
        // The switch is centred on the long side, about seven metres from
        // the opposite end corner. Its range is bounded by being aboard.
        if (controller && controller.rb && cabin.CanBoard(controller.rb.position))
            Consider(controls.Transfer, float.PositiveInfinity, HeldBody(controller.playerAvatarScript));
        Consider(controls.NearRecall, InteractionRange, null);
        Consider(controls.FarRecall, InteractionRange, null);
        return selected;

        void Consider(Transform button, float maxRange, Rigidbody transparent)
        {
            Vector3 offset = button.position - eye.position;
            float range = offset.magnitude;
            if (range > maxRange || range > best || range <= .001f) return;
            Vector3 direction = offset / range;
            float depth = Vector3.Dot(offset, eye.forward);
            if (depth <= 0f || (offset - eye.forward * depth).sqrMagnitude > AimRadius * AimRadius ||
                IsObstructed(eye.position, direction, range, transparent)) return;
            selected = button;
            best = range;
        }
    }

    private static Rigidbody HeldBody(PlayerAvatar avatar)
    {
        var hand = avatar ? avatar.physGrabber : null;
        return hand && hand.grabbed && hand.grabbedObjectTransform
            ? hand.grabbedObjectTransform.GetComponentInParent<Rigidbody>() : null;
    }

    private static bool IsObstructed(Vector3 origin, Vector3 direction, float range, Rigidbody transparent)
    {
        if (!Physics.Raycast(origin, direction, out var hit, range, Physics.DefaultRaycastLayers,
            QueryTriggerInteraction.Ignore)) return false;
        if (!transparent || hit.rigidbody != transparent) return true;
        foreach (var obstruction in Physics.RaycastAll(origin, direction, range, Physics.DefaultRaycastLayers,
            QueryTriggerInteraction.Ignore))
            if (obstruction.rigidbody != transparent) return true;
        return false;
    }

    [HarmonyPatch(typeof(PhysGrabber), "GrabInputActiveGet")]
    internal static class GrabInputPatch
    {
        private static readonly System.Func<PhysGrabber, bool> VehicleLocksInput =
            AccessTools.MethodDelegate<System.Func<PhysGrabber, bool>>(
                AccessTools.DeclaredMethod(typeof(PhysGrabber), "VehicleMountingLocksInput"));
        private static readonly System.Func<PhysGrabber, bool> MountedGrab =
            AccessTools.MethodDelegate<System.Func<PhysGrabber, bool>>(
                AccessTools.PropertyGetter(typeof(PhysGrabber), "MountedVehicleGrab"));

        private static bool Prefix(PhysGrabber __instance, bool grabHeld, bool grabPressed,
            bool vehicleGrabStarted, ref bool __result)
        {
            var rotary = active;
            var controller = PlayerController.instance;
            if (!rotary || !controller || !__instance.isLocal ||
                controller.playerAvatarScript?.physGrabber != __instance) return true;
            if (!grabHeld && !grabPressed)
            {
                rotary.buttonPress = null;
                return true;
            }
            if (rotary.buttonPress != __instance && grabPressed && !vehicleGrabStarted && !MountedGrab(__instance) &&
                !VehicleLocksInput(__instance) && rotary.TryPress())
                rotary.buttonPress = __instance;
            if (rotary.buttonPress != __instance) return true;
            // Keep a pre-existing toggle grab; otherwise don't start a stock
            // grab behind the button during the same held click.
            __result = __instance.grabbed;
            return false;
        }
    }
}

internal sealed partial class NativeRaidGravity
{
    private RaidQuotaRotaryCabin rotaryCabin, requestedCabin;
    private Rigidbody rotaryObserver;
    private PlayerAvatar rotaryAvatar;
    private bool rotaryWithoutController;
    private bool? requestedDock;
    private readonly NativeRaidRotaryTumble rotaryTumble = new();
    private readonly List<(NativeRaidEnemyMotor Motor, Pose Root)> rotaryEnemyPassengers = new();

    internal void BindRotaryCabin(RaidQuotaRotaryCabin cabin) => rotaryCabin = cabin;

    internal bool RequestRotaryTrip(RaidQuotaRotaryCabin cabin, bool? dock = null)
    {
        var avatar = PlayerAvatar.instance;
        if (!actorsReady || cabin != rotaryCabin || !avatar || AvatarDead(avatar) || AvatarTumbling(avatar)) return false;
        requestedCabin = cabin;
        requestedDock = dock;
        return true;
    }

    private bool TryRotaryUp(Rigidbody body, Vector3 point, out Vector3 up)
    {
        up = default;
        if (!rotaryCabin) return false;
        if (rotaryCabin.TryCabinOrDockUp(point, out up)) return true;
        if (!rotaryCabin.TryRoomUp(point, out up, body)) return false;
        if (!HasOtherGravity(point)) return true;
        rotaryCabin.ForgetBody(body);
        return false;
    }

    private bool HasOtherGravity(Vector3 point) => raid.ContainsRing(point) ||
        hasSphericalChamber && raid.TrySphericalUp(point, Vector3.zero, out _, out _) ||
        raid.TryUp(point, out _);

    internal static bool FellInRotaryVoid(Rigidbody body)
    {
        var gravity = active;
        if (!gravity || !gravity.rotaryCabin || !body || body.isKinematic || !body.useGravity ||
            body.gameObject.scene != gravity.gameObject.scene || gravity.raid.Context == null ||
            !SemiFunc.LevelGenDone() || !GameDirector.instance ||
            GameDirector.instance.currentState != GameDirector.gameState.Main) return false;
        Vector3 point = body.position;
        if (!gravity.rotaryCabin.FellInVoid(point, body.linearVelocity, body)) return false;
        if (!gravity.HasOtherGravity(point)) return true;
        gravity.rotaryCabin.ForgetBody(body);
        return false;
    }

    private bool StepRotaryCabin(Rigidbody player)
    {
        if (!rotaryCabin) return false;
        Rigidbody controllerBody = player;
        var avatar = PlayerAvatar.instance;
        if (avatar && AvatarDead(avatar)) player = null;
        else if (player && avatar && AvatarTumbling(avatar))
        {
            Rigidbody fallBody = NativeRaidInteractions.FallBody(avatar, player, tumbling: true);
            if (fallBody && !fallBody.isKinematic) player = fallBody;
        }
        if (rotaryObserver != player)
        {
            if (avatar && avatar == rotaryAvatar && player)
                rotaryCabin.TransferObserverBody(rotaryObserver, player);
            else rotaryCabin.ForgetBody(rotaryObserver);
            rotaryObserver = player;
        }
        rotaryAvatar = avatar;
        bool Eligible(Rigidbody body) => body != player && EligibleActor(body, controllerBody, avatar);
        if (requestedCabin)
        {
            if (requestedDock is bool dock) rotaryCabin.TryCall(player, dock, Eligible);
            else if (rotaryCabin.TryBegin(player, Eligible)) ClearNativeJump();
            requestedCabin = null;
            requestedDock = null;
        }

        void RebaseObserver(Vector3 feet, Quaternion rotation, ISet<Rigidbody> cargo) => Rebase(player, feet, rotation, cargo);
        if (rotaryCabin.IsTurning)
        {
            RefreshActors(controllerBody);
            foreach (var body in rotaryCabin.Passengers)
                if (body && body != player && !actors.Contains(body)) actors.Add(body);
            rotaryCabin.TrackEntrants(actors, Eligible);
            var before = rotaryCabin.Rotor.localRotation;
            rotaryEnemyPassengers.Clear();
            rotaryCabin.Step(Time.fixedDeltaTime, player, RebaseObserver, CaptureRotaryPassenger, actors);
            if (rotaryEnemyPassengers.Count != 0 && !before.Equals(rotaryCabin.Rotor.localRotation))
            {
                foreach (var (motor, root) in rotaryEnemyPassengers)
                    if (motor) motor.ApplySoloRotaryCarry(root);
                Physics.SyncTransforms();
            }
            rotaryEnemyPassengers.Clear();
        }

        if (!player) return false;
        rotaryCabin.ObserveBody(player, player.position);
        rotaryTumble.Observe(rotaryCabin, avatar, player.position);
        rotaryTumble.Prune();
        if (!TryRotaryUp(player, player.position, out Vector3 up)) return false;
        rotaryCabin.LevelObserver(player, up, RebaseObserver);
        return true;
    }

    private void CaptureRotaryPassenger(Rigidbody body, Vector3 pivot, Quaternion turn)
    {
        // Step calls this once for each retained body before moving the solo
        // world frame. Restore the corresponding AI root after its body pose.
        if (carts.TryGetValue(body, out var cart) && cart)
            TransformCartHistory(cart, point => pivot + turn * (point - pivot), turn);
        if (NativeRaidEnemyGravity.TryCaptureSoloRotaryPassenger(body, raid.Context, pivot, turn, out var passenger))
            rotaryEnemyPassengers.Add(passenger);
    }
}

internal sealed class NativeRaidRotaryTumble
{
    private const float CrossingDot = .7071f;
    private const float MaxSampleDistanceSquared = 9f;
    private const float SampleLifetime = .25f;
    private static readonly AccessTools.FieldRef<PlayerAvatar, PlayerTumble> Body =
        AccessTools.FieldRefAccess<PlayerAvatar, PlayerTumble>("tumble");
    private static readonly AccessTools.FieldRef<PlayerAvatar, bool> Tumbling =
        AccessTools.FieldRefAccess<PlayerAvatar, bool>("isTumbling");
    private static readonly AccessTools.FieldRef<PlayerAvatar, bool> Disabled =
        AccessTools.FieldRefAccess<PlayerAvatar, bool>("isDisabled");
    private readonly Dictionary<PlayerAvatar, Sample> samples = new();
    private readonly List<PlayerAvatar> expired = new();

    private readonly struct Sample(Vector3 point, Vector3 up, RaidQuotaRotaryCabin.Field field, float time)
    {
        internal readonly Vector3 Point = point;
        internal readonly Vector3 Up = up;
        internal readonly RaidQuotaRotaryCabin.Field Field = field;
        internal readonly float Time = time;
    }

    internal void Observe(RaidQuotaRotaryCabin cabin, PlayerAvatar avatar, Vector3 feet)
    {
        if (!avatar) return;
        if (!CoopMotion.CanUseAvatar(avatar) || Disabled(avatar) ||
            !cabin.TryFieldSample(feet, out var point, out var up, out var field))
        {
            samples.Remove(avatar);
            return;
        }
        var current = new Sample(point, up, field, Time.fixedTime);
        bool crossing = samples.TryGetValue(avatar, out var previous) && previous.Field != current.Field &&
            current.Time - previous.Time <= SampleLifetime &&
            (current.Point - previous.Point).sqrMagnitude <= MaxSampleDistanceSquared &&
            Vector3.Dot(previous.Up, current.Up) < CrossingDot;
        samples[avatar] = current;
        // The pinned game authorizes this call on the master (or solo) and
        // replicates the stock ragdoll transition to the remote avatar owner.
        if (crossing && NativeRaidFeature.SupportsCoopGame && SemiFunc.IsMasterClientOrSingleplayer() &&
            !Tumbling(avatar) && Body(avatar) is { } tumble && tumble)
            tumble.TumbleSet(true, false);
    }

    internal void Prune()
    {
        foreach (var pair in samples)
            if (!pair.Key || Time.fixedTime - pair.Value.Time > SampleLifetime) expired.Add(pair.Key);
        foreach (var avatar in expired) samples.Remove(avatar);
        expired.Clear();
    }

    internal void Clear() => samples.Clear();
}
