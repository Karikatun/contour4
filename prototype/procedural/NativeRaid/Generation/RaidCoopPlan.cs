using System;
using System.Collections.Generic;
using System.Linq;
using Contour4.Procedural.Catalog;
using UnityEngine;

namespace Contour4.NativeRaid.Runtime
{
    internal sealed partial class RaidPlan
    {
        // Stock PlayerAvatar.Update recovers both the avatar and tumble body below this world height.
        private const float CoopPlayerRecoveryY = -100f;

        internal static RaidPlan GenerateCoop(int seed, Pose start, int completedLevels, Func<Room, bool> canPrepare = null)
        {
            if (Vector3.Dot(start.rotation * Vector3.up, Vector3.up) < .9999f)
                throw new PlacementException("Co-op needs an upright stock start.");
            const int attempts = 16;
            for (int attempt = 0; ; attempt++)
            {
                try { return new RaidPlan(seed, start, completedLevels, attempt, canPrepare); }
                catch (PlacementException) when (attempt + 1 < attempts) { }
            }
        }

        private RaidPlan(int seed, Pose start, int completedLevels, int attempt, Func<Room, bool> canPrepare)
        {
            Seed = seed;
            CompletedLevels = completedLevels;
            Attempt = attempt;
            IsCoop = true;
            UsesGroundedLayout = true;
            this.canPrepare = canPrepare;
            sphereBranches = BothSphereBranches;
            planningSpace = start;
            random = unchecked((uint)seed + (uint)attempt * 0x85ebca6bu);

            var researchOpening = completedLevels == 0
                ? FreightServiceRoom.ResearchOpening.FreightSpur : FreightServiceRoom.ResearchOpening.Standard;
            var dispatch = PlaceOpening(portal: true, researchOpening, allowMaintenance: true);
            Room shortcut = null;
            int target = CatalogCapacity(completedLevels);
            int remaining = 0;
            if (completedLevels == 0)
                shortcut = AttachCoopOpening(dispatch);
            else
            {
                var receiving = AttachFreightCluster(dispatch, receivingPortal: false);
                var service = FreightServiceRoom.Create(FreightServiceRoom.InstrumentService, portal: true);
                var receivingExits = Exits().Where(end => end.Room == receiving).ToArray();
                if (!TryAttach(receivingExits, StraightCorridor.Create(longForm: Next(2) == 0), "west", out _, initialUp: true,
                    placeNext: corridor => TryAttach(new[] { new End(corridor, corridor.Dock("east")) },
                        service, "west", out shortcut, initialUp: true)))
                    throw new PlacementException($"Co-op cannot fit the shortcut branch in seed {Seed}, attempt {Attempt}.");
                remaining = target - rooms.Count;
                var researchExits = UprightCoopExits().Where(end => end.Room != dispatch &&
                    (end.Room != shortcut || end.Dock.Id != "east"));
                if (!TryAttachCoopResearchRoom(researchExits, CalibrationSector.Create(), "main-entry"))
                    throw new PlacementException($"Co-op cannot fit the calibration sector in seed {Seed}, attempt {Attempt}.");
                AttachCoopGravityWing(dispatch);
            }
            // Keep a straight, expandable freight frontier in reserve if a compact layout cannot
            // hold every station. This still uses the original seed, progression and shortcut.
            bool freightSpine = attempt >= 4;
            var spine = shortcut;
            int quotas = RaidExtraction.AdditionalCount(target);
            while (remaining-- > 0)
            {
                if (freightSpine)
                {
                    var onward = new[] { new End(spine, spine.Dock("east")) };
                    if (TryAttach(onward, JunctionCorridor.Create(), "west", out spine, initialUp: true,
                            placeNext: _ => TryUpdateCoopPlanar())) continue;
                    throw new PlacementException($"Co-op cannot extend the reserved freight spine in seed {Seed}, attempt {Attempt}.");
                }
                var exits = UprightCoopExits().OrderBy(end => Next(int.MaxValue)).ToArray();
                var choices = new[]
                {
                    FreightServiceRoom.Create(FreightServiceRoom.InstrumentService, portal: false),
                    ElbowCorridor.Create(),
                    JunctionCorridor.Create(),
                    StraightCorridor.Create(longForm: Next(2) == 0),
                };
                if (!choices.OrderBy(Instances).Any(module => TryAttach(exits, module, "west", out _, initialUp: true,
                        placeNext: _ => TryUpdateCoopPlanar())))
                    throw new PlacementException($"Co-op cannot extend the freight tree in seed {Seed}, attempt {Attempt}.");
            }

            if (!TryAttachOriginalQuotas(quotas, new List<Room>(quotas)))
                throw new PlacementException($"Co-op cannot fit {quotas} ordinary quotas in seed {Seed}, attempt {Attempt}.");
            string researchDock = FreightServiceRoom.ResearchDock(researchOpening);
            var firstDoor = new End(dispatch, dispatch.Dock(researchDock));
            var lastDoor = new End(shortcut, shortcut.Dock(researchDock));
            AddPortal(firstDoor, lastDoor);

            if (completedLevels > 0) TryAttachPreparedCoopRoom(ShaftPlant.Create(), "freight-entry");
            if (target >= 8) TryAttachPreparedCoopRoom(ObservationLab.Create(), "freight-entry");
            AddCatalogBranches();
        }

        private bool TryAttachPreparedCoopRoom(GrayModule module, string entry)
        {
            if (canPrepare == null || !canPrepare(new Room(module, planningSpace, planningSpace, NextRoomIndex, draft: true)))
                return false;
            var exits = UprightCoopExits().Where(end => end.Room != Entrance.Room).ToArray();
            return TryAttachCoopResearchRoom(exits, module, entry) ||
                TryAttach(exits, StraightCorridor.Create(longForm: true), "west", out _, initialUp: true,
                    placeNext: corridor => TryAttachCoopResearchRoom(new[] { new End(corridor, corridor.Dock("east")) }, module, entry));
        }

        private bool TryAttachCoopResearchRoom(IEnumerable<End> exits, GrayModule module, string entry)
        {
            return TryAttach(exits.OrderBy(end => Next(int.MaxValue)).ToArray(), module, entry, out _, initialUp: true,
                placeNext: _ => TryUpdateCoopPlanar());
        }

        private IEnumerable<End> UprightCoopExits() => Exits().Where(end => Vector3.Dot(end.Up, Entrance.Up) > .999f &&
            HasUprightFreightRoute(end.Room));

        private bool HasUprightFreightRoute(Room room)
        {
            while (room != Entrance.Room)
            {
                if (!inbound.TryGetValue(room, out var link) || link.Fold != null ||
                    link.To.Dock.MaxCargo != Cargo.Cart || Vector3.Dot(link.To.Up, Entrance.Up) < .999f) return false;
                room = link.From.Room;
            }
            return true;
        }

        private void AttachCoopGravityWing(Room dispatch)
        {
            if (!TryAttachCoopGravityWing(dispatch))
                throw new PlacementException($"Co-op cannot fit the gravity wing in seed {Seed}, attempt {Attempt}.");
        }

        private bool TryAttachCoopGravityWing(Room dispatch)
        {
            var sources = Exits().Where(end => Parallel(end.Up, Entrance.Up))
                .OrderBy(end => CompletedLevels == 0 || end.Room == dispatch ? 0 : 1)
                .ThenBy(_ => Next(int.MaxValue)).ToArray();
            var transits = (CompletedLevels == 0 ? CoopOpeningTransits() :
                    CorridorTransits().Select(transit => (transit.Module, Entry: "west", transit.Exit)))
                .OrderBy(_ => Next(int.MaxValue)).ToArray();
            var destinations = StaffedRooms(portal: false, instrumentFirst: Next(2) == 0).ToArray();
            foreach (var (transit, entry, exit) in transits)
            {
                // The first deck physically changes frame. The adjoining service room extends the
                // new floor and gives players a destination with working cabinets and loot sites.
                if (TryAttach(sources, transit, entry, out _, requireFold: true,
                    placeNext: corridor => CompleteWing(corridor, exit)))
                    return true;
            }
            return false;

            bool CompleteWing(Room corridor, string exit)
            {
                var source = new[] { new End(corridor, corridor.Dock(exit)) };
                return destinations.Any(room => TryAttach(source, room, "west", out _,
                    placeNext: destination => Vector3.Dot(destination.Up, Entrance.Up) < .999f && TryUpdateCoopPlanar()));
            }
        }

        private static IEnumerable<(GrayModule Module, string Entry, string Exit)> CoopOpeningTransits()
        {
            yield return (StraightCorridor.Create(), "west", "east");
            yield return (StraightCorridor.Create(longForm: true), "west", "east");
            var elbow = ElbowCorridor.Create();
            yield return (elbow, "west", "north");
            yield return (elbow, "north", "west");
        }

        private bool AboveCoopRecoveryFloor(Bounds volume)
        {
            Vector3 axis = Quaternion.Inverse(planningSpace.rotation) * Vector3.up;
            var magnitude = new Vector3(Mathf.Abs(axis.x), Mathf.Abs(axis.y), Mathf.Abs(axis.z));
            float bottom = planningSpace.position.y + Vector3.Dot(axis, volume.center) - Vector3.Dot(magnitude, volume.extents);
            return bottom > CoopPlayerRecoveryY + RaidAssembly.Character.Height;
        }

        private bool TryUpdateCoopPlanar()
        {
            if (!RaidPlanarLayout.TryCreate(this, out var planar)) return false;
            Planar = planar;
            return true;
        }
    }
}
