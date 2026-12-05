using System;
using UnityEngine;

namespace Contour4.NativeRaid;

internal static class PortalColliderSweep
{
    private const float ContactTolerance = .003f;
    private const float SupportContactTolerance = .012f;
    private const int MaxRigidbodySweepHits = 128;
    private static MeshCollider meshProbe;
    private static Rigidbody meshBody;

    internal static bool Collides(Collider first, Collider second) =>
        !Physics.GetIgnoreCollision(first, second) && LayersCollide(first, second);

    internal static bool LayersCollide(Collider first, Collider second)
    {
        bool ordinary = !Physics.GetIgnoreLayerCollision(first.gameObject.layer, second.gameObject.layer);
        bool? a = LayerOverride(first, second.gameObject.layer);
        bool? b = LayerOverride(second, first.gameObject.layer);
        if (!a.HasValue) return b ?? ordinary;
        if (!b.HasValue || a == b) return a.Value;
        if (first.layerOverridePriority == second.layerOverridePriority) return false;
        return first.layerOverridePriority > second.layerOverridePriority ? a.Value : b.Value;
    }

    private static bool? LayerOverride(Collider shape, int layer)
    {
        var body = shape.attachedRigidbody;
        int mask = 1 << layer;
        // The stock Unity Player combines both masks before taking the exclude.
        if (((shape.excludeLayers.value | (body ? body.excludeLayers.value : 0)) & mask) != 0) return false;
        if (((shape.includeLayers.value | (body ? body.includeLayers.value : 0)) & mask) != 0) return true;
        return null;
    }

    internal static bool Clear(Collider shape, NativeRaidPortalCargo.Motion motion, Vector3 step,
        Predicate<Collider> blocks, Predicate<Collider> support = null, Vector3 up = default,
        Action<Collider, Collider> blockedBy = null)
    {
        Pose arrival = At(shape, motion);
        Pose start = new(arrival.position - step, arrival.rotation);
        bool moves = step.sqrMagnitude > .000001f;
        if (!ClearOverlap(shape, arrival, step, blocks, support, up, blockedBy, arriving: true)) return false;
        if (!moves) return true;
        if (!ClearOverlap(shape, start, step, blocks, support, up, blockedBy)) return false;

        Vector3 direction = step.normalized;
        RaycastHit[] hits = Cast(shape, start, direction, step.magnitude);
        // The 3D rigidbody API can truncate results before layer/ownership filtering.
        if (shape is MeshCollider && hits.Length >= MaxRigidbodySweepHits) return false;
        foreach (var hit in hits)
        {
            // PhysX can report an initial touch while a collider slides on the sill or
            // leaves a rear contact. Neither should stop lateral or separating motion.
            if (!blocks(hit.collider)) continue;
            if (SupportBelowSole(shape, start, hit.collider, support, up) &&
                SupportBelowSole(shape, arrival, hit.collider, support, up)) continue;
            if (hit.distance <= .00001f)
            {
                Pose next = new(start.position + direction * Mathf.Min(ContactTolerance, step.magnitude), start.rotation);
                if (Penetration(shape, next, hit.collider, out var normal, out var depth) &&
                    depth > .0001f && Vector3.Dot(normal, direction) < -.001f &&
                    !IsSupportContact(hit.collider, normal, depth, step, support, up))
                {
                    blockedBy?.Invoke(shape, hit.collider);
                    return false;
                }
            }
            else if (Vector3.Dot(hit.normal, direction) < -.001f &&
                !IsSupportContact(hit.collider, hit.normal, step.magnitude - hit.distance, Vector3.zero, support, up))
            {
                blockedBy?.Invoke(shape, hit.collider);
                return false;
            }
        }
        return true;
    }

    private static bool SupportBelowSole(Collider shape, Pose pose, Collider other, Predicate<Collider> support, Vector3 up)
    {
        if (support == null || shape is not CapsuleCollider capsule || !support(other)) return false;
        var (low, high, radius) = Capsule(capsule, pose);
        float sole = Mathf.Min(Vector3.Dot(low, up), Vector3.Dot(high, up)) - radius;
        Bounds bounds = other.bounds;
        float top = Vector3.Dot(bounds.center, up) + Vector3.Dot(bounds.extents, Abs(up));
        // At a mesh seam PhysX can report penetration far deeper than the sole.
        // The projected bounds must keep the entire declared support within the skin.
        return top - sole <= SupportContactTolerance;
    }

    private static bool IsSupportContact(Collider hit, Vector3 normal, float depth, Vector3 step,
        Predicate<Collider> support, Vector3 up) =>
        support != null && depth <= SupportContactTolerance && Vector3.Dot(normal, up) >= .8f &&
        Vector3.Dot(step, up) >= -ContactTolerance && support(hit);

    internal static Pose At(Collider shape, NativeRaidPortalCargo.Motion motion)
    {
        var body = shape.attachedRigidbody;
        var transform = shape.transform;
        Quaternion correction = body ? body.rotation * Quaternion.Inverse(body.transform.rotation) : Quaternion.identity;
        Vector3 position = body ? body.position + correction * (transform.position - body.transform.position) : transform.position;
        return new Pose(motion.Map(position), motion.Rotation * correction * transform.rotation);
    }

    internal static (Vector3 Low, Vector3 High, float Radius) Capsule(CapsuleCollider capsule, Pose pose)
    {
        Vector3 scale = Abs(capsule.transform.lossyScale);
        int axis = capsule.direction;
        Vector3 direction = axis == 0 ? Vector3.right : axis == 1 ? Vector3.up : Vector3.forward;
        float radius = capsule.radius * Mathf.Max(scale[(axis + 1) % 3], scale[(axis + 2) % 3]);
        Vector3 center = Point(capsule, pose, capsule.center);
        Vector3 offset = pose.rotation * direction * Mathf.Max(0f, capsule.height * scale[axis] * .5f - radius);
        return (center - offset, center + offset, radius);
    }

    private static Vector3 Abs(Vector3 value) => new(Mathf.Abs(value.x), Mathf.Abs(value.y), Mathf.Abs(value.z));

    private static Vector3 Point(Collider shape, Pose pose, Vector3 local) =>
        pose.position + pose.rotation * Vector3.Scale(local, shape.transform.lossyScale);

    private static bool ClearOverlap(Collider shape, Pose pose, Vector3 step, Predicate<Collider> blocks,
        Predicate<Collider> support, Vector3 up, Action<Collider, Collider> blockedBy, bool arriving = false)
    {
        Collider[] hits;
        switch (shape)
        {
            case BoxCollider box:
                hits = Physics.OverlapBox(Point(box, pose, box.center),
                    Vector3.Scale(box.size * .5f, Abs(box.transform.lossyScale)), pose.rotation,
                    Physics.AllLayers, QueryTriggerInteraction.Ignore);
                break;
            case SphereCollider sphere:
                hits = Physics.OverlapSphere(Point(sphere, pose, sphere.center), SphereRadius(sphere),
                    Physics.AllLayers, QueryTriggerInteraction.Ignore);
                break;
            case CapsuleCollider capsule:
                var (low, high, radius) = Capsule(capsule, pose);
                hits = Physics.OverlapCapsule(low, high, radius, Physics.AllLayers, QueryTriggerInteraction.Ignore);
                break;
            case MeshCollider mesh when mesh.convex && mesh.sharedMesh:
                Bounds bounds = mesh.sharedMesh.bounds;
                hits = Physics.OverlapBox(Point(mesh, pose, bounds.center),
                    Vector3.Scale(bounds.extents, Abs(mesh.transform.lossyScale)), pose.rotation,
                    Physics.AllLayers, QueryTriggerInteraction.Ignore);
                break;
            default:
                return false;
        }

        foreach (Collider hit in hits)
        {
            if (!blocks(hit) || SupportBelowSole(shape, pose, hit, support, up)) continue;
            if (Penetration(shape, pose, hit, out Vector3 separation, out float distance) && distance > ContactTolerance &&
                (distance > ContactTolerance * 2f || Vector3.Dot(step, separation) <= 0f) &&
                !IsSupportContact(hit, separation, distance, arriving ? Vector3.zero : step, support, up))
            {
                blockedBy?.Invoke(shape, hit);
                return false;
            }
        }
        return true;
    }

    private static bool Penetration(Collider shape, Pose pose, Collider other, out Vector3 separation, out float depth)
    {
        Pose obstacle = At(other, new NativeRaidPortalCargo.Motion(Vector3.zero, Vector3.zero, Quaternion.identity));
        return Physics.ComputePenetration(shape, pose.position, pose.rotation, other, obstacle.position, obstacle.rotation,
            out separation, out depth);
    }

    internal static float SphereRadius(SphereCollider sphere)
    {
        Vector3 scale = Abs(sphere.transform.lossyScale);
        return sphere.radius * Mathf.Max(scale.x, Mathf.Max(scale.y, scale.z));
    }

    private static RaycastHit[] Cast(Collider shape, Pose pose, Vector3 direction, float distance)
    {
        switch (shape)
        {
            case BoxCollider box:
                return Physics.BoxCastAll(Point(box, pose, box.center), Vector3.Scale(box.size * .5f, Abs(box.transform.lossyScale)),
                    direction, pose.rotation, distance, Physics.AllLayers, QueryTriggerInteraction.Ignore);
            case SphereCollider sphere:
                return Physics.SphereCastAll(Point(sphere, pose, sphere.center), SphereRadius(sphere),
                    direction, distance, Physics.AllLayers, QueryTriggerInteraction.Ignore);
            case CapsuleCollider capsule:
                var (low, high, radius) = Capsule(capsule, pose);
                return Physics.CapsuleCastAll(low, high, radius, direction, distance, Physics.AllLayers, QueryTriggerInteraction.Ignore);
            case MeshCollider mesh:
                return CastMesh(mesh, pose, direction, distance);
            default:
                return Array.Empty<RaycastHit>();
        }
    }

    private static RaycastHit[] CastMesh(MeshCollider mesh, Pose pose, Vector3 direction, float distance)
    {
        // Unity can sweep a cooked convex mesh through Rigidbody.SweepTestAll. Use a
        // query-only copy so stock body poses, contact caches and ownership stay untouched.
        if (!meshProbe)
        {
            var node = new GameObject("Contour-4 portal convex query") { hideFlags = HideFlags.HideAndDontSave };
            UnityEngine.Object.DontDestroyOnLoad(node);
            meshBody = node.AddComponent<Rigidbody>();
            meshBody.isKinematic = true;
            meshProbe = node.AddComponent<MeshCollider>();
            meshProbe.enabled = false;
            meshProbe.convex = true;
            meshProbe.includeLayers = Physics.AllLayers;
            meshProbe.layerOverridePriority = int.MaxValue;
        }
        meshProbe.gameObject.layer = mesh.gameObject.layer;
        meshProbe.transform.localScale = mesh.transform.lossyScale;
        meshProbe.transform.SetPositionAndRotation(pose.position, pose.rotation);
        meshBody.position = pose.position;
        meshBody.rotation = pose.rotation;
        meshProbe.cookingOptions = mesh.cookingOptions;
        meshProbe.sharedMesh = mesh.sharedMesh;
        meshProbe.enabled = true;
        try
        {
            Physics.SyncTransforms();
            return meshBody.SweepTestAll(direction, distance, QueryTriggerInteraction.Ignore);
        }
        finally
        {
            // Clearing the shared mesh here can make an immediate repeated native
            // sweep return zero hits even after the same mesh is assigned again.
            meshProbe.enabled = false;
        }
    }
}
