using System;
using System.Collections.Generic;
using System.Numerics;
using Contour4.Procedural;
using Contour4.Procedural.Catalog;

namespace Contour4.NativeRaid.Runtime
{
    // Station fittings are authored in room coordinates and remain in the
    // corresponding landing frame. The flat platform carries its frame, drive pinions and trip control.
    internal static class RaidQuotaRotaryFinish
    {
        internal enum Style { Graphite, Enamel, Steel, Warning, AmberLens, WhiteLens }
        internal enum Mount { Station, Carriage, FarDock, NearDock }
        internal enum Button { Transfer, NearRecall, FarRecall }

        internal const float DriveScale = 1f;
        // The tooth plane sits between the fixed ramp lip and the moving floor.
        // Both reach the ring radially at some angles, so their separation is axial.
        internal const float DriveDepth = -(RaidQuotaRotaryRoom.DockHalfLength + RaidQuotaRotaryRoom.DeckHalfLength) / 2f;
        internal const float DrivePlateDepth = .064f;
        internal const float RingTeethOuterRadius = 3.28f;
        internal const float RingRimInnerRadius = RingTeethOuterRadius;
        internal const float RingRimOuterRadius = 3.36f;
        internal const float RingRimOffset = .028f;
        internal const float RingRimDepth = .116f;
        internal const float StationShroudOuter = 3.56f;
        internal const float CornerX = 2.22263f;
        internal const float CornerY = 1.54f;
        private const float UprightHalf = .095f;
        private const float WallBeamHalfWidth = .085f;
        private const float WallPostCenter = 0f;
        private const float WallPostHalfLength = .105f;
        private const float WallRailBottom = .87f;
        private const float WallRailTop = 1.06f;
        internal const float ButtonHousingHalfDepth = .08f;
        private const float FrontFrame = 5.19f;
        private static readonly float OrbitRadius = MathF.Sqrt(CornerX * CornerX + CornerY * CornerY);
        internal static readonly float PinionPitch = OrbitRadius / (7f * DriveScale);
        internal static readonly float RingPitch = PinionPitch * 8f;

        internal static readonly (Button Id, Mount Frame, Vector3 Position, Vector3 Facing, bool Pedestal)[] Buttons =
        {
            // Flush with the inner face where the right wall's post meets its rail.
            (Button.Transfer, Mount.Carriage, new Vector3(CornerX - WallBeamHalfWidth - ButtonHousingHalfDepth,
                -RaidQuotaRotaryRoom.DeckFloorDepth + (WallRailBottom + WallRailTop) * .5f, WallPostCenter), -Vector3.UnitX, false),
            (Button.NearRecall, Mount.NearDock, new Vector3(2.58f, 1.23f, -1.55f), -Vector3.UnitZ, true),
            (Button.FarRecall, Mount.FarDock, new Vector3(2.55f, 1.23f, 3.25f), Vector3.UnitZ, true)
        };

        internal static readonly (string Name, Mount Frame, Vector3 Position, float Range,
            float Strength, Vector3 Color, bool ForcePixel)[] Lamps =
        {
            ("Approach overhead light", Mount.Station, new Vector3(1.00f, 3.91f, 0), 7.1f, 2.15f, new Vector3(.86f, .93f, 1f), false),
            ("Left drive inspection light", Mount.Station, new Vector3(3.74f, 1.37f, -3.50f), 5.2f, 1.1f, new Vector3(1f, .84f, .64f), false),
            ("Right drive inspection light", Mount.Station, new Vector3(3.74f, 1.37f, 3.50f), 5.2f, 1.1f, new Vector3(1f, .84f, .64f), false),
            ("Cabin work light", Mount.Carriage, new Vector3(0, CornerY - .19f, .78f), 4.5f, .9f, new Vector3(1f, .77f, .47f), false),
            ("Far landing overhead light", Mount.FarDock, new Vector3(0, 3.70f, 5.02f), 8f, 2.16f, new Vector3(.78f, .89f, 1f), false),
            ("Quota loading fill", Mount.FarDock, new Vector3(0, 3.4f, 8.2f), 7.5f, 3.7f, new Vector3(1f, .86f, .68f), true)
        };

        internal static (Vector3 Color, float Metal, float Gloss, float Emission) Finish(Style style) => style switch
        {
            Style.Graphite => (new Vector3(.155f, .183f, .193f), .36f, .24f, .04f),
            Style.Enamel => (new Vector3(.31f, .39f, .36f), .06f, .30f, 0),
            Style.Steel => (new Vector3(.43f, .47f, .47f), .40f, .32f, 0),
            Style.Warning => (new Vector3(.72f, .53f, .19f), 0, .15f, .08f),
            Style.AmberLens => (new Vector3(.96f, .67f, .28f), 0, .28f, 1.1f),
            Style.WhiteLens => (new Vector3(.73f, .86f, .90f), 0, .28f, 1.0f),
            _ => throw new ArgumentOutOfRangeException(nameof(style))
        };

        internal static IReadOnlyList<(Block Piece, Style Finish)> Pieces(float turn)
        {
            var pieces = new List<(Block, Style)>();
            var near = new ModulePose(Vector3.Zero, Vector3.UnitX, Vector3.UnitY);
            var far = RaidQuotaRotaryRoom.FarPose(turn);

            void Panel(ModulePose frame, string id, Style finish,
                float x0, float x1, float y0, float y1, float z0, float z1) =>
                pieces.Add((Block.Box(id, BlockRole.Fixture, frame, x0, x1, y0, y1, z0, z1), finish));

            void Mirrored(ModulePose frame, string id, Style finish,
                float x0, float x1, float y0, float y1, float inner, float outer)
            {
                Panel(frame, id + "-left", finish, x0, x1, y0, y1, -outer, -inner);
                Panel(frame, id + "-right", finish, x0, x1, y0, y1, inner, outer);
            }

            // Face surround only. The middle of the chamber belongs to the
            // rotating box, not a second curved lining or walkable surface.
            pieces.Add((StationArc("station-drive-shroud", 4.055f, .255f, 3.35f, StationShroudOuter, -24f, 204f, 56), Style.Graphite));
            Mirrored(near, "drive-saddle", Style.Graphite, 3.99f, 4.47f, -.018f, 2.47f, 3.22f, 3.78f);
            Mirrored(near, "drive-saddle-face", Style.Enamel, 3.94f, 3.995f, .25f, 2.18f, 3.29f, 3.72f);
            Mirrored(near, "drive-foundation", Style.Steel, 3.79f, 4.48f, -.018f, .13f, 3.18f, 3.94f);
            Mirrored(near, "drive-inspection-lamp", Style.Graphite, 3.83f, 3.95f, 1.25f, 1.49f, 3.37f, 3.64f);
            Mirrored(near, "drive-inspection-lens", Style.AmberLens, 3.80f, 3.835f, 1.30f, 1.44f, 3.41f, 3.60f);

            Mirrored(near, "approach-cable-tray", Style.Graphite, .29f, 3.54f, 2.10f, 2.21f, 5.09f, 5.27f);
            for (int index = 0; index < 3; index++)
            {
                float x = .42f + index * 1.44f;
                Mirrored(near, $"approach-tray-clamp-{index}", Style.Steel, x, x + .14f, 2.07f, 2.25f, 5.04f, 5.27f);
            }
            Panel(near, "entry-overhead-batten", Style.Graphite, .87f, 1.10f, 5.72f, 5.904f, -.67f, .67f);
            Panel(near, "entry-task-lens", Style.WhiteLens, .91f, 1.06f, 5.69f, 5.73f, -.54f, .54f);
            Mirrored(near, "entry-alcove-lamp", Style.Graphite, .77f, 1.11f, 2.25f, 2.365f, 3.91f, 4.50f);
            Mirrored(near, "entry-alcove-lens", Style.AmberLens, .83f, 1.06f, 2.231f, 2.253f, 4.00f, 4.43f);

            Panel(near, "left-isolator-door", Style.Enamel, 1.695f, 1.767f, .19f, 1.45f, -5.16f, -3.86f);
            Panel(near, "left-isolator-panel", Style.Graphite, 1.652f, 1.698f, .85f, 1.32f, -5.02f, -4.05f);
            Panel(near, "left-isolator-pilot", Style.AmberLens, 1.616f, 1.657f, 1.103f, 1.185f, -4.89f, -4.78f);
            Panel(near, "left-isolator-handle", Style.Steel, 1.62f, 1.701f, .72f, .82f, -4.06f, -3.90f);
            Panel(near, "right-spares-door", Style.Enamel, 1.921f, 1.987f, .14f, 1.13f, 3.92f, 5.17f);
            Panel(near, "right-spares-handle", Style.Steel, 1.84f, 1.927f, .84f, .91f, 4.03f, 4.26f);
            for (int row = 0; row < 4; row++)
            {
                float y = .32f + row * .08f;
                Panel(near, $"right-spares-grille-{row}", Style.Graphite, 1.903f, 1.925f, y, y + .032f, 4.28f, 5.01f);
            }

            const float rampSide = RaidQuotaRotaryRoom.DeckHalfWidth;
            Mirrored(near, "near-edge-warning", Style.Warning, 4.31f, 4.45f, .412f, .426f, 2.38f, 5.21f);
            Mirrored(far, "far-track-marking", Style.Warning, 2.14f, 5.82f, -.008f, .004f, rampSide - .13f, rampSide - .05f);
            Mirrored(far, "far-edge-warning", Style.Warning, .025f, .15f, .412f, .426f, 2.38f, 5.21f);
            Mirrored(far, "far-wainscot", Style.Enamel, .45f, 6.12f, .16f, 1.83f, 5.198f, 5.27f);
            Mirrored(far, "far-wall-rail", Style.Steel, .45f, 6.12f, 1.79f, 1.94f, 5.162f, 5.27f);
            Panel(far, "far-overhead-batten", Style.Graphite, 4.90f, 5.17f, 3.83f, 4.02f, -4.35f, 4.35f);
            Mirrored(far, "far-overhead-lens", Style.WhiteLens, 4.95f, 5.12f, 3.805f, 3.84f, 1.75f, 4.01f);
            Panel(far, "far-task-lens", Style.WhiteLens, 4.95f, 5.12f, 3.805f, 3.84f, -.82f, .82f);
            // Shaft lining stays on the boundary of the stock loader's
            // reserved clear volume. The lift still has open vertical travel.
            Mirrored(far, "loader-shaft-side-liner", Style.Graphite, 6.24f, 15.64f, 3.90f, 7.55f, 4.986f, 5f);
            Mirrored(far, "loader-shaft-side-join", Style.Steel, 6.24f, 15.64f, 3.74f, 3.92f, 4.974f, 5.27f);
            Panel(far, "loader-shaft-back-liner", Style.Graphite, 15.63f, 15.651f, 3.90f, 7.55f, -5f, 5f);
            Panel(far, "loader-shaft-back-join", Style.Steel, 15.61f, 15.66f, 3.74f, 3.92f, -5.24f, 5.24f);
            Mirrored(far, "loader-utility-tray", Style.Graphite, 6.24f, 15.64f, 2.58f, 2.81f, 5.10f, 5.27f);
            Mirrored(far, "loader-wall-base", Style.Enamel, 6.25f, 15.64f, .14f, 1.64f, 5.198f, 5.27f);
            Mirrored(far, "loader-edge-stripe", Style.Warning, 5.97f, 8.58f, -.008f, .004f, 2.23f, 2.35f);
            for (int sideBay = 0; sideBay < 3; sideBay++)
            {
                float x = 7.21f + 3.61f * sideBay;
                Mirrored(far, $"loader-wall-joint-{sideBay}", Style.Steel, x, x + .16f, .24f, 3.74f, 5.13f, 5.27f);
                Mirrored(far, $"loader-liner-joint-{sideBay}", Style.Steel, x, x + .16f, 3.90f, 7.48f, 4.958f, 4.991f);
            }
            return pieces;
        }

        internal static IReadOnlyList<(Block Piece, Style Finish)> Carriage()
        {
            var pieces = new List<(Block, Style)>();
            var frame = new ModulePose(Vector3.Zero, Vector3.UnitX, Vector3.UnitY);
            void Part(string id, Style finish, float x0, float x1, float y0, float y1, float z0, float z1) =>
                pieces.Add((Block.Box(id, BlockRole.Fixture, frame, x0, x1, y0, y1, z0, z1), finish));

            const float floor = -RaidQuotaRotaryRoom.DeckFloorDepth;
            const float halfLength = RaidQuotaRotaryRoom.DeckHalfLength;
            const float halfWidth = RaidQuotaRotaryRoom.DeckHalfWidth;
            float roof = CornerY;

            // Two rectangular end frames joined by the four lengthwise perimeter
            // beams. The plated lower corners terminate flush with the floor.
            foreach (int side in new[] { -1, 1 })
            {
                string name = side < 0 ? "left" : "right";
                float x = side * CornerX;
                Part($"carriage-{name}-roof-channel", Style.Graphite, x - UprightHalf, x + UprightHalf,
                    roof - .12f, roof + .12f, -FrontFrame - .16f, FrontFrame + .16f);
                Part($"carriage-{name}-sill", Style.Graphite, x - .080f, x + .080f,
                    floor - .008f, floor + .20f, -FrontFrame - .16f, FrontFrame + .16f);
                foreach (int end in new[] { -1, 1 })
                {
                    float z = end * FrontFrame;
                    float face = end < 0 ? -5.43f : z - .18f;
                    float back = end < 0 ? z + .18f : 5.43f;
                    Part($"carriage-{name}-{end}-upright", Style.Graphite, x - UprightHalf, x + UprightHalf,
                        floor, roof + .12f, z - .16f, z + .16f);
                    // The lower plate broadens into the sill on the rotor's face.
                    // Its axle is above the floor, on the same front corner upright.
                    Part($"carriage-{name}-{end}-lower-corner-plate", Style.Steel, x - .135f, x + .135f,
                        floor + .12f, -CornerY + .18f, face, back);
                    // The foot's wider sweep starts behind the fixed annulus.
                    float footFace = end < 0 ? z - .16f : face;
                    Part($"carriage-{name}-{end}-lower-corner-foot", Style.Steel, x - .100f, x + .100f,
                        floor + .014f, floor + .14f, footFace, end < 0 ? back : z + .16f);
                    Part($"carriage-{name}-{end}-upper-corner-plate", Style.Steel, x - .16f, x + .16f,
                        roof - .23f, roof + .16f, face, back);
                }

                // One upright and one rail subdivide each of the two sidewalls.
                Part($"carriage-{name}-wall-vertical", Style.Graphite, x - WallBeamHalfWidth, x + WallBeamHalfWidth,
                    floor + .08f, roof, WallPostCenter - WallPostHalfLength, WallPostCenter + WallPostHalfLength);
                Part($"carriage-{name}-wall-horizontal", Style.Graphite, x - WallBeamHalfWidth, x + WallBeamHalfWidth,
                    floor + WallRailBottom, floor + WallRailTop, -FrontFrame, FrontFrame);
                float stripe = side * (halfWidth - .16f);
                Part($"carriage-{name}-guide-stripe", Style.Warning, stripe - .035f, stripe + .035f,
                    floor + .008f, floor + .010f, -halfLength + .06f, halfLength - .06f);
            }
            foreach (int end in new[] { -1, 1 })
            {
                float z = end * FrontFrame;
                Part($"carriage-{end}-front-header", Style.Steel, -CornerX, CornerX, roof - .15f,
                    roof + .12f, z - .16f, z + .16f);
                Part($"carriage-{end}-floor-threshold", Style.Steel, -halfWidth, halfWidth,
                    floor - .09f, floor + .006f, z - .16f, z + .16f);
            }
            // The two ceiling beams form the same orthogonal cross.
            Part("carriage-roof-longitudinal", Style.Graphite, -.105f, .105f, roof - .12f, roof + .08f,
                -FrontFrame, FrontFrame);
            Part("carriage-roof-transverse", Style.Graphite, -CornerX, CornerX, roof - .12f, roof + .08f,
                -.105f, .105f);
            Part("carriage-task-lens", Style.AmberLens, -.70f, .70f, roof - .16f, roof - .12f, -.075f, .075f);
            Part("carriage-steel-floor-skin", Style.Steel, -halfWidth + .01f, halfWidth - .01f,
                floor + .001f, floor + .006f, -halfLength + .01f, halfLength - .01f);
            return pieces;
        }

        private static Block StationArc(string name, float x, float length, float inner, float outer,
            float from, float to, int sections) =>
            Arc(name, new Vector3(x, RaidQuotaRotaryRoom.Axis.Y, 0), Vector3.UnitX,
                Vector3.UnitY, Vector3.UnitZ, length, inner, outer, from, to, sections);

        private static Block Arc(string name, Vector3 origin, Vector3 axis, Vector3 up, Vector3 across,
            float length, float inner, float outer, float from, float to, int sections)
        {
            var mesh = new CurvedRoomMesh();
            for (int section = 0; section <= sections; section++)
            {
                float angle = (from + (to - from) * section / sections) * MathF.PI / 180f;
                var radial = up * MathF.Sin(angle) + across * MathF.Cos(angle);
                var inPoint = origin + radial * inner;
                var outPoint = origin + radial * outer;
                mesh.Add(inPoint);
                mesh.Add(outPoint);
                mesh.Add(outPoint + axis * length);
                mesh.Add(inPoint + axis * length);
                int at = 4 * section;
                if (section != 0)
                {
                    mesh.Quad(at - 4, at, at + 1, at - 3, -axis);
                    mesh.Quad(at - 3, at + 1, at + 2, at - 2, radial);
                    mesh.Quad(at - 2, at + 2, at + 3, at - 1, axis);
                    mesh.Quad(at - 1, at + 3, at, at - 4, -radial);
                }
                if (section == 0 || section == sections)
                {
                    var tangent = up * MathF.Cos(angle) - across * MathF.Sin(angle);
                    mesh.Quad(at, at + 1, at + 2, at + 3, section == 0 ? -tangent : tangent);
                }
            }
            return mesh.Build(name, BlockRole.Fixture);
        }
    }
}
