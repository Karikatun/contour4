using System;
using System.Collections.Generic;
using System.Linq;
using Contour4.NativeRaid.Runtime;
using UnityEngine;

namespace SpaceJourney
{
    internal sealed partial class RaidMapPlan
    {
        internal delegate bool Walk(FloorView floor, Vector3 from, Vector3 to, out Vector3[] corners);

        internal static bool ClearSill(Link link, Func<Link, Vector3, Vector3, bool> clear)
        {
            return ChooseSillLane(PassageStep(link, true), clear);
        }

        private static bool ChooseSillLane(RouteStep step, Func<Link, Vector3, Vector3, bool> clear)
        {
            Link link = step.Passage;
            if (clear(link, step.Departure, step.Arrival)) return true;
            Vector3 up = WorldUp(step.From);
            Vector3 side = Vector3.Cross(up, WorldOutward(step.From)).normalized;
            float limit = Mathf.Min(step.From.Width, step.To.Width) * .5f - RaidAssembly.StockPlayerRadius - .01f;
            int lanes = Mathf.CeilToInt(limit / (RaidAssembly.StockPlayerRadius * 2f));
            for (int i = 1; i <= lanes; i++)
            {
                Vector3 offset = side * (limit * i / lanes);
                if (!clear(link, step.Departure + offset, step.Arrival + offset))
                {
                    offset = -offset;
                    if (!clear(link, step.Departure + offset, step.Arrival + offset)) continue;
                }
                step.Departure += offset;
                step.Arrival += offset;
                return true;
            }
            return false;
        }

        internal readonly struct RouteDot
        {
            internal readonly FloorView Floor;
            internal readonly Vector2 Point;
            internal readonly Link Passage;
            internal readonly float Progress;
            internal readonly Door Portal;

            internal RouteDot(FloorView floor, Vector2 point, Link passage = null, float progress = 0f, Door portal = null)
            {
                Floor = floor;
                Point = point;
                Passage = passage;
                Progress = progress;
                Portal = portal;
            }

            internal bool Revealed
            {
                get
                {
                    if (Portal != null) return Portal.Revealed && Floor.Revealed;
                    if (Passage == null) return Floor.Revealed;
                    return Passage.Visited || Passage.A.Floor.Revealed && Passage.B.Floor.Revealed ||
                        Passage.A.Floor.Revealed && Progress <= Passage.ExploredFromA ||
                        Passage.B.Floor.Revealed && 1f - Progress <= Passage.ExploredFromB;
                }
            }
        }

        private sealed class RouteStep
        {
            internal End From;
            internal End To;
            internal Vector3 Departure;
            internal Vector3 Arrival;
            internal Link Passage;
            internal float ProgressFrom;
            internal float ProgressTo;
            internal Door PortalFrom;
            internal Door PortalTo;
        }

        private sealed class RouteState
        {
            internal FloorView Floor;
            internal Vector3 Position;
            internal RouteState Previous;
            internal RouteStep Step;
            internal Vector3[] Walk;
            internal (int RotatingTransfers, float Distance) Cost;
        }

        internal IEnumerable<RouteDot> Backtrack(Vector3 start, Vector3 goal, float spacing, Walk walk,
            Func<Link, Vector3, Vector3, bool> sillClear)
        {
            if (!Project(goal, Vector3.forward, false, out var destination, out _, out _) || !destination.Revealed)
                yield break;
            var startStates = new List<RouteState>();
            if (Project(start, Vector3.forward, false, out var origin, out _, out _))
                startStates.Add(new RouteState { Floor = origin, Position = start });

            // A player standing mid-fold is not on the source or landing navmesh.
            var occupied = links.Where(link => KnownPassage(link) && !link.SharedSill && !link.Rotary && link.Transition != null)
                .Select(link => link.TryProjectTransition(start, out float t, out _, out float error)
                    ? (Link: link, T: t, Error: error) : (Link: null, T: 0f, Error: float.PositiveInfinity))
                .OrderBy(candidate => candidate.Error).FirstOrDefault();
            if (occupied.Link != null)
            {
                foreach (bool forward in new[] { true, false })
                {
                    var step = PassageStep(occupied.Link, forward);
                    step.ProgressFrom = occupied.T;
                    startStates.Add(new RouteState { Floor = step.To.Floor, Position = step.Arrival,
                        Step = step, Cost = (0, DevelopedLength(step.Passage) * Mathf.Abs(step.ProgressTo - occupied.T)) });
                }
            }

            var passages = links.Where(KnownPassage).Select(link => PassageStep(link, true))
                .Where(step => !step.Passage.SharedSill || ChooseSillLane(step, sillClear))
                .SelectMany(step =>
                {
                    var reverse = PassageStep(step.Passage, false);
                    reverse.Departure = step.Arrival;
                    reverse.Arrival = step.Departure;
                    return new[] { step, reverse };
                })
                .Concat(portalPairs.Where(pair => pair.A.Revealed && pair.B.Revealed)
                    .SelectMany(pair => new[] { PortalStep(pair.A, pair.B), PortalStep(pair.B, pair.A) }))
                .ToArray();
            var costByStep = new Dictionary<RouteStep, (int RotatingTransfers, float Distance)>();
            RouteState best = null;
            while (startStates.Count != 0)
            {
                int closest = 0;
                for (int i = 1; i < startStates.Count; i++)
                    if (startStates[i].Cost.CompareTo(startStates[closest].Cost) < 0) closest = i;
                RouteState state = startStates[closest];
                startStates.RemoveAt(closest);
                if (best != null && state.Cost.CompareTo(best.Cost) >= 0) break;
                if (state.Floor == destination && walk(destination, state.Position, goal, out var finish))
                {
                    var complete = (state.Cost.RotatingTransfers, state.Cost.Distance + Length(finish));
                    if (best == null || complete.CompareTo(best.Cost) < 0)
                        best = new RouteState { Floor = destination, Previous = state, Walk = finish, Cost = complete };
                }

                foreach (var step in passages)
                {
                    if (step.From.Floor != state.Floor ||
                        !walk(state.Floor, state.Position, step.Departure, out var approach)) continue;
                    // Prefer a route that can be walked without waiting for a rotating
                    // transfer. Compare distance between routes with the same number of waits.
                    var run = (state.Cost.RotatingTransfers + (step.Passage?.Rotary == true ? 1 : 0),
                        state.Cost.Distance + Length(approach) + (step.Passage != null ? DevelopedLength(step.Passage) : 3f));
                    if (costByStep.TryGetValue(step, out var old) && run.CompareTo(old) >= 0) continue;
                    costByStep[step] = run;
                    startStates.Add(new RouteState { Floor = step.To.Floor, Position = step.Arrival,
                        Previous = state, Step = step, Walk = approach, Cost = run });
                }
            }

            var route = new Stack<RouteState>();
            for (var state = best; state != null; state = state.Previous) route.Push(state);
            spacing = Mathf.Max(.35f, spacing);
            foreach (var state in route)
            {
                if (state.Walk != null)
                {
                    var floor = state.Previous.Floor;
                    foreach (var sample in Sample(state.Walk, spacing))
                        yield return new RouteDot(floor, floor.Flat(floor.Project(sample, out _)));
                }
                if (state.Step is not { } step) continue;
                if (step.PortalFrom != null)
                {
                    yield return new RouteDot(step.From.Floor, MapEdge(step.From), portal: step.PortalFrom);
                    yield return new RouteDot(step.To.Floor, MapEdge(step.To), portal: step.PortalTo);
                }
                else if (step.Passage.Rotary || step.Passage.SharedSill)
                {
                    // Keep the route hints on the stable calling platforms.
                    yield return new RouteDot(step.From.Floor, step.From.Floor.Flat(step.From.Floor.Project(step.Departure, out _)),
                        step.Passage, step.ProgressFrom);
                    yield return new RouteDot(step.To.Floor, step.To.Floor.Flat(step.To.Floor.Project(step.Arrival, out _)),
                        step.Passage, step.ProgressTo);
                }
                else
                {
                    var link = step.Passage;
                    float length = DevelopedLength(link);
                    int count = Mathf.Max(1, Mathf.CeilToInt(Mathf.Abs(step.ProgressTo - step.ProgressFrom) * length / spacing));
                    for (int i = 0; i <= count; i++)
                    {
                        float t = Mathf.Lerp(step.ProgressFrom, step.ProgressTo, i / (float)count);
                        ProjectAlong(link.Path, t, out var point, out _);
                        var floor = t < .5f ? link.A.Floor : link.B.Floor;
                        yield return new RouteDot(floor, point, link, t);
                    }
                }
            }
        }

        private static bool KnownPassage(Link link) =>
            link.Visited || link.A.Floor.Revealed && link.B.Floor.Revealed;

        private static RouteStep PassageStep(Link link, bool forward)
        {
            var from = forward ? link.A : link.B;
            var to = forward ? link.B : link.A;
            var course = link.Transition;
            // Authored stair endpoints are already on the deck. Doorways, freight
            // folds and rotary stops need a lead inside the adjacent baked surface.
            const float doorLead = .65f;
            Vector3 depart = course is { Length: > 0 } ? course[forward ? 0 : course.Length - 1] : WorldEdge(from);
            Vector3 arrive = course is { Length: > 0 } ? course[forward ? course.Length - 1 : 0] : WorldEdge(to);
            if (!link.Stairs)
            {
                depart -= WorldOutward(from) * doorLead;
                arrive -= WorldOutward(to) * doorLead;
            }
            return new RouteStep { From = from, To = to, Departure = depart, Arrival = arrive, Passage = link,
                ProgressFrom = forward ? 0f : 1f, ProgressTo = forward ? 1f : 0f };
        }

        private static RouteStep PortalStep(Door from, Door to) => new RouteStep
        {
            From = from.End, To = to.End, Departure = PortalApproach(from), Arrival = PortalApproach(to),
            PortalFrom = from, PortalTo = to
        };

        private static Vector3 PortalApproach(Door door) => door.HatchApproach is Pose pad ? pad.position :
            WorldEdge(door.End) - WorldOutward(door.End) * .8f;

        private static Vector2 MapEdge(End end) => end.Floor.Flat(end.Edge);

        private static Vector3 WorldEdge(End end)
        {
            if (end.OpeningHeight > 0)
                return end.Opening.position - end.Opening.rotation * Vector3.up * (end.OpeningHeight / 2f);
            return end.Floor.MapSurfacePoint(end.Edge);
        }

        internal static Vector3 WorldUp(End end) => end.OpeningHeight > 0 ? end.Opening.rotation * Vector3.up :
            end.Floor.CurvedDeck ? end.Floor.CurveFrame(end.Edge).rotation * Vector3.up :
            end.Floor.Room.rotation * V(end.Floor.Floor.Pose.Up);

        private static Vector3 WorldOutward(End end)
        {
            if (end.OpeningHeight > 0) return end.Opening.rotation * Vector3.forward;
            if (end.Floor.CurvedDeck)
                return end.Floor.CurveFrame(end.Edge).rotation * new Vector3(-end.Outward.y, 0f, end.Outward.x);
            return end.Floor.Room.rotation * (V(end.Floor.Floor.Pose.Forward) * end.Outward.x +
                V(end.Floor.Floor.Pose.Right) * end.Outward.y);
        }

        private static float Length(IReadOnlyList<Vector3> path)
        {
            float length = 0f;
            for (int i = 1; i < path.Count; i++) length += Vector3.Distance(path[i - 1], path[i]);
            return length;
        }

        internal static IEnumerable<Vector3> Sample(IReadOnlyList<Vector3> path, float spacing)
        {
            if (path.Count == 0) yield break;
            yield return path[0];
            for (int i = 1; i < path.Count; i++)
            {
                float length = Vector3.Distance(path[i - 1], path[i]);
                int count = Mathf.CeilToInt(length / spacing);
                for (int sample = 1; sample <= count; sample++)
                    yield return Vector3.Lerp(path[i - 1], path[i], sample / (float)count);
            }
        }
    }
}
