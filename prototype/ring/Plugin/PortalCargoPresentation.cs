using System;
using System.Collections.Generic;
using Contour4.NativeRaid;
using Contour4.NativeRaid.Runtime;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SpaceJourney;

internal sealed class PortalCargoPresentation
{
    private const float NearPlanePadding = .45f;
    private const float HandWarmupDepth = 1.8f;
    // Match PortalCargoDoor.Fits: stock cargo can rest slightly below the nominal sill.
    private const float SillAllowance = .12f;
    private const int MaxVisiblePairs = 4;
    private const int MaxActorsPerFrame = 6;
    private const int MaxVisualParts = 16;
    private const int MaxIndicesPerFrame = 24000;
    private static readonly AccessTools.FieldRef<PhysGrabber, PhysGrabObject> HeldObject =
        AccessTools.FieldRefAccess<PhysGrabber, PhysGrabObject>("grabbedPhysGrabObject");

    private readonly List<(NativeRaidPortal Near, NativeRaidPortal Far)> doors = new();
    private readonly List<(NativeRaidPortal Near, NativeRaidPortal Far, float Score)> visible = new(MaxVisiblePairs);
    private readonly HashSet<Transform> queried = new();
    private readonly Dictionary<PhysGrabObject, (NativeRaidPortal Door, float Distance)> candidates = new();
    private readonly List<(PhysGrabObject Item, NativeRaidPortal Door, float Distance)> nearest = new();
    private readonly Dictionary<PhysGrabObject, Cargo> visuals = new();
    private readonly Dictionary<PhysGrabObject, NativeRaidPortal> receivingSides = new();
    private readonly List<PhysGrabObject> expired = new();
    private readonly Plane[] frustum = new Plane[6];
    private readonly Collider[] nearby = new Collider[48];
    private HashSet<Transform> shown = new(), previouslyShown = new();
    private readonly int cargoMask = PortalCargoDoor.ActorMask;
    private readonly Scene scene;
    private readonly bool cooperative;
    private int frame = -1;

    internal PortalCargoPresentation(Scene scene, IReadOnlyList<NativeRaidPortal> portals, bool cooperative = false)
    {
        this.scene = scene;
        this.cooperative = cooperative;
        foreach (var door in portals)
        {
            if (!door.Door) continue;
            foreach (var reverse in portals)
            {
                if (!reverse.Door || door.Entrance != reverse.Exit || door.Exit != reverse.Entrance)
                    continue;
                doors.Add((door, reverse));
                break;
            }
        }
    }

    internal void StartTransit(PhysGrabObject[] items, NativeRaidPortal crossing, Vector3 departure)
    {
        if (!cooperative || items.Length == 0 || !items[0]) return;
        var receiving = doors.Find(door => door.Far == crossing).Near;
        if (receiving == null) return;
        // Commit the new side before the first main or portal camera culls it.
        // Geometry on the back of this plane is still visible in the source room.
        foreach (var item in items)
            if (item && item.gameObject.scene == scene) receivingSides[item] = receiving;
        frame = -1;
    }

    internal void StopTransit(PhysGrabObject item)
    {
        if (item && receivingSides.Remove(item) && visuals.TryGetValue(item, out var cargo))
            cargo.Hide();
        frame = -1;
    }
    internal bool ChangedAt(Transform mouth) => shown.Contains(mouth) || previouslyShown.Contains(mouth);

    internal void Refresh(Camera camera)
    {
        if (frame == Time.frameCount)
            return;
        frame = Time.frameCount;
        (shown, previouslyShown) = (previouslyShown, shown);
        shown.Clear();
        bool warm = !cooperative || (frame & 3) == 0;
        var grabber = PhysGrabber.instance;
        var held = grabber && grabber.isLocal && grabber.grabbed ? HeldObject(grabber) : null;
        if (held && (!held.rb || held.gameObject.scene != scene))
            held = null;
        if (warm)
        {
            GeometryUtility.CalculateFrustumPlanes(camera, frustum);
            visible.Clear();
            queried.Clear();
            candidates.Clear();
            FindVisibleCargo(camera.transform.position, held);
        }

        int copyBudget = 3;
        int readbackBytes = PortalMeshReadback.MeshByteBudget;
        int indexBudget = MaxIndicesPerFrame;
        int actorBudget = MaxActorsPerFrame;
        if (cooperative)
        {
            expired.Clear();
            foreach (var (item, door) in receivingSides)
            {
                if (!item || item.dead || !item.isActiveAndEnabled || !door.Entrance ||
                    !DrawAtPhysicalPlane(item, door, ref copyBudget, ref readbackBytes, ref indexBudget))
                    expired.Add(item);
            }
            foreach (var item in expired) receivingSides.Remove(item);
            foreach (var (item, route) in candidates)
            {
                if (!item || item.dead || !item.isActiveAndEnabled || receivingSides.ContainsKey(item) || !route.Door.Entrance)
                    continue;
                if (InWarmupReach(item.rb.worldCenterOfMass, route.Door))
                    DrawAtPhysicalPlane(item, route.Door, ref copyBudget, ref readbackBytes, ref indexBudget);
            }
        }
        if (warm) WarmVisibleCargo(held, ref copyBudget, ref readbackBytes, ref indexBudget, actorBudget);
        expired.Clear();
        foreach (var (item, cargo) in visuals)
        {
            if (cargo.LastDrawn != frame) cargo.Hide();
            if (!item || frame - cargo.LastSeen > 90)
                expired.Add(item);
        }
        foreach (var item in expired)
        {
            visuals[item].Dispose();
            visuals.Remove(item);
        }
    }

    private void MarkShown(NativeRaidPortal door)
    {
        shown.Add(door.Entrance);
        shown.Add(door.Exit);
    }

    private void FindVisibleCargo(Vector3 eye, PhysGrabObject held)
    {
        foreach (var (near, far) in doors)
        {
            if (!near.Entrance || !far.Entrance)
                continue;
            var mouth = near.Entrance;
            float depth = Vector3.Dot(eye - mouth.position, mouth.forward);
            if (depth > .2f || !GeometryUtility.TestPlanesAABB(frustum, Aperture(near)))
                continue;

            bool nearHand = held && InWarmupReach(held.rb.worldCenterOfMass, near);
            bool farHand = held && InWarmupReach(held.rb.worldCenterOfMass, far);
            if (nearHand) Consider(held, near);
            if (farHand) Consider(held, far);
            float score = nearHand || farHand ? -1f : (eye - mouth.position).sqrMagnitude;
            int index = 0;
            while (index < visible.Count && visible[index].Score <= score) index++;
            if (index >= MaxVisiblePairs) continue;
            if (visible.Count == MaxVisiblePairs) visible.RemoveAt(MaxVisiblePairs - 1);
            visible.Insert(index, (near, far, score));
        }
        foreach (var (near, far, _) in visible)
        {
            if (queried.Add(near.Entrance)) FindCargo(near);
            if (queried.Add(far.Entrance)) FindCargo(far);
        }
    }

    private bool DrawAtPhysicalPlane(PhysGrabObject item, NativeRaidPortal door, ref int copies, ref int bytes, ref int indices)
    {
        var cargo = GetCargo(item);
        if (!cargo.TryGetFootprint(door, out var bounds) || bounds.max.z <= 0f ||
            !FitsPortal(bounds, door.HalfWidth, door.HalfHeight) ||
            !cargo.DrawTransit(door, Vector3.zero, frame, ref copies, ref bytes, ref indices)) return false;
        MarkShown(door);
        return true;
    }
    private void WarmVisibleCargo(PhysGrabObject held, ref int copyBudget, ref int readbackBytes,
        ref int indexBudget, int actorBudget)
    {
        if (held && candidates.TryGetValue(held, out var handRoute))
        {
            UpdateCargo(held, handRoute.Door, ref copyBudget, ref readbackBytes, ref indexBudget);
            actorBudget--;
        }
        nearest.Clear();
        foreach (var (item, route) in candidates)
            if (item != held)
                nearest.Add((item, route.Door, route.Distance));
        nearest.Sort(static (first, second) => first.Distance.CompareTo(second.Distance));
        for (int index = 0; actorBudget > 0 && index < nearest.Count; index++)
        {
            var (item, door, _) = nearest[index];
            if (cooperative && receivingSides.ContainsKey(item)) continue;
            if (cooperative && visuals.TryGetValue(item, out var readyCargo) && readyCargo.Ready)
            {
                readyCargo.MarkSeen(frame);
                continue;
            }
            UpdateCargo(item, door, ref copyBudget, ref readbackBytes, ref indexBudget);
            actorBudget--;
        }
    }

    internal void Clear()
    {
        foreach (var cargo in visuals.Values) cargo.Dispose();
        visuals.Clear();
        receivingSides.Clear();
        candidates.Clear();
        visible.Clear();
        queried.Clear();
        nearest.Clear();
        expired.Clear();
        shown.Clear();
        previouslyShown.Clear();
        Array.Clear(nearby, 0, nearby.Length);
        frame = -1;
    }

    private static Bounds Aperture(NativeRaidPortal portal)
    {
        var mouth = portal.Entrance;
        Vector3 extents = Magnitudes(mouth.right * portal.HalfWidth) +
            Magnitudes(mouth.up * portal.HalfHeight) + Magnitudes(mouth.forward * NearPlanePadding);
        return new Bounds(mouth.position, extents * 2f);
    }

    private static Vector3 Magnitudes(Vector3 value) =>
        new(Mathf.Abs(value.x), Mathf.Abs(value.y), Mathf.Abs(value.z));

    private static bool InWarmupReach(Vector3 center, NativeRaidPortal portal)
    {
        Vector3 local = portal.Entrance.InverseTransformPoint(center);
        return Mathf.Abs(local.z) <= HandWarmupDepth && Mathf.Abs(local.x) <= portal.HalfWidth + .25f &&
            Mathf.Abs(local.y) <= portal.HalfHeight + .25f;
    }

    private Cargo GetCargo(PhysGrabObject item)
    {
        if (!visuals.TryGetValue(item, out Cargo cargo))
            visuals.Add(item, cargo = new Cargo(item, cooperative));
        return cargo;
    }

    private void UpdateCargo(PhysGrabObject item, NativeRaidPortal door, ref int copies, ref int bytes, ref int indices)
    {
        var cargo = GetCargo(item);
        if (cooperative)
        {
            if (!receivingSides.ContainsKey(item)) cargo.Warm(frame, ref copies, ref bytes);
        }
        else
            cargo.Update(door, frame, ref copies, ref bytes, ref indices);
    }

    private void FindCargo(NativeRaidPortal portal)
    {
        Transform mouth = portal.Entrance;
        var extents = new Vector3(portal.HalfWidth, portal.HalfHeight, cooperative ? HandWarmupDepth : NearPlanePadding);
        int count = Physics.OverlapBoxNonAlloc(mouth.position, extents, nearby, mouth.rotation,
            cargoMask, QueryTriggerInteraction.Ignore);
        var hits = nearby;
        if (cooperative && count == nearby.Length)
        {
            hits = Physics.OverlapBox(mouth.position, extents, mouth.rotation, cargoMask, QueryTriggerInteraction.Ignore);
            count = hits.Length;
        }
        for (int index = 0; index < count; index++)
        {
            var body = hits[index].attachedRigidbody;
            if (!body || body.gameObject.scene != scene) continue;
            PhysGrabObject item;
            if (cooperative ? !body.TryGetComponent(out item) || item.rb != body ||
                    !PortalCargoDoor.IsMovableActor(item, requireDynamic: false) :
                !PortalCargoDoor.TryActor(body, out item)) continue;
            Consider(item, portal);
        }
    }

    private void Consider(PhysGrabObject item, NativeRaidPortal portal)
    {
        Transform mouth = portal.Entrance;
        float distance = Mathf.Abs(Vector3.Dot(item.rb.worldCenterOfMass - mouth.position, mouth.forward));
        if (!candidates.TryGetValue(item, out var previous) || distance < previous.Distance)
            candidates[item] = (portal, distance);
    }

    private sealed class Cargo : IDisposable
    {
        private readonly List<Part> visualParts = new();
        internal int LastSeen { get; private set; }
        internal int LastDrawn { get; private set; } = -1;
        internal bool Ready { get; private set; }

        private readonly List<Renderer> alternateLods = new();
        private readonly List<Renderer> hiddenLods = new();

        internal Cargo(PhysGrabObject item, bool cooperative)
        {
            if (!cooperative && (item.GetComponentInChildren<SkinnedMeshRenderer>(true) || item.GetComponentInChildren<LODGroup>(true)))
                return;
            if (cooperative)
            {
                foreach (var group in item.GetComponentsInChildren<LODGroup>(true))
                {
                    if (group.GetComponentInParent<PhysGrabObject>() != item) continue;
                    var levels = group.GetLODs();
                    for (int level = 1; level < levels.Length; level++)
                    foreach (var renderer in levels[level].renderers)
                        if (renderer && Array.IndexOf(levels[0].renderers, renderer) < 0 && !alternateLods.Contains(renderer))
                            alternateLods.Add(renderer);
                }
                foreach (var skin in item.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    if (skin.sharedMesh && skin.GetComponentInParent<PhysGrabObject>() == item && !alternateLods.Contains(skin))
                        visualParts.Add(new Part(skin, null, skin));
            }
            foreach (var renderer in item.GetComponentsInChildren<MeshRenderer>(includeInactive: true))
            {
                if (cooperative && (renderer.GetComponentInParent<PhysGrabObject>() != item || alternateLods.Contains(renderer))) continue;
                if (renderer.TryGetComponent(out MeshFilter filter) && filter.sharedMesh && !renderer.isPartOfStaticBatch)
                    visualParts.Add(new Part(renderer, filter));
                if (cooperative || visualParts.Count <= MaxVisualParts && !renderer.isPartOfStaticBatch) continue;
                visualParts.Clear();
                return;
            }
        }

        internal void MarkSeen(int frame) => LastSeen = frame;

        internal void Warm(int frame, ref int copies, ref int bytes)
        {
            LastSeen = frame;
            Ready = visualParts.Count > 0;
            foreach (var part in visualParts)
            {
                if (!part.IsVisible) continue;
                part.Prepare(ref copies, ref bytes);
                Ready &= part.Ready;
            }
        }

        internal bool DrawTransit(NativeRaidPortal receiving, Vector3 offset, int frame,
            ref int copies, ref int bytes, ref int indices)
        {
            Warm(frame, ref copies, ref bytes);
            if (visualParts.Count == 0) return false;
            LastDrawn = frame;
            foreach (var renderer in alternateLods)
                if (renderer && !renderer.forceRenderingOff)
                {
                    hiddenLods.Add(renderer);
                    renderer.forceRenderingOff = true;
                }
            foreach (var part in visualParts)
            {
                if (!part.IsVisible)
                {
                    part.Hide();
                    continue;
                }
                part.DrawTransit(receiving, offset, ref indices);
            }
            return true;
        }

        internal bool TryGetFootprint(NativeRaidPortal portal, out Bounds footprint)
        {
            bool found = false;
            footprint = default;
            foreach (var part in visualParts)
            {
                if (!part.IsVisible || !part.TryGetBounds(portal.Entrance, out Bounds bounds)) continue;
                if (found) footprint.Encapsulate(bounds);
                else footprint = bounds;
                found = true;
            }
            return found;
        }

        internal void Update(NativeRaidPortal portal, int frame, ref int copies, ref int bytes, ref int indices)
        {
            LastSeen = frame;
            bool hasBounds = false;
            Bounds footprint = default;
            var mouth = portal.Entrance;
            foreach (var part in visualParts)
            {
                if (!part.IsVisible) continue;
                part.Prepare(ref copies, ref bytes);
                if (!part.TryGetBounds(mouth, out var bounds)) continue;
                if (hasBounds) footprint.Encapsulate(bounds);
                else footprint = bounds;
                hasBounds = true;
            }
            // A conservative footprint fits wholly inside the shared mouth. Wide/blocked props
            // retain stock rendering instead of projecting a fragment around the jamb.
            if (!hasBounds || footprint.min.z >= 0f || footprint.max.z <= 0f ||
                !FitsPortal(footprint, portal.HalfWidth, portal.HalfHeight))
            {
                Hide();
                return;
            }
            LastDrawn = frame;

            foreach (var part in visualParts)
            {
                if (!part.IsVisible)
                {
                    part.Hide();
                    continue;
                }
                if (part.Draw(portal, ref indices)) continue;
                // A complete stock draw is safer than hiding a portion of an unsupported mesh.
                Hide();
                return;
            }
        }

        internal void Hide()
        {
            foreach (var part in visualParts) part.Hide();
            foreach (var renderer in hiddenLods)
                if (renderer) renderer.forceRenderingOff = false;
            hiddenLods.Clear();
        }

        public void Dispose()
        {
            Hide();
            foreach (var part in visualParts) part.Dispose();
        }
    }

    internal static bool FitsPortal(Bounds footprint, float halfWidth, float halfHeight) =>
        Mathf.Abs(footprint.center.x) + footprint.extents.x <= halfWidth &&
        footprint.max.y <= halfHeight && footprint.min.y >= -halfHeight - SillAllowance;

    private sealed class Part(Renderer renderer, MeshFilter filter, SkinnedMeshRenderer skin = null) : IDisposable
    {
        private Mesh original;
        private Proxy farImage, nearImage;
        private PortalMeshSlice slice;
        private PortalMeshReadback readback;
        private Vector4 plane;
        private bool forceHidden;
        private bool sampled;
        private Mesh baked;
        private int bakedFrame = -1;

        internal bool IsVisible => renderer && (filter || skin) && renderer.enabled && renderer.gameObject.activeInHierarchy &&
            (!renderer.forceRenderingOff || forceHidden);

        internal bool Ready => skin || original && (original.isReadable || sampled);

        internal bool TryGetBounds(Transform mouth, out Bounds bounds, Vector3 offset = default)
        {
            bounds = default;
            var mesh = skin ? skin.sharedMesh : original ? original : filter.sharedMesh;
            if (!mesh) return false;
            Bounds local = skin ? skin.localBounds : mesh.bounds;
            Matrix4x4 matrix = mouth.worldToLocalMatrix * renderer.localToWorldMatrix;
            Vector3 extent = local.extents;
            Vector3 targetExtent = Magnitudes(matrix.MultiplyVector(Vector3.right)) * extent.x +
                Magnitudes(matrix.MultiplyVector(Vector3.up)) * extent.y +
                Magnitudes(matrix.MultiplyVector(Vector3.forward)) * extent.z;
            bounds = new Bounds(matrix.MultiplyPoint3x4(local.center) + mouth.InverseTransformVector(offset),
                targetExtent * 2f);
            return true;
        }

        internal void Prepare(ref int copies, ref int bytes)
        {
            if (skin) return;
            Mesh mesh = filter.sharedMesh;
            if (mesh != original && (slice == null || mesh != slice.Near))
            {
                slice?.Dispose();
                readback?.Dispose();
                original = mesh;
                slice = null;
                readback = null;
                sampled = false;
                hasPlane = false;
            }
            if (!original || sampled || original.isReadable)
                return;
            if (readback == null && PortalMeshReadback.CanStart(original))
            {
                readback = PortalMeshReadback.Start(original);
                sampled = readback == null;
            }
            if (readback?.Ready != true || copies <= 0 || readback.ByteCount > bytes)
                return;
            copies--;
            bytes -= readback.ByteCount;
            slice = readback.CreateSlice();
            readback.Dispose();
            readback = null;
            sampled = true;
        }

        internal bool Draw(NativeRaidPortal portal, ref int indices)
        {
            Transform mouth = portal.Entrance;
            if (!TryGetBounds(mouth, out Bounds bounds) || bounds.max.z <= 0f)
            {
                Hide();
                return true;
            }

            if (bounds.min.z >= 0f)
            {
                RestoreMesh();
                renderer.forceRenderingOff = forceHidden = true;
                ShowFar(original, portal, default);
                return true;
            }

            if (!Split(portal.Entrance, default, ref indices)) return false;
            RestoreVisibility();
            filter.sharedMesh = slice.Near;
            ShowFar(slice.Far, portal, default);
            return true;
        }

        internal void DrawTransit(NativeRaidPortal portal, Vector3 offset, ref int indices)
        {
            if (!TryGetBounds(portal.Entrance, out var bounds, offset))
            {
                Hide();
                return;
            }
            bool across = bounds.max.z > 0f;
            bool inside = bounds.min.z < 0f;
            bool sliced = false;
            if (inside && across && FitsPortal(bounds, portal.HalfWidth, portal.HalfHeight))
            {
                // The opaque portal panel and its oblique exit camera clip the
                // overlapping whole images while mesh data or slice budget is pending.
                sliced = !skin && Split(portal.Entrance, offset, ref indices);
            }
            else if (inside && across)
            {
                across = bounds.center.z >= 0f;
                inside = !across;
            }
            if (skin && bakedFrame != Time.frameCount)
            {
                if (!baked) { baked = new Mesh { name = "Contour-4 portal skin" }; baked.MarkDynamic(); }
                skin.BakeMesh(baked);
                bakedFrame = Time.frameCount;
            }
            var whole = skin ? baked : original;

            // These are scene renderers only. The native item transform, colliders,
            // rigidbody and Photon state remain in the receiving room.
            var pose = renderer.transform;
            if (inside)
            {
                nearImage ??= new Proxy(renderer);
                nearImage.Show(renderer, sliced ? slice.Near : whole, pose.position + offset, pose.rotation);
            }
            else nearImage?.Hide();
            if (across) ShowFar(sliced ? slice.Far : whole, portal, offset);
            else farImage?.Hide();
            renderer.forceRenderingOff = forceHidden = true;
        }

        private bool Split(Transform mouth, Vector3 offset, ref int indices)
        {
            if (!sampled && original.isReadable)
            {
                slice = PortalMeshSlice.Create(original);
                sampled = true;
            }
            if (slice == null)
                return false;

            Matrix4x4 localToWorld = renderer.localToWorldMatrix;
            Vector3 normal = mouth.forward;
            Vector3 axis = localToWorld.transpose.MultiplyVector(normal);
            float distance = Vector3.Dot(localToWorld.MultiplyPoint3x4(Vector3.zero) + offset - mouth.position, normal);
            var nextPlane = new Vector4(axis.x, axis.y, axis.z, distance);
            if (!hasPlane || (plane - nextPlane).sqrMagnitude > 1e-10f)
            {
                if (slice.Work > indices)
                    return false;
                indices -= slice.Work;
                slice.Split(nextPlane);
                plane = nextPlane;
                hasPlane = true;
            }
            return true;
        }

        private bool hasPlane;

        private void ShowFar(Mesh mesh, NativeRaidPortal portal, Vector3 offset)
        {
            var source = renderer.transform;
            farImage ??= new Proxy(renderer);
            farImage.Show(renderer, mesh, portal.MapPoint(source.position + offset), portal.Rotation * source.rotation);
        }

        internal void Hide()
        {
            RestoreMesh();
            RestoreVisibility();
            farImage?.Hide();
            nearImage?.Hide();
        }

        private void RestoreMesh()
        {
            if (filter && slice != null && filter.sharedMesh == slice.Near)
                filter.sharedMesh = original;
        }

        private void RestoreVisibility()
        {
            if (!forceHidden) return;
            if (renderer) renderer.forceRenderingOff = false;
            forceHidden = false;
        }

        public void Dispose()
        {
            Hide();
            slice?.Dispose();
            readback?.Dispose();
            farImage?.Dispose();
            nearImage?.Dispose();
            if (baked) UnityEngine.Object.Destroy(baked);
        }
    }

    private sealed class Proxy
    {
        private readonly List<Material> materials = new();
        private readonly List<Material> visibleMaterials = new();
        private readonly MeshRenderer image;
        private readonly MeshFilter filter;
        private MaterialPropertyBlock properties;

        internal Proxy(Renderer renderer)
        {
            var helper = new GameObject("Contour-4 portal cargo image") { hideFlags = HideFlags.DontSave };
            SceneManager.MoveGameObjectToScene(helper, renderer.gameObject.scene);
            filter = helper.AddComponent<MeshFilter>();
            image = helper.AddComponent<MeshRenderer>();
            image.lightProbeUsage = renderer.lightProbeUsage;
            image.reflectionProbeUsage = renderer.reflectionProbeUsage;
        }

        internal void Show(Renderer renderer, Mesh mesh, Vector3 position, Quaternion rotation)
        {
            image.transform.SetPositionAndRotation(position, rotation);
            image.transform.localScale = renderer.transform.lossyScale;
            image.gameObject.layer = renderer.gameObject.layer;
            image.renderingLayerMask = renderer.renderingLayerMask;
            image.shadowCastingMode = renderer.shadowCastingMode;
            image.receiveShadows = renderer.receiveShadows;
            image.sortingLayerID = renderer.sortingLayerID;
            image.sortingOrder = renderer.sortingOrder;
            renderer.GetSharedMaterials(materials);
            if (!SameMaterials())
            {
                image.SetSharedMaterials(materials);
                visibleMaterials.Clear();
                visibleMaterials.AddRange(materials);
            }
            if (renderer.HasPropertyBlock() || image.HasPropertyBlock())
            {
                properties ??= new MaterialPropertyBlock();
                renderer.GetPropertyBlock(properties);
                image.SetPropertyBlock(properties.isEmpty ? null : properties);
                for (int index = 0; index < materials.Count; index++)
                {
                    renderer.GetPropertyBlock(properties, index);
                    image.SetPropertyBlock(properties.isEmpty ? null : properties, index);
                }
            }
            filter.sharedMesh = mesh;
            image.enabled = true;
        }

        private bool SameMaterials()
        {
            if (materials.Count != visibleMaterials.Count) return false;
            for (int index = 0; index < materials.Count; index++)
                if (materials[index] != visibleMaterials[index]) return false;
            return true;
        }

        internal void Hide() { if (image) image.enabled = false; }
        internal void Dispose() { if (image) UnityEngine.Object.Destroy(image.gameObject); }
    }
}
