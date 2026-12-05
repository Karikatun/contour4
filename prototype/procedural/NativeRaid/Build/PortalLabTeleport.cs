using System;
using System.Collections.Generic;
using System.Linq;
using Contour4.NativeRaid.Enemies;
using Contour4.NativeRaid.Runtime;
using Contour4.Procedural.Navigation;
using HarmonyLib;
using Photon.Pun;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Contour4.NativeRaid;

internal sealed class PortalLabTeleport(RaidAssembly raid, BakedRoom chamber)
{
    // Interior between the five authored chamber fixtures and the closed leaf.
    internal static readonly Bounds Interior = new(new Vector3(3.08f, 1.65f, 1.515f),
        new Vector3(1.003f, 1.004f, .998f));
    internal const float ArrivalHeight = 2f;
    private const float Clearance = .025f;
    private const int SamplesPerFloor = 64;
    private Collider[] chamberHits = new Collider[64];
    private readonly Collider[] destinationHit = new Collider[1];
    private static readonly AccessTools.FieldRef<PhysGrabObject, PhotonView> ObjectView =
        AccessTools.FieldRefAccess<PhysGrabObject, PhotonView>("photonView");
    private static readonly AccessTools.FieldRef<EnemyRigidbody, PhysGrabObject> EnemyObject =
        AccessTools.FieldRefAccess<EnemyRigidbody, PhysGrabObject>("physGrabObject");
    private static readonly AccessTools.FieldRef<EnemyRigidbody, float> EnemyOffset =
        AccessTools.FieldRefAccess<EnemyRigidbody, float>("yOffset");
    private static readonly AccessTools.FieldRef<PlayerAvatar, Rigidbody> AvatarBody =
        AccessTools.FieldRefAccess<PlayerAvatar, Rigidbody>("rb");
    private static readonly AccessTools.FieldRef<PlayerAvatar, PlayerTumble> AvatarTumble =
        AccessTools.FieldRefAccess<PlayerAvatar, PlayerTumble>("tumble");
    private static readonly AccessTools.FieldRef<PlayerAvatar, bool> Tumbling =
        AccessTools.FieldRefAccess<PlayerAvatar, bool>("isTumbling");
    private static readonly AccessTools.FieldRef<PlayerAvatar, bool> Disabled =
        AccessTools.FieldRefAccess<PlayerAvatar, bool>("isDisabled");
    private static readonly AccessTools.FieldRef<PlayerAvatar, PlayerAvatarCollision> AvatarCollision =
        AccessTools.FieldRefAccess<PlayerAvatar, PlayerAvatarCollision>("playerAvatarCollision");
    private static readonly AccessTools.FieldRef<PlayerTumble, Rigidbody> TumbleBody =
        AccessTools.FieldRefAccess<PlayerTumble, Rigidbody>("rb");
    private static readonly AccessTools.FieldRef<PlayerTumble, PhysGrabObject> TumbleObject =
        AccessTools.FieldRefAccess<PlayerTumble, PhysGrabObject>("physGrabObject");

    internal readonly struct Arrival(RaidFloor floor, Vector2 floorPosition)
    {
        internal readonly RaidFloor Floor = floor;
        internal readonly Vector2 FloorPosition = floorPosition;
        internal Vector3 World => Floor.World(new Vector3(FloorPosition.x, ArrivalHeight, FloorPosition.y));
    }

    private readonly struct Payload(Vector3 anchor, Bounds worldBounds, Action<Arrival> move)
    {
        internal readonly Vector3 Anchor = anchor;
        internal readonly Bounds WorldBounds = worldBounds;
        internal readonly Action<Arrival> Move = move;
    }

    private readonly struct Destination(RaidFloor floor, Vector2[] outline, Bounds crop, bool pit = false)
    {
        internal readonly RaidFloor Floor = floor;
        internal readonly Vector2[] Outline = outline;
        internal readonly Bounds Crop = crop;
        internal bool Contains(Vector2 point) => point.x >= Crop.min.x && point.x <= Crop.max.x &&
            point.y >= Crop.min.z && point.y <= Crop.max.z &&
            (pit ? InPit(Outline, point) : PreparedRaidSurfaces.InOutline(Outline, point));
    }

    private PhysicsScene PhysicsScene => chamber.Root.gameObject.scene.GetPhysicsScene();

    internal bool HasContents() => Contents(null).Any();

    internal void Complete(Action<PlayerAvatar, Arrival, bool> movePlayer)
    {
        var payloads = Contents(movePlayer).OrderByDescending(item => item.WorldBounds.size.sqrMagnitude).ToArray();
        if (payloads.Length == 0) return;
        var destinations = Destinations().ToArray();
        var reserved = new List<Bounds>(payloads.Length);
        var arrivals = new List<(Payload Payload, Arrival Arrival)>(payloads.Length);
        Physics.SyncTransforms();
        foreach (var payload in payloads)
        {
            if (!TryDestination(payload, destinations, reserved, out Arrival arrival, out Bounds bounds)) return;
            arrivals.Add((payload, arrival));
            reserved.Add(bounds);
        }
        // Reserve space for every payload before changing any native object.
        foreach (var (payload, arrival) in arrivals) payload.Move(arrival);
    }

    private IEnumerable<Payload> Contents(Action<PlayerAvatar, Arrival, bool> movePlayer)
    {
        Physics.SyncTransforms();
        foreach (PlayerAvatar avatar in UnityEngine.Object.FindObjectsByType<PlayerAvatar>(FindObjectsSortMode.None))
        {
            if (avatar.gameObject.scene != chamber.Root.gameObject.scene || !TryPlayer(avatar, out var body, out var colliders, out bool tumble) ||
                !TryBounds(colliders, out Bounds world) || !Inside(world))
                continue;
            yield return new Payload(body.position, world, point => movePlayer(avatar, point, tumble));
        }

        foreach (Enemy enemy in UnityEngine.Object.FindObjectsByType<Enemy>(FindObjectsSortMode.None))
        {
            if (!NativeRaidEnemyGravity.HasAuthority(raid.Context, enemy)) continue;
            var nativeBody = NativeMobiusPursuit.Body(enemy);
            var body = nativeBody ? NativeMobiusPursuit.BodyRb(nativeBody) : null;
            var source = body ? BodyColliders(body) : enemy.GetComponentsInChildren<Collider>();
            if (!TryBounds(source, out Bounds world) || !Inside(world)) continue;
            yield return new Payload(body ? body.position : enemy.transform.position, world,
                arrival => MoveEnemy(enemy, nativeBody, body, arrival.World));
        }

        var objects = new HashSet<PhysGrabObject>();
        Vector3 center = chamber.Root.TransformPoint(Interior.center);
        var scene = PhysicsScene;
        int count = scene.OverlapBox(center, Interior.extents, chamberHits, chamber.Root.rotation,
            ~0, QueryTriggerInteraction.Ignore);
        while (count == chamberHits.Length)
        {
            Array.Resize(ref chamberHits, chamberHits.Length * 2);
            count = scene.OverlapBox(center, Interior.extents, chamberHits, chamber.Root.rotation,
                ~0, QueryTriggerInteraction.Ignore);
        }
        for (int index = 0; index < count; index++)
        {
            var body = chamberHits[index].attachedRigidbody;
            if (!body || !body.TryGetComponent<PhysGrabObject>(out var item) || !objects.Add(item) ||
                !PortalCargoDoor.IsMovableActor(item, requireDynamic: false) || !Owns(item) ||
                item.GetComponent<Joint>() || !TryBounds(BodyColliders(body), out Bounds world) || !Inside(world))
                continue;
            yield return new Payload(body.position, world, arrival => MoveItem(item, arrival.World, body.rotation));
        }
    }

    private bool Owns(PhysGrabObject item)
    {
        if (!raid.Plan.IsCoop) return true;
        var view = ObjectView(item);
        return view && view.IsMine && view.ViewID > 0 && PhotonView.Find(view.ViewID) == view;
    }

    private static IEnumerable<Collider> BodyColliders(Rigidbody body) =>
        body.GetComponentsInChildren<Collider>().Where(collider => collider.attachedRigidbody == body);

    private static bool TryBounds(IEnumerable<Collider> colliders, out Bounds bounds)
    {
        bounds = default;
        bool found = false;
        foreach (var collider in colliders)
        {
            if (!collider || !collider.enabled || collider.isTrigger || !collider.gameObject.activeInHierarchy) continue;
            if (found) bounds.Encapsulate(collider.bounds);
            else bounds = collider.bounds;
            found = true;
        }
        return found && RaidGeometry.Finite(bounds.center) && RaidGeometry.Finite(bounds.size);
    }

    private bool Inside(Bounds bounds)
    {
        for (int corner = 0; corner < 8; corner++)
        {
            var local = chamber.Root.InverseTransformPoint(new Vector3(
                (corner & 1) == 0 ? bounds.min.x : bounds.max.x,
                (corner & 2) == 0 ? bounds.min.y : bounds.max.y,
                (corner & 4) == 0 ? bounds.min.z : bounds.max.z));
            if (!Interior.Contains(local)) return false;
        }
        return true;
    }

    internal static bool TryPlayer(PlayerAvatar avatar, out Rigidbody body, out IEnumerable<Collider> colliders, out bool tumble)
    {
        body = null;
        colliders = null;
        tumble = false;
        if (!CoopMotion.CanUseAvatar(avatar) || Disabled(avatar)) return false;
        if (GameManager.Multiplayer())
        {
            var view = avatar.photonView;
            if (!view || view.ViewID <= 0 || PhotonView.Find(view.ViewID) != view || view.Owner == null ||
                view.Owner.IsInactive || view.Controller != view.Owner) return false;
        }
        var tumbleActor = AvatarTumble(avatar);
        tumble = tumbleActor && Tumbling(avatar);
        if (tumble)
        {
            body = TumbleBody(tumbleActor);
            colliders = tumbleActor.colliders;
            return body && colliders != null;
        }
        var controller = PlayerController.instance;
        if (controller && controller.playerAvatarScript == avatar && controller.rb)
        {
            body = controller.rb;
            colliders = BodyColliders(body);
            return true;
        }
        var collision = AvatarCollision(avatar);
        body = AvatarBody(avatar);
        if (!body || !collision || !collision.Collider) return false;
        colliders = new[] { collision.Collider };
        return true;
    }

    internal bool ReceivePlayer(PlayerAvatar avatar, string roomId, string floorId, string islandId,
        Vector2 floorPosition, bool tumble)
    {
        Physics.SyncTransforms();
        if (!TryPlayer(avatar, out var body, out var colliders, out bool isTumbling) || isTumbling != tumble ||
            !TryBounds(colliders, out Bounds world) || !Inside(world)) return false;

        foreach (var destination in Destinations())
        {
            var floor = destination.Floor;
            if (floor.RoomId != roomId || floor.FloorId != floorId || floor.IslandId != islandId ||
                !destination.Contains(floorPosition)) continue;
            Vector3 point = new Arrival(floor, floorPosition).World;
            Bounds bounds = ProjectedBounds(world, point - body.position);
            return !Occupied(bounds) && MoveLocalPlayer(avatar, point, tumble);
        }
        return false;
    }

    internal static bool MoveLocalPlayer(PlayerAvatar avatar, Vector3 point, bool tumble)
    {
        var controller = PlayerController.instance;
        if (!controller || controller.playerAvatarScript != avatar || !controller.rb ||
            !TryPlayer(avatar, out var body, out _, out bool isTumbling) || tumble != isTumbling)
            return false;

        if (avatar.physGrabber && avatar.physGrabber.grabbed) avatar.physGrabber.ReleaseObject(-1);
        Vector3 offset = point - body.position;
        NativeRaidPlayerPose.CrossPortal(controller, avatar, controller.rb.position + offset, Quaternion.identity);
        controller.Velocity = Vector3.zero;
        ResetSpeed(controller.rb);
        if (!tumble || body == controller.rb) return true;
        var item = TumbleObject(AvatarTumble(avatar));
        if (item) MoveItem(item, point, body.rotation);
        // The owner owns tumble physics while the stock item's teleport message
        // for guests goes to the host. Move the authoritative local body now.
        body.position = point;
        body.transform.position = point;
        ResetSpeed(body);
        return true;
    }

    private static void MoveItem(PhysGrabObject item, Vector3 point, Quaternion rotation)
    {
        foreach (var grabber in item.playerGrabbing.ToArray())
            if (grabber && grabber.grabbed && grabber.grabbedObjectTransform == item.transform)
                grabber.ReleaseObject(-1);
        item.OverrideGrabDisable(.25f);
        item.Teleport(point, rotation);
        ResetSpeed(item.rb);
    }

    private static void MoveEnemy(Enemy enemy, EnemyRigidbody native, Rigidbody body, Vector3 point)
    {
        if (enemy.TryGetComponent<NativeRaidEnemyMotor>(out var motor)) motor.End();
        var nav = NativeMobiusPursuit.Nav(enemy);
        if (nav) nav.Disable(.65f);
        if (!body || !EnemyObject(native))
        {
            enemy.EnemyTeleported(point);
            return;
        }

        var rotation = body.rotation;
        native.DisableFollowPosition(.65f, 0f);
        native.DisableFollowRotation(.65f, 0f);
        native.WarpDisable(.65f);
        enemy.EnemyTeleported(point - Vector3.up * EnemyOffset(native));
        MoveItem(EnemyObject(native), point, rotation);
    }

    private static void ResetSpeed(Rigidbody body)
    {
        if (!body || body.isKinematic) return;
        body.linearVelocity = Vector3.zero;
        body.angularVelocity = Vector3.zero;
    }

    private IEnumerable<Destination> Destinations()
    {
        foreach (var room in raid.Rooms)
        {
            if (room == chamber || !room.Root || !room.Root.gameObject.activeInHierarchy) continue;
            if (room.Prepared)
            {
                foreach (var (floor, outline) in room.PreparedSurfaces.GravityFloors)
                    yield return new Destination(floor, outline, floor.LocalBakeBounds);
            }
            else
            {
                foreach (var floor in room.Floors)
                {
                    var authored = room.Plan.Module.Floors.FirstOrDefault(item => item.Id == floor.FloorId);
                    if (authored == null && floor == room.Floor)
                    {
                        float height = room.Root.InverseTransformPoint(floor.Frame.position).y;
                        authored = room.Plan.Module.Floors.FirstOrDefault(item => Mathf.Abs(item.Pose.Position.Y - height) < .05f);
                    }
                    if (authored?.MapContour is { Length: >= 3 } contour)
                    {
                        // The primary non-prepared floor uses the room axes. The loading
                        // and rolled bridge dock frames use authored forward and side.
                        bool roomAxes = floor == room.Floor;
                        var outline = contour.Select(point => roomAxes ? new Vector2(point.X, point.Y) :
                            new Vector2(-point.Y, point.X)).ToArray();
                        yield return new Destination(floor, outline, floor.LocalBakeBounds);
                    }
                }
            }
            // Authored fall regions can deliberately be absent from a walkable floor outline.
            foreach (var pit in room.Plan.Module.FallVolumes)
            {
                var floor = room.QuotaBridge is { } bridge &&
                    pit.Id.StartsWith(RaidQuotaBridgeRoom.DockFallVolume, StringComparison.Ordinal)
                    ? bridge.QuotaFloor : room.Floor;
                // Box and Span build two rings. Their four lower corners give the
                // authored footprint, including the flared dock shoulders.
                var corners = new[] { 0, 3, 7, 4 }.Select(index =>
                    floor.Local(room.Root.TransformPoint(RaidPlan.Vector(pit.Vertices[index])))).ToArray();
                var outline = corners.Select(point => new Vector2(point.x, point.z)).ToArray();
                yield return new Destination(floor, outline, RaidPlan.BoundsOf(corners), pit: true);
            }
        }
    }

    private bool TryDestination(Payload payload, Destination[] destinations, List<Bounds> reserved,
        out Arrival arrival, out Bounds bounds)
    {
        // Randomize the order without excluding any floor before its clearance is tested.
        for (int index = destinations.Length - 1; index >= 0; index--)
        {
            int chosen = UnityEngine.Random.Range(0, index + 1);
            (destinations[index], destinations[chosen]) = (destinations[chosen], destinations[index]);
            var destination = destinations[index];
            Bounds crop = destination.Crop;
            for (int attempt = 0; attempt < SamplesPerFloor; attempt++)
            {
                float x = UnityEngine.Random.Range(crop.min.x, crop.max.x);
                float z = UnityEngine.Random.Range(crop.min.z, crop.max.z);
                var floorPosition = new Vector2(x, z);
                if (!destination.Contains(floorPosition)) continue;
                arrival = new Arrival(destination.Floor, floorPosition);
                Bounds projected = ProjectedBounds(payload.WorldBounds, arrival.World - payload.Anchor);
                // A conservative box encloses all the body's solid colliders in
                // its unchanged world orientation, including compound colliders.
                if (reserved.Any(previous => previous.Intersects(projected)) || Occupied(projected)) continue;
                bounds = projected;
                return true;
            }
        }
        arrival = default;
        bounds = default;
        return false;
    }

    private static Bounds ProjectedBounds(Bounds bounds, Vector3 offset)
    {
        bounds.center += offset;
        bounds.Expand(Clearance * 2f);
        return bounds;
    }

    private bool Occupied(Bounds bounds) =>
        PhysicsScene.OverlapBox(bounds.center, bounds.extents, destinationHit, Quaternion.identity,
            ~0, QueryTriggerInteraction.Ignore) != 0;

    private static bool InPit(Vector2[] outline, Vector2 point)
    {
        bool left = false, right = false;
        for (int index = 0; index < outline.Length; index++)
        {
            Vector2 start = outline[index], side = outline[(index + 1) % outline.Length] - start;
            Vector2 offset = point - start;
            float cross = side.x * offset.y - side.y * offset.x;
            left |= cross > 0;
            right |= cross < 0;
        }
        return !(left && right);
    }
}
