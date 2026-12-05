using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using Contour4.NativeRaid.Runtime;
using Contour4.Procedural.Navigation;
using ExitGames.Client.Photon;
using HarmonyLib;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine;
using NativeNavigation = Contour4.NativeRaid.Runtime.RaidNavigation;
using Navigation = Contour4.Procedural.Navigation.RaidNavigation;

namespace Contour4.NativeRaid.Enemies;

internal static class CoopPortalPursuit
{
    private const int FreshPoseMilliseconds = 750;
    private const float PoseTolerance = .75f;
    private const byte EnemyCrossingEvent = 176;
    private const string EnemyCrossingProtocol = "Contour4.EnemyPortal.1";
    private static readonly AccessTools.FieldRef<PlayerAvatar, Vector3> ClientPosition =
        AccessTools.FieldRefAccess<PlayerAvatar, Vector3>("clientPosition");
    private static readonly AccessTools.FieldRef<PlayerAvatar, bool> Tumbling =
        AccessTools.FieldRefAccess<PlayerAvatar, bool>("isTumbling");
    private static readonly Dictionary<PlayerAvatar, RemotePose> RemotePoses = new();
    private static readonly AccessTools.FieldRef<Enemy, PhotonTransformView> EnemyBodyStream =
        AccessTools.FieldRefAccess<Enemy, PhotonTransformView>("photonTransformView");
    private static readonly AccessTools.FieldRef<Enemy, Vector3> EnemyPosition =
        AccessTools.FieldRefAccess<Enemy, Vector3>("PositionTarget");
    private static readonly AccessTools.FieldRef<Enemy, float> EnemyDistance =
        AccessTools.FieldRefAccess<Enemy, float>("PositionDistance");
    private static readonly AccessTools.FieldRef<PhotonTransformView, ushort> SentRevision =
        AccessTools.FieldRefAccess<PhotonTransformView, ushort>("teleportRevision");
    private static readonly AccessTools.FieldRef<PhotonTransformView, ushort> ReceivedRevision =
        AccessTools.FieldRefAccess<PhotonTransformView, ushort>("receivedTeleportRevision");
    private static readonly EnemyCrossings Crossings = new();

    internal static void Install(Harmony harmony)
    {
        var serialize = AccessTools.DeclaredMethod(typeof(PlayerAvatar), nameof(PlayerAvatar.OnPhotonSerializeView));
        harmony.Patch(serialize, transpiler: new HarmonyMethod(typeof(CoopPortalPursuit), nameof(ObserveAcceptedPosition)));
        var enemySerialize = AccessTools.DeclaredMethod(typeof(Enemy), nameof(Enemy.OnPhotonSerializeView));
        harmony.Patch(enemySerialize, prefix: new HarmonyMethod(typeof(CoopPortalPursuit), nameof(ObserveEnemyPosition)));
        Crossings.Subscribe(PhotonNetwork.AddCallbackTarget);
    }

    internal static void Clear()
    {
        RemotePoses.Clear();
        Crossings.Clear();
    }

    internal static void Uninstall()
    {
        Crossings.Unsubscribe(PhotonNetwork.RemoveCallbackTarget);
        Clear();
    }

    internal static bool IsAuthoritativeRaid(RaidNavigationContext raid) => GameManager.instance &&
        (SemiFunc.IsMultiplayer() ? IsHostRaid(raid) : IsReadyRaid(raid, coop: false));

    internal static bool IsHostRaid(RaidNavigationContext raid) =>
        SemiFunc.IsMultiplayer() && PhotonNetwork.InRoom && PhotonNetwork.IsMasterClient && IsReadyRaid(raid, coop: true);

    private static bool IsReadyRaid(RaidNavigationContext raid, bool coop)
    {
        var generator = LevelGenerator.Instance;
        return raid != null && raid.Navigation && raid.Navigation.Ready && GameManager.instance &&
            generator && NativeRaidFeature.IsActiveRaidLevel(generator.Level) &&
            SemiFunc.LevelGenDone() && GameDirector.instance && GameDirector.instance.currentState == GameDirector.gameState.Main &&
            raid.Navigation.TryGetComponent<RaidAssembly>(out var assembly) && assembly.Context == raid &&
            assembly.Plan.IsCoop == coop;
    }

    internal static bool TryFeet(RaidNavigationContext raid, PlayerAvatar avatar, out Vector3 feet)
    {
        feet = default;
        if (!CoopMotion.CanUseAvatar(avatar) || Tumbling(avatar))
            return false;
        var controller = PlayerController.instance;
        if (!SemiFunc.IsMultiplayer())
        {
            if (!controller || controller.playerAvatarScript != avatar || !controller.rb || controller.rb.isKinematic)
                return false;
            feet = controller.rb.position;
            return RaidGeometry.Finite(feet);
        }
        var view = avatar.photonView;
        var owner = view ? view.Owner : null;
        if (owner == null || owner.IsInactive || view.ViewID <= 0 || PhotonView.Find(view.ViewID) != view)
            return false;

        if (owner.IsLocal)
        {
            if (!CoopMotion.IsLocalPlayer(controller, avatar) || controller.rb.isKinematic)
                return false;
            feet = controller.rb.position;
            return RaidGeometry.Finite(feet);
        }

        feet = avatar.transform.position;
        if (!RemotePoses.TryGetValue(avatar, out var pose) || pose.Raid != raid || pose.View != view ||
            pose.Owner != owner || !FreshPose(PhotonNetwork.ServerTimestamp, pose.Stamp) ||
            !RaidGeometry.Finite(feet) || (feet - pose.Feet).sqrMagnitude > PoseTolerance * PoseTolerance)
            return false;
        // Replicated rendering interpolates across the edge for a few frames.
        // Use the accepted stock feet to choose the side of a gravity seam.
        if (raid.TryGetFloor(pose.Feet, out var accepted) &&
            (!raid.TryGetFloor(feet, out var displayed) || accepted != displayed)) feet = pose.Feet;
        return true;
    }

    private static bool FreshPose(int now, int sent)
    {
        int age = unchecked(now - sent);
        return age >= 0 && age <= FreshPoseMilliseconds;
    }

    // 0.5.4 has one write to clientPosition in the accepted read branch. The
    // native sender, packet shape and reader checks already ran at this point.
    private static IEnumerable<CodeInstruction> ObserveAcceptedPosition(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var position = AccessTools.Field(typeof(PlayerAvatar), "clientPosition");
        int index = code.FindIndex(instruction => instruction.StoresField(position));
        if (index < 0 || code.FindLastIndex(instruction => instruction.StoresField(position)) != index)
            throw new InvalidOperationException("Unexpected stock PlayerAvatar position receive shape.");
        code.InsertRange(index + 1, new[]
        {
            new CodeInstruction(OpCodes.Ldarg_0),
            new CodeInstruction(OpCodes.Ldarg_2),
            new CodeInstruction(OpCodes.Call, AccessTools.DeclaredMethod(typeof(CoopPortalPursuit), nameof(RecordPosition)))
        });
        return code;
    }

    private static void RecordPosition(PlayerAvatar avatar, PhotonMessageInfo info)
    {
        var raid = NativeNavigation.Current;
        var view = avatar.photonView;
        if (view && view.Owner == info.Sender)
            RecordRemotePose(raid, avatar, view, ClientPosition(avatar), info.SentServerTimestamp);
    }

    // Called only after the verified portal arrival has updated the stock avatar pose.
    internal static void RecordPortalArrival(RaidNavigationContext raid, PlayerAvatar avatar, Vector3 feet, int stamp) =>
        RecordRemotePose(raid, avatar, avatar.photonView, feet, stamp);

    private static void RecordRemotePose(RaidNavigationContext raid, PlayerAvatar avatar, PhotonView view, Vector3 feet, int stamp)
    {
        if (!IsHostRaid(raid) || !view || view.ViewID <= 0 || PhotonView.Find(view.ViewID) != view ||
            view.Owner is not { IsLocal: false, IsInactive: false } owner ||
            !FreshPose(PhotonNetwork.ServerTimestamp, stamp) || !RaidGeometry.Finite(feet))
            return;
        if (RemotePoses.TryGetValue(avatar, out var previous) && previous.Raid == raid && previous.View == view &&
            previous.Owner == owner && unchecked(stamp - previous.Stamp) <= 0)
            return;
        RemotePoses[avatar] = new RemotePose(raid, view, owner, stamp, feet);
    }

    internal static void PublishEnemyCrossing(RaidNavigationContext raid, Enemy enemy, Rigidbody body,
        Navigation.Edge edge, Pose pose)
    {
        if (!IsHostRaid(raid) || !TryEntry(raid, out var entry) || !enemy.photonView ||
            !EnemyBodyStream(enemy) || EnemyBodyStream(enemy).transform != body.transform)
            return;
        var portal = FindWalkingPortal(raid, edge);
        if (portal == null) return;

        var stream = EnemyBodyStream(enemy);
        stream.Teleport(body.position, body.rotation);
        PhotonNetwork.RaiseEvent(EnemyCrossingEvent, new object[] { EnemyCrossingProtocol, entry.ViewID, raid.Seed,
            enemy.photonView.ViewID, portal.Id, PhotonNetwork.ServerTimestamp, pose.position, pose.rotation,
            body.position, body.rotation, (int)SentRevision(stream) },
            new RaiseEventOptions { Receivers = ReceiverGroup.Others }, SendOptions.SendReliable);
    }

    internal static NativeRaidPortal FindWalkingPortal(RaidNavigationContext raid, Navigation.Edge edge) =>
        raid.Portals.FirstOrDefault(door => door.Door && door.EntryFloor == edge.From && door.ExitFloor == edge.To &&
            (door.Entrance.position - edge.Entry.Frame.position).sqrMagnitude < .000001f &&
            (door.Exit.position - edge.Exit.Frame.position).sqrMagnitude < .000001f);

    private static bool ObserveEnemyPosition(Enemy __instance, PhotonStream __0, PhotonMessageInfo __1)
    {
        var raid = NativeNavigation.Current;
        if (__0.IsWriting || raid == null || !PhotonNetwork.InRoom || PhotonNetwork.IsMasterClient ||
            __1.Sender == null || __1.Sender != PhotonNetwork.MasterClient ||
            !TryEntry(raid, out var entry) || !__instance || __instance.gameObject.scene != entry.gameObject.scene)
            return true;
        return Crossings.AcceptStock(raid, entry, __instance, __1.SentServerTimestamp);
    }

    private static bool TryEntry(RaidNavigationContext raid, out PhotonView entry)
    {
        entry = null;
        return raid.Navigation && raid.Navigation.Ready &&
            raid.Navigation.TryGetComponent<RaidAssembly>(out var assembly) && assembly.Context == raid &&
            assembly.Plan.IsCoop && assembly.TryGetComponent(out entry) && entry.isActiveAndEnabled &&
            entry.ViewID > 0 && PhotonView.Find(entry.ViewID) == entry;
    }

    private static bool NearArrival(NativeRaidPortal portal, Vector3 feet, float depthTolerance)
    {
        Vector3 local = portal.Exit.InverseTransformPoint(feet);
        return Mathf.Abs(local.z - portal.DoorCrossingDepth) <= depthTolerance &&
            Mathf.Abs(local.x) < portal.HalfWidth && Mathf.Abs(local.y + portal.HalfHeight) < .24f;
    }

    private sealed class EnemyCrossings : IOnEventCallback
    {
        private Room room;
        private RaidNavigationContext raid;
        private PhotonView entry;
        private int master;
        private bool subscribed;
        private readonly Dictionary<Enemy, Replica> replicas = new();

        internal void Subscribe(Action<object> add)
        {
            if (subscribed) return;
            add(this);
            subscribed = true;
        }

        internal void Unsubscribe(Action<object> remove)
        {
            if (!subscribed) return;
            remove(this);
            subscribed = false;
        }

        internal void Clear()
        {
            room = null;
            raid = null;
            entry = null;
            master = 0;
            replicas.Clear();
        }

        private void Bind(RaidNavigationContext context, PhotonView view)
        {
            int currentMaster = PhotonNetwork.MasterClient.ActorNumber;
            if (raid == context && entry == view && room == PhotonNetwork.CurrentRoom && master == currentMaster) return;
            Clear();
            room = PhotonNetwork.CurrentRoom;
            raid = context;
            entry = view;
            master = currentMaster;
        }

        internal bool AcceptStock(RaidNavigationContext context, PhotonView view, Enemy enemy, int stamp)
        {
            Bind(context, view);
            if (!replicas.TryGetValue(enemy, out var replica))
            {
                if (replicas.Count >= 256) return true;
                replicas.Add(enemy, replica = new Replica());
            }
            return replica.AcceptStock(stamp);
        }

        public void OnEvent(EventData packet)
        {
            var context = NativeNavigation.Current;
            if (packet.Code != EnemyCrossingEvent || context == null ||
                !PhotonNetwork.InRoom || PhotonNetwork.IsMasterClient || PhotonNetwork.MasterClient?.ActorNumber != packet.Sender ||
                NativeRaidCoopSession.LeavingRoom || !IsReadyRaid(context, coop: true) || !TryEntry(context, out var view) ||
                packet.CustomData is not object[] { Length: 11 } data ||
                data[0] is not string protocol || protocol != EnemyCrossingProtocol ||
                data[1] is not int entryId || entryId != view.ViewID || data[2] is not int seed || seed != context.Seed ||
                data[3] is not int enemyId || enemyId <= 0 || data[4] is not string portalId ||
                data[5] is not int stamp || unchecked(PhotonNetwork.ServerTimestamp - stamp) is < -250 or > 1500 ||
                data[6] is not Vector3 feet || data[7] is not Quaternion rootRotation ||
                data[8] is not Vector3 bodyPosition || data[9] is not Quaternion bodyRotation ||
                data[10] is not int revision || revision is < 0 or > ushort.MaxValue ||
                !RaidGeometry.Valid(new Pose(feet, rootRotation)) || !RaidGeometry.Valid(new Pose(bodyPosition, bodyRotation)) ||
                (bodyPosition - feet).sqrMagnitude > 4f * 4f)
                return;

            var enemyView = PhotonView.Find(enemyId);
            if (!enemyView || enemyView.Controller != PhotonNetwork.MasterClient ||
                !enemyView.TryGetComponent<Enemy>(out var enemy) || enemy.photonView != enemyView ||
                !NativeRaidEnemyGravity.IsReplica(raid: context, enemy))
                return;
            var portal = context.Portals.FirstOrDefault(candidate => candidate.Id == portalId);
            if (portal is not { Door: true } || !portal.Exit || !NearArrival(portal, feet, .035f) ||
                Vector3.Dot(rootRotation * Vector3.up, portal.ExitFloor.Up) < .999f) return;

            Bind(context, view);
            if (!replicas.TryGetValue(enemy, out var state))
            {
                if (replicas.Count >= 256) return;
                replicas.Add(enemy, state = new Replica());
            }
            if (!state.AcceptCrossing(stamp, out bool hasLaterStock)) return;

            // An unreliable stock update may already contain a more recent root pose.
            // Do not rewind it or let a late source-side packet interpolate through the map.
            if (hasLaterStock)
            {
                Vector3 latest = EnemyPosition(enemy);
                if (!RaidGeometry.Finite(latest) || !NearArrival(portal, latest, 2f) &&
                    (!context.TryGetFloor(latest, out var floor) || floor != portal.ExitFloor)) return;
                feet = latest;
            }
            enemy.transform.SetPositionAndRotation(feet, rootRotation);
            EnemyPosition(enemy) = feet;
            EnemyDistance(enemy) = 0f;

            var stream = EnemyBodyStream(enemy);
            if (stream && unchecked((short)(revision - ReceivedRevision(stream))) > 0)
            {
                stream.Teleport(bodyPosition, bodyRotation);
                ReceivedRevision(stream) = (ushort)revision;
            }
        }

        private sealed class Replica
        {
            private int? stockAt, crossedAt;

            internal bool AcceptStock(int stamp)
            {
                if (crossedAt is int crossed && unchecked(stamp - crossed) <= 0 ||
                    stockAt is int stock && unchecked(stamp - stock) <= 0) return false;
                stockAt = stamp;
                return true;
            }

            internal bool AcceptCrossing(int stamp, out bool hasLaterStock)
            {
                hasLaterStock = false;
                if (crossedAt is int crossed && unchecked(stamp - crossed) <= 0) return false;
                crossedAt = stamp;
                hasLaterStock = stockAt is int stock && unchecked(stock - stamp) > 0;
                return true;
            }
        }
    }

    private readonly struct RemotePose(RaidNavigationContext raid, PhotonView view, Player owner, int stamp, Vector3 feet)
    {
        internal readonly RaidNavigationContext Raid = raid;
        internal readonly PhotonView View = view;
        internal readonly Player Owner = owner;
        internal readonly int Stamp = stamp;
        internal readonly Vector3 Feet = feet;
    }
}
