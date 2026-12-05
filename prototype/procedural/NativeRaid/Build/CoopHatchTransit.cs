using Contour4.NativeRaid.Runtime;
using HarmonyLib;
using Photon.Pun;
using UnityEngine;
using Holder = (int Actor, int AvatarId, int Revive);

namespace Contour4.NativeRaid;

internal sealed partial class CoopPortalCargo
{
    private const float HatchFeetTolerance = 1f;
    private (PlayerController Controller, Holder Owner, NativeRaidPortal Portal)? deferredArrival;
    private static readonly AccessTools.FieldRef<PlayerAvatar, Rigidbody> AvatarBody =
        AccessTools.FieldRefAccess<PlayerAvatar, Rigidbody>("rb");

    private bool BeginHatchCrossing(PlayerController controller, PlayerAvatar avatar, PhysGrabObject item,
        NativeRaidPortal portal, Vector3 previous, Holder holder, int revision)
    {
        if (item.playerGrabbing.Count != 1 || !PortalCargoDoor.CanGuide(item, permitsCart: false, requireDynamic: false) ||
            CurrentRoute(avatar.physGrabber)?.Portal != null) return false;

        var crossing = new HatchCrossing(previous, controller.rb.position);
        if (!TryLocalHatch(crossing, controller, avatar, item, portal)) return false;
        int token = ++nextRequest;
        int stamp = PhotonNetwork.ServerTimestamp;
        if (PhotonNetwork.IsMasterClient)
        {
            var request = new HostRequest(holder.Actor, avatar, item, revision, portal, stamp, crossing);
            return CommitCargo(request, token) != null;
        }

        if (Send(Envelope(token, Packet.CargoRequest, holder.AvatarId, ItemView(item).ViewID, revision,
            portal.Id, stamp, crossing.Previous, crossing.Feet), masterActor))
            pending = new LocalRequest(token, avatar, item, revision, portal, stamp, crossing);

        // The existing player traversal retains its source pose until the master's commit.
        return false;
    }

    private bool CanConfirmLocal(LocalRequest request, PlayerController controller, PlayerAvatar avatar) =>
        request.Hatch is { } hatch
            ? request.Item.playerGrabbing.Count == 1 && TryLocalHatch(hatch, controller, avatar, request.Item, request.Portal)
            : TryTarget(avatar, request.Item, request.Portal, controller.rb.position, out _);

    private bool TryLocalHatch(HatchCrossing crossing, PlayerController controller, PlayerAvatar avatar,
        PhysGrabObject item, NativeRaidPortal portal) =>
        controller && controller.rb && CoopMotion.IsLocalPlayer(controller, avatar) &&
        (controller.rb.position - crossing.Previous).sqrMagnitude <= HatchFeetTolerance * HatchFeetTolerance &&
        TryFitHatch(crossing, portal, controller.rb, avatar.transform, item, out _);

    private bool TryFitHatch(HatchCrossing crossing, NativeRaidPortal portal, Rigidbody player, Transform avatar,
        PhysGrabObject item, out NativeRaidPortalCargo.Motion motion)
    {
        NativeRaidPortalCargo.Motion planned = default;
        bool FitsCargo(Vector3 landing) =>
            NativeRaidPortalCargo.TryPlanHand(portal, player, avatar, item, crossing.Feet, landing, out planned);
        bool valid = CoopPortalClearance.TryLand(raid, portal, crossing.Previous, crossing.Feet,
            out _, avatar, player, item.rb, FitsCargo);
        motion = valid ? planned : default;
        return valid;
    }

    private bool TryPrepareHatch(HostRequest request, HatchCrossing crossing, Vector3 historicalFeet,
        out NativeRaidPortalCargo.Motion motion, out CoopPortalLoad load, out CargoGrip[] grips, out string rejection)
    {
        motion = default;
        load = null;
        grips = null;
        rejection = "hatch requires one fitting hand-sized held object and a clear paired landing";
        var avatar = request.Avatar;
        var hand = avatar.physGrabber;
        var item = request.Item;
        var controller = PlayerController.instance;
        var player = hand.isLocal && controller ? controller.rb : AvatarBody(avatar);
        bool guestCrouched = !hand.isLocal && CoopPortalClearance.IsRemoteCrouched(avatar);
        if (request.PreparedGuestCrouch is bool prepared && prepared != guestCrouched)
        {
            rejection = "guest collision posture changed after hatch approval";
            return false;
        }
        if (request.Portal.Door || !player || item.playerGrabbing.Count != 1 ||
            !PortalCargoDoor.CanGuide(item, permitsCart: false, requireDynamic: false) || CurrentRoute(hand)?.Portal != null ||
            !ValidPoint(crossing.Previous) || !ValidPoint(crossing.Feet) || !ValidPoint(historicalFeet) ||
            (crossing.Previous - crossing.Feet).sqrMagnitude > HatchFeetTolerance * HatchFeetTolerance ||
            (historicalFeet - crossing.Previous).sqrMagnitude > HatchFeetTolerance * HatchFeetTolerance ||
            !TryFitHatch(crossing, request.Portal, player, avatar.transform, item, out motion) ||
            !TryHolder(avatar, out var holder)) return false;
        CoopActorGravity.ReclaimForPortal(item);
        if (!CoopPortalLoad.TryCapture(item, out load) || load.Cart || load.Items.Length != 1) return false;

        grips = new[] { new CargoGrip(holder, request.Revision, null, hand) };
        if (!hand.isLocal) request.PreparedGuestCrouch = guestCrouched;
        rejection = null;
        return true;
    }

    internal bool TryTakeArrival(PlayerController controller, out NativeRaidPortal portal)
    {
        var arrival = deferredArrival;
        deferredArrival = null;
        var avatar = controller ? controller.playerAvatarScript : null;
        portal = Ready && arrival is { } received && received.Controller == controller &&
            CoopMotion.IsLocalPlayer(controller, avatar) && TryHolder(avatar, out var current) && current == received.Owner
            ? received.Portal : null;
        return portal != null;
    }

    private bool CurrentHatchParticipants(LocalRequest request)
    {
        var avatar = request.Avatar;
        var view = avatar ? avatar.photonView : null;
        var controller = PlayerController.instance;
        var item = request.Item;
        return CoopMotion.IsLivingAvatar(avatar) && view && view.IsMine && view.Owner?.IsLocal == true &&
            view.Owner == room.GetPlayer(request.Actor) && TryHolder(avatar, out var current) &&
            current == (request.Actor, request.AvatarId, request.Revive) &&
            (!controller || !controller.playerAvatarScript || controller.playerAvatarScript == avatar) &&
            item && !item.dead && FindItem(request.ItemId) == item;
    }

    private void QueryHatchResult(LocalRequest request)
    {
        if (request.HatchResult.HasValue || Time.realtimeSinceStartup < request.ResultQueryAt) return;
        request.ResultQueryAt = Time.realtimeSinceStartup + RetryDelay;
        // Cancel resolves an uncommitted reservation or returns the cached result of a committed one.
        Send(Envelope(request.Token, Packet.CargoCancel), masterActor);
    }

    private bool FinishPendingHatch(LocalRequest request, PlayerController controller)
    {
        if (!Ready || request.HatchResult is not { } result || !CanCrossWith(request.Avatar) ||
            !CoopMotion.IsLocalPlayer(controller, request.Avatar)) return false;

        RememberCargoResult(request.Actor, request.Token);
        ApplyMasterSnapshot(request.Item, result.Snapshot, result.Revision, result.Stamp);
        Physics.SyncTransforms();
        ReceiveCommittedGrip(result.Grip, request.Portal, request.ItemId, result.Revision, request.Token, result.Stamp);
        FinishHatchOwner(request.Avatar, request.Item, request.Portal, result.Landing, request.Token, request.Revision, deferred: true);
        return true;
    }

    private void FinishHatchOwner(PlayerAvatar avatar, PhysGrabObject item, NativeRaidPortal portal, Vector3 landing, int token,
        int revision, bool deferred = false)
    {
        var controller = PlayerController.instance;
        if (!CoopMotion.IsLocalPlayer(controller, avatar) || !CanCrossWith(avatar) || !TryHolder(avatar, out var holder)) return;
        var hand = avatar.physGrabber;
        var motion = new NativeRaidPortalCargo.Motion(controller.rb.position, landing, portal.TravelRotation);
        bool holding = hand && hand.grabbed && Held(hand) == item && GrabRevision(hand) == revision;
        var grip = holding ? new NativeRaidPortalCargo.GrabPose(hand, motion, keepGrip: true) : default;
        CoopPlayerGravity.CrossPortal(controller, avatar, portal, landing);
        if (deferred) deferredArrival = (controller, holder, portal);
        grip.Apply();
        if (holding) RepositionGrip(hand, item);
        Broadcast(Envelope(token, Packet.PlayerArrived, holder.AvatarId, portal.Id, landing, controller.rb.rotation,
            PhotonNetwork.ServerTimestamp, 0, 0, holder.Revive, string.Empty, 0));
    }

    private readonly struct HatchCrossing(Vector3 previous, Vector3 feet)
    {
        internal readonly Vector3 Previous = previous;
        internal readonly Vector3 Feet = feet;
    }

    private readonly struct HatchCommit(Vector3 landing, byte[] snapshot, ushort revision, int stamp, CargoGrip grip)
    {
        internal readonly Vector3 Landing = landing;
        internal readonly byte[] Snapshot = snapshot;
        internal readonly ushort Revision = revision;
        internal readonly int Stamp = stamp;
        internal readonly CargoGrip Grip = grip;
    }
}
