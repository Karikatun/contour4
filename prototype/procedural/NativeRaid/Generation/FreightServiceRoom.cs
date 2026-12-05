using System.Linq;
using System.Numerics;
using Contour4.Procedural;
using Contour4.Procedural.Catalog;
using static Contour4.Procedural.Catalog.GrayBuilder;

namespace Contour4.NativeRaid.Runtime
{
    internal static class FreightServiceRoom
    {
        internal const string Dispatch = "freight-dispatch";
        internal const string Sorting = "freight-sorting";
        internal const string Loading = "freight-loading";
        internal const string InstrumentService = "instrument-service";
        internal const string SampleReceiving = "sample-receiving";
        internal const string ResearchDoor = "research-door";
        internal const string CartParking = "protected-cart-parking";
        internal const string FreightDoor = "spur";

        internal enum ResearchOpening
        {
            Standard,
            FreightSpur
        }

        internal static string ResearchDock(ResearchOpening opening) =>
            opening == ResearchOpening.FreightSpur ? FreightDoor : ResearchDoor;

        internal static readonly string[] Purposes = { Dispatch, Sorting, Loading, InstrumentService, SampleReceiving };

        internal static uint OpeningSeed(int seed)
        {
            uint value = unchecked((uint)seed);
            value ^= value >> 16;
            value = unchecked(value * 0x7feb352du);
            return value ^ (value >> 15);
        }

        internal static GrayModule Create(string purpose, bool portal, bool portalAnnex = false,
            ResearchOpening researchOpening = ResearchOpening.Standard)
        {
            float length = purpose switch { Sorting => 15f, Loading => 13f, Dispatch => 11f, _ => 9.25f };
            float halfWidth = purpose switch { Sorting => 5.875f, Loading => 5.125f, _ => 4.375f };
            float center = length / 2f;
            const float turnRadius = 2.85f;
            var room = new GrayBuilder(purpose, halfWidth * 2f, length);
            room.Floor("ground", 0, length, 0, -halfWidth, halfWidth);
            room.Roof(0, length, Height, -halfWidth, halfWidth);
            var west = room.Door("west", "ground", Pose(0, 0, 0, -Vector3.UnitX),
                portalAnnex ? Cargo.Hand : Cargo.Cart, portalAnnex ? DockUse.DoorPortal : DockUse.Physical);
            var east = room.Door("east", "ground", Pose(length, 0, 0), Cargo.Cart);
            bool freightPortal = portal && researchOpening == ResearchOpening.FreightSpur;
            bool handPortal = portal && !freightPortal;
            // Reserve the existing full-size spur before the freight tree places rooms.
            var spur = room.Door(FreightDoor, "ground", Pose(center, 0, halfWidth, Vector3.UnitZ), Cargo.Cart,
                freightPortal ? DockUse.DoorPortal : DockUse.Physical);
            var supply = purpose == InstrumentService
                ? room.Door("supply", "ground", Pose(center, 0, -halfWidth, -Vector3.UnitZ), Cargo.Cart)
                : null;
            room.Wall("west-wall", west.Threshold, halfWidth, Height, west);
            room.Wall("east-wall", east.Threshold, halfWidth, Height, east);
            room.Wall("near-wall", Pose(center, 0, -halfWidth, -Vector3.UnitZ), center - Skirt, Height, supply);
            if (handPortal)
            {
                const float researchCenter = 1.22f;
                float split = (researchCenter + Carry / 2 + center - Wide / 2) / 2;
                var shortcut = room.Door(ResearchDoor, "ground", Pose(researchCenter, 0, halfWidth, Vector3.UnitZ),
                    Cargo.Hand, DockUse.DoorPortal, Carry, RoomOpening.HandHeight);
                room.Wall("research-wall", Pose((Skirt + split) / 2, 0, halfWidth, Vector3.UnitZ),
                    (split - Skirt) / 2, Height, shortcut);
                room.Wall("spur-wall", Pose((split + length - Skirt) / 2, 0, halfWidth, Vector3.UnitZ),
                    (length - Skirt - split) / 2, Height, spur);
                foreach (Dock dock in new[] { west, east, spur, supply }.OfType<Dock>())
                {
                    Vector3 start = dock.Threshold.Position;
                    Vector3 inward = -dock.Threshold.Forward;
                    Vector3 end = shortcut.Threshold.Position;
                    const float margin = 1.25f;
                    var approach = start + inward * margin;
                    var landing = end - Vector3.UnitZ * margin;
                    room.Route("research-from-" + dock.Id, dock.Id, shortcut.Id, Cargo.Hand,
                        new ModulePose(start, inward, Vector3.UnitY),
                        new ModulePose(approach, Vector3.Normalize(landing - approach), Vector3.UnitY),
                        new ModulePose(landing, Vector3.UnitZ, Vector3.UnitY), shortcut.Threshold);
                }
            }
            else
                room.Wall("far-wall", spur.Threshold, center - Skirt, Height, spur);
            if (purpose == Sorting || purpose == Loading)
            {
                CrossAisle("cross-floor", 2.15f);
                if (purpose == Sorting) CrossAisle("cross-floor-south", -2.15f);
            }
            else room.Route("cross-floor", west.Id, east.Id, Cargo.Cart, Pose(-1.25f, 0, 0), Pose(length + 1.25f, 0, 0));

            void CrossAisle(string name, float lateral)
            {
                room.Route(name, west.Id, east.Id, Cargo.Cart, new[] { Pose(-1.25f, 0, 0) }
                    .Concat(LaneChange(.7f, center - 2, 0, lateral))
                    .Concat(LaneChange(center + 2, length - .7f, lateral, 0))
                    .Append(Pose(length + 1.25f, 0, 0)).ToArray());
            }
            foreach (Dock side in new[] { spur, supply }.OfType<Dock>())
            {
                Vector3 outward = side.Threshold.Forward;
                ModulePose landing = Pose(center, 0, (halfWidth + 1.25f) * outward.Z, outward);
                if (purpose == Sorting || purpose == Loading)
                {
                    // Join the north lane first so the rear corner of a turning cart clears the equipment.
                    var route = new[] { Pose(-1.25f, 0, 0) }.Concat(LaneChange(.7f, center - 2.4f, 0, 2.15f))
                        .Concat(Bend(Pose(center - 2.4f, 0, 2.15f), 2.4f, outward).Skip(1))
                        .Append(landing).ToArray();
                    room.Route("spur-from-west", west.Id, side.Id, Cargo.Cart, route);
                    room.Route("spur-from-east", east.Id, side.Id, Cargo.Cart, route.Select(pose =>
                        Pose(length - pose.Position.X, 0, pose.Position.Z,
                            new Vector3(-pose.Forward.X, 0, pose.Forward.Z))).ToArray());
                    continue;
                }
                room.Route(side.Id + "-from-west", west.Id, side.Id, Cargo.Cart, new[] { Pose(-1.25f, 0, 0) }
                    .Concat(Bend(Pose(center - turnRadius, 0, 0), turnRadius, outward)).Append(landing).ToArray());
                room.Route(side.Id + "-from-east", east.Id, side.Id, Cargo.Cart,
                    new[] { Pose(length + 1.25f, 0, 0, -Vector3.UnitX) }
                    .Concat(Bend(Pose(center + turnRadius, 0, 0, -Vector3.UnitX), turnRadius, outward))
                    .Append(landing).ToArray());
            }
            if (supply != null)
                room.Route("cross-service-aisles", supply.Id, spur.Id, Cargo.Cart,
                    Pose(center, 0, -halfWidth, Vector3.UnitZ), Pose(center, 0, halfWidth, Vector3.UnitZ));

            if (purpose == SampleReceiving)
            {
                var receivingFixtures = SampleReceivingDressing.Create();
                if (!handPortal) AddCartParking(room, receivingFixtures, 2.85f);
                room.AddDressing(receivingFixtures);
                return room.Module;
            }

            float workWall = -halfWidth + Skirt;
            float farWall = halfWidth - Skirt;
            var fixtures = new RoomDressing(purpose, Level);
            if (purpose == Dispatch)
            {
                fixtures.LockerBank("route-records", 1.53f, 0, workWall, -1, 3);
                fixtures.Bench("dispatch-desk", 4.18f, 0, workWall, -1, 2.32f, FixedSeat.OperatorChair,
                    powered: true, active: true);
                fixtures.LootBlock("outbound-manifest-bin", 8.15f, 0, -3.05f, -1, 1.90f, 1.40f, 1.18f);
                fixtures.PartsRack("tag-and-seal-rack", 8.92f, 0, farWall, 1, 1.48f);
                fixtures.TaskPendant("dispatch-task-light", 4.16f, Height, -2.50f, .52f, LampDuty.Work);
                if (!handPortal) AddCartParking(room, fixtures, 3.25f);
            }
            else if (purpose == Sorting)
            {
                // The scales stand between two freight lanes. Both lead to the east door.
                fixtures.LootBlock("weigh-table", center, 0, 0, -1, 1.9f, .86f, .84f);
                fixtures.Box("scale-mast", center + .74f, 1.35f, .22f, .10f, 1.05f, .10f);
                fixtures.Box("scale-readout", center + .61f, 1.83f, .12f, .39f, .23f, .17f, DressingSurface.ActiveLens);
                fixtures.PartsRack("parcel-bins", 4.85f, 0, workWall, -1, 2.4f);
                fixtures.Bench("outgoing-labels", 10.7f, 0, farWall, 1, 2.1f, FixedSeat.None, powered: true, active: true);
                fixtures.TaskPendant("scales-worklight", center, Height, 0, .48f, LampDuty.Work);
                if (!handPortal) AddCartParking(room, fixtures, 2.65f, 3.45f);
            }
            else if (purpose == Loading)
            {
                // A loading dock projects into the hall. The stock trolley stays on the flat
                // perimeter lane, while the ramp makes the raised freight bay reachable on foot.
                const float deckY = .66f;
                room.Box("loading-platform", BlockRole.Floor, 4.5f, 8.5f, 0, deckY, workWall, -.35f);
                var slope = new Vector3(3, deckY, 0);
                var rampFrame = new ModulePose(new Vector3(1.5f, 0, 0), Vector3.Normalize(slope),
                    Vector3.Normalize(new Vector3(-deckY, 3, 0)));
                room.Module.Geometry.Add(Block.Box("dock-ramp", BlockRole.Floor, rampFrame,
                    0, slope.Length(), -.12f, 0, workWall + .25f, -2.3f));
                fixtures.PartsRack("loading-crates", 6.5f, deckY, workWall, -1, 2.2f);
                fixtures.TaskPendant("dock-worklight", 6.35f, Height, -2.9f, .52f, LampDuty.Work);
                fixtures.LockerBank("driver-lockers", 10.7f, 0, workWall, -1, 2);
                if (!handPortal) AddCartParking(room, fixtures, 2.65f, 3.1f);
            }
            else if (purpose == InstrumentService)
            {
                fixtures.Bench("inspection-bench", 1.34f, 0, workWall, -1, 1.57f, FixedSeat.None,
                    powered: true, active: true);
                fixtures.LowCabinet("instrument-spares", 7.49f, 0, workWall + .41f, -1, 1.38f, stacked: true);
                fixtures.LootBlock("probe-test-rig", 7.57f, 0, 3.42f, 1, 1.70f, 1.05f, 1.34f);
                fixtures.Box("probe-rig-indication", 7.57f, 1.20f, 2.89f, .48f, .12f, .036f, DressingSurface.ActiveLens);
                fixtures.OverheadFeed("probe-rig-supply", 7.84f, 1.28f, 3.80f, Height, farWall, 1);
                fixtures.WallLamp("probe-rig-worklight", 7.58f, 3.36f, farWall, 1, LampDuty.Work);
                // Fixed screens divide the equipment bays from the crossing without taking up the cargo lanes.
                fixtures.Box("inspection-bay-screen", 2.28f, .80f, -3.22f, .16f, 1.60f, 1.78f);
                fixtures.Box("spares-bay-screen", 7.55f, .90f, -2.72f, 1.18f, 1.80f, .30f);
                fixtures.Box("probe-bay-screen", 7.55f, .90f, 2.72f, 1.18f, 1.80f, .30f);
            }
            fixtures.WallLamp("west-guidance", .94f, 2.44f, workWall, -1, LampDuty.Guidance, .28f);
            fixtures.AisleStrip("east-guidance", length - 1.1f, .39f, workWall, -1, -.60f);
            room.AddDressing(fixtures);
            return room.Module;
        }

        private static void AddCartParking(GrayBuilder room, RoomDressing fixtures, float screenEnd, float z = 1.73f)
        {
            const float screenStart = .24f;
            fixtures.Box("cart-parking-screen", (screenStart + screenEnd) / 2, Height / 2, z,
                screenEnd - screenStart, Height, .15f);
            room.Module.Landmarks.Add(CartParking, new Vector3(screenEnd - .85f, 0, z + 1.17f));
        }
    }
}
