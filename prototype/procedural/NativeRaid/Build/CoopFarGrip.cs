using System.Collections.Generic;
using Contour4.NativeRaid.Runtime;
using HarmonyLib;
using Photon.Pun;
using Photon.Realtime;
using SpaceJourney;
using UnityEngine;
using Holder = (int Actor, int AvatarId, int Revive);

namespace Contour4.NativeRaid;

internal sealed partial class CoopPortalCargo
{
    private static readonly AccessTools.FieldRef<PhysGrabber, float> StockGrabRange =
        AccessTools.FieldRefAccess<PhysGrabber, float>("grabRange");
    private static readonly AccessTools.FieldRef<PhysGrabber, LayerMask> StockGrabMask =
        AccessTools.FieldRefAccess<PhysGrabber, LayerMask>("mask");
    private static readonly AccessTools.FieldRef<PhysGrabber, Collider> StockGrabCollider =
        AccessTools.FieldRefAccess<PhysGrabber, Collider>("grabbedPhysGrabObjectCollider");

    private FarGrip pendingFarGrip;
    private readonly Dictionary<Holder, int> farGripRequests = new();

    internal static bool FarHoldAllowed(PhysGrabObject item, NativeRaidPortal portal)
    {
        if (!active || !active.Ready || !CoopMotion.AllowsPortal(portal) ||
            !item || item.dead || !item.isActiveAndEnabled || !item.rb || !item.rb.detectCollisions ||
            item.gameObject.scene != active.gameObject.scene || IsPlayer(item) || IsEnemy(item) ||
            Impact(item) && Impact(item).inCart && !item.TryGetComponent<ValuableObject>(out _) ||
            item.GetComponent<Joint>()) return false;

        var view = ItemView(item);
        if (!view || view.ViewID <= 0 || FindItem(view.ViewID) != item) return false;
        var cart = PortalCargoDoor.CartFor(item);
        return !cart || CoopMotion.AllowsPortal(active.FindReverse(portal)) &&
            PortalCargoDoor.IsValidCart(cart, item.rb);
    }

    internal static bool BeginFarHold(PhysGrabber hand, PhysGrabObject item, NativeRaidPortal portal, RaycastHit hit)
    {
        if (!FarHoldAllowed(item, portal) || !hand || !hand.isLocal || Held(hand) != item ||
            !CanCrossWith(hand.playerAvatar) || !CoopMotion.IsLocalPlayer(PlayerController.instance, hand.playerAvatar) ||
            !active.TryHolder(hand.playerAvatar, out var holder) || !hit.collider || hit.collider != StockGrabCollider(hand))
            return false;

        int revision = GrabRevision(hand);
        if (revision <= 0) return false;
        // Stock centers small valuables or overrides a control's hand anchor.
        // The actual ray contact is still the point that must be visible.
        Vector3 contact = hit.collider.transform.InverseTransformPoint(hit.point);
        active.pendingFarGrip = new FarGrip(holder, hand, item, revision, portal, ++nextRequest,
            PhotonNetwork.ServerTimestamp, ItemPoseRevision(item), contact);
        return true;
    }

    private NativeRaidPortal ProvisionalFarRoute(PhysGrabber hand) =>
        pendingFarGrip is { } request && request.Hand == hand && IsCurrent(request) ? request.Portal : null;

    private static bool IsCurrent(FarGrip request) =>
        WithinRequestLifetime(request.Stamp) && request.Hand && request.Hand.grabbed &&
        CanCrossWith(request.Hand.playerAvatar) && ReviveRevision(request.Hand.playerAvatar) == request.Holder.Revive &&
        GrabRevision(request.Hand) == request.Revision && Held(request.Hand) == request.Item &&
        FarHoldAllowed(request.Item, request.Portal) && ItemPoseRevision(request.Item) == request.ItemPose;

    private void StepFarGrip()
    {
        if (pendingFarGrip is not { } request) return;
        if (!IsCurrent(request))
        {
            pendingFarGrip = null;
            return;
        }
        if (request.Sent || !TryLinkedCargo(request.Hand, out _)) return;

        if (PhotonNetwork.IsMasterClient)
        {
            if (ValidateFarGrip(request.Hand, request.Item, request.Portal, request.Contact))
                ApproveFarGrip(request.Holder, request.Hand, request.Item, request.Revision, request.Portal, request.Token);
            pendingFarGrip = null;
            return;
        }

        request.Sent = Send(Envelope(request.Token, Packet.FarGripRequest, request.Holder.AvatarId,
            ItemView(request.Item).ViewID, request.Revision, request.Portal.Id, request.Stamp, request.Holder.Revive,
            (int)request.ItemPose, request.Contact), masterActor);
    }

    private void ReceiveFarGripRequest(int actor, int token, object[] data)
    {
        if (data.Length != 12 || data[4] is not int avatarId || data[5] is not int itemId ||
            data[6] is not int revision || data[7] is not string portalId || data[8] is not int stamp ||
            data[9] is not int revive || data[10] is not int pose || pose is < 0 or > ushort.MaxValue ||
            data[11] is not Vector3 contact || !ValidPoint(contact) ||
            !WithinRequestLifetime(stamp) || departed.TryGetValue(actor, out var left) && !NewerStamp(stamp, left)) return;

        var holder = new Holder(actor, avatarId, revive);
        var avatar = FindAvatar(avatarId, room.GetPlayer(actor));
        var item = FindItem(itemId);
        var portal = FindPortal(portalId);
        if (!avatar || ReviveRevision(avatar) != revive || farGripRequests.TryGetValue(holder, out int handled) && token <= handled)
            return;

        farGripRequests[holder] = token;
        var hand = avatar.physGrabber;
        if (!item || !CanCrossWith(avatar) || !TryLinkedCargo(hand, out var held) || held != item ||
            GrabRevision(hand) != revision || ItemPoseRevision(item) != pose ||
            SupersededByStock(holder, revision) || !ValidateFarGrip(hand, item, portal, contact))
        {
            Send(Envelope(token, Packet.FarGripRejected), actor);
            return;
        }

        ApproveFarGrip(holder, hand, item, revision, portal, token);
    }

    private bool ValidateFarGrip(PhysGrabber hand, PhysGrabObject item, NativeRaidPortal portal, Vector3 localContact)
    {
        if (!FarHoldAllowed(item, portal) || !ItemView(item).IsMine || !hand.playerAvatar.localCamera) return false;
        var collider = StockGrabCollider(hand);
        if (!collider || !collider.enabled || collider.isTrigger || collider.attachedRigidbody != item.rb ||
            !collider.CompareTag("Phys Grab Object") || !collider.TryGetComponent<PhysGrabObjectCollider>(out _)) return false;

        var avatar = hand.playerAvatar;
        var controller = PlayerController.instance;
        Vector3 feet = hand.isLocal && controller && controller.rb ? controller.rb.position : RemoteFeet(avatar);
        var camera = avatar.localCamera.GetOverrideTransform();
        if (!camera || !ValidPoint(feet) || (camera.position - feet).sqrMagnitude > 9f) return false;

        // The native grab link names the collider. Rebuild the reported contact
        // from that collider and the master's current eye and rigidbody poses.
        var contact = PortalGrip.BodyPoint(item.rb, collider.transform, localContact);
        if (!ValidPoint(contact)) return false;
        float range = Mathf.Min(hand.grabReleaseDistance, StockGrabRange(hand) + .20f);
        return range > 0f && PortalGrip.CanReachThrough(portal, camera.position, contact, collider, range, StockGrabMask(hand));
    }

    private void ApproveFarGrip(Holder holder, PhysGrabber hand, PhysGrabObject item,
        int revision, NativeRaidPortal portal, int token)
    {
        int itemId = ItemView(item).ViewID;
        ushort pose = ItemPoseRevision(item);
        int stamp = PhotonNetwork.ServerTimestamp;
        StoreRoute(holder, itemId, revision, token, portal, pose, operationStamp: stamp);
        if (!hand.isLocal) PortalGrab.PreserveFarSideOrientation(hand, item, portal.TravelRotation);
        RepositionGrip(hand, item);
        Broadcast(Envelope(token, Packet.FarGripAccepted, holder.Actor, holder.AvatarId, itemId, revision,
            portal.Id, stamp, holder.Revive, (int)pose));
    }

    private void ReceiveFarGripResult(int token, Packet kind, object[] data)
    {
        if (kind == Packet.FarGripRejected)
        {
            if (data.Length == 4 && pendingFarGrip?.Token == token) pendingFarGrip = null;
            return;
        }
        if (data.Length != 12 || data[4] is not int actor || data[5] is not int avatarId || data[6] is not int itemId ||
            data[7] is not int revision || data[8] is not string portalId || data[9] is not int stamp ||
            data[10] is not int revive || data[11] is not int pose || pose is < 0 or > ushort.MaxValue ||
            itemId <= 0 || revision <= 0 || !PlausibleStamp(stamp)) return;

        var holder = new Holder(actor, avatarId, revive);
        var portal = FindPortal(portalId);
        if (!CoopMotion.AllowsPortal(portal) || !ReceiveHolder(holder, stamp, out var avatar)) return;
        if (pendingFarGrip is { } request && request.Token == token && request.Holder == holder)
            pendingFarGrip = null;

        StoreRoute(holder, itemId, revision, token, portal, (ushort)pose, operationStamp: stamp);
        if (avatar) CurrentRoute(avatar.physGrabber);
    }

    private sealed class FarGrip(Holder holder, PhysGrabber hand, PhysGrabObject item, int revision,
        NativeRaidPortal portal, int token, int stamp, ushort itemPose, Vector3 contact)
    {
        internal readonly Holder Holder = holder;
        internal readonly PhysGrabber Hand = hand;
        internal readonly PhysGrabObject Item = item;
        internal readonly NativeRaidPortal Portal = portal;
        internal readonly int Revision = revision, Token = token, Stamp = stamp;
        internal readonly ushort ItemPose = itemPose;
        internal readonly Vector3 Contact = contact;
        internal bool Sent;
    }
}
