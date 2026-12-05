using System.Numerics;
using static Contour4.Procedural.Catalog.GrayBuilder;

namespace Contour4.Procedural.Catalog
{
    public static class PortalPrototypeLab
    {
        public const string Id = "portal-prototype-lab";
        public const string South = "south";
        public const string East = "east";
        internal const string DoorCollider = "L03_Collider_Door";
        internal const string DoorPivot = "Mechanisms/" + DoorCollider + " pivot";
        internal const string ButtonCollider = "L03_ButtonCap";
        internal const float DoorOpenAngle = -107f;
        internal static readonly string[] LockerNames = { "South", "North", "Supply" };
        internal const float LockerOpenAngle = 145f;

        public static GrayModule Create()
        {
            var room = new GrayBuilder(Id, 13.64f, 12.05f);
            L03Geometry.AddColliders(room.Module);
            // Authored inner thresholds stay at their measured widths. The
            // tapered outside collars end at the ordinary 4.5 m freight mouths.
            room.MapFloor("ground", Level,
                new Vector2(-5.5f, -4.8f), new Vector2(-1.15f, -4.8f),
                new Vector2(-1.15f, -5.02f), new Vector2(-2.25f, -7.22f),
                new Vector2(2.25f, -7.22f), new Vector2(1.15f, -5.02f),
                new Vector2(1.15f, -4.8f), new Vector2(5.5f, -4.8f),
                new Vector2(5.5f, -3.85f), new Vector2(5.72f, -3.85f),
                new Vector2(7.92f, -4.95f), new Vector2(7.92f, -.45f),
                new Vector2(5.72f, -1.55f), new Vector2(5.5f, -1.55f),
                new Vector2(5.5f, 4.6f), new Vector2(-5.5f, 4.6f));
            var south = room.Door(South, "ground", Pose(0, 0, -7.22f, -Vector3.UnitZ), Cargo.Cart, depth: 2.2f);
            var east = room.Door(East, "ground", Pose(7.92f, 0, -2.7f, Vector3.UnitX), Cargo.Cart, depth: 2.2f);
            room.Route("cart-through", south.Id, east.Id, Cargo.Cart,
                Pose(0, 0, -7.22f, Vector3.UnitZ),
                Pose(0, 0, -4.92f, Vector3.UnitZ),
                Pose(0, 0, -3.62f, Vector3.UnitZ),
                Pose(.33f, 0, -2.92f, Vector3.Normalize(new Vector3(.95f, 0, .92f))),
                Pose(.95f, 0, -2.7f, Vector3.UnitX),
                Pose(3.36f, 0, -2.7f),
                Pose(5.61f, 0, -2.7f),
                Pose(7.92f, 0, -2.7f));
            return room.Module;
        }
    }
}
