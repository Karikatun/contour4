using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Contour4.NativeRaid.Runtime;
using Contour4.Procedural;
using Contour4.Procedural.Catalog;
using HarmonyLib;
using Photon.Pun;
using UnityEngine;

namespace Contour4.NativeRaid;

internal sealed class NativeRaidCatalogBudget : MonoBehaviour
{
    private static readonly AccessTools.FieldRef<ValuableObject, bool> ValueSet =
        AccessTools.FieldRefAccess<ValuableObject, bool>("dollarValueSet");
    private static readonly AccessTools.FieldRef<ValuableObject, int> PriceOverride =
        AccessTools.FieldRefAccess<ValuableObject, int>("dollarValueOverride");
    private static readonly AccessTools.FieldRef<ValuableObject, float> CurrentPrice =
        AccessTools.FieldRefAccess<ValuableObject, float>("dollarValueCurrent");

    private ValuableObject[] spawned;
    internal int PlannedCount, PlannedMaximumDollars;
    internal Action<RaidAssembly> Spawn { get; set; }
    internal int CommittedCount => spawned?.Length ?? 0;
    internal int CommittedDollars { get; private set; }
    internal bool Counted => spawned != null && spawned.All(item => !item || ValueSet(item));

    internal static bool TrySetSpawnPrice(ValuableObject item)
    {
        if (!item || !item.valuePreset) return false;
        int minimum = Mathf.CeilToInt(item.valuePreset.valueMin);
        int maximum = Mathf.FloorToInt(item.valuePreset.valueMax);
        if (minimum <= 0 || maximum < minimum || maximum == int.MaxValue) return false;
        // Match the companion's authored price roll. Stock still initializes the value and sends its RPC.
        PriceOverride(item) = UnityEngine.Random.Range(minimum, maximum + 1);
        return true;
    }

    internal void Commit(ValuableObject[] items)
    {
        var committed = items.Where(item => item).Distinct().ToArray();
        int dollars = 0;
        foreach (var item in committed)
        {
            int price = ValueSet(item) ? (int)CurrentPrice(item) : PriceOverride(item);
            if (price <= 0) throw new InvalidOperationException("A spawned catalog valuable has no committed price.");
            dollars = checked(dollars + price);
        }
        CommittedDollars = dollars;
        spawned = committed;
    }

    internal void Rollback()
    {
        spawned = Array.Empty<ValuableObject>();
        CommittedDollars = 0;
    }
}

internal static class NativeRaidLoot
{
    private const string CompanionStockLootOwner = "spacejourney.contour4.valuables.stock-loot";
    internal const string EarlyCatalogTag = "spacejourney.contour4.early-catalog/1";
    private static readonly AccessTools.FieldRef<ValuableDirector, int> MaximumCount =
        AccessTools.FieldRefAccess<ValuableDirector, int>("totalMaxAmount");
    private static readonly AccessTools.FieldRef<ValuableDirector, float> MaximumValue =
        AccessTools.FieldRefAccess<ValuableDirector, float>("totalMaxValue");
    private static readonly AccessTools.FieldRef<ValuableDirector, int> SpawnCount =
        AccessTools.FieldRefAccess<ValuableDirector, int>("valuableTargetAmount");
    private static readonly AccessTools.FieldRef<ValuableDirector, float> SpawnValue =
        AccessTools.FieldRefAccess<ValuableDirector, float>("totalCurrentValue");
    private static readonly HashSet<ValuableDirector> Preparing = new();
    private static readonly Dictionary<ValuableDirector, (RaidLootBudget.Allocation Plan, List<PrefabRef>[] Pools,
        Dictionary<ValuableVolume, ValuableVolume> EquipmentFallbacks, Dictionary<ValuableVolume, PrefabRef> Prefabs)>
        Populating = new();
    private static readonly Dictionary<ValuableDirector, (ValuableVolume Volume, int[] Limits, int[] Original)> PendingFloor = new();

    private sealed class CatalogPopulation(LevelGenerator generator, Level level, GameObject parent,
        Photon.Realtime.Room room, int master, RaidAssembly raid, NativeRaidCatalogBudget budget)
    {
        internal NativeRaidCatalogBudget Budget => budget;

        internal bool CanContinue(NativeRaidModule module)
        {
            if (!generator || generator != LevelGenerator.Instance || !level || generator.Level != level ||
                room == null || !ReferenceEquals(PhotonNetwork.CurrentRoom, room))
                return false;

            if (parent && generator.LevelParent == parent && module && module.isActiveAndEnabled &&
                module.transform.IsChildOf(parent.transform) && raid && raid.isActiveAndEnabled && budget &&
                GameManager.instance && GameManager.Multiplayer() && master > 0 &&
                PhotonNetwork.MasterClient?.ActorNumber == master && PhotonNetwork.IsMasterClient &&
                SemiFunc.IsMasterClientOrSingleplayer() && !NativeRaidCoopSession.LeavingRoom)
                return true;

            // Stock launched this child separately. Its current parent still waits
            // on setupComplete, so yield break would silently strand generation.
            throw new InvalidOperationException("The current Contour-4 raid lost ownership during valuable preparation.");
        }
    }

    internal static Dictionary<ValuableVolume, RaidLootSlot> Install(RaidAssembly raid)
    {
        var volumes = new Dictionary<ValuableVolume, RaidLootSlot>();
        var bounds = raid.Rooms.ToDictionary(room => room, RaidLootPlacement.StructuralBounds);
        var pockets = raid.Rooms.Select(BrokenEquipmentLoot.Find).Where(slot => slot != null);
        foreach (var slot in RaidLootSites.Find(raid).Concat(pockets))
        {
            string name = slot.EquipmentRetrieval.HasValue
                ? "loot:equipment:" + slot.Support.name
                : $"loot:{slot.Kind}:{slot.Size}:{volumes.Count:D3}";
            var node = RaidAssembly.Child(slot.Room.Root, name);
            node.SetLocalPositionAndRotation(slot.Pose.position, slot.Pose.rotation);
            var volume = AddVolume(node, slot.Size, slot.Placement(bounds[slot.Room]), slot.Kind, slot.Room.Plan.Index);
            volumes.Add(volume, slot);
        }
        return volumes;
    }

    internal static ValuableVolume AddVolume(Transform node, RaidLootSize size, RaidLootPlacement placement,
        LootSurfaceKind kind, int roomIndex, bool ringFloor = false)
    {
        var site = node.gameObject.AddComponent<RaidAuthoredLoot>();
        site.Placement = placement;
        site.Kind = kind;
        site.RoomIndex = roomIndex;
        site.RingFloor = ringFloor;
        var volume = node.gameObject.AddComponent<ValuableVolume>();
        volume.VolumeType = (ValuableVolume.Type)size;
        return volume;
    }

    internal static void Patch(Harmony harmony)
    {
        harmony.CreateClassProcessor(typeof(SetupHostPatch)).Patch();
        harmony.CreateClassProcessor(typeof(SpawnValuablePatch)).Patch();
        harmony.CreateClassProcessor(typeof(SpawnCosmeticPatch)).Patch();
        harmony.CreateClassProcessor(typeof(StartRoundPatch)).Patch();
        if (NativeRaidFeature.SupportsCoopGame)
            harmony.CreateClassProcessor(typeof(CatalogReadinessPatch)).Patch();
    }

    [HarmonyPatch(typeof(ValuableObject), "Start")]
    private static class CatalogReadinessPatch
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var director = AccessTools.Field(typeof(ValuableDirector), "instance");
            var amount = AccessTools.Field(typeof(ValuableDirector), "valuableSpawnAmount");
            var sites = Enumerable.Range(0, Math.Max(0, code.Count - 5)).Where(index =>
                code[index].LoadsField(director) && code[index + 1].opcode == OpCodes.Dup &&
                code[index + 2].LoadsField(amount) && code[index + 3].opcode == OpCodes.Ldc_I4_1 &&
                code[index + 4].opcode == OpCodes.Add && code[index + 5].StoresField(amount)).ToArray();
            if (sites.Length != 1)
                throw new InvalidOperationException("The native valuable readiness increment has changed.");

            int credit = sites[0] + 3;
            code[credit].opcode = OpCodes.Ldarg_0;
            code.Insert(credit + 1, new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(CatalogReadinessPatch), nameof(ReadinessCredit))));
            return code;
        }

        private static int ReadinessCredit(ValuableObject valuable)
        {
            // PUN assigns fresh instantiation data on both sender and receiver before
            // activation, including when the pool supplies a previously used instance.
            return valuable.TryGetComponent<PhotonView>(out var view) && view.IsRoomView &&
                view.InstantiationData is [string tag] && tag == EarlyCatalogTag ? 0 : 1;
        }
    }

    [HarmonyPatch(typeof(RoundDirector), "StartRound")]
    private static class StartRoundPatch
    {
        private static void Postfix(ref IEnumerator __result)
        {
            if (GameManager.Multiplayer() && SemiFunc.IsMasterClientOrSingleplayer() &&
                NativeRaidFeature.IsCoopLevel(NativeRaidFeature.CurrentRunLevel))
                __result = AfterCatalog(__result);
        }

        private static IEnumerator AfterCatalog(IEnumerator stock)
        {
            try
            {
                var generator = LevelGenerator.Instance;
                while (generator && !generator.Generated && SemiFunc.IsMasterClientOrSingleplayer() &&
                    NativeRaidFeature.IsCoopLevel(NativeRaidFeature.CurrentRunLevel))
                    yield return null;

                // ValuableObject adds to haulGoalMax in its native pricing coroutine.
                if (generator && generator.Generated && generator.LevelParent && SemiFunc.IsMasterClientOrSingleplayer())
                {
                    var catalog = generator.LevelParent.GetComponentInChildren<NativeRaidCatalogBudget>();
                    // A failed or dropped optional object must not hold the round open.
                    double deadline = Time.realtimeSinceStartupAsDouble + 2;
                    while (catalog && !catalog.Counted && SemiFunc.IsMasterClientOrSingleplayer() &&
                        Time.realtimeSinceStartupAsDouble < deadline)
                        yield return null;
                }
                if (generator)
                    while (stock.MoveNext()) yield return stock.Current;
            }
            finally { (stock as IDisposable)?.Dispose(); }
        }
    }

    [HarmonyPatch(typeof(ValuableDirector), "SetupHost")]
    private static class SetupHostPatch
    {
        [HarmonyBefore(CompanionStockLootOwner)]
        private static void Postfix(ValuableDirector __instance, ref IEnumerator __result)
        {
            var generator = LevelGenerator.Instance;
            if (!generator || !GameManager.instance || !NativeRaidFeature.IsActiveRaidLevel(generator.Level) ||
                !SemiFunc.IsMasterClientOrSingleplayer() || !generator.LevelParent)
                return;
            var module = generator.LevelParent.GetComponentInChildren<NativeRaidModule>();
            if (module && module.Loot != null)
            {
                // Valuables 0.2.5 wraps the co-op level even though Contour-4 places its catalog separately.
                // Bind the native iterator first and preserve this level's own presets for its first step.
                Level coopLevel = NativeRaidFeature.IsCoopLevel(generator.Level) ? generator.Level : null;
                var raid = coopLevel ? module.GetComponent<RaidAssembly>() : null;
                var catalog = raid ? raid.GetComponent<NativeRaidCatalogBudget>() : null;
                var owner = catalog ? new CatalogPopulation(generator, coopLevel, generator.LevelParent,
                    PhotonNetwork.CurrentRoom, PhotonNetwork.MasterClient?.ActorNumber ?? 0, raid, catalog) : null;
                __result = Populate(__instance, __result, module, coopLevel, coopLevel?.ValuablePresets, owner);
            }
        }
    }

    internal static IEnumerator UseStockPools(ValuableDirector director, IEnumerator routine) =>
        Populate(director, routine, null);

    private static IEnumerator Populate(ValuableDirector director, IEnumerator routine, NativeRaidModule module,
        Level coopLevel = null, List<LevelValuables> stockPresets = null, CatalogPopulation catalog = null)
    {
        if (!Preparing.Add(director))
        {
            (routine as IDisposable)?.Dispose();
            yield break;
        }
        try
        {
            if (catalog != null && !catalog.CanContinue(module)) yield break;
            // The audited stock iterator calculates the curves, discovers the native
            // volumes, and yields PrefabsPrepare before selecting and spawning any item.
            if (!Prepare(routine, coopLevel, stockPresets))
                throw new InvalidOperationException("The stock ValuableDirector skipped prefab preparation.");
            yield return routine.Current;
            if (catalog != null)
            {
                if (!catalog.CanContinue(module)) yield break;
                // Commit optional catalog items before the native iterator makes its ordinary picks.
                module.SpawnCatalog(catalog.Budget.Spawn, duringOrdinarySetup: true);
            }
            Type iterator = routine.GetType();
            var pools = ReadState<List<PrefabRef>[]>(iterator, routine, "_valuables");
            if (module)
            {
                var maximums = ReadState<int[]>(iterator, routine, "_maxAmount");
                var volumes = ReadState<List<ValuableVolume>[]>(iterator, routine, "_volumes");
                PlanPopulation(director, module, maximums, volumes, pools, catalog?.Budget);
            }
            else
            {
                Populating.Add(director, (null, pools, null, null));
            }

            while (routine.MoveNext())
                yield return routine.Current;
            if (module && Populating.TryGetValue(director, out var population))
                Debug.Log($"[Contour4 Loot] seed={module.LootSeed}, actual={SpawnCount(director)}/{population.Plan.Count}, " +
                    $"value=${SpawnValue(director) * 1000f:F0}, target=${population.Plan.Dollars}, forecast=${population.Plan.ExpectedDollars}.");
        }
        finally
        {
            RestoreFloorLimits(director);
            Populating.Remove(director);
            Preparing.Remove(director);
            (routine as IDisposable)?.Dispose();
        }
    }

    private static bool Prepare(IEnumerator routine, Level coopLevel, List<LevelValuables> stockPresets)
    {
        if (!coopLevel || ReferenceEquals(coopLevel.ValuablePresets, stockPresets))
            return routine.MoveNext();

        // The outer companion iterator restores its own replacement after we yield PrefabsPrepare.
        var outerPresets = coopLevel.ValuablePresets;
        coopLevel.ValuablePresets = stockPresets;
        try { return routine.MoveNext(); }
        finally
        {
            if (ReferenceEquals(coopLevel.ValuablePresets, stockPresets))
                coopLevel.ValuablePresets = outerPresets;
        }
    }

    private static void RestoreFloorLimits(ValuableDirector director)
    {
        if (!PendingFloor.TryGetValue(director, out var floor)) return;
        Array.Copy(floor.Original, floor.Limits, floor.Limits.Length);
        PendingFloor.Remove(director);
    }

    private static T ReadState<T>(Type iterator, IEnumerator routine, string name)
    {
        var field = iterator.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Single(field => field.Name.StartsWith($"<{name}>", StringComparison.Ordinal) && field.FieldType == typeof(T));
        return (T)field.GetValue(routine);
    }

    private static void PlanPopulation(ValuableDirector director, NativeRaidModule module, int[] maximums,
        List<ValuableVolume>[] volumes, List<PrefabRef>[] pools, NativeRaidCatalogBudget catalog)
    {
        var candidates = new List<RaidLootBudget.Candidate>();
        var all = new List<ValuableVolume>();
        var averageDollars = new int[volumes.Length];
        var raid = module.GetComponent<RaidAssembly>();
        int ringRoomBase = raid.Plan.Rooms.Max(room => room.Index) + 1;
        bool ringCartAccess = raid.Plan.RingRoom is { } ringRoom &&
            raid.Plan.HasCartAccess(ringRoom, raid.Plan.RingLink.To.Dock.FloorId);
        Physics.SyncTransforms();
        for (int type = 0; type < volumes.Length; type++)
        {
            // Resolve only stock/REPOLib-approved refs already prepared by the native iterator.
            var values = pools[type].Select(Price)
                .Where(preset => preset)
                .Select(ExpectedDollars).ToArray();
            if (values.Length == 0)
                maximums[type] = 0;
            else
                averageDollars[type] = Mathf.RoundToInt(values.Average());
            // Keep unused authored slots available to the native cosmetic pass.
            foreach (var volume in volumes[type].OrderBy(volume => volume.name, StringComparer.Ordinal)
                .ThenBy(volume => volume.transform.position.x).ThenBy(volume => volume.transform.position.y)
                .ThenBy(volume => volume.transform.position.z))
            {
                if (IsEquipmentPocket(volume)) continue;
                var authoredSite = volume.GetComponent<RaidAuthoredLoot>();
                if (authoredSite &&
                    (authoredSite.RingFloor && type > (int)RaidLootSize.Medium && !ringCartAccess ||
                        !pools[type].Any(prefab => Fits(volume, prefab))))
                    continue;
                all.Add(volume);
                bool authored = module.Loot.TryGetValue(volume, out var slot);
                bool sphereShell = authored && SphericalChamber.IsVariant(slot.Room.Plan.Module.Id) &&
                    slot.Support.name == SphericalChamber.Shell;
                int roomIndex = authoredSite
                    ? authoredSite.RoomIndex + (authoredSite.RingFloor ? ringRoomBase : 0)
                    : -1;
                candidates.Add(new RaidLootBudget.Candidate(type, roomIndex,
                    authoredSite ? authoredSite.Kind : LootSurfaceKind.Floor, sphereShell));
            }
        }
        bool preparedCatalog = GameManager.Multiplayer() || module.Loot.Values.Any(slot => slot.FloorId != null);
        int stockDollars = Mathf.RoundToInt(MaximumValue(director) * 1000);
        var plan = RaidLootBudget.Select(candidates, maximums, MaximumCount(director),
            stockDollars, averageDollars, module.LootSeed, preparedCatalog,
            catalog ? catalog.CommittedCount : 0, catalog ? catalog.CommittedDollars : null);
        var chosen = plan.Picks.Select(index => all[index]).ToLookup(volume => (int)volume.VolumeType);
        var equipmentFallbacks = new Dictionary<ValuableVolume, ValuableVolume>();
        var prefabs = raid.Plan.IsCoop ? new Dictionary<ValuableVolume, PrefabRef>() : null;
        var random = new System.Random(module.LootSeed ^ 0x1A4E723B);
        if (prefabs != null) plan.ExpectedDollars = 0;
        for (int type = 0; type < volumes.Length; type++)
        {
            var ordinaryFirst = chosen[type].ToArray();
            var first = ReplaceWithEquipmentPockets(ordinaryFirst, volumes[type], pools[type], equipmentFallbacks, module.LootSeed);
            if (prefabs != null)
                plan.ExpectedDollars += AssignCoopPrefabs(first, pools[type], prefabs, equipmentFallbacks, random);
            maximums[type] = first.Length;
            // Native rare/cosmetic placement advances the same volume indices after this prefix slice.
            var rest = volumes[type].Except(ordinaryFirst).Where(volume => !IsEquipmentPocket(volume)).ToArray();
            volumes[type].Clear();
            volumes[type].AddRange(first);
            volumes[type].AddRange(rest);
        }
        MaximumCount(director) = plan.Count;
        MaximumValue(director) = plan.Dollars / 1000.0f;
        Populating.Add(director, (plan, pools, equipmentFallbacks, prefabs));
        string limits = string.Join("/", maximums);
        var firstFloor = plan.Picks.Select(index => all[index])
            .FirstOrDefault(volume => volume.TryGetComponent<RaidAuthoredLoot>(out var site) && site.Kind == LootSurfaceKind.Floor);
        if (firstFloor)
        {
            var originalLimits = (int[])maximums.Clone();
            int floorCategory = (int)firstFloor.VolumeType;
            for (int type = 0; type < maximums.Length; type++)
                if (type != floorCategory) maximums[type] = 0;
            PendingFloor.Add(director, (firstFloor, maximums, originalLimits));
        }
        Debug.Log($"[Contour4 Loot] seed={module.LootSeed}, candidates={all.Count}, allocated={plan.Count}, " +
            $"capacity by size={limits}, target=${plan.Dollars}, " +
            $"stock=${stockDollars}, catalog={catalog?.PlannedCount ?? 0}/${catalog?.PlannedMaximumDollars ?? 0} maximum, " +
            $"committed={catalog?.CommittedCount ?? 0}/${catalog?.CommittedDollars ?? 0}.");
    }

    private static Value Price(PrefabRef reference)
    {
        var prefab = reference?.Prefab;
        return prefab && prefab.TryGetComponent<ValuableObject>(out var valuable) ? valuable.valuePreset : null;
    }

    private static float ExpectedDollars(Value price) => (price.valueMin + price.valueMax) * .5f;

    private static int AssignCoopPrefabs(ValuableVolume[] volumes, List<PrefabRef> pool,
        Dictionary<ValuableVolume, PrefabRef> assigned, Dictionary<ValuableVolume, ValuableVolume> equipmentFallbacks,
        System.Random random)
    {
        if (volumes.Length == 0) return 0;
        var options = pool.Where(prefab => Price(prefab))
            .GroupBy(prefab => prefab.ResourcePath, StringComparer.Ordinal).Select(group => group.First())
            .OrderBy(prefab => prefab.ResourcePath, StringComparer.Ordinal).OrderBy(_ => random.Next()).ToArray();
        var uses = options.ToDictionary(prefab => prefab, _ => 0);
        int expected = 0;
        foreach (var volume in volumes)
        {
            var pick = Select(volume);
            if (equipmentFallbacks.TryGetValue(volume, out var fallback))
                Select(fallback);
            if (pick == null) continue;
            uses[pick]++;
            expected += Mathf.RoundToInt(ExpectedDollars(Price(pick)));
        }
        return expected;

        PrefabRef Select(ValuableVolume volume)
        {
            var selected = options.OrderBy(prefab => uses[prefab]).FirstOrDefault(prefab => Fits(volume, prefab));
            if (selected != null) assigned[volume] = selected;
            return selected;
        }
    }

    private static ValuableVolume[] ReplaceWithEquipmentPockets(ValuableVolume[] ordinary,
        List<ValuableVolume> volumes, List<PrefabRef> pool, Dictionary<ValuableVolume, ValuableVolume> fallbacks, int seed)
    {
        var equipment = volumes.Where(IsEquipmentPocket).ToArray();
        if (equipment.Length == 0 || ordinary.Length == 0) return ordinary;
        var result = (ValuableVolume[])ordinary.Clone();
        foreach (var pocket in equipment)
        {
            var site = pocket.GetComponent<RaidAuthoredLoot>();
            // An optional pocket takes a Tiny slot already allocated to a furnishing
            // in the same room. It never competes with the main floor or raises the cap.
            int index = Array.FindIndex(ordinary, volume =>
                volume.TryGetComponent<RaidAuthoredLoot>(out var original) && !original.RingFloor &&
                original.RoomIndex == site.RoomIndex && original.Kind != LootSurfaceKind.Floor);
            if (index < 0 || !pool.Any(prefab => Fits(pocket, prefab))) continue;
            result[index] = pocket;
            fallbacks.Add(pocket, ordinary[index]);
            Debug.Log($"[Contour4 Loot] seed={seed}, allocated equipment pocket {pocket.name}; replaces {ordinary[index].name}.");
        }
        return result;
    }

    private static bool IsEquipmentPocket(ValuableVolume volume) =>
        volume.TryGetComponent<RaidAuthoredLoot>(out var site) && site.Placement?.EquipmentPocket == true;

    private static bool Fits(ValuableVolume volume, PrefabRef prefab)
    {
        if (!volume.TryGetComponent<RaidAuthoredLoot>(out var site)) return true;
        return prefab != null && RaidLootPrefab.Fits(prefab.Prefab, site.Placement,
            new Pose(volume.transform.position, volume.transform.rotation));
    }

    [HarmonyPatch(typeof(ValuableDirector), "SpawnCosmeticWorldObject")]
    private static class SpawnCosmeticPatch
    {
        private static bool Prefix(ValuableDirector __instance, SemiFunc.Rarity __0, int[] __1,
            List<ValuableVolume>[] __2)
        {
            var setup = __instance.cosmeticWorldObjectSetups[(int)__0];
            int type = (int)setup.volume;
            var volumes = __2[type];
            int index = __1[type];
            if (index >= volumes.Count || !volumes[index].GetComponent<RaidAuthoredLoot>()) return true;

            Physics.SyncTransforms();
            int chosen = volumes.FindIndex(index, volume => !IsEquipmentPocket(volume) && Fits(volume, setup.prefab));
            if (chosen < 0) return false;
            if (chosen != index)
            {
                var volume = volumes[chosen];
                volumes.RemoveAt(chosen);
                volumes.Insert(index, volume);
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(ValuableDirector), "SpawnValuable")]
    private static class SpawnValuablePatch
    {
        private static bool Prefix(ValuableDirector __instance, ref PrefabRef __0, ref ValuableVolume __1)
        {
            bool authored = __1.GetComponent<RaidAuthoredLoot>();
            bool planned = Populating.TryGetValue(__instance, out var population);
            if (planned && population.Prefabs != null && population.Prefabs.TryGetValue(__1, out var prefab))
                __0 = prefab;
            if (!authored) return true;

            Physics.SyncTransforms();
            if (Fits(__1, __0)) return true;
            if (planned)
            {
                var pool = population.Pools[(int)__1.VolumeType];
                if (ChooseFittingPrefab(__1, pool, ref __0)) return true;
                if (population.EquipmentFallbacks != null &&
                    population.EquipmentFallbacks.TryGetValue(__1, out var fallback))
                {
                    if (population.Prefabs != null && population.Prefabs.TryGetValue(fallback, out var fallbackPrefab))
                        __0 = fallbackPrefab;
                    if (ChooseFittingPrefab(fallback, pool, ref __0))
                    {
                        Debug.Log($"[Contour4 Loot] obstructed equipment pocket {__1.name}; using {fallback.name}.");
                        __1 = fallback;
                        return true;
                    }
                }
            }
            if (PendingFloor.TryGetValue(__instance, out var floor) && floor.Volume == __1)
                RestoreFloorLimits(__instance);
            return false;
        }

        private static bool ChooseFittingPrefab(ValuableVolume volume, List<PrefabRef> pool, ref PrefabRef selected)
        {
            if (Fits(volume, selected)) return true;
            var replacement = pool.Find(prefab => Fits(volume, prefab));
            if (replacement == null) return false;
            selected = replacement;
            return true;
        }
        private static void Postfix(ValuableDirector __instance, ValuableVolume __1, ValuableObject __result)
        {
            // Stock advances the volume index even when the spawn returns null.
            if (PendingFloor.TryGetValue(__instance, out var floor) && floor.Volume == __1)
                RestoreFloorLimits(__instance);
            if (!__result || !Populating.TryGetValue(__instance, out var population) || population.Plan == null)
                return;
            if (IsEquipmentPocket(__1))
                Debug.Log($"[Contour4 Loot] equipment spawn {__1.name}; prefab={__result.name}; position={__result.transform.position:F3}.");
            if (!GameManager.Multiplayer())
                NativeRaidGravity.TrackRibbonSpawn(__1, __result);
            ref int maximum = ref MaximumCount(__instance);
            maximum = population.Plan.ContinueUntil(SpawnCount(__instance), maximum);
        }
    }
}
