using System.Collections.Generic;
using System.Linq;
using Contour4.Procedural.Catalog;
using UnityEngine;

namespace Contour4.NativeRaid.Runtime
{
    // Stock carts normally use only cart-rated gravity fields. A surveyed truck route
    // owns its own lane on the physical deck, including routes originally marked hand-only.
    internal sealed class OpeningCartSupport
    {
        private readonly Transform root;
        private readonly HashSet<Collider> solids;
        private readonly Dictionary<Vector3Int,List<Segment>> cells = new();
        private readonly struct Segment
        {
            internal readonly Vector3 Start, Span, FirstUp, LastUp;
            internal Segment(Contour4.Procedural.ModulePose a, Contour4.Procedural.ModulePose b)
            {
                Start = RaidPlan.Vector(a.Position);
                Span = RaidPlan.Vector(b.Position) - Start;
                FirstUp = RaidPlan.Vector(a.Up);
                LastUp = RaidPlan.Vector(b.Up);
            }
        }

        internal OpeningCartSupport(BakedRoom room)
        {
            root = room.Root;
            solids = room.Colliders.ToHashSet();
            foreach (HaulRoute lane in room.Plan.OpeningRoutes)
            for (int i=1; i<lane.Knots.Length; i++)
            {
                var segment = new Segment(lane.Knots[i-1],lane.Knots[i]);
                if (segment.Span.sqrMagnitude < .000001f) continue;
                Vector3 end = segment.Start+segment.Span;
                // The center of mass is above the running surface. Index the resulting
                // prism in local space so cart physics never scans the entire room catalog.
                var low=Cell(Vector3.Min(segment.Start,end)-Vector3.one*1.9f);
                var high=Cell(Vector3.Max(segment.Start,end)+Vector3.one*1.9f);
                for(int x=low.x;x<=high.x;x++)
                for(int y=low.y;y<=high.y;y++)
                for(int z=low.z;z<=high.z;z++)
                {
                    var key=new Vector3Int(x,y,z);
                    if(!cells.TryGetValue(key,out var entries)) cells.Add(key,entries=new List<Segment>());
                    entries.Add(segment);
                }
            }
        }

        private static Vector3Int Cell(Vector3 position) => Vector3Int.FloorToInt(position/3f);

        internal bool TryUp(Vector3 point,int staticMask,out Vector3 up)
        {
            up=default;
            Vector3 local=root.InverseTransformPoint(point);
            if(!cells.TryGetValue(Cell(local),out var entries))return false;
            float best=float.PositiveInfinity;
            foreach(var segment in entries)
            {
                Vector3 delta=local-segment.Start;
                float fraction=Mathf.Clamp01(Vector3.Dot(delta,segment.Span)/segment.Span.sqrMagnitude);
                Vector3 normal=Vector3.Slerp(segment.FirstUp,segment.LastUp,fraction).normalized;
                Vector3 offset=delta-segment.Span*fraction;
                float height=Vector3.Dot(offset,normal);
                if(height<-.18f || height>1.65f)continue;
                float lateral=(offset-normal*height).sqrMagnitude;
                if(lateral>.85f*.85f)continue;
                float score=lateral+.04f*height*height;
                if(score>=best)continue;
                up=normal;best=score;
            }
            if(!float.IsFinite(best))return false;
            up=root.TransformDirection(up);
            return PreparedRaidSurfaces.Probe(point,up,1.75f,staticMask,solids,out _);
        }
    }
}
