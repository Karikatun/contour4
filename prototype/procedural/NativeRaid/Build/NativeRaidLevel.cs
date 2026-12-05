using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Contour4.NativeRaid.Runtime;
using Photon.Pun;
using REPOLib.Modules;
using REPOLib.Objects.Sdk;
using UnityEngine;
using Unity.AI.Navigation;

namespace Contour4.NativeRaid;

internal static class NativeRaidLevel
{
    internal const string StarterName = "Contour4 Truck Apron";
    // The Player stores the shared, game-owned truck and machine inside level resources.
    // Only these two assemblies are copied. The containing room is never instantiated.
    private const string EquipmentResource = "Level/Arctic/Start Room/Start Room - Arctic - Garage";

    private static GameObject Equipment
    {
        get
        {
            var asset = Resources.Load<GameObject>(EquipmentResource);
            if (!asset) throw new InvalidOperationException($"Game equipment resource is missing: {EquipmentResource}.");
            return asset;
        }
    }

    internal static ExtractionPoint Machine => Equipment.GetComponentsInChildren<ExtractionPoint>(true).Single();

    internal static Level Register(string name, string title, bool procedural, Transform templates, GameObject entry)
    {
        var level = ScriptableObject.CreateInstance<Level>();
        level.name = name;
        level.status = Level.Status.Finalized;
        level.NarrativeName = title;
        level.ModuleAmount = 1;
        level.PassageMaxAmount = 0;
        level.HasEnemies = procedural;
        level.FogColor = new Color(.075f, .022f, 0);
        level.AmbientColor = new Color(.048f, .081f, .330f);
        level.FogEndDistance = procedural ? 26 : 24;
        level.LoadingGraphic01 = new PrefabRef<Sprite>();
        level.LoadingGraphic02 = new PrefabRef<Sprite>();
        level.LoadingGraphic03 = new PrefabRef<Sprite>();
        level.ConnectObject = new PrefabRef();
        level.BlockObject = new PrefabRef();
        // REPOLib reserves the generic pool for additions from mods. The stock entries live in themed presets.
        level.ValuablePresets = new List<LevelValuables>
        {
            ValuablePresets.AllValuablePresets["Valuables - Arctic"],
            ValuablePresets.GenericValuablePreset
        };
        level.AmbiencePresets = new List<LevelAmbience>
        {
            Resources.FindObjectsOfTypeAll<LevelAmbience>().Single(asset => asset.name == "Level Ambience - Arctic")
        };
        level.MusicPreset = Resources.FindObjectsOfTypeAll<LevelMusicAsset>()
            .Single(asset => asset.name == "Level Music - Arctic");

        var content = ScriptableObject.CreateInstance<LevelContent>();
        AccessTools.Field(typeof(LevelContent), "_level").SetValue(content, level);
        content.StartRooms.Add(Starter(templates));
        content.ModulesNormal1.Add(entry);
        Levels.RegisterLevel(content);
        if (!Levels.RegisteredLevels.Contains(level) || level.StartRooms.Count != 1)
            throw new InvalidOperationException($"REPOLib could not register {name} and its truck apron.");
        return level;
    }

    private static GameObject Starter(Transform templates)
    {
        var root = RaidAssembly.Child(templates, StarterName);
        root.gameObject.AddComponent<PhotonView>();
        root.gameObject.AddComponent<StartRoom>();
        var module = root.gameObject.AddComponent<Module>();
        module.type = Module.Type.StartRoom;
        module.status = Module.Status.Finalized;

        var truck = UnityEngine.Object.Instantiate(Equipment.transform.Find("Truck Run"), root, false);
        truck.name = "Truck Run";
        var machine = UnityEngine.Object.Instantiate(Machine, root, false);
        machine.name = "Extraction Point";
        machine.transform.SetLocalPositionAndRotation(new Vector3(-5, 0, -7.5f), Quaternion.identity);

        var floors = RaidAssembly.Child(root, "Floors");
        foreach (float x in new[] { -5f, 0f, 5f })
            foreach (float z in new[] { -7.5f, -2.5f })
            {
                var node = RaidAssembly.Child(floors, "Apron floor");
                // Stock map tiles are drawn from a corner. Use the same transform for the physical floor.
                node.SetLocalPositionAndRotation(new Vector3(x + 2.5f, 0, z + 2.5f), Quaternion.Euler(0, 180f, 0));
                node.gameObject.AddComponent<DirtFinderMapFloor>().Type = DirtFinderMapFloor.FloorType.Floor_1x1;
                var walkable = node.gameObject.AddComponent<NavMeshModifier>();
                walkable.overrideArea = true;
                walkable.area = 0;
                node.gameObject.AddComponent<MaterialSurface>().Type = Materials.Type.Metal;
                var tile = node.gameObject.AddComponent<BoxCollider>();
                tile.center = new Vector3(2.5f, -.05f, 2.5f);
                tile.size = new Vector3(5, .1f, 5);
            }

        var zone = RaidAssembly.Child(root, "Apron volume");
        var trigger = zone.gameObject.AddComponent<BoxCollider>();
        trigger.center = new Vector3(0, 2, -5);
        trigger.size = new Vector3(15, 4, 10);
        trigger.isTrigger = true;
        var volume = zone.gameObject.AddComponent<RoomVolume>();
        var door = Point("Station entrance", 0, -2.5f);
        door.ModuleConnect = true;
        var lane = Point("Truck approach", 0, -6.8f);
        Join(door, lane);
        Join(door, Point("Quota approach", -5, -2.5f));
        Join(door, Point("Apron service side", 4.75f, -3.5f));
        var truckPoints = truck.GetComponentsInChildren<LevelPoint>(true)
            .OrderByDescending(p => root.InverseTransformPoint(p.transform.position).z).ToArray();
        if (truckPoints.Length != 2 || !truckPoints.Any(p => p.Truck))
            throw new InvalidOperationException("Game truck path points changed.");
        foreach (var point in truckPoints)
            point.ConnectedPoints = new List<LevelPoint>();
        Join(lane, truckPoints[0]);
        Join(truckPoints[0], truckPoints[1]);
        return root.gameObject;

        LevelPoint Point(string label, float x, float z)
        {
            var node = RaidAssembly.Child(root, label);
            node.localPosition = new Vector3(x, 0, z);
            var point = node.gameObject.AddComponent<LevelPoint>();
            point.Room = volume;
            point.ConnectedPoints = new List<LevelPoint>();
            return point;
        }
    }

    private static void Join(LevelPoint a, LevelPoint b)
    {
        a.ConnectedPoints.Add(b);
        b.ConnectedPoints.Add(a);
    }
}
