using System;
using System.Collections.Generic;
using System.Numerics;
using Contour4.Procedural;
using Contour4.Procedural.Catalog;

namespace Contour4.NativeRaid.Runtime
{
    internal static class RaidQuotaEntryGuide
    {
        internal enum Ink { Frame, Enamel, Cream, Amber, Green }
        internal const float CenterY = 1.49f;
        internal const float CenterZ = 4.49f;
        private const float FaceX = 3.51f;
        private const float HalfWidth = .71f;
        private const float HalfHeight = .67f;
        private const float CellWidth = .626f;
        private const float CellHeight = .571f;
        private static readonly ModulePose Wall = new(Vector3.Zero, Vector3.UnitX, Vector3.UnitY);

        internal static Vector3 Color(Ink ink) => ink switch
        {
            Ink.Frame => new(.19f, .235f, .222f),
            Ink.Enamel => new(.115f, .166f, .151f),
            Ink.Cream => new(.86f, .84f, .70f),
            Ink.Amber => new(.89f, .61f, .25f),
            Ink.Green => new(.41f, .73f, .42f),
            _ => throw new ArgumentOutOfRangeException(nameof(ink))
        };

        internal static IEnumerable<(Block Piece, Ink Finish)> Pieces()
        {
            var cream = new CurvedRoomMesh();
            var amber = new CurvedRoomMesh();
            var green = new CurvedRoomMesh();
            yield return (Plate("quota guide steel backing", FaceX, 3.59f, 0, 0, HalfWidth * 2, HalfHeight * 2), Ink.Frame);
            for (int index = 0; index < 4; index++)
            {
                float u = index % 2 == 0 ? -.326f : .326f;
                float v = index < 2 ? .31f : -.31f;
                yield return (Plate($"quota guide panel {index + 1}", FaceX - .01f, FaceX, u, v, CellWidth, CellHeight), Ink.Enamel);
                Diagram(index, u, v, cream, amber, green);
            }
            foreach (int horizontal in new[] { -1, 1 })
                foreach (int vertical in new[] { -1, 1 })
                    yield return (Plate("quota guide mounting rivet", FaceX - .012f, FaceX, horizontal * .680f,
                        vertical * .642f, .024f, .024f), Ink.Cream);
            yield return (cream.Build("quota guide cream stencils", BlockRole.Fixture), Ink.Cream);
            yield return (amber.Build("quota guide amber stencils", BlockRole.Fixture), Ink.Amber);
            yield return (green.Build("quota guide green stencils", BlockRole.Fixture), Ink.Green);
        }

        private static Block Plate(string id, float front, float back, float u, float v, float width, float height) =>
            Block.Box(id, BlockRole.Fixture, Wall, front, back, CenterY + v - height * .5f, CenterY + v + height * .5f,
                CenterZ - u - width * .5f, CenterZ - u + width * .5f);

        private static void Diagram(int step, float u, float v, CurvedRoomMesh cream, CurvedRoomMesh amber, CurvedRoomMesh green)
        {
            const float scale = 1.15f;
            void Line(float x0, float y0, float x1, float y1) =>
                Stroke(cream, Ink.Cream, u + x0 * scale, v + y0 * scale, u + x1 * scale, v + y1 * scale, .014f);
            void Hint(float x0, float y0, float x1, float y1) =>
                Stroke(amber, Ink.Amber, u + x0 * scale, v + y0 * scale, u + x1 * scale, v + y1 * scale, .014f);
            void Box(float x0, float y0, float x1, float y1)
            {
                Line(x0, y0, x1, y0); Line(x1, y0, x1, y1); Line(x1, y1, x0, y1); Line(x0, y1, x0, y0);
            }
            void Ring(float x, float y, float radius, bool lit)
            {
                var mesh = lit ? green : cream;
                var ink = lit ? Ink.Green : Ink.Cream;
                for (int index = 0; index < 16; index++)
                {
                    float a = index * (2 * MathF.PI / 16), b = (index + 1) * (2 * MathF.PI / 16);
                    Stroke(mesh, ink, u + (x + MathF.Cos(a) * radius) * scale, v + (y + MathF.Sin(a) * radius) * scale,
                        u + (x + MathF.Cos(b) * radius) * scale, v + (y + MathF.Sin(b) * radius) * scale, .011f);
                }
            }
            void RightArrow(float start, float end, float y)
            {
                Hint(start, y, end, y); Hint(end-.039f, y-.028f, end, y); Hint(end-.039f, y+.028f, end, y);
            }

            switch (step)
            {
                case 0:
                    // External pedestal, visual call direction, stationary cabin.
                    Box(-.208f, -.024f, -.113f, .076f); Ring(-.160f, .027f, .020f, true);
                    Line(-.160f, -.024f, -.160f, -.116f); Line(-.213f, -.116f, -.108f, -.116f);
                    RightArrow(-.076f, .031f, .026f);
                    Box(.073f, -.121f, .207f, .122f);
                    Line(.073f, .001f, .207f, .001f); Line(.154f, -.121f, .154f, .122f);
                    break;
                case 1:
                    // Loaded trolley goes through the rectangular opening.
                    Box(.068f, -.130f, .226f, .145f);
                    RightArrow(-.062f, .049f, .057f);
                    Line(-.227f, .031f, -.188f, .031f); Line(-.188f, .031f, -.157f, -.069f);
                    Line(-.157f, -.069f, -.007f, -.069f); Line(-.007f, -.069f, .017f, .012f);
                    Line(.017f, .012f, -.183f, .012f);
                    Box(-.142f, .015f, -.048f, .070f); Box(-.099f, .071f, -.022f, .117f);
                    Ring(-.137f, -.099f, .027f, false); Ring(-.032f, -.099f, .027f, false);
                    break;
                case 2:
                    // The single green button lies exactly at the right-wall cross.
                    Box(.001f, -.131f, .219f, .129f);
                    Line(.142f, -.131f, .142f, .129f);
                    Line(.001f, 0, .219f, 0);
                    Ring(.142f, 0, .029f, true);
                    Box(-.209f, -.079f, -.122f, .097f);
                    Line(-.209f, .024f, -.122f, .024f); Hint(-.166f, .027f, -.166f, .095f);
                    Hint(-.202f, .037f, -.172f, .037f); Hint(-.202f, .056f, -.172f, .056f);
                    RightArrow(-.091f, -.020f, -.002f);
                    break;
                case 3:
                    // Wait for the stop; then take the marked direction to the quota.
                    Ring(-.149f, .001f, .098f, false);
                    Line(-.149f, .001f, -.149f, .059f); Line(-.149f, .001f, -.105f, -.030f);
                    RightArrow(-.027f, .068f, .001f);
                    Box(.100f, -.091f, .220f, .108f); Box(.121f, .004f, .198f, .066f);
                    Line(.121f, -.049f, .196f, -.049f);
                    break;
            }
        }

        private static void Stroke(CurvedRoomMesh mesh, Ink ink, float u0, float v0, float u1, float v1, float width)
        {
            var a = new Vector2(u0, v0);
            var b = new Vector2(u1, v1);
            var along = Vector2.Normalize(b - a);
            var across = new Vector2(-along.Y, along.X) * (width * .5f);
            Quad(mesh, ink, a-across, a+across, b+across, b-across);
        }

        private static void Quad(CurvedRoomMesh mesh, Ink ink, Vector2 a, Vector2 b, Vector2 c, Vector2 d)
        {
            float face = FaceX - .012f - ((int)ink - (int)Ink.Cream) * .001f;
            int Point(Vector2 p) => mesh.Add(new Vector3(face, CenterY + p.Y, CenterZ - p.X));
            mesh.Quad(Point(a), Point(b), Point(c), Point(d), -Vector3.UnitX);
        }
    }
}
