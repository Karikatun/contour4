using System;
using System.Collections.Generic;
using System.Linq;
using Contour4.NativeRaid;
using Contour4.NativeRaid.Runtime;
using UnityEngine;

namespace SpaceJourney;

internal sealed class RingFurnitureMounts
{
    private const string AnchorName = "V6 room-local joint anchor";
    private readonly HashSet<Rigidbody> fronts = new();
    private readonly List<Rigidbody> rebaseBodies = new();
    private IReadOnlyList<CabinetFront> cabinets;

    internal IReadOnlyList<Rigidbody> RebaseBodies => rebaseBodies;

    internal bool OwnsFront(Rigidbody body) => fronts.Contains(body);

    internal IReadOnlyList<CabinetFront> Bind(IEnumerable<Transform> rooms, bool managedByRaid = false)
    {
        if (cabinets != null) return cabinets;
        var bindings = new List<(CabinetFront Front, Rigidbody Anchor)>();
        foreach (var room in rooms)
        {
            var anchorNode = room.Find(AnchorName);
            if (!anchorNode) continue;
            var anchor = anchorNode.GetComponent<Rigidbody>();
            if (!anchor || !anchor.isKinematic || anchor.useGravity)
                throw new InvalidOperationException($"{room.name}: invalid Ring furniture anchor.");

            foreach (var joint in room.GetComponentsInChildren<Joint>())
            {
                if (joint.connectedBody != anchor) continue;
                var body = joint.GetComponent<Rigidbody>();
                if (joint is not HingeJoint and not ConfigurableJoint || !body || body.isKinematic || body.useGravity)
                    throw new InvalidOperationException($"{joint.name}: invalid Ring furniture front body.");

                var parts = body.GetComponentsInChildren<Collider>()
                    .Where(collider => collider.attachedRigidbody == body).ToArray();
                if (parts.Length < 2 || parts.Any(part => part is not BoxCollider || part.isTrigger || !part.enabled))
                    throw new InvalidOperationException($"{joint.name}: expected solid Ring furniture panels and grip.");
                string id = $"test-ring/{room.name}/{FrontPath(room, body.transform)}";
                bindings.Add((new CabinetFront(id, body, parts, joint is HingeJoint), anchor));
            }

            if (!bindings.Any(binding => binding.Anchor == anchor))
                throw new InvalidOperationException($"{room.name}: Ring furniture anchor has no fronts.");
        }

        if (bindings.Select(binding => binding.Front.Body).Distinct().Count() != bindings.Count ||
            bindings.Select(binding => binding.Front.Id).Distinct(StringComparer.Ordinal).Count() != bindings.Count)
            throw new InvalidOperationException("A Ring furniture front has duplicate joints or identity.");

        cabinets = bindings.Select(binding => binding.Front).ToArray();
        foreach (var front in cabinets)
        {
            if (!managedByRaid) NativeRaidCabinetGrab.Install(front);
            fronts.Add(front.Body);
        }
        rebaseBodies.AddRange(bindings.Select(binding => binding.Anchor).Distinct());
        rebaseBodies.AddRange(fronts);
        return cabinets;
    }

    private static string FrontPath(Transform room, Transform front)
    {
        var parts = new Stack<string>();
        for (var node = front; node != room; node = node.parent)
            parts.Push(node.name + "[" + node.GetSiblingIndex() + "]");
        return string.Join("/", parts);
    }

    internal bool ReleaseHeld()
    {
        if (fronts.Count == 0 || !GameManager.instance || !PlayerController.instance) return false;
        var grabber = PhysGrabber.instance;
        if (!grabber || !grabber.grabbed || !grabber.grabbedObjectTransform) return false;
        if (!grabber.grabbedObjectTransform.TryGetComponent<Rigidbody>(out var body) || !OwnsFront(body)) return false;
        grabber.ReleaseObject(-1);
        return true;
    }
}

internal sealed partial class RingRuntime
{
    internal IReadOnlyList<CabinetFront> BindFurnitureForRaid() => furniture.Bind(rooms, managedByRaid: true);
}
