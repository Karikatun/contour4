using System.Collections.Generic;
using Contour4.NativeRaid.Runtime;
using Photon.Pun;
using UnityEngine;
using Holder = (int Actor, int AvatarId, int Revive);

namespace Contour4.NativeRaid;

internal sealed partial class CoopPortalCargo
{
    private bool TryCaptureCargoGrips(HostRequest plan, NativeRaidPortalCargo.Motion motion, out CargoGrip[] captured)
    {
        captured = null;
        var item = plan.Item;
        var crossing = plan.Portal;
        var grips = new List<CargoGrip>(item.playerGrabbing.Count);
        var identities = new HashSet<Holder>();
        foreach (var hand in item.playerGrabbing)
        {
            var avatar = hand ? hand.playerAvatar : null;
            if (!CanCrossWith(avatar) || !TryHolder(avatar, out var holder) ||
                FindAvatar(holder.AvatarId, room.GetPlayer(holder.Actor)) != avatar || !identities.Add(holder) ||
                !CanCarry(hand, out var held) || held != item) return false;

            var currentRoute = CurrentRoute(hand)?.Portal;
            if (currentRoute != null && !ReversePair(currentRoute, crossing)) return false;
            var after = MappedAfterCargo(currentRoute, crossing);
            if (hand != plan.Avatar.physGrabber)
            {
                var controller = PlayerController.instance;
                Vector3 feet = hand.isLocal && controller && controller.rb ? controller.rb.position : RemoteFeet(avatar);
                var source = CargoMouth.ForPortal(currentRoute ?? crossing);
                Vector3 local = source.Local(feet);
                float range = hand.grabReleaseDistance;
                if (!ValidPoint(feet) || local.z >= source.Depth + .04f || local.z < -range ||
                    Mathf.Abs(local.x) > source.HalfWidth + range ||
                    !ValidPoint(RawPull(hand)) || (RawPull(hand) - feet).sqrMagnitude > (range + 1f) * (range + 1f)) return false;

                Vector3 eye = avatar.localCamera ? avatar.localCamera.GetOverrideTransform()?.position ?? feet : feet;
                Vector3 movedGrip = motion.Map(GripPoint(hand, item));
                if ((MapRoutePoint(after, eye) - movedGrip).sqrMagnitude >= range * range) return false;
            }
            grips.Add(new CargoGrip(holder, GrabRevision(hand), after, hand));
        }
        grips.Sort((left, right) => left.Holder.AvatarId.CompareTo(right.Holder.AvatarId));
        if (grips.Count == 0 || !grips.Exists(grip => grip.Hand == plan.Avatar.physGrabber && grip.Revision == plan.Revision))
            return false;
        captured = grips.ToArray();
        return true;
    }

    private static bool SameGrips(CargoGrip[] granted, CargoGrip[] current)
    {
        if (granted.Length != current.Length) return false;
        for (int i = 0; i < current.Length; i++)
            if (granted[i].Holder != current[i].Holder || granted[i].Revision != current[i].Revision ||
                granted[i].Route != current[i].Route || granted[i].Hand != current[i].Hand) return false;
        return true;
    }

    private static object[] EncodeCargoGrips(CargoGrip[] grips)
    {
        var links = new CoopGripLink[grips.Length];
        for (int i = 0; i < grips.Length; i++)
        {
            var grip = grips[i];
            links[i] = new CoopGripLink(grip.Holder, grip.Revision, grip.Route?.Id ?? string.Empty);
        }
        return CoopCargoGripCodec.Encode(links);
    }

    private static bool TryDecodeCargoGrips(object[] payload, NativeRaidPortal crossing, Holder requester,
        int requesterRevision, out CargoGrip[] grips)
    {
        grips = null;
        if (!CoopCargoGripCodec.TryDecode(payload, out var links)) return false;
        bool foundRequester = false;
        var result = new CargoGrip[links.Length];
        for (int i = 0; i < links.Length; i++)
        {
            var link = links[i];
            if (!RouteInDirection(link.RouteId, crossing, out var route)) return false;
            result[i] = new CargoGrip(link.Holder, link.Revision, route);
            foundRequester |= link.Holder == requester && link.Revision == requesterRevision;
        }
        if (!foundRequester) return false;
        grips = result;
        return true;
    }

    private void ReceiveCargoGrip(CargoGrip grip, NativeRaidPortal crossing, int itemId, ushort pose, int token, int stamp)
    {
        var route = grip.Route;
        int? arrivalStamp = null;
        NativeRaidPortal avatarCrossing = null, previous = null;
        if (routes.TryGetValue(grip.Holder, out var old) && old.Revision == grip.Revision && old.ItemId == itemId &&
            unchecked((ushort)(old.ItemPose + 1)) == pose && old.AvatarCrossing is { } crossed &&
            old.OperationStamp is int arrival && Together(stamp, arrival))
        {
            // The same two movements commute while actor RPCs and the master's
            // cargo packet are in flight from different senders.
            if (crossed == crossing && old.Portal != null && ReversePair(old.Portal, crossing))
            {
                route = null;
                avatarCrossing = crossed;
            }
            else if (ReversePair(crossed, crossing) && old.Portal == null)
            {
                route = crossing;
                avatarCrossing = crossed;
            }
            if (avatarCrossing != null)
            {
                arrivalStamp = old.AvatarArrivalStamp;
                previous = MappedAfterCargo(old.PreviousPortal, crossing);
            }
        }
        StoreRoute(grip.Holder, itemId, grip.Revision, token, route, pose, arrivalStamp, previous,
            operationStamp: stamp, avatarCrossing: avatarCrossing, cargoCrossing: crossing);
    }

    private bool ReceiveAvatarGrip(Holder holder, int itemId, int revision, int token, NativeRaidPortal route,
        ushort pose, int stamp, NativeRaidPortal crossed, ushort? verifiedPose = null)
    {
        NativeRaidPortal cargoCrossing = null;
        var previous = route == null ? crossed : null;
        if (routes.TryGetValue(holder, out var old) && old.Revision == revision && old.ItemId == itemId)
        {
            if (unchecked((ushort)(pose + 1)) == old.ItemPose && old.CargoCrossing is { } cargo &&
                old.OperationStamp is int cargoTime && Together(stamp, cargoTime))
            {
                if (crossed == cargo && route != null && ReversePair(route, cargo))
                    route = null;
                else if (ReversePair(crossed, cargo) && route == null)
                    route = cargo;
                else return false;

                pose = old.ItemPose;
                cargoCrossing = cargo;
                previous = old.Portal;
            }
            else if (verifiedPose.HasValue && old.ItemPose == pose &&
                (old.Portal == null ? route == null : old.Portal != crossed || route != null))
                return false;
        }
        if (verifiedPose.HasValue && pose != verifiedPose.Value) return false;
        return StoreRoute(holder, itemId, revision, token, route, pose, stamp, previous,
            operationStamp: stamp, avatarCrossing: crossed, cargoCrossing: cargoCrossing, reconciled: cargoCrossing != null);
    }

    private static bool Together(int first, int second) =>
        unchecked(first - second) is >= -RequestLifetime and <= RequestLifetime;

    private readonly struct CargoGrip(Holder holder, int revision, NativeRaidPortal route, PhysGrabber hand = null)
    {
        internal readonly Holder Holder = holder;
        internal readonly int Revision = revision;
        internal readonly NativeRaidPortal Route = route;
        internal readonly PhysGrabber Hand = hand;
    }
}

internal readonly struct CoopGripLink(Holder holder, int revision, string routeId)
{
    internal readonly Holder Holder = holder;
    internal readonly int Revision = revision;
    internal readonly string RouteId = routeId;
}

internal static class CoopCargoGripCodec
{
    internal static object[] Encode(CoopGripLink[] links)
    {
        var fields = new object[links.Length * 5];
        for (int i = 0; i < links.Length; i++)
        {
            int start = 5 * i;
            var link = links[i];
            fields[start] = link.Holder.Actor;
            fields[start + 1] = link.Holder.AvatarId;
            fields[start + 2] = link.Holder.Revive;
            fields[start + 3] = link.Revision;
            fields[start + 4] = link.RouteId;
        }
        return fields;
    }

    internal static bool TryDecode(object[] fields, out CoopGripLink[] links)
    {
        links = null;
        if (fields.Length == 0 || fields.Length % 5 != 0 || fields.Length > byte.MaxValue * 5) return false;
        var decoded = new CoopGripLink[fields.Length / 5];
        var actors = new HashSet<int>();
        var avatars = new HashSet<int>();
        for (int i = 0; i < decoded.Length; i++)
        {
            int start = 5 * i;
            if (fields[start] is not int actor || actor <= 0 || !actors.Add(actor) ||
                fields[start + 1] is not int avatar || avatar <= 0 || !avatars.Add(avatar) ||
                fields[start + 2] is not int revive || revive < 0 ||
                fields[start + 3] is not int revision || revision <= 0 ||
                fields[start + 4] is not string routeId)
                return false;

            decoded[i] = new CoopGripLink((actor, avatar, revive), revision, routeId);
        }
        links = decoded;
        return true;
    }
}
