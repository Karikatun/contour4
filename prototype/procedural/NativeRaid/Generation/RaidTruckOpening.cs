using System;
using System.Collections.Generic;
using System.Linq;
using Contour4.Procedural.Catalog;
using UnityEngine;


namespace Contour4.NativeRaid.Runtime
{
    internal sealed partial class RaidPlan
    {
        // Catalog geometry is dressed in place during assembly. Cache only the entry contract
        // and factory; every placed room must own fresh geometry and plugs.
        private sealed class OpeningModule
        {
            internal string Id, Entry;
            internal string[] Exits;
            internal int Unlock;
            internal bool Service, InternalPortals;
            internal Func<GrayModule> Create;
            internal HaulRoute[] Routes;
            internal OpeningModule[] Orientations;
        }

        private static readonly Lazy<OpeningModule[]> OpeningCatalog = new(BuildOpeningCatalog);

        private static OpeningModule[] BuildOpeningCatalog()
        {
            var unlocks = CatalogBranches.ToDictionary(branch => branch.Module().Id, branch => branch.Unlock);
            unlocks["sample-storage-narrow"] = 2;
            unlocks["observation-lab"] = 3;
            unlocks["observation-lab-broken-floor"] = 5;
            var measured = RaidTruckRoutes.Load();
            var modules = new List<OpeningModule>();
            var factories = ModuleCatalog.Factories(freightThrough: true).Concat(FreightServiceRoom.Purposes
                .Select<string, Func<GrayModule>>(id => () => FreightServiceRoom.Create(id, false)));
            foreach (var create in factories)
            {
                GrayModule module = create();
                if (!measured.TryGetValue(module.Id, out var survey)) continue;
                string family = SphericalChamber.IsVariant(module.Id) ? SphericalChamber.Id : module.Id;
                var orientations = survey.Select(lane => new OpeningModule { Id = module.Id, Entry = lane.Entry, Exits = lane.Routes.Select(r => r.To).ToArray(),
                    Create = create, Routes = lane.Routes,
                    Unlock = unlocks.TryGetValue(family, out int level) ? level : module.Difficulty,
                    Service = FreightServiceRoom.Purposes.Contains(module.Id), InternalPortals = module.InternalPortals.Count != 0 }).ToArray();
                orientations[0].Orientations = orientations;
                modules.Add(orientations[0]);
            }
            return modules.OrderBy(module => module.Id, StringComparer.Ordinal).ToArray();
        }

        private Room PlaceOpening(bool portal, FreightServiceRoom.ResearchOpening opening, bool allowMaintenance)
        {
            foreach (var module in OpeningCatalog.Value.Where(module => module.Unlock <= CompletedLevels &&
                (allowMaintenance || module.Id != MaintenanceTrench.Id) && (!module.InternalPortals || !UsesGroundedLayout))
                .OrderBy(module => StableOpeningRank("truck/" + module.Id)))
            foreach (var choice in module.Orientations.Skip(Attempt % module.Orientations.Length)
                .Concat(module.Orientations.Take(Attempt % module.Orientations.Length)))
            {
                var shape = choice.Service ? FreightServiceRoom.Create(choice.Id, portal, researchOpening: opening) : choice.Create();
                if (!choice.Service && canPrepare?.Invoke(new Room(shape, planningSpace, planningSpace, 0, draft: true)) != true) continue;
                // A reserved portal must never be promoted into a physical truck connection.
                var entry = shape.ExternalDocks.Single(dock => dock.Id == choice.Entry);
                bool reservedFreightSpur = choice.Service && portal &&
                    opening == FreightServiceRoom.ResearchOpening.FreightSpur;
                var exits = reservedFreightSpur
                    ? choice.Exits.Where(id => id != FreightServiceRoom.FreightDoor).ToArray()
                    : choice.Exits;
                if (reservedFreightSpur && (entry.Id == FreightServiceRoom.FreightDoor || !exits.Contains("east")))
                    continue;
                // Keep the measured opening and the original wall. The physical role is now
                // backed by the furnished rolling route, including sockets previously used for hand cargo.
                for (int i = 0; i < shape.Docks.Count; i++)
                {
                    Dock dock = shape.Docks[i];
                    if (dock.Id != choice.Entry && !exits.Contains(dock.Id)) continue;
                    if (!RaidTruckRoutes.FitsOpening(dock.Opening.X, dock.Opening.Y))
                        throw new InvalidOperationException($"Stale truck doorway dimensions: {shape.Id}/{dock.Id}.");
                    shape.Docks[i] = new Dock(dock.Id, dock.FloorId, dock.Threshold, DockUse.Physical,
                        dock.Opening, dock.MapPoint, Cargo.Cart, dock.PlugId);
                }
                entry = shape.ExternalDocks.Single(dock => dock.Id == choice.Entry);
                Quaternion rotation = planningSpace.rotation * Quaternion.LookRotation(Vector3.left, Vector3.up) *
                    Quaternion.Inverse(Quaternion.LookRotation(Vector(entry.Threshold.Forward), Vector(entry.Threshold.Up)));
                var frame = new Pose(planningSpace.position - rotation * Vector(entry.Threshold.Position), rotation);
                var first = new Room(shape, frame, planningSpace, 0, drafting) { OpeningRoutes = choice.Routes };
                if (!drafting && !AboveCoopRecoveryFloor(first.Volume)) continue;
                // Every later attachment to this room must use its certified starter lanes,
                // including optional branches planned after the first continuation.
                openingFreightExits = exits;
                Entrance = new End(first, entry);
                first.OpenPlugs.Add(entry.PlugId);
                rooms.Add(first);
                if (choice.Service) return first;

                // Staff the first freight junction downstream of a catalog through-room. Its
                // separate research door remains available even when the truck room has none.
                foreach (string exit in exits.OrderBy(id => StableOpeningRank(choice.Id + "/" + id)))
                {
                    var source = new End(first, first.Dock(exit));
                    foreach (string purpose in FreightServiceRoom.Purposes.OrderBy(id => StableOpeningRank("hub/" + id)))
                    {
                        var hub = FreightServiceRoom.Create(purpose, portal, researchOpening: opening);
                        Dock west = hub.ExternalDocks.Single(dock => dock.Id == "west");
                        // The grounded layout uses a flush joint. The later gravity layout
                        // counts the truck as the first same-plane neighbor and fits a freight fold.
                        foreach (var placement in Attachments(source, hub, west, initialUp: UsesGroundedLayout, longLink: false))
                        {
                            if (UsesGroundedLayout && placement.Fold != null) continue;
                            openingHubIndex = placement.Target.Index;
                            return Commit(source, new End(placement.Target, west), placement.Fold);
                        }
                    }
                }
                rooms.Remove(first);
            }
            throw new PlacementException($"The truck apron has no compatible grounded freight continuation in seed {Seed}.");
        }
    }
}
