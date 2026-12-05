using System;
using System.Collections.Generic;
using Contour4.NativeRaid;
using Contour4.NativeRaid.Runtime;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SpaceJourney;

internal sealed class PortalPlayerPresentation(Scene scene, IReadOnlyList<NativeRaidPortal> portals)
{
    private const float WarmupDepth = 2f;
    private const float WarmupMargin = .35f;
    private const int MaxAvatars = 12;
    private const int MaxParts = 32;
    private const int MaxIndicesPerFrame = 24000;
    private readonly Dictionary<PlayerAvatar, AvatarVisual> avatars = new(MaxAvatars);
    private readonly List<PlayerAvatar> removed = new(MaxAvatars);
    private readonly List<AvatarVisual> drawn = new(MaxAvatars);
    private HashSet<Transform> shown = new();
    private HashSet<Transform> previous = new();

    internal void BeginFrame()
    {
        EndFrame();
        (previous, shown) = (shown, previous);
        shown.Clear();
        foreach (var (avatar, visual) in avatars)
        {
            if (CoopMotion.CanUseAvatar(avatar) && avatar.playerAvatarVisuals &&
                avatar.playerAvatarVisuals.animBotRoot == visual.Root) continue;
            visual.Dispose();
            removed.Add(avatar);
        }
        foreach (var avatar in removed) avatars.Remove(avatar);
        removed.Clear();

        int requests = 4;
        int bytes = PortalMeshReadback.MeshByteBudget;
        int indices = MaxIndicesPerFrame;
        foreach (var avatar in GameDirector.instance.PlayerList)
        {
            if (!CoopMotion.CanUseAvatar(avatar) || !avatar.playerAvatarVisuals ||
                !avatar.playerAvatarVisuals.animBotRoot || avatar.playerAvatarVisuals.isMenuAvatar)
                continue;
            NativeRaidPortal portal = NearestDoor(avatar.transform.position, out bool inOpening);
            if (portal == null) continue;
            if (!avatars.TryGetValue(avatar, out var visual))
            {
                if (avatars.Count >= MaxAvatars) continue;
                avatars.Add(avatar, visual = new AvatarVisual(avatar.playerAvatarVisuals));
            }

            if (!visual.Sample(portal, ref requests, ref bytes) || !inOpening) continue;

            // Register the body before changing any renderer so camera failure also restores it.
            drawn.Add(visual);
            if (visual.Draw(scene, portal, ref indices))
            {
                shown.Add(portal.Entrance);
                shown.Add(portal.Exit);
            }
            else
                visual.Restore();
        }
    }

    internal bool ChangedAt(Transform mouth) => shown.Contains(mouth) || previous.Contains(mouth);

    private NativeRaidPortal NearestDoor(Vector3 anchor, out bool inOpening)
    {
        NativeRaidPortal nearest = null;
        float depth = WarmupDepth;
        inOpening = false;
        foreach (var portal in portals)
        {
            if (!portal.Door || !portal.Entrance || !portal.Exit) continue;
            Vector3 point = portal.Entrance.InverseTransformPoint(anchor);
            float distance = Mathf.Abs(point.z);
            if (distance >= WarmupDepth || Mathf.Abs(point.x) >= portal.HalfWidth + WarmupMargin ||
                Mathf.Abs(point.y) >= portal.HalfHeight + WarmupMargin)
                continue;
            bool fits = Mathf.Abs(point.x) < portal.HalfWidth &&
                point.y >= -portal.HalfHeight - .12f && point.y < portal.HalfHeight;
            if (nearest != null && (fits == inOpening ? distance >= depth : inOpening)) continue;
            nearest = portal;
            depth = distance;
            inOpening = fits;
        }
        return nearest;
    }

    internal void EndFrame()
    {
        foreach (var visual in drawn) visual.Restore();
        drawn.Clear();
    }

    internal void Clear()
    {
        EndFrame();
        foreach (var visual in avatars.Values) visual.Dispose();
        avatars.Clear();
        previous.Clear();
        shown.Clear();
    }

    private sealed class AvatarVisual : IDisposable
    {
        private readonly List<Part> parts = new(MaxParts);
        internal GameObject Root { get; }

        internal AvatarVisual(PlayerAvatarVisuals visuals)
        {
            // In R.E.P.O. 0.5.4 the stock animated body is a rig of separate MeshRenderers.
            // Use the same roots as ApplyLocalVisibilityBody, keeping other tools and first-person UI out.
            Root = visuals.animBotRoot;
            var renderers = new List<MeshRenderer>(MaxParts);
            AddParts(Root.transform, renderers);
            var arm = visuals.GetComponentInChildren<PlayerAvatarRightArm>(true);
            if (arm && arm.grabberClawParent) AddParts(arm.grabberClawParent, renderers);
            if (visuals.playerCosmetics && visuals.playerCosmetics.playerCrown)
                AddParts(visuals.playerCosmetics.playerCrown.transform, renderers);
        }

        private void AddParts(Transform root, List<MeshRenderer> renderers)
        {
            root.GetComponentsInChildren(true, renderers);
            foreach (var renderer in renderers)
            {
                if (parts.Count == MaxParts) return;
                if (!renderer.isPartOfStaticBatch && renderer.TryGetComponent(out MeshFilter filter) &&
                    !parts.Exists(part => part.Filter == filter))
                    parts.Add(new Part(renderer, filter));
            }
        }

        internal bool Sample(NativeRaidPortal portal, ref int requests, ref int bytes)
        {
            bool near = false, far = false;
            Matrix4x4 worldToDoor = portal.Entrance.worldToLocalMatrix;
            foreach (var part in parts)
            {
                if (!part.Sample(worldToDoor, portal.HalfWidth, portal.HalfHeight, ref requests, ref bytes))
                    continue;
                near |= part.Bounds.min.z < 0f;
                far |= part.Bounds.max.z > 0f;
            }
            return near && far;
        }

        internal bool Draw(Scene scene, NativeRaidPortal portal, ref int indices)
        {
            Quaternion rotation = portal.Rotation;
            foreach (var part in parts)
                if (!part.Draw(scene, portal, rotation, ref indices)) return false;
            return true;
        }

        internal void Restore()
        {
            foreach (var part in parts) part.Restore();
        }

        public void Dispose()
        {
            foreach (var part in parts) part.Dispose();
        }
    }

    private sealed class Part(MeshRenderer renderer, MeshFilter filter) : IDisposable
    {
        private readonly List<Material> materials = new();
        private readonly List<Material> proxyMaterials = new();
        private MaterialPropertyBlock block;
        private Mesh original;
        private PortalMeshSlice slice;
        private PortalMeshReadback readback;
        private MeshRenderer echo;
        private MeshFilter echoFilter;
        private Vector4 plane;
        private Vector4 lastPlane;
        private bool split;
        private bool sampled;
        private bool project;
        private bool hidOriginal;
        internal MeshFilter Filter => filter;
        internal Bounds Bounds { get; private set; }

        internal bool Sample(Matrix4x4 worldToDoor, float halfWidth, float halfHeight, ref int requests, ref int bytes)
        {
            project = false;
            if (!renderer || !renderer.enabled || renderer.forceRenderingOff || !renderer.gameObject.activeInHierarchy ||
                !filter || !filter.sharedMesh) return false;
            if (filter.sharedMesh != original)
            {
                slice?.Dispose();
                readback?.Dispose();
                original = filter.sharedMesh;
                slice = null;
                readback = null;
                split = sampled = false;
            }

            Matrix4x4 localToDoor = worldToDoor * renderer.localToWorldMatrix;
            Bounds local = original.bounds;
            Vector3 extent = local.extents;
            Vector3 size = Absolute(localToDoor.MultiplyVector(Vector3.right)) * extent.x +
                Absolute(localToDoor.MultiplyVector(Vector3.up)) * extent.y +
                Absolute(localToDoor.MultiplyVector(Vector3.forward)) * extent.z;
            Bounds = new Bounds(localToDoor.MultiplyPoint3x4(local.center), size * 2f);
            plane = localToDoor.GetRow(2);
            // The body may reach across a wall beside the aperture during an animation.
            // Do not transfer those parts beyond the jamb or lintel.
            bool fits = PortalCargoPresentation.FitsPortal(Bounds, halfWidth, halfHeight);
            project = fits && Bounds.max.z > 0f;
            if (fits && Bounds.min.z < 0f && !original.isReadable && !sampled)
                PrepareReadback(ref requests, ref bytes);
            return fits;
        }

        private void PrepareReadback(ref int requests, ref int bytes)
        {
            if (readback == null && requests > 0 && PortalMeshReadback.CanStart(original))
            {
                requests--;
                readback = PortalMeshReadback.Start(original);
                sampled = readback == null;
            }
            if (readback?.Ready != true || readback.ByteCount > bytes) return;
            bytes -= readback.ByteCount;
            slice = readback.CreateSlice();
            readback.Dispose();
            readback = null;
            sampled = true;
        }

        internal bool Draw(Scene scene, NativeRaidPortal portal, Quaternion rotation, ref int indices)
        {
            if (!project) return true;
            if (Bounds.min.z >= 0f)
            {
                Show(scene, portal, rotation, original);
                renderer.forceRenderingOff = hidOriginal = true;
                return true;
            }

            if (slice == null && !sampled && original.isReadable)
            {
                sampled = true;
                slice = PortalMeshSlice.Create(original);
            }
            if (slice == null) return false;
            if (!split || (plane - lastPlane).sqrMagnitude > 1e-10f)
            {
                if (slice.Work > indices) return false;
                indices -= slice.Work;
                slice.Split(plane);
                lastPlane = plane;
                split = true;
            }
            Show(scene, portal, rotation, slice.Far);
            filter.sharedMesh = slice.Near;
            return true;
        }

        private void Show(Scene scene, NativeRaidPortal portal, Quaternion rotation, Mesh mesh)
        {
            if (!echo)
            {
                var image = new GameObject("Contour-4 portal player fragment") { hideFlags = HideFlags.HideAndDontSave };
                SceneManager.MoveGameObjectToScene(image, scene);
                echoFilter = image.AddComponent<MeshFilter>();
                echo = image.AddComponent<MeshRenderer>();
                echo.enabled = false;
            }
            Transform source = renderer.transform;
            echo.transform.SetPositionAndRotation(portal.MapPoint(source.position), rotation * source.rotation);
            echo.transform.localScale = source.lossyScale;
            echo.gameObject.layer = source.gameObject.layer;
            echo.renderingLayerMask = renderer.renderingLayerMask;
            // The local head and body can remain ShadowsOnly, including in portal cameras.
            echo.shadowCastingMode = renderer.shadowCastingMode;
            echo.receiveShadows = renderer.receiveShadows;
            echo.lightProbeUsage = renderer.lightProbeUsage;
            echo.reflectionProbeUsage = renderer.reflectionProbeUsage;
            echo.sortingLayerID = renderer.sortingLayerID;
            echo.sortingOrder = renderer.sortingOrder;
            renderer.GetSharedMaterials(materials);
            if (!SameMaterials())
            {
                echo.SetSharedMaterials(materials);
                proxyMaterials.Clear();
                proxyMaterials.AddRange(materials);
            }
            if (renderer.HasPropertyBlock() || echo.HasPropertyBlock())
            {
                block ??= new MaterialPropertyBlock();
                renderer.GetPropertyBlock(block);
                echo.SetPropertyBlock(block.isEmpty ? null : block);
                for (int index = 0; index < materials.Count; index++)
                {
                    renderer.GetPropertyBlock(block, index);
                    echo.SetPropertyBlock(block.isEmpty ? null : block, index);
                }
            }
            echoFilter.sharedMesh = mesh;
            echo.enabled = true;
        }

        private bool SameMaterials()
        {
            if (materials.Count != proxyMaterials.Count) return false;
            for (int index = 0; index < materials.Count; index++)
                if (materials[index] != proxyMaterials[index]) return false;
            return true;
        }

        internal void Restore()
        {
            if (filter && slice != null && filter.sharedMesh == slice.Near)
                filter.sharedMesh = original;
            if (renderer && hidOriginal) renderer.forceRenderingOff = false;
            hidOriginal = false;
            if (echo) echo.enabled = false;
        }

        public void Dispose()
        {
            Restore();
            slice?.Dispose();
            readback?.Dispose();
            if (echo) UnityEngine.Object.Destroy(echo.gameObject);
        }

        private static Vector3 Absolute(Vector3 value) =>
            new(Mathf.Abs(value.x), Mathf.Abs(value.y), Mathf.Abs(value.z));
    }
}
