using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Contour4.NativeRaid.Enemies;
using Contour4.Procedural.Catalog;
using Contour4.Procedural.Navigation;
using Contour4.NativeRaid.Runtime;
using HarmonyLib;
using Photon.Pun;
using SpaceJourney;
using Unity.AI.Navigation;
using UnityEngine;
using UnityEngine.AI;
using StockModule = global::Module;

namespace Contour4.NativeRaid;

[DefaultExecutionOrder(1000)]
internal sealed class NativeRaidModule : MonoBehaviour
{
    private static readonly FieldInfo[] Connections = new[] { "Top", "Right", "Bottom", "Left" }
        .Select(side => AccessTools.Field(typeof(StockModule), "Connecting" + side)).ToArray();
    private static readonly FieldInfo AvatarTumbling = AccessTools.Field(typeof(PlayerAvatar), "isTumbling");
    private static readonly FieldInfo AvatarDisabled = AccessTools.Field(typeof(PlayerAvatar), "isDisabled");
    private RaidAssembly raid;
    private (string[] Fronts, int[] ViewIds) coopCabinetViews;
    private (int Button, int Handle)? coopLabControlViews;
    private RaidTarget playerTarget;
    private Transform eye;
    private Rigidbody trackedBody;
    private PlayerAvatar trackedAvatar;
    private readonly NativeRaidCargoTraversal cargoTraversal = new();
    private CoopMotion coopMotion;
    private readonly HashSet<Rigidbody> transferredWithPlayer = new();
    internal PortalGrab.MappedHold MappedHold { private get; set; }
    internal Action<RaidAssembly, Rigidbody> StepHeldHand { private get; set; }
    internal Action UnbindMappedHand { private get; set; }
    private Transform arrivalDoor;
    private Vector3 previousFeetInRaid;
    private bool catalogSpawned;
    private ExceptionDispatchInfo catalogSpawnFailure;
    private LevelGenerator placementGenerator;
    private GameObject placementParent;
    private Level placementLevel;
    private Photon.Realtime.Room placementRoom;
    private int placementMaster;
    private bool navigationInstalled;
    private ExceptionDispatchInfo navigationInstallFailure;
    private readonly List<Behaviour> suspendedRuntime = new();
    [field: SerializeField] internal bool IsCoopEntry { get; set; }
    internal Dictionary<ValuableVolume, RaidLootSlot> Loot { get; private set; }
    internal int LootSeed => raid.Plan.Seed;
    internal bool TryGetCargoSupport(Rigidbody body, out Vector3 up) => cargoTraversal.TryGetSupport(body, out up);
    private readonly Dictionary<LevelPoint, RaidFloor> enemyStartWaypoints = new();
    private readonly Dictionary<RaidFloor, RoomVolume> enemyStartFloors = new();
    private readonly Dictionary<RaidFloor, RaidPlan.Room> enemyStartRooms = new();
    private Dictionary<RaidPlan.Room, int> enemyRoomDepth;
    private bool warnedAboutMissingEnemyStarts;
    internal IReadOnlyDictionary<LevelPoint, RaidFloor> EnemyStartWaypoints => enemyStartWaypoints;
    internal IReadOnlyDictionary<RaidFloor, RoomVolume> EnemyStartFloors => enemyStartFloors;
    internal Dictionary<LevelPoint, RaidFloor> SupplementalEnemyStarts { get; set; }
    internal List<LevelPoint> PreferredEnemyStarts { get; set; }
    internal IEnumerable<Vector3> EnemyQuotaApproaches => EnemyQuotaTargets.Select(target => target.Point);
    internal IEnumerable<(Vector3 Point, int Depth)> EnemyQuotaTargets => raid.Plan.Freight
        .Where(link => link.To.Room.Module.Landmarks.ContainsKey(RaidExtraction.Machine))
        .Select(link => (link.To.Pad(2f), EnemyDepth(link.To.Room)));
    internal bool HasEnemyQuotaRooms => raid.Plan.QuotaCount != 0;
    internal int MinimumEnemyStartDepth => HasEnemyQuotaRooms && raid.Plan.Rooms.Count >= 8 ? 2 : 1;
    internal int EnemyStartDepth(RaidFloor floor) =>
        enemyStartRooms.TryGetValue(floor, out var room) ? EnemyDepth(room) : 0;
    internal int EnemyStartDepth(LevelPoint point)
    {
        if (enemyStartWaypoints.TryGetValue(point, out var floor) ||
            SupplementalEnemyStarts != null && SupplementalEnemyStarts.TryGetValue(point, out floor))
            return EnemyStartDepth(floor);
        return 0;
    }

    private int EnemyDepth(RaidPlan.Room room)
    {
        if (enemyRoomDepth == null)
        {
            var links = raid.Plan.Freight.SelectMany(link => link.Fold == null
                ? new[] { (link.From.Room, link.To.Room) }
                : new[] { (link.From.Room, link.Fold), (link.Fold, link.To.Room) })
                .Concat(raid.Plan.HandPassages.Select(link => (link.From.Room, link.To.Room)))
                .Concat(raid.Plan.Portals.Select(link => (link.A.Room, link.B.Room))).ToArray();
            enemyRoomDepth = new Dictionary<RaidPlan.Room, int> { [raid.Plan.Entrance.Room] = 0 };
            var queue = new Queue<RaidPlan.Room>();
            queue.Enqueue(raid.Plan.Entrance.Room);
            while (queue.TryDequeue(out var from))
            {
                foreach (var (a, b) in links)
                {
                    var next = a == from ? b : b == from ? a : null;
                    if (next != null && enemyRoomDepth.TryAdd(next, enemyRoomDepth[from] + 1)) queue.Enqueue(next);
                }
            }
        }
        return enemyRoomDepth.TryGetValue(room, out int depth) ? depth : 0;
    }

    internal bool IsBeyondEnemyOpening(LevelPoint point) =>
        point && point.Room && !point.Truck && !point.Room.Truck &&
        point.transform.IsChildOf(transform) &&
        !point.transform.IsChildOf(raid.Room(raid.Plan.Entrance.Room).Root);

    internal void WarnAboutMissingEnemyStarts()
    {
        if (warnedAboutMissingEnemyStarts) return;
        warnedAboutMissingEnemyStarts = true;
        Debug.LogWarning($"[Contour4 Procedural] No supported initial enemy spawn point beyond the opening for seed {raid.Plan.Seed}. Waiting for a clear start.");
    }

    internal void Place(StockModule module, Func<int> seed, Action<RaidAssembly> prepareCatalog = null,
        RaidPrefabBranch branch = null, RaidRoomPrefabs roomPrefabs = null, bool rotaryQuota = false,
        int? coopProgression = null)
    {
        if (raid) return;
        if (coopProgression.HasValue != GameManager.Multiplayer())
            throw new InvalidOperationException("Contour-4 needs a shared host descriptor for co-op placement.");

        var directions = Enumerable.Range(0, Connections.Length)
            .Where(index => (bool)Connections[index].GetValue(module)).ToArray();
        if (directions.Length != 1)
            throw new InvalidOperationException("Contour-4 expects one native connection to the stock starter.");

        var generator = LevelGenerator.Instance;
        var inward = generator.LevelParent.transform.rotation * Quaternion.AngleAxis(directions[0] * 90f - 180f,
            Vector3.up) * Vector3.forward;
        float centerToSeam = LevelGenerator.ModuleWidth * LevelGenerator.TileSize * .5f;
        var entrance = new Pose(transform.position - inward * centerToSeam,
            Quaternion.LookRotation(inward, Vector3.up) * Quaternion.Euler(0f, -90f, 0f));

        raid = gameObject.AddComponent<RaidAssembly>();
        // Cabinet fronts are moved to the stock hinge layer before the raid bakes its room colliders.
        raid.Place(seed(), entrance, LayerMask.NameToLayer("Default"), LayerMask.GetMask("PhysGrabObject", "PhysGrabObjectCart", "PhysGrabObjectHinge"),
            catalogSites: prepareCatalog != null, completedLevels: coopProgression ?? RunManager.instance.levelsCompleted,
            branch: branch, roomPrefabs: roomPrefabs, rotaryQuota: rotaryQuota, coop: coopProgression.HasValue);
        BindPlacement(generator);
        NativeRaidInteractions.Attach(raid);
        if (raid.Plan.IsCoop && PhotonNetwork.IsMasterClient)
        {
            var (fronts, viewIds) = NativeRaidCabinetGrab.AllocateViews(raid.GetComponent<RaidRoomInteractions>().Cabinets);
            var entry = GetComponent<PhotonView>();
            entry.RPC(nameof(Contour4CabinetViewsRPC), RpcTarget.Others, fronts, viewIds);
            var (button, handle) = PortalLabDoorControl.Mount(raid, roomViewIds: (0, 0));
            if (button) entry.RPC(nameof(Contour4LabControlViewsRPC), RpcTarget.Others, button.ViewID, handle.ViewID);
        }
        else if (!raid.Plan.IsCoop) PortalLabDoorControl.Mount(raid);
        InstallNativeRoomComponents();
        if (!raid.Plan.IsCoop) NativeRaidGravity.Attach(raid);
        else CoopActorGravity.Attach(raid);
        NativeRaidExtraction.Place(raid);
        Loot = NativeRaidLoot.Install(raid);
        prepareCatalog?.Invoke(raid);
    }

    [PunRPC]
    private void Contour4CabinetViewsRPC(string[] fronts, int[] viewIds, PhotonMessageInfo info)
    {
        if (!IsCoopEntry || !GameManager.Multiplayer() || PhotonNetwork.IsMasterClient ||
            !SemiFunc.MasterOnlyRPC(info) || coopCabinetViews.Fronts != null) return;
        coopCabinetViews = (fronts, viewIds);
    }

    [PunRPC]
    private void Contour4LabControlViewsRPC(int button, int handle, PhotonMessageInfo info)
    {
        if (!IsCoopEntry || !GameManager.Multiplayer() || PhotonNetwork.IsMasterClient ||
            !SemiFunc.MasterOnlyRPC(info) || coopLabControlViews.HasValue) return;
        coopLabControlViews = (button, handle);
    }

    [PunRPC]
    private void Contour4RotaryRequestRPC(int avatar, int action, PhotonMessageInfo info)
    {
        if (TryGetComponent(out NativeRaidNetworkRotary rotary)) rotary.ReceiveRequest(avatar, action, info);
    }

    [PunRPC]
    private void Contour4RotaryBeginRPC(int sequence, bool fromFar, int start, PhotonMessageInfo info)
    {
        if (TryGetComponent(out NativeRaidNetworkRotary rotary)) rotary.ReceiveBegin(sequence, fromFar, start, info);
    }

    internal void SpawnCatalog(Action<RaidAssembly> spawn, bool duringOrdinarySetup = false)
    {
        if (spawn == null || !raid || raid.Plan.IsCoop != duringOrdinarySetup ||
            !SemiFunc.IsMasterClientOrSingleplayer())
            return;
        catalogSpawnFailure?.Throw();
        if (catalogSpawned) return;
        catalogSpawned = true;
        try { spawn(raid); }
        catch (Exception error)
        {
            // After a co-op instantiate exception, Photon may already own a prop
            // whose handle was never returned. This raid cannot safely resume setup.
            if (duringOrdinarySetup) catalogSpawnFailure = ExceptionDispatchInfo.Capture(error);
            else catalogSpawned = false;
            throw;
        }
    }

    internal void InstallNavigation(LevelGenerator generator, Action<RaidAssembly> present = null)
    {
        navigationInstallFailure?.Throw();
        if (!raid) throw new InvalidOperationException("Generated catalog rooms were not placed before NavMeshSetup.");
        // Stock NavMeshSetupRPC caches this same serialized component after the prefix returns.
        var surface = generator.GetComponent<NavMeshSurface>();
        if (!surface || surface.agentTypeID != StockPortalPursuit.AgentType ||
            surface.useGeometry != NavMeshCollectGeometry.PhysicsColliders || (surface.layerMask.value & 1) == 0)
            throw new InvalidOperationException("The native enemy NavMeshSurface cannot bake the catalog colliders.");
        if (navigationInstalled || raid.Context != null) return;
        if (!placementGenerator) BindPlacement(generator);
        try
        {
            if (generator != placementGenerator || !OwnsPlacement() || !raid.CanActivateNavigation)
                throw new InvalidOperationException("The placed raid no longer owns navigation setup.");
            // Stock sends NavMeshSetupRPC reliably after the host's module connection setup and fixture views.
            if (raid.Plan.IsCoop && !PhotonNetwork.IsMasterClient)
            {
                NativeRaidCabinetGrab.BindViews(raid.GetComponent<RaidRoomInteractions>().Cabinets,
                    coopCabinetViews.Fronts, coopCabinetViews.ViewIds);
                PortalLabDoorControl.Mount(raid, coopLabControlViews);
            }
            NativeRaidStartBay.Install(generator, raid.Plan.Entrance, raid.Plan.Seed);
            raid.InstallNavigation(EnemyHooks.Clear);
            if (raid.Plan.IsCoop)
            {
                var view = GetComponent<PhotonView>();
                var stops = CoopMotion.BlockCargo(raid.Context.Portals);
                var held = CoopPortalCargo.Bind(raid, view, stops);
                coopMotion = new CoopMotion(held);
                CoopLoosePortalCargo.Attach(raid, held, view, stops);
                CoopPlayerGravity.Attach(raid);
            }
            present?.Invoke(raid);
            if (!isActiveAndEnabled || raid.Context == null)
                throw new InvalidOperationException("The raid was disabled during navigation setup.");
        }
        catch (Exception error)
        {
            navigationInstallFailure = ExceptionDispatchInfo.Capture(error);
            try
            {
                try { raid.ReleaseNavigation(); }
                finally { DisableFailedRuntime(); }
            }
            catch (Exception cleanupError) { Debug.LogException(cleanupError); }
            throw;
        }
        navigationInstalled = true;
        Debug.Log($"[Contour4 Procedural] mode={(raid.Plan.IsCoop ? "co-op" : "solo")}, seed={raid.Context.Seed}, level={raid.Plan.CompletedLevels + 1}, " +
            $"modules={raid.Plan.Rooms.Count}, extractions={raid.Plan.QuotaCount}, portalPairs={raid.Plan.Portals.Count}.");
        if (NativeRaidFeature.MapDiagnostics is { } diagnostics)
            diagnostics.LogInfo($"[Contour4 Map] Generated rooms: seed={raid.Context.Seed}, " +
                $"branch={raid.Plan.Branch?.Descriptor.Module.Id ?? "none"}, rooms=" +
                string.Join(",", raid.Plan.Rooms.Select(room => room.Module.Id)));
    }

    private void InstallNativeRoomComponents()
    {
        var volumes = new Dictionary<RaidPlan.Room, RoomVolume>();
        var preparedVolumes = new Dictionary<RaidFloor, RoomVolume>();
        foreach (var room in raid.Rooms)
        {
            var volumeNode = RaidAssembly.Child(room.Root, "Room volume");
            if (room.QuotaBridge != null)
            {
                var entry = room.QuotaBridge.EntryFloor;
                var entryVolume = AddRoomVolume(volumeNode, entry);
                volumes.Add(room.Plan, entryVolume);
                RegisterEnemyStartFloor(room, entry, entryVolume);
                AddRoomVolume(volumeNode, room.QuotaBridge.QuotaFloor);
            }
            else if (!room.Prepared)
            {
                foreach (Bounds floor in room.FloorBounds)
                {
                    var bounds = volumeNode.gameObject.AddComponent<BoxCollider>();
                    bounds.center = new Vector3(floor.center.x, 1.9f, floor.center.z);
                    bounds.size = new Vector3(floor.size.x, 3.85f, floor.size.z);
                    bounds.isTrigger = true;
                }
                var volume = volumeNode.gameObject.AddComponent<RoomVolume>();
                volumes.Add(room.Plan, volume);
                RegisterEnemyStartFloor(room, room.Floor, volume);
                if (room.RotaryFloor != null) AddRoomVolume(volumeNode, room.RotaryFloor);
            }

            foreach (var floor in room.Floors.Where(floor => floor.Prepared))
            {
                var volume = AddRoomVolume(volumeNode, floor);
                preparedVolumes.Add(floor, volume);
                RegisterEnemyStartFloor(room, floor, volume);
            }

            foreach (Collider collider in room.Colliders)
            {
                var modifier = collider.gameObject.AddComponent<NavMeshModifier>();
                modifier.overrideArea = true;
                modifier.area = room.Floors.Any(floor => Vector3.Dot(floor.Up, Vector3.up) > .999f &&
                    floor.Support.Contains(collider)) ? 0 : 1;
            }
        }

        var points = new Dictionary<(RaidPlan.Room, string), LevelPoint>();
        LevelPoint AtDock(RaidPlan.End end, float setback, bool stockConnection = false)
        {
            var key = (end.Room, end.Dock.Id);
            if (!points.TryGetValue(key, out var point))
            {
                var room = raid.Room(end.Room);
                var floor = room.DockFloor(end.Dock);
                // The stock roaming and fallback spawn selectors also consume these points.
                if (raid.Plan.IsCoop && !StockPortalPursuit.WorldUp(floor)) return null;
                if (room.Prepared && (Vector3.Dot(floor.Up, Vector3.up) < .999f ||
                    !PreparedRaidSurfaces.StockLink(floor, end.Pad(setback), end.Pad(setback),
                        LayerMask.GetMask("Default", "PhysGrabObjectHinge")))) return null;
                var volume = preparedVolumes.TryGetValue(floor, out var localVolume) ? localVolume : volumes[end.Room];
                point = Point(room.Root, end.Dock.Id, end.Pad(setback), end.Outward,
                    volume, stockConnection, floor.Up);
                points.Add(key, point);
            }
            return point;
        }

        AtDock(raid.Plan.Entrance, 2.5f, true);
        foreach (var (from, to) in raid.Plan.Passages)
            Connect(AtDock(from, 1.1f), AtDock(to, 1.1f));
        foreach (var (a, b) in raid.Plan.Portals)
        {
            AtDock(a, RaidAssembly.PortalSetback);
            AtDock(b, RaidAssembly.PortalSetback);
        }
        if (raid.BranchEntrance is RaidPlan.End branch)
            AtDock(branch, 1.1f);

        foreach (var room in raid.Rooms)
        {
            if (room.Prepared)
            {
                var paths = room.Root.Find("Monster paths/Headman body geometry (r0.86 h2.86)");
                // The L-03 roompack has the marker container but no authored
                // pursuit route. Its dock points and stock mesh still exist.
                if (!paths && room.Plan.Module.Id == PortalPrototypeLab.Id) continue;
                var endpoints = new Dictionary<RaidFloor, List<LevelPoint>>();
                int solids = LayerMask.GetMask("Default", "PhysGrabObjectHinge");
                const string approachPrefix = "Path approach ";
                foreach (var path in paths.GetComponentsInChildren<Transform>().Where(marker =>
                    marker.name.StartsWith("Path ", StringComparison.Ordinal)))
                {
                    LevelPoint previous = null;
                    RaidFloor previousFloor = null;
                    foreach (Transform knot in path)
                    {
                        // A deck underneath a knot does not imply clearance for the stock body.
                        // LevelPoint.Start registers even an isolated knot for stock roaming.
                        if (Vector3.Dot(knot.up, Vector3.up) < .999f ||
                            !room.PreparedSurfaces.TryNearFloor(knot.position, .26f, solids,
                                out var floor, out _) ||
                            !PreparedRaidSurfaces.StockLink(floor, knot.position, knot.position, solids))
                        {
                            previous = null;
                            previousFloor = null;
                            continue;
                        }
                        var point = Point(room.Root, $"{path.name} {knot.name}", knot.position, knot.forward,
                            preparedVolumes[floor], up: floor.Up);
                        if (enemyStartFloors.ContainsKey(floor) && !path.name.StartsWith(approachPrefix, StringComparison.Ordinal))
                            enemyStartWaypoints.Add(point, floor);
                        if (previous && previousFloor == floor) ConnectIfClear(floor, previous, point, float.PositiveInfinity);
                        if (!previous || knot == path.GetChild(path.childCount - 1))
                        {
                            if (!endpoints.TryGetValue(floor, out var terminals))
                                endpoints.Add(floor, terminals = new List<LevelPoint>());
                            foreach (LevelPoint terminal in terminals)
                                ConnectIfClear(floor, point, terminal);
                            terminals.Add(point);
                        }
                        previous = point;
                        previousFloor = floor;
                    }
                    if (previous && path.name.StartsWith(approachPrefix, StringComparison.Ordinal))
                    {
                        string dockId = path.name.Substring(approachPrefix.Length);
                        if (points.TryGetValue((room.Plan, dockId), out var dockPoint) &&
                            previousFloor == room.DockFloor(room.Plan.Module.Docks.Single(dock => dock.Id == dockId)))
                            ConnectIfClear(previousFloor, previous, dockPoint);
                    }
                }

                void ConnectIfClear(RaidFloor floor, LevelPoint from, LevelPoint to, float maximumLength = 2.65f)
                {
                    Vector3 lift = floor.Up * .15f;
                    if (PreparedRaidSurfaces.StockLink(floor, from.transform.position - lift, to.transform.position - lift,
                        solids, maximumLength))
                        Connect(from, to);
                }
                continue;
            }
            // Use the catalog's cart routes to seed useful points around fixed obstacles.
            var used = new HashSet<(string From, string To)>();
            foreach (HaulRoute route in room.Plan.Module.Routes.Where(route => route.Cargo == Cargo.Cart))
            {
                if (!points.TryGetValue((room.Plan, route.From), out var previous) || !used.Add((route.From, route.To))) continue;
                for (int index = 0; index < route.Knots.Length; index++)
                {
                    var knot = route.Knots[index];
                    Vector3 position = room.Plan.Point(knot.Position);
                    Vector3 local = room.Root.InverseTransformPoint(position);
                    if (!StockPortalPursuit.WorldUp(room.Floor) || Vector3.Dot(room.Plan.Direction(knot.Up), room.Floor.Up) < .999f ||
                        !room.FloorBounds.Any(bounds => bounds.Contains(local)) ||
                        Vector3.Distance(previous.transform.position, position) < 2f) continue;
                    var point = Point(room.Root, $"{route.Id} waypoint {index}", position,
                        room.Plan.Direction(route.Knots[index].Forward), volumes[room.Plan]);
                    if (enemyStartFloors.ContainsKey(room.Floor))
                        enemyStartWaypoints.Add(point, room.Floor);
                    Connect(previous, point);
                    previous = point;
                }
                if (points.TryGetValue((room.Plan, route.To), out var destination)) Connect(previous, destination);
            }

        }
    }

    private static RoomVolume AddRoomVolume(Transform parent, RaidFloor floor)
    {
        var node = RaidAssembly.Child(parent, BakedRoom.MapVolumeNodeName(floor));
        var frame = floor.Frame;
        node.SetPositionAndRotation(frame.position, frame.rotation);
        var bounds = node.gameObject.AddComponent<BoxCollider>();
        bounds.center = floor.LocalBakeBounds.center;
        bounds.size = floor.LocalBakeBounds.size;
        bounds.isTrigger = true;
        return node.gameObject.AddComponent<RoomVolume>();
    }

    private void RegisterEnemyStartFloor(BakedRoom room, RaidFloor floor, RoomVolume volume)
    {
        if (room.Plan == raid.Plan.Entrance.Room ||
            room.Plan.Module.Id is SphericalChamber.Id or MobiusHall.Id ||
            !StockPortalPursuit.WorldUp(floor) || floor.Prepared && floor.IslandId != "floor")
            return;
        enemyStartFloors.Add(floor, volume);
        enemyStartRooms.Add(floor, room.Plan);
    }

    private static LevelPoint Point(Transform parent, string name, Vector3 feet, Vector3 forward, RoomVolume volume,
        bool connect = false, Vector3? up = null)
    {
        var marker = RaidAssembly.Child(parent, name);
        Vector3 localUp = up ?? parent.up;
        marker.SetPositionAndRotation(feet + localUp * .15f, Quaternion.LookRotation(forward, localUp));
        var point = marker.gameObject.AddComponent<LevelPoint>();
        point.ConnectedPoints = new List<LevelPoint>();
        point.Room = volume;
        point.ModuleConnect = connect;
        return point;
    }

    private static void Connect(LevelPoint a, LevelPoint b)
    {
        if (!a || !b) return;
        if (!a.ConnectedPoints.Contains(b)) a.ConnectedPoints.Add(b);
        if (!b.ConnectedPoints.Contains(a)) b.ConnectedPoints.Add(a);
    }

    private void FixedUpdate()
    {
        transferredWithPlayer.Clear();
        var context = raid ? raid.Context : null;
        var generator = LevelGenerator.Instance;
        if (context == null || !generator || !GameManager.instance || !NativeRaidFeature.IsActiveRaidLevel(generator.Level) ||
            !SemiFunc.LevelGenDone())
        {
            cargoTraversal.Clear();
            StepHeldHand?.Invoke(raid, null);
            coopMotion?.CancelHeldCrossing();
            ClearPlayerTracking();
            return;
        }
        bool coop = raid.Plan.IsCoop;
        var controller = PlayerController.instance;
        var avatar = coop && controller ? controller.playerAvatarScript : PlayerAvatar.instance;
        if (!controller || !controller.rb || !avatar || (bool)AvatarDisabled.GetValue(avatar) ||
            (coop && (!GameDirector.instance || GameDirector.instance.currentState != GameDirector.gameState.Main ||
                !CoopMotion.IsLocalPlayer(controller, avatar))))
        {
            cargoTraversal.Clear();
            StepHeldHand?.Invoke(raid, null);
            coopMotion?.CancelHeldCrossing();
            ClearPlayerTracking();
            if (playerTarget) playerTarget.Unbind();
            return;
        }

        var body = controller.rb;
        bool canMove = CanMovePlayer(body, avatar);
        if (coop && !canMove)
        {
            coopMotion?.CancelHeldCrossing();
            ClearPlayerTracking();
            return;
        }
        if (!coop) StepHeldHand?.Invoke(raid, canMove ? body : null);
        Vector3 feet = body.position;
        Vector3 previousFeet = raid.transform.TransformPoint(previousFeetInRaid);
        RaidFloor destination = null;
        if (coop && coopMotion.TryTakeArrival(controller, out var pairedArrival))
        {
            arrivalDoor = pairedArrival.Exit;
            destination = pairedArrival.ExitFloor;
        }
        else if (trackedBody == body && trackedAvatar == avatar && (feet - previousFeet).sqrMagnitude <= 25f)
        {
            if (arrivalDoor && Depth(arrivalDoor, feet) < -.15f)
                arrivalDoor = null;
            foreach (var portal in context.Portals)
            {
                if (!CoopPortalClearance.Crossed(portal, previousFeet, feet, body, centerOnly: true)) continue;
                Quaternion departureRotation = body.rotation;
                Vector3? departureEye = null;
                if (coop && portal.Door && portal.DoorInset == 0f && SemiFunc.MainCamera() is Camera camera && camera)
                    departureEye = (Vector3)camera.cameraToWorldMatrix.GetColumn(3);
                if (AllowsCrossingDirection(portal.Entrance, previousFeet, body) && canMove &&
                    TryMoveAcross(controller, avatar, portal, previousFeet))
                {
                    if ((coop || NativeRaidFeature.MapDiagnostics != null) && TryGetComponent<PortalViews>(out var views))
                        views.ShowDoorArrival(portal, previousFeet, feet, departureRotation, body, crossed: true,
                            compensate: coop, departureEye: departureEye);
                    arrivalDoor = portal.Exit;
                    destination = portal.ExitFloor;
                    feet = body.position;
                    if (!coop) StepHeldHand?.Invoke(raid, null);
                }
                else
                {
                    Vector3 departure = feet;
                    feet = RejectCrossing(body, avatar, portal, previousFeet);
                    if (NativeRaidFeature.MapDiagnostics != null && TryGetComponent<PortalViews>(out var views))
                        views.ShowDoorArrival(portal, previousFeet, departure, departureRotation, body, crossed: false, compensate: false);
                }
                break;
            }
        }
        else
            arrivalDoor = null;
        trackedBody = body;
        trackedAvatar = avatar;
        previousFeetInRaid = raid.transform.InverseTransformPoint(feet);
        if (!coop)
        {
            cargoTraversal.Step(raid, context, transferredWithPlayer, canMove ? body : null, MappedHold);
            UpdateTarget(context, avatar, feet, destination);
        }
    }

    private static bool CanMovePlayer(Rigidbody body, PlayerAvatar avatar) =>
        !body.isKinematic && !(bool)AvatarDisabled.GetValue(avatar) &&
        !(bool)AvatarTumbling.GetValue(avatar);

    private bool TryMoveAcross(PlayerController controller, PlayerAvatar avatar, NativeRaidPortal portal, Vector3 previousFeet)
    {
        if (raid.Plan.IsCoop)
            return coopMotion.TryCross(controller, avatar, portal, previousFeet);

        var body = controller.rb;
        var grabber = PhysGrabber.instance;
        bool holding = grabber && grabber.grabbed;
        bool rebase = Vector3.Dot(portal.EntryFloor.Up, portal.ExitFloor.Up) < .9999f;
        if (holding && portal.Door)
        {
            // While the holder and cargo occupy different rooms, forces follow the directed doorway.
            NativeRaidPortal reverse = raid.Context.Portals.FirstOrDefault(portal.Reverses);
            if (reverse == null || MappedHold == null || !PortalGrip.TryHeld(grabber, out var item) ||
                !PortalCargoDoor.CanGuide(item, portal.IsFloorAlignedDoor && reverse.IsFloorAlignedDoor))
                return false;
            bool split = MappedHold.IsHeldBy(grabber) && MappedHold.Door.HasValue;
            if (split && (MappedHold.Expired || MappedHold.Door.Value.Raid != portal) ||
                !MovePlayerAcross(controller, avatar, portal, previousFeet, rebase, item.rb, grabber))
                return false;
            if (split) MappedHold.Clear();
            else
            {
                MappedHold.Begin(grabber, item, new PortalGrab.GrabCrossing(reverse));
                MappedHold.Remap(grabber, retainExpiredRoute: true);
            }
            return true;
        }
        if (holding)
        {
            if (MappedHold?.IsHeldBy(grabber) == true ||
                !NativeRaidPortalCargo.TryPrepareHand(raid, portal, body, previousFeet, grabber, rebase,
                    out var transfer, out Vector3 cargoLanding))
                return false;
            if (rebase)
            {
                if (!NativeRaidGravity.TryRebasePlayerAcross(raid, portal, body, cargoLanding, transfer.Bodies))
                    return false;
            }
            else
            {
                NativeRaidGravity.ReleaseNativeJumpForPortal();
                var look = new NativeRaidPlayerPose.PortalLook(controller, avatar, portal.Rotation, portal.TravelRotation);
                NativeRaidPlayerPose.Reframe(controller, avatar, SemiFunc.MainCamera(), cargoLanding, portal.TravelRotation);
                look.Apply();
            }
            transfer.Apply();
            transferredWithPlayer.UnionWith(transfer.Bodies);
            return true;
        }

        return MovePlayerAcross(controller, avatar, portal, previousFeet, rebase);
    }

    private bool MovePlayerAcross(PlayerController controller, PlayerAvatar avatar, NativeRaidPortal portal,
        Vector3 previousFeet, bool rebase, Rigidbody mappedHand = null, PhysGrabber grabber = null)
    {
        var body = controller.rb;
        if (!CoopPortalClearance.TryLand(raid, portal, previousFeet, body.position, out Vector3 landing,
            avatar.transform, body, mappedHand)) return false;
        if (rebase)
            return NativeRaidGravity.TryRebasePlayerAcross(raid, portal, body, landing, mappedHand: mappedHand);
        var grip = grabber
            ? new NativeRaidPortalCargo.GrabPose(grabber,
                new NativeRaidPortalCargo.Motion(body.position, landing, portal.TravelRotation), keepGrip: true)
            : default;
        NativeRaidGravity.ReleaseNativeJumpForPortal();
        var look = new NativeRaidPlayerPose.PortalLook(controller, avatar, portal.Rotation, portal.TravelRotation);
        NativeRaidPlayerPose.Reframe(controller, avatar, SemiFunc.MainCamera(), landing, portal.TravelRotation);
        look.Apply();
        grip.Apply();
        return true;
    }

    internal NativeRaidPortal CameraSide(Vector3 eyePosition, float nearCorner) =>
        CameraAperture(eyePosition, nearCorner, requireLanding: true);

    internal NativeRaidPortal CameraClamp(Vector3 eyePosition, float nearCorner) =>
        raid && raid.Plan.IsCoop ? CameraAperture(eyePosition, nearCorner, requireLanding: false) : null;

    private NativeRaidPortal CameraAperture(Vector3 eyePosition, float nearCorner, bool requireLanding)
    {
        if (!raid || raid.Context == null || !isActiveAndEnabled ||
            !trackedBody || !trackedAvatar || !CanMovePlayer(trackedBody, trackedAvatar))
            return null;
        bool coop = raid.Plan.IsCoop;
        var controller = PlayerController.instance;
        if (coop)
        {
            if (!CoopMotion.IsLocalPlayer(controller, trackedAvatar) || controller.rb != trackedBody ||
                controller.CollisionGrounded && controller.CollisionGrounded.physRiding) return null;
        }
        else if (trackedAvatar != PlayerAvatar.instance || SemiFunc.PhysGrabberLocalIsGrabbing()) return null;

        Vector3 feet = trackedBody.position;
        Vector3 previousFeet = raid.transform.TransformPoint(previousFeetInRaid);
        foreach (var portal in raid.Context.Portals)
        {
            if (!portal.Door) continue;
            var entrance = portal.Entrance;
            Vector3 localEye = entrance.InverseTransformPoint(eyePosition);
            if (localEye.z <= 0 || localEye.z > nearCorner + (requireLanding ? .12f : .60f) ||
                Mathf.Abs(localEye.x) >= portal.HalfWidth || Mathf.Abs(localEye.y) >= portal.HalfHeight)
                continue;
            float depth = Depth(entrance, feet);
            // The visual eye can protrude through the arrival door during the
            // world rebase. Use the same deliberate-return test as the body.
            if (depth > .25f || depth < -.75f) continue;
            if (!requireLanding) return portal;
            if (!AllowsCrossingDirection(entrance, previousFeet, trackedBody)) continue;

            // The visible aperture selects the view. Test the capsule and destination at the physics threshold.
            Vector3 threshold = feet + entrance.forward * (portal.DoorCrossingDepth - depth);
            Vector3 step = entrance.forward * .002f;
            Vector3 before = threshold - step;
            Vector3 after = threshold + step;
            bool valid = coop
                ? coopMotion?.CanPreviewDoor(controller, trackedAvatar, portal, before, after) == true
                : CoopPortalClearance.TryLand(raid, portal, before, after, out _, trackedAvatar.transform, trackedBody);
            if (valid)
                return portal;
        }
        return null;
    }

    private static float Depth(Transform door, Vector3 point) => Vector3.Dot(point - door.position, door.forward);

    private bool AllowsCrossingDirection(Transform door, Vector3 previousFeet, Rigidbody body) =>
        door != arrivalDoor || Depth(door, previousFeet) < -.001f && Vector3.Dot(body.linearVelocity, door.forward) > .01f;

    private Vector3 RejectCrossing(Rigidbody body, PlayerAvatar avatar, NativeRaidPortal portal, Vector3 lastFeet)
    {
        var door = portal.Entrance;
        Vector3 normal = door.forward;
        Vector3 retreat = lastFeet - normal * Mathf.Max(0, Depth(door, lastFeet) - portal.DoorCrossingDepth + .02f);
        if (portal.Door)
        {
            // A rejected forward step can still slide across the room-side face of the opening.
            Vector3 feet = body.position;
            var floor = portal.EntryFloor;
            bool coop = raid.Plan.IsCoop;
            // Keep the capsule footprint inside a blocked door. A held body can push its
            // centre over the edge again between the rejection and the next FixedUpdate.
            float setback = coop ? RaidAssembly.StockPlayerRadius : .02f;
            float limit = portal.DoorCrossingDepth - setback;
            Vector3 slide = feet - normal * Mathf.Max(0, Depth(door, feet) - limit);
            Rigidbody held = coop && avatar.physGrabber && PortalGrip.TryHeld(avatar.physGrabber, out var item) ? item.rb : null;
            Vector3 safeSlide = slide;
            bool hasDeck = !coop || CoopPortalClearance.TryLiftToDoorDeck(floor, door, portal.HalfHeight, slide, out safeSlide);
            if (hasDeck && CoopPortalClearance.PlayerTravelClear(retreat, safeSlide, floor.Up, Quaternion.identity,
                avatar.transform, body, held, support: floor.Support.Contains))
                retreat = safeSlide;
            else if (coop)
            {
                // Keep the previous lane when the requested side step has no walkable surface.
                // A blocked doorway still allows vertical movement above the source deck.
                Vector3 vertical = retreat + Vector3.Project(feet - retreat, floor.Up);
                if (CoopPortalClearance.TryLiftToDoorDeck(floor, door, portal.HalfHeight, vertical, out var lifted) &&
                    CoopPortalClearance.PlayerTravelClear(retreat, lifted, floor.Up, Quaternion.identity,
                        avatar.transform, body, held, support: floor.Support.Contains))
                    retreat = lifted;
                if (!hasDeck && !body.isKinematic)
                {
                    Vector3 sideways = Vector3.ProjectOnPlane(slide - lastFeet, floor.Up);
                    sideways = Vector3.ProjectOnPlane(sideways, normal).normalized;
                    body.linearVelocity -= sideways * Mathf.Max(0f, Vector3.Dot(body.linearVelocity, sideways));
                }
            }
            if (coop && !body.isKinematic && Vector3.Dot(retreat - feet, floor.Up) > .0001f)
                body.linearVelocity -= floor.Up * Mathf.Min(0f, Vector3.Dot(body.linearVelocity, floor.Up));
        }
        body.position = retreat;
        if (!body.isKinematic)
            body.linearVelocity -= normal * Mathf.Max(0, Vector3.Dot(body.linearVelocity, normal));
        body.transform.position = retreat;
        return retreat;
    }

    private void UpdateTarget(RaidNavigationContext context, PlayerAvatar avatar, Vector3 feet, RaidFloor floor)
    {
        if (floor == null && !context.TryGetFloor(feet, out floor))
        {
            if (playerTarget) playerTarget.Unbind();
            return;
        }
        if (!playerTarget || playerTarget.gameObject != avatar.gameObject)
        {
            ClearTarget();
            playerTarget = avatar.gameObject.AddComponent<RaidTarget>();
            eye = RaidAssembly.Child(avatar.transform, "Contour-4 portal sight point");
        }
        if (!playerTarget.Owner) playerTarget.Bind(context.Navigation, floor, eye);
        else if (playerTarget.Floor != floor) playerTarget.SetFloor(floor);
        RefreshTargetEye(playerTarget, avatar.PlayerVisionTarget);
    }

    internal static bool RefreshTargetEye(RaidTarget target, PlayerVisionTarget stockVision)
    {
        if (!target || !target.Owner || !stockVision || !stockVision.VisionTransform) return false;
        var module = target.Owner.GetComponent<NativeRaidModule>();
        if (!module || module.playerTarget != target || !module.eye) return false;
        // The stock eye updates in rendered Update, between two of this module's physics ticks.
        RaidAssembly.SyncVisionEye(module.eye, stockVision.VisionTransform);
        return true;
    }

    private void ClearTarget()
    {
        if (playerTarget)
        {
            playerTarget.Unbind();
            Destroy(playerTarget);
        }
        if (eye) Destroy(eye.gameObject);
        playerTarget = null;
        eye = null;
    }

    private void BindPlacement(LevelGenerator generator)
    {
        placementGenerator = generator;
        placementParent = generator.LevelParent;
        placementLevel = generator.Level ? generator.Level : NativeRaidFeature.CurrentRunLevel;
        placementRoom = raid.Plan.IsCoop ? PhotonNetwork.CurrentRoom : null;
        placementMaster = raid.Plan.IsCoop ? PhotonNetwork.MasterClient?.ActorNumber ?? 0 : 0;
        raid.BeforeRootDisable = () => SuspendRuntime(rememberEnabled: navigationInstallFailure == null);
    }

    private bool OwnsPlacement()
    {
        if (!raid || !placementGenerator || placementGenerator != LevelGenerator.Instance ||
            !placementParent || placementGenerator.LevelParent != placementParent ||
            !gameObject.scene.isLoaded || !transform.IsChildOf(placementParent.transform) || !GameManager.instance)
            return false;

        var level = placementGenerator.Level ? placementGenerator.Level : NativeRaidFeature.CurrentRunLevel;
        return level && level == placementLevel && NativeRaidFeature.IsActiveRaidLevel(level) &&
            (!raid.Plan.IsCoop || placementRoom != null && ReferenceEquals(placementRoom, PhotonNetwork.CurrentRoom) &&
                PhotonNetwork.MasterClient?.ActorNumber == placementMaster && !NativeRaidCoopSession.LeavingRoom);
    }

    private void OnEnable()
    {
        if (navigationInstallFailure != null) return;
        if (suspendedRuntime.Count == 0 && !navigationInstalled) return;
        if (!OwnsPlacement() || !raid.CanActivateNavigation) return;
        if (navigationInstalled) raid.InstallNavigation(EnemyHooks.Clear);
        foreach (var component in suspendedRuntime)
            if (component) component.enabled = true;
        suspendedRuntime.Clear();
    }

    private void OnDisable()
    {
        cargoTraversal.Clear();
        StepHeldHand?.Invoke(raid, null);
        coopMotion?.CancelHeldCrossing();
        MappedHold?.Clear();
        ClearTarget();
        ClearPlayerTracking();
    }

    private void DisableFailedRuntime()
    {
        SuspendRuntime(rememberEnabled: false);
        if (TryGetComponent<CoopLoosePortalCargo>(out var loose)) loose.enabled = false;
        foreach (var contact in GetComponentsInChildren<CoopPortalStopContact>(true))
            contact.gameObject.SetActive(false);
        UnbindMappedHand?.Invoke();
        UnbindMappedHand = null;
        StepHeldHand = null;
        MappedHold = null;
    }

    private void SuspendRuntime(bool rememberEnabled)
    {
        // These components acquire global slots or subscriptions in OnEnable.
        // Hold their current enabled state until the original raid owns activation again.
        if (!rememberEnabled) suspendedRuntime.Clear();
        Suspend(GetComponent<NativeRaidGravity>());
        Suspend(GetComponent<CoopActorGravity>());
        Suspend(GetComponent<CoopPortalCargo>());
        Suspend(GetComponent<CoopPlayerGravity>());
        Suspend(GetComponent<PortalViews>());
        Suspend(GetComponent<RaidFrameDiagnostics>());

        void Suspend(Behaviour component)
        {
            if (!component || !component.enabled) return;
            if (rememberEnabled && !suspendedRuntime.Contains(component)) suspendedRuntime.Add(component);
            component.enabled = false;
        }
    }

    private void OnDestroy() => UnbindMappedHand?.Invoke();

    private void ClearPlayerTracking()
    {
        if (trackedBody && TryGetComponent<PortalViews>(out var views)) views.ClearDoorArrival();
        trackedBody = null;
        trackedAvatar = null;
        arrivalDoor = null;
    }
}
