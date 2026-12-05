using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using Contour4.NativeRaid.Enemies;
using Contour4.NativeRaid.Runtime;
using Contour4.Procedural.Navigation;
using HarmonyLib;
using UnityEngine;
using UnityEngine.AI;

namespace Contour4.NativeRaid;

internal static class NativeRaidEnemyStarts
{
    private const float WaypointHeight = .15f;
    private const float SampleRadius = .30f;
    private const float DuplicateTolerance = .20f;
    private const float RetryDelay = 2f;
    private const float TruckClearance = 18f;
    private const float QuotaStartRadius = 12f;
    private const float OpeningStartBand = 10f;
    private const int MinimumPreferredStarts = 8;
    private const int MaximumEntranceAnchors = 8;
    private const float EntranceDeckHeightTolerance = 1.25f;
    private const int SamplesPerAxis = 5;
    private const int StartsPerFloor = 3;
    private static readonly Vector3[] Footprint =
    {
        Vector3.forward, Vector3.right, Vector3.back, Vector3.left
    };
    private static readonly AccessTools.FieldRef<EnemyParent, bool> FirstSpawnPointUsed =
        AccessTools.FieldRefAccess<EnemyParent, bool>("firstSpawnPointUsed");
    private static readonly AccessTools.FieldRef<EnemyParent, LevelPoint> FirstSpawnPoint =
        AccessTools.FieldRefAccess<EnemyParent, LevelPoint>("firstSpawnPoint");
    private static readonly AccessTools.FieldRef<EnemyParent, bool> Spawned =
        AccessTools.FieldRefAccess<EnemyParent, bool>("Spawned");
    private static readonly AccessTools.FieldRef<EnemyParent, Enemy> Actor =
        AccessTools.FieldRefAccess<EnemyParent, Enemy>("Enemy");
    private static readonly AccessTools.FieldRef<EnemyDirector, List<LevelPoint>> ReservedStarts =
        AccessTools.FieldRefAccess<EnemyDirector, List<LevelPoint>>("enemyFirstSpawnPoints");
    private static readonly Func<LevelGenerator, bool> NavMeshReady =
        AccessTools.MethodDelegate<Func<LevelGenerator, bool>>(
            AccessTools.DeclaredPropertyGetter(typeof(LevelGenerator), "NavMeshReady"));

    internal static void Install(Harmony harmony)
    {
        var selector = AccessTools.DeclaredMethod(typeof(EnemyDirector), nameof(EnemyDirector.FirstSpawnPointAdd),
            new[] { typeof(EnemyParent) });
        var choose = AccessTools.DeclaredMethod(typeof(NativeRaidEnemyStarts), nameof(ChooseFirstSpawnPoint));
        harmony.Patch(selector, prefix: new HarmonyMethod(choose));

        var bootstrap = NativeRaidFeature.SupportsCoopGame
            ? AccessTools.DeclaredMethod(typeof(LevelGenerator), "EnemySpawnObject",
                new[] { typeof(PrefabRef), typeof(Vector3), typeof(EnemySetup) })
            : AccessTools.DeclaredMethod(typeof(LevelGenerator), "EnemySpawnBudgeted",
                new[] { typeof(EnemySetup), typeof(Vector3) });
        var position = AccessTools.DeclaredMethod(typeof(NativeRaidEnemyStarts), nameof(BootstrapPosition));
        harmony.Patch(bootstrap, prefix: new HarmonyMethod(position));

        if (NativeRaidFeature.SupportsCoopGame)
        {
            var logic = AccessTools.EnumeratorMoveNext(AccessTools.DeclaredMethod(typeof(EnemyParent), "Logic", Type.EmptyTypes));
            var initialDelay = AccessTools.DeclaredMethod(typeof(NativeRaidEnemyStarts), nameof(FirstSpawnDelay));
            harmony.Patch(logic, transpiler: new HarmonyMethod(initialDelay));

            var validate = AccessTools.DeclaredMethod(typeof(LevelGenerator), "NavMeshBuildValidate", Type.EmptyTypes);
            var prune = AccessTools.DeclaredMethod(typeof(NativeRaidEnemyStarts), nameof(PruneStockWaypoints));
            harmony.Patch(validate, prefix: new HarmonyMethod(prune));
        }

        var spawn = AccessTools.DeclaredMethod(typeof(EnemyParent), "Spawn", Type.EmptyTypes);
        var defer = AccessTools.DeclaredMethod(typeof(NativeRaidEnemyStarts), nameof(WaitForInitialPoint));
        var trace = AccessTools.DeclaredMethod(typeof(NativeRaidEnemyStarts), nameof(TraceFirstSpawn));
        harmony.Patch(spawn, prefix: new HarmonyMethod(defer), postfix: new HarmonyMethod(trace));

        var teleport = AccessTools.DeclaredMethod(typeof(Enemy), "TeleportToPoint",
            new[] { typeof(float), typeof(float) });
        var respawn = AccessTools.DeclaredMethod(typeof(NativeRaidEnemyStarts), nameof(FilterRespawnPoints));
        harmony.Patch(teleport, transpiler: new HarmonyMethod(respawn));
    }

    private static void BootstrapPosition(LevelGenerator __instance, ref Vector3 __1)
    {
        if (__instance.Generated || !ActiveModule(__instance, out var module) || !NavMeshReady(__instance)) return;
        // Awake enables the stock NavMeshAgent before the enemy gets its separate first spawn point.
        var director = EnemyDirector.instance;
        if (!director) return;
        var point = NextStart(director, PreferredPoints(__instance, __instance.LevelPathPoints, module));
        if (point) __1 = point.transform.position;
    }

    private static bool ChooseFirstSpawnPoint(EnemyDirector __instance, EnemyParent __0)
    {
        var generator = LevelGenerator.Instance;
        if (!__0 || FirstSpawnPointUsed(__0) || !ActiveModule(generator, out var module)) return true;
        if (!NavMeshReady(generator)) return false;
        var preferred = PreferredPoints(generator, generator.LevelPathPoints, module);
        var point = NextStart(__instance, preferred);
        if (point)
        {
            FirstSpawnPoint(__0) = point;
            var reserved = ReservedStarts(__instance);
            if (reserved.Contains(point)) reserved.Clear();
            reserved.Add(point);
        }
        return false;
    }

    private static LevelPoint NextStart(EnemyDirector director, List<LevelPoint> preferred)
    {
        var reserved = ReservedStarts(director);
        return preferred.FirstOrDefault(point => !reserved.Contains(point)) ?? preferred.FirstOrDefault();
    }

    private static IEnumerable<CodeInstruction> FirstSpawnDelay(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var range = AccessTools.DeclaredMethod(typeof(UnityEngine.Random), nameof(UnityEngine.Random.Range),
            new[] { typeof(float), typeof(float) });
        int index = code.FindIndex(instruction => instruction.Calls(range));
        var timer = AccessTools.DeclaredField(typeof(EnemyParent), nameof(EnemyParent.DespawnedTimer));
        if (index < 2 || !code[index - 2].LoadsConstant(2f) || !code[index - 1].LoadsConstant(5f) ||
            !code[index + 1].StoresField(timer))
            throw new InvalidOperationException("The stock initial enemy spawn delay has changed.");
        code[index].operand = AccessTools.DeclaredMethod(typeof(NativeRaidEnemyStarts), nameof(InitialDelay));
        return code;
    }

    private static float InitialDelay(float min, float max)
    {
        float delay = UnityEngine.Random.Range(min, max);
        return ActiveModule(LevelGenerator.Instance, out _) ? 0f : delay;
    }

    private static void PruneStockWaypoints(LevelGenerator __instance)
    {
        if (!PlacedModule(__instance, out var module)) return;
        var filter = new NavMeshQueryFilter { agentTypeID = StockPortalPursuit.AgentType, areaMask = 1 };
        var waypoints = __instance.LevelPathPoints;
        var invalid = new HashSet<LevelPoint>(waypoints.Where(point => point && !point.ModuleConnect &&
            point.transform.IsChildOf(module.transform) && !OnNativeMesh(
                point.transform.position - point.transform.up * WaypointHeight, point.transform.up, filter, out _)));
        if (invalid.Count == 0) return;
        waypoints.RemoveAll(point => invalid.Contains(point));
        foreach (var point in waypoints)
            if (point) point.ConnectedPoints?.RemoveAll(neighbor => invalid.Contains(neighbor));
        foreach (var point in invalid)
            UnityEngine.Object.Destroy(point.gameObject);
        Debug.Log($"[Contour4 Enemy Start] seed={module.LootSeed}, invalid stock waypoints pruned={invalid.Count}.");
    }

    private static bool WaitForInitialPoint(EnemyParent __instance, out LevelPoint __state)
    {
        __state = null;
        var generator = LevelGenerator.Instance;
        if (FirstSpawnPointUsed(__instance) || !ActiveModule(generator, out var module))
            return true;
        if (!generator.Generated) return false;
        if (NavMeshReady(generator))
        {
            __state = ChosenStart();
            if (__state) return true;

            // The stock setup has already registered this EnemyParent. Let the same
            // selector reserve a supported point again if one became available.
            if (EnemyDirector.instance) EnemyDirector.instance.FirstSpawnPointAdd(__instance);
            __state = ChosenStart();
            if (__state) return true;
            module.WarnAboutMissingEnemyStarts();
        }
        __instance.DespawnedTimer = RetryDelay;
        return false;

        LevelPoint ChosenStart()
        {
            var point = FirstSpawnPoint(__instance);
            return SafeInitialPoint(point, generator, module) &&
                PreferredPoints(generator, generator.LevelPathPoints, module).Contains(point) ? point : null;
        }
    }

    private static void TraceFirstSpawn(EnemyParent __instance, LevelPoint __state)
    {
        var generator = LevelGenerator.Instance;
        if (!__state || !Spawned(__instance) || !Actor(__instance) ||
            !ActiveModule(generator, out var module)) return;
        var feet = Actor(__instance).transform.position;
        var delta = feet - generator.LevelPathTruck.transform.position;
        float clearance = Vector3.ProjectOnPlane(delta, generator.LevelParent.transform.up).magnitude;
        Debug.Log(FormattableString.Invariant(
            $"[Contour4 Enemy Start] seed={module.LootSeed}, actor={__instance.name}, frame={Time.frameCount}, feet={feet}, assigned={__state.name}, depth={module.EnemyStartDepth(__state)}, truck-horizontal={clearance:F1}m."));
    }

    private static IEnumerable<CodeInstruction> FilterRespawnPoints(IEnumerable<CodeInstruction> instructions)
    {
        var stockPoint = AccessTools.DeclaredMethod(typeof(SemiFunc), nameof(SemiFunc.LevelPointGetPlayerDistance));
        var safePoint = AccessTools.DeclaredMethod(typeof(NativeRaidEnemyStarts), nameof(RespawnPoint));
        var code = instructions.ToList();
        if (code.Count(instruction => instruction.Calls(stockPoint)) != 2)
            throw new InvalidOperationException("The stock enemy respawn selector has changed.");

        // These calls belong to repeat spawns only. Keep the stock order of
        // the end-of-raid and ordinary queries and leave other callers alone.
        foreach (var instruction in code.ToArray())
        {
            if (!instruction.Calls(stockPoint)) continue;
            var enemy = new CodeInstruction(OpCodes.Ldarg_0);
            EnemyHooks.MoveLabels(instruction, enemy);
            code.Insert(code.IndexOf(instruction), enemy);
            instruction.operand = safePoint;
        }
        return EnemyHooks.LongBranches(code);
    }

    private static LevelPoint RespawnPoint(Vector3 position, float minimum, float maximum, bool startRoom, Enemy enemy)
    {
        var generator = LevelGenerator.Instance;
        if (!enemy || !ActiveModule(generator, out var module) ||
            enemy.gameObject.scene != module.gameObject.scene)
            return SemiFunc.LevelPointGetPlayerDistance(position, minimum, maximum, startRoom);

        var candidates = SemiFunc.LevelPointsGetPlayerDistance(position, minimum, maximum, startRoom)
            .FindAll(point => OutsideTruckClearance(point, generator));
        return candidates.Count == 0 ? null : candidates[UnityEngine.Random.Range(0, candidates.Count)];
    }

    private static bool SafeInitialPoint(LevelPoint point, LevelGenerator generator, NativeRaidModule module) =>
        module.IsBeyondEnemyOpening(point) && OutsideTruckClearance(point, generator);

    private static bool OutsideTruckClearance(LevelPoint point, LevelGenerator generator) =>
        point && !point.Truck && (!point.Room || !point.Room.Truck) &&
        Vector3.ProjectOnPlane(point.transform.position - generator.LevelPathTruck.transform.position,
            generator.LevelParent.transform.up)
            .sqrMagnitude >= TruckClearance * TruckClearance;

    private static bool ActiveModule(LevelGenerator generator, out NativeRaidModule module)
    {
        module = null;
        return PlacedModule(generator, out module) && SemiFunc.IsMasterClientOrSingleplayer() && generator.LevelPathTruck;
    }

    private static bool PlacedModule(LevelGenerator generator, out NativeRaidModule module)
    {
        module = null;
        if (!generator || !GameManager.instance || !NativeRaidFeature.IsActiveRaidLevel(generator.Level) ||
            !generator.LevelParent)
            return false;
        module = generator.LevelParent.GetComponentInChildren<NativeRaidModule>();
        return module;
    }

    private static List<LevelPoint> PreferredPoints(LevelGenerator generator, List<LevelPoint> points, NativeRaidModule module)
    {
        if (module.PreferredEnemyStarts is { } cached)
            return cached.FindAll(point => SafeInitialPoint(point, generator, module));

        var filter = new NavMeshQueryFilter { agentTypeID = StockPortalPursuit.AgentType, areaMask = 1 };
        var path = new NavMeshPath();
        Vector3 originalEntranceMesh = default;
        var entrance = points.FirstOrDefault(point => point && point.ModuleConnect && point.transform.IsChildOf(module.transform));
        bool hasOriginalEntrance = entrance && OnNativeMesh(entrance.transform.position, Vector3.up, filter, out originalEntranceMesh);
        Vector3 origin = hasOriginalEntrance ? originalEntranceMesh : generator.LevelPathTruck.transform.position;
        var approaches = module.EnemyQuotaTargets
            .Where(target => target.Depth >= module.MinimumEnemyStartDepth)
            .OrderByDescending(target => target.Depth).ThenByDescending(target => EntranceDistance(target.Point))
            .Select(target => SampleApproach(target.Point)).Where(point => point.HasValue)
            .Select(point => point.Value).ToArray();
        var ranks = new List<(LevelPoint Point, float FromEntrance, float ToQuota)>();
        if (approaches.Length != 0)
        {
            var local = new List<(LevelPoint Point, Vector3 Mesh, float[] Distances)>();
            var staffed = new bool[approaches.Length];
            var eligible = EligiblePoints(generator, points, module, filter, approaches,
                mesh => approaches.Any(approach => float.IsFinite(QuotaDistance(mesh, approach, filter, path))));
            foreach (var point in eligible)
            {
                if (!TryMarkerMesh(point, out var mesh)) continue;
                var distances = approaches.Select(approach => QuotaDistance(mesh, approach, filter, path)).ToArray();
                for (int index = 0; index < distances.Length; index++)
                    staffed[index] |= float.IsFinite(distances[index]);
                local.Add((point, mesh, distances));
            }
            var selected = SelectStaffedQuotaTiers(staffed);
            foreach (var (point, mesh, distances) in local)
            {
                float toQuota = selected.Select(index => distances[index]).DefaultIfEmpty(float.PositiveInfinity).Min();
                if (float.IsFinite(toQuota)) ranks.Add((point, EntranceDistance(mesh), toQuota));
            }
        }

        if (ranks.Count == 0 && hasOriginalEntrance)
            RankReachable(originalEntranceMesh);
        if (ranks.Count == 0)
        {
            foreach (Vector3 alternate in AlternateEntranceMeshes(generator, points, module, entrance, filter))
            {
                RankReachable(alternate);
                if (ranks.Count != 0) break;
            }
        }
        if (ranks.Count == 0)
        {
            // A gravity break can disconnect every distant upright island from
            // the truck's stock mesh. The local mesh and room depth still apply.
            if (module.SupplementalEnemyStarts is { Count: 0 }) module.SupplementalEnemyStarts = null;
            foreach (var point in EligiblePoints(generator, points, module, filter, Array.Empty<Vector3>(), _ => true))
                if (TryMarkerMesh(point, out var mesh))
                    ranks.Add((point, EntranceDistance(mesh), float.PositiveInfinity));
        }
        if (ranks.Count == 0) return new List<LevelPoint>();

        bool hasQuota = ranks.Any(candidate => float.IsFinite(candidate.ToQuota));
        int deepest = ranks.Max(candidate => module.EnemyStartDepth(candidate.Point));
        var ranked = RankStarts(hasQuota ? ranks : ranks.FindAll(candidate => module.EnemyStartDepth(candidate.Point) >= deepest - 1));
        var preferred = ranked.Select(candidate => candidate.Point).ToList();
        module.PreferredEnemyStarts = preferred;
        string policy = float.IsFinite(ranked[0].ToQuota) ? "remote-quota" : "farthest-reachable";
        Debug.Log(FormattableString.Invariant(
            $"[Contour4 Enemy Start] seed={module.LootSeed}, policy={policy}, candidates={preferred.Count}/{ranks.Count}, first-distance={ranked[0].FromEntrance:F1}m."));
        return preferred.ToList();

        void RankReachable(Vector3 routeStart)
        {
            // An empty sample from a quota or disconnected entrance does not
            // decide which supplemental floors are reachable from this anchor.
            if (module.SupplementalEnemyStarts is { Count: 0 })
                module.SupplementalEnemyStarts = null;
            var eligible = EligiblePoints(generator, points, module, filter, Array.Empty<Vector3>(),
                mesh => TryPathLength(routeStart, mesh, filter, path, out _));
            foreach (var point in eligible)
                if (TryMarkerMesh(point, out var mesh) &&
                    TryPathLength(routeStart, mesh, filter, path, out float distance))
                    ranks.Add((point, distance, float.PositiveInfinity));
        }

        Vector3? SampleApproach(Vector3 pad) =>
            NavMesh.SamplePosition(pad, out var hit, .85f, filter) ? hit.position : null;

        bool TryMarkerMesh(LevelPoint point, out Vector3 mesh) =>
            OnNativeMesh(point.transform.position - Vector3.up * WaypointHeight, Vector3.up, filter, out mesh);

        // The freight layout can connect a distant station through gravity
        // transitions that stock world-up NavMesh cannot represent as one path.
        // Such a station still has a legitimate local island for initial spawns.
        float EntranceDistance(Vector3 point) =>
            hasOriginalEntrance && TryPathLength(originalEntranceMesh, point, filter, path, out float distance)
                ? distance : Vector3.Distance(origin, point);

    }

    private static IEnumerable<Vector3> AlternateEntranceMeshes(LevelGenerator generator, List<LevelPoint> points,
        NativeRaidModule module, LevelPoint entrance, NavMeshQueryFilter filter)
    {
        // The native connection marker can sit off the bake near a doorway.
        // Only use markers on the initial room's truck-level deck as alternatives.
        Vector3 truck = generator.LevelPathTruck.transform.position;
        Vector3 up = generator.LevelParent.transform.up;
        var alternatives = points.Where(point => point && point != entrance && !point.Truck &&
                point.Room && !point.Room.Truck && point.transform.IsChildOf(module.transform) &&
                !module.IsBeyondEnemyOpening(point) && (!entrance || !entrance.Room || point.Room == entrance.Room) &&
                Vector3.Dot(point.transform.up, up) > .999f &&
                Mathf.Abs(Vector3.Dot(point.transform.position - truck, up)) <= EntranceDeckHeightTolerance &&
                Vector3.ProjectOnPlane(point.transform.position - truck, up).sqrMagnitude < TruckClearance * TruckClearance)
            .OrderBy(point => (point.transform.position - truck).sqrMagnitude)
            .Take(MaximumEntranceAnchors);

        foreach (var alternative in alternatives)
            if (OnNativeMesh(alternative.transform.position - up * WaypointHeight, up, filter, out var mesh))
                yield return mesh;

        if (OnNativeMesh(truck, up, filter, out var truckMesh)) yield return truckMesh;
    }

    internal static int[] SelectStaffedQuotaTiers(bool[] staffed) =>
        Enumerable.Range(0, staffed.Length).Where(index => staffed[index])
            .Take(Math.Max(1, (staffed.Length + 1) / 2)).ToArray();

    private static float QuotaDistance(Vector3 mesh, Vector3 approach, NavMeshQueryFilter filter, NavMeshPath path) =>
        (mesh - approach).sqrMagnitude <= QuotaStartRadius * QuotaStartRadius &&
        TryPathLength(mesh, approach, filter, path, out float length) && length <= QuotaStartRadius
            ? length : float.PositiveInfinity;

    internal static (LevelPoint Point, float FromEntrance, float ToQuota)[] RankStarts(
        List<(LevelPoint Point, float FromEntrance, float ToQuota)> candidates)
    {
        if (candidates.Count == 0) return Array.Empty<(LevelPoint, float, float)>();
        bool hasQuota = candidates.Any(candidate => float.IsFinite(candidate.ToQuota));
        var ranked = hasQuota
            ? candidates.OrderBy(candidate => candidate.ToQuota).ThenByDescending(candidate => candidate.FromEntrance)
            : candidates.OrderByDescending(candidate => candidate.FromEntrance);
        float farthest = candidates.Max(candidate => candidate.FromEntrance);
        return ranked.Where((candidate, index) => index < MinimumPreferredStarts ||
            (hasQuota ? candidate.ToQuota <= QuotaStartRadius : farthest - candidate.FromEntrance <= OpeningStartBand)).ToArray();
    }

    private static bool TryPathLength(Vector3 from, Vector3 to, NavMeshQueryFilter filter, NavMeshPath path, out float length)
    {
        length = 0f;
        if (!NavMesh.CalculatePath(from, to, filter, path) || path.status != NavMeshPathStatus.PathComplete) return false;
        var corners = path.corners;
        if (corners.Length == 0 || (corners[^1] - to).sqrMagnitude > SampleRadius * SampleRadius) return false;
        for (int index = 1; index < corners.Length; index++)
            length += Vector3.Distance(corners[index - 1], corners[index]);
        return true;
    }

    private static List<LevelPoint> EligiblePoints(LevelGenerator generator, List<LevelPoint> points, NativeRaidModule module,
        NavMeshQueryFilter filter, Vector3[] quotas, Predicate<Vector3> connected)
    {
        int solids = LayerMask.GetMask("Default", "PhysGrabObjectHinge");
        var result = new List<LevelPoint>();
        var represented = new HashSet<RaidFloor>();
        Vector3 truck = generator.LevelPathTruck.transform.position;
        Vector3 levelUp = generator.LevelParent.transform.up;
        bool SupportsStart(Vector3 feet, RaidFloor floor)
        {
            return module.EnemyStartDepth(floor) >= module.MinimumEnemyStartDepth &&
                Vector3.ProjectOnPlane(feet - truck, levelUp).sqrMagnitude >= TruckClearance * TruckClearance &&
                Supported(feet, floor, filter, solids, out Vector3 navPoint) && connected(navPoint);
        }

        foreach (var point in points)
        {
            if (!SafeInitialPoint(point, generator, module) || !module.EnemyStartWaypoints.TryGetValue(point, out var floor) ||
                !SupportsStart(point.transform.position - floor.Up * WaypointHeight, floor))
                continue;
            represented.Add(floor);
            AddDistinct(result, point);
        }

        module.SupplementalEnemyStarts ??= SampleMissingFloors(module.EnemyStartFloors, represented,
                truck, filter, SupportsStart, quotas);
        foreach (var (point, floor) in module.SupplementalEnemyStarts)
        {
            if (SafeInitialPoint(point, generator, module) && SupportsStart(point.transform.position - floor.Up * WaypointHeight, floor))
                AddDistinct(result, point);
        }

        return result;
    }

    private static void AddDistinct(List<LevelPoint> points, LevelPoint point)
    {
        Vector3 position = point.transform.position;
        if (!points.Any(other => (other.transform.position - position).sqrMagnitude < DuplicateTolerance * DuplicateTolerance))
            points.Add(point);
    }

    private static Dictionary<LevelPoint, RaidFloor> SampleMissingFloors(
        IReadOnlyDictionary<RaidFloor, RoomVolume> floors, HashSet<RaidFloor> represented, Vector3 truck,
        NavMeshQueryFilter filter, Func<Vector3, RaidFloor, bool> supportsStart, Vector3[] quotas)
    {
        var supplemental = new Dictionary<LevelPoint, RaidFloor>();
        foreach (var (floor, volume) in floors)
        {
            if (quotas.Length == 0 && represented.Contains(floor)) continue;
            foreach (var point in SampleFloorStarts(floor, volume, truck, filter, supportsStart, quotas))
                supplemental.Add(point, floor);
        }
        return supplemental;
    }

    private static IEnumerable<LevelPoint> SampleFloorStarts(RaidFloor floor, RoomVolume volume, Vector3 truck,
        NavMeshQueryFilter filter, Func<Vector3, RaidFloor, bool> supportsStart, Vector3[] quotas)
    {
        if (!volume || !StockPortalPursuit.WorldUp(floor)) yield break;
        var nearby = new List<Vector3>();
        var samples = SampleFloor(floor, volume, filter, supportsStart, quotas);
        var ranked = quotas.Length == 0 ? samples.OrderByDescending(feet => (feet - truck).sqrMagnitude) :
            samples.OrderBy(feet => quotas.Min(quota => (feet - quota).sqrMagnitude));
        foreach (Vector3 feet in ranked)
        {
            const float spacing = StockPortalPursuit.Radius * 2f;
            if (nearby.Any(other => (other - feet).sqrMagnitude < spacing * spacing)) continue;
            var marker = RaidAssembly.Child(volume.transform, "Initial enemy spawn");
            marker.SetPositionAndRotation(feet + floor.Up * WaypointHeight, floor.Frame.rotation);
            var point = marker.gameObject.AddComponent<LevelPoint>();
            // LevelPoint.Start registers the stock roaming point. Only the initial selector sees these.
            point.enabled = false;
            point.Room = volume;
            point.ConnectedPoints = new List<LevelPoint>();
            yield return point;
            nearby.Add(feet);
            if (nearby.Count == StartsPerFloor) yield break;
        }
    }

    private static IEnumerable<Vector3> SampleFloor(RaidFloor floor, RoomVolume volume, NavMeshQueryFilter filter,
        Func<Vector3, RaidFloor, bool> supportsStart, Vector3[] quotas)
    {
        const float margin = StockPortalPursuit.Radius;
        Bounds bounds = floor.LocalBakeBounds;
        if (bounds.size.x < margin * 2f || bounds.size.z < margin * 2f) yield break;
        var boxes = volume.GetComponents<BoxCollider>();
        foreach (Vector3 sample in Samples())
        {
            if (!OnNativeMesh(sample, floor.Up, filter, out Vector3 feet) ||
                !boxes.Any(box => new Bounds(box.center, box.size).Contains(
                    box.transform.InverseTransformPoint(feet + floor.Up * WaypointHeight))) ||
                !supportsStart(feet, floor))
                continue;
            yield return feet;
        }

        IEnumerable<Vector3> Samples()
        {
            for (int row = 0; row < SamplesPerAxis; row++)
            for (int column = 0; column < SamplesPerAxis; column++)
            {
                float x = Mathf.Lerp(bounds.min.x + margin, bounds.max.x - margin, row / (SamplesPerAxis - 1f));
                float z = Mathf.Lerp(bounds.min.z + margin, bounds.max.z - margin, column / (SamplesPerAxis - 1f));
                yield return floor.World(new Vector3(x, 0f, z));
            }

            // Broad room bounds can include the rotary opening and miss the
            // narrow dock. Sample the real quota neighborhood as well.
            foreach (var quota in quotas)
            for (int x = -2; x <= 2; x++)
            for (int z = -2; z <= 2; z++)
            {
                Vector3 sample = quota + new Vector3(2f * x, 0f, 2f * z);
                if (bounds.Contains(floor.Local(sample))) yield return sample;
            }
        }
    }

    private static bool OnNativeMesh(Vector3 feet, Vector3 up, NavMeshQueryFilter filter, out Vector3 floor)
    {
        if (NavMesh.SamplePosition(feet, out NavMeshHit hit, SampleRadius, filter) &&
            Vector3.ProjectOnPlane(hit.position - feet, up).sqrMagnitude <= .01f)
        {
            floor = hit.position;
            return true;
        }
        floor = default;
        return false;
    }

    private static bool Supported(Vector3 feet, RaidFloor floor, NavMeshQueryFilter filter, int solids, out Vector3 navPoint)
    {
        navPoint = default;
        if (!StockPortalPursuit.WorldUp(floor) || !OnNativeMesh(feet, floor.Up, filter, out navPoint) ||
            !PreparedRaidSurfaces.StockLink(floor, feet, feet, solids))
            return false;

        // Keep the spawn footprint on the room's deck, including near open pits and narrow bridges.
        foreach (Vector3 direction in Footprint)
            if (!PreparedRaidSurfaces.Probe(feet + direction * StockPortalPursuit.Radius, floor.Up, .18f,
                solids, floor.Support, out _))
                return false;
        return true;
    }
}
