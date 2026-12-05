using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Contour4.NativeRaid.Runtime;
using Contour4.Procedural.Catalog;
using UnityEngine;

namespace SpaceJourney
{
    internal sealed class RoomPrefabBundle : IDisposable
    {
        internal const string BundleName = "contour4-rooms.bundle";
        internal const string PreparedBundleName = "contour4-prepared-modules.bundle";
        internal RaidRoomPrefabs Prefabs { get; }
        private readonly AssetBundle bundle;
        private readonly AssetBundle preparedBundle;
        private readonly L03RoomPack portalLab;

        private RoomPrefabBundle(AssetBundle bundle, AssetBundle preparedBundle, L03RoomPack portalLab, RaidRoomPrefabs prefabs)
        {
            this.bundle = bundle;
            this.preparedBundle = preparedBundle;
            this.portalLab = portalLab;
            Prefabs = prefabs;
        }

        internal static RoomPrefabBundle Load(string path, string preparedPath = null, bool requireWear = false)
        {
            AssetBundle bundle = Open(path);
            AssetBundle preparedBundle = null;
            L03RoomPack portalLab = null;
            try
            {
                GameObject receiving = Require<GameObject>(bundle, RaidRoomPrefabs.ReceivingAsset);
                GameObject receivingWithoutResearch = Require<GameObject>(bundle, RaidRoomPrefabs.ReceivingWithoutResearchAsset);
                Dictionary<string, RaidRoomPrefabs.PreparedModule> prepared = null;
                if (preparedPath != null)
                {
                    preparedBundle = Open(preparedPath);
                    var expected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var actual = new HashSet<string>(preparedBundle.GetAllAssetNames(), StringComparer.OrdinalIgnoreCase);
                    prepared = new Dictionary<string, RaidRoomPrefabs.PreparedModule>(StringComparer.Ordinal);
                    foreach (var module in ModuleCatalog.Rooms())
                    {
                        string asset = RaidRoomPrefabs.PreparedAsset(module.Id);
                        string prefab = asset + ".prefab", catalog = asset + "-catalog.json", loot = asset + "-loot.json";
                        if (module.Id == PortalPrototypeLab.Id && !actual.Contains(prefab) &&
                            !actual.Contains(catalog) && !actual.Contains(loot))
                        {
                            string companion = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(preparedPath)), L03RoomPack.FileName);
                            portalLab = L03RoomPack.TryLoad(companion, module, Debug.LogError);
                            if (portalLab != null) prepared.Add(module.Id, portalLab.Module);
                            continue;
                        }
                        expected.Add(prefab);
                        expected.Add(catalog);
                        expected.Add(loot);
                        var source = Require<GameObject>(preparedBundle, prefab);
                        var contract = Require<TextAsset>(preparedBundle, catalog);
                        var descriptions = Require<TextAsset>(preparedBundle, loot);
                        if (module.Id == PortalPrototypeLab.Id)
                        {
                            L03RoomPack.ValidateMetadata(contract.text, descriptions.text);
                            L03RoomPack.ValidateChamberLight(source);
                        }
                        prepared.Add(module.Id, new RaidRoomPrefabs.PreparedModule(module, source, contract, descriptions));
                    }
                    if (!expected.SetEquals(actual))
                        throw new InvalidOperationException("The prepared bundle entry list differs from the module catalog.");
                }
                var prefabs = new RaidRoomPrefabs(receiving, receivingWithoutResearch, prepared);
                var wear = bundle.LoadAsset<Shader>(RoomSurfaceWear.ShaderPath);
                if (wear)
                    RoomSurfaceWear.Configure(wear, Require<Texture2D>(bundle, RoomSurfaceWear.FloorPath),
                        Require<Texture2D>(bundle, RoomSurfaceWear.PlasterPath), Require<Texture2D>(bundle, RoomSurfaceWear.EnamelPath));
                else if (requireWear)
                    throw new InvalidOperationException($"{bundle.name} is missing {RoomSurfaceWear.ShaderPath}.");
                return new RoomPrefabBundle(bundle, preparedBundle, portalLab, prefabs);
            }
            catch
            {
                portalLab?.Abort();
                bundle.Unload(true);
                if (preparedBundle) preparedBundle.Unload(true);
                throw;
            }
        }

        private static AssetBundle Open(string path)
        {
            var bundle = AssetBundle.LoadFromFile(path);
            return bundle ? bundle : throw new InvalidOperationException($"Unable to load the authored Contour-4 rooms from {path}.");
        }

        private static T Require<T>(AssetBundle bundle, string assetName) where T : UnityEngine.Object
        {
            var asset = bundle.LoadAsset<T>(assetName);
            return asset ? asset : throw new InvalidOperationException($"{bundle.name} is missing {assetName}.");
        }

        public void Dispose()
        {
            RoomSurfaceWear.Configure(null, null, null, null);
            portalLab?.Dispose();
            if (preparedBundle) preparedBundle.Unload(false);
            if (bundle) bundle.Unload(false);
        }
    }
}
