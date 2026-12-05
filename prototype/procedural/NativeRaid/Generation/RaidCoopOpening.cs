using System;
using System.Collections.Generic;
using System.Linq;
using Contour4.Procedural.Catalog;

namespace Contour4.NativeRaid.Runtime
{
    internal sealed partial class RaidPlan
    {
        internal IReadOnlyList<FreightLink> CoopOpeningFreight { get; private set; } = Array.Empty<FreightLink>();
        internal string CoopOpeningReport { get; private set; }

        private Room AttachCoopOpening(Room dispatch)
        {
            var receiving = FreightServiceRoom.Create(FreightServiceRoom.SampleReceiving, portal: false);
            var service = FreightServiceRoom.Create(FreightServiceRoom.InstrumentService, portal: false);
            // The catalog reserves both far exits for its optional portals by default.
            // The opening spine explicitly spends that socket on a physical connection.
            var storage = SampleStorage.CreateWithFreightExit();
            var calibration = CalibrationSector.CreateWithFreightExit();
            var shaft = ShaftPlant.Create();
            var observation = ObservationLab.Create();
            var attempts = new List<string>();
            attempts.Add(BranchAdmission(shaft));
            attempts.Add(BranchAdmission(observation));
            bool reserveShaft = StableOpeningRank(shaft.Id) % 4 == 0 &&
                canPrepare?.Invoke(new Room(shaft, planningSpace, planningSpace, NextRoomIndex, draft: true)) == true;

            var layouts = new[] { receiving, service }
                .SelectMany(second => new[] { storage, calibration }.Select(third =>
                    (Second: second, Third: third, Id: second.Id + "/" + third.Id)))
                .OrderBy(layout => StableOpeningRank(layout.Id))
                .ThenBy(layout => layout.Id, StringComparer.Ordinal);
            var entry = new End(dispatch, dispatch.Dock("east"));
            foreach (var (second, third, id) in layouts)
            {
                string thirdOut = third == storage ? "sample-door" : "equipment-exit";
                if (!CartPassage(second, "west", "east") || !CartPassage(third, "main-entry", thirdOut))
                {
                    attempts.Add(id + " lacked an authored cart route between compatible physical docks");
                    continue;
                }
                var remote = FreightServiceRoom.Create(second == receiving
                    ? FreightServiceRoom.InstrumentService : FreightServiceRoom.SampleReceiving, portal: true,
                    researchOpening: FreightServiceRoom.ResearchOpening.FreightSpur);
                var branch = third == storage ? CalibrationSector.Create() : SampleStorage.Create();
                Room shortcut = null;
                Room research = null;
                string rejected = "dispatch or first two freight joints did not fit";
                string shaftResult = null;
                bool attached = TryAttach(new[] { entry }, second, "west", out _, initialUp: true,
                    placeNext: first => TryAttach(new[] { new End(first, first.Dock("east")) }, third,
                        "main-entry", out _, initialUp: true, placeNext: next =>
                        {
                            var onward = new End(next, next.Dock(thirdOut));
                            rejected = "research station or displaced " + branch.Id + " did not fit";
                            if (reserveShaft && TryShaftSpine(onward, first)) return true;
                            return CoopOpeningTransits().OrderBy(transit => StableOpeningRank(transit.Module.Id + "/" + transit.Entry))
                                .ThenBy(transit => transit.Module.Id, StringComparer.Ordinal)
                                .ThenBy(transit => transit.Entry, StringComparer.Ordinal)
                                .Any(transit => TryAttach(new[] { onward }, transit.Module, transit.Entry, out _, initialUp: true,
                                    placeNext: corridor => TryAttach(new[] { new End(corridor, corridor.Dock(transit.Exit)) },
                                        remote, "west", out shortcut, initialUp: true,
                                        placeNext: endpoint => PlaceDisplaced(first, endpoint))));
                        }));
                if (!attached)
                {
                    if (shaftResult != null) attempts.Add(shaftResult);
                    attempts.Add(id + " rejected: " + rejected);
                    continue;
                }

                if (shaftResult != null) attempts.Add(shaftResult);
                CoopOpeningFreight = FreightFromTruck(research ?? shortcut);
                CoopOpeningReport = "opening=" + id + ", freight=" +
                    string.Join(" > ", CoopOpeningFreight.Select(link =>
                        $"{link.From.Room.Index}/{link.From.Dock.Id}-{link.To.Room.Index}/{link.To.Dock.Id}")) +
                    ", admissions=" + string.Join(" | ", attempts);
                return shortcut;

                bool TryShaftSpine(End onward, Room first)
                {
                    bool joined = false, flat = false, portalStation = false;
                    if (TryAttach(new[] { onward }, shaft, "freight-entry", out research, initialUp: true, placeNext: _ =>
                    {
                        joined = true;
                        if (!TryUpdateCoopPlanar()) return false;
                        flat = true;
                        var exits = StableExits(UprightCoopExits().Where(end => end.Room != dispatch), remote.Id);
                        return TryAttach(exits, remote, "west", out shortcut, initialUp: true, placeNext: endpoint =>
                        {
                            portalStation = true;
                            return PlaceDisplaced(first, endpoint);
                        });
                    }))
                    {
                        shaftResult = id + " prepared shaft branch accepted";
                        return true;
                    }
                    shaftResult = id + " prepared shaft branch rejected: " + (!joined ? "dock or physical volume did not fit" :
                        !flat ? "its landings did not fit the planning chart" :
                        !portalStation ? "the separate portal station did not fit" : "displaced room or gravity wing did not fit");
                    return false;
                }

                bool PlaceDisplaced(Room first, Room endpoint)
                {
                    var exits = UprightCoopExits().Where(end => end.Room != dispatch);
                    var preferred = branch == storage ? first : endpoint;
                    var ordered = StableExits(exits, branch.Id).OrderBy(end => end.Room != preferred);
                    return TryAttach(ordered, branch, "main-entry", out _, initialUp: true, placeNext: _ =>
                    {
                        rejected = "gravity wing or its flat-map chart did not fit";
                        return TryAttachCoopGravityWing(dispatch);
                    });
                }
            }
            throw new PlacementException($"Co-op cannot fit a first-level freight route for seed {Seed}, attempt {Attempt}. " +
                string.Join(" | ", attempts));
        }

        private FreightLink[] FreightFromTruck(Room destination)
        {
            var route = new Stack<FreightLink>();
            for (var room = destination; room != Entrance.Room; room = inbound[room].From.Room)
                route.Push(inbound[room]);
            return route.ToArray();
        }

        private string BranchAdmission(GrayModule module)
        {
            var freightDocks = module.ExternalDocks.Where(dock => IsFreightDock(dock) && (dock.Use & DockUse.DoorPortal) == 0).ToArray();
            if (freightDocks.Length >= 2)
                return module.Id + " has at least two physical cart docks";
            bool prepared = canPrepare?.Invoke(new Room(module, planningSpace, planningSpace, NextRoomIndex, draft: true)) == true;
            if (module.Id == "observation-lab")
                return module.Id + " branch only after the research unlock (one free physical cart dock)";
            return module.Id + (prepared
                ? " eligible as a prepared branch (upper exit admits hand cargo)"
                : " branch unavailable (prepared prefab missing)");
        }

        private IEnumerable<End> StableExits(IEnumerable<End> exits, string key) =>
            exits.OrderBy(end => StableOpeningRank(key + "/" + end.Room.Module.Id + "/" + end.Dock.Id))
                .ThenBy(end => end.Room.Module.Id, StringComparer.Ordinal)
                .ThenBy(end => end.Dock.Id, StringComparer.Ordinal)
                .ThenBy(end => end.Room.Index);

        private static bool CartPassage(GrayModule module, string entry, string exit) =>
            module.ExternalDocks.Where(IsFreightDock).Count(dock => dock.Id == entry || dock.Id == exit) == 2 &&
            module.Routes.Any(route => route.Cargo == Cargo.Cart && route.From == entry && route.To == exit);

        private static bool IsFreightDock(Dock dock) => dock.MaxCargo == Cargo.Cart && (dock.Use & DockUse.Physical) != 0;

        private uint StableOpeningRank(string key)
        {
            unchecked
            {
                uint hash = (uint)Seed ^ ((uint)Attempt * 0x9e3779b9u) ^ 2166136261u;
                foreach (char c in key) hash = (hash ^ c) * 16777619u;
                hash ^= hash >> 16;
                hash *= 0x7feb352du;
                hash ^= hash >> 15;
                hash *= 0x846ca68bu;
                return hash ^ (hash >> 16);
            }
        }
    }
}
