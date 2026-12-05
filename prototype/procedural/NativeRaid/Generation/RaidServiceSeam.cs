using System;
using System.Collections.Generic;
using System.Linq;
using Contour4.Procedural.Catalog;
using UnityEngine;
using Numerics = System.Numerics;

namespace Contour4.NativeRaid.Runtime
{
    // The straight service gallery and the cupboard are the first users of this dock profile.
    internal sealed class RaidServiceSeam
    {
        internal const float SleeveHalfWidth = .62f, SleeveBottom = 3.20f, SleeveTop = 3.74f;
        internal const float CeilingHeight = 4f, WallDepth = GrayBuilder.Skirt;
        private const float Tolerance = .001f;

        internal RaidPlan.End Shaft { get; }
        internal RaidPlan.End Cupboard { get; }
        internal Block ShaftLintel { get; }
        internal Block CupboardLintel { get; }
        private readonly Block shaftShell, cupboardShell;

        private RaidServiceSeam(RaidPlan.End shaft, RaidPlan.End cupboard, Block shaftShell, Block cupboardShell)
        {
            Shaft = shaft;
            Cupboard = cupboard;
            this.shaftShell = shaftShell;
            this.cupboardShell = cupboardShell;
            ShaftLintel = CutLintel(shaft, shaftShell.Id);
            CupboardLintel = CutLintel(cupboard, cupboardShell.Id);
        }

        internal static RaidServiceSeam Find(IReadOnlyList<(RaidPlan.End From, RaidPlan.End To)> passages)
        {
            foreach (var (first, second) in passages)
                if (TryCreate(first, second, out RaidServiceSeam seam)) return seam;
            return null;
        }

        internal static bool TryCreate(RaidPlan.End first, RaidPlan.End second, out RaidServiceSeam seam)
        {
            seam = null;
            if (Is(second, "shaft-plant", "upper-exit")) (first, second) = (second, first);
            if (!Is(first, "shaft-plant", "upper-exit") || !Is(second, "service-cupboard", "service-entry") ||
                !MatchesOpening(first) || !MatchesOpening(second) || !FramesMatch(first, second) ||
                !TryShell(first, "east-wall-lintel", out Block shaft) ||
                !TryShell(second, "west-wall-lintel", out Block cupboard))
                return false;

            seam = new RaidServiceSeam(first, second, shaft, cupboard);
            return true;
        }

        private static bool Is(RaidPlan.End end, string room, string dock) =>
            end.Room != null && end.Room.Module.Id == room && end.Dock.Id == dock;

        private static bool MatchesOpening(RaidPlan.End end) => end.Dock.Use == DockUse.Physical &&
            end.Dock.MaxCargo == Cargo.Hand && end.Dock.Opening == RoomOpening.Hand &&
            end.Room.OpenPlugs.Contains(end.Dock.PlugId);

        private static bool Near(Vector3 a, Vector3 b) => (a - b).sqrMagnitude <= Tolerance * Tolerance;

        internal static bool FramesMatch(RaidPlan.End first, RaidPlan.End second) =>
            Near(first.Sill, second.Sill) && Near(first.Outward, -second.Outward) && Near(first.Up, second.Up) &&
            Near(first.Up, first.Room.Up) && Near(second.Up, second.Room.Up);

        private static bool TryShell(RaidPlan.End end, string id, out Block shell)
        {
            shell = end.Room.Module.Geometry.SingleOrDefault(block => block.Id == id && block.Role == BlockRole.Shell);
            if (shell == null || shell.Vertices.Length != 8) return false;
            float half = end.Dock.Opening.X / 2;
            var box = Block.Box(id, BlockRole.Shell, end.Dock.Threshold, -WallDepth, 0,
                end.Dock.Opening.Y, CeilingHeight, -half, half);
            return SameCorners(shell.Vertices.Select(RaidPlan.Vector).ToArray(), box.Vertices.Select(RaidPlan.Vector).ToArray());
        }

        internal static bool SameCorners(Vector3[] actual, Vector3[] expected) =>
            actual.All(point => expected.Any(corner => Near(point, corner))) &&
            expected.All(corner => actual.Any(point => Near(point, corner)));

        private static Block CutLintel(RaidPlan.End end, string id)
        {
            float half = end.Dock.Opening.X / 2;
            return CutSleeve(end, id, -half, half, end.Dock.Opening.Y, CeilingHeight, 0);
        }

        internal static Block CutSleeve(RaidPlan.End end, string id, float left, float right,
            float bottom, float top, float center)
        {
            var frame = end.Dock.Threshold;
            var outer = Ring(left, right, bottom, top);
            var inner = Ring(center - SleeveHalfWidth, center + SleeveHalfWidth, SleeveBottom, SleeveTop);
            var vertices = new List<Numerics.Vector3>(64);
            var faces = new List<int>(96);
            Numerics.Vector3[] edgeNormals = { -frame.Up, frame.Right, frame.Up, -frame.Right };

            for (int edge = 0; edge < 4; edge++)
            {
                int next = (edge + 1) % 4;
                var a = outer[edge];
                var b = outer[next];
                var c = inner[next];
                var d = inner[edge];
                Quad(Point(-WallDepth, a), Point(-WallDepth, b), Point(-WallDepth, c), Point(-WallDepth, d), -frame.Forward);
                Quad(Point(0, a), Point(0, b), Point(0, c), Point(0, d), frame.Forward);
                Quad(Point(-WallDepth, a), Point(0, a), Point(0, b), Point(-WallDepth, b), edgeNormals[edge]);
                Quad(Point(-WallDepth, d), Point(0, d), Point(0, c), Point(-WallDepth, c), -edgeNormals[edge]);
            }
            return Block.FromMesh(id, BlockRole.Shell, vertices.ToArray(), faces.ToArray());

            static Numerics.Vector2[] Ring(float left, float right, float bottom, float top) =>
                new Numerics.Vector2[] { new(left, bottom), new(right, bottom), new(right, top), new(left, top) };

            Numerics.Vector3 Point(float depth, Numerics.Vector2 side) => frame.Point(depth, side.Y, side.X);

            void Quad(Numerics.Vector3 a, Numerics.Vector3 b, Numerics.Vector3 c, Numerics.Vector3 d, Numerics.Vector3 normal)
            {
                if (Numerics.Vector3.Dot(Numerics.Vector3.Cross(b - a, c - a), normal) < 0)
                    (b, d) = (d, b);
                int index = vertices.Count;
                vertices.AddRange(new[] { a, b, c, d });
                faces.AddRange(new[] { index, index + 1, index + 2, index, index + 2, index + 3 });
            }
        }

        internal bool Install(Transform raid, BakedRoom shaft, BakedRoom cupboard, RaidInteriorFitout fitout,
            int layer, ICollection<Mesh> meshes)
        {
            // Resolve both prepared instances before touching either shell. Shaft already has
            // its catalog lintel substituted at this point, so compare the effective meshes.
            if (!TryMount(shaft, shaftShell, out var shaftMount) ||
                !TryMount(cupboard, cupboardShell, out var cupboardMount))
                return false;

            Mesh a = MeshFor(ShaftLintel, shaftMount.FromRoom);
            Mesh b = MeshFor(CupboardLintel, cupboardMount.FromRoom);
            meshes.Add(a);
            meshes.Add(b);
            var work = RaidAssembly.Child(raid, $"Shared service seam {Shaft.Room.Index} {Cupboard.Room.Index}");
            work.gameObject.SetActive(false);
            work.SetPositionAndRotation(Shaft.Sill, Quaternion.LookRotation(Shaft.Outward, Shaft.Up));
            work.gameObject.layer = layer;
            fitout.InstallServiceSeam(work);
            // The cassette is a closed technical space. Preserve the original
            // collision surfaces and keep the service routes out of the haul lane.
            shaftMount.Filter.sharedMesh = a;
            cupboardMount.Filter.sharedMesh = b;
            work.gameObject.SetActive(true);
            return true;
        }

        internal static bool TryMount(BakedRoom room, Block original,
            out (MeshFilter Filter, Matrix4x4 FromRoom) mount, bool generatedBox = false)
        {
            mount = default;
            Collider part;
            if (generatedBox) part = room.Colliders.SingleOrDefault(collider => collider.name == original.Id);
            else if (room.CollidersById == null || !room.CollidersById.TryGetValue(original.Id, out part)) return false;
            if (!part || !part.TryGetComponent(out MeshFilter filter) ||
                !part.TryGetComponent(out MeshRenderer renderer) || !renderer.enabled || !part.enabled || part.isTrigger)
                return false;

            // Accumulate local matrices to keep the fit independent of floating-origin offsets.
            Matrix4x4 toRoom = Matrix4x4.identity;
            for (Transform node = part.transform; node != room.Root; node = node.parent)
            {
                if (!node) return false;
                toRoom = Matrix4x4.TRS(node.localPosition, node.localRotation, node.localScale) * toRoom;
            }
            Vector3[] corners = original.Vertices.Select(RaidPlan.Vector).ToArray();
            if (generatedBox)
            {
                // Generated walls use the Unity cube at the wall's non-uniform local scale.
                // Its collision shape stays on the original object when the render mesh is cut.
                if (part is not BoxCollider box || !MatchesBounds(new Bounds(box.center, box.size))) return false;
                Mesh cube = filter.sharedMesh;
                if (!cube || !MatchesBounds(cube.bounds) ||
                    !(cube.isReadable ? Matches(cube) : cube.name == "Cube" && cube.vertexCount == 24 &&
                      cube.subMeshCount == 1 && cube.GetIndexCount(0) == 36)) return false;
            }
            else if (part is not MeshCollider collider || !Matches(filter.sharedMesh) || !Matches(collider.sharedMesh))
                return false;
            mount = (filter, toRoom.inverse);
            return true;

            bool Matches(Mesh mesh) => mesh && mesh.isReadable &&
                SameCorners(mesh.vertices.Select(toRoom.MultiplyPoint3x4).ToArray(), corners);

            bool MatchesBounds(Bounds bounds)
            {
                Vector3 lo = bounds.min, hi = bounds.max;
                var points = from x in new[] { lo.x, hi.x }
                             from y in new[] { lo.y, hi.y }
                             from z in new[] { lo.z, hi.z }
                             select toRoom.MultiplyPoint3x4(new Vector3(x, y, z));
                return SameCorners(points.ToArray(), corners);
            }
        }

        internal static Mesh MeshFor(Block shell, Matrix4x4 fromRoom)
        {
            var mesh = new Mesh { name = shell.Id + " service sleeve" };
            Vector3[] vertices = shell.Vertices.Select(RaidPlan.Vector).Select(fromRoom.MultiplyPoint3x4).ToArray();
            mesh.vertices = vertices;
            mesh.triangles = shell.Faces;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
