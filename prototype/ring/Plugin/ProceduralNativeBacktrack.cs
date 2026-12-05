using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Contour4.NativeRaid.Runtime;
using Contour4.Procedural.Navigation;
using HarmonyLib;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;

namespace SpaceJourney
{
    internal sealed partial class ProceduralRaidMap
    {
        private static readonly AccessTools.FieldRef<MapBacktrack, List<MapBacktrackPoint>> BacktrackPoints =
            AccessTools.FieldRefAccess<MapBacktrack, List<MapBacktrackPoint>>("points");
        private static readonly AccessTools.FieldRef<MapBacktrack, float> BacktrackSpacing =
            AccessTools.FieldRefAccess<MapBacktrack, float>("spacing");
        private static readonly AccessTools.FieldRef<MapBacktrack, GameObject> BacktrackPrefab =
            AccessTools.FieldRefAccess<MapBacktrack, GameObject>("pointPrefab");
        private static readonly AccessTools.FieldRef<RoundDirector, ExtractionPoint> CurrentExtraction =
            AccessTools.FieldRefAccess<RoundDirector, ExtractionPoint>("extractionPointCurrent");
        private static readonly AccessTools.FieldRef<RoundDirector, bool> ExtractionsCompleted =
            AccessTools.FieldRefAccess<RoundDirector, bool>("allExtractionPointsCompleted");
        private static readonly AccessTools.FieldRef<RoundDirector, List<GameObject>> RegisteredExtractions =
            AccessTools.FieldRefAccess<RoundDirector, List<GameObject>>("extractionPointList");
        private static readonly AccessTools.FieldRef<ExtractionPoint, ExtractionPoint.State> CurrentExtractionState =
            AccessTools.FieldRefAccess<ExtractionPoint, ExtractionPoint.State>("currentState");
        private static readonly AccessTools.FieldRef<ExtractionPoint, bool> ExtractionLocked =
            AccessTools.FieldRefAccess<ExtractionPoint, bool>("isLocked");
        private static readonly AccessTools.FieldRef<ExtractionPoint, bool> ExtractionInStartRoom =
            AccessTools.FieldRefAccess<ExtractionPoint, bool>("inStartRoom");
        private static readonly AccessTools.FieldRef<PlayerAvatar, Vector3> LastNavmeshPosition =
            AccessTools.FieldRefAccess<PlayerAvatar, Vector3>("LastNavmeshPosition");
        private NavMeshPath stockWalk;
        private RaidMapPlan.RouteDot[] backtrack = Array.Empty<RaidMapPlan.RouteDot>();
        private Vector3 routeStart;
        private ExtractionPoint routeActiveExtraction;
        private ExtractionPoint routeTarget;
        private bool routeAllExtractionsCompleted;
        private float nextBacktrack;
        private readonly List<GameObject> routeMarkers = new();
        private readonly Collider[] sillOverlap = new Collider[1];

        private void RefreshBacktrack(MapBacktrack source)
        {
            var player = NativeMapPlayer.PlayingController(generator);
            if (!native.Active || !ready || playerAboard || !generator.Generated || !RoundDirector.instance ||
                !player || raid.Context?.Navigation.Ready != true)
            {
                HideBacktrack();
                nextBacktrack = 0;
                return;
            }

            var round = RoundDirector.instance;
            bool completed = ExtractionsCompleted(round);
            var activeExtraction = CurrentExtraction(round);
            var extraction = Available(activeExtraction, levelParent) ? activeExtraction : null;
            var frame = WorldToPlan;
            var start = frame.MultiplyPoint3x4(player.rb ? player.rb.position : player.transform.position);
            if (Time.unscaledTime >= nextBacktrack || extraction != routeActiveExtraction ||
                completed != routeAllExtractionsCompleted || routeTarget && !Available(routeTarget, levelParent) ||
                (start - routeStart).sqrMagnitude > 1f)
            {
                routeStart = start;
                routeActiveExtraction = extraction;
                routeAllExtractionsCompleted = completed;
                nextBacktrack = Time.unscaledTime + .25f;
                backtrack = FindBacktrack(round, completed, extraction, frame, start, BacktrackSpacing(source));
            }

            int visible = 0;
            Vector2 previous = default;
            foreach (var dot in backtrack)
            {
                if (!dot.Revealed || native.GetLayerParent(ReferenceHeight(dot.Floor)).layer != native.PlayerLayer)
                    continue;
                if (visible != 0 && (previous - dot.Point).sqrMagnitude < .0025f) continue;
                previous = dot.Point;
                if (visible >= routeMarkers.Count)
                {
                    // Keep the native glyph while leaving the stock coroutine's pool intact.
                    var marker = Instantiate(BacktrackPrefab(source), source.transform);
                    routeMarkers.Add(marker);
                }
                var current = routeMarkers[visible++];
                Vector3 position = plan.NativePoint(dot.Point) * native.Scale;
                current.transform.position = native.OverLayerParent.position + new Vector3(position.x, 0, position.z);
                ShowRouteMarker(current);
            }
            for (int index = visible; index < routeMarkers.Count; index++) Reveal(routeMarkers[index], false);
        }

        private RaidMapPlan.RouteDot[] FindBacktrack(RoundDirector round, bool completed, ExtractionPoint active,
            Matrix4x4 frame, Vector3 start, float spacing)
        {
            routeTarget = null;
            if (completed) return TryTruckGoal(generator, out var truck) ? ToGoal(truck) : Array.Empty<RaidMapPlan.RouteDot>();

            // Prefer the current quota when it has a known path. The starter is
            // outside the generated rooms and uses the same waypoint as the stock map.
            var candidates = IdleExtractions(round, active, levelParent)
                .OrderBy(extraction => ExtractionInStartRoom(extraction) ? -1 :
                    BacktrackRoom(extraction.transform.position)?.Plan.Index ?? int.MaxValue);
            var choice = QuotaRouteSelection.FirstReachable(active, candidates, RouteToExtraction);
            routeTarget = choice.Target;
            return choice.Route ?? Array.Empty<RaidMapPlan.RouteDot>();

            RaidMapPlan.RouteDot[] RouteToExtraction(ExtractionPoint extraction)
            {
                if (ExtractionInStartRoom(extraction))
                    return TryTruckGoal(generator, out var waypoint) ? ToGoal(waypoint) : null;
                var room = BacktrackRoom(extraction.transform.position);
                return room != null ? ToGoal(LoadingPoint(room)) : null;
            }

            RaidMapPlan.RouteDot[] ToGoal(Vector3 world) =>
                plan.Backtrack(start, frame.MultiplyPoint3x4(world), spacing, TryWalk, SillClear).ToArray();
        }

        private static bool Available(ExtractionPoint extraction, GameObject root) =>
            extraction && extraction.isActiveAndEnabled && extraction.transform.IsChildOf(root.transform) &&
            !ExtractionLocked(extraction) &&
            CurrentExtractionState(extraction) is not (ExtractionPoint.State.None or ExtractionPoint.State.Complete);

        private static IEnumerable<ExtractionPoint> IdleExtractions(RoundDirector round, ExtractionPoint active, GameObject root) =>
            RegisteredExtractions(round).Where(item => item && item.activeInHierarchy)
                .Select(item => item.GetComponent<ExtractionPoint>())
                .Where(extraction => extraction != active && Available(extraction, root) &&
                    CurrentExtractionState(extraction) == ExtractionPoint.State.Idle);

        private static bool TryTruckGoal(LevelGenerator generator, out Vector3 target)
        {
            var truck = generator.LevelPathPoints.FirstOrDefault(point => point && point.Room && point.Room.Truck);
            target = truck ? truck.transform.position : default;
            return truck;
        }

        private BakedRoom BacktrackRoom(Vector3 target) => raid.Rooms.FirstOrDefault(room =>
            room.Plan.Module.Landmarks.TryGetValue(RaidExtraction.Machine, out var machine) &&
            (room.Root.InverseTransformPoint(target) - RaidPlan.Vector(machine)).sqrMagnitude <= .25f);

        // The machine root can be inside its ramp. End on the loading side.
        private static Vector3 LoadingPoint(BakedRoom room) => room.Root.TransformPoint(
            RaidPlan.Vector(RaidExtraction.LoadingRoute(room.Plan.Module).Knots.Last().Position));

        private static void ShowRouteMarker(GameObject marker)
        {
            if (marker.activeSelf && marker.transform.localScale != Vector3.zero) return;
            Reveal(marker, true);
            // The stock point's Awake sets scale to zero for its one-shot animation.
            marker.transform.localScale = Vector3.one;
            var sprite = marker.GetComponentInChildren<SpriteRenderer>(true);
            if (sprite)
            {
                var color = sprite.color;
                color.a = 1f;
                sprite.color = color;
            }
        }

        private bool TryWalk(RaidMapPlan.FloorView floor, Vector3 start, Vector3 goal, out Vector3[] corners)
        {
            corners = null;
            if (floor.CurvedDeck) return TryCurvedWalk(floor, start, goal, out corners);
            var frame = WorldToPlan;
            var toWorld = frame.inverse;
            Vector3 from = toWorld.MultiplyPoint3x4(start);
            Vector3 to = toWorld.MultiplyPoint3x4(goal);
            if (floor == plan.Stock)
            {
                stockWalk ??= new NavMeshPath();
                if (!FindStockWalk(from, to, out corners))
                    return false;
            }
            else
            {
                var context = raid.Context;
                IEnumerable<RaidFloor> surfaces;
                if (floor.Owner != null)
                    surfaces = raid.Room(floor.Owner).Floors.Where(candidate => candidate.FloorId == floor.Floor.Id);
                else if (context.TryGetFloor(from, out var branch) && branch.RoomId == $"test-ring/{floor.Floor.Id}")
                    surfaces = new[] { branch };
                else return false;
                foreach (var surface in surfaces)
                    if (context.Navigation.TryMapWalk(surface, from, to, out var path) && CanJoinWalk(from, to, surface.Up, path))
                    {
                        corners = path;
                        break;
                    }
                if (corners == null) return false;
            }
            for (int i = 0; i < corners.Length; i++) corners[i] = frame.MultiplyPoint3x4(corners[i]);
            return corners.Length != 0;
        }

        private bool TryCurvedWalk(RaidMapPlan.FloorView floor, Vector3 start, Vector3 goal, out Vector3[] corners)
        {
            corners = null;
            Vector2 from = floor.Project(start, out float startHeight);
            Vector2 to = floor.Project(goal, out float endHeight);
            if (float.IsInfinity(floor.ContactDistance(from, startHeight)) || float.IsInfinity(floor.ContactDistance(to, endHeight)))
                return false;

            var frame = WorldToPlan;
            var toWorld = frame.inverse;
            var physics = raid.gameObject.scene.GetPhysicsScene();
            int spans = Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(from, to) / .4f));
            var samples = new Vector3[spans + 1];
            Vector3 previous = default, previousUp = default;
            for (int i = 0; i <= spans; i++)
            {
                Pose pose = floor.CurveFrame(Vector2.Lerp(from, to, (float)i / spans));
                Vector3 point = toWorld.MultiplyPoint3x4(pose.position);
                Vector3 up = toWorld.MultiplyVector(pose.rotation * Vector3.up).normalized;
                if (!physics.Raycast(point + up * .18f, -up, out var support, .36f, 1 << 0, QueryTriggerInteraction.Ignore) ||
                    Vector3.Dot(support.normal, up) < .8f) return false;
                point = support.point;
                if (i > 0 && !PlayerSpanClear(previous, point, previousUp)) return false;
                samples[i] = frame.MultiplyPoint3x4(point);
                previous = point;
                previousUp = up;
            }
            corners = samples;
            return true;
        }

        private bool FindStockWalk(Vector3 from, Vector3 to, out Vector3[] corners)
        {
            corners = null;
            if (!NavMesh.SamplePosition(from, out var entry, 1.4f, NavMesh.AllAreas) ||
                !NavMesh.SamplePosition(to, out var exit, 1.4f, NavMesh.AllAreas)) return false;

            if (FindLeg(entry.position, exit.position, from, to, out corners)) return true;

            // The truck's baked path can graze the table from one seat while the
            // adjacent aisle stays open. Probe the same mesh from the other side
            // of the aisle and keep every leg subject to the same solid checks.
            Vector3 along = Vector3.ProjectOnPlane(exit.position - entry.position, Vector3.up);
            if (along.sqrMagnitude < .01f) return false;
            Vector3 sideways = Vector3.Cross(Vector3.up, along.normalized);
            foreach (float offset in new[] { .9f, -.9f, 1.5f, -1.5f })
            {
                if (!NavMesh.SamplePosition(entry.position + sideways * offset, out var aisle, .45f, NavMesh.AllAreas) ||
                    (aisle.position - entry.position).sqrMagnitude < .16f ||
                    !FindLeg(entry.position, aisle.position, from, aisle.position, out var approach) ||
                    !FindLeg(aisle.position, exit.position, aisle.position, to, out var remainder)) continue;
                corners = approach.Concat(remainder.Skip(1)).ToArray();
                return true;
            }
            return false;

            bool FindLeg(Vector3 start, Vector3 goal, Vector3 actualStart, Vector3 actualGoal, out Vector3[] path)
            {
                path = null;
                if (!NavMesh.CalculatePath(start, goal, NavMesh.AllAreas, stockWalk) ||
                    stockWalk.status != NavMeshPathStatus.PathComplete) return false;
                var candidate = stockWalk.corners;
                if (!CanJoinWalk(actualStart, actualGoal, Vector3.up, candidate)) return false;
                path = candidate;
                return true;
            }
        }

        // A nearest NavMesh point can be on the other side of a wall or on the
        // flight above the player. Only attach a walk to the same physical deck.
        private bool CanJoinWalk(Vector3 from, Vector3 to, Vector3 up, Vector3[] path)
        {
            if (path.Length == 0 || !DeckJoinClear(from, path[0], up) || !DeckJoinClear(to, path[path.Length - 1], up))
                return false;
            // A closed shutter or a changed solid can invalidate an already baked edge.
            for (int i = 1; i < path.Length; i++)
                if (!WalkSegmentClear(path[i - 1], path[i], up)) return false;
            return true;
        }

        private bool DeckJoinClear(Vector3 point, Vector3 snapped, Vector3 up)
        {
            Vector3 delta = snapped - point;
            return Mathf.Abs(Vector3.Dot(delta, up)) <= .45f && WalkSegmentClear(point, snapped, up);
        }

        private bool SillClear(RaidMapPlan.Link link, Vector3 from, Vector3 to)
        {
            var frame = WorldToPlan.inverse;
            Vector3 up = frame.MultiplyVector(RaidMapPlan.WorldUp(link.A)).normalized;
            return PlayerSpanClear(frame.MultiplyPoint3x4(from), frame.MultiplyPoint3x4(to), up);
        }

        private bool PlayerSpanClear(Vector3 feet, Vector3 to, Vector3 up)
        {
            Vector3 travel = to - feet;
            const float radius = RaidAssembly.StockPlayerRadius;
            // Leave the skin above a continuous deck; static overhead and waist-high geometry must still block.
            Vector3 lower = feet + up * (radius + .035f);
            Vector3 upper = feet + up * (RaidAssembly.StockPlayerHeight - radius);
            var scene = raid.gameObject.scene.GetPhysicsScene();
            const int solids = 1 << 0; // Default: built geometry, independent of loot and player position.
            if (scene.OverlapCapsule(lower, upper, radius, sillOverlap, solids, QueryTriggerInteraction.Ignore) != 0) return false;
            float distance = travel.magnitude;
            return distance < .001f || !scene.CapsuleCast(lower, upper, radius, travel / distance, out _, distance,
                solids, QueryTriggerInteraction.Ignore);
        }

        private bool WalkSegmentClear(Vector3 from, Vector3 to, Vector3 up)
        {
            Vector3 delta = to - from;
            float length = delta.magnitude;
            if (length < .015f) return true;
            // Ignore carried props while keeping solid built walls and static room fitout.
            var scene = raid.gameObject.scene.GetPhysicsScene();
            return !scene.Raycast(from + up * .3f, delta / length, length,
                LayerMask.GetMask("Default"), QueryTriggerInteraction.Ignore);
        }

        private void HideBacktrack()
        {
            foreach (var marker in routeMarkers)
                Reveal(marker, false);
        }

        private void ReleaseBacktrack()
        {
            HideBacktrack();
            foreach (var marker in routeMarkers)
                if (marker) Destroy(marker);
            routeMarkers.Clear();
            backtrack = Array.Empty<RaidMapPlan.RouteDot>();
            routeTarget = null;
            nextBacktrack = 0;
        }

        private sealed class SoloRingBacktrack
        {
            private readonly NavMeshPath path = new();
            private readonly List<GameObject> markers = new();
            private readonly RingMap display;
            private ExtractionPoint current;
            private ExtractionPoint target;
            private bool completed;
            private float next;
            private Vector3 routeStart;
            private bool planarRoute;
            private Vector3[] route;

            internal RingRuntime Ring { get; }

            internal SoloRingBacktrack(RingRuntime ring)
            {
                Ring = ring;
                display = ring.GetComponent<RingMap>();
            }

            internal void Refresh(MapBacktrack source, Map map, LevelGenerator generator)
            {
                var player = NativeMapPlayer.PlayingController(generator);
                var round = RoundDirector.instance;
                int visible = 0;
                bool drawOnRing = false;
                if (map.Active && generator.Generated && round && player && player.playerAvatarScript)
                {
                    Vector3 position = player.rb.position;
                    drawOnRing = display && display.DrawsAt(position);
                    Vector3 start = drawOnRing ? position : LastNavmeshPosition(player.playerAvatarScript);
                    var active = CurrentExtraction(round);
                    var done = ExtractionsCompleted(round);
                    var root = generator.LevelParent;
                    if (Time.unscaledTime >= next || active != current || done != completed ||
                        target && !Available(target, root) || drawOnRing != planarRoute ||
                        (start - routeStart).sqrMagnitude > 1f)
                    {
                        next = Time.unscaledTime + .25f;
                        completed = done;
                        current = active;
                        routeStart = start;
                        planarRoute = drawOnRing;
                        target = null;
                        if (done)
                            route = TryTruckGoal(generator, out var truck) ? ToGoal(truck) : null;
                        else
                        {
                            var candidates = IdleExtractions(round, active, root)
                                .OrderBy(extraction => !ExtractionInStartRoom(extraction));
                            var selected = QuotaRouteSelection.FirstReachable(Available(active, root) ? active : null,
                                candidates, ToExtraction);
                            target = selected.Target;
                            route = selected.Route;
                        }
                    }
                    if (!drawOnRing && route != null)
                        foreach (var point in route)
                        {
                            if (map.GetLayerParent(point.y + 1f).layer != map.PlayerLayer) continue;
                            if (visible == markers.Count) markers.Add(Instantiate(BacktrackPrefab(source), source.transform));
                            var marker = markers[visible++];
                            marker.transform.position = map.OverLayerParent.position +
                                new Vector3(point.x, 0f, point.z) * map.Scale;
                            ShowRouteMarker(marker);
                        }

                    Vector3[] ToExtraction(ExtractionPoint extraction)
                    {
                        if (ExtractionInStartRoom(extraction))
                            return TryTruckGoal(generator, out var truck) ? ToGoal(truck) : null;
                        return ToGoal(extraction.transform.position);
                    }

                    Vector3[] ToGoal(Vector3 goal)
                    {
                        // Keep the stock world-space path for the native start/truck. A
                        // partial mesh path cannot qualify an otherwise available quota.
                        if (!NavMesh.SamplePosition(start, out var a, 1.4f, NavMesh.AllAreas) ||
                            !NavMesh.SamplePosition(goal, out var b, 1.4f, NavMesh.AllAreas) ||
                            !NavMesh.CalculatePath(a.position, b.position, NavMesh.AllAreas, path) ||
                            path.status != NavMeshPathStatus.PathComplete) return null;
                        return RaidMapPlan.Sample(path.corners, Mathf.Max(.35f, BacktrackSpacing(source))).ToArray();
                    }
                }
                else
                {
                    next = 0;
                    route = null;
                }
                if (display) display.SetBacktrack(drawOnRing ? route : null);
                for (int index = visible; index < markers.Count; index++) Reveal(markers[index], false);
            }

            internal void Release()
            {
                if (display) display.SetBacktrack(null);
                foreach (var marker in markers)
                {
                    Reveal(marker, false);
                    if (marker) Destroy(marker);
                }
            }
        }

        [HarmonyPatch(typeof(MapBacktrack), "Backtrack")]
        private static class NativeBacktrackPatch
        {
            private static void Postfix(MapBacktrack __instance, ref IEnumerator __result) =>
                __result = Run(__instance, __result);

            private static IEnumerator Run(MapBacktrack source, IEnumerator stock)
            {
                ProceduralRaidMap previous = null;
                SoloRingBacktrack solo = null;
                var disabled = new List<GameObject>();
                try
                {
                    while (source)
                    {
                        var native = Map.Instance;
                        var map = For(native);
                        var generator = LevelGenerator.Instance;
                        var ring = !map && native && Contour4.IsSoloRing(generator) && generator.LevelParent
                            ? RingRuntime.Active : null;
                        bool soloRing = ring && native.OverLayerParent;
                        if (map || soloRing)
                        {
                            if (!previous && solo == null)
                                foreach (var point in BacktrackPoints(source))
                                    if (point && point.gameObject.activeSelf)
                                    {
                                        disabled.Add(point.gameObject);
                                        point.gameObject.SetActive(false);
                                    }
                            if (map)
                            {
                                if (previous && previous != map) previous.ReleaseBacktrack();
                                solo?.Release();
                                solo = null;
                                previous = map;
                                map.RefreshBacktrack(source);
                            }
                            else
                            {
                                if (previous) previous.ReleaseBacktrack();
                                previous = null;
                                if (solo?.Ring != ring)
                                {
                                    solo?.Release();
                                    solo = new SoloRingBacktrack(ring);
                                }
                                solo.Refresh(source, native, generator);
                            }
                            yield return null;
                            continue;
                        }
                        ReleaseCustom();
                        if (!stock.MoveNext()) yield break;
                        yield return stock.Current;
                    }
                }
                finally
                {
                    ReleaseCustom();
                    (stock as IDisposable)?.Dispose();
                }

                void ReleaseCustom()
                {
                    if (previous) previous.ReleaseBacktrack();
                    previous = null;
                    solo?.Release();
                    solo = null;
                    foreach (var point in disabled)
                        if (point) point.SetActive(true);
                    disabled.Clear();
                }
            }
        }
    }

    internal static class QuotaRouteSelection
    {
        internal static (TCandidate Target, TRoute[] Route) FirstReachable<TCandidate, TRoute>(
            TCandidate active, IEnumerable<TCandidate> idle, Func<TCandidate, TRoute[]> route)
            where TCandidate : class
        {
            if (active != null && route(active) is { Length: > 0 } current) return (active, current);
            foreach (var candidate in idle)
                if (route(candidate) is { Length: > 0 } path) return (candidate, path);
            return default;
        }
    }
}
