using System;
using System.Collections.Generic;
using Contour4.NativeRaid.Enemies;
using Contour4.NativeRaid.Runtime;
using HarmonyLib;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine;

namespace Contour4.NativeRaid;

// The fixed cabin frame is shared. Each peer moves its own avatar and currently
// simulated loads. Stock and NetworkSync continue to synchronize their replicas.
[DefaultExecutionOrder(-250)]
internal sealed class NativeRaidNetworkRotary : MonoBehaviourPunCallbacks
{
    private const int TransferRetryMs = 400;
    private const int DockClockToleranceMs = 50;
    private static readonly AccessTools.FieldRef<PlayerAvatar, bool> Disabled =
        AccessTools.FieldRefAccess<PlayerAvatar, bool>("isDisabled");
    private static readonly AccessTools.FieldRef<PlayerAvatar, bool> Tumbling =
        AccessTools.FieldRefAccess<PlayerAvatar, bool>("isTumbling");
    private static readonly AccessTools.FieldRef<PlayerAvatar, Vector3> RemoteFeet =
        AccessTools.FieldRefAccess<PlayerAvatar, Vector3>("clientPosition");

    private readonly List<Rigidbody> loads = new();
    private readonly Queue<(bool FromFar, int StartedAt)> pending = new();
    private readonly List<TransferRetry> transferRetries = new();
    private readonly NativeRaidRotaryTumble tumble = new();
    private RaidAssembly raid;
    private RaidQuotaRotaryCabin cabin;
    private PhotonView entry;
    private Room room;
    private int master, trip, began, lastTripEnd;
    private bool fromFar, lastStartFromFar, running, sent;
    private readonly struct TransferRetry(Player sender, PlayerAvatar avatar, int avatarId, int receivedAt)
    {
        internal readonly Player Sender = sender;
        internal readonly PlayerAvatar Avatar = avatar;
        internal readonly int AvatarId = avatarId;
        internal readonly int ReceivedAt = receivedAt;
    }

    internal static NativeRaidNetworkRotary Install(RaidAssembly raid, RaidQuotaRotaryCabin cabin)
    {
        var transport = raid.gameObject.AddComponent<NativeRaidNetworkRotary>();
        transport.raid = raid;
        transport.cabin = cabin;
        transport.entry = raid.GetComponent<PhotonView>();
        transport.room = PhotonNetwork.CurrentRoom;
        transport.master = PhotonNetwork.MasterClient?.ActorNumber ?? 0;
        return transport;
    }

    private bool InRaid => isActiveAndEnabled && raid && cabin && entry && entry.ViewID > 0 && room != null &&
        ReferenceEquals(room, PhotonNetwork.CurrentRoom);

    private bool Ready => InRaid && raid.Context != null && PhotonNetwork.MasterClient?.ActorNumber == master &&
        !NativeRaidCoopSession.LeavingRoom && GameDirector.instance &&
        GameDirector.instance.currentState == GameDirector.gameState.Main && SemiFunc.LevelGenDone();

    internal bool Request(PlayerController controller, bool? destination)
    {
        var avatar = controller.playerAvatarScript;
        if (!Ready || running || !CoopMotion.IsLocalPlayer(controller, avatar) || Disabled(avatar) || Tumbling(avatar)) return false;
        int action = destination is bool far ? (far ? 2 : 1) : 0;
        entry.RPC("Contour4RotaryRequestRPC", RpcTarget.MasterClient, avatar.photonView.ViewID, action);
        return true;
    }

    internal void ReceiveRequest(int avatarId, int action, PhotonMessageInfo info)
    {
        if (!Ready || !PhotonNetwork.IsMasterClient || sent || action is < 0 or > 2) return;
        var avatar = RequestAvatar(avatarId, info.Sender);
        if (!avatar) return;
        int now = PhotonNetwork.ServerTimestamp;
        if (action == 0 && trip > 0 && !MayQueueTransfer(info.SentServerTimestamp, now, lastTripEnd)) return;
        var controller = PlayerController.instance;
        bool local = CoopMotion.IsLocalPlayer(controller, avatar);
        if (running)
        {
            // The guest may have already stepped onto the dock in its physics
            // tick. Wait for the master's next step before acting on that press.
            if (!local && action == 0) QueueTransfer(info.Sender, avatar, avatarId, now);
            return;
        }
        Vector3 feet = local ? controller.rb.position : RemoteFeet(avatar);
        bool? destination = action == 0 ? null : action == 2;
        if (!cabin.CanStartSharedTrip(feet, destination))
        {
            if (!local && action == 0)
            {
                // The reliable press can overtake the most recent stock avatar snapshot.
                // Keep one short retry per sender without accepting a guest-supplied pose.
                QueueTransfer(info.Sender, avatar, avatarId, now);
                return;
            }
            NativeRaidFeature.MapDiagnostics?.LogInfo($"[Contour4 Rotary] denied actor={info.Sender.ActorNumber} " +
                $"action={action} atFar={cabin.AtFar} feet={cabin.Rotor.InverseTransformPoint(feet):F3} reason=position");
            return;
        }
        // A call from the other landing must not move a player already aboard.
        if (destination.HasValue && SemiFunc.PlayerGetList().Exists(player =>
            CoopMotion.CanUseAvatar(player) && cabin.ContainsCabin(CoopMotion.IsLocalPlayer(controller, player) ?
                controller.rb.position : RemoteFeet(player)))) return;
        StartTrip(info.Sender, action);
    }

    private PlayerAvatar RequestAvatar(int avatarId, Player sender)
    {
        if (sender == null || sender.IsInactive || room.GetPlayer(sender.ActorNumber) != sender) return null;
        var view = PhotonView.Find(avatarId);
        var avatar = view ? view.GetComponent<PlayerAvatar>() : null;
        return CoopMotion.CanUseAvatar(avatar) && view.OwnerActorNr == sender.ActorNumber && avatar.photonView == view &&
            avatar.gameObject.scene == gameObject.scene && !Disabled(avatar) && !Tumbling(avatar) ? avatar : null;
    }

    private void QueueTransfer(Player sender, PlayerAvatar avatar, int avatarId, int now)
    {
        if (!transferRetries.Exists(request => request.Sender == sender))
            transferRetries.Add(new TransferRetry(sender, avatar, avatarId, now));
    }

    private void RecheckTransfers(int now)
    {
        for (int index = 0; index < transferRetries.Count;)
        {
            var request = transferRetries[index];
            var avatar = RequestAvatar(request.AvatarId, request.Sender);
            if (!avatar || avatar != request.Avatar || AtOrAfter(now, unchecked(request.ReceivedAt + TransferRetryMs)))
            {
                transferRetries.RemoveAt(index);
                continue;
            }
            if (cabin.CanBoard(RemoteFeet(avatar)))
            {
                StartTrip(request.Sender, action: 0);
                return;
            }
            index++;
        }
    }

    private static bool AtOrAfter(int timestamp, int reference) => unchecked(timestamp - reference) >= 0;

    private static bool MayQueueTransfer(int stamp, int now, int tripEnd)
    {
        int earliest = unchecked(tripEnd - DockClockToleranceMs);
        return AtOrAfter(stamp, earliest) && AtOrAfter(now, earliest);
    }

    private void StartTrip(Player sender, int action)
    {
        sent = true;
        transferRetries.Clear();
        NativeRaidFeature.MapDiagnostics?.LogInfo($"[Contour4 Rotary] accepted actor={sender.ActorNumber} " +
            $"action={action} atFar={cabin.AtFar} trip={trip + 1}");
        entry.RPC("Contour4RotaryBeginRPC", RpcTarget.AllViaServer, trip + 1, cabin.AtFar, PhotonNetwork.ServerTimestamp);
    }

    internal void ReceiveBegin(int sequence, bool startsAtFar, int startedAt, PhotonMessageInfo info)
    {
        if (InRaid)
            AcceptBegin(sequence, startsAtFar, startedAt, info.Sender?.ActorNumber, PhotonNetwork.MasterClient?.ActorNumber);
    }

    private void AcceptBegin(int sequence, bool startsAtFar, int startedAt, int? sender, int? currentMaster)
    {
        // Several reliable RPCs may dispatch on one frame before physics catches up.
        // Validate each departure against the endpoint of the last accepted trip.
        bool expectedDeparture = trip == 0 ? cabin.AtFar : !lastStartFromFar;
        if (sender != master || currentMaster != master || sequence != trip + 1 || startsAtFar != expectedDeparture) return;
        transferRetries.Clear();
        trip = sequence;
        lastTripEnd = unchecked(startedAt + Mathf.CeilToInt(RaidQuotaRotaryCabin.Duration * 1000f));
        lastStartFromFar = startsAtFar;
        pending.Enqueue((startsAtFar, startedAt));
        sent = false;
        if (!running) StartNextTrip();
    }

    private void StartNextTrip()
    {
        if (pending.Count == 0) return;
        (fromFar, began) = pending.Dequeue();
        running = true;
        cabin.SetSharedTrip(fromFar, 0f, null);
    }

    private void FixedUpdate()
    {
        if (running && InRaid) AdvanceTrips(PhotonNetwork.ServerTimestamp, MovePassengers);
        // A player can cross the fixed edge even when the rotor is parked.
        if (!Ready || !PhotonNetwork.IsMasterClient)
        {
            transferRetries.Clear();
            return;
        }
        if (!sent && !running) RecheckTransfers(PhotonNetwork.ServerTimestamp);
        var controller = PlayerController.instance;
        foreach (var avatar in SemiFunc.PlayerGetList())
        {
            if (!avatar || avatar.gameObject.scene != gameObject.scene) continue;
            Vector3 feet = CoopMotion.IsLocalPlayer(controller, avatar) ? controller.rb.position : RemoteFeet(avatar);
            tumble.Observe(cabin, avatar, feet);
        }
        tumble.Prune();
    }

    private void AdvanceTrips(int now, Action<Vector3, float> movePassengers)
    {
        while (running)
        {
            int elapsed = unchecked(now - began);
            float progress = Mathf.Clamp01(elapsed / (1000f * RaidQuotaRotaryCabin.Duration));
            cabin.SetSharedTrip(fromFar, progress, movePassengers);
            if (progress < 1f) return;
            running = false;
            StartNextTrip();
        }
    }

    public override void OnMasterClientSwitched(Player newMasterClient) => transferRetries.Clear();

    public override void OnLeftRoom() => transferRetries.Clear();

    public override void OnDisable()
    {
        base.OnDisable();
        pending.Clear();
        transferRetries.Clear();
        loads.Clear();
        tumble.Clear();
        trip = began = lastTripEnd = 0;
        fromFar = lastStartFromFar = running = sent = false;
    }

    private void MovePassengers(Vector3 pivot, float degrees)
    {
        var controller = PlayerController.instance;
        var avatar = controller ? controller.playerAvatarScript : null;
        var turn = cabin.RigidTurn(degrees);
        if (CoopMotion.IsLocalPlayer(controller, avatar) && !Disabled(avatar) && !Tumbling(avatar) &&
            !controller.rb.isKinematic && cabin.ContainsCabin(controller.rb.position))
        {
            Vector3 landing = pivot + turn * (controller.rb.position - pivot);
            NativeRaidPlayerPose.MoveWithRotaryCabin(controller, avatar, landing);
        }

        if (PhotonNetwork.MasterClient?.ActorNumber != master) return;
        cabin.TrackEntrants(loads, OwnsLoad);
        foreach (var body in loads)
        {
            // Resolve authority again for each step. On a lease handoff the new
            // simulator starts from the synchronized pose and the next cabin delta.
            if (!OwnsLoad(body) || !cabin.ContainsCabin(body.worldCenterOfMass)) continue;
            if (NativeRaidEnemyGravity.CarryRotaryLoad(body, raid.Context, pivot, turn)) continue;
            Vector3 position = pivot + turn * (body.position - pivot);
            Quaternion rotation = turn * body.rotation;
            body.position = position;
            body.rotation = rotation;
            body.transform.SetPositionAndRotation(position, rotation);
            body.linearVelocity = turn * body.linearVelocity;
            body.angularVelocity = turn * body.angularVelocity;
        }
        loads.Clear();
    }

    private bool OwnsLoad(Rigidbody body) => body && body.detectCollisions &&
        body.gameObject.scene == gameObject.scene &&
        (NativeRaidEnemyGravity.OwnsRotaryLoad(body, raid.Context) ||
         !body.isKinematic && body.TryGetComponent<PhysGrabObject>(out var actor) &&
         actor.rb == body && !actor.dead && CoopActorGravity.OwnsLooseObject(actor) ||
         CoopActorGravity.OwnsAuxiliaryCabinBody(body));
}
