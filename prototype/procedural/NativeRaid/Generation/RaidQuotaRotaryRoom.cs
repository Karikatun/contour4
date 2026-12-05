using System;
using Contour4.Procedural;
using Contour4.Procedural.Catalog;
using UnityEngine;
using static Contour4.Procedural.Catalog.GrayBuilder;
using N2 = System.Numerics.Vector2;
using N3 = System.Numerics.Vector3;

namespace Contour4.NativeRaid.Runtime
{
    internal static class RaidQuotaRotaryRoom
    {
        internal const string Id = "extraction-rotary-transfer";
        internal const string LoadingFloor = "far-landing";
        internal const string LoadingDeck = "loading-deck";
        internal const string NearRamp = "near-cabin-ramp";
        internal const string FarRamp = "far-cabin-ramp";
        internal const float DockHalfLength = 5.50f;
        internal const float DeckHalfLength = 5.42f;
        internal const float DeckHalfWidth = 2.175f;
        internal const float DeckFloorDepth = 1.95f;
        internal const float DeckThickness = .11f;
        internal const float RampLength = 2.10f;
        internal const float RampRise = .40f;
        // The fixed ramp lips are flush with the floor in their own landing frames.
        internal const float AxisHeight = DeckFloorDepth + RampRise;
        private const float CenterX = 10f;
        internal const float NearEnd = CenterX - DockHalfLength;
        private const float FarStart = CenterX + DockHalfLength;
        private const float FarLength = 15.9f;
        private const float NearHalfWidth = 5.5f;
        private const float FarHalfWidth = 5.5f;
        internal static readonly N3 Axis = new N3(CenterX, AxisHeight, 0);
        internal static readonly Vector3 Center = new Vector3(Axis.X, Axis.Y, Axis.Z);
        internal static readonly Vector3 DeckCenter = new(0f, -DeckFloorDepth - DeckThickness / 2, 0f);
        internal static readonly Vector3 DeckSize = new(2 * DeckHalfWidth, DeckThickness, 2 * DeckHalfLength);
        internal static readonly (string Id, Vector3 Center, Vector3 Size)[] CabinSolids =
        {
            ("Flat cabin floor", DeckCenter, DeckSize),
            ("Cabin left curbing", new(-DeckHalfWidth + .045f, -DeckFloorDepth + .08f, 0), new(.09f, .16f, 2 * DeckHalfLength)),
            ("Cabin right curbing", new(DeckHalfWidth - .045f, -DeckFloorDepth + .08f, 0), new(.09f, .16f, 2 * DeckHalfLength))
        };
        internal static readonly Quaternion NearRotation = new Quaternion(0, MathF.Sqrt(.5f), 0, MathF.Sqrt(.5f));
        // The room frame owns the open sweep and the air beneath the broken deck.
        private const float DropDepth = RaidExtraction.ShaftTop;
        private const float EdgeAir = AxisHeight;
        private const float UpperAir = AxisHeight + FarHalfWidth + EdgeAir;
        private const float LandingApproach = 4f;
        private const float UnderlipReach = 1.20f;
        private const float LandingTolerance = .24f;
        private const float FarEntryTop = AxisHeight + DeckHalfWidth + .30f;
        // At a partial turn one side of the wider deck can finish below the far ramp.
        // Give only that short exit the fixed far gravity; the shaft keeps its own field.
        internal static readonly float DeckEdgeRadius = MathF.Sqrt(DeckHalfWidth * DeckHalfWidth + DeckFloorDepth * DeckFloorDepth);
        private static readonly float UnderlipHalfWidth = DeckEdgeRadius + .08f;
        private static readonly float UnderlipDepth = DeckEdgeRadius - AxisHeight + .08f;
        internal static readonly Bounds RoomField = new Bounds(
            new Vector3((FarStart + FarLength + EdgeAir) / 2, (UpperAir - DropDepth) / 2, 0),
            new Vector3(FarStart + FarLength + EdgeAir, UpperAir + DropDepth, 2 * (NearHalfWidth + EdgeAir)));
        internal static readonly Bounds FarField = new Bounds(
            new Vector3(0, (Height - .24f) / 2, FarLength / 2),
            new Vector3(2 * FarHalfWidth, Height + .24f, FarLength + .02f));
        // When the floor is left at the near angle, exiting bodies can enter
        // the far field sideways and above its ordinary room height.
        internal static readonly Bounds FarEntryField = new Bounds(
            new Vector3(0, (FarEntryTop - .24f) / 2, LandingApproach / 2),
            new Vector3(2 * FarHalfWidth, FarEntryTop + .24f, LandingApproach));
        internal static readonly Bounds FarUnderlipField = new Bounds(
            new Vector3(0, -(UnderlipDepth + LandingTolerance) / 2, UnderlipReach / 2),
            new Vector3(2 * UnderlipHalfWidth, UnderlipDepth - LandingTolerance + .002f, UnderlipReach));
        internal static readonly Bounds FarShaftField = new Bounds(
            new Vector3(0, RaidExtraction.ShaftTop / 2, (6.2f + FarLength - Skirt) / 2),
            new Vector3(10f, RaidExtraction.ShaftTop, FarLength - Skirt - 6.2f));

        // Keep the stock loading shaft away from the world recovery floor at either stop.
        internal static float TurnDegrees(int seed) => (seed & 1) == 0 ? 90f : -90f;

        internal static ModulePose FarPose(float degrees)
        {
            var up = N3.UnitZ * Math.Sign(degrees);
            return new ModulePose(new N3(FarStart, Axis.Y, 0) - AxisHeight * up, N3.UnitX, up);
        }

        internal static void BuildCabinDeck(Transform rotor, Material finish, int layer)
        {
            foreach (var (name, center, size) in CabinSolids)
            {
                var box = GameObject.CreatePrimitive(PrimitiveType.Cube);
                box.name = name;
                box.layer = layer;
                box.transform.SetParent(rotor, false);
                box.transform.localPosition = center;
                box.transform.localScale = size;
                box.GetComponent<Renderer>().sharedMaterial = finish;
            }
        }

        // Static wedge in the landing's own frame; its thin end meets the
        // landing and its raised lip stops short of the rotating floor.
        private static Block Ramp(string name, ModulePose low, N3 direction)
        {
            var mesh = new CurvedRoomMesh();
            N3 across = N3.Cross(direction, low.Up);
            foreach (int side in new[] { -1, 1 })
            {
                N3 first = low.Position + side * DeckHalfWidth * across;
                N3 last = first + RampLength * direction;
                mesh.Add(first);
                mesh.Add(last);
                mesh.Add(last + RampRise * low.Up);
            }
            mesh.Quad(0, 3, 5, 2, low.Up);
            mesh.Quad(0, 1, 4, 3, -low.Up);
            mesh.Quad(1, 2, 5, 4, direction);
            mesh.Quad(0, 2, 1, 0, -across);
            mesh.Quad(3, 4, 5, 3, across);
            return mesh.Build(name, BlockRole.Floor);
        }

        internal static GrayModule Create(float degrees)
        {
            if (degrees is not (90f or -90f)) throw new ArgumentOutOfRangeException(nameof(degrees));
            // Exact cardinal axes keep the two support surfaces flush at the threshold.
            var far = FarPose(degrees);
            var room = new GrayBuilder(Id, 2 * NearHalfWidth, FarStart + FarLength);
            var entry = room.Door(RaidExtraction.Entry, "ground", Pose(0, 0, 0, -N3.UnitX), Cargo.Cart);
            room.Floor("ground", 0, NearEnd, 0, -NearHalfWidth, NearHalfWidth);
            room.Module.Geometry.Add(Ramp(NearRamp, Pose(NearEnd - RampLength, 0, 0), N3.UnitX));
            room.Wall("entry-wall", Pose(0, 0, 0, -N3.UnitX), NearHalfWidth, Height, entry);
            // Continuous walls enclose the service bay. The machine shoulders
            // remain outside the open cabin ends, its four pinions and the cart lane.
            room.Box("approach-left-wall", BlockRole.Shell, Skirt, NearEnd, 0, 4.42f, -NearHalfWidth, -NearHalfWidth + Skirt);
            room.Box("approach-right-wall", BlockRole.Shell, Skirt, NearEnd, 0, 4.42f, NearHalfWidth - Skirt, NearHalfWidth);
            room.Module.Geometry.Add(RaidQuotaEntryVault.BuildVault());
            const float spring = RaidQuotaEntryVault.Radius;
            const float crown = AxisHeight + spring + RaidQuotaEntryVault.Thickness;
            room.Box("entry-vault-headwall", BlockRole.Shell, 0, Skirt, Height, crown, -spring, spring);
            room.Box("entry-vault-left-shoulder", BlockRole.Shell, Skirt, RaidQuotaEntryVault.End,
                AxisHeight, AxisHeight + RaidQuotaEntryVault.Thickness, -5.25f, -spring);
            room.Box("entry-vault-right-shoulder", BlockRole.Shell, Skirt, RaidQuotaEntryVault.End,
                AxisHeight, AxisHeight + RaidQuotaEntryVault.Thickness, spring, 5.25f);
            room.Box("approach-drive-left", BlockRole.Shell, 3.58f, NearEnd, 0, 4.42f, -5.25f, -3.75f);
            room.Box("approach-drive-right", BlockRole.Shell, 3.58f, NearEnd, 0, 4.42f, 3.75f, 5.25f);
            room.Box("left-service-cabinet-housing", BlockRole.Obstacle, 1.76f, 2.93f, 0, 1.56f, -5.24f, -3.76f);
            room.Box("right-service-cabinet-housing", BlockRole.Obstacle, 1.98f, 3.00f, 0, 1.25f, 3.86f, 5.24f);
            // Low guards protect the sections of the landings outside the open floor throat.
            const float halfOpening = DeckHalfWidth;
            room.Box("near-edge-rail-left", BlockRole.Shell, NearEnd - .16f, NearEnd, 0, .42f, -NearHalfWidth, -halfOpening);
            room.Box("near-edge-rail-right", BlockRole.Shell, NearEnd - .16f, NearEnd, 0, .42f, halfOpening, NearHalfWidth);
            const float cabinSweepRadius = 3.18f;
            room.Box("open-cabin-volume", BlockRole.Free, NearEnd, FarStart, Center.y - cabinSweepRadius,
                Center.y + cabinSweepRadius, -cabinSweepRadius, cabinSweepRadius);
            // Reserve each fixed part beside the moving envelope, making
            // neither the shroud nor the ring an invisible walkable wall.
            const float shroudRadius = RaidQuotaRotaryFinish.StationShroudOuter;
            room.Box("station-drive-clearance", BlockRole.Free, 4.05f, 4.31f,
                Center.y - shroudRadius * .407f, Center.y + shroudRadius, -shroudRadius, shroudRadius);
            const float ringRadius = RaidQuotaRotaryFinish.RingRimOuterRadius * RaidQuotaRotaryFinish.DriveScale;
            room.Box("station-ring-clearance", BlockRole.Free, NearEnd, NearEnd + .13f,
                Center.y - ringRadius, Center.y + ringRadius, -ringRadius, ringRadius);

            void FarBox(string name, BlockRole role, float from, float to, float lower, float upper, float left, float right) =>
                room.Module.Geometry.Add(Block.Box(name, role, far, from, to, lower, upper, left, right));
            // Loading platform and stock machine share the same gravity as the far stop.
            FarBox(LoadingDeck, BlockRole.Floor, 0, FarLength, -Skirt, 0, -FarHalfWidth, FarHalfWidth);
            room.Module.Geometry.Add(Ramp(FarRamp, new ModulePose(far.Point(RampLength, 0), far.Forward, far.Up), -far.Forward));
            FarBox("loading-left-wall", BlockRole.Shell, 0, FarLength, 0, Height, -FarHalfWidth, -FarHalfWidth + Skirt);
            FarBox("loading-right-wall", BlockRole.Shell, 0, FarLength, 0, Height, FarHalfWidth - Skirt, FarHalfWidth);
            FarBox("loading-end-wall", BlockRole.Shell, FarLength - Skirt, FarLength, 0, Height, -FarHalfWidth, FarHalfWidth);
            FarBox("loading-approach-roof", BlockRole.Shell, LandingApproach, 5.90f, Height, Height + .22f, -5.25f, 5.25f);
            FarBox("loading-approach", BlockRole.Free, 0, 6.2f, 0, Height, -FarHalfWidth, FarHalfWidth);
            FarBox("loading-fall-clearance", BlockRole.Free, 0, LandingApproach, Height, FarEntryTop, -FarHalfWidth, FarHalfWidth);
            FarBox("loading-underlip-clearance", BlockRole.Free, 0, UnderlipReach,
                -UnderlipDepth, -LandingTolerance, -UnderlipHalfWidth, UnderlipHalfWidth);
            FarBox("native-quota-working-volume", BlockRole.Free, 6.2f, FarLength - Skirt, 0, RaidExtraction.ShaftTop, -5f, 5f);
            FarBox("far-edge-rail-left", BlockRole.Shell, 0, .16f, 0, .42f, -FarHalfWidth, -halfOpening);
            FarBox("far-edge-rail-right", BlockRole.Shell, 0, .16f, 0, .42f, halfOpening, FarHalfWidth);
            room.MapFloor(LoadingFloor, far, new N2(0, -FarHalfWidth), new N2(FarLength, -FarHalfWidth),
                new N2(FarLength, FarHalfWidth), new N2(0, FarHalfWidth));

            room.Module.Landmarks.Add(RaidExtraction.Machine, far.Point(10.8f, 0));
            room.Module.Routes.Add(new HaulRoute("rotary-quota-route", entry.Id, RaidExtraction.Machine, Cargo.Cart,
                new[] { Pose(0, 0, 0), Pose(NearEnd - RampLength, 0, 0), Pose(NearEnd, RampRise, 0),
                    new ModulePose(far.Point(0, RampRise), far.Forward, far.Up),
                    new ModulePose(far.Point(RampLength, 0), far.Forward, far.Up),
                    new ModulePose(far.Point(6.2f, 0), far.Forward, far.Up) },
                condition: "rotary-quota-cabin-powered"));
            return room.Module;
        }
    }
}
