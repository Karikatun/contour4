using System.Collections.Generic;
using System.Linq;
using Contour4.NativeRaid.Runtime;
using UnityEngine;

namespace SpaceJourney
{
    internal sealed partial class RaidMapPlan
    {
        private void PlaceCoopFloors()
        {
            const float islandSpacing = 8f;
            var placed = new HashSet<FloorView>();
            Stock.Place(Vector2.zero, 180f);
            PlaceComponent(Stock);
            foreach (var floor in floors)
            {
                if (placed.Contains(floor)) continue;
                floor.Place(Vector2.zero, 0f);
                PlaceComponent(floor);
            }

            foreach (var link in links)
            {
                link.SharedSill = DevelopedLength(link) <= .02f;
                link.Path = link.PlanarStair
                    ? ProjectStair(link)
                    : new[] { link.Start, link.Finish };
                link.Straight = link.Path.Length == 2;
            }
            PlaceOverlappingSheetsOnSeparateStories();

            void PlaceComponent(FloorView first)
            {
                var component = new HashSet<FloorView> { first };
                var queue = new Queue<FloorView>();
                queue.Enqueue(first);
                placed.Add(first);
                while (queue.Count != 0)
                {
                    var source = queue.Dequeue();
                    foreach (var link in links)
                    {
                        if (link.A.Floor != source && link.B.Floor != source) continue;
                        bool forward = link.A.Floor == source;
                        End from = forward ? link.A : link.B;
                        End to = forward ? link.B : link.A;
                        if (placed.Contains(to.Floor)) continue;
                        if (link.PlanarStair)
                        {
                            // Parallel decks in one room have one horizontal map frame.
                            // A flight grows in height but its displayed footprint does not.
                            Vector3 landing = forward ? link.Transition[link.Transition.Length - 1] : link.Transition[0];
                            Vector3 axis = to.Floor.Room.rotation * V(to.Floor.Floor.Pose.Forward);
                            Vector2 local = source.Project(landing, out _);
                            float stairAngle = source.Angle +
                                Vector2.SignedAngle(Vector2.right, source.Project(landing + axis, out _) - local);
                            to.Floor.Place(source.Flat(local) - Turn(to.Edge, stairAngle), stairAngle);
                            Visit(to.Floor);
                            continue;
                        }
                        Vector2 outward = Turn(from.Outward, source.Angle);
                        float angle = Vector2.SignedAngle(to.Outward, -outward);
                        float run = DevelopedLength(link);
                        // A vertical gravity bend develops to a deck of its full arc length.
                        // Rooms that share a physical threshold have no intervening deck.
                        var threshold = source.Flat(from.Edge) + outward * run;
                        to.Floor.Place(threshold - Turn(to.Edge, angle), angle);
                        Visit(to.Floor);
                    }
                }

                if (first == Stock) return;
                float min = component.Min(floor => floor.Bounds.xMin);
                float next = placed.Where(floor => !component.Contains(floor)).Max(floor => floor.Bounds.xMax);
                foreach (var floor in component)
                    floor.Place(floor.Position + Vector2.right * (next + islandSpacing - min), floor.Angle);

                void Visit(FloorView target)
                {
                    placed.Add(target);
                    component.Add(target);
                    queue.Enqueue(target);
                }
            }
        }

        private static Vector2[] ProjectStair(Link link)
        {
            var path = new List<Vector2> { link.Start };
            foreach (var world in link.Transition.Skip(1))
            {
                var point = link.A.Floor.Flat(link.A.Floor.Project(world, out _));
                var last = path[path.Count - 1];
                if ((point - last).sqrMagnitude < .0001f) continue;
                if (path.Count > 1 &&
                    Vector2.Dot((last - path[path.Count - 2]).normalized, (point - last).normalized) > .9999f)
                    path[path.Count - 1] = point;
                else
                    path.Add(point);
            }
            return path.Count > 1 ? path.ToArray() : new[] { link.Start, link.Finish };
        }

        private void PlaceOverlappingSheetsOnSeparateStories()
        {
            var scheduled = new HashSet<FloorView>();
            foreach (var floor in floors)
            {
                if (scheduled.Contains(floor)) continue;
                var sheet = new List<FloorView> { floor };
                var current = new HashSet<FloorView> { floor };
                for (int i = 0; i < sheet.Count; i++)
                    foreach (var link in links.Where(edge => !edge.Bridge))
                    {
                        FloorView other = link.A.Floor == sheet[i] ? link.B.Floor :
                            link.B.Floor == sheet[i] ? link.A.Floor : null;
                        if (other != null && !scheduled.Contains(other) && current.Add(other)) sheet.Add(other);
                    }

                // Separate only actual intersections across unfolded sheets. Keep all
                // adjoining doors pinned to the same flat coordinates, including stairs.
                bool collision = sheet.Any(view => scheduled.Any(existing =>
                    Mathf.Abs(view.Story - existing.Story) <= 1 && FootprintsOverlap(view, existing)));
                if (collision)
                {
                    int separation = scheduled.Max(view => view.Story) + 2 - sheet.Min(view => view.Story);
                    foreach (var view in sheet) view.StoryOffset = separation;
                }
                scheduled.UnionWith(sheet);
            }
        }

        internal static bool FootprintsOverlap(FloorView a, FloorView b)
        {
            if (!a.Bounds.Overlaps(b.Bounds)) return false;
            return Tiles(a).Any(first => Tiles(b).Any(second => OverlapAxes(first, second) && OverlapAxes(second, first)));

            static IEnumerable<Vector2[]> Tiles(FloorView view)
            {
                if (view.Slabs.Length > 0)
                {
                    foreach (var slab in view.Slabs)
                        yield return new[] { slab.min, new Vector2(slab.xMax, slab.yMin), slab.max,
                            new Vector2(slab.xMin, slab.yMax) }.Select(view.Flat).ToArray();
                    yield break;
                }
                int[] triangles = view.CoverTriangles(out _);
                for (int i = 0; i < triangles.Length; i += 3)
                    yield return new[] { view.Outline[triangles[i]], view.Outline[triangles[i + 1]], view.Outline[triangles[i + 2]] };
            }

            static bool OverlapAxes(Vector2[] first, Vector2[] second)
            {
                for (int i = 0; i < first.Length; i++)
                {
                    Vector2 line = first[(i + 1) % first.Length] - first[i];
                    Vector2 axis = new Vector2(-line.y, line.x).normalized;
                    if (axis.sqrMagnitude < .99f) continue;
                    var a = first.Select(point => Vector2.Dot(point, axis)).ToArray();
                    var b = second.Select(point => Vector2.Dot(point, axis)).ToArray();
                    if (Mathf.Min(a.Max(), b.Max()) - Mathf.Max(a.Min(), b.Min()) <= .02f) return false;
                }
                return true;
            }
        }

        private static float DevelopedLength(Link link)
        {
            if (link.Rotary) return 2f * RaidQuotaRotaryRoom.DockHalfLength;
            if (link.Transition == null || link.Transition.Length < 2) return 0;
            float total = 0f;
            for (int i = 1; i < link.Transition.Length; i++)
                total += Vector3.Distance(link.Transition[i - 1], link.Transition[i]);
            return total;
        }
    }
}
