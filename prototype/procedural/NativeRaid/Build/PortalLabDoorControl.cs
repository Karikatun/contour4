using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Contour4.NativeRaid.Runtime;
using Contour4.Procedural.Catalog;
using Contour4.Procedural.Navigation;
using HarmonyLib;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine;

namespace Contour4.NativeRaid;

internal sealed class PortalLabDoorControl : MonoBehaviour, IPunObservable
{
    private const float DegreesPerSecond = 170f;
    private const float CycleSeconds = 3f;
    private static readonly ConditionalWeakTable<StaticGrabObject, PortalLabDoorControl> Controls = new();
    private static readonly AccessTools.FieldRef<PhysGrabber, int> GrabRevision =
        AccessTools.FieldRefAccess<PhysGrabber, int>("grabRevision");
    private readonly Dictionary<PhysGrabber, int> acceptedLinks = new();

    private RaidAssembly raid;
    private StaticGrabObject button, handle;
    private Rigidbody hinge;
    private Quaternion closedRotation;
    private PortalLabTeleport teleport;
    private PortalLabVortex vortex;
    private PhotonView buttonView;
    private Room photonRoom;
    private int master;
    private bool wasHeld, wasHandleHeld, open;
    private bool linkedButton, linkedHandle;
    private float angle;
    private double? deadline;
    private int lastCycleEnd;
    private int? receivedTransfer;

    internal static (PhotonView Button, PhotonView Handle) Mount(RaidAssembly raid,
        (int Button, int Handle)? roomViewIds = null)
    {
        var room = raid.Rooms.SingleOrDefault(room => room.Prepared && room.Plan.Module.Id == PortalPrototypeLab.Id);
        if (room == null)
        {
            if (roomViewIds is { Button: > 0 } or { Handle: > 0 })
                throw new InvalidOperationException("The host's Contour-4 lab controls are missing from this raid.");
            return default;
        }

        if (raid.Plan.IsCoop && (!roomViewIds.HasValue || !ValidRoomView(roomViewIds.Value.Button) ||
            !ValidRoomView(roomViewIds.Value.Handle) || roomViewIds.Value.Button > 0 &&
            roomViewIds.Value.Button == roomViewIds.Value.Handle))
            throw new InvalidOperationException("The Contour-4 lab controls have no valid room view IDs.");

        Transform pivot = room.Root.Find(PortalPrototypeLab.DoorPivot);
        if (!room.CollidersById.TryGetValue(PortalPrototypeLab.ButtonCollider, out var collider) || !collider || !pivot ||
            !room.CollidersById.TryGetValue(PortalPrototypeLab.DoorCollider, out var leaf) ||
            leaf is not MeshCollider { convex: true } || leaf.transform.parent != pivot)
            throw new InvalidOperationException("The portal lab has no authored chamber button or moving door collider.");

        var (buttonView, button) = MountGrab(collider.transform, collider, roomViewIds?.Button, "Activate chamber");
        // Stock uses RaycastHit.transform, which resolves to the attached hinge body.
        var (handleView, handle) = MountGrab(pivot, leaf, roomViewIds?.Handle, "Chamber door");
        var control = collider.gameObject.AddComponent<PortalLabDoorControl>();
        control.raid = raid;
        control.button = button;
        control.handle = handle;
        control.buttonView = buttonView;
        control.closedRotation = pivot.localRotation;
        control.hinge = pivot.gameObject.AddComponent<Rigidbody>();
        control.hinge.isKinematic = true;
        control.hinge.useGravity = false;
        control.hinge.interpolation = RigidbodyInterpolation.Interpolate;
        control.teleport = new PortalLabTeleport(raid, room);
        control.vortex = PortalLabVortex.Create(room.Root);
        if (raid.Plan.IsCoop)
        {
            control.photonRoom = PhotonNetwork.CurrentRoom;
            control.master = PhotonNetwork.MasterClient.ActorNumber;
            Controls.Add(button, control);
            Controls.Add(handle, control);
            buttonView.ObservedComponents = new List<Component> { control };
            buttonView.Synchronization = ViewSynchronization.ReliableDeltaCompressed;
        }
        return (buttonView, handleView);
    }

    private static bool ValidRoomView(int id) => id >= 0 && id < PhotonNetwork.MAX_VIEW_IDS &&
        (id == 0) == PhotonNetwork.IsMasterClient && (id == 0 || !PhotonView.Find(id));

    private static (PhotonView View, StaticGrabObject Grab) MountGrab(Transform root, Collider collider,
        int? roomViewId, string label)
    {
        var target = root.gameObject;
        var view = target.AddComponent<PhotonView>();
        if (roomViewId == 0 && !PhotonNetwork.AllocateRoomViewID(view))
            throw new InvalidOperationException("Could not allocate a Contour-4 lab control view.");
        if (roomViewId > 0) view.ViewID = roomViewId.Value;
        target.tag = "Phys Grab Object";
        collider.gameObject.tag = target.tag;
        var grab = target.AddComponent<StaticGrabObject>();
        grab.colliderTransform = collider.transform;
        grab.uiPosition = collider.transform;
        grab.hoverText = label;
        return (view, grab);
    }

    private bool InCurrentRoom => photonRoom != null && ReferenceEquals(photonRoom, PhotonNetwork.CurrentRoom) &&
        PhotonNetwork.MasterClient?.ActorNumber == master && !NativeRaidCoopSession.LeavingRoom;

    private float TargetAngle => open ? PortalPrototypeLab.DoorOpenAngle : 0f;

    private void FixedUpdate()
    {
        if (raid.Context == null || Mathf.Approximately(angle, TargetAngle)) return;
        angle = Mathf.MoveTowards(angle, TargetAngle, DegreesPerSecond * Time.fixedDeltaTime);
        var local = closedRotation * Quaternion.AngleAxis(angle, Vector3.up);
        hinge.MoveRotation(hinge.transform.parent.rotation * local);
    }

    private void LateUpdate()
    {
        if (raid.Context == null || raid.Plan.IsCoop && !InCurrentRoom)
        {
            ClearCycle();
            return;
        }
        bool authority = !raid.Plan.IsCoop || PhotonNetwork.IsMasterClient;
        if (authority)
        {
            if (raid.Plan.IsCoop)
            {
                if (linkedHandle) ToggleDoor();
                if (linkedButton) StartCycle();
                linkedButton = linkedHandle = false;
            }
            else
            {
                UpdateDoorPress(handle.grabbed);
                UpdatePress(button.grabbed);
            }
        }

        if (deadline is not double ends) return;
        double remaining = ends - Time.unscaledTimeAsDouble;
        if (remaining > 0)
        {
            vortex.Show(Mathf.Clamp01(1f - (float)remaining / CycleSeconds));
            return;
        }
        ClearCycle();
        if (authority) teleport.Complete(TransferPlayer);
    }

    private static bool HoldsTarget(PhysGrabber grabber, StaticGrabObject grab) => grab &&
        (grabber.grabbedObjectTransform == grab.transform || grabber.grabbedObjectTransform == grab.colliderTransform);

    [HarmonyPatch(typeof(StaticGrabObject), "GrabLinkRPC")]
    internal static class GrabLinkPatch
    {
        private static void Postfix(StaticGrabObject __instance, int __0, Vector3 __1, int __2, PhotonMessageInfo __3)
        {
            if (Controls.TryGetValue(__instance, out var control))
                control.ObserveLink(__instance, __0, __1, __2, __3);
        }
    }

    private void ObserveLink(StaticGrabObject grab, int handId, Vector3 hit, int revision, PhotonMessageInfo info)
    {
        if (!isActiveAndEnabled || raid.Context == null || !InCurrentRoom || !PhotonNetwork.IsMasterClient ||
            handId <= 0 || revision <= 0) return;
        var view = PhotonView.Find(handId);
        if (!view || view.Owner == null || view.Owner != info.Sender ||
            !view.TryGetComponent<PhysGrabber>(out var hand) || !hand.grabbed || !HoldsTarget(hand, grab) ||
            GrabRevision(hand) != revision) return;
        if (acceptedLinks.TryGetValue(hand, out int previous))
        {
            long advance = (long)revision - previous;
            if (advance <= 0) advance += int.MaxValue;
            if (advance > int.MaxValue / 2) return;
        }
        acceptedLinks[hand] = revision;

        // Stock checks grabRange from the camera. Use the host's latest body
        // position with an allowance for eye offset and the incoming pose sample.
        if (!grab.colliderTransform.TryGetComponent<Collider>(out var target) || !hand.playerAvatar ||
            hand.playerAvatar.gameObject.scene != gameObject.scene ||
            !PortalLabTeleport.TryPlayer(hand.playerAvatar, out var body, out _, out _) ||
            !float.IsFinite(hand.grabRange) || hand.grabRange <= 0f ||
            !RaidGeometry.Finite(hit) || (target.ClosestPoint(hit) - hit).sqrMagnitude > .2f * .2f) return;
        Vector3 origin = body.worldCenterOfMass;
        float reach = Mathf.Min(10f, hand.grabRange) + 1.25f;
        if (!RaidGeometry.Finite(origin) || (target.ClosestPoint(origin) - origin).sqrMagnitude > reach * reach) return;

        // A reliable link can be followed by release in the same network update.
        if (grab == button) linkedButton = true;
        else if (grab == handle) linkedHandle = true;
    }

    private void UpdateDoorPress(bool held)
    {
        if (held && !wasHandleHeld) ToggleDoor();
        wasHandleHeld = held;
    }

    private void ToggleDoor()
    {
        if (!deadline.HasValue && Mathf.Approximately(angle, TargetAngle)) open = !open;
    }

    private void UpdatePress(bool held)
    {
        if (held && !wasHeld) StartCycle();
        wasHeld = held;
    }

    private void StartCycle()
    {
        if (open || !Mathf.Approximately(angle, 0f) || deadline.HasValue || !teleport.HasContents()) return;
        deadline = Time.unscaledTimeAsDouble + CycleSeconds;
        vortex.Show(0f);
        if (!raid.Plan.IsCoop) return;
        lastCycleEnd = unchecked(PhotonNetwork.ServerTimestamp + (int)(CycleSeconds * 1000f));
        buttonView.RPC(nameof(Contour4LabCycleRPC), RpcTarget.Others, lastCycleEnd);
    }

    [PunRPC]
    private void Contour4LabCycleRPC(int endsAt, PhotonMessageInfo info)
    {
        if (!InCurrentRoom || PhotonNetwork.IsMasterClient || info.Sender?.ActorNumber != master) return;
        int remaining = unchecked(endsAt - PhotonNetwork.ServerTimestamp);
        if (remaining is < -2500 or > 3250) return;
        lastCycleEnd = endsAt;
        if (remaining > 0) deadline = Time.unscaledTimeAsDouble + remaining / 1000f;
    }

    private void TransferPlayer(PlayerAvatar avatar, PortalLabTeleport.Arrival arrival, bool tumble)
    {
        if (!raid.Plan.IsCoop || avatar.photonView.IsMine)
        {
            PortalLabTeleport.MoveLocalPlayer(avatar, arrival.World, tumble);
            return;
        }
        buttonView.RPC(nameof(Contour4LabTransferRPC), avatar.photonView.Owner, lastCycleEnd,
            avatar.photonView.ViewID, arrival.Floor.RoomId, arrival.Floor.FloorId, arrival.Floor.IslandId,
            arrival.FloorPosition, tumble);
    }

    [PunRPC]
    private void Contour4LabTransferRPC(int cycleEnd, int avatarId, string roomId, string floorId, string islandId,
        Vector2 floorPosition, bool tumble, PhotonMessageInfo info)
    {
        if (!InCurrentRoom || PhotonNetwork.IsMasterClient || info.Sender?.ActorNumber != master ||
            cycleEnd != lastCycleEnd || receivedTransfer == cycleEnd ||
            unchecked(PhotonNetwork.ServerTimestamp - cycleEnd) is < -500 or > 2500)
            return;
        var view = PhotonView.Find(avatarId);
        if (!view || !view.IsMine || view.Owner != PhotonNetwork.LocalPlayer ||
            !view.TryGetComponent<PlayerAvatar>(out var avatar) || avatar.photonView != view ||
            avatar.gameObject.scene != gameObject.scene)
            return;
        if (teleport.ReceivePlayer(avatar, roomId, floorId, islandId, floorPosition, tumble))
            receivedTransfer = cycleEnd;
    }

    private void ClearCycle()
    {
        if (vortex && deadline.HasValue) vortex.Hide();
        deadline = null;
    }

    public void OnPhotonSerializeView(PhotonStream stream, PhotonMessageInfo info)
    {
        if (stream.IsWriting)
        {
            stream.SendNext(open);
            return;
        }
        if (stream.ReceiveNext() is bool received && InCurrentRoom && info.Sender?.ActorNumber == master)
            open = received;
    }

    private void OnDisable()
    {
        wasHeld = wasHandleHeld = linkedButton = linkedHandle = false;
        ClearCycle();
        var grabber = PhysGrabber.instance;
        if (GameManager.instance && PlayerController.instance && grabber && grabber.grabbed &&
            (HoldsTarget(grabber, button) || HoldsTarget(grabber, handle)))
            grabber.ReleaseObject(-1);
    }
}
