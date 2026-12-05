using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using Contour4.NativeRaid.Runtime;
using ExitGames.Client.Photon;
using HarmonyLib;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine;
using Holder = (int Actor, int AvatarId, int Revive);

namespace Contour4.NativeRaid;

internal sealed partial class CoopPortalCargo : MonoBehaviour, IOnEventCallback, IInRoomCallbacks
{
    private const byte EventCode = 174;
    private const string Protocol = "Contour4.HeldPortal.10";
    private const int RequestLifetime = 1500;
    private const float RetryDelay = .20f;
    private const float CartReturnPull = .20f;
    private enum Packet { CargoRequest, CargoGrant, CargoConfirm, CargoCancel, CargoRejected, CargoCommitted, PlayerArrived, FarGripRequest, FarGripAccepted, FarGripRejected, CartCommitted, CartMemberRemoved, LooseCommitted }

    private static readonly AccessTools.FieldRef<PhysGrabber, PhysGrabObject> Held =
        AccessTools.FieldRefAccess<PhysGrabber, PhysGrabObject>("grabbedPhysGrabObject");
    private static readonly AccessTools.FieldRef<PhysGrabber, int> GrabRevision =
        AccessTools.FieldRefAccess<PhysGrabber, int>("grabRevision");
    private static readonly AccessTools.FieldRef<PhysGrabber, PhotonView> GrabberView =
        AccessTools.FieldRefAccess<PhysGrabber, PhotonView>("photonView");
    private static readonly AccessTools.FieldRef<PhysGrabber, Transform> GrabTransform =
        AccessTools.FieldRefAccess<PhysGrabber, Transform>("grabbedObjectTransform");
    private static readonly AccessTools.FieldRef<PhysGrabber, Vector3> GrabLocalPoint =
        AccessTools.FieldRefAccess<PhysGrabber, Vector3>("localGrabPosition");
    private static readonly AccessTools.FieldRef<PhysGrabCart, PhysGrabObjectGrabArea> CartGrabArea =
        AccessTools.FieldRefAccess<PhysGrabCart, PhysGrabObjectGrabArea>("physGrabObjectGrabArea");
    private static readonly AccessTools.FieldRef<PhysGrabber, Transform> OverrideGrabAnchor =
        AccessTools.FieldRefAccess<PhysGrabber, Transform>("overrideGrabPointTransform");
    private static readonly AccessTools.FieldRef<PhysGrabber, int> GrabInputStamp =
        AccessTools.FieldRefAccess<PhysGrabber, int>("grabInputTimestamp");
    private static readonly AccessTools.FieldRef<PhysGrabber, Vector3> GrabForce =
        AccessTools.FieldRefAccess<PhysGrabber, Vector3>("currentGrabForce");
    private static readonly AccessTools.FieldRef<PhysGrabber, Vector3> GrabTorque =
        AccessTools.FieldRefAccess<PhysGrabber, Vector3>("currentTorqueForce");
    private static readonly AccessTools.FieldRef<PhysGrabObject, PhotonView> ItemView =
        AccessTools.FieldRefAccess<PhysGrabObject, PhotonView>("photonView");
    private static readonly AccessTools.FieldRef<PhysGrabObject, PhotonTransformView> ItemTransform =
        AccessTools.FieldRefAccess<PhysGrabObject, PhotonTransformView>("photonTransformView");
    private static readonly AccessTools.FieldRef<PhotonTransformView, ushort> SentRevision =
        AccessTools.FieldRefAccess<PhotonTransformView, ushort>("teleportRevision");
    private static readonly AccessTools.FieldRef<PhotonTransformView, ushort> ReceivedRevision =
        AccessTools.FieldRefAccess<PhotonTransformView, ushort>("receivedTeleportRevision");
    private static readonly AccessTools.FieldRef<PhotonTransformView, Vector3> ReceivedPosition =
        AccessTools.FieldRefAccess<PhotonTransformView, Vector3>("receivedPosition");
    private static readonly AccessTools.FieldRef<PhotonTransformView, Quaternion> ReceivedRotation =
        AccessTools.FieldRefAccess<PhotonTransformView, Quaternion>("receivedRotation");
    private static readonly AccessTools.FieldRef<PlayerAvatar, Vector3> RemoteFeet =
        AccessTools.FieldRefAccess<PlayerAvatar, Vector3>("clientPosition");
    private static readonly AccessTools.FieldRef<PlayerAvatar, bool> Disabled =
        AccessTools.FieldRefAccess<PlayerAvatar, bool>("isDisabled");
    private static readonly AccessTools.FieldRef<PlayerAvatar, bool> Tumbling =
        AccessTools.FieldRefAccess<PlayerAvatar, bool>("isTumbling");
    private static readonly AccessTools.FieldRef<PlayerAvatar, int> ReviveRevision =
        AccessTools.FieldRefAccess<PlayerAvatar, int>("cameraCullingTransitionRevision");
    private static readonly AccessTools.FieldRef<PhysGrabObject, bool> IsPlayer =
        AccessTools.FieldRefAccess<PhysGrabObject, bool>("isPlayer");
    private static readonly AccessTools.FieldRef<PhysGrabObject, bool> IsEnemy =
        AccessTools.FieldRefAccess<PhysGrabObject, bool>("isEnemy");
    private static readonly AccessTools.FieldRef<PhysGrabObject, PhysGrabObjectImpactDetector> Impact =
        AccessTools.FieldRefAccess<PhysGrabObject, PhysGrabObjectImpactDetector>("impactDetector");

    private static CoopPortalCargo active;
    private RaidAssembly raid;
    private PhotonView entry;
    private LevelGenerator generator;
    private Room room;
    private int masterActor;
    private IReadOnlyDictionary<Transform, Collider> stops;

    private static int nextRequest, nextTicket;
    private float retryAt;
    private LocalRequest pending;
    private readonly CoopPortalHost<HostRequest, object[]> host = new();
    private readonly Dictionary<Holder, Route> routes = new();
    private readonly Dictionary<Holder, GrabProgress> stockGrabs = new();
    private readonly Dictionary<int, int> departed = new();
    private readonly Dictionary<int, int> appliedCargo = new();
    private readonly Dictionary<Holder, int> latestArrival = new();
    private readonly Dictionary<int, PlayerArrival> waitingPlayerArrivals = new();
    private readonly List<int> finishedPlayerArrivals = new();
    private readonly Dictionary<PhotonTransformView, ushort> replicaRevisions = new();
    private readonly Dictionary<PlayerAvatar, ReplicaArrival> avatarArrivals = new();
    private float nextRejectionLog;
    private float nextPlayerRejectionLog;

    internal static CoopPortalCargo Bind(RaidAssembly raid, PhotonView entry, IReadOnlyDictionary<Transform, Collider> stops)
    {
        var transit = raid.gameObject.AddComponent<CoopPortalCargo>();
        transit.raid = raid;
        transit.entry = entry;
        transit.generator = LevelGenerator.Instance;
        transit.room = PhotonNetwork.CurrentRoom;
        transit.masterActor = PhotonNetwork.MasterClient.ActorNumber;
        transit.stops = stops;
        active = transit;
        return transit;
    }

    private bool SameRaid => raid && raid.Context != null && generator && generator == LevelGenerator.Instance &&
        entry && entry.isActiveAndEnabled && entry.ViewID > 0 && room != null &&
        PhotonNetwork.InRoom && ReferenceEquals(room, PhotonNetwork.CurrentRoom) && PhotonNetwork.MasterClient?.ActorNumber == masterActor &&
        !NativeRaidCoopSession.LeavingRoom;

    private bool Ready => SameRaid && SemiFunc.LevelGenDone() && GameDirector.instance &&
        GameDirector.instance.currentState == GameDirector.gameState.Main;

    private void OnEnable()
    {
        if (raid) active = this;
        PhotonNetwork.AddCallbackTarget(this);
    }

    private void OnDisable()
    {
        PhotonNetwork.RemoveCallbackTarget(this);
        if (active == this) active = null;
        ResetLocal();
        ClearRaid();
    }

    private void ClearRaid()
    {
        host.Clear();
        routes.Clear();
        stockGrabs.Clear();
        departed.Clear();
        appliedCargo.Clear();
        latestArrival.Clear();
        waitingPlayerArrivals.Clear();
        finishedPlayerArrivals.Clear();
        replicaRevisions.Clear();
        ClearCartGroups();
        avatarArrivals.Clear();
        farGripRequests.Clear();
        pending = null;
        pendingFarGrip = null;
        deferredArrival = null;
    }

    internal void ResetLocal()
    {
        pendingFarGrip = null;
        deferredArrival = null;
        if (pending is not { } request) return;
        if (SameRaid && request.Confirmed && request.Hatch.HasValue && CurrentHatchParticipants(request))
        {
            QueryHatchResult(request);
            return;
        }
        pending = null;
        if (SameRaid) Send(Envelope(request.Token, Packet.CargoCancel), masterActor);
    }

    private void FixedUpdate()
    {
        if (!SameRaid)
        {
            ClearRaid();
            return;
        }
        if (pending is { Confirmed: true, Hatch: not null } hatch && !CurrentHatchParticipants(hatch)) ResetLocal();
        bool ready = Ready;
        RetryPlayerArrivals(ready);
        if (!ready) return;
        RetryCartGroups();

        var controller = PlayerController.instance;
        if (pending is { Confirmed: true, Hatch: not null } paired)
        {
            if (!FinishPendingHatch(paired, controller) &&
                (!WithinRequestLifetime(paired.Stamp) || !MatchesPendingHold(paired, paired.Avatar.physGrabber)))
                QueryHatchResult(paired);
            return;
        }

        if (PhotonNetwork.IsMasterClient)
        {
            host.Expire(plan => WithinRequestLifetime(plan.Stamp) && ValidHold(plan.Avatar, plan.Item, plan.Revision) &&
                IsLiveActor(room.GetPlayer(plan.Actor)));
            foreach (var avatar in GameDirector.instance.PlayerList)
                if (CanCrossWith(avatar) && CanCarry(avatar.physGrabber, out var held) &&
                    (CurrentRoute(avatar.physGrabber) != null || InContactWithPortal(held)))
                    CoopReleasedCargoContact.Record(held);
        }

        var owner = controller ? controller.playerAvatarScript : null;
        if (!CoopMotion.IsLocalPlayer(controller, owner) || !CanCrossWith(owner))
        {
            ResetLocal();
            return;
        }
        PhysGrabber hand = owner.physGrabber;
        StepFarGrip();
        if (pendingFarGrip != null) return;
        if (pending is { } request)
        {
            if (!MatchesPendingHold(request, hand) || (request.Confirmed
                    ? !request.ExpectsPose(ItemPoseRevision(request.Item))
                    : !CanCarry(hand, out _) || !CanConfirmLocal(request, controller, owner)))
                ResetLocal();
            return;
        }

        if (Time.unscaledTime < retryAt || !CanCarry(hand, out var item)) return;
        int revision = GrabRevision(hand);
        foreach (var portal in raid.Context.Portals)
        {
            if (!TryTarget(owner, item, portal, controller.rb.position, out _) || !NearLip(item, portal)) continue;
            int token = ++nextRequest;
            if (PhotonNetwork.IsMasterClient)
            {
                CommitCargo(new HostRequest(owner.photonView.OwnerActorNr, owner, item, revision, portal, PhotonNetwork.ServerTimestamp), token);
            }
            else
            {
                int stamp = PhotonNetwork.ServerTimestamp;
                var message = Envelope(token, Packet.CargoRequest, owner.photonView.ViewID, ItemView(item).ViewID,
                    revision, portal.Id, stamp);
                if (Send(message, masterActor)) pending = new LocalRequest(token, owner, item, revision, portal, stamp);
            }
            if (!PhotonNetwork.IsMasterClient) retryAt = Time.unscaledTime + RetryDelay;
            return;
        }
    }

    private bool InContactWithPortal(PhysGrabObject item)
    {
        foreach (var portal in raid.Context.Portals)
            if (NearLip(item, portal)) return true;
        return false;
    }

    private static bool NearLip(PhysGrabObject item, NativeRaidPortal portal)
    {
        if (CoopPortalStopContact.Contains(portal.Entrance, item.rb)) return true;
        var mouth = CargoMouth.ForPortal(portal);
        var center = mouth.Local(item.rb.worldCenterOfMass);
        // The cheap frame check avoids reading compound collider hulls in the rest of the raid.
        if (Mathf.Abs(center.x) > mouth.HalfWidth || Mathf.Abs(center.y) > mouth.HalfHeight ||
            center.z >= mouth.Depth || center.z <= mouth.Depth - 3f)
            return false;
        if (PortalCargoDoor.TryLipHull(item.rb, mouth, out _)) return true;
        var cart = PortalCargoDoor.CartFor(item);
        return PortalCargoDoor.IsValidCart(cart, item.rb) && PortalCargoDoor.BasketTouchesLip(cart, item.rb, mouth);
    }

    private bool TryTarget(PlayerAvatar avatar, PhysGrabObject item, NativeRaidPortal portal, Vector3 feet, out Vector3 target)
    {
        target = default;
        var hand = avatar.physGrabber;
        var trackedRoute = CurrentRoute(hand);
        var mappedPortal = trackedRoute?.Portal;
        if (!CoopMotion.AllowsPortal(portal) || mappedPortal != null && !ReversePair(mappedPortal, portal)) return false;
        var holderSide = mappedPortal ?? portal;
        var local = holderSide.Entrance.InverseTransformPoint(feet);
        if (!ValidPoint(feet) || local.z >= holderSide.DoorCrossingDepth + .04f ||
            local.z < -hand.grabReleaseDistance || Mathf.Abs(local.x) > holderSide.HalfWidth + hand.grabReleaseDistance)
            return false;

        var raw = RawPull(hand);
        if (!ValidPoint(raw) || (raw - feet).sqrMagnitude > Mathf.Pow(hand.grabReleaseDistance + 1f, 2f)) return false;
        if (!hand.isLocal)
        {
            int age = unchecked(PhotonNetwork.ServerTimestamp - GrabInputStamp(hand));
            if (age is < -500 or > 1000 || trackedRoute?.AvatarArrivalStamp is int arrived &&
                !NewerStamp(GrabInputStamp(hand), arrived)) return false;
        }

        Vector3 pull = MapRoutePoint(mappedPortal, raw);
        var mouth = CargoMouth.ForPortal(portal);
        Vector3 grab = GripPoint(hand, item);
        var cart = PortalCargoDoor.CartFor(item);
        if (cart && cart.cartGrabPoint && OverrideGrabAnchor(hand) == cart.cartGrabPoint &&
            CartGrabArea(cart) is { } area && area && area.listOfAllGrabbers.Contains(hand))
            grab = PortalGrip.BodyPoint(item.rb, cart.cartGrabPoint, Vector3.zero);
        // The solid stop advances the cart as a group. Require fresh pull toward
        // the receiving mouth before treating that advance as a return request.
        if (cart && trackedRoute?.CartArrival is { } arrival && portal.Reverses(arrival.Crossing) &&
            WaitingForCartReturn(arrival, pull))
            return false;
        target = PortalGrip.TargetCenter(item.rb, grab, pull);
        if (cart) target -= Vector3.Project(target - item.rb.worldCenterOfMass, portal.EntryFloor.Up);
        return CoopPortalStopContact.Contains(portal.Entrance, item.rb)
            ? Vector3.Dot(target - item.rb.worldCenterOfMass, mouth.Forward) > .035f
            : PortalCargoDoor.PullsThroughLip(mouth, item.rb, target, cart);
    }

    private bool TryPrepare(HostRequest plan, out NativeRaidPortalCargo.Motion motion, out CoopPortalLoad load,
        out CargoGrip[] grips, out string rejection)
    {
        motion = default;
        load = null;
        grips = null;
        rejection = "raid, actor or stock grab changed";
        var avatar = plan.Avatar;
        var portal = plan.Portal;
        if (!PhotonNetwork.IsMasterClient || !WithinRequestLifetime(plan.Stamp) || !ValidHold(avatar, plan.Item, plan.Revision) ||
            ReviveRevision(avatar) != plan.Revive || ItemView(plan.Item).ViewID != plan.ItemId ||
            !IsLiveActor(room.GetPlayer(plan.Actor)) ||
            avatar.photonView.OwnerActorNr != plan.Actor || plan.Item.gameObject.scene != gameObject.scene ||
            !stops.TryGetValue(portal.Entrance, out var entryStop) || !stops.TryGetValue(portal.Exit, out var exitStop))
            return false;
        Vector3 feet = avatar.physGrabber.isLocal && PlayerController.instance ? PlayerController.instance.rb.position : RemoteFeet(avatar);
        if (plan.Hatch is { } hatch)
            return TryPrepareHatch(plan, hatch, feet, out motion, out load, out grips, out rejection);

        var reverse = FindReverse(portal);
        rejection = "unavailable portal or native pull target did not cross";
        if (reverse == null || Conflicts(avatar, plan.Item, portal) ||
            !TryTarget(avatar, plan.Item, portal, feet, out var target)) return false;
        if (plan.Item.rb.isKinematic && NearLip(plan.Item, portal) &&
            PortalCargoDoor.CanGuide(plan.Item, portal.IsFloorAlignedDoor && reverse.IsFloorAlignedDoor, requireDynamic: false))
            CoopActorGravity.ReclaimForPortal(plan.Item);
        if (!CoopLoosePortalCargo.TryPrepareAtLip(raid, portal, reverse, entryStop, exitStop, plan.Item, false, target,
            out motion, out load, out rejection)) return false;
        rejection = "stock holders have incompatible portal routes";
        if (!TryCaptureCargoGrips(plan, motion, out grips)) return false;
        rejection = null;
        return true;
    }

    private object[] CommitCargo(HostRequest plan, int token)
    {
        if (!TryPrepare(plan, out var motion, out var load, out var grips, out var rejection) ||
            plan.Load != null && (!plan.Load.SameBodies(load) || !SameGrips(plan.Grips, grips)))
        {
            ReportRejection(plan, rejection ?? "load or grip membership changed");
            return null;
        }
        var item = plan.Item;
        var before = item.rb.position;
        foreach (var grip in grips)
            GrabForce(grip.Hand) = GrabTorque(grip.Hand) = Vector3.zero;

        load.Commit(motion);
        CoopReleasedCargoContact.Record(item);
        ushort itemPose = ItemPoseRevision(item);
        int stamp = PhotonNetwork.ServerTimestamp;
        foreach (var grip in grips)
        {
            ReceiveCargoGrip(grip, plan.Portal, plan.ItemId, itemPose, token, stamp);
            if (load.Cart && routes.TryGetValue(grip.Holder, out var route) && route.CargoCrossing == plan.Portal &&
                route.ItemId == plan.ItemId && route.Revision == grip.Revision && route.ItemPose == itemPose)
            {
                var receiving = plan.Portal.Exit;
                Vector3 pull = MapRoutePoint(route.Portal, RawPull(grip.Hand));
                route.CartArrival = new CartArrival(plan.Portal, receiving.InverseTransformPoint(pull).z);
            }
            RepositionGrip(grip.Hand, item);
        }

        var snapshots = BuildCargoSnapshots(load);
        var message = Envelope(token, Packet.CargoCommitted, plan.Actor, plan.Avatar.photonView.ViewID,
            ItemView(item).ViewID, plan.Revision, plan.Portal.Id, stamp, snapshots, plan.Revive,
            EncodeCargoGrips(grips));
        if (plan.Hatch.HasValue || load.Cart)
        {
            Array.Resize(ref message, message.Length + 1);
            message[^1] = plan.Hatch.HasValue ? motion.Destination : true;
        }
        Broadcast(message);
        PresentCargoCommit(load, plan.Portal, before);
        if (plan.Hatch.HasValue && plan.Avatar.physGrabber.isLocal)
            FinishHatchOwner(plan.Avatar, item, plan.Portal, motion.Destination, token, plan.Revision);
        NativeRaidFeature.MapDiagnostics?.LogInfo($"[Contour4 Map] Cargo {ItemView(item).ViewID} actor {plan.Actor}, " +
            $"grab {plan.Revision}, operation {token}, {plan.Portal.Id}, held target at solid lip, " +
            $"bodies {load.Items.Length}, grips {grips.Length}, {before} -> {item.rb.position}.");
        return message;
    }

    private void ReportRejection(HostRequest plan, string reason)
    {
        if (NativeRaidFeature.MapDiagnostics is not { } diagnostics) return;
        if (Time.unscaledTime < nextRejectionLog) return;
        nextRejectionLog = Time.unscaledTime + .75f;
        var body = plan.Item ? plan.Item.rb : null;
        string pose = body ? FormattableString.Invariant($" item={plan.Item.name} pose={body.position:F5}/{body.rotation:F5}") : "";
        diagnostics.LogInfo($"[Contour4 Map] Cargo {plan.ItemId} actor {plan.Actor}, " +
            $"grab {plan.Revision}, {plan.Portal.Id}, no transfer ({reason}).{pose}");
    }

    internal void ReportPlayerRejection(PlayerController controller, PlayerAvatar avatar, NativeRaidPortal portal,
        Vector3 before, string reason)
    {
        if (NativeRaidFeature.MapDiagnostics is not { } diagnostics || Time.unscaledTime < nextPlayerRejectionLog) return;
        nextPlayerRejectionLog = Time.unscaledTime + .75f;
        var held = avatar.physGrabber ? Held(avatar.physGrabber) : null;
        var view = held ? ItemView(held) : null;
        diagnostics.LogInfo($"[Contour4 Map] {(PhotonNetwork.IsMasterClient ? "host" : "guest")} portal {portal.Id}, " +
            $"player blocked ({reason}), avatar view {avatar.photonView.ViewID}, held view {(view ? view.ViewID : 0)}, " +
            $"feet {before} -> {controller.rb.position}.");
    }

    internal bool TryCrossPlayer(PlayerController controller, PlayerAvatar avatar, NativeRaidPortal portal, Vector3 before)
    {
        var hand = avatar.physGrabber;
        if (!portal.Door && hand && hand.grabbed)
        {
            if (!CanPlanPlayerPassage(portal) || !TryHolder(avatar, out var hatchHolder) || !CanCarry(hand, out var cargo))
                return false;
            return BeginHatchCrossing(controller, avatar, cargo, portal, before, hatchHolder, GrabRevision(hand));
        }

        if (!TryPlanPlayerPassage(controller, avatar, portal, before, controller.rb.position, out var passage, out var rejection))
        {
            ReportPlayerRejection(controller, avatar, portal, before, rejection);
            return false;
        }
        var (holder, item, route, landing) = passage;
        bool carrying = item;
        CurrentRoute(hand);
        int token = ++nextRequest;
        int itemId = carrying ? ItemView(item).ViewID : 0;
        int revision = carrying ? GrabRevision(hand) : 0;
        ushort itemPose = carrying ? ItemPoseRevision(item) : (ushort)0;
        var motion = new NativeRaidPortalCargo.Motion(controller.rb.position, landing, portal.TravelRotation);
        var grip = carrying ? new NativeRaidPortalCargo.GrabPose(hand, motion, keepGrip: true) : default;
        CoopPlayerGravity.CrossPortal(controller, avatar, portal, landing);
        grip.Apply();
        int stamp = PhotonNetwork.ServerTimestamp;
        if (carrying)
            StoreRoute(holder, itemId, revision, token, route, itemPose, operationStamp: stamp, avatarCrossing: portal);
        Broadcast(Envelope(token, Packet.PlayerArrived, holder.AvatarId, portal.Id, landing,
            controller.rb.rotation, stamp, itemId, revision, holder.Revive, route?.Id ?? string.Empty,
            (int)itemPose));
        NativeRaidFeature.MapDiagnostics?.LogInfo($"[Contour4 Map] Actor {holder.Actor} portal {portal.Id}, " +
            $"player threshold {before} -> {landing}, held view {itemId}.");
        return true;
    }

    internal bool CanPreviewPlayerDoor(PlayerController controller, PlayerAvatar avatar, NativeRaidPortal portal,
        Vector3 before, Vector3 feet) =>
        portal.Door && TryPlanPlayerPassage(controller, avatar, portal, before, feet, out _, out _);

    private bool CanPlanPlayerPassage(NativeRaidPortal portal) =>
        // A door may move its cargo before or after the holder. Only a hatch
        // or a far-hand acquisition needs both sides to wait for a result.
        Ready && pendingFarGrip == null && (pending == null || portal.Door && !pending.Hatch.HasValue);

    private bool TryPlanPlayerPassage(PlayerController controller, PlayerAvatar avatar, NativeRaidPortal portal,
        Vector3 before, Vector3 feet, out (Holder Holder, PhysGrabObject Item, NativeRaidPortal Route, Vector3 Landing) passage,
        out string rejection)
    {
        passage = default;
        rejection = "raid or outstanding cargo request prevents passage";
        if (!CanPlanPlayerPassage(portal)) return false;
        rejection = "local avatar view unavailable";
        if (!TryHolder(avatar, out var holder)) return false;
        var hand = avatar.physGrabber;
        bool carrying = hand && hand.grabbed;
        PhysGrabObject item = null;
        NativeRaidPortal nextRoute = null;
        if (carrying)
        {
            rejection = "held body or grip route is ineligible";
            var reverse = FindReverse(portal);
            var previousRoute = ResolveRoute(hand, update: false)?.Portal;
            if (!CanCarry(hand, out item) || !CoopMotion.AllowsPortal(portal) || reverse == null ||
                !PortalCargoDoor.CanGuide(item, reverse.IsFloorAlignedDoor, requireDynamic: false) ||
                previousRoute != null && previousRoute != portal) return false;
            if (previousRoute == null) nextRoute = reverse;
        }
        if (!CoopPortalClearance.TryLand(raid, portal, before, feet, out var landing, out rejection,
            avatar.transform, controller.rb, item ? item.rb : null)) return false;
        passage = (holder, item, nextRoute, landing);
        return true;
    }

    private void ReceivePlayerArrival(int actor, int token, object[] data)
    {
        if (data.Length != 14 || data[4] is not int avatarId || data[5] is not string portalId ||
            data[6] is not Vector3 feet || !ValidPoint(feet) || data[7] is not Quaternion turn ||
            !ValidRotation(turn) || data[8] is not int stamp || !PlausibleStamp(stamp) ||
            data[9] is not int itemId || data[10] is not int revision ||
            data[11] is not int revive || data[12] is not string routeId || data[13] is not int itemPose ||
            itemPose is < 0 or > ushort.MaxValue || itemId < 0 ||
            (itemId == 0 ? revision != 0 || routeId.Length != 0 || itemPose != 0 : revision <= 0)) return;

        var arrival = new PlayerArrival((actor, avatarId, revive), token, portalId, feet, turn, stamp,
            itemId, revision, routeId, (ushort)itemPose);
        bool heldGuest = itemId > 0 && PhotonNetwork.IsMasterClient && actor != masterActor;
        bool ready = Ready;
        if (!ready && !heldGuest) return;
        bool hasWaiting = waitingPlayerArrivals.TryGetValue(actor, out var waiting);
        if (hasWaiting)
        {
            // A repeated token cannot change the immutable candidate while it waits.
            if (token == waiting.Token) return;
            if (arrival.Holder != waiting.Holder)
            {
                if (!ReceiveHolder(arrival.Holder, stamp, out var candidate) || !candidate) return;
                if (WithinRequestLifetime(waiting.Stamp) && ReceiveHolder(waiting.Holder, waiting.Stamp, out _) &&
                    PhotonView.Find(waiting.Holder.AvatarId)) return;
            }
        }

        var result = ApplyPlayerArrival(arrival, ready, heldGuest);
        bool replacesWaiting = hasWaiting && (arrival.Holder != waiting.Holder || token > waiting.Token);
        if (result == ArrivalStatus.Waiting && (!hasWaiting || replacesWaiting))
            waitingPlayerArrivals[actor] = arrival;
        else if (result == ArrivalStatus.Accepted && replacesWaiting)
            waitingPlayerArrivals.Remove(actor);
    }

    private void RetryPlayerArrivals(bool ready)
    {
        finishedPlayerArrivals.Clear();
        foreach (var (actor, arrival) in waitingPlayerArrivals)
            if (!WithinRequestLifetime(arrival.Stamp) ||
                ApplyPlayerArrival(arrival, ready, arrival.ItemId > 0 && PhotonNetwork.IsMasterClient && actor != masterActor) != ArrivalStatus.Waiting)
                finishedPlayerArrivals.Add(actor);
        foreach (int actor in finishedPlayerArrivals) waitingPlayerArrivals.Remove(actor);
    }

    private ArrivalStatus ApplyPlayerArrival(PlayerArrival arrival, bool ready, bool heldGuest)
    {
        var holder = arrival.Holder;
        int token = arrival.Token, stamp = arrival.Stamp, itemId = arrival.ItemId, revision = arrival.Revision;
        var feet = arrival.Feet;
        if (heldGuest && !WithinRequestLifetime(stamp) ||
            latestArrival.TryGetValue(holder, out int lastArrival) && token <= lastArrival ||
            !ReceiveHolder(holder, stamp, out var avatar) || avatar && avatar.photonView.IsMine)
            return ArrivalStatus.Rejected;

        var portal = FindPortal(arrival.PortalId);
        var reverse = portal == null ? null : FindReverse(portal);
        if (portal == null || itemId > 0 && !CoopMotion.AllowsPortal(portal) ||
            heldGuest && !CoopMotion.AllowsPortal(reverse) ||
            !RouteInDirection(arrival.RouteId, reverse, out var route))
            return ArrivalStatus.Rejected;
        var fit = ExitFit(portal, feet, avatar);
        if (fit != ArrivalStatus.Accepted) return WithinRequestLifetime(stamp) ? fit : ArrivalStatus.Rejected;
        if (!ready && !heldGuest) return ArrivalStatus.Waiting;

        if (heldGuest)
        {
            if (!avatar && PhotonView.Find(holder.AvatarId)) return ArrivalStatus.Rejected;
            var status = CheckOwnerArrival(arrival, avatar, portal, reverse, out ushort knownPose);
            if (!ready && status != ArrivalStatus.Rejected) return ArrivalStatus.Waiting;
            if (status != ArrivalStatus.Accepted) return status;
            if (!ReceiveAvatarGrip(holder, itemId, revision, token, route, arrival.ItemPose, stamp, portal, knownPose))
                return ArrivalStatus.Rejected;
        }

        // The absolute grip topology and the optional pose correction have different
        // lifetimes. A newer stock feet sample can already be far beyond the doorway.
        latestArrival[holder] = token;
        if (avatar && avatar.physGrabber) ObserveGrab(holder, GrabRevision(avatar.physGrabber));
        if (itemId > 0 && !heldGuest)
            ReceiveAvatarGrip(holder, itemId, revision, token, route, arrival.ItemPose, stamp, portal);
        if (!avatar) return ArrivalStatus.Accepted;
        avatarArrivals.TryGetValue(avatar, out var current);
        if (current.Holder != holder) current = new ReplicaArrival(holder);
        if (token <= current.Token) return ArrivalStatus.Accepted;
        current.Token = token;
        Vector3 known = RemoteFeet(avatar);
        bool snaps = WithinRequestLifetime(stamp) && (current.StockStamp is not int sample || NewerStamp(stamp, sample)) &&
            (current.ArrivalStamp is not int previous || NewerStamp(stamp, previous)) &&
            ((known - portal.Entrance.position).sqrMagnitude <= 9f || (known - feet).sqrMagnitude <= 4f);
        if (snaps)
        {
            NativeRaidPlayerPose.SnapReplica(avatar, feet, arrival.Turn);
            Enemies.CoopPortalPursuit.RecordPortalArrival(raid.Context, avatar, feet, stamp);
            current.ArrivalStamp = stamp;
        }
        avatarArrivals[avatar] = current;
        NativeRaidFeature.MapDiagnostics?.LogInfo($"[Contour4 Map] {(PhotonNetwork.IsMasterClient ? "host" : "guest")} " +
            $"portal {portal.Id}, accepted peer avatar view {holder.AvatarId}, held view {itemId}, " +
            $"replica {(snaps ? "snapped" : "kept native pose")} at {feet}.");
        return ArrivalStatus.Accepted;
    }

    private ArrivalStatus CheckOwnerArrival(PlayerArrival arrival, PlayerAvatar avatar,
        NativeRaidPortal portal, NativeRaidPortal reverse, out ushort knownPose)
    {
        knownPose = 0;
        if (SupersededByStock(arrival.Holder, arrival.Revision)) return ArrivalStatus.Rejected;
        if (!avatar || !avatar.physGrabber) return ArrivalStatus.Waiting;
        var hand = avatar.physGrabber;
        var handView = GrabberView(hand);
        if (hand.playerAvatar && hand.playerAvatar != avatar ||
            handView && handView.Owner != room.GetPlayer(arrival.Holder.Actor) ||
            NewerGrab(GrabRevision(hand), arrival.Revision)) return ArrivalStatus.Rejected;
        if (!handView || !hand.playerAvatar || GrabRevision(hand) != arrival.Revision) return ArrivalStatus.Waiting;

        var held = Held(hand);
        if (held && ItemView(held) && ItemView(held).ViewID > 0 && ItemView(held).ViewID != arrival.ItemId)
            return ArrivalStatus.Rejected;
        var item = FindItem(arrival.ItemId);
        if (!item || !ValidHold(avatar, item, arrival.Revision)) return ArrivalStatus.Waiting;
        if (item.gameObject.scene != gameObject.scene ||
            !PortalCargoDoor.CanGuide(item, portal.IsFloorAlignedDoor && reverse.IsFloorAlignedDoor, requireDynamic: false))
            return ArrivalStatus.Rejected;

        knownPose = ItemPoseRevision(item);
        if (knownPose != arrival.ItemPose && knownPose != unchecked((ushort)(arrival.ItemPose + 1)))
            return RevisionReached(knownPose, arrival.ItemPose) ? ArrivalStatus.Rejected : ArrivalStatus.Waiting;

        Vector3 known = RemoteFeet(avatar);
        if (!ValidPoint(known)) return ArrivalStatus.Waiting;
        var mouth = CargoMouth.ForPortal(portal);
        Vector3 local = mouth.Local(known);
        bool nearApproach = Mathf.Abs(local.x) <= mouth.HalfWidth + RaidAssembly.StockPlayerRadius &&
            local.y >= -mouth.HalfHeight - .20f && local.y + CoopPortalClearance.ReplicaHeight(avatar) <= mouth.HalfHeight + .20f &&
            Mathf.Abs(local.z - mouth.Depth) <= 1f;
        bool observedArrival = (known - arrival.Feet).sqrMagnitude <= 1f ||
            raid.Context.TryGetFloor(known, out var floor) && floor == portal.ExitFloor;
        return nearApproach || observedArrival ? ArrivalStatus.Accepted : ArrivalStatus.Waiting;
    }

    private enum ArrivalStatus { Rejected, Waiting, Accepted }
    private sealed class PlayerArrival(Holder holder, int token, string portalId, Vector3 feet,
        Quaternion turn, int stamp, int itemId, int revision, string routeId, ushort itemPose)
    {
        internal readonly Holder Holder = holder;
        internal readonly int Token = token, Stamp = stamp, ItemId = itemId, Revision = revision;
        internal readonly string PortalId = portalId, RouteId = routeId;
        internal readonly Vector3 Feet = feet;
        internal readonly Quaternion Turn = turn;
        internal readonly ushort ItemPose = itemPose;
    }

    private static ArrivalStatus ExitFit(NativeRaidPortal portal, Vector3 feet, PlayerAvatar avatar)
    {
        if (!portal.Door)
        {
            bool fits = CoopPortalClearance.IsRemoteCrouched(avatar)
                ? portal.IsHatchArrival(feet, candidate => CoopPortalClearance.PlayerTravelClear(candidate, candidate,
                    portal.ExitFloor.Up, Quaternion.identity, avatar.transform, null, support: portal.ExitFloor.Support.Contains,
                    relevant: hit => CoopPortalClearance.AuthoredHatchGeometry(hit, portal.ExitFloor.LiveFrame)))
                : portal.IsHatchArrival(feet);
            return fits ? ArrivalStatus.Accepted : ArrivalStatus.Rejected;
        }
        var local = portal.Exit.InverseTransformPoint(feet);
        float headroom = portal.HalfHeight + .03f - local.y;
        if (local.z < portal.DoorCrossingDepth - 1f || local.z > portal.DoorCrossingDepth + .03f ||
            Mathf.Abs(local.x) + RaidAssembly.StockPlayerRadius > portal.HalfWidth + .03f ||
            local.y < -portal.HalfHeight - .16f || headroom < CoopPortalClearance.CrouchedPlayerHeight)
            return ArrivalStatus.Rejected;
        // The reliable arrival can precede either of the two stock posture updates.
        return headroom >= CoopPortalClearance.ReplicaHeight(avatar) ? ArrivalStatus.Accepted : ArrivalStatus.Waiting;
    }

    private object[] Envelope(int token, Packet packet, params object[] fields)
    {
        var data = new object[4 + fields.Length];
        data[0] = Protocol;
        data[1] = entry.ViewID;
        data[2] = token;
        data[3] = (int)packet;
        Array.Copy(fields, 0, data, 4, fields.Length);
        return data;
    }

    private static bool Send(object[] data, int actor) => PhotonNetwork.RaiseEvent(EventCode, data,
        new RaiseEventOptions { TargetActors = new[] { actor } }, SendOptions.SendReliable);

    private static void Broadcast(object[] data) => PhotonNetwork.RaiseEvent(EventCode, data,
        new RaiseEventOptions { Receivers = ReceiverGroup.Others }, SendOptions.SendReliable);

    public void OnEvent(EventData ev)
    {
        if (ev.Code != EventCode || !SameRaid || ev.CustomData is not object[] data || data.Length < 4 ||
            data[0] is not string protocol || protocol != Protocol ||
            data[1] is not int raidView || raidView != entry.ViewID || data[2] is not int token || token <= 0 ||
            data[3] is not int kind) return;

        if (!Ready && !(ev.Sender != masterActor && PhotonNetwork.IsMasterClient &&
                (Packet)kind == Packet.PlayerArrived && data.Length == 14 && data[9] is int heldItem && heldItem > 0) &&
            !(ev.Sender == masterActor && !PhotonNetwork.IsMasterClient &&
            ((Packet)kind is Packet.CartCommitted or Packet.CartMemberRemoved ||
            (Packet)kind == Packet.CargoCommitted && data[^1] is true ||
            pending is { Confirmed: true, Hatch: not null } request && request.Token == token &&
            (Packet)kind is Packet.CargoCommitted or Packet.CargoRejected))) return;

        switch ((Packet)kind)
        {
            case Packet.PlayerArrived:
                ReceivePlayerArrival(ev.Sender, token, data);
                break;
            case Packet.FarGripRequest when PhotonNetwork.IsMasterClient && ev.Sender != masterActor:
                ReceiveFarGripRequest(ev.Sender, token, data);
                break;
            case Packet.FarGripAccepted or Packet.FarGripRejected when ev.Sender == masterActor && !PhotonNetwork.IsMasterClient:
                ReceiveFarGripResult(token, (Packet)kind, data);
                break;
            case Packet.CargoCommitted when ev.Sender == masterActor && !PhotonNetwork.IsMasterClient:
                ReceiveCommit(token, data);
                break;
            case Packet.CartCommitted when ev.Sender == masterActor && !PhotonNetwork.IsMasterClient:
                ReceiveLooseCart(data);
                break;
            case Packet.LooseCommitted when ev.Sender == masterActor && !PhotonNetwork.IsMasterClient &&
                data.Length == 7 && data[4] is int stamp && PlausibleStamp(stamp) && data[5] is object[] { Length: 2 } single &&
                single[0] is int id && id > 0 && single[1] is byte[] { Length: CoopPortalSnapshot.FullLength } sample &&
                data[6] is string doorId && FindPortal(doorId) is { Door: true } door &&
                FindItem(id) is { } moved && moved && CoopPortalSnapshot.TryReadRevision(sample, out var revision):
                ApplyDoorSnapshot(moved, sample, revision, stamp, door);
                break;
            case Packet.CartMemberRemoved when ev.Sender == masterActor && !PhotonNetwork.IsMasterClient &&
                data.Length == 7 && data[4] is int viewId && viewId > 0 && data[5] is int removedRevision &&
                removedRevision is >= 0 and <= ushort.MaxValue && data[6] is int removedAt && PlausibleStamp(removedAt):
                ReceiveCartMemberRemoval(viewId, (ushort)removedRevision, removedAt);
                break;
            case Packet.CargoGrant or Packet.CargoRejected when ev.Sender == masterActor && pending?.Token == token:
                ReceiveResponse((Packet)kind, data);
                break;
            case Packet.CargoRequest or Packet.CargoConfirm or Packet.CargoCancel when
                PhotonNetwork.IsMasterClient && ev.Sender != masterActor:
                ReceiveRequest(ev.Sender, token, (Packet)kind, data);
                break;
        }
    }

    public void OnPlayerLeftRoom(Player player)
    {
        if (!SameRaid || player == null) return;
        int actor = player.ActorNumber;
        departed[actor] = PhotonNetwork.ServerTimestamp;
        waitingPlayerArrivals.Remove(actor);
        host.Expire(plan => plan.Actor != actor);
        var invalidated = new List<Holder>();
        foreach (var route in routes)
            if (route.Key.Actor == actor) invalidated.Add(route.Key);
        foreach (var holder in invalidated)
        {
            ObserveGrab(holder, routes[holder].Revision, released: true);
            routes.Remove(holder);
        }
    }

    void IInRoomCallbacks.OnPlayerEnteredRoom(Player player) { }
    void IInRoomCallbacks.OnRoomPropertiesUpdate(ExitGames.Client.Photon.Hashtable properties) { }
    void IInRoomCallbacks.OnPlayerPropertiesUpdate(Player player, ExitGames.Client.Photon.Hashtable properties) { }
    void IInRoomCallbacks.OnMasterClientSwitched(Player player) { }

    private void ReceiveRequest(int actor, int token, Packet kind, object[] data)
    {
        var sender = room.GetPlayer(actor);
        if (!IsLiveActor(sender)) return;
        var record = kind switch
        {
            Packet.CargoRequest when data.Length is 9 or 11 => host.Prepare(actor, token, ++nextTicket, () => ValidateRequest(sender, data)),
            Packet.CargoConfirm when data.Length == 5 && data[4] is int ticket && ticket > 0 =>
                host.Confirm(actor, token, ticket, plan => CommitCargo(plan, token)),
            Packet.CargoCancel when data.Length == 4 => host.Cancel(actor, token),
            _ => null
        };
        if (record == null) return;
        // Commit broadcasts to all. An identical confirmation can replay the recorded
        // result to the requesting owner without moving a body twice.
        if (record.Result != null) Send(record.Result, actor);
        else if (record.Plan != null) Send(Envelope(token, Packet.CargoGrant, record.Ticket), actor);
        else Send(Envelope(token, Packet.CargoRejected), actor);
    }

    private HostRequest ValidateRequest(Player sender, object[] data)
    {
        if (data[4] is not int avatarId || data[5] is not int itemId || data[6] is not int revision ||
            data[7] is not string portalId || data[8] is not int stamp || !WithinRequestLifetime(stamp) ||
            departed.TryGetValue(sender.ActorNumber, out var leftAt) && !NewerStamp(stamp, leftAt))
            return null;
        var avatar = FindAvatar(avatarId, sender);
        var item = FindItem(itemId);
        var portal = FindPortal(portalId);
        if (!avatar || !item || portal == null || !ValidHold(avatar, item, revision)) return null;
        HatchCrossing? hatch = null;
        if (!portal.Door)
        {
            if (data.Length != 11 || data[9] is not Vector3 previous || data[10] is not Vector3 feet) return null;
            hatch = new HatchCrossing(previous, feet);
        }
        else if (data.Length != 9) return null;

        var request = new HostRequest(sender.ActorNumber, avatar, item, revision, portal, stamp, hatch);
        if (!TryPrepare(request, out _, out var load, out var grips, out var rejection))
        {
            ReportRejection(request, rejection);
            return null;
        }
        request.Load = load;
        request.Grips = grips;
        return request;
    }

    private void ReceiveResponse(Packet kind, object[] data)
    {
        var request = pending;
        if (kind == Packet.CargoRejected && data.Length == 4)
        {
            if (!request.HatchResult.HasValue) pending = null;
            return;
        }
        if (kind != Packet.CargoGrant || data.Length != 5 || data[4] is not int ticket || ticket <= 0) return;
        if (request.Confirmed) return;
        var controller = PlayerController.instance;
        var hand = request.Avatar ? request.Avatar.physGrabber : null;
        if (!MatchesPendingHold(request, hand) || !CoopMotion.IsLocalPlayer(controller, request.Avatar) ||
            !CanCarry(hand, out _) ||
            !CanConfirmLocal(request, controller, request.Avatar))
        {
            ResetLocal();
            return;
        }
        var priorRoute = CurrentRoute(hand)?.Portal;
        ushort priorPose = ItemPoseRevision(request.Item);
        if (Send(Envelope(request.Token, Packet.CargoConfirm, ticket), masterActor))
            request.Confirm(priorRoute, priorPose, request.Hatch.HasValue ? GripPoint(hand, request.Item) : null);
    }

    private void ReceiveCommit(int token, object[] data)
    {
        if (data.Length is not (13 or 14) || data[4] is not int actor || data[5] is not int avatarId ||
            data[6] is not int itemId || itemId <= 0 || data[7] is not int revision || revision <= 0 ||
            data[8] is not string portalId || data[9] is not int stamp || !PlausibleStamp(stamp) || data[10] is not object[] snapshots ||
            snapshots.Length < 2 || snapshots.Length % 2 != 0 || snapshots[0] is not int mainId || mainId != itemId ||
            data[11] is not int revive || data[12] is not object[] group) return;
        var portal = FindPortal(portalId);
        if (portal == null || !TryDecodeCargoGrips(group, portal, new Holder(actor, avatarId, revive), revision, out var grips))
            return;
        bool pairedOwner = !portal.Door && room.GetPlayer(actor)?.IsLocal == true;
        Vector3? hatchLanding = null;
        if (!portal.Door)
        {
            if (data.Length != 14 || data[13] is not Vector3 landing || !ValidPoint(landing) ||
                // The master already swept both bodies in the approved posture.
                (!pairedOwner && !portal.IsHatchArrival(landing, geometry: _ => true)) ||
                grips.Length != 1 || grips[0].Route != null || snapshots.Length != 2) return;
            hatchLanding = landing;
        }
        bool cartGroup = portal.Door && data.Length == 14 && data[13] is true;
        if (portal.Door && !cartGroup && (data.Length != 13 || snapshots.Length != 2)) return;
        if (!cartGroup && appliedCargo.TryGetValue(actor, out var last) && token <= last) return;

        var seen = new HashSet<int>();
        for (int i = 0; i < snapshots.Length; i += 2)
            if (snapshots[i] is not int id || id <= 0 || !seen.Add(id) ||
                snapshots[i + 1] is not byte[] sample || sample.Length != CoopPortalSnapshot.FullLength) return;
        if (!CoopPortalSnapshot.TryReadRevision((byte[])snapshots[1], out var mainRevision)) return;

        bool actorDeparted = departed.TryGetValue(actor, out var leftAt) && !NewerStamp(stamp, leftAt);
        if (cartGroup)
        {
            ReceiveCartGroupWithPresentation(snapshots, stamp, currentChassis =>
            {
                if (!IsLiveActor(room.GetPlayer(actor)) ||
                    departed.TryGetValue(actor, out var departedAt) && !NewerStamp(stamp, departedAt) ||
                    appliedCargo.TryGetValue(actor, out var applied) && token <= applied) return;
                appliedCargo[actor] = token;
                if (pending is { } request && request.Token == token && request.Actor == actor &&
                    request.AvatarId == avatarId && request.Revive == revive && request.ItemId == itemId &&
                    request.Revision == revision && request.Portal == portal) pending = null;
                if (!currentChassis) return;
                foreach (var grip in grips) ReceiveCommittedGrip(grip, portal, itemId, mainRevision, token, stamp);
            }, portal);
            return;
        }
        if (actorDeparted) return;
        if (pairedOwner)
        {
            if (pending is not { Confirmed: true, Hatch: not null } request || request.Token != token ||
                request.Actor != actor || request.AvatarId != avatarId || request.Portal != portal || request.ItemId != itemId ||
                request.Revision != revision || request.Revive != revive || !CurrentHatchParticipants(request)) return;
            // The master approved this pair at commit time. Receiving-side posture and collision
            // samples can change while the reliable result is in flight.
            request.HatchResult ??= new HatchCommit(hatchLanding.Value, (byte[])snapshots[1], mainRevision, stamp, grips[0]);
            FinishPendingHatch(request, PlayerController.instance);
            return;
        }

        ApplyCargoResult(actor, token, portal, itemId, mainRevision, stamp, snapshots, grips);
    }

    private void ApplyCargoResult(int actor, int token, NativeRaidPortal portal, int itemId, ushort mainRevision, int stamp,
        object[] snapshots, CargoGrip[] grips)
    {
        RememberCargoResult(actor, token);
        if (WithinRequestLifetime(stamp))
        {
            for (int i = 0; i < snapshots.Length; i += 2)
            {
                var moved = FindItem((int)snapshots[i]);
                var sample = (byte[])snapshots[i + 1];
                if (moved && CoopPortalSnapshot.TryReadRevision(sample, out var poseRevision))
                    ApplyDoorSnapshot(moved, sample, poseRevision, stamp, portal);
            }
            Physics.SyncTransforms();
        }

        foreach (var grip in grips) ReceiveCommittedGrip(grip, portal, itemId, mainRevision, token, stamp);
    }

    private void RememberCargoResult(int actor, int token)
    {
        appliedCargo[actor] = token;
        if (pending is { } owner && owner.Token == token && owner.Actor == actor) pending = null;
    }

    private void ApplyDoorSnapshot(PhysGrabObject item, byte[] sample, ushort revision, int stamp, NativeRaidPortal door)
    {
        var replica = ItemTransform(item);
        if (replicaRevisions.TryGetValue(replica, out var applied) && RevisionReached(applied, revision) ||
            ReceivedRevision(replica) != revision && RevisionReached(ReceivedRevision(replica), revision)) return;
        Vector3 before = item.rb.position;
        ApplyMasterSnapshot(item, sample, revision, stamp);
        if (!door.Door) return;
        var members = new[] { item };
        CoopPortalStopContact.Receive(door, members);
        if (TryGetComponent<SpaceJourney.PortalViews>(out var views)) views.ShowCartTransit(members, door, before);
    }

    private void ReceiveCommittedGrip(CargoGrip grip, NativeRaidPortal portal, int itemId, ushort pose, int token, int stamp)
    {
        if (!ReceiveHolder(grip.Holder, stamp, out var avatar)) return;
        // Stock grab link and teleport can arrive on either side of this reliable commit.
        if (avatar && avatar.physGrabber) ObserveGrab(grip.Holder, GrabRevision(avatar.physGrabber));
        ReceiveCargoGrip(grip, portal, itemId, pose, token, stamp);
        if (avatar) CurrentRoute(avatar.physGrabber);
    }

    private static PlayerAvatar FindAvatar(int avatarId, Player owner)
    {
        var view = PhotonView.Find(avatarId);
        return IsLiveActor(owner) && view && view.Owner == owner && view.TryGetComponent<PlayerAvatar>(out var avatar) &&
            avatar.photonView == view && avatar.physGrabber && avatar.physGrabber.playerAvatar == avatar &&
            GrabberView(avatar.physGrabber) is { } handView && handView && handView.Owner == owner && CanCrossWith(avatar) ? avatar : null;
    }

    private static PhysGrabObject FindItem(int itemId)
    {
        var view = PhotonView.Find(itemId);
        return view && view.TryGetComponent<PhysGrabObject>(out var item) && ItemView(item) == view && item.rb &&
            ItemTransform(item) && view.ObservedComponents?.Contains(ItemTransform(item)) == true ? item : null;
    }

    internal bool Conflicts(PlayerAvatar avatar, PhysGrabObject item, NativeRaidPortal portal)
    {
        foreach (var reservation in host.Reservations)
            if (reservation.Plan is { } plan && plan.Avatar != avatar &&
                (plan.Item == item || plan.Portal == portal || ReversePair(plan.Portal, portal))) return true;
        return false;
    }

    private static bool ReversePair(NativeRaidPortal first, NativeRaidPortal second) =>
        PortalGrip.AreOpposite(first.Entrance, first.Exit, second.Entrance, second.Exit);

    private NativeRaidPortal FindReverse(NativeRaidPortal portal)
    {
        foreach (var candidate in raid.Context.Portals)
            if (ReversePair(candidate, portal)) return candidate;
        return null;
    }

    private static NativeRaidPortal MappedAfterCargo(NativeRaidPortal current, NativeRaidPortal crossing) =>
        current != null && ReversePair(current, crossing) ? null : crossing;

    private static bool RouteInDirection(string id, NativeRaidPortal direction, out NativeRaidPortal route)
    {
        route = id.Length == 0 ? null : direction;
        return id.Length == 0 || direction != null && direction.Id == id;
    }

    private bool ReceiveHolder(Holder holder, int stamp, out PlayerAvatar avatar)
    {
        avatar = null;
        var owner = room.GetPlayer(holder.Actor);
        if (!IsLiveActor(owner) || holder.AvatarId <= 0 || holder.Revive < 0 ||
            departed.TryGetValue(holder.Actor, out var leftAt) && !NewerStamp(stamp, leftAt)) return false;
        var view = PhotonView.Find(holder.AvatarId);
        if (!view) return holder.AvatarId / PhotonNetwork.MAX_VIEW_IDS == holder.Actor;
        if (view.Owner != owner || !view.TryGetComponent<PlayerAvatar>(out var player) || player.photonView != view)
            return false;

        int revive = ReviveRevision(player);
        if (revive != holder.Revive)
            return NewerStamp(holder.Revive, revive);
        if (!CanCrossWith(player)) return false;
        avatar = player;
        return true;
    }

    private bool TryHolder(PlayerAvatar avatar, out Holder holder)
    {
        holder = default;
        var view = avatar ? avatar.photonView : null;
        if (!view || view.ViewID <= 0 || !IsLiveActor(room.GetPlayer(view.OwnerActorNr))) return false;
        holder = new Holder(view.OwnerActorNr, view.ViewID, ReviveRevision(avatar));
        return true;
    }

    private void ObserveGrab(Holder holder, int revision, bool released = false)
    {
        if (revision <= 0) return;
        if (stockGrabs.TryGetValue(holder, out var stock) &&
            !NewerGrab(revision, stock.Revision) && !(revision == stock.Revision && released && !stock.Released)) return;
        stockGrabs[holder] = new GrabProgress(revision, released);
        if (routes.TryGetValue(holder, out var route) && SupersededByStock(holder, route.Revision))
            routes.Remove(holder);
    }

    private bool SupersededByStock(Holder holder, int revision) => stockGrabs.TryGetValue(holder, out var stock) &&
        (NewerGrab(stock.Revision, revision) || stock.Revision == revision && stock.Released);

    private static bool NewerGrab(int revision, int previous)
    {
        if (revision <= 0 || revision == previous) return false;
        if (previous <= 0) return true;
        long distance = (long)revision - previous;
        if (distance < 0) distance += int.MaxValue; // Stock wraps int.MaxValue to 1.
        return distance <= int.MaxValue / 2;
    }

    private bool StoreRoute(Holder holder, int itemId, int revision, int token, NativeRaidPortal portal, ushort itemPose,
        int? avatarArrivalStamp = null, NativeRaidPortal previousPortal = null, int? operationStamp = null,
        NativeRaidPortal avatarCrossing = null, NativeRaidPortal cargoCrossing = null, bool reconciled = false)
    {
        if (SupersededByStock(holder, revision)) return false;
        CartArrival? cartArrival = null;
        if (routes.TryGetValue(holder, out var old))
        {
            if (NewerGrab(old.Revision, revision)) return false;
            if (old.Revision == revision)
            {
                if (old.ItemId != itemId) return false;
                if (itemPose != old.ItemPose ? RevisionReached(old.ItemPose, itemPose) :
                    !reconciled && (operationStamp is int sent && old.OperationStamp is int last && sent != last
                        ? !NewerStamp(sent, last)
                        : token <= old.Token)) return false;
                // The holder can cross a moment before or after the already
                // committed cart. An avatar-only update preserves the pull sample.
                if (old.ItemPose == itemPose) cartArrival = old.CartArrival;
            }
        }
        routes[holder] = new Route(itemId, revision, token, portal, itemPose, avatarArrivalStamp, previousPortal,
            operationStamp, avatarCrossing, cargoCrossing) { CartArrival = cartArrival };
        return true;
    }

    private Route CurrentRoute(PhysGrabber hand) => ResolveRoute(hand, update: true);

    private Route ResolveRoute(PhysGrabber hand, bool update)
    {
        if (!hand || !TryHolder(hand.playerAvatar, out var holder)) return null;
        var view = GrabberView(hand);
        if (!view || view.OwnerActorNr != holder.Actor || hand.playerAvatar.physGrabber != hand) return null;
        int revision = GrabRevision(hand);
        if (update) ObserveGrab(holder, revision);
        if (!routes.TryGetValue(holder, out var route) || revision != route.Revision ||
            SupersededByStock(holder, revision)) return null;
        var held = Held(hand);
        if (!CanCrossWith(hand.playerAvatar) || route.Active && (!hand.grabbed || !held ||
                !ItemView(held) || ItemView(held).ViewID != route.ItemId))
        {
            if (update) ObserveGrab(holder, revision, released: true);
            return null;
        }
        if (!TryLinkedCargo(hand, out var item) || ItemView(item).ViewID != route.ItemId ||
            ItemPoseRevision(item) != route.ItemPose) return null;
        if (update && !route.Active)
        {
            route.Active = true;
            RepositionGrip(hand, item);
        }
        return route;
    }

    internal static NativeRaidPortal GrabRoute(PhysGrabber hand) =>
        active && active.Ready ? active.CurrentRoute(hand)?.Portal ?? active.ProvisionalFarRoute(hand) : null;

    internal static Quaternion HoldRotation(PhysGrabber hand) =>
        GrabRoute(hand)?.TravelRotation ?? Quaternion.identity;

    internal static Vector3 MapPull(PhysGrabber hand, Vector3 stockPull)
    {
        if (!active || !active.Ready) return stockPull;
        if (active.CurrentRoute(hand) is not { } route)
            return MapRoutePoint(active.ProvisionalFarRoute(hand), stockPull);
        return MapRoutePoint(PullRoute(route, hand), stockPull);
    }

    private static NativeRaidPortal PullRoute(Route route, PhysGrabber hand) =>
        route.AvatarArrivalStamp is int arrival && !NewerStamp(GrabInputStamp(hand), arrival)
            ? route.PreviousPortal : route.Portal;

    internal static ushort ItemPoseRevision(PhysGrabObject item) =>
        ItemView(item).IsMine ? SentRevision(ItemTransform(item)) : ReceivedRevision(ItemTransform(item));

    private static Vector3 MapRoutePoint(NativeRaidPortal portal, Vector3 point) =>
        portal?.MapGripPoint(point) ?? point;

    private static bool WaitingForCartReturn(CartArrival arrival, Vector3 pull) =>
        arrival.Crossing.Exit.InverseTransformPoint(pull).z < arrival.PullDepth + CartReturnPull;

    private static Vector3 RawPull(PhysGrabber hand) =>
        hand.isLocal && hand.physGrabPointPuller ? hand.physGrabPointPuller.position : hand.physGrabPointPullerPosition;

    private static Vector3 GripPoint(PhysGrabber hand, PhysGrabObject item) =>
        PortalGrip.BodyPoint(item.rb, GrabTransform(hand), GrabLocalPoint(hand));

    private static void RepositionGrip(PhysGrabber hand, PhysGrabObject item)
    {
        var position = GripPoint(hand, item);
        hand.physGrabPointPosition = hand.physGrabPoint.position = position;
    }

    private static bool CanCrossWith(PlayerAvatar avatar) => CoopMotion.CanUseAvatar(avatar) && !Disabled(avatar) && !Tumbling(avatar);
    private static bool IsLiveActor(Player actor) => actor != null && !actor.IsInactive;
    private static bool ValidHold(PlayerAvatar avatar, PhysGrabObject item, int revision) =>
        CanCrossWith(avatar) && item && CanCarry(avatar.physGrabber, out var held) && held == item &&
        GrabRevision(avatar.physGrabber) == revision;

    private static bool MatchesPendingHold(LocalRequest request, PhysGrabber hand) =>
        (WithinRequestLifetime(request.Stamp) || request.Hatch.HasValue && request.Confirmed) &&
        hand && hand.isLocal && CanCrossWith(request.Avatar) &&
        request.Avatar.physGrabber == hand && hand.playerAvatar == request.Avatar &&
        ReviveRevision(request.Avatar) == request.Revive && hand.grabbed && GrabRevision(hand) == request.Revision &&
        request.Item && Held(hand) == request.Item && !request.Item.dead && request.Item.isActiveAndEnabled &&
        request.Item.rb && ItemView(request.Item) && ItemView(request.Item).ViewID == request.ItemId &&
        ItemTransform(request.Item) && GrabTransform(hand);

    private static bool NearCargoArrival(NativeRaidPortal portal, Vector3 point)
    {
        if (!portal.Exit) return false;
        Vector3 local = portal.Exit.InverseTransformPoint(point);
        return local.z >= portal.DoorCrossingDepth - 4f && local.z <= portal.DoorCrossingDepth + .10f &&
            Mathf.Abs(local.x) <= portal.HalfWidth + .30f && Mathf.Abs(local.y) <= portal.HalfHeight + .25f;
    }
    private static bool ValidPoint(Vector3 point) => float.IsFinite(point.x) && float.IsFinite(point.y) && float.IsFinite(point.z);
    private static bool PlausibleStamp(int stamp) => unchecked(PhotonNetwork.ServerTimestamp - stamp) >= -500;
    private static bool WithinRequestLifetime(int stamp) => unchecked(PhotonNetwork.ServerTimestamp - stamp) is >= -500 and < RequestLifetime;
    private static bool RevisionReached(ushort seen, ushort expected) => unchecked((ushort)(seen - expected)) < 0x8000;

    private static byte[] Snapshot(PhysGrabObject item)
    {
        var body = item.rb;
        return CoopPortalSnapshot.Encode(SentRevision(ItemTransform(item)), body.linearVelocity, body.angularVelocity,
            body.position, body.rotation);
    }

    private NativeRaidPortal FindPortal(string id)
    {
        foreach (var portal in raid.Context.Portals)
            if (portal.Id == id) return portal;
        return null;
    }

    private static bool ValidRotation(Quaternion rotation)
    {
        float magnitude = Quaternion.Dot(rotation, rotation);
        return magnitude is >= .99f and <= 1.01f;
    }

    private static bool NewerStamp(int timestamp, int known) => unchecked(timestamp - known) > 0;

    private readonly struct GrabProgress(int revision, bool released)
    {
        internal readonly int Revision = revision;
        internal readonly bool Released = released;
    }

    private struct ReplicaArrival(Holder holder)
    {
        internal readonly Holder Holder = holder;
        internal int Token;
        internal int? StockStamp, ArrivalStamp;
    }

    private static bool TryLinkedCargo(PhysGrabber hand, out PhysGrabObject item)
    {
        if (!PortalGrip.TryHeld(hand, out item, requireDynamic: false) || !GrabTransform(hand))
            return false;
        var view = ItemView(item);
        var transform = ItemTransform(item);
        return view && view.ViewID > 0 && transform && view.ObservedComponents?.Contains(transform) == true &&
            item.playerGrabbing.Contains(hand);
    }

    internal static bool CanCarry(PhysGrabber hand, out PhysGrabObject item) =>
        TryLinkedCargo(hand, out item) &&
        !(Impact(item) && Impact(item).inCart && PortalCargoDoor.IsBasketCargo(item.rb));

    internal static Vector3 CartHolderFeet(PlayerAvatar holder)
    {
        if (active && active.Ready && holder.photonView && !holder.photonView.IsMine)
        {
            Vector3 received = RemoteFeet(holder);
            if (ValidPoint(received)) return received;
        }
        return holder.transform.position;
    }

    private void ApplyMasterSnapshot(PhysGrabObject item, byte[] snapshot, ushort revision, int stamp)
    {
        var replica = ItemTransform(item);
        if (replicaRevisions.TryGetValue(replica, out var previous) && RevisionReached(previous, revision)) return;
        ushort received = ReceivedRevision(replica);
        if (received != revision && RevisionReached(received, revision)) return;
        StopCartTransit(item);
        replicaRevisions[replica] = revision;
        if (received != revision)
        {
            var stream = new PhotonStream(false, new object[] { snapshot });
            var info = new PhotonMessageInfo(PhotonNetwork.MasterClient, stamp, ItemView(item));
            replica.OnPhotonSerializeView(stream, info);
        }
        Vector3 position = ReceivedPosition(replica);
        Quaternion rotation = ReceivedRotation(replica);
        var body = item.rb;
        // Stock runs its snap in Update. Bring that exact sample forward to the local crossing tick.
        if ((body.position - position).sqrMagnitude <= .0004f && Quaternion.Angle(body.rotation, rotation) <= 1f) return;
        replica.Teleport(position, rotation);
        if (!body.isKinematic)
        {
            body.linearVelocity = replica.receivedVelocity;
            body.angularVelocity = replica.receivedAngularVelocity;
        }
    }

    private sealed class LocalRequest(int token, PlayerAvatar avatar, PhysGrabObject item, int revision,
        NativeRaidPortal portal, int stamp, HatchCrossing? hatch = null)
    {
        internal readonly HatchCrossing? Hatch = hatch;
        internal readonly int Token = token, Revision = revision, Stamp = stamp;
        internal readonly int Actor = avatar.photonView.OwnerActorNr;
        internal readonly int AvatarId = avatar.photonView.ViewID;
        internal readonly int ItemId = ItemView(item).ViewID, Revive = ReviveRevision(avatar);
        internal readonly PlayerAvatar Avatar = avatar;
        internal readonly PhysGrabObject Item = item;
        internal readonly NativeRaidPortal Portal = portal;
        internal bool Confirmed { get; private set; }
        internal float ResultQueryAt;
        internal HatchCommit? HatchResult;
        internal NativeRaidPortal PriorRoute { get; private set; }
        internal Vector3? HatchSourceGrip { get; private set; }
        private ushort priorItemPose;
        internal ushort NextPose => unchecked((ushort)(priorItemPose + 1));

        internal void Confirm(NativeRaidPortal priorRoute, ushort priorPose, Vector3? hatchSourceGrip)
        {
            PriorRoute = priorRoute;
            priorItemPose = priorPose;
            HatchSourceGrip = hatchSourceGrip;
            Confirmed = true;
        }

        internal bool ExpectsPose(ushort pose) => pose == priorItemPose || pose == NextPose;
    }

    private sealed class HostRequest(int actor, PlayerAvatar avatar, PhysGrabObject item, int revision,
        NativeRaidPortal portal, int stamp, HatchCrossing? hatch = null)
    {
        internal readonly HatchCrossing? Hatch = hatch;
        internal readonly int Actor = actor, Revision = revision, Stamp = stamp, Revive = ReviveRevision(avatar);
        internal readonly int ItemId = ItemView(item).ViewID;
        internal readonly PlayerAvatar Avatar = avatar;
        internal readonly PhysGrabObject Item = item;
        internal readonly NativeRaidPortal Portal = portal;
        internal CoopPortalLoad Load;
        internal CargoGrip[] Grips;
        internal bool? PreparedGuestCrouch;
    }

    private readonly struct CartArrival(NativeRaidPortal crossing, float pullDepth)
    {
        internal readonly NativeRaidPortal Crossing = crossing;
        internal readonly float PullDepth = pullDepth;
    }

    private sealed class Route(int itemId, int revision, int token, NativeRaidPortal portal, ushort itemPose,
        int? avatarArrivalStamp, NativeRaidPortal previousPortal, int? operationStamp,
        NativeRaidPortal avatarCrossing, NativeRaidPortal cargoCrossing)
    {
        internal readonly int ItemId = itemId, Revision = revision, Token = token;
        internal readonly NativeRaidPortal Portal = portal, PreviousPortal = previousPortal;
        internal readonly ushort ItemPose = itemPose;
        internal readonly int? AvatarArrivalStamp = avatarArrivalStamp, OperationStamp = operationStamp;
        internal readonly NativeRaidPortal AvatarCrossing = avatarCrossing, CargoCrossing = cargoCrossing;
        internal CartArrival? CartArrival;
        internal bool Active;
    }

    [HarmonyPatch(typeof(PhysGrabber), "PhysGrabLogic")]
    internal static class PortalDistance
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var distance = AccessTools.Method(typeof(Vector3), nameof(Vector3.Distance), new[] { typeof(Vector3), typeof(Vector3) });
            int replaced = 0;
            foreach (var instruction in instructions)
            {
                if (instruction.Calls(distance))
                {
                    var grabber = new CodeInstruction(OpCodes.Ldarg_0);
                    instruction.MoveLabelsTo(grabber);
                    yield return grabber;
                    instruction.operand = AccessTools.Method(typeof(PortalDistance), nameof(ReleaseDistance));
                    replaced++;
                }
                yield return instruction;
            }
            if (replaced != 1) throw new InvalidOperationException("The stock automatic grab distance check changed.");
        }

        private static float ReleaseDistance(Vector3 grip, Vector3 eye, PhysGrabber hand)
        {
            if (active && active.Ready && active.pending is { Confirmed: true } request && MatchesPendingHold(request, hand))
            {
                ushort pose = ItemPoseRevision(request.Item);
                if (request.ExpectsPose(pose))
                {
                    // The stock transform can apply a teleport before the reliable
                    // commit. For the release check only, use the frame the body occupies.
                    // The host still owns the actual route and both poses.
                    Vector3 anchor = GripPoint(hand, request.Item);
                    if (request.HatchSourceGrip is Vector3 sourceGrip && pose == request.NextPose)
                    {
                        Vector3 mappedEye = anchor + request.Portal.TravelRotation * (eye - sourceGrip);
                        return Vector3.Distance(anchor, mappedEye);
                    }

                    bool arrived = pose == request.NextPose && NearCargoArrival(request.Portal, request.Item.rb.worldCenterOfMass) &&
                        NearCargoArrival(request.Portal, anchor);
                    var route = arrived ? MappedAfterCargo(request.PriorRoute, request.Portal) : request.PriorRoute;
                    return Vector3.Distance(anchor, MapRoutePoint(route, eye));
                }
            }
            return Vector3.Distance(grip, MapRoutePoint(GrabRoute(hand), eye));
        }
    }

    [HarmonyPatch(typeof(PhysGrabCart), "CartSteer")]
    internal static class PortalCartSteering
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var differs = AccessTools.Method(typeof(UnityEngine.Object), "op_Inequality");
            var firstGrabber = AccessTools.PropertyGetter(typeof(List<PhysGrabber>), "Item");
            int index = code.FindIndex(instruction => instruction.Calls(differs));
            if (index < 4 || code.FindLastIndex(instruction => instruction.Calls(differs)) != index ||
                !code[index - 1].Calls(firstGrabber) || code[index - 4].operand is not LocalBuilder hand ||
                hand.LocalType != typeof(PhysGrabber))
                throw new InvalidOperationException("Contour-4 could not locate the native cart steering hand.");

            // CartSteer has already selected the native control grip, set its
            // anchor and activated the cart. Reuse the native leave after the
            // movement has been applied in the portal frame.
            var cart = new CodeInstruction(OpCodes.Ldarg_0);
            code[index].MoveLabelsTo(cart);
            code[index].operand = AccessTools.Method(typeof(PortalCartSteering), nameof(SkipStockMovement));
            code.Insert(index, cart);
            return code;
        }

        private static bool SkipStockMovement(PhysGrabber hand, PhysGrabber first, PhysGrabCart cart) =>
            hand != first || TrySteerMapped(cart, hand);

        private static bool TrySteerMapped(PhysGrabCart cart, PhysGrabber hand)
        {
            if (!active || !active.Ready || !cart.cartGrabPoint ||
                !CanCarry(hand, out var item) || PortalCargoDoor.CartFor(item) != cart) return false;

            var state = active.CurrentRoute(hand);
            var route = state?.Portal ?? active.ProvisionalFarRoute(hand);
            if (route == null && !active.NearCartDoor(item.rb, hand)) return false;
            Vector3 up = route?.ExitFloor.Up ?? (CoopActorGravity.TryGetCartUp(item.rb, out var support) ? support : Vector3.up);
            var avatar = hand.playerAvatar;
            var controller = PlayerController.instance;
            Vector3 feet = hand.isLocal && controller && controller.rb ? controller.rb.position : RemoteFeet(avatar);
            Vector3 pull = MapRoutePoint(state == null ? route : PullRoute(state, hand), RawPull(hand));
            Vector3? holder = MapRoutePoint(route, feet);
            if (state?.CartArrival is { } heldArrival && WaitingForCartReturn(heldArrival, pull))
            {
                var crossing = heldArrival.Crossing;
                var arrival = crossing.Exit;
                var local = arrival.InverseTransformPoint(item.rb.worldCenterOfMass);
                if (Mathf.Abs(local.x) <= crossing.HalfWidth + .30f && Mathf.Abs(local.y) <= crossing.HalfHeight + .15f &&
                    local.z >= crossing.DoorCrossingDepth - 2.6f)
                {
                    // A steady hand should not drive or turn the newly arrived
                    // cart back into the solid lip before requesting a return.
                    Vector3 anchor = PortalGrip.BodyPoint(item.rb, cart.cartGrabPoint, Vector3.zero);
                    float towardLip = Vector3.Dot(pull - anchor, arrival.forward);
                    if (towardLip > 0f)
                    {
                        pull -= arrival.forward * towardLip;
                        holder = null;
                    }
                }
            }
            PortalGrip.SteerCart(cart, item.rb, hand, up, pull, holder);
            return true;
        }
    }

    private bool HasMappedReleaseGrip(PhysGrabObject held, Holder holder, int revision) =>
        held && ItemView(held) is { } view && view && routes.TryGetValue(holder, out var route) &&
        route.ItemId == view.ViewID && route.Revision == revision &&
        (route.Portal != null || route.PreviousPortal != null);

    private bool HasProvisionalReleaseGrip(PhysGrabber hand, PhysGrabObject held) =>
        held && pendingFarGrip is { } request && request.Hand == hand && request.Item == held;

    private bool OwnsReleaseHand(PhysGrabber hand, Holder holder)
    {
        var avatar = hand.playerAvatar;
        var view = GrabberView(hand);
        var owner = room.GetPlayer(holder.Actor);
        return avatar && avatar.photonView && PhotonView.Find(holder.AvatarId) == avatar.photonView &&
            avatar.photonView.Owner == owner && view && view.Owner == owner && avatar.physGrabber == hand;
    }

    [HarmonyPatch]
    internal static class PortalRelease
    {
        [HarmonyPrefix, HarmonyPatch(typeof(PhysGrabObject), "GrabEndedRPC")]
        private static bool GuardReleaseTarget(PhysGrabObject __instance, int __0, PhotonMessageInfo __1)
        {
            var cargo = active;
            if (!cargo || !cargo.Ready) return true;
            var view = PhotonView.Find(__0);
            if (!view || __1.Sender == null || view.Owner != __1.Sender ||
                !view.TryGetComponent<PhysGrabber>(out var hand) || GrabberView(hand) != view || !hand.grabbed)
                return true;
            var held = Held(hand);
            int revision = GrabRevision(hand);
            if (!held || held == __instance || revision <= 0 || !held.playerGrabbing.Contains(hand) ||
                !cargo.TryHolder(hand.playerAvatar, out var holder) || !cargo.OwnsReleaseHand(hand, holder) ||
                cargo.SupersededByStock(holder, revision)) return true;

            // Stock ends the hand's grab after Throw even when this RPC targets another object.
            return !cargo.HasMappedReleaseGrip(held, holder, revision) && !cargo.HasProvisionalReleaseGrip(hand, held);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(PhysGrabObject), "Throw")]
        private static bool PrepareThrow(PhysGrabObject __instance, PhysGrabber __0, out Vector3? __state)
        {
            __state = null;
            var cargo = active;
            if (!cargo || !cargo.Ready || !__instance || !__instance.rb || !__0) return true;

            var avatar = __0.playerAvatar;
            int revision = GrabRevision(__0);
            bool knownHolder = cargo.TryHolder(avatar, out var holder);
            var held = Held(__0);
            bool tracked = knownHolder && cargo.HasMappedReleaseGrip(held, holder, revision);
            bool provisional = cargo.HasProvisionalReleaseGrip(__0, held);
            bool nearLip = cargo.InContactWithPortal(__instance);
            bool matches = knownHolder && revision > 0 && __0.grabbed && held == __instance &&
                __instance.playerGrabbing.Contains(__0) && !cargo.SupersededByStock(holder, revision) &&
                cargo.OwnsReleaseHand(__0, holder);
            if (!tracked && !provisional && !nearLip)
            {
                if (matches) cargo.ObserveGrab(holder, revision, released: true);
                return true;
            }
            if (!matches) return false;
            if (PhotonNetwork.IsMasterClient) CoopReleasedCargoContact.Record(__instance);
            if (!CanCrossWith(avatar))
            {
                cargo.ObserveGrab(holder, revision, released: true);
                return false;
            }

            // CurrentRoute can first settle the native grab point on the current body.
            var current = cargo.CurrentRoute(__0);
            var pullFrame = current != null ? PullRoute(current, __0) : cargo.ProvisionalFarRoute(__0);
            var stockPull = __0.physGrabPointPullerPosition;
            var point = __0.physGrabPoint;
            Vector3 pull = MapRoutePoint(pullFrame, stockPull);
            cargo.ObserveGrab(holder, revision, released: true);

            if ((tracked || provisional) && current == null && pullFrame == null ||
                !point || !ValidPoint(pull) || !ValidPoint(point.position) ||
                !float.IsFinite(__0.grabReleaseDistance) || __0.grabReleaseDistance <= 0f ||
                Vector3.Distance(pull, point.position) > __0.grabReleaseDistance) return false;
            if (pullFrame != null)
            {
                __state = stockPull;
                __0.physGrabPointPullerPosition = pull;
            }
            return true;
        }

        [HarmonyFinalizer, HarmonyPatch(typeof(PhysGrabObject), "Throw")]
        private static Exception RestorePull(PhysGrabber __0, Vector3? __state, Exception __exception)
        {
            if (__state is Vector3 pull) __0.physGrabPointPullerPosition = pull;
            return __exception;
        }
    }

    [HarmonyPatch(typeof(PhysGrabObject), "GrabLinkRPC")]
    internal static class NativeGrabLink
    {
        private static void Postfix(PhysGrabObject __instance, int __0, int __5, PhotonMessageInfo __6)
        {
            if (!active || !active.Ready || __6.Sender == null) return;
            var view = PhotonView.Find(__0);
            if (!view || view.Owner != __6.Sender || !view.TryGetComponent<PhysGrabber>(out var hand) ||
                Held(hand) != __instance || GrabRevision(hand) != __5 || !active.TryHolder(hand.playerAvatar, out var holder) ||
                holder.Actor != __6.Sender.ActorNumber) return;
            active.ObserveGrab(holder, __5);
            active.CurrentRoute(hand);
        }
    }

    private bool NearCartDoor(Rigidbody body, PhysGrabber hand)
    {
        if (!hand.playerAvatar) return false;
        var player = PlayerController.instance;
        Vector3 feet = hand.isLocal && player && player.rb ? player.rb.position : RemoteFeet(hand.playerAvatar);
        foreach (var portal in raid.Context.Portals)
        {
            var mouth = CargoMouth.ForPortal(portal);
            if (!CoopMotion.AllowsPortal(portal)) continue;
            var local = mouth.Local(body.worldCenterOfMass);
            // A transferred chassis can still have its center behind the plane while
            // the receiving sill supports it. Keep steering in this doorway until it rolls clear.
            if (Mathf.Abs(local.x) <= mouth.HalfWidth + .3f && Mathf.Abs(local.y) <= mouth.HalfHeight + .15f &&
                local.z > mouth.Depth - 2.6f &&
                (local.z < mouth.Depth || CoopPortalStopContact.Contains(portal.Entrance, body)) &&
                mouth.Local(feet).z < mouth.Depth && (feet - body.worldCenterOfMass).sqrMagnitude < 16f)
                return true;
        }
        return false;
    }

    [HarmonyPatch(typeof(PlayerAvatar), nameof(PlayerAvatar.OnPhotonSerializeView))]
    internal static class ArrivalAvatarSnapshotPatch
    {
        private static bool Prefix(PlayerAvatar __instance, PhotonStream __0, PhotonMessageInfo __1)
        {
            if (!__0.IsReading || !TryStockOwner(__instance, __1, out var cargo, out var holder)) return true;
            int stamp = __1.SentServerTimestamp;
            cargo.avatarArrivals.TryGetValue(__instance, out var current);
            if (current.Holder != holder) current = new ReplicaArrival(holder);
            if (current.ArrivalStamp is int arrival && NewerStamp(arrival, stamp) ||
                current.StockStamp is int previous && NewerStamp(previous, stamp))
            {
                // The stock read branch consumes one packed byte array per observed avatar.
                __0.ReceiveNext();
                return false;
            }
            return true;
        }

        private static bool TryStockOwner(PlayerAvatar avatar, PhotonMessageInfo info,
            out CoopPortalCargo cargo, out Holder holder)
        {
            cargo = active;
            holder = default;
            var view = avatar.photonView;
            return cargo && cargo.SameRaid && view && !view.IsMine && info.Sender != null &&
                view.Owner == info.Sender && cargo.room.GetPlayer(info.Sender.ActorNumber) == info.Sender &&
                cargo.TryHolder(avatar, out holder);
        }

        private static void RecordStockPose(PlayerAvatar avatar, PhotonMessageInfo info)
        {
            if (!TryStockOwner(avatar, info, out var cargo, out var holder)) return;
            cargo.avatarArrivals.TryGetValue(avatar, out var current);
            if (current.Holder != holder) current = new ReplicaArrival(holder);
            current.StockStamp = info.SentServerTimestamp;
            cargo.avatarArrivals[avatar] = current;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var feet = AccessTools.Field(typeof(PlayerAvatar), "clientPosition");
            var record = AccessTools.Method(typeof(ArrivalAvatarSnapshotPatch), nameof(RecordStockPose));
            int stores = 0;
            foreach (var instruction in instructions)
            {
                yield return instruction;
                if (instruction.opcode != OpCodes.Stfld || !Equals(instruction.operand, feet)) continue;
                // Reaching the stock position write proves the native reader accepted the whole packet.
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Ldarg_2);
                yield return new CodeInstruction(OpCodes.Call, record);
                stores++;
            }
            if (stores != 1) throw new InvalidOperationException("The stock avatar pose write changed.");
        }
    }

    [HarmonyPatch(typeof(PhotonTransformView), nameof(PhotonTransformView.OnPhotonSerializeView))]
    internal static class ArrivalSnapshotPatch
    {
        private static bool Prefix(PhotonTransformView __instance, PhotonStream __0, PhotonMessageInfo __1,
            out (int WriteIndex, ushort? PreviousRevision) __state)
        {
            __state = (-1, null);
            if (active && __0.IsWriting && active.outgoingCartGroups.ContainsKey(__instance))
                __state.WriteIndex = StockWrites(__0).Count;
            if (!active || !__0.IsReading || __0 == active.reliableCartRead ||
                active.AcceptStockSample(__instance, __0.PeekNext(), __1.SentServerTimestamp))
            {
                if (active && __0.IsReading && __0 != active.reliableCartRead)
                    __state.PreviousRevision = ReceivedRevision(__instance);
                return true;
            }
            __0.ReceiveNext(); // The stock stream contains one object for this view component.
            return false;
        }

        private static void Postfix(PhotonTransformView __instance, PhotonStream __0,
            (int WriteIndex, ushort? PreviousRevision) __state)
        {
            if (!active) return;
            if (__state.WriteIndex >= 0) active.MarkStockSample(__0, __instance, __state.WriteIndex);
            if (__state.PreviousRevision is ushort previous && ReceivedRevision(__instance) != previous &&
                __instance.TryGetComponent<PhysGrabObject>(out var item)) active.StopCartTransit(item);
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
            CartStockStream(instructions);
    }
}

internal static class CoopPortalSnapshot
{
    internal const int FullLength = 43;
    private static readonly Action<PhotonStream, List<object>, int> SetWriteStream =
        (Action<PhotonStream, List<object>, int>)typeof(PhotonStream).GetMethod("SetWriteStream",
            BindingFlags.NonPublic | BindingFlags.Instance).CreateDelegate(typeof(Action<PhotonStream, List<object>, int>));

    internal static byte[] Encode(ushort revision, Vector3 linearVelocity, Vector3 angularVelocity,
        Vector3 position, Quaternion rotation)
    {
        // R.E.P.O. 0.5.4 writes flags, teleport revision, both velocities, position and rotation.
        // Copy that sample into the reliable response without advancing the stock replication stream.
        const byte teleportedFullPrecision = 2 | 8 | 64 | 128;
        var packet = new SemiNetPackedStream(FullLength);
        packet.Begin();
        packet.WriteByte(teleportedFullPrecision);
        packet.WriteUInt16(revision);
        packet.WriteVelocity(linearVelocity, true);
        packet.WriteVelocity(angularVelocity, true);
        packet.WritePosition(position, true);
        packet.WriteRotation(rotation);
        var stream = new PhotonStream(true, null);
        var payload = new List<object>(1);
        SetWriteStream(stream, payload, 0);
        packet.Send(stream);
        return (byte[])payload[0];
    }

    internal static bool TryReadRevision(byte[] snapshot, out ushort revision)
    {
        revision = 0;
        if (snapshot == null || snapshot.Length < 25) return false;
        var reader = new SemiNetPackedReader(snapshot);
        reader.ReadByte();
        revision = reader.ReadUInt16();
        return true;
    }

    internal static bool TryReadPose(byte[] snapshot, out ushort revision, out Vector3 velocity, out Vector3 spin,
        out Vector3 position, out Quaternion rotation)
    {
        revision = 0;
        velocity = spin = position = default;
        rotation = default;
        if (snapshot is not { Length: FullLength } || snapshot[0] != (2 | 8 | 64 | 128)) return false;
        var reader = new SemiNetPackedReader(snapshot);
        reader.ReadByte();
        revision = reader.ReadUInt16();
        velocity = reader.ReadVelocity(true);
        spin = reader.ReadVelocity(true);
        position = reader.ReadPosition(true);
        rotation = reader.ReadRotation();
        return reader.CompleteGet();
    }
}
