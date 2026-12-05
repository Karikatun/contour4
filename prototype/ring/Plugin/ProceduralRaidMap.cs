using System;
using System.Collections.Generic;
using System.Linq;
using Contour4.NativeRaid.Runtime;
using Contour4.Procedural.Catalog;
using UnityEngine;
using CatalogFloor = Contour4.Procedural.Floor;
using ModulePose = Contour4.Procedural.ModulePose;

namespace SpaceJourney
{
    internal sealed partial class RaidMapPlan
    {
        private const int Width = 640;
        private const int Height = 320;
        private const float Gap = 4f;
        private const float Margin = 12f;
        internal const float CorridorWidth = 1.45f;
        private static readonly Color32[] PairColors =
        {
            new Color32(93, 211, 255, 255), new Color32(255, 168, 62, 255), new Color32(226, 134, 241, 255),
            new Color32(157, 234, 87, 255), new Color32(255, 111, 117, 255),
            new Color32(98, 237, 190, 255), new Color32(255, 226, 91, 255), new Color32(119, 142, 247, 255),
            new Color32(245, 134, 206, 255), new Color32(255, 96, 52, 255),
        };

        internal sealed class FloorView
        {
            internal readonly CatalogFloor Floor;
            internal readonly Pose Room;
            internal RaidPlan.Room Owner;
            internal Vector2[] Local { get; set; }
            internal Vector2[] Outline;
            internal Vector2 Position;
            internal float Angle;
            internal Rect Bounds;
            internal bool Revealed;
            internal readonly Rect[] Slabs;
            internal readonly Vector2[][] SurfaceRoutes;
            internal int Story => StoryOffset + (rolledQuota ? 0 : Mathf.Max(0, Mathf.RoundToInt(Floor.Pose.Position.Y / 4f)));
            internal int StoryOffset;
            private readonly ModulePose[] course;
            private readonly float[] distances;
            private readonly float length;
            private readonly int sphereMask;
            private readonly bool mobius;
            private readonly bool rolledQuota;
            private readonly bool rolled;
            private readonly bool skewedApron;

            internal FloorView(CatalogFloor floor, Pose room, IReadOnlyList<HaulRoute> routes,
                IReadOnlyList<Block> blocks = null, string moduleId = null)
            {
                Floor = floor;
                Room = room;
                sphereMask = floor.Id == "ground" ? SphericalChamber.GetMask(moduleId) : 0;
                mobius = moduleId == MobiusHall.Id;
                rolledQuota = RaidQuotaBridgeRoom.IsVariant(moduleId);
                rolled = rolledQuota && floor.Id == RaidQuotaBridgeRoom.Ground;
                skewedApron = rolled && moduleId == RaidQuotaBridgeRoom.DirectId;
                Local = sphereMask != 0 ? RaidPlanarLayout.SphereOutline((sphereMask & SphericalChamber.EastMask) != 0) :
                    floor.MapContour.Select(Point).ToArray();
                length = Local.Max(p => p.x);
                course = rolled ? RaidQuotaBridgeRoom.Sections(skewedApron) : Course(routes, floor, length);
                SurfaceRoutes = (sphereMask & (SphericalChamber.UpperMask | SphericalChamber.LowerMask)) switch
                {
                    SphericalChamber.UpperMask => new[] { SphereRoute(1) },
                    SphericalChamber.LowerMask => new[] { SphereRoute(-1) },
                    SphericalChamber.UpperMask | SphericalChamber.LowerMask => new[] { SphereRoute(1), SphereRoute(-1) },
                    _ => Array.Empty<Vector2[]>(),
                };
                Slabs = rolled ? new[]
                {
                    new Rect(0, -3f, RaidQuotaBridgeRoom.ApronLength, 6f),
                    new Rect(RaidQuotaBridgeRoom.ApronLength, -RaidQuotaBridgeRoom.HalfWidth,
                        length - RaidQuotaBridgeRoom.ApronLength, RaidQuotaBridgeRoom.HalfWidth * 2f),
                } : course == null && blocks != null ? blocks.Where(block => block.Role == BlockRole.Floor)
                    .Where(block => Mathf.Abs(block.Vertices.Max(vertex => Vector3.Dot(
                        V(vertex - floor.Pose.Position), V(floor.Pose.Up)))) < .005f)
                    .Select(block => Enclose(block.Vertices.Select(vertex => ProjectLocal(V(vertex), out _))))
                    .Where(slab => Contains(Local, slab.center)).ToArray()
                    : Array.Empty<Rect>();
                if (course == null) return;
                distances = new float[course.Length];
                for (int i = 1; i < course.Length; i++)
                    distances[i] = distances[i - 1] + Vector3.Distance(V(course[i - 1].Position), V(course[i].Position));
            }

            internal Vector2 Project(Vector3 world, out float height)
            {
                return ProjectLocal(Quaternion.Inverse(Room.rotation) * (world - Room.position), out height);
            }

            internal Vector3 MapSurfacePoint(Vector2 point)
            {
                if (CurvedDeck) return CurveFrame(point).position;
                Vector3 local = V(Floor.Pose.Position + Floor.Pose.Forward * point.x + Floor.Pose.Right * point.y);
                if (rolled && point.x >= length - .02f)
                    local = V(course[course.Length - 1].Position + course[course.Length - 1].Right * point.y);
                return Room.position + Room.rotation * local;
            }

            // These prepared decks use a swept haul route in place of a flat NavMesh surface.
            internal bool CurvedDeck => course != null && !rolled;

            internal Pose CurveFrame(Vector2 point)
            {
                float distance = point.x * distances[distances.Length - 1] / length;
                int i = Array.BinarySearch(distances, distance);
                i = Mathf.Clamp(i < 0 ? ~i : i, 1, course.Length - 1);
                float t = Mathf.InverseLerp(distances[i - 1], distances[i], distance);
                var a = course[i - 1];
                var b = course[i];
                Vector3 forward = Vector3.Lerp(V(a.Forward), V(b.Forward), t).normalized;
                Vector3 up = Vector3.Lerp(V(a.Up), V(b.Up), t).normalized;
                Vector3 local = Vector3.Lerp(V(a.Position), V(b.Position), t) +
                    Vector3.Cross(forward, up).normalized * point.y;
                return new Pose(Room.position + Room.rotation * local, Room.rotation * Quaternion.LookRotation(forward, up));
            }

            internal Vector2 ProjectLocal(Vector3 local, out float height)
            {
                if (rolled) return ProjectRolled(local, out height);
                if (course == null)
                {
                    Vector3 delta = local - V(Floor.Pose.Position);
                    height = Vector3.Dot(delta, V(Floor.Pose.Up));
                    return new Vector2(Vector3.Dot(delta, V(Floor.Pose.Forward)), Vector3.Dot(delta, V(Floor.Pose.Right)));
                }

                float best = float.PositiveInfinity;
                Vector2 point = default;
                height = 0f;
                for (int i = 1; i < course.Length; i++)
                {
                    Vector3 start = V(course[i - 1].Position);
                    Vector3 path = V(course[i].Position) - start;
                    float t = Mathf.Clamp01(Vector3.Dot(local - start, path) / path.sqrMagnitude);
                    Vector3 delta = local - (start + t * path);
                    if (delta.sqrMagnitude >= best) continue;
                    best = delta.sqrMagnitude;
                    Vector3 up = Vector3.Lerp(V(course[i - 1].Up), V(course[i].Up), t).normalized;
                    Vector3 right = Vector3.Lerp(V(course[i - 1].Right), V(course[i].Right), t).normalized;
                    height = Vector3.Dot(delta, up);
                    point = new Vector2(Mathf.Lerp(distances[i - 1], distances[i], t) / distances[distances.Length - 1] * length,
                        Vector3.Dot(delta, right));
                    // Clamped centres must not claim players beyond either end cap.
                    if ((i == 1 && t == 0f) || (i == course.Length - 1 && t == 1f))
                        point.x += Vector3.Dot(delta, path.normalized);
                }
                return point;
            }

            private Vector2 ProjectRolled(Vector3 local, out float height)
            {
                var start = course[0];
                var finish = course[course.Length - 1];
                Vector3 fromStart = local - V(start.Position);
                Vector3 fromFinish = local - V(finish.Position);
                float before = Vector3.Dot(fromStart, V(start.Forward));
                float after = Vector3.Dot(fromFinish, V(finish.Forward));
                if (before < 0f)
                {
                    height = local.y;
                    if (!skewedApron) return new Vector2(local.x, local.z);
                    // Develop the slanted back edge without shifting the truck
                    // threshold. At the seam lateral is the true section width.
                    float apronX = local.x / Mathf.Max(.5f, 1f + local.z / (5.5f * RaidQuotaBridgeRoom.ApronLength));
                    float lateralScale = Mathf.Lerp(1f, 1f / start.Right.Z, apronX / RaidQuotaBridgeRoom.ApronLength);
                    return new Vector2(apronX, local.z * lateralScale);
                }
                if (after >= 0f)
                {
                    height = Vector3.Dot(fromFinish, V(finish.Up));
                    return new Vector2(length + after, Vector3.Dot(fromFinish, V(finish.Right)));
                }

                // Locate the section planes and develop the ribbon in metres.
                // A point above or across the deck must retain its station and side.
                float best = float.PositiveInfinity;
                Vector2 point = default;
                height = 0f;
                float from = before;
                for (int i = 1; i < course.Length; i++)
                {
                    var a = course[i - 1];
                    var b = course[i];
                    Vector3 destination = V(b.Position);
                    float to = Vector3.Dot(local - destination, V(b.Forward));
                    if (from >= 0f && to <= 0f)
                    {
                        float t = from - to > .000001f ? from / (from - to) : 0f;
                        Vector3 delta = local - Vector3.Lerp(V(a.Position), destination, t);
                        if (delta.sqrMagnitude < best)
                        {
                            best = delta.sqrMagnitude;
                            height = Vector3.Dot(delta, Vector3.Lerp(V(a.Up), V(b.Up), t).normalized);
                            float lateral = Vector3.Dot(delta, Vector3.Lerp(V(a.Right), V(b.Right), t).normalized);
                            point = new Vector2(RaidQuotaBridgeRoom.ApronLength +
                                Mathf.Lerp(distances[i - 1], distances[i], t), lateral);
                        }
                    }
                    from = to;
                }
                return point;
            }

            private static ModulePose[] Course(IReadOnlyList<HaulRoute> routes, CatalogFloor floor, float length)
            {
                if (length < 3f) return null;
                foreach (var route in routes)
                {
                    var knots = route.Knots;
                    int start = Array.FindIndex(knots, p =>
                        (p.Position - floor.Pose.Position).LengthSquared() < .01f &&
                        System.Numerics.Vector3.Dot(p.Forward, floor.Pose.Forward) > .999f);
                    if (start < 0) continue;
                    var chosen = new List<ModulePose> { knots[start] };
                    float distance = 0f;
                    bool bends = false;
                    for (int i = start + 1; i < knots.Length; i++)
                    {
                        float step = (knots[i].Position - chosen[chosen.Count - 1].Position).Length();
                        if (step < .001f) continue;
                        distance += step;
                        if (distance > length + .25f) break;
                        bends |= System.Numerics.Vector3.Dot(knots[i].Up, floor.Pose.Up) < .995f;
                        chosen.Add(knots[i]);
                    }
                    if (bends && distance >= length - .25f && chosen.Count > 2) return chosen.ToArray();
                }
                return null;
            }

            internal void Place(Vector2 position, float angle)
            {
                Position = position;
                Angle = angle;
                Outline = Local.Select(Flat).ToArray();
                Bounds = Enclose(Outline);
            }

            internal Vector2 Flat(Vector2 point) => Position + Turn(point, Angle);

            internal int[] CoverTriangles(out Vector2 question)
            {
                // An unfolded footprint can be concave, including the sphere's dock extensions.
                // Clip inward ears of its polygon rather than filling its enclosing rectangle.
                float crossSum = 0f;
                for (int i = 0; i < Outline.Length; i++)
                    crossSum += Cross(Outline[i], Outline[(i + 1) % Outline.Length]);
                var corners = Enumerable.Range(0, Outline.Length).ToList();
                if (crossSum < 0f) corners.Reverse();
                var triangles = new List<int>((corners.Count - 2) * 3);
                float largest = 0f;
                question = Bounds.center;
                bool centerInside = Contains(Outline, question);
                while (corners.Count > 2)
                {
                    bool clipped = false;
                    for (int i = 0; i < corners.Count; i++)
                    {
                        int first = corners[(i + corners.Count - 1) % corners.Count];
                        int middle = corners[i];
                        int last = corners[(i + 1) % corners.Count];
                        Vector2 a = Outline[first], b = Outline[middle], c = Outline[last];
                        float area = Cross(b - a, c - b);
                        const float tolerance = .0001f;
                        if (area < -tolerance) continue;
                        if (area > tolerance)
                        {
                            if (corners.Any(index => index != first && index != middle && index != last &&
                                Inside(Outline[index], a, b, c))) continue;
                            triangles.Add(first);
                            triangles.Add(middle);
                            triangles.Add(last);
                            if (!centerInside && area > largest)
                            {
                                largest = area;
                                question = (a + b + c) / 3;
                            }
                        }
                        corners.RemoveAt(i);
                        clipped = true;
                        break;
                    }
                    if (!clipped)
                        throw new InvalidOperationException("Cannot triangulate the map contour of " + Floor.Id);
                }
                return triangles.ToArray();

                static bool Inside(Vector2 p, Vector2 a, Vector2 b, Vector2 c) =>
                    Cross(b - a, p - a) >= 0f && Cross(c - b, p - b) >= 0f && Cross(a - c, p - c) >= 0f;
            }

            private static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;

            internal float FloorDistance(Vector3 position, out Vector2 point, bool strict = false)
            {
                point = Project(position, out float height);
                if (sphereMask != 0 && point.sqrMagnitude + height * height <= Mathf.Pow(SphericalChamber.Radius + .32f, 2))
                {
                    float leadStart = SphericalChamber.BranchFrame(1, SphericalChamber.BranchPhaseCount - 1, 0, 0).Position.Y;
                    int branch = height > 0f ? SphericalChamber.UpperMask : SphericalChamber.LowerMask;
                    if ((sphereMask & branch) != 0 && Mathf.Abs(height) >= leadStart && Mathf.Abs(point.x) <= SphericalChamber.HalfWidth &&
                        point.y >= -2.8f && point.y <= .28f)
                        return float.PositiveInfinity;
                    return 0f;
                }
                if (mobius && Contains(Local, point))
                {
                    float roomY = (Quaternion.Inverse(Room.rotation) * (position - Room.position)).y;
                    if (roomY >= -.25f && roomY <= MobiusHall.InteriorHeight + .25f)
                    {
                        bool ceilingHalf = roomY >= MobiusHall.InteriorHeight / 2f;
                        return (Floor.Id == "ceiling") == ceilingHalf ? 0f : float.PositiveInfinity;
                    }
                }
                return ContactDistance(point, height, strict ? .015f : .42f);
            }

            private static Vector2[] SphereRoute(int side)
            {
                var start = SphericalChamber.BranchFrame(side, 0, 0, 0).Position;
                var turn = SphericalChamber.BranchFrame(side, 0, 1, 0).Position;
                return new[] { new Vector2(start.X, start.Z), new Vector2(turn.X, turn.Z) };
            }

            internal float ContactDistance(Vector2 point, float height, float margin = .42f)
            {
                if (height < -.28f || height > 2.8f) return float.PositiveInfinity;
                float horizontal = Contains(Local, point) ? 0f : Vector2.Distance(point, Boundary(Local, point, out _));
                if (horizontal > margin) return float.PositiveInfinity;
                return Mathf.Abs(height) + horizontal * 2f;
            }
        }

        internal readonly struct End
        {
            internal readonly FloorView Floor;
            internal readonly Vector2 Point;
            internal readonly Vector2 Edge;
            internal readonly Vector2 Outward;
            internal readonly Vector2 Across;
            internal readonly float Width;
            internal readonly bool Interior;
            internal readonly Pose Opening;
            internal readonly float OpeningHeight;
            internal readonly string DockId;

            internal End(FloorView floor, Vector2 point, Vector2? expectedOutward = null, float width = 3f,
                bool interior = false, Vector2? across = null, Pose opening = default, float height = 0f,
                string dockId = null)
            {
                Floor = floor;
                Point = point;
                Width = width;
                Interior = interior;
                Opening = opening;
                OpeningHeight = height;
                DockId = dockId;
                if (Interior)
                {
                    Edge = point;
                    Outward = expectedOutward is Vector2 direction && direction.sqrMagnitude > .0001f
                        ? direction : Vector2.right;
                    Across = across is Vector2 span && span.sqrMagnitude > .0001f
                        ? span.normalized : new Vector2(-Outward.y, Outward.x);
                }
                else
                {
                    Edge = Boundary(floor.Local, point, out var outward);
                    Outward = expectedOutward.HasValue && Vector2.Dot(expectedOutward.Value, outward) > .55f
                        ? expectedOutward.Value : outward;
                    Across = new Vector2(-outward.y, outward.x);
                }
            }

            internal Vector2 Outside => Floor.Flat(Edge + Outward * 1.3f);

            internal bool IsNearOpening(Vector3 position, float inside)
            {
                if (OpeningHeight == 0f) return false;
                Vector3 local = Quaternion.Inverse(Opening.rotation) * (position - Opening.position);
                return local.z >= -inside && local.z <= .25f &&
                    Mathf.Abs(local.x) <= Width / 2 && Mathf.Abs(local.y) <= OpeningHeight / 2 + .12f;
            }
        }

        internal sealed class Link
        {
            internal readonly End A;
            internal readonly End B;
            internal readonly Vector3[] Transition;
            internal readonly bool Stairs;
            internal readonly bool Rotary;
            internal bool SharedSill;
            internal float DisplayWidth = CorridorWidth;
            internal Vector2[] Path;
            internal bool Straight;
            internal bool PlanarStair => Stairs && A.Floor.Owner != null && A.Floor.Owner == B.Floor.Owner &&
                System.Numerics.Vector3.Dot(A.Floor.Floor.Pose.Up, B.Floor.Floor.Pose.Up) > .999f;
            internal bool Bridge => !Stairs && !Rotary && Transition != null && Transition.Length > 1;
            internal Vector2 Start => A.Floor.Flat(A.Edge);
            internal Vector2 Finish => B.Floor.Flat(B.Edge);
            internal bool Visited;
            internal float ExploredFromA;
            internal float ExploredFromB;

            internal Link(End a, End b, Vector3[] transition = null, bool stairs = false, bool rotary = false)
            {
                A = a;
                B = b;
                Transition = transition;
                Stairs = stairs;
                Rotary = rotary;
            }

            internal bool TryProjectTransition(Vector3 position, out float progress, out Vector3 tangent, out float error)
            {
                progress = 0f;
                tangent = default;
                error = float.PositiveInfinity;
                if (Transition == null)
                {
                    if (!A.IsNearOpening(position, .55f) && !B.IsNearOpening(position, .55f)) return false;
                    Vector3 from = A.Opening.position - A.Opening.rotation * Vector3.forward * .55f;
                    Vector3 to = B.Opening.position - B.Opening.rotation * Vector3.forward * .55f;
                    Vector3 span = to - from;
                    if (span.sqrMagnitude < .001f) return false;
                    tangent = span.normalized;
                    progress = Mathf.Clamp01(Vector3.Dot(position - from, span) / span.sqrMagnitude);
                    error = (position - Vector3.Lerp(from, to, progress)).sqrMagnitude;
                    return true;
                }
                float distance = 0f;
                for (int i = 1; i < Transition.Length; i++)
                {
                    Vector3 start = Transition[i - 1];
                    Vector3 segment = Transition[i] - start;
                    float length = segment.magnitude;
                    if (length < .001f) continue;
                    float t = Mathf.Clamp01(Vector3.Dot(position - start, segment) / segment.sqrMagnitude);
                    float offset = (position - (start + segment * t)).sqrMagnitude;
                    if (offset < error)
                    {
                        error = offset;
                        progress = distance + length * t;
                        tangent = segment / length;
                    }
                    distance += length;
                }
                if (distance < .001f || error > 1.4f * 1.4f) return false;
                progress /= distance;
                return progress > .12f && progress < .88f;
            }
        }

        internal sealed class Door
        {
            internal readonly End End;
            internal readonly Color32 Color;
            internal readonly bool Portal;
            internal bool Revealed;
            internal Pose? HatchApproach;

            internal Door(End end, Color32 color, bool portal) { End = end; Color = color; Portal = portal; }

            internal bool CanDiscover(Vector3 position)
            {
                if (End.IsNearOpening(position, 1.8f)) return true;
                if (!(HatchApproach is Pose pad)) return false;
                Vector3 local = Quaternion.Inverse(pad.rotation) * (position - pad.position);
                return local.y >= -.22f && local.y <= 2.2f &&
                    local.x * local.x + local.z * local.z <= 1f;
            }

            internal (Vector2 From, Vector2 To) PortalStroke()
            {
                Vector2 center = End.Interior ? End.Point : End.Edge;
                Vector2 half = End.Across * (End.Width / 2f);
                return (End.Floor.Flat(center - half), End.Floor.Flat(center + half));
            }
        }

        private readonly List<FloorView> floors;
        private readonly List<Link> links;
        private readonly List<Door> doors;
        private float scale;
        private Vector2 origin;
        internal FloorView Stock { get; }
        internal FloorView Entrance { get; }
        internal IReadOnlyList<FloorView> Floors => floors;
        internal IReadOnlyList<Link> Links => links;
        internal IReadOnlyList<Door> Doors => doors;
        private readonly List<(Door A, Door B)> portalPairs = new();

        internal static RaidMapPlan Create(RaidPlan plan, Bounds? startBounds = null,
            RingRuntime ring = null, RaidPlan.End? ringEntrance = null, Matrix4x4? ringWorldToPlan = null,
            IEnumerable<RaidPlan.Room> preparedRooms = null)
        {
            var floors = new List<FloorView>();
            var byRoom = new Dictionary<RaidPlan.Room, Dictionary<string, FloorView>>();
            var links = new List<Link>();
            var doors = new List<Door>();
            var portalPairs = new List<(Door A, Door B)>();
            var flat = new Dictionary<FloorView, RaidPlanarLayout.FlatPose>();
            void Bind(FloorView view, int room, string floor)
            {
                if (!plan.IsCoop && plan.Planar != null && plan.Planar.TryGetPose(room, floor, out var pose))
                    flat.Add(view, pose);
            }
            foreach (var room in plan.Rooms)
            {
                var views = room.Module.Floors.ToDictionary(f => f.Id,
                    f => new FloorView(f, room.Frame, room.Module.Routes, room.Module.Geometry, room.Module.Id) { Owner = room });
                byRoom.Add(room, views);
                var ordered = room.Module.Floors.Select(floor => views[floor.Id]).ToArray();
                floors.AddRange(ordered);
                foreach (var view in ordered) Bind(view, room.Index, view.Floor.Id);
                if (RaidQuotaBridgeRoom.IsVariant(room.Module.Id))
                {
                    var ground = views[RaidQuotaBridgeRoom.Ground];
                    var dock = views[RaidQuotaBridgeRoom.Dock];
                    float x = ground.Local.Max(point => point.x);
                    // The planner pins these charts edge to edge. Render the
                    // opening on both halves without inserting a passage gap.
                    var groundEnd = new End(ground, new Vector2(x, 0), Vector2.right, RaidQuotaBridgeRoom.HalfWidth * 2f);
                    var dockEnd = new End(dock, Vector2.zero, Vector2.left, RaidQuotaBridgeRoom.HalfWidth * 2f);
                    if (plan.IsCoop) Physical(groundEnd, dockEnd);
                    else
                    {
                        doors.Add(new Door(groundEnd, Color.white, false));
                        doors.Add(new Door(dockEnd, Color.white, false));
                    }
                }
                else if (plan.IsCoop && room.Module.Id == RaidQuotaRotaryRoom.Id)
                {
                    var near = views["ground"];
                    var far = views[RaidQuotaRotaryRoom.LoadingFloor];
                    float width = RaidQuotaRotaryRoom.DeckHalfWidth * 2f;
                    var start = new End(near, new Vector2(near.Local.Max(point => point.x), 0), Vector2.right, width);
                    var finish = new End(far, Vector2.zero, Vector2.left, width);
                    links.Add(new Link(start, finish, rotary: true) { DisplayWidth = width });
                }
                else ConnectFloors(room.Module.Routes, ordered, links, plan.IsCoop);

            }

            End DockEnd(RaidPlan.End end, float? opening = null)
            {
                var floor = byRoom[end.Room][end.Dock.FloorId];
                bool hatch = (end.Dock.Use & (DockUse.UpperPortal | DockUse.LowerPortal)) != 0;
                var threshold = end.Dock.Threshold;
                Vector3 direction = V(hatch ? threshold.Up : threshold.Forward);
                Vector2 across = floor.ProjectLocal(V(threshold.Position + threshold.Right), out _) -
                    floor.ProjectLocal(V(threshold.Position - threshold.Right), out _);
                return new End(floor, Point(end.Dock.MapPoint),
                    new Vector2(Vector3.Dot(direction, V(floor.Floor.Pose.Forward)),
                        Vector3.Dot(direction, V(floor.Floor.Pose.Right))).normalized,
                    opening ?? end.Dock.Opening.X, hatch, across,
                    new Pose(end.Sill + end.Up * (end.Dock.Opening.Y / 2), Quaternion.LookRotation(end.Outward, end.Up)),
                    end.Dock.Opening.Y, end.Dock.Id);
            }

            void Physical(End a, End b, Vector3[] course = null)
            {
                links.Add(new Link(a, b, course)
                {
                    DisplayWidth = plan.IsCoop ? Mathf.Min(a.Width, b.Width) : CorridorWidth
                });
                doors.Add(new Door(a, Color.white, false));
                doors.Add(new Door(b, Color.white, false));
            }

            Vector3[] FoldCourse(RaidPlan.FreightLink link) => link.Fold?.Module.Routes[0].Knots
                .Select(knot => link.Fold.Point(knot.Position)).ToArray();
            foreach (var link in plan.Freight.Where(link => link.To.Room != plan.RingRoom))
                Physical(DockEnd(link.From), DockEnd(link.To), FoldCourse(link));
            foreach (var (from, to) in plan.HandPassages)
            {
                float width = Mathf.Min(from.Dock.Opening.X, to.Dock.Opening.X);
                Physical(DockEnd(from, width), DockEnd(to, width));
            }

            // Draw the native truck using its stock map floor extent where it is present.
            var entrance = plan.Entrance;
            var outward = entrance.Outward;
            var stockPose = new Pose(entrance.Sill, Quaternion.LookRotation(Vector3.Cross(outward, Vector3.up), Vector3.up));
            float depth = plan.Planar == null ? 9f : RaidPlanarLayout.StockDepth;
            float halfWidth = plan.Planar == null ? 3.5f : RaidPlanarLayout.StockHalfWidth;
            if (startBounds.HasValue)
            {
                Bounds bounds = startBounds.Value;
                Vector3 offset = bounds.center - entrance.Sill;
                depth = Mathf.Max(depth, Vector3.Dot(offset, outward) + Vector3.Dot(bounds.extents, Abs(outward)));
                Vector3 lateral = stockPose.rotation * Vector3.forward;
                halfWidth = Mathf.Max(halfWidth,
                    Mathf.Abs(Vector3.Dot(offset, lateral)) + Vector3.Dot(bounds.extents, Abs(lateral)));
            }
            var stock = Rectangle("stock-start", stockPose, new Rect(0, -halfWidth, depth, halfWidth * 2f));
            stock.Revealed = true;
            floors.Insert(0, stock);
            Bind(stock, RaidPlanarLayout.Stock, RaidPlanarLayout.StockFloor);
            var entranceEnd = DockEnd(entrance);
            // The truck opens directly onto its entrance deck. Show its actual
            // shape from the truck without discovering the rooms beyond it.
            entranceEnd.Floor.Revealed = true;
            var stockOpening = new Pose(entranceEnd.Opening.position, Quaternion.LookRotation(-entrance.Outward, entrance.Up));
            Physical(new End(stock, Vector2.zero, Vector2.left, entranceEnd.Width, opening: stockOpening,
                height: entranceEnd.OpeningHeight), entranceEnd);

            int pair = 0;
            void PortalPair(End a, End b)
            {
                var color = pair < PairColors.Length ? PairColors[pair] :
                    (Color32)Color.HSVToRGB(Mathf.Repeat(pair * .618034f, 1f), .68f, .96f);
                var first = new Door(a, color, true);
                var second = new Door(b, color, true);
                doors.Add(first);
                doors.Add(second);
                portalPairs.Add((first, second));
                pair++;
            }
            foreach (var (a, b) in plan.Portals) PortalPair(DockEnd(a), DockEnd(b));
            foreach (var room in preparedRooms ?? Array.Empty<RaidPlan.Room>())
            foreach (var (a, b) in room.Module.InternalPortals)
                PortalPair(DockEnd(new RaidPlan.End(room, room.Module.Docks.Single(dock => dock.Id == a))),
                    DockEnd(new RaidPlan.End(room, room.Module.Docks.Single(dock => dock.Id == b))));

            if (ring && ringEntrance.HasValue)
            {
                Matrix4x4 frame = ringWorldToPlan ?? Matrix4x4.identity;
                Quaternion rotation = frame.rotation;
                var branch = ring.Rooms.Select(room => Rectangle(room.name,
                    new Pose(frame.MultiplyPoint3x4(room.position), rotation * room.rotation), new Rect(-6, -6, 12, 12))).ToArray();
                floors.AddRange(branch);
                foreach (var view in branch) Bind(view, plan.RingRoom.Index, view.Floor.Id);
                var entry = RingRuntime.Marker(ring.Rooms[0], "Quota__South_Truck");
                Vector3 point = frame.MultiplyPoint3x4(entry.position);
                Vector3[] courseToRing = FoldCourse(plan.RingLink)?.Append(point).ToArray();
                var ringOpening = new Pose(point + frame.MultiplyVector(entry.up) * 2f, rotation * entry.rotation);
                Physical(DockEnd(ringEntrance.Value), new End(branch[0], branch[0].Project(point, out _),
                    width: 4.5f, opening: ringOpening, height: 4f), courseToRing);

                string[] bridges = { "BridgeQuotaLoot1", "BridgeLoot1Loot2" };
                for (int i = 0; i < bridges.Length; i++)
                {
                    var bridge = ring.Ring.Find(bridges[i]);
                    Vector3[] course = BridgeCourse(bridge).Select(frame.MultiplyPoint3x4).ToArray();
                    Physical(new End(branch[i], branch[i].Project(course[0], out _)),
                        new End(branch[i + 1], branch[i + 1].Project(course[course.Length - 1], out _)), course);
                }

                End PortalEnd(PortalEnd portal)
                {
                    var floor = branch[Array.IndexOf(ring.Rooms, portal.Room)];
                    Vector3 point = frame.MultiplyPoint3x4(portal.Marker.position);
                    Vector3 right = frame.MultiplyVector(portal.Orientation * Vector3.right);
                    Vector2 across = floor.Project(point + right, out _) - floor.Project(point - right, out _);
                    return new End(floor, floor.Project(point, out _), width: portal.Width, interior: portal.Upper,
                        across: across, opening: new Pose(frame.MultiplyPoint3x4(portal.Center), rotation * portal.Orientation),
                        height: portal.Height);
                }
                foreach (var portal in ring.Portals) PortalPair(PortalEnd(portal.A), PortalEnd(portal.B));
            }

            var map = new RaidMapPlan(floors, links, doors, stock, entranceEnd.Floor, flat, plan.IsCoop);
            map.portalPairs.AddRange(portalPairs);
            return map;
        }

        private static FloorView Rectangle(string name, Pose pose, Rect bounds) =>
            new FloorView(new CatalogFloor(name, GrayBuilder.Level, new[]
            {
                new System.Numerics.Vector2(bounds.xMin, bounds.yMin), new System.Numerics.Vector2(bounds.xMax, bounds.yMin),
                new System.Numerics.Vector2(bounds.xMax, bounds.yMax), new System.Numerics.Vector2(bounds.xMin, bounds.yMax),
            }), pose, Array.Empty<HaulRoute>());

        private static Vector3[] BridgeCourse(Transform bridge)
        {
            Vector3 start = RingRuntime.Marker(bridge, bridge.name + "__Start").localPosition;
            Vector3 end = RingRuntime.Marker(bridge, bridge.name + "__End").localPosition;
            Vector3 delta = end - start;
            const int segments = 12;
            return Enumerable.Range(0, segments + 1).Select(i =>
            {
                float angle = Mathf.PI / 2f * i / segments;
                return bridge.TransformPoint(start + new Vector3(0, delta.y * (1 - Mathf.Cos(angle)), delta.z * Mathf.Sin(angle)));
            }).ToArray();
        }

        private RaidMapPlan(List<FloorView> floors, List<Link> links, List<Door> doors,
            FloorView stock, FloorView entrance, IReadOnlyDictionary<FloorView, RaidPlanarLayout.FlatPose> flat, bool coop)
        {
            this.floors = floors;
            this.links = links;
            this.doors = doors;
            Stock = stock;
            Entrance = entrance;
            if (coop)
            {
                PlaceCoopFloors();
                return;
            }
            if (flat.Count == floors.Count)
            {
                foreach (var (floor, pose) in flat) floor.Place(pose.Position, pose.Angle);
                FitCanvas();
                foreach (var link in links)
                {
                    link.Path = new[] { link.Start, link.Finish };
                    link.Straight = true;
                }
                return;
            }
            // Older seeds can use the physical-placement fallback without a flat
            // plan. Route around the complete rolled quota as one contiguous
            // footprint, then split it into its two projection charts.
            var joined = floors.Where(floor => floor.Floor.Id == RaidQuotaBridgeRoom.Dock &&
                RaidQuotaBridgeRoom.IsVariant(floor.Owner?.Module.Id)).Select(dock =>
                {
                    var ground = floors.Single(floor => floor.Owner == dock.Owner &&
                        floor.Floor.Id == RaidQuotaBridgeRoom.Ground);
                    return (Ground: ground, Dock: dock, Outline: ground.Local, Index: floors.IndexOf(dock));
                }).ToArray();
            foreach (var (ground, dock, _, _) in joined)
            {
                ground.Local = RaidQuotaBridgeRoom.MapFootprint(ground.Owner.Module).Select(Point).ToArray();
                floors.Remove(dock);
            }
            const int placementAttempts = 64;
            for (int attempt = 0; attempt < placementAttempts; attempt++)
            {
                if (!TryArrangePassages(Gap, attempt)) continue;
                FitCanvas(rotatePassages: true);
                RestoreCharts();
                return;
            }
            for (int pass = 0; pass < 3; pass++)
            for (int attempt = 0; attempt < 4; attempt++)
            {
                float gap = Gap + attempt * 2f;
                if (pass == 2)
                {
                    // Some folded layouts do not admit straight corridors under the bounded
                    // placement search. Keep their physical connections on the original map.
                    foreach (var link in links) link.Straight = false;
                    ArrangeWithRoutedPassages(gap);
                    MarkClearLinks(new HashSet<FloorView>(floors), new List<Link>(), requireStraightBridges: false);
                }
                else if (!Arrange(gap, attempt % 2 != 0, requireStraightBridges: pass == 0)) continue;

                FitCanvas();
                if (TryRouteLinks())
                {
                    MergeCollinearBridges();
                    RestoreCharts();
                    return;
                }
                if (pass == 2)
                {
                    // Shared approaches can make a reserved straight strip block another
                    // real passage. Keep the connected map in that case.
                    foreach (var link in links) link.Straight = false;
                    if (TryRouteLinks(smooth: false))
                    {
                        MergeCollinearBridges();
                        RestoreCharts();
                        return;
                    }
                }
            }
            throw new InvalidOperationException("No non-crossing physical route on the flat raid map.");

            void RestoreCharts()
            {
                foreach (var (ground, dock, outline, index) in joined.OrderBy(item => item.Index))
                {
                    ground.Local = outline;
                    ground.Place(ground.Position, ground.Angle);
                    dock.Place(ground.Flat(new Vector2(outline.Max(p => p.x), 0)), ground.Angle);
                    floors.Insert(index, dock);
                }
            }

            void FitCanvas(bool rotatePassages = false)
            {
                Rect extent = Enclose(floors.SelectMany(f => f.Outline));
                if (extent.height > extent.width)
                {
                    foreach (var floor in floors) floor.Place(Turn(floor.Position, -90f), floor.Angle - 90f);
                    if (rotatePassages)
                    {
                        foreach (var link in links)
                        {
                            link.Path[0] = link.Start;
                            for (int i = 1; i < link.Path.Length - 1; i++)
                                link.Path[i] = Turn(link.Path[i], -90f);
                            link.Path[link.Path.Length - 1] = link.Finish;
                        }
                    }
                    extent = Enclose(floors.SelectMany(f => f.Outline));
                }
                scale = Mathf.Min((Width - 2 * Margin) / extent.width, (Height - 2 * Margin) / extent.height);
                origin = new Vector2(Width * .5f, Height * .5f) - extent.center * scale;
            }
        }

        private void MergeCollinearBridges()
        {
            foreach (var bridge in links.Where(link => link.Bridge && !link.Straight))
            {
                Vector2 span = bridge.Finish - bridge.Start;
                float length = span.magnitude;
                if (length < .001f) continue;
                Vector2 direction = span / length;
                Vector2 normal = new(-direction.y, direction.x);
                float previous = 0f;
                bool collinear = true;
                foreach (var point in bridge.Path)
                {
                    Vector2 offset = point - bridge.Start;
                    float distance = Vector2.Dot(offset, direction);
                    if (Mathf.Abs(Vector2.Dot(offset, normal)) > .001f ||
                        distance < previous - .001f || distance > length + .001f)
                    {
                        collinear = false;
                        break;
                    }
                    previous = distance;
                }
                if (!collinear) continue;
                bridge.Path = new[] { bridge.Start, bridge.Finish };
                bridge.Straight = true;
            }
        }

        private bool TryRouteLinks(bool smooth = true) => RouteLinks(reverse: false, clearance: 2, smooth) ||
            RouteLinks(reverse: true, clearance: 2, smooth) || RouteLinks(reverse: false, clearance: 1, smooth);

        private bool RouteLinks(bool reverse, int clearance, bool smooth)
        {
            bool[] blocked = RasterizeFootprints();
            foreach (var link in links.Where(link => link.Straight))
            {
                Vector2Int from = Pixel(link.Start), to = Pixel(link.Finish);
                link.Path = new[] { link.Start, link.Finish };
                int padding = Mathf.Max(clearance, Mathf.CeilToInt(CorridorWidth * .5f * scale));
                ReserveSegment(blocked, from, to, padding);
            }
            var routes = links.Where(link => !link.Straight)
                .Select(link => (Link: link, From: Pixel(link.A.Outside), To: Pixel(link.B.Outside)))
                .OrderBy(route => (reverse ? -1 : 1) * (route.From - route.To).sqrMagnitude).ToArray();
            for (int i = 0; i < routes.Length; i++)
            {
                var (link, from, to) = routes[i];
                var clear = (bool[])blocked.Clone();
                for (int next = i + 1; next < routes.Length; next++)
                {
                    Reserve(clear, routes[next].From, clearance);
                    Reserve(clear, routes[next].To, clearance);
                }
                Vector2Int[] path = Trace(from, to, clear);
                if (path == null) return false;
                var simplified = smooth ? Simplify(path, clear) : StraightRuns(path);
                link.Path = new[] { link.Start, link.A.Outside }
                    .Concat(simplified.Skip(1).Take(simplified.Count - 2).Select(Unpixel))
                    .Concat(new[] { link.B.Outside, link.Finish }).ToArray();
                if (smooth)
                {
                    Reserve(blocked, simplified[0], clearance);
                    for (int point = 1; point < simplified.Count; point++)
                        ReserveSegment(blocked, simplified[point - 1], simplified[point], clearance);
                }
                else
                {
                    foreach (var point in path) Reserve(blocked, point, clearance);
                }
            }
            return true;
        }

        private static List<Vector2Int> StraightRuns(Vector2Int[] path)
        {
            var turns = new List<Vector2Int> { path[0] };
            for (int i = 2; i < path.Length; i++)
                if (path[i] - path[i - 1] != path[i - 1] - path[i - 2]) turns.Add(path[i - 1]);
            turns.Add(path[path.Length - 1]);
            return turns;
        }

        private static List<Vector2Int> Simplify(Vector2Int[] path, bool[] blocked)
        {
            var simplified = new List<Vector2Int> { path[0] };
            for (int from = 0; from < path.Length - 1;)
            {
                int next = from + 1;
                // Preserve navigable bends but remove artificial runs of one-pixel corners.
                for (int end = Mathf.Min(path.Length - 1, from + 48); end > next; end--)
                {
                    if (!SegmentPixels(path[from], path[end]).All(point => !blocked[point.y * Width + point.x])) continue;
                    next = end;
                    break;
                }
                simplified.Add(path[next]);
                from = next;
            }
            return simplified;
        }

        private static void ReserveSegment(bool[] blocked, Vector2Int from, Vector2Int to, int clearance)
        {
            foreach (var point in SegmentPixels(from, to)) Reserve(blocked, point, clearance);
        }

        private static IEnumerable<Vector2Int> SegmentPixels(Vector2Int from, Vector2Int to)
        {
            Vector2Int previous = from;
            yield return from;
            int steps = Mathf.Max(Mathf.Abs(to.x - from.x), Mathf.Abs(to.y - from.y));
            for (int step = 1; step <= steps; step++)
            {
                Vector2Int point = Vector2Int.RoundToInt(Vector2.Lerp(from, to, step / (float)steps));
                if (point.x != previous.x && point.y != previous.y)
                {
                    yield return new Vector2Int(previous.x, point.y);
                    yield return new Vector2Int(point.x, previous.y);
                }
                yield return point;
                previous = point;
            }
        }

        private static void Reserve(bool[] blocked, Vector2Int point, int clearance)
        {
            for (int y = Mathf.Max(0, point.y - clearance); y <= Mathf.Min(Height - 1, point.y + clearance); y++)
            for (int x = Mathf.Max(0, point.x - clearance); x <= Mathf.Min(Width - 1, point.x + clearance); x++)
                blocked[y * Width + x] = true;
        }

        private static void ConnectFloors(IReadOnlyList<HaulRoute> routes, FloorView[] floors, List<Link> links, bool coop)
        {
            if (floors.Length < 2) return;
            var added = new HashSet<(FloorView, FloorView)>();
            foreach (var route in routes)
            {
                if (route.Flight.HasValue) continue;
                FloorView previous = null;
                Vector2 previousPoint = default;
                int previousKnot = 0;
                for (int knotIndex = 0; knotIndex < route.Knots.Length; knotIndex++)
                {
                    ModulePose knot = route.Knots[knotIndex];
                    FloorView surface = null;
                    Vector2 point = default;
                    float best = .32f;
                    foreach (var candidate in floors)
                    {
                        Vector2 location = candidate.ProjectLocal(V(knot.Position), out float height);
                        float distance = candidate.ContactDistance(location, height);
                        if (distance >= best) continue;
                        best = distance;
                        surface = candidate;
                        point = location;
                    }
                    if (surface == null) continue;
                    if (previous != null && surface != previous && added.Add((previous, surface)))
                    {
                        added.Add((surface, previous));
                        // A shared threshold belongs to both floors. Use the first contact, even
                        // when the old floor won the distance tie at that exact route knot.
                        int landingKnot = knotIndex;
                        Vector2 landing = point;
                        for (int i = previousKnot; i < knotIndex; i++)
                        {
                            Vector2 contact = surface.ProjectLocal(V(route.Knots[i].Position), out float height);
                            if (surface.ContactDistance(contact, height) >= .32f) continue;
                            landingKnot = i;
                            landing = contact;
                            break;
                        }
                        Vector3[] transition = route.Knots.Skip(previousKnot).Take(landingKnot - previousKnot + 1)
                            .Select(frame => surface.Room.position + surface.Room.rotation * V(frame.Position)).ToArray();
                        bool stairs = landingKnot > previousKnot &&
                            Vector3.Distance(transition[0], transition[transition.Length - 1]) > .5f;
                        // Internal stairs can begin well inside the room. Their walkable knots
                        // are the openings, even when projecting them to the nearest wall is closer.
                        bool innerLanding = coop && stairs;
                        float width = innerLanding ? CorridorWidth : 3f;
                        Vector2? outwardA = null, outwardB = null;
                        if (innerLanding)
                        {
                            outwardA = previous.Project(transition[1], out _) - previousPoint;
                            outwardB = surface.Project(transition[transition.Length - 2], out _) - landing;
                        }
                        var a = new End(previous, previousPoint, outwardA, width, interior: innerLanding);
                        var b = new End(surface, landing, outwardB, width, interior: innerLanding);
                        links.Add(new Link(a, b, transition, stairs));
                    }
                    previous = surface;
                    previousPoint = point;
                    previousKnot = knotIndex;
                }
            }
        }

        // Reserve a passage as its destination floor is placed. Leaving that strip
        // free keeps later rooms from separating two already connected doorways.
        private bool TryArrangePassages(float gap, int attempt)
        {
            const float padding = CorridorWidth * .5f + .1f;
            const int searchSteps = 8;
            var placed = new HashSet<FloorView> { Stock };
            var routes = new Dictionary<Link, Vector2[]>();
            var strips = new List<PassageStrip>();
            var ordered = links.ToArray();
            bool reverse = attempt == 1 || attempt > 1 && attempt % 2 == 0;
            if (attempt == 1) Array.Reverse(ordered);
            if (attempt > 1)
            {
                // Retry competing branches in a deterministic order. This search
                // has no effect on the random state used to generate the raid.
                uint state = (uint)(attempt - 1);
                for (int i = ordered.Length - 1; i > 0; i--)
                {
                    state = unchecked(state * 1664525u + 1013904223u);
                    int j = (int)((ulong)state * (uint)(i + 1) >> 32);
                    (ordered[i], ordered[j]) = (ordered[j], ordered[i]);
                }
            }
            Stock.Place(Vector2.zero, 180f);
            while (placed.Count < floors.Count)
            {
                var frontier = ordered.Where(link => placed.Contains(link.A.Floor) != placed.Contains(link.B.Floor)).ToArray();
                if (frontier.Length == 0)
                {
                    var detached = floors.First(floor => !placed.Contains(floor));
                    detached.Place(new Vector2(placed.Max(floor => floor.Bounds.xMax) + gap, 0f) -
                        Enclose(detached.Local).min, 0f);
                    placed.Add(detached);
                    continue;
                }

                var mouths = ordered.Where(link => !routes.ContainsKey(link))
                    .SelectMany(link => new[] { (Link: link, End: link.A), (Link: link, End: link.B) })
                    .Where(mouth => placed.Contains(mouth.End.Floor))
                    .Select(mouth => (mouth.Link, Strip: new PassageStrip(mouth.End.Floor.Flat(mouth.End.Edge), mouth.End.Outside, padding)))
                    .ToArray();
                if (!frontier.Any(Place)) return false;

                bool Place(Link link)
                {
                    bool fromA = placed.Contains(link.A.Floor);
                    End from = fromA ? link.A : link.B;
                    End to = fromA ? link.B : link.A;
                    Vector2 start = from.Floor.Flat(from.Edge);
                    Vector2 forward = Turn(from.Outward, from.Floor.Angle);
                    Vector2 side = new(-forward.y, forward.x);
                    float angle = Vector2.SignedAngle(to.Outward, -forward);
                    // Try short straight runs first, then three-leg offsets and right
                    // turns. Every candidate leaves both mouths along their normals.
                    for (int length = 1; length <= searchSteps; length++)
                    {
                        if (Try(new[] { start, start + forward * (length * gap) }, angle)) return true;
                        for (int across = 1; across < length; across++)
                        {
                            float along = (length - across) * gap;
                            Vector2 bend = start + forward * (along * .5f);
                            for (int sign = -1; sign <= 1; sign += 2)
                            {
                                Vector2 offset = side * (across * gap * sign * (reverse ? -1 : 1));
                                Vector2 finish = start + forward * along + offset;
                                if (Try(new[] { start, bend, bend + offset, finish }, angle)) return true;
                                Vector2 turn = start + forward * along;
                                float turned = Vector2.SignedAngle(to.Outward, -offset);
                                if (Try(new[] { start, turn, finish }, turned)) return true;
                            }
                        }
                    }
                    return false;

                    bool Try(Vector2[] path, float rotation)
                    {
                        to.Floor.Place(path[path.Length - 1] - Turn(to.Edge, rotation), rotation);
                        Rect bounds = Padded(to.Floor.Bounds, padding);
                        Rect separation = Padded(bounds, padding);
                        var footprint = new PassageStrip(to.Floor.Bounds);
                        var paddedFootprint = new PassageStrip(bounds);
                        if (placed.Any(floor => separation.Overlaps(floor.Bounds)) ||
                            strips.Any(footprint.Overlaps) ||
                            mouths.Any(mouth => mouth.Link != link && paddedFootprint.Overlaps(mouth.Strip)))
                            return false;
                        // Keep the other physical mouths on the new floor accessible as well.
                        foreach (Link next in ordered)
                        {
                            if (next == link) continue;
                            End mouth = next.A.Floor == to.Floor ? next.A : next.B;
                            if (mouth.Floor != to.Floor) continue;
                            Vector2 edge = to.Floor.Flat(mouth.Edge);
                            Vector2 outside = mouth.Outside;
                            var approach = new PassageStrip(edge, outside, padding);
                            if (placed.Any(floor => Meets(Padded(floor.Bounds, padding), edge, outside)) ||
                                strips.Any(approach.Overlaps))
                                return false;
                        }
                        var passage = new List<PassageStrip>(2 * path.Length - 3);
                        for (int i = 1; i < path.Length; i++)
                        {
                            Vector2 a = path[i - 1], b = path[i];
                            bool beforeLanding = i < path.Length - 1;
                            if (placed.Any(floor => (floor != from.Floor || i > 1) && Meets(Padded(floor.Bounds, padding), a, b)) ||
                                (beforeLanding && Meets(bounds, a, b)))
                                return false;
                            var strip = new PassageStrip(a, b, padding);
                            if (strips.Any(strip.Overlaps) ||
                                mouths.Any(mouth => mouth.Link != link && strip.Overlaps(mouth.Strip)))
                                return false;
                            passage.Add(strip);
                            if (beforeLanding)
                            {
                                var joint = new PassageStrip(Padded(new Rect(b, Vector2.zero), padding));
                                if (strips.Any(joint.Overlaps)) return false;
                                passage.Add(joint);
                            }
                        }
                        strips.AddRange(passage);
                        if (!fromA) Array.Reverse(path);
                        routes.Add(link, path);
                        placed.Add(to.Floor);
                        return true;
                    }
                }
            }

            // Layouts with another route between positioned floors can use the
            // general router if this placement has not reserved every passage.
            if (routes.Count != links.Count) return false;
            foreach (var link in links)
            {
                link.Path = routes[link];
                link.Straight = link.Path.Length == 2;
            }
            return true;
        }

        private readonly struct PassageStrip
        {
            private readonly Vector2 center;
            private readonly Vector2 forward;
            private readonly Vector2 lateral;
            private readonly float halfLength;
            private readonly float halfWidth;

            internal PassageStrip(Vector2 from, Vector2 to, float halfWidth)
            {
                Vector2 span = to - from;
                center = (from + to) * .5f;
                forward = span.normalized;
                lateral = new Vector2(-forward.y, forward.x);
                halfLength = span.magnitude * .5f;
                this.halfWidth = halfWidth;
            }

            internal PassageStrip(Rect bounds)
            {
                center = bounds.center;
                forward = Vector2.right;
                lateral = Vector2.up;
                halfLength = bounds.width * .5f;
                halfWidth = bounds.height * .5f;
            }

            internal bool Overlaps(PassageStrip other)
            {
                // End caps matter on short intermediate landings. Two opposite
                // approaches can be close there and still have clear map strips.
                Vector2 offset = center - other.center;
                return !Separated(other, forward, offset) && !Separated(other, lateral, offset) &&
                    !Separated(other, other.forward, offset) && !Separated(other, other.lateral, offset);
            }

            private bool Separated(PassageStrip other, Vector2 axis, Vector2 offset) =>
                Mathf.Abs(Vector2.Dot(offset, axis)) >= Extent(axis) + other.Extent(axis) - .008f;

            private float Extent(Vector2 axis) => halfLength * Mathf.Abs(Vector2.Dot(axis, forward)) +
                halfWidth * Mathf.Abs(Vector2.Dot(axis, lateral));
        }

        private bool Arrange(float gap, bool reverse, bool requireStraightBridges)
        {
            var placed = new HashSet<FloorView> { Stock };
            var corridors = new List<Link>();
            foreach (var link in links) link.Straight = false;
            Stock.Place(Vector2.zero, 180f);
            while (placed.Count != floors.Count)
            {
                var edges = links.Where(link => placed.Contains(link.A.Floor) != placed.Contains(link.B.Floor))
                    .OrderByDescending(link => link.Bridge).ToArray();
                if (edges.Length == 0)
                {
                    var detached = floors.First(floor => !placed.Contains(floor));
                    detached.Place(new Vector2(placed.Max(f => f.Bounds.xMax) + gap, 0f) - Enclose(detached.Local).min, 0f);
                    placed.Add(detached);
                    continue;
                }
                if (edges.Any(edge => Place(edge, edge.Bridge))) continue;
                if (!requireStraightBridges && edges.Any(edge => Place(edge, false))) continue;
                return false;
            }
            return MarkClearLinks(placed, corridors, requireStraightBridges);

            bool Place(Link edge, bool straight)
            {
                bool fromA = placed.Contains(edge.A.Floor);
                End from = fromA ? edge.A : edge.B;
                End to = fromA ? edge.B : edge.A;
                Vector2 direction = Turn(from.Outward, from.Floor.Angle);
                Vector2 lateral = new Vector2(-direction.y, direction.x);
                float angle = Vector2.SignedAngle(to.Outward, -direction);
                Vector2 start = from.Floor.Flat(from.Edge);
                Vector2 anchor = start - Turn(to.Edge, angle);
                for (int lane = 0; lane < 24; lane++)
                {
                    float along = gap + lane * gap;
                    for (int slot = 0; slot <= lane * 2; slot++)
                    {
                        int side = (slot % 2 == 0) == reverse ? 1 : -1;
                        float shift = (slot + 1) / 2 * side * gap;
                        to.Floor.Place(anchor + direction * along + lateral * shift, angle);
                        Rect bounds = Padded(to.Floor.Bounds, gap * .7f);
                        if (placed.Any(floor => bounds.Overlaps(floor.Bounds))) continue;
                        if (corridors.Any(link => Meets(bounds, link.Start, link.Finish))) continue;
                        Vector2 finish = to.Floor.Flat(to.Edge);
                        if (straight && !Clear(start, finish, from.Floor, to.Floor, placed, corridors)) continue;
                        placed.Add(to.Floor);
                        if (straight)
                        {
                            edge.Straight = true;
                            corridors.Add(edge);
                        }
                        return true;
                    }
                }
                return false;
            }
        }

        private bool MarkClearLinks(HashSet<FloorView> placed, List<Link> corridors, bool requireStraightBridges)
        {
            foreach (var link in links.Where(link => !link.Straight).OrderByDescending(link => link.Bridge))
            {
                Vector2 span = (link.Finish - link.Start).normalized;
                if (Vector2.Dot(span, Turn(link.A.Outward, link.A.Floor.Angle)) <= 0f ||
                    Vector2.Dot(-span, Turn(link.B.Outward, link.B.Floor.Angle)) <= 0f ||
                    !Clear(link.Start, link.Finish, link.A.Floor, link.B.Floor, placed, corridors))
                {
                    if (requireStraightBridges && link.Bridge) return false;
                    continue;
                }
                link.Straight = true;
                corridors.Add(link);
            }
            return true;
        }

        private static bool Clear(Vector2 from, Vector2 to, FloorView a, FloorView b,
            IEnumerable<FloorView> placed, IEnumerable<Link> corridors)
        {
            const float padding = CorridorWidth * .5f + .1f;
            if (placed.Any(floor => floor != a && floor != b && Meets(Padded(floor.Bounds, padding), from, to)))
                return false;
            return !corridors.Any(other =>
                SegmentDistance(from, to, other.Start, other.Finish) < CorridorWidth + .2f);
        }

        private static Rect Padded(Rect rect, float distance) =>
            Rect.MinMaxRect(rect.xMin - distance, rect.yMin - distance, rect.xMax + distance, rect.yMax + distance);

        private static bool Meets(Rect rect, Vector2 from, Vector2 to)
        {
            var delta = to - from;
            float enter = 0f, exit = 1f;
            return Clip(from.x, delta.x, rect.xMin, rect.xMax) && Clip(from.y, delta.y, rect.yMin, rect.yMax);

            bool Clip(float start, float movement, float min, float max)
            {
                if (Mathf.Abs(movement) < .0001f) return start >= min && start <= max;
                float a = (min - start) / movement, b = (max - start) / movement;
                enter = Mathf.Max(enter, Mathf.Min(a, b));
                exit = Mathf.Min(exit, Mathf.Max(a, b));
                return enter <= exit;
            }
        }

        private static float SegmentDistance(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
        {
            float abC = Cross(b - a, c - a), abD = Cross(b - a, d - a);
            float cdA = Cross(d - c, a - c), cdB = Cross(d - c, b - c);
            if (abC * abD < 0f && cdA * cdB < 0f) return 0f;
            return Mathf.Min(Distance(a, c, d), Distance(b, c, d), Distance(c, a, b), Distance(d, a, b));

            static float Cross(Vector2 x, Vector2 y) => x.x * y.y - x.y * y.x;
            static float Distance(Vector2 point, Vector2 start, Vector2 end)
            {
                Vector2 axis = end - start;
                if (axis.sqrMagnitude < .0001f) return Vector2.Distance(point, start);
                return Vector2.Distance(point, start + axis * Mathf.Clamp01(Vector2.Dot(point - start, axis) / axis.sqrMagnitude));
            }
        }

        private void ArrangeWithRoutedPassages(float gap)
        {
            var placed = new HashSet<FloorView> { Stock };
            Stock.Place(Vector2.zero, 180f);
            while (placed.Count != floors.Count)
            {
                var edge = links.FirstOrDefault(link => placed.Contains(link.A.Floor) != placed.Contains(link.B.Floor));
                if (edge == null)
                {
                    // Portal-only rooms have no physical planar anchor.
                    var floor = floors.First(candidate => !placed.Contains(candidate));
                    floor.Place(new Vector2(placed.Max(f => f.Bounds.xMax) + gap, 0f) - Enclose(floor.Local).min, 0f);
                    placed.Add(floor);
                    continue;
                }
                bool fromA = placed.Contains(edge.A.Floor);
                End from = fromA ? edge.A : edge.B;
                End to = fromA ? edge.B : edge.A;
                Vector2 direction = Turn(from.Outward, from.Floor.Angle);
                Vector2 lateral = new Vector2(-direction.y, direction.x);
                float angle = Vector2.SignedAngle(to.Outward, -direction);
                Vector2 start = from.Floor.Flat(from.Edge) - Turn(to.Edge, angle);
                for (int lane = 0; ; lane++)
                {
                    float along = gap + lane * gap;
                    bool found = false;
                    for (int slot = 0; slot <= lane * 2; slot++)
                    {
                        int shift = (slot + 1) / 2 * (slot % 2 == 0 ? -1 : 1);
                        to.Floor.Place(start + direction * along + lateral * (shift * gap), angle);
                        Rect bounds = to.Floor.Bounds;
                        bounds.min -= Vector2.one * (gap * .7f);
                        bounds.max += Vector2.one * (gap * .7f);
                        if (placed.Any(f => bounds.Overlaps(f.Bounds))) continue;
                        found = true;
                        break;
                    }
                    if (found) break;
                }
                placed.Add(to.Floor);
            }
        }

        private FloorView currentFloor;
        private FloorView lastRoom;
        private Link currentPassage;

        internal bool Project(Vector3 position, Vector3 forward, bool visit, out FloorView floor,
            out Vector2 point, out Vector2 heading)
        {
            return Project(position, forward, visit, out floor, out point, out heading, null);
        }

        internal bool ProjectPlayer(Vector3 position, Vector3 forward, Func<FloorView, bool> owns,
            out FloorView floor, out Vector2 point, out Vector2 heading)
        {
            return Project(position, forward, true, out floor, out point, out heading, owns);
        }

        private bool Project(Vector3 position, Vector3 forward, bool visit, out FloorView floor,
            out Vector2 point, out Vector2 heading, Func<FloorView, bool> owns)
        {
            floor = null;
            point = heading = default;
            float best = float.PositiveInfinity;
            bool owned = false;
            foreach (var candidate in floors)
            {
                float distance = candidate.FloorDistance(position, out Vector2 local, strict: visit);
                if (float.IsPositiveInfinity(distance)) continue;
                bool hasOwner = owns != null && owns(candidate);
                if (floor != null && (owned && !hasOwner || owned == hasOwner &&
                    (distance > best + .04f || distance >= best - .04f && candidate != currentFloor))) continue;
                best = distance;
                owned = hasOwner;
                floor = candidate;
                point = candidate.Flat(local);
            }

            if (best > .5f)
            {
                Link passage = null;
                float progress = 0f;
                Vector3 tangent = default;
                float nearest = float.PositiveInfinity;
                foreach (var link in links)
                {
                    // Direct doors use the opening's own frame. A nearby fold or stair must
                    // never take precedence over a different room's established floor.
                    if (floor != null && floor != link.A.Floor && floor != link.B.Floor) continue;
                    if (link.SharedSill || link.Rotary || link.Transition == null && !visit) continue;
                    if (!link.TryProjectTransition(position, out float t, out var direction, out float error) ||
                        error >= nearest) continue;
                    passage = link;
                    progress = t;
                    tangent = direction;
                    nearest = error;
                }
                if (passage != null)
                {
                    floor = progress < .5f ? passage.A.Floor : passage.B.Floor;
                    ProjectAlong(passage.Path, progress, out point, out heading);
                    if (Vector3.Dot(forward, tangent) < 0f) heading = -heading;
                    if (visit)
                    {
                        currentPassage = passage;
                        if (lastRoom == passage.A.Floor)
                            Explore(ref passage.ExploredFromA, progress);
                        else if (lastRoom == passage.B.Floor)
                            Explore(ref passage.ExploredFromB, 1f - progress);
                    }
                    return true;
                }
            }
            // At a seam, keep using the last mapped floor within its geometric
            // margin even if neither room trigger owns the player's feet.
            if (floor == null && visit && currentFloor != null &&
                currentFloor.FloorDistance(position, out Vector2 boundary) <= .85f)
            {
                floor = currentFloor;
                point = floor.Flat(boundary);
            }
            if (floor == null) return false;
            if (visit)
            {
                if (currentPassage != null &&
                    (lastRoom == currentPassage.A.Floor && floor == currentPassage.B.Floor ||
                     lastRoom == currentPassage.B.Floor && floor == currentPassage.A.Floor))
                    Discover(ref currentPassage.Visited);
                currentPassage = null;
                lastRoom = currentFloor = floor;
                Discover(ref floor.Revealed);
                foreach (var door in doors)
                    if (door.Portal && door.End.Floor == floor && door.CanDiscover(position))
                        Discover(ref door.Revealed);
            }
            heading = floor.Flat(floor.Project(position + forward * .4f, out _)) - point;
            return true;
        }

        // Anchor the projection to the actual stock truck. The stock camera and its native
        // metres-to-map scale see an ordinary XZ level even when the underlying raid is folded.
        internal Vector3 NativeVector(Vector2 flat)
        {
            var local = Turn(flat, -Stock.Angle);
            return Stock.Room.rotation * (V(Stock.Floor.Pose.Forward) * local.x + V(Stock.Floor.Pose.Right) * local.y);
        }

        internal Vector3 NativePoint(Vector2 flat) => Stock.Room.position + NativeVector(flat - Stock.Position);

        internal IEnumerable<Vector2> Corridor(Link link) => link.Path;

        private static void ProjectAlong(Vector2[] path, float progress, out Vector2 point, out Vector2 heading)
        {
            float length = 0f;
            for (int i = 1; i < path.Length; i++) length += Vector2.Distance(path[i - 1], path[i]);
            float distance = progress * length;
            for (int i = 1; i < path.Length; i++)
            {
                Vector2 segment = path[i] - path[i - 1];
                float span = segment.magnitude;
                if (span < .001f) continue;
                if (distance <= span)
                {
                    point = path[i - 1] + segment * (distance / span);
                    heading = segment;
                    return;
                }
                distance -= span;
            }
            point = path[path.Length - 1];
            heading = point - path[path.Length - 2];
        }

        private Vector2 Unpixel(Vector2Int pixel) => ((Vector2)pixel - origin) / scale;

        private bool[] RasterizeFootprints()
        {
            var blocked = new bool[Width * Height];
            foreach (var floor in floors) Visit(floor, (x, y) => blocked[y * Width + x] = true);
            return blocked;
        }

        private void Visit(FloorView floor, Action<int, int> visit)
        {
            Vector2Int min = Pixel(floor.Bounds.min);
            Vector2Int max = Pixel(floor.Bounds.max);
            for (int y = min.y; y <= max.y; y++)
            for (int x = min.x; x <= max.x; x++)
                if (Contains(floor.Outline, (new Vector2(x, y) - origin) / scale)) visit(x, y);
        }

        private static Vector2Int[] Trace(Vector2Int from, Vector2Int to, bool[] blocked)
        {
            if (from.x < 3 || from.y < 3 || from.x >= Width - 3 || from.y >= Height - 3 ||
                to.x < 3 || to.y < 3 || to.x >= Width - 3 || to.y >= Height - 3) return null;
            var predecessor = new int[Width * Height];
            Array.Fill(predecessor, -1);
            int start = from.y * Width + from.x, end = to.y * Width + to.x;
            if (blocked[start] || blocked[end]) return null;
            var queue = new Queue<int>();
            queue.Enqueue(start);
            predecessor[start] = start;
            while (queue.Count != 0 && predecessor[end] == -1)
            {
                int p = queue.Dequeue();
                if (p % Width > 3) Visit(p - 1, p);
                if (p % Width < Width - 4) Visit(p + 1, p);
                if (p / Width > 3) Visit(p - Width, p);
                if (p / Width < Height - 4) Visit(p + Width, p);
            }

            void Visit(int p, int parent)
            {
                if (predecessor[p] != -1 || (p != end && blocked[p])) return;
                predecessor[p] = parent;
                queue.Enqueue(p);
            }

            if (predecessor[end] == -1) return null;
            var path = new List<Vector2Int> { to };
            for (int p = end; p != start;)
            {
                p = predecessor[p];
                path.Add(new Vector2Int(p % Width, p / Width));
            }
            path.Reverse();
            return path.ToArray();
        }

        private Vector2Int Pixel(Vector2 point) => Vector2Int.RoundToInt(origin + point * scale);

        private static Vector2 Boundary(Vector2[] polygon, Vector2 point, out Vector2 normal)
        {
            float best = float.PositiveInfinity;
            Vector2 result = point;
            normal = Vector2.right;
            for (int i = 0; i < polygon.Length; i++)
            {
                Vector2 a = polygon[i];
                Vector2 edge = polygon[(i + 1) % polygon.Length] - a;
                if (edge.sqrMagnitude < .0001f) continue;
                Vector2 nearest = a + edge * Mathf.Clamp01(Vector2.Dot(point - a, edge) / edge.sqrMagnitude);
                float distance = (nearest - point).sqrMagnitude;
                if (distance >= best) continue;
                best = distance;
                result = nearest;
                normal = new Vector2(edge.y, -edge.x).normalized;
                if (Contains(polygon, nearest + normal * .1f)) normal = -normal;
            }
            return result;
        }

        private static bool Contains(Vector2[] polygon, Vector2 p)
        {
            bool inside = false;
            for (int i = 0, j = polygon.Length - 1; i < polygon.Length; j = i++)
            {
                Vector2 a = polygon[i], b = polygon[j];
                if ((a.y > p.y) != (b.y > p.y) && p.x < (b.x - a.x) * (p.y - a.y) / (b.y - a.y) + a.x)
                    inside = !inside;
            }
            return inside;
        }

        private static Rect Enclose(IEnumerable<Vector2> points)
        {
            Vector2 low = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
            Vector2 high = -low;
            foreach (var point in points) { low = Vector2.Min(low, point); high = Vector2.Max(high, point); }
            return Rect.MinMaxRect(low.x, low.y, high.x, high.y);
        }

        private static Vector2 Turn(Vector2 point, float angle)
        {
            float sin = Mathf.Sin(angle * Mathf.Deg2Rad), cos = Mathf.Cos(angle * Mathf.Deg2Rad);
            return new Vector2(cos * point.x - sin * point.y, sin * point.x + cos * point.y);
        }

        private static Vector2 Point(System.Numerics.Vector2 point) => new Vector2(point.X, point.Y);
        private static Vector3 V(System.Numerics.Vector3 point) => RaidPlan.Vector(point);
        private static Vector3 Abs(Vector3 v) => new Vector3(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z));

    }
}
