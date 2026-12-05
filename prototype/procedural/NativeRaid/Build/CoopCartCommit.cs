using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using Contour4.NativeRaid.Runtime;
using HarmonyLib;
using Photon.Pun;
using UnityEngine;

namespace Contour4.NativeRaid;

internal sealed partial class CoopPortalCargo
{
    private readonly struct CartRevision(int viewId, ushort revision)
    {
        internal readonly int ViewId = viewId;
        internal readonly ushort Revision = revision;
    }

    private readonly struct CartMember(int viewId, ushort revision, byte[] sample, Vector3 position,
        Quaternion rotation, Vector3 velocity, Vector3 spin)
    {
        internal readonly int ViewId = viewId;
        internal readonly ushort Revision = revision;
        internal readonly byte[] Sample = sample;
        internal readonly Vector3 Position = position, Velocity = velocity, Spin = spin;
        internal readonly Quaternion Rotation = rotation;
    }

    private sealed class CartGroup(CartRevision cart, CartMember[] members, int stamp, Action<bool> completed,
        NativeRaidPortal crossing)
    {
        internal readonly CartRevision Cart = cart;
        internal readonly CartMember[] Members = members;
        internal readonly int Stamp = stamp;
        internal readonly Action<bool> Completed = completed;
        internal readonly NativeRaidPortal Crossing = crossing;
    }

    private readonly Dictionary<PhotonTransformView, (CartRevision Cart, ushort MemberRevision)> outgoingCartGroups = new();
    private readonly Dictionary<int, ushort> arrivedCarts = new();
    private readonly Dictionary<PhotonTransformView, int> cartArrivalStamps = new();
    private readonly Dictionary<PhotonTransformView, int> publishedCartBodies = new();
    private readonly Dictionary<int, (ushort Revision, int Stamp)> removedCartMembers = new();
    private readonly Dictionary<int, CartGroup> waitingCarts = new();
    private readonly List<int> finishedCarts = new();
    private PhotonStream reliableCartRead;
    private static readonly AccessTools.FieldRef<PhotonStream, List<object>> StockWrites =
        AccessTools.FieldRefAccess<PhotonStream, List<object>>("writeData");
    private static readonly AccessTools.FieldRef<PhotonTransformView, bool> StockTeleport =
        AccessTools.FieldRefAccess<PhotonTransformView, bool>("teleport");
    private static readonly AccessTools.FieldRef<PhotonTransformView, int> StockReceivedStamp =
        AccessTools.FieldRefAccess<PhotonTransformView, int>("receivedServerTimestamp");
    private static readonly AccessTools.FieldRef<PhotonTransformView, bool> StockHasSample =
        AccessTools.FieldRefAccess<PhotonTransformView, bool>("receivedAny");

    private void ClearCartGroups()
    {
        outgoingCartGroups.Clear();
        arrivedCarts.Clear();
        cartArrivalStamps.Clear();
        publishedCartBodies.Clear();
        removedCartMembers.Clear();
        waitingCarts.Clear();
        finishedCarts.Clear();
    }

    internal void CommitLooseCargo(CoopPortalLoad load, NativeRaidPortalCargo.Motion motion, NativeRaidPortal crossing)
    {
        Vector3 departure = load.Items[0].rb.position;
        load.Commit(motion);
        if (load.Cart)
            Broadcast(Envelope(++nextRequest, Packet.CartCommitted, PhotonNetwork.ServerTimestamp, BuildCargoSnapshots(load), crossing.Id));
        else
            Broadcast(Envelope(++nextRequest, Packet.LooseCommitted, PhotonNetwork.ServerTimestamp, BuildCargoSnapshots(load), crossing.Id));
        PresentCargoCommit(load, crossing, departure);
    }

    private void PresentCargoCommit(CoopPortalLoad load, NativeRaidPortal crossing, Vector3 departure)
    {
        if (crossing == null || !crossing.Door) return;
        CoopPortalStopContact.Receive(crossing, load.Items);
        if (TryGetComponent<SpaceJourney.PortalViews>(out var views)) views.ShowCartTransit(load.Items, crossing, departure);
    }

    private void StopCartTransit(PhysGrabObject item)
    {
        if (item) CoopPortalStopContact.Forget(item.rb);
        if (TryGetComponent<SpaceJourney.PortalViews>(out var views)) views.StopCartTransit(item);
    }

    internal object[] BuildCargoSnapshots(CoopPortalLoad load)
    {
        var snapshots = new object[load.Items.Length * 2];
        var main = load.Items[0];
        var cart = new CartRevision(ItemView(main).ViewID, SentRevision(ItemTransform(main)));
        for (int i = 0; i < load.Items.Length; i++)
        {
            var item = load.Items[i];
            var replica = ItemTransform(item);
            snapshots[2 * i] = ItemView(item).ViewID;
            snapshots[2 * i + 1] = Snapshot(item);
            if (load.Cart)
            {
                publishedCartBodies[replica] = ItemView(item).ViewID;
                outgoingCartGroups[replica] = (cart, SentRevision(replica));
            }
            else outgoingCartGroups.Remove(replica); // New independent commit supersedes the basket revision.
        }
        return snapshots;
    }

    internal void ReceiveCartGroup(object[] snapshots, int stamp, Action<bool> completed = null) =>
        ReceiveCartGroupWithPresentation(snapshots, stamp, completed, null);

    private void ReceiveLooseCart(object[] data)
    {
        if (data.Length != 7 || data[4] is not int stamp || !PlausibleStamp(stamp) ||
            data[5] is not object[] snapshots || data[6] is not string id) return;
        var crossing = FindPortal(id);
        if (!CoopMotion.AllowsPortal(crossing) || !CoopMotion.AllowsPortal(FindReverse(crossing))) return;
        ReceiveCartGroupWithPresentation(snapshots, stamp, null, crossing);
    }

    private void ReceiveCartGroupWithPresentation(object[] snapshots, int stamp, Action<bool> completed,
        NativeRaidPortal crossing)
    {
        if (snapshots.Length < 2 || snapshots.Length % 2 != 0) return;
        var members = new CartMember[snapshots.Length / 2];
        var seen = new HashSet<int>();
        for (int i = 0; i < members.Length; i++)
        {
            if (snapshots[2 * i] is not int view || view <= 0 || !seen.Add(view) ||
                snapshots[2 * i + 1] is not byte[] sample ||
                !CoopPortalSnapshot.TryReadPose(sample, out ushort revision, out var velocity, out var spin,
                    out var position, out var rotation) ||
                !ValidPoint(position) || !ValidRotation(rotation) || !ValidPoint(velocity) || !ValidPoint(spin)) return;
            members[i] = new CartMember(view, revision, sample, position, rotation, velocity, spin);
        }

        CartMember first = members[0];
        var cart = new CartRevision(first.ViewId, first.Revision);
        if (HasArrived(cart) || waitingCarts.TryGetValue(cart.ViewId, out var waiting) &&
            RevisionReached(waiting.Cart.Revision, cart.Revision)) return;
        var group = new CartGroup(cart, members, stamp, completed, crossing);
        if (TryApplyCartGroup(group)) waitingCarts.Remove(cart.ViewId);
        else waitingCarts[cart.ViewId] = group;
    }

    internal void RetryCartGroups()
    {
        finishedCarts.Clear();
        foreach (var (view, group) in waitingCarts)
            if (TryApplyCartGroup(group)) finishedCarts.Add(view);
        foreach (int view in finishedCarts) waitingCarts.Remove(view);
    }

    internal void ReceiveCartMemberRemoval(int viewId, ushort teleportRevision, int stamp)
    {
        if (removedCartMembers.TryGetValue(viewId, out var previous) && !NewerStamp(stamp, previous.Stamp)) return;
        removedCartMembers[viewId] = (teleportRevision, stamp);
        if (pending is { } request && request.ItemId == viewId && !NewerStamp(request.Stamp, stamp)) pending = null;
        RetryCartGroups();
    }

    // A terminal notification describes this stock object's lifetime in the raid.
    // Compare against the group's stamp as well, since Photon IDs can be reused.
    private bool WasCartMemberRemoved(int viewId, ushort revision, int stamp) =>
        removedCartMembers.TryGetValue(viewId, out var removal) && !NewerStamp(stamp, removal.Stamp) &&
        RevisionReached(removal.Revision, revision);

    private bool HasArrived(CartRevision cart) => arrivedCarts.TryGetValue(cart.ViewId, out ushort revision) &&
        RevisionReached(revision, cart.Revision);

    private bool TryApplyCartGroup(CartGroup group)
    {
        var items = new PhysGrabObject[group.Members.Length];
        for (int i = 0; i < items.Length; i++)
        {
            CartMember member = group.Members[i];
            if (WasCartMemberRemoved(member.ViewId, member.Revision, group.Stamp)) continue;
            var item = FindItem(member.ViewId);
            if (!item || item.gameObject.scene != gameObject.scene || !item.isActiveAndEnabled ||
                item.dead || !item.rb.gameObject.activeInHierarchy) return false;
            items[i] = item;
        }

        var chassis = items[0];
        var cart = chassis ? PortalCargoDoor.CartFor(chassis) : null;
        if (chassis && !PortalCargoDoor.IsValidCart(cart, chassis.rb)) return false;

        Vector3 departure = chassis ? chassis.rb.position : default;
        bool currentChassis = false;
        for (int i = 0; i < items.Length; i++)
        {
            var item = items[i];
            if (!item) continue;
            var member = group.Members[i];
            var replica = ItemTransform(item);
            if (TryKnownCartRevision(replica, out ushort known) && known != member.Revision &&
                RevisionReached(known, member.Revision))
            {
                // An independent teleport supersedes this member only.
                RecordCartArrival(replica, known, group.Stamp);
                items[i] = null;
                continue;
            }

            var origin = item.rb.position;
            var orientation = item.rb.rotation;
            var (position, rotation, velocity, spin) = (member.Position, member.Rotation, member.Velocity, member.Spin);
            if (StockHasSample(replica) && ReceivedRevision(replica) == member.Revision &&
                NewerStamp(StockReceivedStamp(replica), group.Stamp))
            {
                // The next stock Update may not have applied this newer pose yet.
                (position, rotation, velocity, spin) = (ReceivedPosition(replica), ReceivedRotation(replica),
                    replica.receivedVelocity, replica.receivedAngularVelocity);
            }
            else
            {
                ReadReliableCartSample(item, member.Sample, group.Stamp);
                if (ReceivedRevision(replica) != member.Revision) return false;
            }
            replica.Teleport(position, rotation);
            StockTeleport(replica) = false;
            if (!item.rb.isKinematic)
            {
                item.rb.linearVelocity = velocity;
                item.rb.angularVelocity = spin;
            }
            RecordCartArrival(replica, member.Revision, group.Stamp);
            if (i == 0)
            {
                var motion = new NativeRaidPortalCargo.Motion(origin, position, rotation * Quaternion.Inverse(orientation));
                NativeRaidGravity.TransformCartHistory(cart, motion.Map, motion.Rotation);
                currentChassis = true;
            }
        }
        Physics.SyncTransforms();
        arrivedCarts[group.Cart.ViewId] = group.Cart.Revision;
        group.Completed?.Invoke(currentChassis);
        if (currentChassis && group.Crossing != null)
        {
            CoopPortalStopContact.Receive(group.Crossing, items);
            if (TryGetComponent<SpaceJourney.PortalViews>(out var views)) views.ShowCartTransit(items, group.Crossing, departure);
        }
        return true;
    }

    private bool TryKnownCartRevision(PhotonTransformView view, out ushort revision)
    {
        bool recorded = replicaRevisions.TryGetValue(view, out revision);
        if (!StockHasSample(view)) return recorded;
        ushort received = ReceivedRevision(view);
        if (!recorded || RevisionReached(received, revision)) revision = received;
        return true;
    }

    private void RecordCartArrival(PhotonTransformView view, ushort revision, int stamp)
    {
        replicaRevisions[view] = revision;
        if (!cartArrivalStamps.TryGetValue(view, out int previous) || NewerStamp(stamp, previous))
            cartArrivalStamps[view] = stamp;
    }

    private void ReadReliableCartSample(PhysGrabObject item, byte[] sample, int stamp)
    {
        var stream = new PhotonStream(false, new object[] { sample });
        var info = new PhotonMessageInfo(PhotonNetwork.MasterClient, stamp, ItemView(item));
        reliableCartRead = stream;
        try { ItemTransform(item).OnPhotonSerializeView(stream, info); }
        finally { reliableCartRead = null; }
    }

    internal bool AcceptStockSample(PhotonTransformView view, object value, int stamp)
    {
        var sample = value as byte[];
        bool marked = value is object[];
        if (marked)
        {
            if (value is not object[] { Length: 4 } fields || fields[0] is not int raidId || !entry || raidId != entry.ViewID ||
                fields[1] is not int cartId || cartId <= 0 || fields[2] is not int cartRevision ||
                cartRevision is < 0 or > ushort.MaxValue || fields[3] is not byte[] raw ||
                !HasArrived(new CartRevision(cartId, (ushort)cartRevision))) return false;
            sample = raw;
        }

        if (!CoopPortalSnapshot.TryReadRevision(sample, out ushort incoming)) return !marked;
        if (removedCartMembers.Count > 0 && view.TryGetComponent<PhotonView>(out var networkView) &&
            WasCartMemberRemoved(networkView.ViewID, incoming, stamp)) return false;
        if (replicaRevisions.TryGetValue(view, out ushort arrived) && !RevisionReached(incoming, arrived)) return false;
        if (cartArrivalStamps.TryGetValue(view, out int fromCart))
        {
            if (!NewerStamp(stamp, fromCart)) return false;
        }
        else if (!marked) return true;

        // A newer cart group can release a marker for an omitted member. Trust
        // stock catch-up only when that member's own revision and stamp permit it.
        return !StockHasSample(view) || RevisionReached(incoming, ReceivedRevision(view)) &&
            (incoming != ReceivedRevision(view) || NewerStamp(stamp, StockReceivedStamp(view)));
    }

    private void MarkStockSample(PhotonStream stream, PhotonTransformView view, int index)
    {
        var data = StockWrites(stream);
        if (!entry || index < 0 || index >= data.Count || data[index] is not byte[] sample ||
            !outgoingCartGroups.TryGetValue(view, out var group) ||
            !CoopPortalSnapshot.TryReadRevision(sample, out ushort packedRevision)) return;

        // Keep the same slot in the native stream. A receiving peer waits for the
        // reliable group before letting this member's revision into interpolation.
        if (packedRevision == group.MemberRevision)
            data[index] = new object[] { entry.ViewID, group.Cart.ViewId, (int)group.Cart.Revision, sample };
        else if (RevisionReached(packedRevision, group.MemberRevision))
        {
            outgoingCartGroups.Remove(view);
            if (view.TryGetComponent<PhysGrabObject>(out var item)) StopCartTransit(item);
        }
    }

    private static object ReadStockSample(PhotonStream stream)
    {
        object value = stream.ReceiveNext();
        if (value is not object[] { Length: 4 } marked || marked[3] is not byte[] sample) return value;
        const byte teleport = 2;
        if (sample.Length == 0 || (sample[0] & teleport) == 0) return sample;
        // The group already snapped. Stock can still detect any changed revision,
        // but a later sample of this revision should interpolate normally.
        var ordinary = (byte[])sample.Clone();
        ordinary[0] &= unchecked((byte)~teleport);
        return ordinary;
    }

    private static IEnumerable<CodeInstruction> CartStockStream(IEnumerable<CodeInstruction> instructions)
    {
        var receive = AccessTools.Method(typeof(PhotonStream), nameof(PhotonStream.ReceiveNext));
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(receive))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.Method(typeof(CoopPortalCargo), nameof(ReadStockSample));
            }
            yield return instruction;
        }
    }

    private void ForgetCartBody(PhysGrabObject item)
    {
        StopCartTransit(item);
        var replica = ItemTransform(item);
        if (ReferenceEquals(replica, null)) return;
        cartArrivalStamps.Remove(replica);
        replicaRevisions.Remove(replica);
        outgoingCartGroups.Remove(replica);
        if (publishedCartBodies.Remove(replica, out int viewId) && SameRaid && PhotonNetwork.IsMasterClient)
            Broadcast(Envelope(++nextRequest, Packet.CartMemberRemoved, viewId, (int)SentRevision(replica),
                PhotonNetwork.ServerTimestamp));
    }

    [HarmonyPatch(typeof(PhysGrabObjectImpactDetector), "DestroyObjectRPC")]
    internal static class CartMemberDestroyed
    {
        private static readonly AccessTools.FieldRef<PhysGrabObjectImpactDetector, PhysGrabObject> Actor =
            AccessTools.FieldRefAccess<PhysGrabObjectImpactDetector, PhysGrabObject>("physGrabObject");

        private static void Postfix(PhysGrabObjectImpactDetector __instance, PhotonMessageInfo __1)
        {
            if (active && __1.Sender == PhotonNetwork.MasterClient && Actor(__instance) is { } item && item && item.dead)
                active.ForgetCartBody(item);
        }
    }

    [HarmonyPatch(typeof(PhotonView), "OnPreNetDestroy")]
    internal static class CartMemberNetDestroyed
    {
        private static void Postfix(PhotonView __instance)
        {
            if (active && __instance.TryGetComponent<PhysGrabObject>(out var item)) active.ForgetCartBody(item);
        }
    }

    [HarmonyPatch(typeof(PhysGrabObject), "OnDestroy")]
    internal static class CartMemberObjectDestroyed
    {
        private static void Prefix(PhysGrabObject __instance)
        {
            if (active) active.ForgetCartBody(__instance);
        }
    }
}
