using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using BepInEx.Configuration;
using BepInEx.Logging;
using Contour4.NativeRaid.Enemies;
using Contour4.NativeRaid.Runtime;
using HarmonyLib;
using Photon.Pun;
using REPOLib;
using REPOLib.Modules;
using REPOLib.Objects.Sdk;
using UnityEngine;
using StockModule = global::Module;

namespace Contour4.NativeRaid;

internal sealed class NativeRaidFeature : IDisposable
{
    internal const string LevelName = "Level - SpaceJourneyContour4Procedural";
    internal const string CoopLevelName = NativeRaidCoopProtocol.LevelName;
    private static readonly Guid CoopGameModule = new("96f57d40-dcbf-47f6-9f2d-c2b21df972b3");
    internal static bool SupportsCoopGame => typeof(LevelGenerator).Assembly.ManifestModule.ModuleVersionId == CoopGameModule;
    private static readonly IReadOnlyDictionary<Guid, string> StockAssemblies = new Dictionary<Guid, string>
    {
        // R.E.P.O. v0.5.2
        [new Guid("bb352449-c1e7-4a41-9f75-0ed4e11521ea")] =
            "98A0FEDCDF70FC47FA49257BF8AAB80955D9B947717D236BCEB9DA6FD44F4D40",
        // R.E.P.O. v0.5.4, Steam public build 26893562
        [new Guid("96f57d40-dcbf-47f6-9f2d-c2b21df972b3")] =
            "FD720445EA0F5912062E71C9CABC90CDB17D95576112E48A4758BAA29B5E878A",
    };
    private static NativeRaidFeature instance;
    private GameObject templates;
    private Level level;
    private Level coopLevel;
    private string coopEntryPath;
    private NativeRaidCoopSession coopSession;
    private Level stockRunFallback;
    private readonly ConditionalWeakTable<LevelGenerator, StartSelection> starterSelections = new();
    private readonly ConfigEntry<string> configuredSeed;
    private readonly ConfigEntry<bool> rotaryQuota;
    private readonly ConfigEntry<bool> preferCoop;
    private readonly ConfigEntry<bool> extendedMapLogs;
    private readonly ManualLogSource logger;
    private readonly Harmony harmony;
    private readonly string additionalSoloLevel;
    private readonly Action<Level> bindLoadingArt;
    private Action<RaidAssembly> prepareCatalog, spawnCatalog, present;
    private Func<RaidPrefabBranch> prefabBranch;
    private RaidRoomPrefabs roomPrefabs;

    private NativeRaidFeature(ConfigFile config, ManualLogSource logger, string patchOwner,
        string additionalSoloLevel, Action<Level> bindLoadingArt)
    {
        this.logger = logger;
        this.additionalSoloLevel = additionalSoloLevel;
        this.bindLoadingArt = bindLoadingArt;
        configuredSeed = config.Bind("Raid", "Seed", "", "A signed 32-bit seed. Blank gives each raid a new seed. In co-op the host supplies it.");
        rotaryQuota = config.Bind("Raid", "Rotary Quota Prototype", false,
            "Try the gravity transfer chamber in the first additional extraction. In co-op the host chooses this setting.");
        preferCoop = config.Bind("Raid", "Prefer Co-op", false,
            "For the host: give Contour-4 priority when selecting the next raid in a compatible co-op lobby. Off keeps normal selection.");
        extendedMapLogs = config.Bind("Diagnostics", "Extended Map Logs", false,
            "Log co-op level selection, generated rooms and the Tab map layout on this machine.");
        harmony = new Harmony(patchOwner);
    }

    internal static NativeRaidFeature Attach(ConfigFile config, ManualLogSource logger, string patchOwner,
        string additionalSoloLevel = null, Action<Level> bindLoadingArt = null,
        bool deferredRegistration = false, Action<RaidAssembly> prepareCatalog = null, Action<RaidAssembly> spawnCatalog = null,
        Action<RaidAssembly> present = null, Func<RaidPrefabBranch> prefabBranch = null, RaidRoomPrefabs roomPrefabs = null)
    {
        if (instance != null) throw new InvalidOperationException("The Contour-4 procedural feature is already attached.");
        RequireSupportedGame();
        var feature = new NativeRaidFeature(config, logger, patchOwner, additionalSoloLevel, bindLoadingArt);
        feature.prepareCatalog = prepareCatalog;
        feature.spawnCatalog = spawnCatalog;
        feature.present = present;
        feature.prefabBranch = prefabBranch;
        feature.roomPrefabs = roomPrefabs;
        feature.InstallPatches();
        instance = feature;
        if (!deferredRegistration) BundleLoader.OnAllBundlesLoaded += feature.Register;
        return feature;
    }

    private static void RequireSupportedGame()
    {
        var assembly = typeof(LevelGenerator).Assembly;
        Guid module = assembly.ManifestModule.ModuleVersionId;
        if (!StockAssemblies.TryGetValue(module, out string expectedHash))
            throw new NotSupportedException($"Contour-4 does not support R.E.P.O. Assembly-CSharp module {module}.");
        // BepInEx can preload the game assembly from bytes, leaving Assembly.Location empty.
        string stockPath = Path.Combine(Application.dataPath, "Managed", "Assembly-CSharp.dll");
        using var sha256 = SHA256.Create();
        using var file = File.OpenRead(stockPath);
        string hash = BitConverter.ToString(sha256.ComputeHash(file)).Replace("-", "");
        if (hash != expectedHash)
            throw new NotSupportedException($"Contour-4 does not support Assembly-CSharp SHA-256 {hash}.");
    }

    internal static bool IsSupportedGameModule(Guid module) => StockAssemblies.ContainsKey(module);

    private void InstallPatches()
    {
        try
        {
            harmony.CreateClassProcessor(typeof(PlaceModulePatch)).Patch();
            harmony.CreateClassProcessor(typeof(InstallNavigationPatch)).Patch();
            harmony.CreateClassProcessor(typeof(RaidSelectionPatch)).Patch();
            harmony.CreateClassProcessor(typeof(SpawnCatalogPatch)).Patch();
            if (SupportsCoopGame)
            {
                harmony.CreateClassProcessor(typeof(StartRoomSelectionPatch)).Patch();
                harmony.Patch(AccessTools.DeclaredMethod(typeof(LevelGenerator), "StartRoomGeneration"),
                    postfix: new HarmonyMethod(typeof(NativeRaidFeature), nameof(WrapStockStart)));
                var clearStart = new HarmonyMethod(typeof(NativeRaidFeature), nameof(ClearStartSelection));
                harmony.Patch(AccessTools.DeclaredMethod(typeof(LevelGenerator), "OnDisable"), postfix: clearStart);
                harmony.Patch(AccessTools.DeclaredMethod(typeof(LevelGenerator), "GenerationFailed"), postfix: clearStart);
                harmony.Patch(AccessTools.DeclaredMethod(typeof(LevelGenerator), "GenerateCancel"), postfix: clearStart);
                harmony.CreateClassProcessor(typeof(CoopLobbyStartPatch)).Patch();
                harmony.CreateClassProcessor(typeof(CoopRaidTransitionPatch)).Patch();
                harmony.CreateClassProcessor(typeof(CoopEntryDataPatch)).Patch();
                harmony.CreateClassProcessor(typeof(InstallCoopNavigationPatch)).Patch();
                harmony.CreateClassProcessor(typeof(CoopPortalCargo.PortalDistance)).Patch();
                harmony.CreateClassProcessor(typeof(CoopPortalCargo.PortalCartSteering)).Patch();
                harmony.CreateClassProcessor(typeof(CoopPortalCargo.PortalRelease)).Patch();
                harmony.CreateClassProcessor(typeof(CoopPortalCargo.NativeGrabLink)).Patch();
                harmony.CreateClassProcessor(typeof(NativeRaidQuotaRotary.GrabInputPatch)).Patch();
                harmony.CreateClassProcessor(typeof(PortalLabDoorControl.GrabLinkPatch)).Patch();
                harmony.CreateClassProcessor(typeof(CoopPortalCargo.ArrivalAvatarSnapshotPatch)).Patch();
                harmony.CreateClassProcessor(typeof(CoopPortalCargo.ArrivalSnapshotPatch)).Patch();
                harmony.CreateClassProcessor(typeof(CoopPortalCargo.CartMemberDestroyed)).Patch();
                harmony.CreateClassProcessor(typeof(CoopPortalCargo.CartMemberNetDestroyed)).Patch();
                harmony.CreateClassProcessor(typeof(CoopPortalCargo.CartMemberObjectDestroyed)).Patch();
                CoopActorGravity.Install(harmony);
            }
            NativeRaidLoot.Patch(harmony);
            PortalImpactMotion.Install(harmony);
            harmony.CreateClassProcessor(typeof(NativeRaidCabinetGrab.FallHeightPatch)).Patch();
            harmony.CreateClassProcessor(typeof(NativeRaidCabinetMount.HealthImpactPatch)).Patch();
            harmony.CreateClassProcessor(typeof(NativeRaidSphericalFallPatch)).Patch();
            if (SupportsCoopGame) CoopPlayerGravity.Install(harmony);
            EnemyHooks.Install(harmony);
            NativeRaidEnemyStarts.Install(harmony);
            NativeRaidVehicleGravity.Install(harmony);
            if (SupportsCoopGame) CoopPortalPursuit.Install(harmony);
        }
        catch
        {
            harmony.UnpatchSelf();
            throw;
        }
    }

    public void Dispose()
    {
        if (instance != this) return;
        BundleLoader.OnAllBundlesLoaded -= Register;
        instance = null;
        try { EnemyHooks.Clear(); }
        finally
        {
            try { if (SupportsCoopGame) CoopPortalPursuit.Uninstall(); }
            finally
            {
                harmony.UnpatchSelf();
                if (coopSession)
                {
                    coopSession.Publish(false);
                    UnityEngine.Object.Destroy(coopSession.gameObject);
                }
                if (templates) UnityEngine.Object.Destroy(templates);
            }
        }
    }

    private void Register()
    {
        if (level || Levels.RegisteredLevels.Any(candidate => candidate && candidate.name == LevelName)) return;
        try
        {
            stockRunFallback = Levels.AllLevels.Where(IsStockRunLevel)
                .OrderBy(candidate => candidate.name, StringComparer.Ordinal).FirstOrDefault();
            templates = new GameObject("Contour-4 Procedural inactive templates");
            templates.SetActive(false);
            UnityEngine.Object.DontDestroyOnLoad(templates);
            level = RegisterLevel(LevelName, "Contour4 Procedural Normal", "Контур-4 · Процедурный рейд");
            logger.LogInfo($"{LevelName} registered with {NativeRaidLevel.StarterName}.");
        }
        catch (Exception error)
        {
            if (templates) UnityEngine.Object.Destroy(templates);
            if (level) UnityEngine.Object.Destroy(level);
            logger.LogError($"Failed to register {LevelName}: {error}");
            return;
        }
        // The stand-alone prototype has no production companion, and only the supported 0.5.4 ABI is networked.
        if (additionalSoloLevel == null || !SupportsCoopGame) return;
        try
        {
            if (Levels.RegisteredLevels.Any(candidate => candidate && candidate.name == CoopLevelName))
                throw new InvalidOperationException("The Contour-4 co-op level name is already registered.");
            NativeRaidExtraction.Register(templates.transform);
            coopLevel = RegisterLevel(CoopLevelName, "Contour4 Co-op Grounded 1", "Контур-4 · Кооперативный рейд");
            coopEntryPath = coopLevel.ModulesNormal1.Single().ResourcePath;
            var connection = new GameObject("Contour-4 co-op capability");
            UnityEngine.Object.DontDestroyOnLoad(connection);
            coopSession = connection.AddComponent<NativeRaidCoopSession>();
            coopSession.PreferCoop = preferCoop;
            coopSession.Publish(true);
            logger.LogInfo($"{CoopLevelName} registered with {NativeRaidCoopProtocol.Id}.");
        }
        catch (Exception error)
        {
            logger.LogError($"Failed to register {CoopLevelName}: {error}");
        }
    }

    private Level RegisterLevel(string levelName, string prefabName, string title)
    {
        var entry = RaidAssembly.Child(templates.transform, prefabName).gameObject;
        entry.AddComponent<PhotonView>();
        var module = entry.AddComponent<StockModule>();
        module.type = StockModule.Type.Normal;
        module.status = StockModule.Status.Finalized;
        entry.AddComponent<NativeRaidModule>().IsCoopEntry = levelName == CoopLevelName;

        var candidate = NativeRaidLevel.Register(levelName, title, true, templates.transform, entry);
        bindLoadingArt?.Invoke(candidate);
        return candidate;
    }

    // The production map calls this only after its shared mandatory companion gate.
    internal void RegisterReady() => Register();

    private static bool IsStockRunLevel(Level candidate) =>
        candidate && candidate.status == Level.Status.Finalized && candidate.StartRooms?.Count > 0 &&
        !Levels.RegisteredLevels.Contains(candidate);

    private static bool IsThisLevel(Level candidate) =>
        candidate && instance != null && ReferenceEquals(candidate, instance.level);
    internal static bool IsCoopLevel(Level candidate) =>
        candidate && instance != null && ReferenceEquals(candidate, instance.coopLevel);
    internal static bool IsActiveRaidLevel(Level candidate) =>
        GameManager.Multiplayer() ? IsCoopLevel(candidate) : IsThisLevel(candidate);

    internal static Level CurrentRunLevel => RunManager.instance ? RunManager.instance.levelCurrent : null;
    internal static ManualLogSource MapDiagnostics => instance?.extendedMapLogs.Value == true ? instance.logger : null;

    private static bool IsCoopRun(LevelGenerator generator)
    {
        // The host announces the run level before entering the scene. A client may receive
        // ModuleConnectionSetRPC while its Generate coroutine has yet to copy that value.
        return GameManager.Multiplayer() && IsCoopLevel(CurrentRunLevel) &&
            (ReferenceEquals(generator.Level, null) || IsCoopLevel(generator.Level));
    }

    private static bool IsSoloLevel(Level candidate) =>
        IsThisLevel(candidate) || (candidate && instance?.additionalSoloLevel == candidate.name);

    internal int RaidSeed()
    {
        string value = configuredSeed.Value.Trim();
        if (value.Length == 0) return Guid.NewGuid().GetHashCode();
        if (int.TryParse(value, out int seed)) return seed;
        throw new InvalidOperationException("Contour-4 Procedural Seed must be a signed 32-bit integer or blank.");
    }

    private sealed class StartSelection(Level level, int seed, Photon.Realtime.Room room, int master)
    {
        internal Level Level { get; } = level;
        internal int Seed { get; } = seed;
        internal Photon.Realtime.Room Room { get; } = room;
        internal int Master { get; } = master;
        internal PrefabRef Starter { get; set; }
        internal GameObject PreflightAsset { get; set; }
    }

    private static void ClearStartSelection(LevelGenerator __instance) => instance?.starterSelections.Remove(__instance);

    private StartSelection StartFor(LevelGenerator generator)
    {
        if (!starterSelections.TryGetValue(generator, out var selection) ||
            !IsCurrentStart(generator, selection) || !OwnsStart(generator, selection.Room, selection.Master) ||
            selection.Starter == null)
            throw new InvalidOperationException("Contour-4 lost the seed and starter selected for this stock generation.");
        return selection;
    }

    private bool IsCurrentStart(LevelGenerator generator, StartSelection selection) =>
        generator && ReferenceEquals(generator, LevelGenerator.Instance) && ReferenceEquals(generator.Level, selection.Level) &&
        starterSelections.TryGetValue(generator, out var current) && ReferenceEquals(current, selection);

    private static bool OwnsStart(LevelGenerator generator, Photon.Realtime.Room room, int master)
    {
        if (!generator || !GameManager.instance || !ReferenceEquals(generator, LevelGenerator.Instance)) return false;
        if (room == null) return !GameManager.Multiplayer() && IsThisLevel(generator.Level);
        return IsCoopRun(generator) && IsCoopLevel(generator.Level) && PhotonNetwork.InRoom && PhotonNetwork.IsMasterClient &&
            ReferenceEquals(PhotonNetwork.CurrentRoom, room) && master > 0 && PhotonNetwork.MasterClient?.ActorNumber == master;
    }

    private int GenerationSeed(LevelGenerator generator) => SupportsCoopGame ? StartFor(generator).Seed : RaidSeed();

    internal static void VerifySpawnedStarter(LevelGenerator generator, string prefabName)
    {
        var feature = instance;
        if (!SupportsCoopGame || feature == null || !IsActiveRaidLevel(generator.Level)) return;
        var reference = generator.Level.StartRooms.SingleOrDefault(item => NativeRaidStartBay.References(item, prefabName));
        if (reference == null)
            throw new InvalidOperationException($"The stock generator spawned an unsupported Contour-4 starter: {prefabName}.");
        // The native Photon instantiate event supplies the resource to clients. Only the host selected it.
        if (SemiFunc.IsMasterClientOrSingleplayer() && feature.StartFor(generator).Starter.ResourcePath != reference.ResourcePath)
            throw new InvalidOperationException($"The stock generator spawned a different Contour-4 starter: {prefabName}.");
    }

    private static void WrapStockStart(LevelGenerator __instance, ref IEnumerator __result)
    {
        var feature = instance;
        if (feature == null || !GameManager.instance) return;
        bool multiplayer = GameManager.Multiplayer();
        var room = multiplayer ? PhotonNetwork.CurrentRoom : null;
        int master = room == null ? 0 : PhotonNetwork.MasterClient?.ActorNumber ?? 0;
        if (OwnsStart(__instance, room, master))
            __result = feature.PreflightStarter(__instance, __result, __instance.Level, room, master);
    }

    private IEnumerator PreflightStarter(LevelGenerator generator, IEnumerator stock, Level level,
        Photon.Realtime.Room room, int master)
    {
        StartSelection selection = null;
        bool finished = false;
        try
        {
            if (!generator || !ReferenceEquals(generator, LevelGenerator.Instance) ||
                !ReferenceEquals(generator.Level, level))
                yield break;

            StartRoomSelectionPatch.MarkStockStartPending(generator);
            starterSelections.Remove(generator);
            int seed = 0;
            Exception error = null;
            try { seed = RaidSeed(); }
            catch (Exception invalidSeed) { error = invalidSeed; }
            selection = new StartSelection(level, seed, room, master);
            starterSelections.Add(generator, selection);
            if (error != null)
            {
                FailGeneration(generator, error);
                yield break;
            }
            if (!Continue()) yield break;

            var debug = StartRoomSelectionPatch.ReadDebug(generator);
            var pool = level.StartRooms;
            // Keep the original 15 m launch apron and stock quota pose for every raid seed.
            var desired = pool.SingleOrDefault(reference => NativeRaidStartBay.References(reference, NativeRaidLevel.StarterName));
            if (debug != null)
            {
                var requested = pool.SingleOrDefault(reference => NativeRaidStartBay.References(reference, debug.PrefabName));
                if (requested == null || requested.ResourcePath != debug.ResourcePath)
                {
                    FailGeneration(generator, new InvalidOperationException($"Unsupported Contour-4 debug starter: {debug.ResourcePath}."));
                    yield break;
                }
                desired = requested;
            }
            if (desired != null)
            {
                try
                {
                    var asset = desired.Prefab;
                    if (NativeRaidStartBay.MatchesPrefab(asset, desired.PrefabName))
                    {
                        selection.Starter = desired;
                        selection.PreflightAsset = asset;
                    }
                }
                catch (Exception invalidAsset) { error = invalidAsset; }
            }

            if (selection.Starter == null || !ReferenceEquals(StartRoomSelectionPatch.ReadDebug(generator), debug) ||
                !level.StartRooms.Contains(selection.Starter))
            {
                FailGeneration(generator, new InvalidOperationException(
                    "Contour-4 has no stable, verified stock starter before prefab preload.", error));
                yield break;
            }

            // The original iterator performs the only stock PrefabsPrepare call and
            // advertises just the chosen resource to peers.
            while (Continue())
            {
                bool next = false;
                object step = null;
                Exception stockFailure = null;
                try
                {
                    next = stock.MoveNext();
                    if (next) step = stock.Current;
                }
                catch (Exception failure) { stockFailure = failure; }
                if (stockFailure != null)
                {
                    if (IsCurrentStart(generator, selection)) FailGeneration(generator, stockFailure);
                    yield break;
                }
                if (!next) break;
                yield return step;
            }
            finished = IsCurrentStart(generator, selection);
        }
        finally
        {
            if (selection != null)
            {
                selection.PreflightAsset = null;
                if (!finished && starterSelections.TryGetValue(generator, out var current) &&
                    ReferenceEquals(current, selection))
                    starterSelections.Remove(generator);
            }
            (stock as IDisposable)?.Dispose();
        }

        bool Continue()
        {
            if (!IsCurrentStart(generator, selection)) return false;
            if (OwnsStart(generator, selection.Room, selection.Master)) return true;
            FailGeneration(generator, new InvalidOperationException("The Contour-4 starter owner changed during generation."));
            return false;
        }
    }

    [HarmonyPatch]
    private static class StartRoomSelectionPatch
    {
        private static readonly AccessTools.FieldRef<LevelGenerator, PrefabRef> DebugStart =
            AccessTools.FieldRefAccess<LevelGenerator, PrefabRef>("DebugStartRoom");
        private static readonly AccessTools.FieldRef<LevelGenerator, bool> Waiting =
            AccessTools.FieldRefAccess<LevelGenerator, bool>("waitingForSubCoroutine");

        internal static PrefabRef ReadDebug(LevelGenerator generator) => DebugStart(generator);

        internal static void MarkStockStartPending(LevelGenerator generator)
        {
            // Generate polls this flag before moving on to ModuleGeneration.
            // The stock starter normally sets it before its first yield.
            Waiting(generator) = true;
            generator.State = LevelGenerator.LevelState.StartRoom;
        }

        private static MethodBase TargetMethod() =>
            AccessTools.EnumeratorMoveNext(AccessTools.DeclaredMethod(typeof(LevelGenerator), "StartRoomGeneration"));

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var starts = AccessTools.Field(typeof(Level), nameof(Level.StartRooms));
            var level = AccessTools.Field(typeof(LevelGenerator), "Level");
            int index = code.FindIndex(instruction => instruction.LoadsField(starts));
            if (index < 3 || index + 1 >= code.Count ||
                code.FindLastIndex(instruction => instruction.LoadsField(starts)) != index ||
                code[index - 3].opcode != OpCodes.Ldloc_1 || code[index - 2].opcode != OpCodes.Ldloc_1 ||
                !code[index - 1].LoadsField(level) ||
                !code[index + 1].Calls(AccessTools.DeclaredMethod(typeof(LevelGenerator), "FilterModulesWIP")))
                throw new InvalidOperationException("The audited stock start-room selection has changed.");

            code[index - 1].opcode = OpCodes.Nop;
            code[index - 1].operand = null;
            code[index].opcode = OpCodes.Call;
            code[index].operand = AccessTools.DeclaredMethod(typeof(StartRoomSelectionPatch), nameof(Select));
            return code;
        }

        private static List<PrefabRef> Select(LevelGenerator generator)
        {
            var level = generator.Level;
            var feature = instance;
            var pool = level.StartRooms;
            if (feature == null || !IsActiveRaidLevel(level) || !SemiFunc.IsMasterClientOrSingleplayer())
                return pool;
            var selection = feature.StartFor(generator);
            if (!selection.PreflightAsset)
                throw new InvalidOperationException("Contour-4 starter loading did not finish before stock prefab preload.");
            return new List<PrefabRef> { selection.Starter };
        }
    }

    [HarmonyPatch(typeof(StockModule), "ConnectionSetup")]
    private static class PlaceModulePatch
    {
        private static bool Prefix(StockModule __instance)
        {
            var generator = LevelGenerator.Instance;
            if (!generator) return true;
            var entry = __instance.GetComponent<NativeRaidModule>();
            if (!entry) return true;
            if (!entry.IsCoopEntry)
            {
                if (GameManager.Multiplayer() || !IsThisLevel(generator.Level)) return true;
                entry.Place(__instance, () => instance.GenerationSeed(generator), instance.prepareCatalog,
                    instance.prefabBranch?.Invoke(), instance.roomPrefabs, instance.rotaryQuota.Value);
                return true;
            }

            try
            {
                if (!IsCoopRun(generator))
                    throw new InvalidOperationException("The co-op entry does not match the stock run level.");
                var view = entry.GetComponent<PhotonView>();
                var descriptor = NativeRaidCoopProtocol.Decode(view ? view.InstantiationData : null,
                    RunManager.instance ? RunManager.instance.levelsCompleted : -1);
                var branch = descriptor.AuthoredBranch ? instance.prefabBranch?.Invoke() : null;
                if (descriptor.AuthoredBranch && branch == null)
                    throw new InvalidOperationException("The authored branch selected by the Contour-4 host is unavailable.");
                // All recipients can run the stock setup RPC before the client's Module.Start.
                entry.transform.SetParent(generator.LevelParent.transform, true);
                entry.Place(__instance, () => descriptor.Seed, instance.prepareCatalog,
                    branch, instance.roomPrefabs, descriptor.RotaryQuota, descriptor.CompletedLevels);
                return true;
            }
            catch (Exception error)
            {
                FailGeneration(generator, error);
                return false;
            }
        }
    }

    [HarmonyPatch(typeof(LevelGenerator), "GenerateDoneApply")]
    private static class SpawnCatalogPatch
    {
        private static void Postfix(LevelGenerator __instance)
        {
            if (!IsActiveRaidLevel(__instance.Level) || !SemiFunc.IsMasterClientOrSingleplayer()) return;
            var entry = __instance.LevelParent.GetComponentInChildren<NativeRaidModule>();
            if (entry) entry.SpawnCatalog(instance.spawnCatalog);
        }
    }

    [HarmonyPatch(typeof(LevelGenerator), nameof(LevelGenerator.NavMeshSetup))]
    private static class InstallNavigationPatch
    {
        private static void Prefix(LevelGenerator __instance)
        {
            if (!IsThisLevel(__instance.Level) || GameManager.Multiplayer()) return;
            var entry = __instance.LevelParent.GetComponentInChildren<NativeRaidModule>();
            if (!entry) throw new InvalidOperationException("The stock generator did not place the Contour-4 module.");
            entry.InstallNavigation(__instance, instance.present);
        }
    }

    private static void FailGeneration(LevelGenerator generator, Exception error) =>
        AccessTools.Method(typeof(LevelGenerator), "GenerationFailed").Invoke(generator, new object[] { error });

    [HarmonyPatch(typeof(LevelGenerator), "NavMeshSetupRPC")]
    private static class InstallCoopNavigationPatch
    {
        private static bool Prefix(LevelGenerator __instance, PhotonMessageInfo __0)
        {
            if (!IsCoopRun(__instance) || !SemiFunc.MasterOnlyRPC(__0)) return true;
            try
            {
                var entry = __instance.LevelParent.GetComponentInChildren<NativeRaidModule>();
                if (!entry) throw new InvalidOperationException("The stock generator did not place the Contour-4 co-op module.");
                entry.InstallNavigation(__instance, instance.present);
                return true;
            }
            catch (Exception error)
            {
                FailGeneration(__instance, error);
                return false;
            }
        }
    }

    [HarmonyPatch(typeof(LevelGenerator), "SpawnModule")]
    private static class CoopEntryDataPatch
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var source = instructions.ToList();
            var stock = AccessTools.Method(typeof(PhotonNetwork), nameof(PhotonNetwork.InstantiateRoomObject));
            var instantiations = source.Where(instruction => instruction.Calls(stock)).ToArray();
            if (instantiations.Length != 1)
                throw new InvalidOperationException("The stock module room-object instantiation has changed.");
            instantiations[0].operand = AccessTools.Method(typeof(CoopEntryDataPatch), nameof(InstantiateModule));
            return source;
        }

        private static GameObject InstantiateModule(string prefab, Vector3 position, Quaternion rotation, byte group,
            object[] data)
        {
            var generator = LevelGenerator.Instance;
            if (generator && IsCoopLevel(generator.Level) && prefab == instance.coopEntryPath)
            {
                if (!instance.coopSession || !instance.coopSession.CanSpawn())
                    throw new InvalidOperationException("The closed Contour-4 party changed before raid generation.");
                data = NativeRaidCoopProtocol.Encode(instance.GenerationSeed(generator), RunManager.instance.levelsCompleted,
                    instance.rotaryQuota.Value, instance.prefabBranch?.Invoke() != null);
            }
            return PhotonNetwork.InstantiateRoomObject(prefab, position, rotation, group, data);
        }
    }

    private string CoopSelectionBlocker(List<Level> candidates, bool preferCoop)
    {
        if (!SupportsCoopGame) return "unsupported-game-version";
        if (!coopLevel || !coopSession) return "local-coop-registration-incomplete";
        if (candidates == null || !candidates.Contains(coopLevel)) return "co-op-level-missing-from-run-list";
        return coopSession.SelectionBlocker(preferCoop);
    }

    [HarmonyPatch(typeof(MenuPageLobby), nameof(MenuPageLobby.ButtonStart))]
    private static class CoopLobbyStartPatch
    {
        private static bool Prefix()
        {
            var session = instance?.coopSession;
            return !ManagesAdmission(session) || CanLaunch(session, RunManager.instance);
        }

        private static bool ManagesAdmission(NativeRaidCoopSession session) =>
            session && GameManager.Multiplayer() && PhotonNetwork.IsMasterClient;

        private static bool CanLaunch(NativeRaidCoopSession session, RunManager run) =>
            run && !session.StartPending && !session.DispatchingStart &&
            !NativeRaidCoopSession.LeavingRoom && !CoopRaidTransitionPatch.IsRestarting(run);

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            var code = instructions.ToList();
            var stock = AccessTools.Method(typeof(RunManager), nameof(RunManager.ChangeLevel));
            var launches = code.Where(instruction => instruction.Calls(stock)).ToArray();
            var runsPlayed = AccessTools.Method(typeof(DataDirector), nameof(DataDirector.RunsPlayedAdd));
            var count = code.Where(instruction => instruction.Calls(runsPlayed)).ToArray();
            if (launches.Length != 3 || count.Length != 1 || code.IndexOf(count[0]) >= code.IndexOf(launches[0]))
                throw new InvalidOperationException("The native lobby's launch transitions have changed.");

            // Keep the stock stats receiver but count the run only when its actual transition fires.
            var data = generator.DeclareLocal(typeof(DataDirector));
            count[0].opcode = OpCodes.Stloc;
            count[0].operand = data;
            var replacement = AccessTools.Method(typeof(CoopLobbyStartPatch), nameof(Launch));
            foreach (var launch in launches)
            {
                launch.opcode = OpCodes.Ldloc;
                launch.operand = data;
                code.Insert(code.IndexOf(launch) + 1, new CodeInstruction(OpCodes.Call, replacement));
            }
            return code;
        }

        private static void Launch(RunManager run, bool completed, bool failed, RunManager.ChangeLevelType changeType,
            DataDirector data)
        {
            var session = instance?.coopSession;
            if (ManagesAdmission(session))
            {
                if (!CanLaunch(session, run)) return;
                session.ForgetAdmission();
                if (CoopRaidTransitionPatch.ChoosesRaid(run, failed, changeType) && session.WaitForRoomClose(run, Start))
                    return;
            }
            Start();

            void Start() => StartRun(run, completed, failed, changeType, data);
        }

        private static void StartRun(RunManager run, bool completed, bool failed, RunManager.ChangeLevelType changeType,
            DataDirector data)
        {
            if (!run) return;
            data.RunsPlayedAdd();
            run.ChangeLevel(completed, failed, changeType);
        }
    }

    [HarmonyPatch(typeof(RunManager), nameof(RunManager.ChangeLevel))]
    private static class CoopRaidTransitionPatch
    {
        private static readonly AccessTools.FieldRef<RunManager, bool> Restarting =
            AccessTools.FieldRefAccess<RunManager, bool>("restarting");

        internal static bool IsRestarting(RunManager run) => run && Restarting(run);

        internal static bool ChoosesRaid(RunManager run, bool failed, RunManager.ChangeLevelType changeType) =>
            run && !failed && !IsRestarting(run) && !SemiFunc.IsLevelArena(run.levelCurrent) &&
            (changeType == RunManager.ChangeLevelType.RunLevel ||
                (changeType == RunManager.ChangeLevelType.Normal && run.levelLobby && run.levelCurrent == run.levelLobby));

        private static bool Prefix(RunManager __instance, bool __0, bool __1, RunManager.ChangeLevelType __2)
        {
            var session = instance?.coopSession;
            if (!session || session.DispatchingStart || !GameManager.Multiplayer() || !PhotonNetwork.IsMasterClient ||
                !ChoosesRaid(__instance, __1, __2))
                return true;

            // The truck can enter a raid directly, including after a shop. The stock lobby start
            // wrapper already handles its own launch so the stats update stays with that transition.
            return !session.StartPending &&
                !session.WaitForRoomClose(__instance, () => __instance.ChangeLevel(__0, __1, __2));
        }
    }

    [HarmonyPatch(typeof(RunManager), "SetRunLevel")]
    private static class RaidSelectionPatch
    {
        private static readonly FieldInfo LevelsField = AccessTools.Field(typeof(RunManager), "levels");
        private static readonly FieldInfo CurrentLevel = AccessTools.Field(typeof(RunManager), "levelCurrent");

        private struct Selection
        {
            internal List<Level> Original;
            internal string Blocker;
            internal Level From;
            internal bool Multiplayer, PreferCoop, Evaluated;
            internal bool AllowCoop => Multiplayer && Blocker == null;
        }

        private static bool Prefix(RunManager __instance, ref Selection __state)
        {
            if (instance == null) return true;
            var candidates = (List<Level>)LevelsField.GetValue(__instance);
            __state.Evaluated = true;
            __state.Multiplayer = GameManager.Multiplayer();
            __state.PreferCoop = instance.preferCoop.Value;
            __state.From = __instance.levelCurrent;
            if (__state.Multiplayer)
                __state.Blocker = instance.CoopSelectionBlocker(candidates, __state.PreferCoop);

            bool allowCoop = __state.AllowCoop;
            if (allowCoop && __state.PreferCoop)
            {
                CurrentLevel.SetValue(__instance, instance.coopLevel);
                return false;
            }

            if (candidates != null)
            {
                bool multiplayer = __state.Multiplayer;
                bool Excluded(Level candidate) => (multiplayer && IsSoloLevel(candidate)) ||
                    (!allowCoop && IsCoopLevel(candidate));
                if (candidates.Any(Excluded))
                {
                    __state.Original = candidates;
                    LevelsField.SetValue(__instance, candidates.Where(candidate => !Excluded(candidate)).ToList());
                }
            }
            return true;
        }

        private static void Postfix(RunManager __instance, Selection __state)
        {
            if (!__state.Evaluated || instance == null) return;
            var selected = (Level)CurrentLevel.GetValue(__instance);
            if ((__state.Multiplayer && IsSoloLevel(selected)) || (!__state.AllowCoop && IsCoopLevel(selected)))
            {
                // Stock repeats previousRunLevel when the filtered list provides no usable candidate.
                selected = Levels.AllLevels.FirstOrDefault(IsStockRunLevel) ?? instance.stockRunFallback;
                if (!selected) throw new InvalidOperationException("No stock run level is available for this lobby.");
                CurrentLevel.SetValue(__instance, selected);
            }
            if (instance.coopSession && PhotonNetwork.IsMasterClient)
                instance.coopSession.RecordSelection(__state.AllowCoop && IsCoopLevel(selected));
            if (MapDiagnostics is { } diagnostics && __state.Multiplayer && PhotonNetwork.IsMasterClient)
            {
                var room = PhotonNetwork.CurrentRoom;
                diagnostics.LogInfo($"[Contour4 Map] Co-op selection: eligible={__state.AllowCoop}, " +
                    $"preferCoop={__state.PreferCoop}, selected={(selected ? selected.name : "none")}, " +
                    $"reason={__state.Blocker ?? (__state.PreferCoop ? "host-priority" : "normal-pool")}, " +
                    $"from={(__state.From ? __state.From.name : "none")}, completed={__instance.levelsCompleted}, " +
                    $"actors={room?.PlayerCount ?? 0}, master={PhotonNetwork.MasterClient?.ActorNumber ?? 0}, " +
                    $"{NativeRaidCoopSession.LocalBuild}.");
            }
        }

        private static void Finalizer(RunManager __instance, Selection __state)
        {
            if (__state.Original != null) LevelsField.SetValue(__instance, __state.Original);
        }
    }
}
