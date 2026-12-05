using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using Contour4.NativeRaid.Runtime;
using HarmonyLib;
using Photon.Pun;
using SpaceJourney;
using UnityEngine;
using UnityEngine.Events;

namespace Contour4.NativeRaid;

internal static class NativeRaidCabinetGrab
{
    private const float StockFallHeight = -50f;
    private static readonly AccessTools.FieldRef<PhysGrabObjectImpactDetector, bool> DetectorIsHinge =
        AccessTools.FieldRefAccess<PhysGrabObjectImpactDetector, bool>("isHinge");
    private static readonly AccessTools.FieldRef<PhysGrabObjectImpactDetector, bool> DetectorIsBrokenHinge =
        AccessTools.FieldRefAccess<PhysGrabObjectImpactDetector, bool>("isBrokenHinge");
    private static readonly AccessTools.FieldRef<PhysGrabObject, bool> HeavyBreakImpulse =
        AccessTools.FieldRefAccess<PhysGrabObject, bool>("heavyBreakImpulse");

    internal static void Install(CabinetFront front) =>
        Install(front.Body, front.Parts, destructible: front.Hinged, detachable: front.Detachable);

    internal static void PrepareCoop(CabinetFront front)
    {
        // Keep the closed front solid while the guest awaits its view ID.
        front.Body.isKinematic = true;
        SetCollisionLayers(front.Body, front.Parts);
    }

    internal static (string[] Fronts, int[] ViewIds) AllocateViews(IReadOnlyList<CabinetFront> fronts)
    {
        var ordered = Ordered(fronts);
        var ids = new int[ordered.Length];
        for (int i = 0; i < ordered.Length; i++)
            ids[i] = Install(ordered[i].Body, ordered[i].Parts, 0, ordered[i].Hinged, ordered[i].Detachable).ViewID;
        return (ordered.Select(front => front.Id).ToArray(), ids);
    }

    internal static void BindViews(IReadOnlyList<CabinetFront> fronts, string[] keys, int[] ids)
    {
        var ordered = Ordered(fronts);
        if (keys == null || ids == null || keys.Length != ordered.Length || ids.Length != ordered.Length ||
            !ordered.Select(front => front.Id).SequenceEqual(keys, StringComparer.Ordinal) ||
            ids.Distinct().Count() != ids.Length ||
            ids.Any(id => id <= 0 || id >= PhotonNetwork.MAX_VIEW_IDS || PhotonView.Find(id)))
            throw new InvalidOperationException("The Contour-4 host cabinet views do not match the raid.");

        for (int i = 0; i < ordered.Length; i++)
            Install(ordered[i].Body, ordered[i].Parts, ids[i], ordered[i].Hinged, ordered[i].Detachable);
    }

    private static CabinetFront[] Ordered(IReadOnlyList<CabinetFront> fronts) =>
        fronts.OrderBy(front => front.Id, StringComparer.Ordinal).ToArray();

    internal static PhotonView Install(Rigidbody body, IReadOnlyList<Collider> parts, int? roomViewId = null,
        bool destructible = false, bool detachable = false)
    {
        var actor = body.gameObject;
        if (actor.TryGetComponent<NativeRaidCabinetMount>(out _)) return actor.GetComponent<PhotonView>();
        var joint = actor.GetComponent<Joint>();
        var mount = joint ? joint.connectedBody : null;
        if (!mount || !mount.isKinematic) throw new InvalidOperationException("The cabinet front requires a room-local anchor.");

        actor.SetActive(false);
        SetCollisionLayers(body, parts);
        foreach (Collider part in parts) part.gameObject.AddComponent<PhysGrabObjectCollider>();

        var view = actor.AddComponent<PhotonView>();
        var pose = actor.AddComponent<PhotonTransformView>();
        if (roomViewId is int id)
        {
            view.ObservedComponents = new List<Component> { pose };
            view.Synchronization = ViewSynchronization.UnreliableOnChange;
            if (id != 0) view.ViewID = id;
            else if (!PhotonNetwork.AllocateRoomViewID(view))
                throw new InvalidOperationException("Could not allocate a Contour-4 cabinet view.");
        }
        // The stock grab grid and held torque both read this sibling.
        var detector = actor.AddComponent<PhysGrabObjectImpactDetector>();
        detector.destroyDisable = true;
        detector.particleDisable = true;
        // Scripted break impulses still reach native BreakRPC even when detector updates are disabled.
        detector.onAllBreaks ??= new UnityEvent();
        detector.onBreakLight ??= new UnityEvent();
        detector.onBreakMedium ??= new UnityEvent();
        detector.onBreakHeavy ??= new UnityEvent();
        detector.enabled = destructible;
        var grab = actor.AddComponent<PhysGrabObject>();
        grab.overrideTagsAndLayers = true;
        grab.ignoreGrabPointCentering = true;
        var marker = actor.AddComponent<NativeRaidCabinetMount>();
        marker.Joint = joint;
        marker.Anchor = mount;
        if (destructible)
        {
            DetectorIsHinge(detector) = true;
            detector.indestructibleBreakEffects = true;
            detector.onAllImpacts ??= new UnityEvent();
            detector.onImpactLight ??= new UnityEvent();
            detector.onImpactMedium ??= new UnityEvent();
            detector.onImpactHeavy ??= new UnityEvent();
            detector.onDestroy ??= new UnityEvent();
            marker.InstallHealth(body, parts, grab, detector, detachable);
            if (roomViewId.HasValue) view.ObservedComponents.Add(marker);
        }
        // A guest observes the host's hinge pose and detach state and cannot break its own copy.
        if (detachable && roomViewId is > 0)
        {
            joint.breakForce = float.PositiveInfinity;
            joint.breakTorque = float.PositiveInfinity;
        }
        actor.SetActive(true);
        if (roomViewId.HasValue)
        {
            // Start with the authored pose before the guest receives its first host snapshot.
            pose.Teleport(body.position, body.rotation);
            if (roomViewId == 0) pose.KinematicClientForce(float.PositiveInfinity);
        }
        return view;
    }

    private static void SetCollisionLayers(Rigidbody body, IReadOnlyList<Collider> parts)
    {
        int hingeLayer = LayerMask.NameToLayer("PhysGrabObjectHinge");
        if (hingeLayer < 0) throw new InvalidOperationException("The stock furniture collision layer is unavailable.");
        body.gameObject.layer = hingeLayer;
        body.gameObject.tag = "Phys Grab Object";
        int obstructionLayers = LayerMask.GetMask("PhysGrabObjectCart", "Enemy");
        foreach (Collider part in parts)
        {
            part.gameObject.layer = hingeLayer;
            part.gameObject.tag = "Phys Grab Object";
            // Stock hinges ignore cart chassis and enemies. These fronts also guard the raid's cargo lanes.
            part.includeLayers = obstructionLayers;
            part.layerOverridePriority = 1;
        }
    }

    internal static void MakeLoose(Rigidbody body, IReadOnlyList<Collider> parts, PhysGrabObject grab,
        PhysGrabObjectImpactDetector detector)
    {
        // Match the stock PhysGrabHinge transition to a loose physical object.
        DetectorIsHinge(detector) = false;
        DetectorIsBrokenHinge(detector) = true;
        HeavyBreakImpulse(grab) = true;
        body.useGravity = true;
        int layer = LayerMask.NameToLayer("PhysGrabObject");
        body.gameObject.layer = layer;
        foreach (Collider part in parts)
        {
            part.gameObject.layer = layer;
            part.includeLayers = 0;
            part.layerOverridePriority = 0;
        }
    }

    internal static float FallHeight(PhysGrabObject actor)
    {
        if (actor.TryGetComponent<NativeRaidCabinetMount>(out var marker) && marker.IsAnchored) return float.NegativeInfinity;
        return NativeRaidGravity.FellInRotaryVoid(actor.rb) ? float.PositiveInfinity : StockFallHeight;
    }

    [HarmonyPatch(typeof(PhysGrabObject), "Update")]
    internal static class FallHeightPatch
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var authority = AccessTools.Method(typeof(SemiFunc), nameof(SemiFunc.IsMasterClientOrSingleplayer));
            var transform = AccessTools.PropertyGetter(typeof(Component), nameof(Component.transform));
            var position = AccessTools.PropertyGetter(typeof(Transform), nameof(Transform.position));
            var y = AccessTools.Field(typeof(Vector3), nameof(Vector3.y));
            var detector = AccessTools.Field(typeof(PhysGrabObject), "impactDetector");
            var destroyDisable = AccessTools.Field(typeof(PhysGrabObjectImpactDetector), "destroyDisable");
            // HarmonyX links its label list against Mono's mscorlib.
            var labels = AccessTools.Field(typeof(CodeInstruction), "labels");
            int match = -1;
            for (int i = 6; i + 4 < code.Count; i++)
            {
                if (code[i].opcode != OpCodes.Ldc_R4 || code[i].operand is not float height || height != StockFallHeight ||
                    !code[i - 6].Calls(authority) || !code[i - 3].Calls(transform) || !code[i - 2].Calls(position) ||
                    !code[i - 1].LoadsField(y) || !code[i + 3].LoadsField(detector) || !code[i + 4].LoadsField(destroyDisable)) continue;

                var authorityExit = code[i - 5];
                var fallExit = code[i + 1];
                if ((authorityExit.opcode != OpCodes.Brfalse && authorityExit.opcode != OpCodes.Brfalse_S) ||
                    (fallExit.opcode != OpCodes.Bge_Un && fallExit.opcode != OpCodes.Bge_Un_S) ||
                    code[i - 4].opcode != OpCodes.Ldarg_0 || code[i + 2].opcode != OpCodes.Ldarg_0) continue;
                bool sameReturn = code.FindIndex(i + 5, instruction =>
                {
                    if (instruction.opcode != OpCodes.Ret) return false;
                    var destinations = (IList)labels.GetValue(instruction);
                    return destinations.Contains(authorityExit.operand) && destinations.Contains(fallExit.operand);
                }) >= 0;
                if (!sameReturn) continue;
                if (match != -1) throw new InvalidOperationException("The stock cabinet fall comparison is ambiguous.");
                match = i;
            }
            if (match == -1) throw new InvalidOperationException("The stock cabinet fall comparison is unavailable.");

            // Replace only the threshold. Stock still decides whether to destroy or recover the object.
            code[match].opcode = OpCodes.Ldarg_0;
            code[match].operand = null;
            code.Insert(match + 1, new CodeInstruction(OpCodes.Call, AccessTools.DeclaredMethod(typeof(FallHeightPatch), nameof(ActiveFallHeight))));
            return code;
        }

        private static float ActiveFallHeight(PhysGrabObject actor)
        {
            float height = FallHeight(actor);
            if (height != StockFallHeight || actor.transform.position.y >= StockFallHeight) return height;
            return CoopActorGravity.InsideLowRoom(actor, StockFallHeight) || NativeRaidGravity.InsideLowRoom(actor.rb) ||
                RingRuntime.InsideLowRoom(actor.rb) ? float.NegativeInfinity : height;
        }
    }
}

internal sealed class NativeRaidCabinetMount : MonoBehaviour, IPunObservable
{
    private static readonly AccessTools.FieldRef<NotValuableObject, int> HealthCurrent =
        AccessTools.FieldRefAccess<NotValuableObject, int>("healthCurrent");
    // Stock Breakable Wall Whole uses this damage profile for a thin panel.
    private const int DoorHealth = 15;
    private const float StateRefreshSeconds = 2f;
    private const int DetachedStateStride = DoorHealth + 1;
    internal Joint Joint;
    internal Rigidbody Anchor;
    private Rigidbody body;
    private IReadOnlyList<Collider> parts;
    private PhysGrabObject grab;
    private PhysGrabObjectImpactDetector detector;
    private NotValuableObject health;
    private PhysAttribute weight;
    private int remainingHealth;
    private bool detachable;
    private bool detached;
    private bool broken;

    internal bool IsAnchored => isActiveAndEnabled && !detached && Joint && Anchor && Anchor.isKinematic && Joint.connectedBody == Anchor;

    internal void InstallHealth(Rigidbody body, IReadOnlyList<Collider> parts, PhysGrabObject grab,
        PhysGrabObjectImpactDetector detector, bool detachable)
    {
        this.body = body;
        this.parts = parts;
        this.grab = grab;
        this.detector = detector;
        this.detachable = detachable;
        weight = ScriptableObject.CreateInstance<PhysAttribute>();
        weight.mass = body.mass;
        health = gameObject.AddComponent<NotValuableObject>();
        health.physAttributePreset = weight;
        health.hasHealth = true;
        // Keep the room-owned PhotonView alive after the moving leaf is removed.
        health.healthDestroy = false;
        health.healthMax = remainingHealth = DoorHealth;
        health.healthLossOnBreakLight = 5;
        health.healthLossOnBreakMedium = 5;
        health.healthLossOnBreakHeavy = 10;
    }

    private void OnDestroy()
    {
        if (weight) Destroy(weight);
    }

    private void OnJointBreak(float _)
    {
        if (!detachable || detached || broken || !SemiFunc.IsMasterClientOrSingleplayer()) return;
        // Stock hinge break damps the release impulse before the leaf becomes loose.
        body.AddForce(-body.linearVelocity * 2f, ForceMode.Impulse);
        body.AddTorque(-body.angularVelocity * 10f, ForceMode.Impulse);
        ApplyDetached();
    }

    private void ApplyDetached()
    {
        if (detached) return;
        detached = true;
        if (Joint) Destroy(Joint);
        Joint = null;
        NativeRaidCabinetGrab.MakeLoose(body, parts, grab, detector);
    }

    private void ApplyBroken()
    {
        if (broken) return;
        broken = true;
        var grabber = PhysGrabber.instance;
        if (grabber && grabber.grabbed && grabber.grabbedObjectTransform == transform)
            grabber.ReleaseObject(-1);
        grab.enabled = false;
        detector.enabled = false;
        body.detectCollisions = false;
        body.isKinematic = true;
        foreach (var part in parts)
            if (part) part.gameObject.SetActive(false);
        // Separate ornaments (such as the supply locker's sticker) move with the leaf too.
        foreach (var renderer in GetComponentsInChildren<Renderer>())
            renderer.enabled = false;
    }

    public void OnPhotonSerializeView(PhotonStream stream, PhotonMessageInfo info)
    {
        if (stream.IsWriting)
        {
            // Refresh irreversible changes for guests whose cabinet view binds later.
            int refresh = 1 + Mathf.FloorToInt(Time.unscaledTime / StateRefreshSeconds);
            int snapshot = broken ? -refresh : remainingHealth;
            if (detached && !broken) snapshot += refresh * DetachedStateStride;
            stream.SendNext(snapshot);
            return;
        }
        int state = (int)stream.ReceiveNext();
        if (info.Sender != PhotonNetwork.MasterClient || broken) return;
        if (state >= DetachedStateStride && detachable)
        {
            ApplyDetached();
            state %= DetachedStateStride;
        }
        remainingHealth = Mathf.Max(state, 0);
        if (remainingHealth == 0) ApplyBroken();
    }

    [HarmonyPatch(typeof(NotValuableObject), "Impact")]
    internal static class HealthImpactPatch
    {
        private static void Postfix(NotValuableObject __instance)
        {
            if (!SemiFunc.IsMasterClientOrSingleplayer() ||
                !__instance.TryGetComponent<NativeRaidCabinetMount>(out var mount) || mount.health != __instance ||
                !mount.detachable || mount.broken) return;
            mount.remainingHealth = Mathf.Max(0, HealthCurrent(__instance));
            if (mount.remainingHealth == 0) mount.ApplyBroken();
        }
    }
}
