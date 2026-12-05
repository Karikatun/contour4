using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using Contour4.NativeRaid;
using Contour4.NativeRaid.Runtime;
using HarmonyLib;
using UnityEngine;

namespace SpaceJourney
{
    internal sealed partial class ProceduralRaidMap : MonoBehaviour
    {
        private static ProceduralRaidMap active;
        private static readonly int ColorProperty = Shader.PropertyToID("_Color");
        private static readonly int EmissionColorProperty = Shader.PropertyToID("_EmissionColor");
        private static readonly FieldInfo MapFloorObject = AccessTools.Field(typeof(DirtFinderMapFloor), "MapObject");
        private static readonly FieldInfo ExtractionState = AccessTools.Field(typeof(ExtractionPoint), "currentState");
        private static readonly FieldInfo ExtractionInactive = AccessTools.Field(typeof(ExtractionPoint), "mapInactive");
        private static readonly FieldInfo ExtractionActive = AccessTools.Field(typeof(ExtractionPoint), "mapActive");
        private static readonly FieldInfo ExtractionUsed = AccessTools.Field(typeof(ExtractionPoint), "mapUsed");
        private readonly Dictionary<RaidMapPlan.FloorView, GameObject> roomGraphics = new();
        private readonly Dictionary<RaidMapPlan.FloorView, GameObject> fogGraphics = new();
        private readonly List<Mesh> ownedMapMeshes = new();
        private readonly Dictionary<Renderer, bool> coveredValuables = new();
        private readonly Dictionary<RaidMapPlan.Link, GameObject> corridorGraphics = new();
        private readonly Dictionary<RaidMapPlan.Link, GameObject> otherStoryPassages = new();
        private readonly Dictionary<RaidMapPlan.Link, (MutedPassage A, MutedPassage B)> linkFogGraphics = new();
        private readonly Dictionary<RaidMapPlan.Link, (Approach A, Approach B)> approachGraphics = new();
        private readonly Dictionary<RaidMapPlan.Link, (GameObject[] Bars, GameObject[] Signs)> sillGraphics = new();
        private readonly List<(RaidMapPlan.FloorView Floor, GameObject Glyph)> transitionGraphics = new();
        private float nextSillScan;
        private readonly Dictionary<RaidMapPlan.Door, GameObject> portalGraphics = new();
        private readonly Dictionary<RaidMapPlan.FloorView, BoxCollider[]> roomVolumes = new();
        private readonly Dictionary<Renderer, (RaidMapPlan.FloorView Floor, bool ForceOff)> stockRoomGraphics = new();
        private readonly Dictionary<DirtFinderMapFloor, MapObject> boundExtractionGlyphs = new();
        private float nextExtractionScan;
        private RaidAssembly raid;
        private RaidMapPlan plan;
        private Transform raidRoot;
        private LevelGenerator generator;
        private GameObject levelParent;
        private Level level;
        private Matrix4x4 originalRootToWorld;
        private Bounds? stockBounds;
        private Map native;
        private Transform playerSource;
        private Transform stockPlayerSource;
        private Transform markerSource;
        private RaidQuotaRotaryCabin rotaryCabin;
        private RaidMapPlan.Link rotaryPassage;
        private (GameObject Near, GameObject Far) cabinLane;
        private bool ready;
        private bool setupFailed;
        private bool havePlayerPose;
        private bool playerAboard;

        // The map stays in its original coordinates while physical gravity can rebase the raid.
        private Matrix4x4 WorldToPlan => originalRootToWorld * raidRoot.worldToLocalMatrix;

        internal static void Attach(RaidAssembly raid)
        {
            var map = raid.gameObject.AddComponent<ProceduralRaidMap>();
            map.raid = raid;
            map.raidRoot = raid.transform.root;
            map.originalRootToWorld = map.raidRoot.localToWorldMatrix;
            map.generator = LevelGenerator.Instance;
            map.levelParent = map.generator.LevelParent;
            map.level = raid.Plan.IsCoop && !map.generator.Level ? NativeRaidFeature.CurrentRunLevel : map.generator.Level;
            Transform start = map.levelParent.GetComponentInChildren<StartRoom>()?.transform;
            map.stockBounds = StartBounds(start);
            map.plan = RaidMapPlan.Create(raid.Plan, map.stockBounds,
                preparedRooms: raid.Rooms.Where(room => room.Prepared).Select(room => room.Plan));
            if (raid.Plan.IsCoop)
            {
                map.rotaryPassage = map.plan.Links.FirstOrDefault(link => link.Rotary);
                if (map.rotaryPassage != null)
                    map.rotaryCabin = raid.GetComponentInChildren<RaidQuotaRotaryCabin>(true);
            }
            map.BindRoomVolumes();
            map.BindHatchApproaches();
            map.native = Map.Instance;
            map.playerSource = RaidAssembly.Child(map.transform, "Stock map player source");
            map.markerSource = RaidAssembly.Child(map.transform, "Stock map marker source");
            if (active && active != map)
            {
                active.UnregisterDiscovery();
                active.ReleaseGraphics();
            }
            active = map;
            map.BindDiscovery();
        }

        internal static void AttachRing(RaidAssembly raid, RingRuntime ring, RaidPlan.End parentDock)
        {
            var map = raid.GetComponent<ProceduralRaidMap>();
            map.plan = RaidMapPlan.Create(raid.Plan, map.stockBounds, ring, parentDock, map.WorldToPlan,
                raid.Rooms.Where(room => room.Prepared).Select(room => room.Plan));
            map.BindRoomVolumes(ring);
            map.BindHatchApproaches();
        }

        private void BindRoomVolumes(RingRuntime ring = null)
        {
            roomVolumes.Clear();
            foreach (var floor in plan.Floors)
            {
                if (floor == plan.Stock) continue;
                if (floor.Owner != null)
                {
                    var room = raid.Room(floor.Owner);
                    Transform volumes = room.Root.Find("Room volume");
                    if (!volumes) continue;
                    if (room.QuotaBridge != null)
                        roomVolumes.Add(floor, room.RolledMapVolumeColliders(floor.Floor.Id));
                    else if (!room.Prepared)
                        roomVolumes.Add(floor, volumes.GetComponents<BoxCollider>());
                    else
                        roomVolumes.Add(floor, room.Floors.Where(surface => surface.FloorId == floor.Floor.Id)
                            .Select(surface => volumes.Find(surface.FloorId + " " + surface.IslandId))
                            .Where(node => node && node.GetComponent<RoomVolume>())
                            .SelectMany(node => node.GetComponents<BoxCollider>()).ToArray());
                }
                else if (ring)
                {
                    var room = ring.Rooms.Single(node => node.name == floor.Floor.Id);
                    var volume = RingRuntime.Marker(room, room.name + "__RoomVolume");
                    roomVolumes.Add(floor, volume.GetComponents<BoxCollider>());
                }
            }
        }

        private void BindHatchApproaches()
        {
            Matrix4x4 frame = WorldToPlan;
            foreach (var door in plan.Doors)
            {
                var end = door.End;
                if (!door.Portal || !end.Interior || end.Floor.Owner == null) continue;
                // The placed pad is already validated against the hatch's owning deck.
                Transform pad = raid.Room(end.Floor.Owner).Root.Find(end.DockId + " portal landing pad");
                if (pad)
                    door.HatchApproach = new Pose(frame.MultiplyPoint3x4(pad.position), frame.rotation * pad.rotation);
            }
        }

        private bool RoomOwns(RaidMapPlan.FloorView floor, Vector3 position)
        {
            if (floor.Owner != null && floor.Floor.Id == RaidQuotaBridgeRoom.Ground &&
                raid.Room(floor.Owner).QuotaBridge is { } bridge && bridge.TryBridgeUp(position, out _))
                return true;
            if (!roomVolumes.TryGetValue(floor, out var volumes)) return false;
            foreach (var volume in volumes)
            {
                if (!volume || !volume.enabled || !volume.isTrigger || !volume.gameObject.activeInHierarchy) continue;
                Vector3 local = volume.transform.InverseTransformPoint(position) - volume.center;
                Vector3 half = volume.size / 2;
                if (Mathf.Abs(local.x) <= half.x && Mathf.Abs(local.y) <= half.y && Mathf.Abs(local.z) <= half.z)
                    return true;
            }
            return false;
        }

        private static Bounds? StartBounds(Transform start)
        {
            if (!start) return null;
            var module = start.GetComponentInParent<global::Module>();
            var floors = (module ? module.transform : start).GetComponentsInChildren<DirtFinderMapFloor>(true);
            if (floors.Length == 0) return null;
            var bounds = new Bounds(floors[0].transform.position, Vector3.zero);
            foreach (var floor in floors) bounds.Encapsulate(floor.transform.position);
            bounds.Expand(new Vector3(3f, 0f, 3f));
            return bounds;
        }

        private bool CurrentRaid => raid && generator && generator == LevelGenerator.Instance &&
            levelParent && generator.LevelParent == levelParent && generator.Level == level &&
            raid.transform.IsChildOf(levelParent.transform);

        private static ProceduralRaidMap For(Map map)
        {
            if (!map || !active || !active.isActiveAndEnabled || !active.CurrentRaid || map != Map.Instance) return null;
            if (!active.native) active.native = map;
            return active.native == map ? active : null;
        }

        private void LateUpdate()
        {
            if (!CurrentRaid || active != this || native && native != Map.Instance)
            {
                ReleaseGraphics();
                return;
            }
            if (setupFailed) return;
            if (!native) native = Map.Instance;
            if (!native || !native.OverLayerParent || !native.LayerPrefab) return;
            if (!ready)
            {
                try
                {
                    BuildGraphics();
                    ready = true;
                    if (NativeRaidFeature.MapDiagnostics is { } diagnostics)
                    {
                        diagnostics.LogInfo($"[Contour4 Map] Tab layout: seed={raid.Plan.Seed}, " +
                            $"floors={roomGraphics.Count}, corridors={corridorGraphics.Count}, " +
                            $"transitionEntrances={transitionGraphics.Count}, portalEntrances={portalGraphics.Count}.");
                        if (raid.Plan.CoopOpeningReport != null)
                            diagnostics.LogInfo($"[Contour4 Map] seed={raid.Plan.Seed}, {raid.Plan.CoopOpeningReport}.");
                    }
                }
                catch (Exception error)
                {
                    setupFailed = true;
                    ReleaseGraphics();
                    Debug.LogError("[Contour4 Map] Could not add generated geometry to the native map: " + error);
                    return;
                }
            }

            // Photon objects can arrive before or after the local map, including inactive glyphs.
            if (Time.unscaledTime >= nextExtractionScan)
            {
                nextExtractionScan = Time.unscaledTime + 1f;
                foreach (var source in boundExtractionGlyphs.Keys.Where(source => !source).ToArray())
                    boundExtractionGlyphs.Remove(source);
                foreach (var renderer in stockRoomGraphics.Keys.Where(renderer => !renderer).ToArray())
                    stockRoomGraphics.Remove(renderer);
                foreach (var machine in levelParent.GetComponentsInChildren<NativeRaidNetworkExtraction>(true))
                    foreach (var floor in machine.GetComponentsInChildren<DirtFinderMapFloor>(true))
                        BindExtractionGlyph(floor);
            }

            var player = PlayerController.instance;
            if (player) UpdatePlayer(player.transform);
            PublishDiscoveries();
        }

        private bool UpdatePlayer(Transform player)
        {
            var controller = NativeMapPlayer.PlayingController(generator);
            if (!controller)
            {
                playerAboard = false;
                return false;
            }
            if (player != controller.transform) return false;
            if (Project(player, true, playerSource, out _))
            {
                havePlayerPose = true;
                // Keep the camera and the player glyph on the same unfolded heading.
                if (native.playerTransformSource == player)
                {
                    stockPlayerSource = player;
                    native.playerTransformSource = playerSource;
                }
            }
            RefreshVisibility();
            return havePlayerPose;
        }

        private void RefreshVisibility()
        {
            bool open = native.Active;
            foreach (var room in roomGraphics)
                Reveal(room.Value, open && room.Key.Revealed && (!raid.Plan.IsCoop || FloorInDisplayedLayer(room.Key)));
            foreach (var fog in fogGraphics)
                Reveal(fog.Value, open && !fog.Key.Revealed && (!raid.Plan.IsCoop || FloorInDisplayedLayer(fog.Key)));
            foreach (var portal in portalGraphics)
                Reveal(portal.Value, open && portal.Key.Revealed);
            foreach (var transition in transitionGraphics)
                Reveal(transition.Glyph, open && transition.Floor.Revealed && FloorInDisplayedLayer(transition.Floor));
            if (rotaryCabin)
            {
                var (near, far) = RotaryEnds;
                Reveal(cabinLane.Near, open && near.Floor.Revealed && FloorInDisplayedLayer(near.Floor));
                Reveal(cabinLane.Far, open && far.Floor.Revealed && FloorInDisplayedLayer(far.Floor));
            }
            foreach (var corridor in corridorGraphics)
            {
                var link = corridor.Key;
                bool full = link.Visited || link.A.Floor.Revealed && link.B.Floor.Revealed;
                bool split = otherStoryPassages.TryGetValue(link, out var second);
                bool displayA = !raid.Plan.IsCoop || InDisplayedLayer(corridor.Value);
                bool displayB = split && InDisplayedLayer(second);
                Reveal(corridor.Value, open && full && displayA);
                if (second) Reveal(second, open && full && displayB);
                var ends = approachGraphics[link];
                bool showA = open && !full && displayA && link.A.Floor.Revealed;
                bool showB = open && !full && (split ? displayB : displayA) && link.B.Floor.Revealed;
                float progressA = split ? Mathf.Min(1f, link.ExploredFromA * 2f) : link.ExploredFromA;
                float progressB = split ? Mathf.Min(1f, link.ExploredFromB * 2f) : link.ExploredFromB;
                ends.A.Show(showA, progressA);
                ends.B.Show(showB, progressB);
                float trimA = showA ? ends.A.VisibleLength(progressA) : 0f;
                float trimB = showB ? ends.B.VisibleLength(progressB) : 0f;
                var muted = linkFogGraphics[link];
                if (raid.Plan.IsCoop)
                    muted.A.Show(open && !full && displayA, trimA, split ? 0f : trimB);
                else
                    muted.A.Show(open && !(full && InDisplayedLayer(corridor.Value, 1)),
                        InDisplayedLayer(ends.A.Root, 1) ? trimA : 0f, InDisplayedLayer(ends.B.Root, 1) ? trimB : 0f);
                muted.B?.Show(open && !full && displayB, trimB, 0f);
            }
            if (!open) nextSillScan = 0;
            if (open && Time.unscaledTime >= nextSillScan)
            {
                nextSillScan = Time.unscaledTime + .25f;
                foreach (var sill in sillGraphics)
                {
                    bool clear = RaidMapPlan.ClearSill(sill.Key, SillClear);
                    foreach (var bar in sill.Value.Bars) Reveal(bar, !clear);
                    foreach (var sign in sill.Value.Signs) Reveal(sign, clear);
                }
            }
            foreach (var graphic in stockRoomGraphics)
                if (graphic.Key)
                    graphic.Key.forceRenderingOff = NativeMapGlyphPolicy.Hidden(graphic.Value.ForceOff, open,
                        graphic.Value.Floor.Revealed && (!raid.Plan.IsCoop || FloorInDisplayedLayer(graphic.Value.Floor)));
        }

        private bool InDisplayedLayer(GameObject group, int distance = 0) =>
            Mathf.Abs(group.transform.parent.GetComponent<MapLayer>().layer - native.PlayerLayer) <= distance;

        private bool FloorInDisplayedLayer(RaidMapPlan.FloorView floor) => LayerDifference(floor) == 0;

        private int LayerDifference(RaidMapPlan.FloorView floor) =>
            Mathf.Abs(native.GetLayerParent(ReferenceHeight(floor)).layer - native.PlayerLayer);

        private static void Reveal(GameObject group, bool revealed)
        {
            if (group && group.activeSelf != revealed) group.SetActive(revealed);
        }

        private bool Project(Transform source, bool visit, Transform proxy, out RaidMapPlan.FloorView floor)
        {
            var frame = WorldToPlan;
            Vector3 world = frame.MultiplyPoint3x4(source.position);
            Vector3 forward = frame.MultiplyVector(source.forward);
            bool aboard = TryProjectCabin(source.position, source.forward, out floor, out var flat, out var heading);
            if (visit) playerAboard = aboard;
            bool projected = aboard || (visit
                ? plan.ProjectPlayer(world, forward, candidate => RoomOwns(candidate, source.position), out floor, out flat, out heading)
                : plan.Project(world, forward, false, out floor, out flat, out heading));
            if (!projected) return false;

            var direction = plan.NativeVector(heading);
            if (direction.sqrMagnitude < .0001f)
                direction = Vector3.ProjectOnPlane(proxy.forward, Vector3.up);
            if (direction.sqrMagnitude < .0001f) direction = Vector3.forward;
            Vector3 position = plan.NativePoint(flat);
            // A stock truck marker keeps its original floor position. The other stories are
            // separated by the native layer height so the normal under/over-layer shading applies.
            position.y = floor == plan.Stock ? world.y : ReferenceHeight(floor);
            proxy.SetPositionAndRotation(position, Quaternion.LookRotation(direction, Vector3.up));
            return true;
        }

        private (RaidMapPlan.End Near, RaidMapPlan.End Far) RotaryEnds => rotaryPassage.A.Floor.Floor.Id == RaidQuotaRotaryRoom.LoadingFloor
            ? (rotaryPassage.B, rotaryPassage.A) : (rotaryPassage.A, rotaryPassage.B);

        private bool TryProjectCabin(Vector3 position, Vector3 forward, out RaidMapPlan.FloorView floor,
            out Vector2 point, out Vector2 heading)
        {
            floor = null;
            point = heading = default;
            if (!rotaryCabin || !rotaryCabin.ContainsCabin(position)) return false;

            var (near, far) = RotaryEnds;
            floor = rotaryCabin.AtFar ? far.Floor : near.Floor;
            var axle = rotaryCabin.DockFrame(false).forward;
            rotaryCabin.TryCabinOrDockUp(position, out var up);
            var right = Vector3.Cross(up, axle).normalized;
            var offset = position - rotaryCabin.Rotor.position;
            Vector2 first = near.Floor.Flat(near.Edge);
            Vector2 last = far.Floor.Flat(far.Edge);
            Vector2 axis = (last - first).normalized;
            Vector2 across = new Vector2(-axis.y, axis.x);
            float travel = (Vector3.Dot(offset, axle) + RaidQuotaRotaryRoom.DockHalfLength) / (2f * RaidQuotaRotaryRoom.DockHalfLength);
            point = Vector2.Lerp(first, last, travel) + across * Vector3.Dot(offset, right);
            heading = axis * Vector3.Dot(forward, axle) + across * Vector3.Dot(forward, right);
            return true;
        }

        private float ReferenceHeight(RaidMapPlan.FloorView floor) =>
            plan.Stock.Room.position.y - native.GetLayerPosition(floor.Story).y / native.Scale;

        private Transform Group(string name, RaidMapPlan.FloorView floor)
        {
            float height = ReferenceHeight(floor);
            MapLayer layer = native.GetLayerParent(height);
            var group = RaidAssembly.Child(layer.transform, name);
            group.localPosition = new Vector3(0, height * native.Scale + native.GetLayerPosition(layer.layer).y, 0);
            group.gameObject.SetActive(false);
            return group;
        }

        private void BuildGraphics()
        {
            foreach (var floor in plan.Floors)
            {
                if (floor == plan.Stock) continue;
                BuildFog(floor);
                Transform group = Group("Contour-4 " + floor.Floor.Id, floor);
                roomGraphics.Add(floor, group.gameObject);
                if (floor == plan.Entrance || raid.Plan.IsCoop && floor.Slabs.Length == 0)
                {
                    var points = floor.Outline.Select(point =>
                    {
                        Vector3 position = plan.NativePoint(point) * native.Scale;
                        return new Vector3(position.x, 0, position.z);
                    }).ToArray();
                    DrawMapMesh(native.FloorObject1x1, group, "Floor footprint", points, floor.CoverTriangles(out _), 0);
                }
                else
                    foreach (Rect tile in floor.Slabs.Length == 0 ? new[] { BoundsOf(floor.Local) } : floor.Slabs)
                        Tile(group, floor.Flat(tile.min), floor.Flat(tile.min + Vector2.up) - floor.Flat(tile.min),
                            tile.width, tile.height);
                foreach (var route in floor.SurfaceRoutes)
                for (int i = 1; i < route.Length; i++)
                {
                    Vector2 start = floor.Flat(route[i - 1]);
                    Vector2 along = floor.Flat(route[i]) - start;
                    const float width = 1f;
                    Vector2 side = new Vector2(along.y, -along.x).normalized;
                    Tile(group, start - side * (width / 2), along, width, along.magnitude);
                }
                var openings = plan.Doors.Where(door => door.End.Floor == floor).ToArray();
                for (int i = 0; i < floor.Local.Length; i++)
                    Wall(group, floor, floor.Local[i], floor.Local[(i + 1) % floor.Local.Length], openings);
                foreach (var door in openings.Where(door => door.Portal))
                    portalGraphics.Add(door, DrawPortalMouth(group, door));
            }

            foreach (var link in plan.Links)
            {
                bool changesStory = link.A.Floor.Story != link.B.Floor.Story;
                bool changesGravity = Vector3.Dot(RaidMapPlan.WorldUp(link.A), RaidMapPlan.WorldUp(link.B)) < .999f;
                if (link == rotaryPassage && rotaryCabin)
                {
                    var (near, far) = RotaryEnds;
                    AddTransition(near, far, "Contour-4 rotary dock");
                    AddTransition(far, near, "Contour-4 rotary dock");
                    cabinLane = (DrawCabinLane(near, far), DrawCabinLane(far, near));
                    continue;
                }
                if (link.SharedSill)
                {
                    if (raid.Plan.IsCoop)
                    {
                        var bars = new[] { BuildBlockingBar(link.A), BuildBlockingBar(link.B) };
                        var signs = changesStory || changesGravity ?
                            new[] { MarkSharedExit(link.A, link.B), MarkSharedExit(link.B, link.A) } :
                            Array.Empty<GameObject>();
                        sillGraphics.Add(link, (bars, signs));
                    }
                    else if (changesStory || changesGravity)
                    {
                        AddTransition(link.A, link.B);
                        AddTransition(link.B, link.A);
                    }
                    continue;
                }
                if (link.Stairs || link.Bridge || changesStory || changesGravity)
                {
                    // The local entrance can be shown as soon as its room is mapped.
                    // The passage itself still follows the normal exploration rules.
                    AddTransition(link.A, link.B);
                    AddTransition(link.B, link.A);
                }
                Vector2[] path = plan.Corridor(link).ToArray();
                bool splitStories = raid.Plan.IsCoop && changesStory;
                var (pathA, pathB) = splitStories ? SplitPassage(path) : (path, path.Reverse().ToArray());
                linkFogGraphics.Add(link, (BuildMutedPassage(link, pathA), splitStories ? BuildMutedPassage(link, pathB) : null));
                float width = link.DisplayWidth;
                corridorGraphics.Add(link, DrawPassage(link.A.Floor, pathA));
                if (splitStories)
                    otherStoryPassages.Add(link, DrawPassage(link.B.Floor, pathB));
                approachGraphics.Add(link, (BuildApproach(link.A.Floor, pathA, width),
                    BuildApproach(link.B.Floor, pathB, width)));

                GameObject DrawPassage(RaidMapPlan.FloorView floor, Vector2[] path)
                {
                    Transform group = Group("Contour-4 " + (link.Stairs ? "stairs" : "passage"), floor);
                    for (int i = 1; i < path.Length; i++)
                    {
                        var from = path[i - 1];
                        var direction = path[i] - from;
                        if (direction.sqrMagnitude < .0001f) continue;
                        var side = new Vector2(direction.y, -direction.x).normalized;
                        Tile(group, from - side * (width / 2), direction, width, direction.magnitude);
                        // Cover the joint between the two map strips without crossing the room boundaries.
                        if (i < path.Length - 1)
                            Tile(group, path[i] - Vector2.one * (width / 2), Vector2.up, width, width);
                    }
                    return group.gameObject;
                }

                void AddTransition(RaidMapPlan.End here, RaidMapPlan.End there, string name = "Contour-4 floor transition")
                {
                    var glyph = MarkSharedExit(here, there, name);
                    if (glyph) transitionGraphics.Add((here.Floor, glyph));
                }

                GameObject MarkSharedExit(RaidMapPlan.End here, RaidMapPlan.End there, string name = "Contour-4 floor transition")
                {
                    if (!roomGraphics.TryGetValue(here.Floor, out var room)) return null;
                    var edge = here.Floor.Flat(here.Edge);
                    var along = edge - here.Floor.Flat(here.Edge - here.Outward);
                    float width = link == rotaryPassage ? here.Width : link.DisplayWidth;
                    return DrawStoryExit(room.transform, edge, along, width, width, here.Floor, there.Floor, name);
                }

                GameObject BuildBlockingBar(RaidMapPlan.End end)
                {
                    if (!roomGraphics.TryGetValue(end.Floor, out var room)) return null;
                    var extent = end.Across * (end.Width / 2f);
                    var bar = WallStrip(room.transform, end.Floor.Flat(end.Edge - extent), end.Floor.Flat(end.Edge + extent));
                    bar.name = "Contour-4 blocked sill";
                    Reveal(bar, false);
                    return bar;
                }
            }

        }

        private static (Vector2[] A, Vector2[] B) SplitPassage(Vector2[] path)
        {
            float middle = 0f;
            for (int i = 1; i < path.Length; i++) middle += Vector2.Distance(path[i - 1], path[i]) / 2f;
            float distance = 0f;
            for (int i = 1; i < path.Length; i++)
            {
                float span = Vector2.Distance(path[i - 1], path[i]);
                if (span < .0001f) continue;
                if (distance + span >= middle)
                {
                    Vector2 cut = Vector2.Lerp(path[i - 1], path[i], (middle - distance) / span);
                    var first = path.Take(i).Append(cut).ToArray();
                    int next = (path[i] - cut).sqrMagnitude < .000001f ? i + 1 : i;
                    return (first, path.Skip(next).Reverse().Append(cut).ToArray());
                }
                distance += span;
            }
            return (path, path.Reverse().ToArray());
        }

        private GameObject DrawStoryExit(Transform group, Vector2 end, Vector2 along, float width, float length,
            RaidMapPlan.FloorView from, RaidMapPlan.FloorView to, string name = "Contour-4 floor transition")
        {
            if (!native.StairsShortObject || length < .01f) return null;
            // Keep the stock stair symbol inside the mapped entrance. Equal
            // stories use the direction of travel into the passage.
            float size = Mathf.Min(1.8f, Mathf.Min(width, length) * .8f);
            Vector2 direction = along.normalized;
            Vector2 middle = end - direction * (size * .5f);
            var glyph = Glyph(native.StairsShortObject, group, middle,
                to.Story >= from.Story ? direction : -direction, Vector3.one * (size * native.Scale / .5f));
            glyph.name = name;
            return glyph;
        }

        private GameObject DrawCabinLane(RaidMapPlan.End here, RaidMapPlan.End there)
        {
            Transform group = Group("Contour-4 rotary passage", here.Floor);
            Vector2 from = here.Floor.Flat(here.Edge);
            Vector2 to = (from + there.Floor.Flat(there.Edge)) * .5f;
            Vector2 direction = to - from;
            Vector2 axis = direction.normalized;
            Vector2 side = new Vector2(axis.y, -axis.x) * RaidQuotaRotaryRoom.DeckHalfWidth;
            Tile(group, from - side, direction, RaidQuotaRotaryRoom.DeckHalfWidth * 2f, direction.magnitude);
            WallStrip(group, from - side, to - side);
            WallStrip(group, from + side, to + side);
            return group.gameObject;
        }

        private void BuildFog(RaidMapPlan.FloorView floor)
        {
            int[] triangles = floor.CoverTriangles(out Vector2 center);
            Transform group = RaidAssembly.Child(native.OverLayerParent, "Contour-4 unexplored " + floor.Floor.Id);
            group.gameObject.SetActive(false);
            fogGraphics.Add(floor, group.gameObject);
            Vector3 mapCenter = plan.NativePoint(center) * native.Scale;
            group.localPosition = new Vector3(mapCenter.x, 0, mapCenter.z);

            // Native cover and outline have top faces at these depths on OverLayerParent.
            // A native outline starts .025 map units outside each rectangular side.
            const float width = .025f;
            var points = floor.Outline.Select(p => plan.NativeVector(p - center) * native.Scale).ToArray();
            DrawMapMesh(native.RoomVolume, group, "Unexplored fill", points, triangles, .11f);
            var outline = new Vector3[points.Length * 2];
            var strip = new int[points.Length * 6];
            bool upward = Vector3.Cross(points[triangles[1]] - points[triangles[0]],
                points[triangles[2]] - points[triangles[0]]).y > 0;
            for (int i = 0; i < points.Length; i++)
            {
                int previous = (i + points.Length - 1) % points.Length;
                int next = (i + 1) % points.Length;
                Vector3 before = Vector3.Cross(Vector3.up, (points[i] - points[previous]).normalized);
                Vector3 after = Vector3.Cross(Vector3.up, (points[next] - points[i]).normalized);
                Vector3 corner = Vector3.ClampMagnitude((before + after) /
                    Mathf.Max(.25f, 1f + Vector3.Dot(before, after)), 2.5f);
                if (upward) corner = -corner;
                outline[i * 2] = points[i];
                outline[i * 2 + 1] = points[i] + corner * width;
                int index = i * 6;
                strip[index] = i * 2;
                strip[index + 1] = next * 2;
                strip[index + 2] = i * 2 + 1;
                strip[index + 3] = i * 2 + 1;
                strip[index + 4] = next * 2;
                strip[index + 5] = next * 2 + 1;
            }
            DrawMapMesh(native.RoomVolumeOutline, group, "Unexplored outline", outline, strip, .105f);
            var question = Instantiate(native.ModulePrefab, group);
            question.name = "Unexplored question";
            question.transform.localPosition = Vector3.zero;
        }

        private void DrawMapMesh(GameObject prefab, Transform group, string name, Vector3[] vertices,
            int[] triangles, float height)
        {
            CreateMapMesh(prefab, group, name, height, out var mesh);
            // The stock map camera views these planes from above; discard dependent plan winding.
            var indices = (int[])triangles.Clone();
            for (int i = 0; i < indices.Length; i += 3)
                if (Vector3.Cross(vertices[indices[i + 1]] - vertices[indices[i]],
                    vertices[indices[i + 2]] - vertices[indices[i]]).y < 0)
                    (indices[i + 1], indices[i + 2]) = (indices[i + 2], indices[i + 1]);
            mesh.vertices = vertices;
            mesh.triangles = indices;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
        }

        private MeshRenderer CreateMapMesh(GameObject prefab, Transform group, string name, float height, out Mesh mesh)
        {
            var template = prefab.GetComponentInChildren<MeshRenderer>(true);
            Transform node = RaidAssembly.Child(group, name);
            node.gameObject.layer = template.gameObject.layer;
            node.localPosition = Vector3.up * height;
            mesh = new Mesh { name = name };
            ownedMapMeshes.Add(mesh);
            node.gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = node.gameObject.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = template.sharedMaterial;
            renderer.shadowCastingMode = template.shadowCastingMode;
            renderer.receiveShadows = template.receiveShadows;
            renderer.sortingLayerID = template.sortingLayerID;
            renderer.sortingOrder = template.sortingOrder;
            return renderer;
        }

        private MutedPassage BuildMutedPassage(RaidMapPlan.Link link, Vector2[] path)
        {
            var group = RaidAssembly.Child(native.OverLayerParent,
                link.Stairs ? "Contour-4 unexplored stairs" : "Contour-4 unexplored passage");
            group.gameObject.SetActive(false);
            var renderer = CreateMapMesh(native.FloorObject1x1, group, "Unexplored connector", .10f, out var mesh);
            var dim = new MaterialPropertyBlock();
            dim.SetColor(ColorProperty, Muted(renderer.sharedMaterial.GetColor(ColorProperty)));
            dim.SetColor(EmissionColorProperty, Muted(renderer.sharedMaterial.GetColor(EmissionColorProperty)));
            renderer.SetPropertyBlock(dim);
            mesh.MarkDynamic();
            float width = raid.Plan.IsCoop ? link.DisplayWidth : 1f;
            return new MutedPassage(group.gameObject, mesh, plan, path, native.Scale, width);

            static Color Muted(Color color) => new Color(color.r * .62f, color.g * .62f, color.b * .62f, color.a);
        }

        private sealed class MutedPassage
        {
            internal readonly GameObject Root;
            private readonly Mesh mesh;
            private readonly (Vector3 Left, Vector3 Right, float Distance)[] stations;
            private readonly List<Vector3> vertices = new();
            private readonly List<int> triangles = new();
            private float begin = -1f, finish = -1f;

            internal MutedPassage(GameObject root, Mesh mesh, RaidMapPlan plan, Vector2[] path, float scale, float width)
            {
                Root = root;
                this.mesh = mesh;
                var route = new List<Vector2>();
                foreach (Vector2 point in path)
                    if (route.Count == 0 || Vector2.Distance(route[route.Count - 1], point) >= .01f)
                        route.Add(point);
                stations = new (Vector3, Vector3, float)[route.Count];
                if (route.Count < 2) return;
                var points = route.Select(point =>
                {
                    Vector3 projected = plan.NativePoint(point) * scale;
                    return new Vector3(projected.x, 0, projected.z);
                }).ToArray();
                float distance = 0f;
                for (int i = 0; i < points.Length; i++)
                {
                    Vector3 before = points[i] - points[Mathf.Max(0, i - 1)];
                    Vector3 after = points[Mathf.Min(points.Length - 1, i + 1)] - points[i];
                    Vector3 a = Vector3.Cross(Vector3.up, (i == 0 ? after : before).normalized);
                    Vector3 b = Vector3.Cross(Vector3.up, (i == points.Length - 1 ? before : after).normalized);
                    Vector3 side = Vector3.ClampMagnitude((a + b) / Mathf.Max(.25f, 1f + Vector3.Dot(a, b)), 1.4f) *
                        (width * .5f * scale);
                    if (i > 0) distance += Vector2.Distance(route[i - 1], route[i]);
                    stations[i] = (points[i] - side, points[i] + side, distance);
                }
            }

            internal void Show(bool visible, float trimA, float trimB)
            {
                float end = stations.Length < 2 ? 0 : stations[stations.Length - 1].Distance - trimB;
                bool show = visible && end - trimA > .001f;
                Reveal(Root, show);
                if (!show || Mathf.Abs(begin - trimA) < .001f && Mathf.Abs(finish - end) < .001f) return;
                begin = trimA;
                finish = end;
                vertices.Clear();
                triangles.Clear();
                for (int i = 1; i < stations.Length; i++)
                {
                    var from = stations[i - 1];
                    var to = stations[i];
                    if (to.Distance <= begin || from.Distance >= finish) continue;
                    float span = to.Distance - from.Distance;
                    if (vertices.Count == 0)
                        AddPair(Mathf.Clamp01((begin - from.Distance) / span));
                    int first = vertices.Count - 2;
                    AddPair(Mathf.Clamp01((finish - from.Distance) / span));
                    triangles.Add(first);
                    triangles.Add(first + 2);
                    triangles.Add(first + 1);
                    triangles.Add(first + 1);
                    triangles.Add(first + 2);
                    triangles.Add(first + 3);

                    void AddPair(float t)
                    {
                        vertices.Add(Vector3.Lerp(from.Left, to.Left, t));
                        vertices.Add(Vector3.Lerp(from.Right, to.Right, t));
                    }
                }
                mesh.Clear();
                mesh.SetVertices(vertices);
                mesh.SetTriangles(triangles, 0);
                mesh.RecalculateNormals();
                mesh.RecalculateBounds();
            }
        }

        private sealed class Approach
        {
            internal readonly GameObject Root;
            internal readonly List<(GameObject Tile, GameObject Joint, float Start, float Length, Vector3 Scale)> Strips = new();
            internal float Length;

            internal Approach(GameObject root) => Root = root;

            internal float VisibleLength(float explored) =>
                Mathf.Min(Length * .9f, Mathf.Max(1.3f, explored * Length));

            internal void Show(bool visible, float explored)
            {
                Reveal(Root, visible);
                if (!visible) return;
                float distance = VisibleLength(explored);
                foreach (var strip in Strips)
                {
                    float portion = Mathf.Clamp01((distance - strip.Start) / strip.Length);
                    Reveal(strip.Tile, portion > 0f);
                    Reveal(strip.Joint, portion == 1f);
                    if (portion > 0f)
                        strip.Tile.transform.localScale = new Vector3(strip.Scale.x, strip.Scale.y, strip.Scale.z * portion);
                }
            }
        }

        private Approach BuildApproach(RaidMapPlan.FloorView floor, Vector2[] path, float width)
        {
            Transform group = Group("Contour-4 approach", floor);
            var approach = new Approach(group.gameObject);
            for (int i = 1; i < path.Length; i++)
            {
                Vector2 from = path[i - 1];
                Vector2 direction = path[i] - from;
                float length = direction.magnitude;
                if (length < .01f) continue;
                Vector2 side = new Vector2(direction.y, -direction.x) / length;
                var tile = Tile(group, from - side * (width / 2), direction, width, length);
                GameObject joint = i < path.Length - 1
                    ? Tile(group, path[i] - Vector2.one * (width / 2), Vector2.up, width, width) : null;
                approach.Strips.Add((tile, joint, approach.Length, length, tile.transform.localScale));
                approach.Length += length;
            }
            return approach;
        }

        private static Rect BoundsOf(IReadOnlyList<Vector2> polygon)
        {
            var min = polygon[0];
            var max = polygon[0];
            foreach (var point in polygon)
            {
                min = Vector2.Min(min, point);
                max = Vector2.Max(max, point);
            }
            return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        }

        private GameObject Tile(Transform group, Vector2 corner, Vector2 along, float width, float length)
        {
            // The native 1×1 tile has its corner at the root and is .50 units wide.
            float toTile = native.Scale / .50f;
            return Glyph(native.FloorObject1x1, group, corner, along, new Vector3(width * toTile, 1, length * toTile));
        }

        private void Wall(Transform group, RaidMapPlan.FloorView floor, Vector2 a, Vector2 b, RaidMapPlan.Door[] openings)
        {
            Vector2 direction = (b - a).normalized;
            float length = Vector2.Distance(a, b);
            // The landing for an internal stair can meet the edge without a door model.
            var cutouts = openings.Where(door => !door.End.Interior).Select(door => door.End)
                .Concat(plan.Links.Where(link => link.Stairs || link == rotaryPassage).Select(link => link.A.Floor == floor ? link.A : link.B)
                    .Where(end => end.Floor == floor))
                .Where(end => Mathf.Abs(Vector2.Dot(new Vector2(-direction.y, direction.x), end.Edge - a)) < .09f &&
                    Mathf.Abs(Vector2.Dot(direction, end.Outward.normalized)) < .65f)
                .Select(end => (Center: Vector2.Dot(end.Edge - a, direction), Half: end.Width / 2))
                .Where(cut => cut.Center > -.08f && cut.Center <= length + .08f)
                .OrderBy(cut => cut.Center);
            float drawn = 0f;
            foreach (var cut in cutouts)
            {
                Segment(drawn, Mathf.Clamp(cut.Center - cut.Half, 0, length));
                drawn = Mathf.Max(drawn, Mathf.Clamp(cut.Center + cut.Half, 0, length));
            }
            Segment(drawn, length);

            void Segment(float low, float high)
            {
                if (high - low < .04f) return;
                WallStrip(group, floor.Flat(a + direction * low), floor.Flat(a + direction * high));
            }
        }

        private GameObject DrawPortalMouth(Transform group, RaidMapPlan.Door door)
        {
            var (from, to) = door.PortalStroke();
            // The native door model has two marks. Use a single native wall strip across the aperture.
            var glyph = WallStrip(group, from, to);
            glyph.name = "Portal opening";
            var color = new MaterialPropertyBlock();
            color.SetColor(ColorProperty, door.Color);
            color.SetColor(EmissionColorProperty, door.Color);
            foreach (var mesh in glyph.GetComponentsInChildren<Renderer>(true))
                mesh.SetPropertyBlock(color);
            glyph.SetActive(false);
            return glyph;
        }

        private GameObject WallStrip(Transform group, Vector2 from, Vector2 to)
        {
            Vector2 along = to - from;
            Vector2 normal = new Vector2(-along.y, along.x).normalized;
            // The native wall mesh runs from the prefab origin to .50 along local X.
            return Glyph(native.Wall1x1Object, group, from, normal,
                new Vector3(along.magnitude * native.Scale / .50f, 1f, 1f));
        }

        private GameObject Glyph(GameObject prefab, Transform group, Vector2 point, Vector2 along, Vector3 scale)
        {
            if (!prefab) throw new InvalidOperationException("A required native map glyph is missing.");
            var glyph = Instantiate(prefab, group);
            Vector3 position = plan.NativePoint(point) * native.Scale;
            glyph.transform.localPosition = new Vector3(position.x, 0, position.z);
            Vector3 forward = plan.NativeVector(along.normalized);
            glyph.transform.localRotation = Quaternion.LookRotation(forward, Vector3.up);
            glyph.transform.localScale = scale;
            return glyph;
        }

        private void ReleaseGraphics()
        {
            ReleaseValuableMarkers();
            ReleaseBacktrack();
            if (native && playerSource && native.playerTransformSource == playerSource)
                native.playerTransformSource = stockPlayerSource;
            stockPlayerSource = null;
            foreach (var room in roomGraphics.Values)
                Release(room);
            Release(cabinLane.Near);
            Release(cabinLane.Far);
            cabinLane = default;
            playerAboard = false;
            foreach (var fog in fogGraphics.Values)
                Release(fog);
            foreach (var mesh in ownedMapMeshes)
                if (Application.isPlaying) Destroy(mesh); else DestroyImmediate(mesh);
            foreach (var graphic in coveredValuables)
                if (graphic.Key) graphic.Key.forceRenderingOff = graphic.Value;
            fogGraphics.Clear();
            ownedMapMeshes.Clear();
            coveredValuables.Clear();
            foreach (var corridor in corridorGraphics.Values)
                Release(corridor);
            foreach (var passage in otherStoryPassages.Values)
                Release(passage);
            foreach (var corridor in linkFogGraphics.Values)
            {
                Release(corridor.A.Root);
                Release(corridor.B?.Root);
            }
            linkFogGraphics.Clear();
            sillGraphics.Clear();
            nextSillScan = 0f;
            foreach (var ends in approachGraphics.Values)
            {
                Release(ends.A.Root);
                Release(ends.B.Root);
            }
            foreach (var graphic in stockRoomGraphics)
                if (graphic.Key) graphic.Key.forceRenderingOff = graphic.Value.ForceOff;
            boundExtractionGlyphs.Clear();
            roomGraphics.Clear();
            corridorGraphics.Clear();
            otherStoryPassages.Clear();
            approachGraphics.Clear();
            portalGraphics.Clear();
            transitionGraphics.Clear();
            stockRoomGraphics.Clear();
            havePlayerPose = ready = false;

            static void Release(GameObject group)
            {
                if (!group) return;
                group.SetActive(false);
                if (Application.isPlaying) Destroy(group); else DestroyImmediate(group);
            }
        }

        private void OnEnable() => RegisterDiscovery();

        private void OnDisable()
        {
            UnregisterDiscovery();
            ReleaseGraphics();
        }

        private void OnDestroy()
        {
            if (active == this) active = null;
            UnregisterDiscovery();
            ReleaseGraphics();
        }

        private static Transform MapPlayerSource(Transform original)
        {
            var map = For(Map.Instance);
            return map && original && map.ready && map.UpdatePlayer(original) ? map.playerSource : original;
        }

        private bool OwnsNativeGeometry(Transform original) => original && NativeMapGlyphPolicy.Owned(
            original.IsChildOf(raid.transform), original.IsChildOf(levelParent.transform),
            original.GetComponentInParent<NativeRaidNetworkExtraction>(true));

        private void BindExtractionGlyph(DirtFinderMapFloor source)
        {
            if (!source || !OwnsNativeGeometry(source.transform) ||
                MapFloorObject.GetValue(source) is not MapObject glyph || !glyph ||
                boundExtractionGlyphs.TryGetValue(source, out var previous) && previous == glyph ||
                !Project(source.transform, false, markerSource, out var floor)) return;

            // Reposition already-created glyphs too: a room object may arrive before Attach.
            var layer = native.GetLayerParent(markerSource.position.y);
            glyph.transform.SetParent(layer.transform, true);
            Vector3 projected = markerSource.position, origin = layer.transform.position, offset = native.GetLayerPosition(layer.layer);
            glyph.transform.position = new Vector3(
                NativeMapGlyphPolicy.Coordinate(projected.x, native.Scale, origin.x, offset.x),
                NativeMapGlyphPolicy.Coordinate(projected.y, native.Scale, origin.y, offset.y),
                NativeMapGlyphPolicy.Coordinate(projected.z, native.Scale, origin.z, offset.z));
            glyph.transform.rotation = markerSource.rotation;
            boundExtractionGlyphs[source] = glyph;
            var networkMachine = source.GetComponentInParent<NativeRaidNetworkExtraction>(true);
            if (networkMachine && networkMachine.TryGetComponent<ExtractionPoint>(out var extraction))
            {
                int kind = Contains(ExtractionInactive, extraction, source) ? 0 :
                    Contains(ExtractionActive, extraction, source) ? 1 :
                    Contains(ExtractionUsed, extraction, source) ? 2 : -1;
                if (kind >= 0)
                {
                    int state = Convert.ToInt32(ExtractionState.GetValue(extraction));
                    if (NativeMapGlyphPolicy.ShowStateGlyph(state, kind)) glyph.Show(); else glyph.Hide();
                }
            }
            foreach (var renderer in glyph.GetComponentsInChildren<Renderer>(true))
            {
                if (!stockRoomGraphics.ContainsKey(renderer))
                    stockRoomGraphics.Add(renderer, (floor, renderer.forceRenderingOff));
                renderer.forceRenderingOff = NativeMapGlyphPolicy.Hidden(stockRoomGraphics[renderer].ForceOff, native.Active, floor.Revealed);
            }
        }

        private static bool Contains(FieldInfo field, ExtractionPoint extraction, DirtFinderMapFloor source) =>
            field.GetValue(extraction) is DirtFinderMapFloor[] floors && Array.IndexOf(floors, source) >= 0;

        private static void HideInitialGlyph(MapObject glyph)
        {
            var map = For(Map.Instance);
            bool ready = map && !map.setupFailed;
            bool marked = ready && glyph && glyph.parent && glyph.parent.IsChildOf(map.levelParent.transform) &&
                glyph.parent.GetComponentInParent<NativeRaidNetworkExtraction>(true);
            if (NativeMapGlyphPolicy.SuppressInitialHide(ready, marked)) return;
            glyph.Hide();
        }

        private static Transform NativeRoomSource(Transform original)
        {
            var map = For(Map.Instance);
            if (!map || !map.OwnsNativeGeometry(original)) return original;
            return map.Project(original, false, map.markerSource, out _) ? map.markerSource : original;
        }

        private static Vector3 NativeRoomPosition(Transform original) => NativeRoomSource(original).position;
        private static Quaternion NativeRoomRotation(Transform original) => NativeRoomSource(original).rotation;

        private Transform ProjectMarker(Transform graphic, Transform original)
        {
            RaidMapPlan.FloorView floor = null;
            bool projected = original && Project(original, false, markerSource, out floor);
            if (graphic && graphic.TryGetComponent<MapValuable>(out var valuable))
            {
                // Native MapValuable draws on the overlay even when its physical
                // floor failed projection or its unfolded sheet is out of view.
                bool hidden = projected && !floor.Revealed;
                if (raid.Plan.IsCoop && ready)
                    hidden |= !projected || !FloorInDisplayedLayer(floor) ||
                        float.IsPositiveInfinity(floor.FloorDistance(WorldToPlan.MultiplyPoint3x4(original.position), out _, strict: true));
                HideCoveredValuable(valuable.spriteRenderer, hidden);
            }
            return projected && (floor != plan.Stock || WorldToPlan != Matrix4x4.identity) ? markerSource : original;
        }

        private void HideCoveredValuable(Renderer renderer, bool hidden)
        {
            if (!renderer) return;
            if (hidden)
            {
                if (!coveredValuables.ContainsKey(renderer))
                    coveredValuables.Add(renderer, renderer.forceRenderingOff);
                renderer.forceRenderingOff = true;
            }
            else if (coveredValuables.TryGetValue(renderer, out bool wasHidden))
            {
                coveredValuables.Remove(renderer);
                renderer.forceRenderingOff = wasHidden;
            }
        }

        private static Vector3 NativeMarkerPosition(Transform original)
        {
            var map = For(Map.Instance);
            return (map ? map.ProjectMarker(null, original) : original).position;
        }

        [HarmonyPatch]
        private static class NativePlayerPatch
        {
            private static MethodBase TargetMethod() => AccessTools.EnumeratorMoveNext(
                AccessTools.Method(typeof(DirtFinderMapPlayer), "Logic"));

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
            {
                var source = AccessTools.Field(typeof(DirtFinderMapPlayer), "PlayerTransform");
                var project = AccessTools.Method(typeof(ProceduralRaidMap), nameof(MapPlayerSource));
                foreach (var instruction in code)
                {
                    yield return instruction;
                    if (instruction.LoadsField(source)) yield return new CodeInstruction(OpCodes.Call, project);
                }
            }
        }

        [HarmonyPatch(typeof(Map), nameof(Map.ActiveSet))]
        private static class NativeActivePatch
        {
            private static void Postfix(Map __instance)
            {
                var map = For(__instance);
                if (map && map.ready) map.RefreshVisibility();
            }
        }

        [HarmonyPatch]
        private static class OverlayFloorPatch
        {
            private static FieldInfo floorMode;
            private static MethodInfo applyLayerVisibility;

            private static bool Prepare()
            {
                var type = CompatibleOverlayType();
                if (type == null) return false;
                floorMode = AccessTools.Field(type, "_floorMode");
                applyLayerVisibility = AccessTools.Method(type, "ApplyLayerVisibility");
                return floorMode != null && applyLayerVisibility != null;
            }

            private static MethodBase TargetMethod() => applyLayerVisibility;

            private static bool Prefix()
            {
                var map = For(Map.Instance);
                if (!map || !map.ready || !map.havePlayerPose ||
                    (!map.raid.Plan.IsCoop && map.native.PlayerLayer == 0)) return true;
                // The unfolded chart selects its current story even in the fixed-ground overlay mode.
                return floorMode.GetValue(null) is not ConfigEntryBase entry || entry.BoxedValue is not Enum value ||
                    Convert.ToInt32(value) != 2;
            }
        }

        private static Type CompatibleOverlayType() =>
            Chainloader.PluginInfos.TryGetValue("asuty.repo.mapfix", out var info) &&
            info.Metadata.Version == new System.Version(3, 19, 1) ? info.Instance?.GetType() : null;

        private static MethodInfo OverlayExtractionMethod(string name)
        {
            var type = CompatibleOverlayType()?.Assembly.GetType("RepoMapFix.ExtractionMarkers");
            return type == null ? null : AccessTools.DeclaredMethod(type, name);
        }

        [HarmonyPatch]
        private static class OverlayDoorPatch
        {
            private static MethodInfo create;

            private static bool Prepare()
            {
                var type = CompatibleOverlayType()?.Assembly.GetType("RepoMapFix.DoorMarkers");
                return type != null && (create = AccessTools.DeclaredMethod(type, "Create")) != null;
            }

            private static MethodBase TargetMethod() => create;

            private static bool Prefix(Map __0, DirtFinderMapWall __1)
            {
                var map = For(__0);
                return !map || !map.raid.Plan.IsCoop || !__1 || !map.OwnsNativeGeometry(__1.transform);
            }
        }

        [HarmonyPatch]
        private static class OverlayExtractionVisibilityPatch
        {
            private static FieldInfo markers;
            private static FieldInfo markerRoot;

            private static bool Prepare()
            {
                var method = OverlayExtractionMethod("Tick");
                if (method == null) return false;
                markers = AccessTools.Field(method.DeclaringType, "_markers");
                markerRoot = AccessTools.Field(AccessTools.Inner(method.DeclaringType, "Marker"), "Root");
                return markers != null && markerRoot != null;
            }

            private static MethodBase TargetMethod() => OverlayExtractionMethod("Tick");

            private static void Postfix(object __instance)
            {
                var map = For(Map.Instance);
                if (!map || !map.ready || !map.raid.Plan.IsCoop || markers.GetValue(__instance) is not IDictionary icons)
                    return;
                foreach (DictionaryEntry entry in icons)
                    if (entry.Key is ExtractionPoint extraction && extraction && map.OwnsNativeGeometry(extraction.transform) &&
                        markerRoot.GetValue(entry.Value) is GameObject root && root)
                    {
                        bool visible = map.TryProjectOverlayExtraction(extraction, out var floor) && floor.Revealed &&
                            map.FloorInDisplayedLayer(floor);
                        Reveal(root, visible);
                        if (!visible) continue;
                        Vector3 point = map.markerSource.position * map.native.Scale;
                        root.transform.localPosition = new Vector3(point.x, 0, point.z);
                    }
            }
        }

        private bool TryProjectOverlayExtraction(ExtractionPoint extraction, out RaidMapPlan.FloorView floor)
        {
            floor = null;
            return ready && Project(extraction.transform, false, markerSource, out floor) && floor != plan.Stock;
        }

        [HarmonyPatch]
        private static class OverlayExtractionDiscoveryPatch
        {
            private static bool Prepare() => OverlayExtractionMethod("IsDiscovered") != null;
            private static MethodBase TargetMethod() => OverlayExtractionMethod("IsDiscovered");

            private static void Postfix(Map __0, ExtractionPoint __1, ref bool __result)
            {
                if (!__result || !__1) return;
                var map = For(__0);
                if (map && map.OwnsNativeGeometry(__1.transform))
                    __result = map.TryProjectOverlayExtraction(__1, out var floor) && floor.Revealed;
            }
        }

        [HarmonyPatch]
        private static class OverlayExtractionProjectionPatch
        {
            private static bool Prepare() => OverlayExtractionMethod("Scan") != null;
            private static MethodBase TargetMethod() => OverlayExtractionMethod("Scan");

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                var code = instructions.ToList();
                var transform = AccessTools.PropertyGetter(typeof(Component), nameof(Component.transform));
                var position = AccessTools.PropertyGetter(typeof(Transform), nameof(Transform.position));
                var create = OverlayExtractionMethod("Create");
                var projected = AccessTools.DeclaredMethod(typeof(OverlayExtractionProjectionPatch), nameof(ProjectedPosition));
                for (int i = 0; i + 2 < code.Count; i++)
                {
                    if (!code[i].Calls(transform) || !code[i + 1].Calls(position) || !code[i + 2].Calls(create)) continue;
                    // Preserve Scan's extraction and Map while replacing the raw position passed to Create.
                    code[i].opcode = OpCodes.Ldarg_1;
                    code[i].operand = null;
                    code[i + 1].opcode = OpCodes.Call;
                    code[i + 1].operand = projected;
                    return code;
                }
                throw new InvalidOperationException("Mini Map & Map+ extraction marker position could not be patched.");
            }

            private static Vector3 ProjectedPosition(ExtractionPoint extraction, Map nativeMap)
            {
                var map = For(nativeMap);
                return map && map.OwnsNativeGeometry(extraction.transform) && map.TryProjectOverlayExtraction(extraction, out _)
                    ? map.markerSource.position : extraction.transform.position;
            }
        }

        [HarmonyPatch(typeof(Map), nameof(Map.CustomPositionSet))]
        private static class NativeMarkerPatch
        {
            private static void Prefix(Map __instance, Transform __0, ref Transform __1)
            {
                var map = For(__instance);
                if (map) __1 = map.ProjectMarker(__0, __1);
            }
        }

        [HarmonyPatch(typeof(MapValuable), "Start")]
        private static class NativeValuableStartPatch
        {
            private static void Postfix(MapValuable __instance)
            {
                var map = For(Map.Instance);
                if (map && __instance.target)
                    map.ProjectMarker(__instance.transform, __instance.target.transform);
            }
        }

        [HarmonyPatch]
        private static class NativeValuableLayerPatch
        {
            private static MethodBase TargetMethod() => AccessTools.EnumeratorMoveNext(
                AccessTools.Method(typeof(MapValuable), "Logic"));

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                var position = AccessTools.PropertyGetter(typeof(Transform), nameof(Transform.position));
                var project = AccessTools.Method(typeof(ProceduralRaidMap), nameof(NativeMarkerPosition));
                foreach (var instruction in instructions)
                {
                    if (instruction.Calls(position))
                    {
                        instruction.opcode = OpCodes.Call;
                        instruction.operand = project;
                    }
                    yield return instruction;
                }
            }
        }

        [HarmonyPatch(typeof(Map), nameof(Map.AddRoomVolume))]
        private static class NativeRoomMaskPatch
        {
            private static bool Prefix(Map __instance, GameObject __0)
            {
                var map = For(__instance);
                // Native fog masks use horizontal world boxes. Generated rooms own their
                // unfolded visibility, while stock volumes still run stock discovery.
                return !map || map.setupFailed || !__0 || !__0.transform.IsChildOf(map.raid.transform);
            }
        }

        [HarmonyPatch(typeof(Map), nameof(Map.AddFloor))]
        private static class NativeFloorPatch
        {
            private static bool Prefix(Map __instance, DirtFinderMapFloor __0)
            {
                var map = For(__instance);
                if (!map || map.setupFailed || !__0 || !__0.transform.IsChildOf(map.raid.transform)) return true;
                // ExtractionPoint.Show/Hide uses these native glyphs for the three quota states.
                return __0.Type is DirtFinderMapFloor.FloorType.Truck_Floor or DirtFinderMapFloor.FloorType.Truck_Wall or
                    DirtFinderMapFloor.FloorType.Used_Floor or DirtFinderMapFloor.FloorType.Used_Wall or
                    DirtFinderMapFloor.FloorType.Inactive_Floor or DirtFinderMapFloor.FloorType.Inactive_Wall;
            }

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) => MapRoomGeometry(code);

            private static void Postfix(Map __instance, DirtFinderMapFloor __0)
            {
                var map = For(__instance);
                if (map && !map.setupFailed) map.BindExtractionGlyph(__0);
            }
        }

        [HarmonyPatch]
        private static class NativeExtractionStartupPatch
        {
            private static MethodBase TargetMethod() => AccessTools.EnumeratorMoveNext(
                AccessTools.Method(typeof(ExtractionPoint), "MapHideOnStart"));

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                var hide = AccessTools.Method(typeof(MapObject), nameof(MapObject.Hide));
                var guarded = AccessTools.Method(typeof(ProceduralRaidMap), nameof(HideInitialGlyph));
                foreach (var instruction in instructions)
                {
                    if (instruction.Calls(hide)) { instruction.opcode = OpCodes.Call; instruction.operand = guarded; }
                    yield return instruction;
                }
            }
        }

        [HarmonyPatch(typeof(Map), nameof(Map.AddWall))]
        private static class NativeWallPatch
        {
            private static bool Prefix(Map __instance, DirtFinderMapWall __0)
            {
                var map = For(__instance);
                return !map || map.setupFailed || !__0 || !__0.transform.IsChildOf(map.raid.transform);
            }
        }

        private static IEnumerable<CodeInstruction> MapRoomGeometry(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var transform = AccessTools.PropertyGetter(typeof(Component), nameof(Component.transform));
            var position = AccessTools.PropertyGetter(typeof(Transform), nameof(Transform.position));
            var rotation = AccessTools.PropertyGetter(typeof(Transform), nameof(Transform.rotation));
            var projectPosition = AccessTools.Method(typeof(ProceduralRaidMap), nameof(NativeRoomPosition));
            var projectRotation = AccessTools.Method(typeof(ProceduralRaidMap), nameof(NativeRoomRotation));
            for (int i = 2; i < code.Count; i++)
            {
                if (code[i - 2].opcode != OpCodes.Ldarg_1 || !code[i - 1].Calls(transform)) continue;
                if (code[i].Calls(position)) { code[i].opcode = OpCodes.Call; code[i].operand = projectPosition; }
                if (code[i].Calls(rotation)) { code[i].opcode = OpCodes.Call; code[i].operand = projectRotation; }
            }
            return code;
        }
    }

    internal static class NativeMapPlayer
    {
        private static readonly AccessTools.FieldRef<PlayerAvatar, bool> Spawned =
            AccessTools.FieldRefAccess<PlayerAvatar, bool>("spawned");

        internal static PlayerController PlayingController(LevelGenerator generator)
        {
            // Generation can create a controller before stock moves it to the truck.
            // Discovery begins only once the local avatar has entered normal gameplay.
            if (!generator || !generator.Generated || !GameDirector.instance ||
                GameDirector.instance.currentState != GameDirector.gameState.Main)
                return null;

            var controller = PlayerController.instance;
            if (!controller || !controller.isActiveAndEnabled || !controller.rb) return null;
            var avatar = controller.playerAvatarScript;
            return avatar && avatar == SemiFunc.PlayerAvatarLocal() && Spawned(avatar) ? controller : null;
        }
    }
}
