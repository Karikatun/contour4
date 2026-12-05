using System;
using System.Linq;
using Contour4.NativeRaid.Runtime;
using HarmonyLib;
using Photon.Pun;
using REPOLib.Modules;
using UnityEngine;

namespace Contour4.NativeRaid;

internal static class NativeRaidExtraction
{
    private const string MachineName = "Contour-4 native extraction point";
    private const string NetworkPath = "Contour4/Procedural/ExtractionPoint";
    private static readonly AccessTools.FieldRef<ExtractionPoint, Transform> Ramp =
        AccessTools.FieldRefAccess<ExtractionPoint, Transform>("ramp");
    private static readonly AccessTools.FieldRef<ExtractionPoint, Transform> Platform =
        AccessTools.FieldRefAccess<ExtractionPoint, Transform>("platform");
    private static readonly AccessTools.FieldRef<ExtractionPoint, Transform> Tube =
        AccessTools.FieldRefAccess<ExtractionPoint, Transform>("extractionTube");

    internal static void Register(Transform inactiveTemplates)
    {
        if (inactiveTemplates.gameObject.activeInHierarchy)
            throw new ArgumentException("The extraction template parent must be inactive.", nameof(inactiveTemplates));
        var source = NativeRaidLevel.Machine;
        if (!source.GetComponent<PhotonView>())
            throw new InvalidOperationException("The stock extraction point is missing its native PhotonView.");
        var template = UnityEngine.Object.Instantiate(source.gameObject, inactiveTemplates, false);
        template.name = MachineName;
        template.AddComponent<NativeRaidNetworkExtraction>();
        template.SetActive(true);
        var reference = NetworkPrefabs.RegisterNetworkPrefab(NetworkPath, template);
        if (reference == null || !reference.IsValid())
            throw new InvalidOperationException("REPOLib could not register the Contour-4 extraction point.");
    }

    internal static void Place(RaidAssembly raid)
    {
        if (raid.Plan.QuotaCount == 0) return;
        bool networked = GameManager.Multiplayer();
        if (networked)
            foreach (var room in raid.Rooms.Where(room => room.Plan.Module.Id == RaidQuotaRotaryRoom.Id))
                NativeRaidQuotaRotary.Install(raid, room);
        if (!SemiFunc.IsMasterClientOrSingleplayer()) return;
        var source = NativeRaidLevel.Machine;
        var ramp = Ramp(source);
        var platform = Platform(source);
        var tube = Tube(source);
        if (!ramp || !platform || !tube || !ramp.IsChildOf(source.transform) ||
            !platform.IsChildOf(source.transform) || !tube.IsChildOf(source.transform))
            throw new InvalidOperationException("The stock extraction point is missing its native ramp, platform or tube.");

        // The ramp's immediate parent is rotated relative to the stock machine root.
        var loadingDirection = Vector3.ProjectOnPlane(source.transform.InverseTransformDirection(ramp.forward), Vector3.up);
        var rampOffset = source.transform.InverseTransformVector(ramp.position - platform.position);
        if (Vector3.Dot(loadingDirection, rampOffset) <= .01f)
            throw new InvalidOperationException("The stock extraction ramp axis does not point towards its loading approach.");

        foreach (var room in raid.Rooms)
        {
            if (!room.Plan.Module.Landmarks.TryGetValue(RaidExtraction.Machine, out var position)) continue;
            var approach = RaidExtraction.LoadingRoute(room.Plan.Module).Knots.Last();
            Vector3 localPosition = RaidPlan.Vector(position);
            Quaternion localRotation = RaidExtraction.FaceLoading(approach, loadingDirection);
            if (networked)
            {
                var machineObject = PhotonNetwork.InstantiateRoomObject(NetworkPath, room.Root.TransformPoint(localPosition),
                    room.Root.rotation * localRotation);
                if (!machineObject || !machineObject.TryGetComponent(out PhotonView view) || view.ViewID == 0 ||
                    !view.IsRoomView)
                    throw new InvalidOperationException($"Could not spawn the stock network extraction in room {room.Plan.Index}.");
                continue;
            }

            var machine = UnityEngine.Object.Instantiate(source, room.Root);
            machine.transform.SetLocalPositionAndRotation(localPosition, localRotation);
            machine.name = MachineName;
            if (room.Plan.Module.Id == RaidQuotaRotaryRoom.Id)
                NativeRaidQuotaRotary.Install(raid, room);
        }
    }
}

internal sealed class NativeRaidNetworkExtraction : MonoBehaviour, IPunInstantiateMagicCallback
{
    public void OnPhotonInstantiate(PhotonMessageInfo info)
    {
        // The stock extraction RPCs address this PhotonView directly. Keep the room object
        // under the same scene root whose colliders are collected by the stock generator.
        var generator = LevelGenerator.Instance;
        if (generator && generator.LevelParent)
            transform.SetParent(generator.LevelParent.transform, true);
    }
}
