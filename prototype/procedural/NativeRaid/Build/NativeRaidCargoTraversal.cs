using System.Collections.Generic;
using Contour4.NativeRaid.Runtime;
using SpaceJourney;
using UnityEngine;

namespace Contour4.NativeRaid;

internal sealed class NativeRaidCargoTraversal
{
    private readonly struct Sample(Vector3 center, Rigidbody seat, NativeRaidPortal pending, NativeRaidPortal support = null)
    {
        internal Vector3 Center => center;
        internal Rigidbody Seat => seat;
        internal NativeRaidPortal Pending => pending;
        internal NativeRaidPortal Support => support;
    }

    private readonly List<(NativeRaidPortal Entry, NativeRaidPortal Exit)> pairs = new();
    private readonly Dictionary<PhysGrabObject, PhysGrabCart> actors = new();
    private Dictionary<Rigidbody, Sample> previous = new();
    private Dictionary<Rigidbody, Sample> current = new();
    private readonly Dictionary<Rigidbody, Rigidbody> seats = new();
    private readonly HashSet<Rigidbody> load = new();
    private readonly HashSet<Rigidbody> moved = new();
    private readonly Collider[] nearby = new Collider[96];
    private RaidNavigationContext context;

    internal bool TryGetSupport(Rigidbody body, out Vector3 up)
    {
        if (previous.TryGetValue(body, out Sample sample) && sample.Support is { } portal)
        {
            up = portal.EntryFloor.Up;
            return true;
        }
        up = default;
        return false;
    }

    internal void Clear()
    {
        context = null;
        pairs.Clear();
        actors.Clear();
        previous.Clear();
        current.Clear();
        seats.Clear();
        load.Clear();
        moved.Clear();
        System.Array.Clear(nearby, 0, nearby.Length);
    }

    internal void Step(RaidAssembly raid, RaidNavigationContext nextContext, HashSet<Rigidbody> alreadyMoved,
        Rigidbody player, PortalGrab.MappedHold hold)
    {
        if (!ReferenceEquals(context, nextContext))
        {
            Clear();
            context = nextContext;
            foreach (NativeRaidPortal portal in context.Portals)
            {
                if (!portal.Door) continue;
                foreach (NativeRaidPortal reverse in context.Portals)
                {
                    if (!reverse.Door || !portal.Reverses(reverse)) continue;
                    pairs.Add((portal, reverse));
                    break;
                }
            }
        }

        actors.Clear();
        current.Clear();
        seats.Clear();
        moved.Clear();
        moved.UnionWith(alreadyMoved);
        foreach (var (portal, _) in pairs)
            FindActors(raid, Mouth(portal));

        var hand = PhysGrabber.instance;
        PhysGrabObject held = player && hand && hand.isLocal && PortalGrip.TryHeld(hand, out var item) ? item : null;

        // Current basket geometry decides membership before any independent crossing.
        foreach (var (actor, cart) in actors)
        {
            if (!PortalCargoDoor.IsValidCart(cart, actor.rb) || moved.Contains(actor.rb)) continue;
            var cartBody = actor.rb;
            load.Clear();
            PortalCargoDoor.CaptureBasket(cart, cartBody, load);
            bool unavailable = false;
            foreach (Rigidbody body in load)
                if (!seats.TryAdd(body, cartBody) || moved.Contains(body)) unavailable = true;

            load.Add(cartBody);
            NativeRaidPortal pending = null;
            NativeRaidPortal crossed = null;
            NativeRaidPortal support = CartSupport(cartBody);
            if (!unavailable && actor == held)
            {
                bool split = hold?.IsHeldBy(hand) == true;
                var route = split ? hold.Door?.Raid : null;
                if (!split || route != null && !hold.Expired)
                {
                    pending = TryMove(raid, cartBody, cart, load, portal =>
                        portal.IsFloorAlignedDoor && (route == null ? Mouth(portal).Local(player.position).z < Mouth(portal).Depth :
                            route.Reverses(portal)), out crossed);
                    if (crossed != null)
                        hold?.CargoCrossed(hand, actor, new PortalGrab.GrabCrossing(crossed));
                }
            }
            else if (!unavailable && !PortalCargoDoor.IsHeld(actor))
                pending = TryMove(raid, cartBody, cart, load, null, out crossed);
            else if (previous.TryGetValue(cartBody, out var last) && last.Pending != null &&
                Mouth(last.Pending).StillAcross(cartBody.worldCenterOfMass))
                // Cached stock grab flags may persist for the release tick.
                pending = last.Pending;
            if (crossed != null) support = pairs.Find(pair => pair.Entry == crossed).Exit;
            current.Add(cartBody, new Sample(raid.transform.InverseTransformPoint(cartBody.worldCenterOfMass), null, pending, support));
        }

        foreach (var (actor, cart) in actors)
        {
            Rigidbody body = actor.rb;
            if (current.ContainsKey(body)) continue;
            bool seated = seats.TryGetValue(body, out Rigidbody seat);
            NativeRaidPortal pending = null;
            if (!cart && !seated && !moved.Contains(body) && !PortalCargoDoor.IsHeld(actor))
            {
                load.Clear();
                load.Add(body);
                pending = TryMove(raid, body, null, load, null, out _);
            }
            if (seated && !moved.Contains(body) && previous.TryGetValue(body, out var last))
            {
                Vector3 finish = body.worldCenterOfMass;
                if (PortalCargoDoor.Continuous(raid.transform, last.Center, finish, out var start))
                {
                    pending = last.Pending;
                    if (pending != null && !Mouth(pending).StillAcross(finish)) pending = null;
                    if (pending == null && FindFirst(start, finish, null, out var pair, out _))
                        pending = pair.Entry;
                }
            }
            NativeRaidPortal support = seated && current.TryGetValue(seat, out var loadCart) ? loadCart.Support : null;
            current.Add(body, new Sample(raid.transform.InverseTransformPoint(body.worldCenterOfMass), seat, pending, support));
        }
        (previous, current) = (current, previous);
    }

    private NativeRaidPortal CartSupport(Rigidbody body)
    {
        Vector3 center = body.worldCenterOfMass;
        if (previous.TryGetValue(body, out var last) && last.Support != null && Mouth(last.Support).NearSupport(center))
            return last.Support;

        NativeRaidPortal best = null;
        float bestDepth = float.NegativeInfinity;
        foreach (var (entry, exit) in pairs)
        {
            if (!entry.IsFloorAlignedDoor || !exit.IsFloorAlignedDoor ||
                Vector3.Dot(body.rotation * Vector3.up, entry.EntryFloor.Up) < .8f) continue;
            var mouth = Mouth(entry);
            float depth = mouth.Local(center).z - mouth.Depth;
            if (depth > 0f || depth <= bestDepth || !mouth.NearSupport(center)) continue;
            best = entry;
            bestDepth = depth;
        }
        return best;
    }

    private void FindActors(RaidAssembly raid, CargoMouth mouth)
    {
        Vector3 center = mouth.Point(new Vector3(0f, 0f, mouth.Depth));
        var half = new Vector3(mouth.HalfWidth + .5f, mouth.HalfHeight + .5f, PortalCargoDoor.MaxStep + .5f);
        int mask = PortalCargoDoor.ActorMask;
        int count = Physics.OverlapBoxNonAlloc(center, half, nearby, mouth.Rotation, mask, QueryTriggerInteraction.Ignore);
        var hits = count < nearby.Length ? nearby :
            Physics.OverlapBox(center, half, mouth.Rotation, mask, QueryTriggerInteraction.Ignore);
        for (int index = 0; index < (hits == nearby ? count : hits.Length); index++)
        {
            Rigidbody body = hits[index].attachedRigidbody;
            if (!body || body.gameObject.scene != raid.gameObject.scene ||
                !PortalCargoDoor.TryActor(body, out var actor) || !PortalCargoDoor.IsMovableActor(actor) || actors.ContainsKey(actor))
                continue;
            actors.Add(actor, PortalCargoDoor.CartFor(actor));
        }
    }

    private NativeRaidPortal TryMove(RaidAssembly raid, Rigidbody body, PhysGrabCart cart, HashSet<Rigidbody> assembly,
        System.Predicate<NativeRaidPortal> eligible, out NativeRaidPortal crossed)
    {
        crossed = null;
        if (!previous.TryGetValue(body, out var last)) return null;
        Vector3 finish = body.worldCenterOfMass;
        if (!PortalCargoDoor.Continuous(raid.transform, last.Center, finish, out var start)) return null;

        (NativeRaidPortal Entry, NativeRaidPortal Exit) pair;
        Vector3 crossingPoint;
        if (last.Pending != null && (eligible == null || eligible(last.Pending)) && Mouth(last.Pending).StillAcross(finish))
        {
            pair = pairs.Find(pair => pair.Entry == last.Pending);
            if (pair.Entry == null) return null;
            Vector3 offset = last.Pending.Entrance.forward * (Mouth(last.Pending).Local(finish).z - last.Pending.DoorCrossingDepth);
            crossingPoint = finish - offset;
        }
        else
        {
            if (!FindFirst(start, finish, eligible, out pair, out float fraction)) return null;
            crossingPoint = Vector3.LerpUnclamped(start, finish, fraction);
        }

        NativeRaidPortal entry = pair.Entry;
        NativeRaidPortal exit = pair.Exit;
        var result = PortalCargoDoor.Traverse(Mouth(entry), Mouth(exit), entry.Rotation, body, cart, assembly,
            crossingPoint, entry.IsFloorAlignedDoor && exit.IsFloorAlignedDoor,
            point => raid.HasPortalSupport(entry.EntryFloor, point),
            point => raid.HasPortalSupport(exit.EntryFloor, point));
        if (result == CargoTraversalResult.Blocked) return entry;
        moved.UnionWith(assembly);
        if (result == CargoTraversalResult.Moved) crossed = entry;
        return null;
    }

    private bool FindFirst(Vector3 start, Vector3 finish, System.Predicate<NativeRaidPortal> eligible,
        out (NativeRaidPortal Entry, NativeRaidPortal Exit) pair, out float fraction) =>
        PortalCargoDoor.TryFirstCrossing(pairs, start, finish, static candidate => Mouth(candidate.Entry),
            out pair, out fraction, eligible == null ? null : candidate => eligible(candidate.Entry));

    private static CargoMouth Mouth(NativeRaidPortal portal) => CargoMouth.ForPortal(portal);
}
