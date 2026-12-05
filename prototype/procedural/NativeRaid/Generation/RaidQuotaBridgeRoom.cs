using System;
using System.Collections.Generic;
using System.Linq;
using Contour4.Procedural;
using Contour4.Procedural.Catalog;
using static Contour4.Procedural.Catalog.GrayBuilder;
using V2 = System.Numerics.Vector2;
using V3 = System.Numerics.Vector3;

namespace Contour4.NativeRaid.Runtime
{
    internal static class RaidQuotaBridgeRoom
    {
        internal const string IndirectId = "extraction-rolled-bridge";
        internal const string DirectId = "extraction-rolled-bridge-direct";
        internal const string Ground = "ground";
        internal const string EntryDeck = "rolled-bridge-entry";
        internal const string Deck = "rolled-bridge-deck";
        internal const string Dock = "rolled-bridge-dock";
        internal const string Screen = "rolled-bridge-screen";
        internal const string ScreenReturn = Screen + "-native-return";
        internal const string WorkingVolume = "native-quota-working-volume";
        internal const string DockFallVolume = "rolled-bridge-dock-fall";
        internal const float HalfWidth = .90f;
        internal const float DockWidth = 5.1f;
        internal const float DockLength = 11.5f;
        internal const float ApronLength = 4f;
        internal const float DockFallReach = 2f;
        internal const float DockFallDepth = 3.35f;
        internal const float DockKillDepth = 2.75f;
        private const float RootSetback = 4.6f;
        internal const float DockFlareLength = 1.35f;
        private const float RuinDepth = 8f;

        internal static bool IsVariant(string id) => id is IndirectId or DirectId;

        internal static GrayModule Create(bool direct)
        {
            float length = direct ? 28.6f : 16f;
            var room = new GrayBuilder(direct ? DirectId : IndirectId, 18f, length, difficulty: direct ? 3 : 2);
            var entry = room.Door(RaidExtraction.Entry, Ground, Pose(0, 0, 0, -V3.UnitX), Cargo.Cart);
            var sections = Sections(direct);
            var dock = sections[sections.Length - 1];
            var entryOutline = EntryOutline(direct);
            var deckEdges = EdgeVertices(direct);
            room.Module.Geometry.Add(Plate(EntryDeck, entryOutline, V3.UnitY, .24f));
            room.Module.Geometry.Add(BridgeMesh(deckEdges, sections));

            // The stock throat starts beyond the exact mesh junction with room for an
            // upright carrier to reach the loading controls. Broaden the support beyond
            // that junction to fit the native apparatus and its apron.
            var dockOutline = DockOutline(direct);
            room.Module.Geometry.Add(Plate(Dock, dockOutline.Select(p => dock.Point(p.X, 0, p.Y)).ToArray(), dock.Up, .20f));
            var reserve = Block.Box(WorkingVolume, BlockRole.Free, dock, 0, DockLength, 0, RaidExtraction.ShaftTop,
                -DockWidth, DockWidth);
            room.Module.Geometry.Add(reserve);
            // The loading floor extends beyond the outer shell. Reserve and
            // catch the void below it in the quota's own gravity frame.
            float dropWidth = DockWidth + DockFallReach;
            float dropEnd = DockLength + DockFallReach;
            AddShoulderDrop(-1);
            AddShoulderDrop(1);
            AddDrop("left", DockFlareLength, DockLength, -dropWidth, -DockWidth);
            AddDrop("right", DockFlareLength, DockLength, DockWidth, dropWidth);
            AddDrop("far", DockLength, dropEnd, -dropWidth, dropWidth);

            room.Wall("entry-wall", entry.Threshold, 9f, 5.2f, entry);
            room.Box("entry-canopy", BlockRole.Shell, 0, 2.55f, 5f, 5.26f, -3.1f, 3.1f);
            room.Box("shaft-clearance", BlockRole.Free, 0, length, -RuinDepth, 0, -9, 9);
            room.Box("shaft-bottom", BlockRole.Shell, 0, length, -RuinDepth, -RuinDepth + .25f, -9, 9);
            room.Box("shaft-wall-entry", BlockRole.Shell, 0, .25f, -RuinDepth + .25f, -.25f, -9, 9);
            room.Box("shaft-wall-back", BlockRole.Shell, length - .25f, length, -RuinDepth + .25f, 0, -9, 9);
            room.Box("shaft-wall-near", BlockRole.Shell, .25f, length - .25f, -RuinDepth + .25f, 0, -9, -8.75f);
            room.Box("shaft-wall-far", BlockRole.Shell, .25f, length - .25f, -RuinDepth + .25f, 0, 8.75f, 9);
            room.FallVolume("rolled-bridge-pit", 0, length, -RuinDepth + .26f, -4.2f, -9, 9);
            room.Box("broken-shell-left-base", BlockRole.Shell, .25f, length, 0, .48f, -9, -8.75f);
            room.Box("broken-shell-left-pier", BlockRole.Shell, length - 1.3f, length, .48f, 3.9f, -9, -8.75f);
            room.Box("broken-shell-left-lintel", BlockRole.Shell, length - 3.8f, length - 1.3f, 2.94f, 3.35f, -9, -8.75f);
            room.Box("broken-shell-right-base", BlockRole.Shell, 4f, length, 0, 1f, 8.75f, 9f);
            room.Box("broken-shell-right-pier", BlockRole.Shell, length - .7f, length, 1f, 5.95f, 8.75f, 9f);
            room.Box("broken-shell-right-lintel", BlockRole.Shell, 4f, length, 5.85f, 6.1f, 8.75f, 9f);
            room.Box("broken-shell-far-return", BlockRole.Shell, length - .25f, length, 0, .6f, -9f, 9f);
            if (!direct)
            {
                var low = RaidQuotaBridgeGeometry.ScreenMin;
                var high = RaidQuotaBridgeGeometry.ScreenMax;
                room.Box(Screen, BlockRole.Shell, low.X, high.X, low.Y, high.Y, low.Z, high.Z);
                // The longer stock machine exposes a sightline before the
                // original screen. Continue the same opaque wall toward the sill.
                room.Box(ScreenReturn, BlockRole.Shell, 1.65f, low.X, low.Y, high.Y, low.Z, high.Z);
            }
            // The stock tube travels along the quota's local up. Cut structural
            // pieces across the shaft, including the façade and the walls below
            // the observer's entry plane. Preserve the 4.5 by 4 m door plug.
            OpenStockShaft(room, reserve);

            room.MapFloor(Ground, Level, GroundOutline(direct, MapEnd(sections)));
            room.MapFloor(Dock, dock, dockOutline);
            var cartStaging = Pose(1.65f, 0f, 0f);
            var entryKnot = Pose(0, 0, 0);
            room.Module.Landmarks.Add(RaidExtractionBridge.CartStaging, cartStaging.Position);
            room.Route("staging-apron", entry.Id, RaidExtractionBridge.CartStaging, Cargo.Cart, entryKnot, cartStaging);
            room.Module.Landmarks.Add(RaidExtraction.Machine, dock.Point(DockFlareLength + RootSetback, 0));
            var loading = new ModulePose(dock.Point(DockFlareLength, 0), dock.Forward, dock.Up);
            room.Module.Routes.Add(new HaulRoute("rolled-bridge-loading", entry.Id, RaidExtraction.Machine, Cargo.Cart,
                new[] { entryKnot, cartStaging }.Concat(sections).Append(loading).ToArray(),
                condition: RaidExtraction.BalanceOnBridge));
            return room.Module;

            void AddDrop(string edge, float from, float to, float left, float right)
            {
                string id = DockFallVolume + "-" + edge;
                room.Module.Geometry.Add(Block.Box(id + "-clearance", BlockRole.Free, dock,
                    from, to, -DockFallDepth, 0, left, right));
                room.Module.FallVolumes.Add(Block.Box(id, BlockRole.Free, dock,
                    from, to, -DockFallDepth, -DockKillDepth, left, right));
            }

            void AddShoulderDrop(int side)
            {
                string id = DockFallVolume + (side < 0 ? "-shoulder-left" : "-shoulder-right");
                float inner = side < 0 ? -DockFallReach : 0;
                float outer = side > 0 ? DockFallReach : 0;
                ModulePose Edge(float forward) => new ModulePose(
                    dock.Point(forward, 0, side * DockHalfWidthAt(direct, forward)), dock.Forward, dock.Up);
                room.Module.FallVolumes.Add(Block.Span(id, BlockRole.Free, Edge(0), Edge(DockFlareLength),
                    -DockFallDepth, -DockKillDepth, inner, outer));

                // The 3D planner uses AABBs. Short strips avoid reserving the
                // full widening of the shoulder at every point along the edge.
                const int parts = 3;
                for (int i = 0; i < parts; i++)
                    room.Module.Geometry.Add(Block.Span($"{id}-clearance-{i}", BlockRole.Free,
                        Edge(i * DockFlareLength / parts), Edge((i + 1) * DockFlareLength / parts),
                        -DockFallDepth, 0, inner, outer));
            }
        }

        internal static V3[] EntryOutline(bool direct) => direct ? RaidQuotaBridgeGeometry.DirectEntry : RaidQuotaBridgeGeometry.IndirectEntry;
        internal static V3[] EdgeVertices(bool direct) => direct ? RaidQuotaBridgeGeometry.DirectDeck : RaidQuotaBridgeGeometry.IndirectDeck;

        internal static ModulePose[] Sections(bool direct)
        {
            var edges = EdgeVertices(direct);
            var centers = new V3[edges.Length / 2];
            var sections = new ModulePose[centers.Length];
            for (int i = 0; i < centers.Length; i++)
                centers[i] = (edges[2 * i] + edges[2 * i + 1]) / 2;
            for (int i = 0; i < centers.Length; i++)
            {
                V3 across = V3.Normalize(edges[2 * i + 1] - edges[2 * i]);
                V3 tangent = centers[Math.Min(i + 1, centers.Length - 1)] - centers[Math.Max(0, i - 1)];
                V3 forward = V3.Normalize(tangent - across * V3.Dot(tangent, across));
                V3 up = V3.Normalize(V3.Cross(across, forward));
                sections[i] = new ModulePose(centers[i], forward, up);
            }
            sections[0] = new ModulePose(centers[0], V3.Normalize(V3.Cross(V3.UnitY,
                edges[1] - edges[0])), V3.UnitY);
            sections[sections.Length - 1] = new ModulePose(centers[centers.Length - 1],
                direct ? V3.UnitX : V3.UnitZ, direct ? V3.UnitZ : -V3.UnitX);
            return sections;
        }

        internal static V2[] DockOutline(bool direct)
        {
            float authoredHalfWidth = DockHalfWidthAt(direct, 0);
            return new[] { new V2(0, -authoredHalfWidth), new V2(0, authoredHalfWidth),
                new V2(DockFlareLength, DockWidth), new V2(DockLength, DockWidth),
                new V2(DockLength, -DockWidth), new V2(DockFlareLength, -DockWidth) };
        }

        internal static float DockHalfWidthAt(bool direct, float forward)
        {
            float start = direct ? 1.8f : 2.1f;
            return start + (DockWidth - start) * Math.Clamp(forward / DockFlareLength, 0f, 1f);
        }

        internal static float MapEnd(IReadOnlyList<ModulePose> sections)
        {
            float length = ApronLength;
            for (int i = 1; i < sections.Count; i++) length += V3.Distance(sections[i - 1].Position, sections[i].Position);
            return length;
        }

        // The skew in the second entry deck develops into a straight joint
        // with the ribbon. The widths match on both sides of each shared edge.
        internal static float MapApronHalfWidth(bool direct) => direct ? 3f * MathF.Sqrt(1f + 1f / (5.5f * 5.5f)) : 3f;

        private static V2[] GroundOutline(bool direct, float end)
        {
            float entryHalf = MapApronHalfWidth(direct);
            return new[] { new V2(0, -3), new V2(0, 3), new V2(ApronLength, entryHalf),
                new V2(ApronLength, HalfWidth), new V2(end, HalfWidth), new V2(end, -HalfWidth),
                new V2(ApronLength, -HalfWidth), new V2(ApronLength, -entryHalf) };
        }

        // The layout planner reserves both connected charts as one footprint.
        // In Tab their independently projectable floors touch at the real seam.
        internal static V2[] MapFootprint(GrayModule module)
        {
            var ground = module.Floors.Single(floor => floor.Id == Ground).MapContour;
            var dock = module.Floors.Single(floor => floor.Id == Dock).MapContour;
            V2 offset = new V2(ground.Max(p => p.X), 0);
            return ground.Take(5).Concat(dock.Skip(1).Concat(dock.Take(1)).Select(p => p + offset))
                .Concat(ground.Skip(5)).ToArray();
        }

        private static Block Plate(string id, IReadOnlyList<V3> perimeter, V3 up, float thickness)
        {
            var mesh = new CurvedRoomMesh();
            var top = perimeter.Select(mesh.Add).ToArray();
            var bottom = perimeter.Select(p => mesh.Add(p - up * thickness)).ToArray();
            var center = perimeter.Aggregate(V3.Zero, (sum, point) => sum + point) / perimeter.Count;
            for (int i = 1; i < top.Length - 1; i++)
            {
                mesh.Quad(top[0], top[i], top[i + 1], top[i + 1], up);
                mesh.Quad(bottom[0], bottom[i], bottom[i + 1], bottom[i + 1], -up);
            }
            for (int i = 0; i < top.Length; i++)
            {
                int next = (i + 1) % top.Length;
                mesh.Quad(top[i], top[next], bottom[next], bottom[i], (perimeter[i] + perimeter[next]) / 2 - center);
            }
            return mesh.Build(id, BlockRole.Floor);
        }

        private static Block BridgeMesh(V3[] edges, ModulePose[] sections)
        {
            var mesh = new CurvedRoomMesh();
            const float thickness = .12f;
            for (int i = 0; i < sections.Length; i++)
            {
                V3 left = edges[2 * i], right = edges[2 * i + 1], up = sections[i].Up;
                mesh.Add(left);
                mesh.Add(right);
                mesh.Add(left - thickness * up);
                mesh.Add(right - thickness * up);
            }
            for (int i = 0; i < sections.Length - 1; i++)
            {
                int a = 4 * i, b = a + 4;
                V3 up = sections[i].Up + sections[i + 1].Up;
                V3 right = sections[i].Right + sections[i + 1].Right;
                mesh.Quad(a, a + 1, b + 1, b, up);
                mesh.Quad(a + 2, a + 3, b + 3, b + 2, -up);
                mesh.Quad(a, b, b + 2, a + 2, -right);
                mesh.Quad(a + 1, b + 1, b + 3, a + 3, right);
            }
            int end = 4 * (sections.Length - 1);
            mesh.Quad(0, 1, 3, 2, -sections[0].Forward);
            mesh.Quad(end, end + 1, end + 3, end + 2, sections[sections.Length - 1].Forward);
            return mesh.Build(Deck, BlockRole.Floor);
        }

        private static void OpenStockShaft(GrayBuilder room, Block reserve)
        {
            (V3 low, V3 high) = reserve.Bounds;
            var source = room.Module.Geometry.Where(b => b.Role == BlockRole.Shell && b.Id != Screen).ToArray();
            foreach (var block in source)
            {
                var (lo, hi) = block.Bounds;
                var a = V3.Max(lo, low);
                var b = V3.Min(hi, high);
                if (a.X >= b.X || a.Y >= b.Y || a.Z >= b.Z) continue;
                room.Module.Geometry.Remove(block);
                int segment = 0;
                Add(lo, new V3(a.X, hi.Y, hi.Z));
                Add(new V3(b.X, lo.Y, lo.Z), hi);
                Add(new V3(a.X, lo.Y, lo.Z), new V3(b.X, a.Y, hi.Z));
                Add(new V3(a.X, b.Y, lo.Z), new V3(b.X, hi.Y, hi.Z));
                Add(new V3(a.X, a.Y, lo.Z), new V3(b.X, b.Y, a.Z));
                Add(new V3(a.X, a.Y, b.Z), new V3(b.X, b.Y, hi.Z));

                void Add(V3 min, V3 max)
                {
                    if (max.X - min.X > .002f && max.Y - min.Y > .002f && max.Z - min.Z > .002f)
                        room.Box($"{block.Id}-shaft-cut-{segment++}", block.Role, min.X, max.X, min.Y, max.Y, min.Z, max.Z);
                }
            }
        }
    }
}
