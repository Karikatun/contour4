using System.Collections.Generic;
using Contour4.NativeRaid.Runtime;
using HarmonyLib;
using UnityEngine;

namespace Contour4.NativeRaid;

internal sealed class CoopMotion(CoopPortalCargo cargo)
{
    private static readonly AccessTools.FieldRef<PlayerAvatar, bool> Dead =
        AccessTools.FieldRefAccess<PlayerAvatar, bool>("deadSet");
    private static readonly AccessTools.FieldRef<PlayerAvatar, bool> Local =
        AccessTools.FieldRefAccess<PlayerAvatar, bool>("isLocal");

    internal static bool IsLocalPlayer(PlayerController controller, PlayerAvatar avatar)
    {
        if (!controller || !controller.rb || !CanUseAvatar(avatar) || controller.playerAvatarScript != avatar)
            return false;
        var view = avatar.photonView;
        return Local(avatar) && view && view.IsMine && view.Owner?.IsLocal == true;
    }

    internal static bool IsLivingAvatar(PlayerAvatar avatar) => avatar && !Dead(avatar);

    internal static bool CanUseAvatar(PlayerAvatar avatar) => IsLivingAvatar(avatar) && avatar.isActiveAndEnabled;

    internal static bool AllowsPortal(NativeRaidPortal portal) => portal is { IsFloorAlignedDoor: true };

    internal static IReadOnlyDictionary<Transform, Collider> BlockCargo(IReadOnlyList<NativeRaidPortal> portals)
    {
        var stops = new Dictionary<Transform, Collider>(portals.Count);
        int layer = LayerMask.NameToLayer("Ignore Raycast");
        int stopped = LayerMask.GetMask("PhysGrabObject", "PhysGrabObjectCart", "PhysGrabObjectHinge", "CartWheels", "Enemy");
        // The stop holds bodies at the portal until the master has a valid transfer.
        foreach (var portal in portals)
        {
            var node = RaidAssembly.Child(portal.Entrance, "Co-op portal cargo stop");
            node.gameObject.layer = layer;
            var stop = node.gameObject.AddComponent<BoxCollider>();
            stop.size = new Vector3(portal.HalfWidth * 2f, portal.HalfHeight * 2f, PortalCargoDoor.StopThickness);
            stop.center = new Vector3(0f, 0f, portal.DoorCrossingDepth + PortalCargoDoor.StopThickness / 2f);
            stop.includeLayers = stopped;
            stop.excludeLayers = ~stopped;
            stop.layerOverridePriority = 10;
            var contact = node.gameObject.AddComponent<CoopPortalStopContact>();
            contact.Register(portal.Entrance, portal.DoorCrossingDepth);
            stops.Add(portal.Entrance, stop);
        }
        return stops;
    }

    internal void CancelHeldCrossing() => cargo.ResetLocal();

    internal bool TryTakeArrival(PlayerController controller, out NativeRaidPortal portal) =>
        cargo.TryTakeArrival(controller, out portal);

    private static bool CanCross(PlayerController controller, PlayerAvatar avatar) =>
        IsLocalPlayer(controller, avatar) && controller.CollisionGrounded && !controller.CollisionGrounded.physRiding;

    internal bool TryCross(PlayerController controller, PlayerAvatar avatar, NativeRaidPortal portal, Vector3 previousFeet)
    {
        if (CanCross(controller, avatar)) return cargo.TryCrossPlayer(controller, avatar, portal, previousFeet);
        if (IsLocalPlayer(controller, avatar))
            cargo.ReportPlayerRejection(controller, avatar, portal, previousFeet,
                controller.CollisionGrounded ? "native physics ride" : "native grounding probe unavailable");
        return false;
    }

    internal bool CanPreviewDoor(PlayerController controller, PlayerAvatar avatar, NativeRaidPortal portal,
        Vector3 previousFeet, Vector3 feet) =>
        CanCross(controller, avatar) && cargo.CanPreviewPlayerDoor(controller, avatar, portal, previousFeet, feet);
}
