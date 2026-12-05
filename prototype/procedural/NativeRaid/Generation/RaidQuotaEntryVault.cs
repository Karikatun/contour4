using System;
using System.Collections.Generic;
using System.Numerics;
using Contour4.Procedural.Catalog;

namespace Contour4.NativeRaid.Runtime
{
    internal static class RaidQuotaEntryVault
    {
        internal const string Ceiling = "entry-vault-ceiling";
        internal const float Start = GrayBuilder.Skirt;
        internal const float End = 4.01f;
        internal const float Radius = 3.54f;
        internal const float Thickness = .23f;
        private const int Segments = 32;
        internal static readonly (Vector3 Position, float Intensity, float Range, bool Reserve)[] Downlights =
        {
            (new Vector3(.985f, 5.67f, 0), 1.22f, 9.0f, false),
            (new Vector3(.965f, 2.21f, -4.215f), .40f, 4.7f, true),
            (new Vector3(.965f, 2.21f, 4.215f), .40f, 4.7f, true)
        };

        internal static Block BuildVault()
        {
            var mesh = new CurvedRoomMesh();
            for (int index = 0; index <= Segments; index++)
            {
                float angle = MathF.PI * index / Segments;
                var radial = new Vector3(0, MathF.Sin(angle), MathF.Cos(angle));
                var axis = Vector3.UnitY * RaidQuotaRotaryRoom.AxisHeight;
                Vector3 inside = axis + radial * Radius, outside = axis + radial * (Radius + Thickness);
                mesh.Add(inside + Vector3.UnitX * Start);
                mesh.Add(inside + Vector3.UnitX * End);
                mesh.Add(outside + Vector3.UnitX * Start);
                mesh.Add(outside + Vector3.UnitX * End);
                if (index == 0) continue;

                int a = (index - 1) * 4, b = index * 4;
                mesh.Quad(a, b, b + 1, a + 1, -radial);
                mesh.Quad(a + 2, a + 3, b + 3, b + 2, radial);
                mesh.Quad(a, a + 2, b + 2, b, -Vector3.UnitX);
                mesh.Quad(a + 1, b + 1, b + 3, a + 3, Vector3.UnitX);
            }
            mesh.Quad(0, 1, 3, 2, -Vector3.UnitY);
            int last = Segments * 4;
            mesh.Quad(last, last + 2, last + 3, last + 1, -Vector3.UnitY);
            return mesh.Build(Ceiling, BlockRole.Shell);
        }

        internal static IEnumerable<(Block Piece, bool Survey)> FloorMarkings()
        {
            const float paintHeight = .004f;
            const float strokeDepth = .00002f;
            int strokeIndex = 0;
            var ink = new CurvedRoomMesh();
            var lane = new CurvedRoomMesh();

            // A small plan beside the cart lane: two datums, gear envelope and hatch section.
            var center = new Vector2(1.28f, -2.90f);
            const float radius = .42f;
            for (int segment = 0; segment < 24; segment++)
            {
                if (segment is 2 or 11 or 18) continue;
                float begin = (segment + .06f) * (2 * MathF.PI) / 24;
                float end = (segment + .99f) * (2 * MathF.PI) / 24;
                Stroke(ink, center + radius * new Vector2(MathF.Cos(begin), MathF.Sin(begin)),
                    center + radius * new Vector2(MathF.Cos(end), MathF.Sin(end)), .020f);
            }
            strokePlan(new(-.28f, -.22f), new(-.28f, .22f));
            strokePlan(new(-.28f, .22f), new(.28f, .22f));
            strokePlan(new(.28f, .22f), new(.28f, -.22f));
            strokePlan(new(.28f, -.22f), new(-.28f, -.22f));
            strokePlan(new(0, -.57f), new(0, -.33f));
            strokePlan(new(0, .33f), new(0, .56f));
            strokePlan(new(-.55f, 0), new(-.33f, 0));
            strokePlan(new(.33f, 0), new(.55f, 0));
            strokePlan(new(-.40f, -.55f), new(.40f, -.55f));
            strokePlan(new(-.40f, -.61f), new(-.40f, -.49f));
            strokePlan(new(.40f, -.61f), new(.40f, -.49f));
            strokePlan(new(.49f, .29f), new(.70f, .49f));
            strokePlan(new(.70f, .49f), new(.92f, .49f));
            for (int index = 0; index < 4; index++)
            {
                float offset = -.25f + .133f * index;
                strokePlan(new(offset, -.19f), new(offset + .07f, -.11f));
            }

            const float guide = RaidQuotaRotaryRoom.DeckHalfWidth - .12f;
            foreach (int side in new[] { -1, 1 })
            {
                for (int index = 0; index < 4; index++)
                {
                    float start = .75f + index * .36f;
                    Stroke(lane, new(start, side * guide), new(start + .235f, side * guide), .045f);
                }
                Stroke(lane, new(2.04f, side * guide), new(2.27f, side * guide), .046f);
                Stroke(lane, new(2.27f, side * guide), new(2.27f, side * (guide + .26f)), .046f);
            }
            yield return (ink.Build("quota service floor schematic stencil", BlockRole.Fixture), true);
            yield return (lane.Build("quota runway floor guide stencil", BlockRole.Fixture), false);

            void strokePlan(Vector2 from, Vector2 to) => Stroke(ink, center + from, center + to, .018f);

            void Stroke(CurvedRoomMesh mesh, Vector2 from, Vector2 to, float width)
            {
                // Offset overlapping stencil strokes by 20 µm to avoid depth fighting.
                float height = paintHeight + strokeIndex++ * strokeDepth;
                Vector2 along = Vector2.Normalize(to - from);
                Vector2 across = new Vector2(-along.Y, along.X) * (width * .5f);
                int a = Add(from - across), b = Add(from + across);
                int c = Add(to + across), d = Add(to - across);
                mesh.Quad(a, b, c, d, Vector3.UnitY);

                int Add(Vector2 point) => mesh.Add(new Vector3(point.X, height, point.Y));
            }
        }
    }
}
