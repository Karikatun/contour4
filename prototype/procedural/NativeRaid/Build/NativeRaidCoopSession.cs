using System;
using System.Collections;
using System.Linq;
using BepInEx.Configuration;
using Contour4.NativeRaid.Runtime;
using HarmonyLib;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine;
using PhotonProperties = ExitGames.Client.Photon.Hashtable;

namespace Contour4.NativeRaid;

internal sealed class NativeRaidCoopSession : MonoBehaviourPunCallbacks
{
    private const string CapabilityKey = "spacejourney.contour4.coop";
    private const string AdmissionKey = "spacejourney.contour4.admission";
    private static readonly string Capability =
        $"{NativeRaidCoopProtocol.Id}/{typeof(NativeRaidCoopSession).Assembly.ManifestModule.ModuleVersionId:N}/" +
        $"{typeof(RaidAssembly).Assembly.ManifestModule.ModuleVersionId:N}";

    private static readonly AccessTools.FieldRef<NetworkManager, bool> LeaveRequested =
        AccessTools.FieldRefAccess<NetworkManager, bool>("leavePhotonRoom");
    private static readonly AccessTools.FieldRef<GameManager, GameManager.LobbyTypes> LobbyType =
        AccessTools.FieldRefAccess<GameManager, GameManager.LobbyTypes>("lobbyType");

    private sealed class Admission
    {
        internal readonly Room Room;
        internal readonly int Master;
        internal readonly string Nonce = Guid.NewGuid().ToString("N");
        internal bool Sent, Confirmed;

        internal Admission(Room room, int master)
        {
            Room = room;
            Master = master;
        }
    }

    private Admission admission;
    private Admission pendingStart;
    private Room selectedRoom;
    private int selectedMaster;
    internal ConfigEntry<bool> PreferCoop { private get; set; }
    internal bool StartPending => pendingStart != null && IsCurrentMaster(pendingStart);
    internal bool DispatchingStart { get; private set; }

    internal static string LocalBuild =>
        $"map={typeof(NativeRaidCoopSession).Assembly.GetName().Version.ToString(3)}, " +
        $"runtime={typeof(RaidAssembly).Assembly.GetName().Version.ToString(3)}, capability={Capability}";

    internal static bool LeavingRoom
    {
        get
        {
            var network = NetworkManager.instance;
            return network && LeaveRequested(network);
        }
    }

    internal string SelectionBlocker(bool preferCoop)
    {
        var room = PhotonNetwork.CurrentRoom;
        if (room == null) return "no-photon-room";
        if (room.IsOffline) return "offline-room";
        if (!PhotonNetwork.IsMasterClient) return "not-photon-master";
        if (LeavingRoom) return "leaving-room";
        if (room.IsOpen) return "room-open";
        var roster = CheckRoster(room, MinimumActors(room, preferCoop));
        switch (roster.Status)
        {
            case NativeRaidCoopProtocol.RosterStatus.TooFewActors:
                return "fewer-than-two-actors";
            case NativeRaidCoopProtocol.RosterStatus.MissingCapability:
                return $"missing-capability(actor={roster.Actor})";
            case NativeRaidCoopProtocol.RosterStatus.InactiveActor:
                return $"inactive-actor(actor={roster.Actor})";
            case NativeRaidCoopProtocol.RosterStatus.IncompatibleActor:
                return $"incompatible-capability(actor={roster.Actor}, peer={DescribeCapability(roster.Capability)})";
        }
        if (admission == null || !IsCurrentMaster(admission)) return "room-closure-unverified";
        if (admission.Confirmed) return null;
        return admission.Sent ? "room-closure-echo-timeout" : "room-closure-request-not-sent";
    }

    private static string DescribeCapability(object value)
    {
        if (value is string token && token.Length == NativeRaidCoopProtocol.Id.Length + 66 &&
            token.StartsWith(NativeRaidCoopProtocol.Id + "/", StringComparison.Ordinal) &&
            token[NativeRaidCoopProtocol.Id.Length + 33] == '/' &&
            Guid.TryParseExact(token.Substring(NativeRaidCoopProtocol.Id.Length + 1, 32), "N", out var map) &&
            Guid.TryParseExact(token.Substring(NativeRaidCoopProtocol.Id.Length + 34, 32), "N", out var runtime))
            return $"{NativeRaidCoopProtocol.Id}/{map:N}/{runtime:N}";
        return "unrecognized";
    }

    internal void RecordSelection(bool coop)
    {
        selectedRoom = coop ? PhotonNetwork.CurrentRoom : null;
        selectedMaster = coop ? PhotonNetwork.MasterClient.ActorNumber : 0;
    }

    internal bool CanSpawn()
    {
        var room = PhotonNetwork.CurrentRoom;
        return room != null && ReferenceEquals(room, selectedRoom) && PhotonNetwork.MasterClient?.ActorNumber == selectedMaster &&
            !room.IsOffline && !room.IsOpen && !LeavingRoom && admission is { Confirmed: true } &&
            IsCurrentMaster(admission) && CheckRoster(room, minimum: 1).Status == NativeRaidCoopProtocol.RosterStatus.Ready;
    }

    private static int MinimumActors(Room room, bool preferCoop)
    {
        // Stock hides every lobby during launch. The original lobby mode distinguishes private hosts.
        var game = GameManager.instance;
        bool privateLobby = game && LobbyType(game) == GameManager.LobbyTypes.Private && !PhotonNetwork.OfflineMode;
        return NativeRaidCoopProtocol.MinimumActors(preferCoop, privateLobby, room.IsVisible);
    }

    private static (NativeRaidCoopProtocol.RosterStatus Status, int Actor, object Capability) CheckRoster(Room room, int minimum) =>
        NativeRaidCoopProtocol.CheckRoster(Capability, room.Players.Values.Select(player =>
            (player.ActorNumber, !player.IsInactive, player.IsLocal ? Capability :
                player.CustomProperties.TryGetValue(CapabilityKey, out var advertised) ? advertised : null)), minimum);

    internal void ForgetAdmission() => ClearRoom();

    internal bool WaitForRoomClose(RunManager run, Action start)
    {
        var room = PhotonNetwork.CurrentRoom;
        if (room == null || room.IsOffline || room.IsOpen || !PhotonNetwork.IsMasterClient || LeavingRoom)
            return false;
        bool confirmed = admission is { Confirmed: true } && IsCurrentMaster(admission);
        if (!NativeRaidCoopProtocol.NeedsSettlement(CheckRoster(room, MinimumActors(room, PreferCoop?.Value ?? false)).Status, confirmed))
            return false;

        if (!confirmed) admission = new Admission(room, PhotonNetwork.MasterClient.ActorNumber);
        var attempt = admission;
        pendingStart = attempt;
        StartCoroutine(StartAfterRoomClose(attempt, run, run.levelCurrent, start));
        return true;
    }

    private IEnumerator StartAfterRoomClose(Admission attempt, RunManager run, Level source, Action start)
    {
        const double timeout = 5;
        const double retryInterval = 0.25;
        double deadline = Time.realtimeSinceStartupAsDouble + timeout;
        double retryAt = 0;
        while (CanResumeLaunch(attempt, run, source) && Time.realtimeSinceStartupAsDouble < deadline &&
            NativeRaidCoopProtocol.NeedsSettlement(CheckRoster(attempt.Room, MinimumActors(attempt.Room, PreferCoop?.Value ?? false)).Status,
                attempt.Confirmed && !attempt.Room.IsOpen))
        {
            double now = Time.realtimeSinceStartupAsDouble;
            if (!attempt.Room.IsOpen && !attempt.Sent && !attempt.Confirmed && now >= retryAt)
            {
                // Stock requested the close first. CAS checks it on the server and makes this nonce
                // update non-optimistic, including rooms that disable BroadcastPropertiesChangeToAll.
                attempt.Sent = attempt.Room.SetCustomProperties(
                    new PhotonProperties { { AdmissionKey, attempt.Nonce } },
                    new PhotonProperties { { GamePropertyKey.IsOpen, false } });
                retryAt = now + retryInterval;
            }
            yield return null;
        }

        if (!ReferenceEquals(pendingStart, attempt)) yield break;
        pendingStart = null;
        if (!CanResumeLaunch(attempt, run, source)) yield break;
        DispatchingStart = true;
        try { start(); }
        finally { DispatchingStart = false; }
    }

    private bool CanResumeLaunch(Admission attempt, RunManager run, Level source) =>
        run && RunManager.instance == run && run.levelCurrent == source &&
        ReferenceEquals(admission, attempt) && IsCurrentMaster(attempt) && !LeavingRoom;

    private static bool IsCurrentMaster(Admission attempt) => ReferenceEquals(attempt.Room, PhotonNetwork.CurrentRoom) &&
        PhotonNetwork.IsMasterClient && PhotonNetwork.MasterClient?.ActorNumber == attempt.Master;

    internal void Publish(bool ready)
    {
        var local = PhotonNetwork.LocalPlayer;
        if (local != null && !local.SetCustomProperties(new PhotonProperties { { CapabilityKey, ready ? Capability : null } }))
            NativeRaidFeature.MapDiagnostics?.LogInfo($"[Contour4 Map] Could not publish co-op capability for actor={local.ActorNumber}; {LocalBuild}.");
    }

    public override void OnJoinedRoom() => Publish(true);
    public override void OnPlayerEnteredRoom(Player _) => Publish(true);
    public override void OnLeftRoom() => ClearRoom();
    public override void OnMasterClientSwitched(Player _) => ClearRoom();

    public override void OnRoomPropertiesUpdate(PhotonProperties changed)
    {
        if (admission == null || !IsCurrentMaster(admission)) return;
        if (changed.TryGetValue(GamePropertyKey.IsOpen, out var isOpen) && isOpen is true)
        {
            // An earlier open echo can precede the close during a launch. Acknowledged
            // admission, however, cannot be carried across any observed reopening.
            if (admission.Confirmed)
            {
                admission.Confirmed = false;
                if (!ReferenceEquals(pendingStart, admission)) ClearRoom();
            }
            return;
        }
        if (ReferenceEquals(pendingStart, admission) && admission.Sent && !admission.Room.IsOpen &&
            changed.TryGetValue(AdmissionKey, out var value) && value is string nonce && nonce == admission.Nonce)
            admission.Confirmed = true;
    }

    private void ClearRoom()
    {
        pendingStart = null;
        admission = null;
        RecordSelection(coop: false);
    }
}
