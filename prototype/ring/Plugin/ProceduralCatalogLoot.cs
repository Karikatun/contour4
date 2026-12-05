using Contour4.NativeRaid;
using System;
using System.Collections.Generic;
using Contour4.NativeRaid.Runtime;
using Contour4Valuables;
using Photon.Pun;
using REPOLib.Modules;
using UnityEngine;

namespace SpaceJourney;

internal static class ProceduralCatalogLoot
{
    internal static void Prepare(RaidAssembly raid)
    {
        RaidCatalogSites.Validate(raid);
        if (!raid.Plan.IsCoop) return;

        var budget = raid.gameObject.AddComponent<NativeRaidCatalogBudget>();
        budget.Spawn = Spawn;
        foreach (var site in RaidCatalogSites.Sites(raid))
        {
            var preset = ValuableApi.GetPrefab(Key(site)).GetComponent<ValuableObject>().valuePreset;
            budget.PlannedCount++;
            budget.PlannedMaximumDollars += Mathf.FloorToInt(preset.valueMax);
        }
    }

    internal static void Spawn(RaidAssembly raid)
    {
        if (!SemiFunc.IsMasterClientOrSingleplayer()) return;
        Physics.SyncTransforms();
        if (raid.TryGetComponent<NativeRaidCatalogBudget>(out var budget))
        {
            SpawnCoop(raid, budget);
            return;
        }

        var staged = new List<GameObject>();
        try
        {
            foreach (var site in RaidCatalogSites.Sites(raid))
                staged.Add(SpawnAtSite(raid, site));
        }
        catch
        {
            foreach (var item in staged)
                if (item) UnityEngine.Object.Destroy(item);
            throw;
        }
    }

    private static void SpawnCoop(RaidAssembly raid, NativeRaidCatalogBudget budget)
    {
        var staged = new List<(GameObject Item, int ViewId)>();
        var valuables = new List<ValuableObject>();
        var stockRandom = UnityEngine.Random.state;
        bool committed = false;
        bool spawnFailed = false;
        try
        {
            foreach (var site in RaidCatalogSites.Sites(raid))
            {
                string key = Key(site);
                var prefab = ValuableApi.GetPrefab(key);
                var placement = RaidCatalogSites.Placement(raid, site, key);
                if (!RaidLootPrefab.Fits(prefab, placement, new Pose(site.position, site.rotation)))
                {
                    Skip(site, "prefab does not fit");
                    continue;
                }
                if (!NetworkPrefabs.TryGetNetworkPrefabRef("Valuables/Contour4 " + key, out var reference) ||
                    reference.Prefab != prefab)
                {
                    Skip(site, "catalog network prefab is unavailable");
                    continue;
                }

                // The internal tag excludes this early manual room spawn from stock
                // ordinary readiness on every peer. Native pricing still runs.
                var item = NetworkPrefabs.SpawnNetworkPrefab(reference, site.position, site.rotation, 0,
                    new object[] { NativeRaidLoot.EarlyCatalogTag });
                if (!item)
                {
                    Skip(site, "spawn returned no object");
                    continue;
                }
                staged.Add((item, item.TryGetComponent<PhotonView>(out var view) ? view.ViewID : 0));
                if (!item.TryGetComponent<ValuableObject>(out var valuable) || !NativeRaidCatalogBudget.TrySetSpawnPrice(valuable))
                {
                    Debug.LogWarning($"[Contour4 Procedural] Catalog batch cancelled for seed {raid.Plan.Seed}: invalid price at {site.name}.");
                    return;
                }
                valuables.Add(valuable);
                Debug.Log($"[Contour4 Procedural] Catalog spawn {site.name}; seed={raid.Plan.Seed}; position={site.position:F3}.");
            }
            budget.Commit(valuables.ToArray());
            committed = true;
        }
        catch
        {
            spawnFailed = true;
            throw;
        }
        finally
        {
            UnityEngine.Random.state = stockRandom;
            if (!committed)
            {
                try
                {
                    var cleanupError = RollbackNetworkItems(staged);
                    if (cleanupError != null && !spawnFailed)
                        throw new InvalidOperationException("The entire catalog batch could not be removed.", cleanupError);
                }
                catch (Exception cleanupError) when (spawnFailed) { Debug.LogException(cleanupError); }
                finally { budget.Rollback(); }
            }
        }

        void Skip(Transform site, string reason) =>
            Debug.LogWarning($"[Contour4 Procedural] Skipped catalog site {site.name}; seed={raid.Plan.Seed}: {reason}.");
    }

    private static Exception RollbackNetworkItems(List<(GameObject Item, int ViewId)> staged)
    {
        Exception failure = null;
        foreach (var (item, viewId) in staged)
        {
            try
            {
                if (item) PhotonNetwork.Destroy(item);
                if (viewId <= 0 || PhotonView.Find(viewId))
                    throw new InvalidOperationException($"Catalog rollback could not confirm removal of Photon view {viewId}.");
            }
            catch (Exception error) { Record(error); }

            try { if (item) item.SetActive(false); }
            catch (Exception error) { Record(error); }
        }
        return failure;

        void Record(Exception error)
        {
            failure ??= error;
            Debug.LogException(error);
        }
    }

    private static GameObject SpawnAtSite(RaidAssembly raid, Transform site)
    {
        string key = Key(site);
        var placement = RaidCatalogSites.Placement(raid, site, key);
        if (!RaidLootPrefab.Fits(ValuableApi.GetPrefab(key), placement, new Pose(site.position, site.rotation)))
            throw new InvalidOperationException("Procedural catalog prefab does not fit site " + site.name);
        var item = ValuableApi.Spawn(key, site.position, site.rotation);
        if (!item) throw new InvalidOperationException("Procedural catalog spawn failed: " + site.name);
        // Network-created props retain their native parent and gravity configuration.
        Debug.Log($"[Contour4 Procedural] Catalog spawn {site.name}; seed={raid.Plan.Seed}; position={site.position:F3}.");
        return item;
    }

    private static string Key(Transform site) => site.name.Substring("valuable__".Length);
}
