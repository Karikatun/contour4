using System.Collections.Generic;
using HarmonyLib;
using Photon.Pun;
using UnityEngine;

namespace Contour4.NativeRaid;

internal sealed class CoopPortalLoad
{
    private static readonly AccessTools.FieldRef<PhysGrabObject, PhotonView> View =
        AccessTools.FieldRefAccess<PhysGrabObject, PhotonView>("photonView");
    private static readonly AccessTools.FieldRef<PhysGrabObject, PhotonTransformView> NetworkTransform =
        AccessTools.FieldRefAccess<PhysGrabObject, PhotonTransformView>("photonTransformView");
    private static readonly AccessTools.FieldRef<PhysGrabObject, bool> Frozen =
        AccessTools.FieldRefAccess<PhysGrabObject, bool>("frozen");

    internal PhysGrabCart Cart { get; }
    internal PhysGrabObject[] Items { get; }
    internal HashSet<Rigidbody> Bodies { get; }

    private CoopPortalLoad(PhysGrabCart cart, PhysGrabObject[] items, HashSet<Rigidbody> bodies)
    {
        Cart = cart;
        Items = items;
        Bodies = bodies;
    }

    internal static bool TryCapture(PhysGrabObject main, out CoopPortalLoad load)
    {
        load = null;
        if (!CanMove(main)) return false;
        var bodies = new HashSet<Rigidbody>();
        if (!PortalCargoDoor.TryCaptureLoad(main, bodies, out var cart)) return false;
        var cargo = new List<PhysGrabObject>();
        if (cart)
        {
            foreach (var body in bodies)
            {
                if (body == main.rb) continue;
                if (!body.TryGetComponent<PhysGrabObject>(out var item) || !CanMove(item) || PortalCargoDoor.IsHeld(item))
                    return false;
                cargo.Add(item);
            }
            cargo.Sort((first, second) => View(first).ViewID.CompareTo(View(second).ViewID));
        }
        cargo.Insert(0, main);
        load = new CoopPortalLoad(cart, cargo.ToArray(), bodies);
        return true;
    }

    private static bool CanMove(PhysGrabObject item)
    {
        if (!item || item.dead || !item.isActiveAndEnabled || !item.rb || item.rb.isKinematic ||
            !item.rb.detectCollisions || Frozen(item)) return false;
        var view = View(item);
        var replica = NetworkTransform(item);
        return view && view.IsMine && view.ViewID > 0 && replica && view.ObservedComponents?.Contains(replica) == true;
    }

    internal bool SameBodies(CoopPortalLoad current)
    {
        if (Items.Length != current.Items.Length) return false;
        for (int i = 0; i < Items.Length; i++)
            if (Items[i] != current.Items[i]) return false;
        return true;
    }

    internal void Commit(NativeRaidPortalCargo.Motion motion) => NativeRaidPortalCargo.ApplyAuthoritative(Items, Cart, motion);
}
