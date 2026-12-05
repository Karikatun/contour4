using System.Collections.Generic;
using System.Linq;
using Contour4.Procedural;
using Contour4.Procedural.Navigation;
using UnityEngine;

namespace Contour4.NativeRaid.Runtime
{
    // Geometry, navigation frames and physics read the same Blender cross sections.
    // All samples stay in room space as RaidWorldRebase moves the observer's world.
    internal sealed class RaidQuotaBridgeTraversal
    {
        private readonly Transform root;
        private readonly Vector3[] centers;
        private readonly Vector3[] ups;
        private readonly Vector3[] spans;
        private readonly float[] inverseSpanLength;
        private readonly Vector3 startForward, endForward;
        private readonly Vector2[] dockOutline;
        private readonly Bounds field;
        private readonly Bounds dockFallField;
        private readonly HashSet<Collider> supports;
        private readonly Pose[] course;
        private readonly Transform dockFrame;
        internal Transform DockFrame => dockFrame;
        internal RaidFloor EntryFloor { get; }
        internal RaidFloor QuotaFloor { get; }

        internal RaidQuotaBridgeTraversal(RaidPlan.Room room, Transform root, IReadOnlyList<Collider> colliders,
            IReadOnlyDictionary<string, Collider> parts)
        {
            this.root = root;
            bool direct = room.Module.Id == RaidQuotaBridgeRoom.DirectId;
            var knots = RaidQuotaBridgeRoom.Sections(direct);
            var dock = knots[knots.Length - 1];
            centers = knots.Select(section => RaidPlan.Vector(section.Position)).ToArray();
            ups = knots.Select(section => RaidPlan.Vector(section.Up)).ToArray();
            startForward = RaidPlan.Vector(knots[0].Forward);
            endForward = RaidPlan.Vector(dock.Forward);
            spans = centers.Skip(1).Select((point, i) => point - centers[i]).ToArray();
            inverseSpanLength = spans.Select(span => 1f / span.sqrMagnitude).ToArray();
            float length = room.Module.Plan.Y;
            field = new Bounds(new Vector3(length / 2, .5f, 0), new Vector3(length, 17f, 18f));
            var outline = RaidQuotaBridgeRoom.DockOutline(direct);
            dockOutline = outline.Select(p => new Vector2(-p.Y, p.X)).ToArray();
            dockFrame = RaidAssembly.Child(root, "Rolled bridge quota deck frame");
            var end = LocalPose(dock);
            dockFrame.SetLocalPositionAndRotation(end.position, end.rotation);
            float dropEnd = RaidQuotaBridgeRoom.DockLength + RaidQuotaBridgeRoom.DockFallReach;
            float dropWidth = RaidQuotaBridgeRoom.DockWidth + RaidQuotaBridgeRoom.DockFallReach;
            const float headroom = 3.25f;
            float dropDepth = RaidQuotaBridgeRoom.DockFallDepth;
            dockFallField = new Bounds(new Vector3(0, (headroom - dropDepth) / 2f, dropEnd / 2f),
                new Vector3(2f * dropWidth, headroom + dropDepth, dropEnd));

            var entry = parts[RaidQuotaBridgeRoom.EntryDeck];
            var bridge = parts[RaidQuotaBridgeRoom.Deck];
            var quota = parts[RaidQuotaBridgeRoom.Dock];
            string roomId = $"{room.Module.Id}-{room.Index}";
            supports = new HashSet<Collider> { entry, bridge, quota };
            var entryGeometry = colliders.Where(collider => collider != bridge && collider != quota);
            var quotaGeometry = colliders.Where(collider => collider != bridge && collider != entry);
            var entryBounds = RaidPlan.BoundsOf(RaidQuotaBridgeRoom.EntryOutline(direct).Select(RaidPlan.Vector));
            entryBounds.Encapsulate(entryBounds.center + 3f * Vector3.up);
            entryBounds.Expand(.45f);
            EntryFloor = new RaidFloor(roomId, RaidQuotaBridgeRoom.Ground, room.Module.Id, room.Frame,
                entryBounds, entryGeometry, new[] { entry }, root);
            var quotaBounds = RaidPlan.BoundsOf(dockOutline.Select(p => new Vector3(p.x, 0, p.y)));
            quotaBounds.Encapsulate(quotaBounds.center + 3f * Vector3.up);
            quotaBounds.Expand(.45f);
            QuotaFloor = new RaidFloor(roomId, RaidQuotaBridgeRoom.Dock, room.Module.Id,
                new Pose(dockFrame.position, dockFrame.rotation), quotaBounds, quotaGeometry, new[] { quota }, dockFrame);

            Pose begin = LocalPose(knots[0]);
            var entryLead = new Pose(begin.position - begin.forward * 1.2f, begin.rotation);
            var exitLead = new Pose(end.position + end.forward * 1.5f, end.rotation);
            course = RaidDeckPassage.DenseSamples(new[] { entryLead }.Concat(knots.Select(LocalPose))
                .Append(exitLead).ToArray(), .12f).ToArray();
        }

        private static Pose LocalPose(ModulePose pose) =>
            new(RaidPlan.Vector(pose.Position), Quaternion.LookRotation(RaidPlan.Vector(pose.Forward), RaidPlan.Vector(pose.Up)));

        internal IEnumerable<RaidDeckPassage> DeckPassages()
        {
            yield return new RaidDeckPassage(EntryFloor, QuotaFloor, root, course, supports);
            var reverse = course.Reverse().Select(pose => new Pose(pose.position,
                pose.rotation * Quaternion.AngleAxis(180f, Vector3.up))).ToArray();
            yield return new RaidDeckPassage(QuotaFloor, EntryFloor, root, reverse, supports);
        }

        internal bool TryNearFloor(Vector3 feet, int solidMask, out RaidFloor floor, out float distance)
        {
            floor = null;
            distance = float.PositiveInfinity;
            Find(EntryFloor, out var entry);
            Find(QuotaFloor, out var quota);
            if (entry < quota) { floor = EntryFloor; distance = entry; }
            else if (quota < float.PositiveInfinity) { floor = QuotaFloor; distance = quota; }
            return floor != null;

            void Find(RaidFloor candidate, out float depth)
            {
                depth = float.PositiveInfinity;
                if (!candidate.LocalBakeBounds.Contains(candidate.Local(feet))) return;
                if (PreparedRaidSurfaces.Probe(feet, candidate.Up, 1.65f, solidMask, candidate.Support, out float hit))
                    depth = hit;
            }
        }

        internal bool TryUp(Vector3 point, out Vector3 up)
        {
            Vector3 dock = dockFrame.InverseTransformPoint(point);
            if (dock.y >= -.21f && dock.y <= RaidExtraction.ShaftTop &&
                PreparedRaidSurfaces.InOutline(dockOutline, new Vector2(dock.x, dock.z)))
            {
                up = dockFrame.up;
                return true;
            }
            if (TryBridgeUp(point, out up)) return true;
            if (dockFallField.Contains(dock))
            {
                up = dockFrame.up;
                return true;
            }
            if (!field.Contains(root.InverseTransformPoint(point))) return false;
            up = root.up;
            return true;
        }

        internal bool TryBridgeUp(Vector3 point, out Vector3 up)
        {
            Vector3 local = root.InverseTransformPoint(point);
            up = default;
            // Check only space around the physical ribbon. Its reoriented vertical
            // extends sideways in room coordinates, including above the dock.
            var limits = field;
            limits.Expand(2f);
            if (!limits.Contains(local) || Vector3.Dot(local - centers[0], startForward) < -.02f ||
                Vector3.Dot(local - centers[centers.Length - 1], endForward) > .02f) return false;
            float nearest = float.PositiveInfinity;
            for (int i = 0; i < spans.Length; i++)
            {
                Vector3 delta = local - centers[i];
                // At the outer bend the perpendicular projections into two
                // adjacent spans can both miss. Their shared knot still owns the field.
                float along = Mathf.Clamp01(Vector3.Dot(delta, spans[i]) * inverseSpanLength[i]);
                var offset = delta - along * spans[i];
                float distance = offset.sqrMagnitude;
                if (distance >= nearest) continue;
                Vector3 normal = Vector3.Lerp(ups[i], ups[i + 1], along).normalized;
                float height = Vector3.Dot(offset, normal);
                if (height < -.25f || height > 3.25f ||
                    (offset - height * normal).sqrMagnitude > 1.07f * 1.07f) continue;
                nearest = distance;
                up = root.TransformDirection(normal);
            }
            return nearest < float.PositiveInfinity;
        }
    }
}
