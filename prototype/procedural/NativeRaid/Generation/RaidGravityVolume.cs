using System.Collections.Generic;
using System.Linq;
using Contour4.Procedural.Catalog;
using Contour4.Procedural.Navigation;
using UnityEngine;

namespace Contour4.NativeRaid.Runtime
{
    // Room and floor frames move with RaidWorldRebase. Ownership is calculated in those
    // frames from structural geometry and deck outlines, independent of physics contact.
    internal sealed class RaidGravityVolume
    {
        private readonly Transform root;
        private readonly Bounds structure;
        private readonly Vector3 stageMin, stageMax;
        private readonly (RaidFloor Floor, Vector2[] Outline)[] authoredFloors;
        private readonly RaidFloor defaultFloor;
        private readonly IReadOnlyList<Bounds> floorPieces;

        internal RaidGravityVolume(BakedRoom room)
        {
            root = room.Root;
            structure = RaidPlan.BoundsOf(room.Plan.Module.Geometry
                .Where(block => block.Role is BlockRole.Floor or BlockRole.Shell or BlockRole.Plug)
                .SelectMany(block => block.Vertices.Select(RaidPlan.Vector)));
            structure.Expand(.06f);
            // Rooms are mounted directly under the raid. Keep this rejection test
            // in that frame so it follows a world rebase without recalculation.
            var roomToStage = Matrix4x4.TRS(root.localPosition, root.localRotation, root.localScale);
            Vector3 lower = structure.min, upper = structure.max;
            var stageBounds = new Bounds(roomToStage.MultiplyPoint3x4(lower), Vector3.zero);
            for (int corner = 1; corner < 8; corner++)
            {
                var local = new Vector3((corner & 1) == 0 ? lower.x : upper.x,
                    (corner & 2) == 0 ? lower.y : upper.y, (corner & 4) == 0 ? lower.z : upper.z);
                stageBounds.Encapsulate(roomToStage.MultiplyPoint3x4(local));
            }
            // Include a small guard band for the two floating point transforms.
            Vector3 guard = Vector3.one * .01f;
            stageMin = stageBounds.min - guard;
            stageMax = stageBounds.max + guard;
            authoredFloors = room.PreparedSurfaces?.GravityFloors.ToArray();
            defaultFloor = room.Floor;
            floorPieces = room.FloorBounds;
        }

        internal bool MightContain(Vector3 stagePoint) =>
            stagePoint.x >= stageMin.x && stagePoint.x <= stageMax.x &&
            stagePoint.y >= stageMin.y && stagePoint.y <= stageMax.y &&
            stagePoint.z >= stageMin.z && stagePoint.z <= stageMax.z;

        internal bool TryFloor(Vector3 point, out RaidFloor owner, out float distance)
        {
            owner = null;
            distance = float.PositiveInfinity;
            var local = root.InverseTransformPoint(point);
            if (!structure.Contains(local)) return false;

            if (authoredFloors == null)
            {
                foreach (Bounds bounds in floorPieces)
                {
                    float height = local.y - (bounds.center.y - .93f);
                    if (height < -.25f || local.x < bounds.min.x || local.x > bounds.max.x ||
                        local.z < bounds.min.z || local.z > bounds.max.z) continue;
                    float depth = FloorDistance(height);
                    if (depth >= distance) continue;
                    distance = depth;
                    owner = defaultFloor;
                }
                return owner != null;
            }

            foreach (var (floor, outline) in authoredFloors)
            {
                Vector3 projected = floor.Local(point);
                if (projected.y < -.25f ||
                    !PreparedRaidSurfaces.InOutline(outline, new Vector2(projected.x, projected.z))) continue;
                float depth = FloorDistance(projected.y);
                if (depth >= distance) continue;
                distance = depth;
                owner = floor;
            }
            return owner != null;
        }

        // A thin band below a threshold keeps its floor through incidental contacts.
        // When another floor owns that side of the seam, prefer the floor below the point.
        private static float FloorDistance(float height) => height >= -.015f
            ? Mathf.Abs(height) : GrayBuilder.Height + Mathf.Abs(height);
    }
}
