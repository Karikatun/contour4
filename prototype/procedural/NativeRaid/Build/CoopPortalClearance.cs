using System;
using System.Collections.Generic;
using Contour4.NativeRaid.Runtime;
using Contour4.Procedural.Navigation;
using HarmonyLib;
using UnityEngine;

namespace Contour4.NativeRaid;

internal static class CoopPortalClearance
{
    private static readonly AccessTools.FieldRef<PlayerController, Collider> PlayerCollider =
        AccessTools.FieldRefAccess<PlayerController, Collider>("col");
    private static readonly AccessTools.FieldRef<PlayerAvatar, Collider> AvatarCollider =
        AccessTools.FieldRefAccess<PlayerAvatar, Collider>("playerCollider");
    private static readonly AccessTools.FieldRef<PlayerAvatar, bool> AvatarCrouching =
        AccessTools.FieldRefAccess<PlayerAvatar, bool>("isCrouching");
    private static readonly AccessTools.FieldRef<PlayerAvatar, PlayerAvatarCollision> AvatarCollision =
        AccessTools.FieldRefAccess<PlayerAvatar, PlayerAvatarCollision>("playerAvatarCollision");
    private static readonly AccessTools.FieldRef<PlayerAvatarCollision, Vector3> ReplicaScale =
        AccessTools.FieldRefAccess<PlayerAvatarCollision, Vector3>("Scale");
    private static readonly AccessTools.FieldRef<PlayerAvatarCollision, Transform> ReplicaCollisionTransform =
        AccessTools.FieldRefAccess<PlayerAvatarCollision, Transform>("CollisionTransform");
    private static readonly Vector3 CrouchedScale = new(1f, .25f, 1f);
    private static CapsuleCollider stockCapsule;
    private static CapsuleCollider crouchedCapsule;

    internal static bool HasCartSupport(RaidFloor floor, Vector3 position, HashSet<Rigidbody> load)
    {
        Vector3 up = floor.Up;
        int mask = LayerMask.GetMask("Default", "PhysGrabObject", "PhysGrabObjectCart", "PhysGrabObjectHinge");
        float nearest = float.PositiveInfinity;
        bool supported = false;
        foreach (var hit in Physics.RaycastAll(position + up * .14f, -up, .3f, mask, QueryTriggerInteraction.Ignore))
        {
            if (hit.distance >= nearest || load.Contains(hit.rigidbody)) continue;
            nearest = hit.distance;
            supported = floor.Support.Contains(hit.collider) && Vector3.Dot(hit.normal, up) >= .8f;
        }
        return supported;
    }

    internal static bool TryLand(RaidAssembly raid, NativeRaidPortal portal, Vector3 before, Vector3 feet,
        out Vector3 landing, Transform excludeAvatar, Rigidbody excludeBody, Rigidbody excludeCargo = null,
        Predicate<Vector3> acceptHatchLanding = null) =>
        TryLand(raid, portal, before, feet, out landing, out _, excludeAvatar, excludeBody, excludeCargo, acceptHatchLanding);

    internal static bool TryLand(RaidAssembly raid, NativeRaidPortal portal, Vector3 before, Vector3 feet,
        out Vector3 landing, out string rejection, Transform excludeAvatar, Rigidbody excludeBody, Rigidbody excludeCargo = null,
        Predicate<Vector3> acceptHatchLanding = null)
    {
        landing = default;
        rejection = "capsule outside entry aperture";
        var shape = PlayerShape(excludeBody, excludeAvatar, out _);
        if (!CrossedWithShape(portal, before, feet, excludeBody, shape, centerOnly: false)) return false;
        rejection = "entry capsule sweep obstructed";
        if (!PlayerTravelClear(before, feet, portal.EntryFloor.Up, Quaternion.identity,
            excludeAvatar, excludeBody, excludeCargo, portal.EntryFloor.Support.Contains)) return false;
        Vector3? groundedLanding = null;
        string landingRejection = "exit landing unavailable";
        bool Sweep(Vector3 from, Vector3 to, Vector3 up, RaidEnemyProfile _)
        {
            // The aperture permits a small amount of source-side foot penetration.
            // On a co-op door, resolve it against the destination's real deck before
            // the sweep; a thin mesh can otherwise miss the underside in overlap.
            if (raid.Plan.IsCoop && portal.Door)
            {
                landingRejection = "exit deck support unavailable";
                if (!TryLiftToExitDeck(portal, to, out var lifted)) return false;
                Vector3 rise = lifted - to;
                from += rise;
                to = lifted;
                groundedLanding = to;
            }
            landingRejection = "exit capsule sweep obstructed";
            return PlayerTravelClear(from, to, up, portal.TravelRotation, excludeAvatar, excludeBody, excludeCargo,
                portal.ExitFloor.Support.Contains);
        }
        bool HatchPath(Vector3 candidate, Predicate<Collider> relevant = null)
        {
            Vector3 up = portal.ExitFloor.Up;
            var approach = HatchApproach(portal, feet, candidate);
            bool Clear(Vector3 from, Vector3 to) => PlayerTravelClear(from, to, up, portal.TravelRotation,
                excludeAvatar, excludeBody, excludeCargo, portal.ExitFloor.Support.Contains, relevant);
            return Clear(approach.Start, approach.Turn) && Clear(approach.Turn, candidate);
        }
        bool Geometry(Vector3 candidate) => HatchPath(candidate, hit => AuthoredHatchGeometry(hit, portal.ExitFloor.LiveFrame));
        bool ClearLanding(Vector3 candidate) => HatchPath(candidate) && (acceptHatchLanding?.Invoke(candidate) ?? true);
        if (!raid.TryPassPlayer(portal, feet, out landing, before, travel: Sweep, hatchLanding: ClearLanding,
            hatchGeometry: portal.HasAuthoredHatchLanding ? Geometry : null))
        {
            rejection = landingRejection;
            return false;
        }
        landing = groundedLanding ?? landing;
        rejection = null;
        return true;
    }

    private static bool TryLiftToExitDeck(NativeRaidPortal portal, Vector3 feet, out Vector3 lifted)
        => TryLiftToDoorDeck(portal.ExitFloor, portal.Exit, portal.HalfHeight, feet, out lifted);

    internal static bool TryLiftToDoorDeck(RaidFloor floor, Transform door, float halfHeight, Vector3 feet, out Vector3 lifted)
    {
        lifted = feet;
        if (!TryDoorDeckSupport(floor, door, halfHeight, feet, out var support)) return false;
        Vector3 up = floor.Up;
        lifted += up * Mathf.Max(0f, Vector3.Dot(support.point - feet, up) + .002f);
        return true;
    }

    internal static bool TryDoorDeckSupport(RaidFloor floor, Transform door, float halfHeight, Vector3 feet, out RaycastHit support)
    {
        Vector3 up = floor.Up;
        Vector3 sill = door.position - door.up * halfHeight;
        Vector3 nominal = feet - up * Vector3.Dot(feet - sill, up);
        float closest = float.PositiveInfinity;
        support = default;
        foreach (var hit in Physics.RaycastAll(nominal + up * .14f, -up, .3f, Physics.AllLayers,
            QueryTriggerInteraction.Ignore))
        {
            if (hit.distance >= closest || !floor.Support.Contains(hit.collider) ||
                Vector3.Dot(hit.normal, up) < .8f) continue;
            closest = hit.distance;
            support = hit;
        }
        return closest < float.PositiveInfinity;
    }

    internal static bool Crossed(NativeRaidPortal portal, Vector3 from, Vector3 to, Rigidbody player, bool centerOnly = false)
        => CrossedWithShape(portal, from, to, player, PlayerShape(player, null, out _), centerOnly);

    private static bool CrossedWithShape(NativeRaidPortal portal, Vector3 from, Vector3 to, Rigidbody player,
        CapsuleCollider shape, bool centerOnly)
    {
        var (radius, top) = PlayerSize(shape, player, portal.EntryFloor.Up);
        return portal.CrossedPlayer(from, to, radius, top, centerOnly);
    }

    internal static bool FitsAperture(CargoMouth mouth, Rigidbody player, Vector3 feet, Vector3 up, bool horizontal)
    {
        var shape = PlayerShape(player, null, out _);
        var motion = PlayerMotion(shape, player, feet, up, Quaternion.identity);
        var (a, b, radius) = PortalColliderSweep.Capsule(shape, PortalColliderSweep.At(shape, motion));
        Vector3 localA = mouth.Local(a), localB = mouth.Local(b);
        float bottom = Mathf.Min(localA.y, localB.y) - radius;
        return Mathf.Max(Mathf.Abs(localA.x), Mathf.Abs(localB.x)) + radius <= mouth.HalfWidth &&
            Mathf.Max(localA.y, localB.y) + radius <= mouth.HalfHeight &&
            bottom >= -mouth.HalfHeight - (horizontal ? .001f : .12f);
    }

    internal static bool PlayerTravelClear(Vector3 from, Vector3 to, Vector3 up, Quaternion turn,
        Transform avatar, Rigidbody player, Rigidbody held = null, Predicate<Collider> support = null,
        Predicate<Collider> relevant = null)
    {
        var shape = PlayerShape(player, avatar, out var layerTemplate);
        var contacts = shape.attachedRigidbody && shape.attachedRigidbody == player ? shape :
            avatar && avatar.TryGetComponent(out PlayerAvatar owner) ? AvatarCollider(owner) : null;
        var motion = PlayerMotion(shape, player, to, up, turn);
        return PortalColliderSweep.Clear(shape, motion, to - from, hit =>
            hit != shape && !(player && hit.attachedRigidbody == player) &&
            !(avatar && hit.transform.IsChildOf(avatar)) && !(held && hit.attachedRigidbody == held) &&
            !(contacts && Physics.GetIgnoreCollision(contacts, hit)) &&
            (relevant?.Invoke(hit) ?? true) &&
            PortalColliderSweep.LayersCollide(layerTemplate, hit), support, up);
    }

    internal static bool AuthoredHatchGeometry(Collider shape, Transform room) =>
        room && !shape.attachedRigidbody && shape.transform.IsChildOf(room);

    internal static bool IsRemoteCrouched(PlayerAvatar avatar)
    {
        if (!avatar || !AvatarCrouching(avatar)) return false;
        var collision = AvatarCollision(avatar);
        var transform = collision ? ReplicaCollisionTransform(collision) : null;
        // The avatar pose and the collision scale have separate stock streams. Use
        // the known smaller capsule only when both and the applied shape agree.
        return transform && ReplicaScale(collision).Equals(CrouchedScale) &&
            transform.localScale.Equals(CrouchedScale);
    }

    internal static float CrouchedPlayerHeight => RaidAssembly.StockPlayerHeight * CrouchedScale.y;

    internal static float ReplicaHeight(PlayerAvatar avatar) =>
        IsRemoteCrouched(avatar) ? CrouchedPlayerHeight : RaidAssembly.StockPlayerHeight;

    private static CapsuleCollider PlayerShape(Rigidbody player, Transform avatar, out Collider layerTemplate)
    {
        var controller = PlayerController.instance;
        var live = controller ? PlayerCollider(controller) as CapsuleCollider : null;
        if (live && controller.rb == player && live.enabled && !live.isTrigger)
        {
            layerTemplate = live;
            return live;
        }
        bool crouched = avatar && avatar.TryGetComponent(out PlayerAvatar owner) && IsRemoteCrouched(owner);
        ref CapsuleCollider stock = ref (crouched ? ref crouchedCapsule : ref stockCapsule);
        if (!stock)
        {
            var node = new GameObject("Contour-4 stock player query") { hideFlags = HideFlags.HideAndDontSave };
            UnityEngine.Object.DontDestroyOnLoad(node);
            node.transform.position = Vector3.down * 10000f;
            node.layer = Mathf.Max(0, LayerMask.NameToLayer("Player"));
            stock = node.AddComponent<CapsuleCollider>();
            stock.radius = RaidAssembly.StockPlayerRadius;
            stock.height = RaidAssembly.StockPlayerHeight * (crouched ? CrouchedScale.y : 1f);
            stock.center = Vector3.up * (stock.height * .5f);
            stock.isTrigger = true;
        }
        layerTemplate = live ? live : stock;
        return stock;
    }

    private static NativeRaidPortalCargo.Motion PlayerMotion(CapsuleCollider shape, Rigidbody player, Vector3 feet,
        Vector3 up, Quaternion turn)
    {
        var origin = shape.attachedRigidbody;
        Vector3 position = origin ? origin.position : shape.transform.position;
        // Align the selected stock template with the guest's known local gravity.
        if (!player || origin != player)
        {
            Vector3 templateUp = PortalColliderSweep.At(shape, new NativeRaidPortalCargo.Motion(position, position,
                Quaternion.identity)).rotation * Vector3.up;
            turn = Quaternion.FromToRotation(templateUp, up);
        }
        return new NativeRaidPortalCargo.Motion(position, feet, turn);
    }

    private static (float Radius, float Top) PlayerSize(CapsuleCollider shape, Rigidbody player, Vector3 up)
    {
        var motion = PlayerMotion(shape, player, Vector3.zero, up, Quaternion.identity);
        var (a, b, radius) = PortalColliderSweep.Capsule(shape, PortalColliderSweep.At(shape, motion));
        return (radius, Mathf.Max(Vector3.Dot(a, up), Vector3.Dot(b, up)) + radius);
    }

    internal static (Vector3 Start, Vector3 Turn) HatchApproach(NativeRaidPortal portal, Vector3 feet, Vector3 landing)
    {
        Vector3 up = portal.ExitFloor.Up;
        return HatchApproach(portal.MapPoint(feet), landing, portal.Exit.position, up,
            portal.ExitKind == RaidPortalKind.Upper);
    }

    internal static (Vector3 Start, Vector3 Turn) HatchApproach(Vector3 projectedFeet, Vector3 landing,
        Vector3 opening, Vector3 up, bool upper)
    {
        // Follow the mapped lane at the height of the opening before settling.
        // The capsule can still extend into the open upper lip during emergence.
        float raw = Vector3.Dot(projectedFeet - landing, up);
        float lip = Vector3.Dot(opening - landing, up);
        float height = upper ? Mathf.Clamp(raw, 0f, Mathf.Max(0f, lip - .015f)) : Mathf.Max(.015f, raw);
        return (landing + Vector3.ProjectOnPlane(projectedFeet - landing, up) + up * height, landing + up * height);
    }
}
