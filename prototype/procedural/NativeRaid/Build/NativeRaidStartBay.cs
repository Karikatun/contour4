using System;
using System.Linq;
using Contour4.NativeRaid.Runtime;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace Contour4.NativeRaid;

internal sealed class NativeRaidStartBay : MonoBehaviour
{
    private const string TruckSupportPath = "Truck Run/Mesh/GameObject/Cube (5)";
    private const string ExtractionRampPath = "Scale/Platform/Extraction point/Colliders/Ramp";
    private const float BayDepth = 10f, WallThickness = .24f;
    private const float TruckOpening = 4.65f, TruckHeadroom = 4.55f;
    private static readonly AccessTools.FieldRef<ExtractionPoint, Transform> SurplusSpawn =
        AccessTools.FieldRefAccess<ExtractionPoint, Transform>("surplusSpawnTransform");
    private static class StockProfileFields
    {
        internal static readonly AccessTools.FieldRef<ExtractionPoint, Transform> Ramp =
            AccessTools.FieldRefAccess<ExtractionPoint, Transform>("ramp");
    }
    private Material floor, structure, serviceFittings, threshold, equipment, accent, lens;
    private readonly RaidInteriorDetails interiorDetails = new();
    private NativeRaidApronContact apronContact;

    internal static bool References(PrefabRef reference, string name) =>
        name == NativeRaidLevel.StarterName && reference?.PrefabName == name;

    internal static bool MatchesPrefab(GameObject asset, string name) =>
        asset && asset.name == name && MatchesProfile(asset.transform, name, true);

    private static bool MatchesProfile(Transform root, string name, bool prefab = false)
    {
        if (name != NativeRaidLevel.StarterName || !root.GetComponent<StartRoom>()) return false;
        var floor = root.Find("Floors");
        var extractions = root.GetComponentsInChildren<ExtractionPoint>(true);
        if (!floor || extractions.Length != 1)
            return false;
        var extraction = extractions[0];
        Transform surplus = SurplusSpawn(extraction);
        Transform ramp = StockProfileFields.Ramp(extraction);
        var rampMesh = ramp ? ramp.Find("Ramp Mesh") : null;
        var rampCapsule = ramp ? ramp.Find("Capsule") : null;
        var rampCollider = rampMesh ? rampMesh.GetComponent<Collider>() : null;
        if (!surplus || !ramp || ramp != extraction.transform.Find(ExtractionRampPath) ||
            !HasShape(rampCollider) || (prefab && rampCollider.isTrigger) ||
            !rampCapsule || !ValidCapsule(rampCapsule.GetComponent<CapsuleCollider>()) ||
            !HasTruckSupport(root))
            return false;
        Vector3 expectedSurplus = new(-5f, 7.03f, -7.5f);
        Vector3 expectedRamp = new(-4.9702f, .059f, -6.114f);
        if (!Near(root.InverseTransformPoint(surplus.position), expectedSurplus) ||
            (prefab && !Near(root.InverseTransformPoint(ramp.position), expectedRamp)))
            return false;
        // The stock extraction animates the ramp and controls its collision state.
        // The profile only compares the authored ramp pose on the source prefab.

        var tiles = floor.GetComponentsInChildren<BoxCollider>(true);
        if (tiles.Length != 6) return false;
        var actual = new (Vector3 Center, Vector3 Size)[tiles.Length];
        for (int i = 0; i < tiles.Length; i++)
            if (!TryFloorTile(root, tiles[i], out actual[i])) return false;
        (float X, float Z, float Span)[] expected = new[] { (-5f, -2.5f, 5f), (0f, -2.5f, 5f), (5f, -2.5f, 5f),
                (-5f, -7.5f, 5f), (0f, -7.5f, 5f), (5f, -7.5f, 5f) };
        return expected.All(tile => actual.Any(item => Near(item.Center, new Vector3(tile.X, -.05f, tile.Z)) &&
            Near(item.Size, new Vector3(tile.Span, .10f, tile.Span))));
    }

    private static bool TryFloorTile(Transform root, BoxCollider tile, out (Vector3 Center, Vector3 Size) shape)
    {
        shape = default;
        if (!StaticSupport(root, tile)) return false;
        var relative = root.worldToLocalMatrix * tile.transform.localToWorldMatrix;
        Vector3 x = relative.MultiplyVector(Vector3.right * tile.size.x);
        Vector3 y = relative.MultiplyVector(Vector3.up * tile.size.y);
        Vector3 z = relative.MultiplyVector(Vector3.forward * tile.size.z);
        // A square cell can rotate by a quarter turn. Its three physical axes
        // still need to align with the measured horizontal tile and vertical thickness.
        const float tolerance = .001f;
        if (Mathf.Abs(x.y) >= tolerance || Mathf.Abs(z.y) >= tolerance ||
            Mathf.Abs(y.x) >= tolerance || Mathf.Abs(y.z) >= tolerance)
            return false;
        bool aligned = Mathf.Abs(x.z) < tolerance && Mathf.Abs(z.x) < tolerance;
        bool turned = Mathf.Abs(x.x) < tolerance && Mathf.Abs(z.z) < tolerance;
        if (!aligned && !turned) return false;
        shape = (relative.MultiplyPoint3x4(tile.center),
            new Vector3(Mathf.Abs(x.x) + Mathf.Abs(z.x), Mathf.Abs(y.y), Mathf.Abs(x.z) + Mathf.Abs(z.z)));
        return true;
    }

    private static bool HasTruckSupport(Transform root)
    {
        var support = root.Find(TruckSupportPath);
        if (!support) return false;
        foreach (var collider in support.GetComponents<Collider>())
        {
            if (!StaticSupport(root, collider)) continue;
            var shape = collider is BoxCollider box ? new Bounds(box.center, box.size) :
                ((MeshCollider)collider).sharedMesh.bounds;
            var relative = root.worldToLocalMatrix * support.localToWorldMatrix;
            Vector3 center = relative.MultiplyPoint3x4(shape.center);
            Vector3 spanX = relative.MultiplyVector(Vector3.right * shape.extents.x);
            Vector3 spanY = relative.MultiplyVector(Vector3.up * shape.extents.y);
            Vector3 spanZ = relative.MultiplyVector(Vector3.forward * shape.extents.z);
            float x = Mathf.Abs(spanX.x) + Mathf.Abs(spanY.x) + Mathf.Abs(spanZ.x);
            float z = Mathf.Abs(spanX.z) + Mathf.Abs(spanY.z) + Mathf.Abs(spanZ.z);
            // The native truck ramp reaches the apron near z=-6.27 m.
            if (center.x - x <= -.65f && center.x + x >= .65f &&
                center.z - z < -6.7f && center.z + z > -6.6f &&
                center.y > -.3f && center.y < 1.5f)
                return true;
        }
        return false;
    }

    private static bool StaticSupport(Transform root, Collider collider)
    {
        if (!HasShape(collider) || collider.isTrigger || !collider.enabled || collider.gameObject.layer != 0) return false;
        for (Transform node = collider.transform; node; node = node.parent)
        {
            if (!node.gameObject.activeSelf) return false;
            if (node == root) return true;
        }
        return false;
    }

    private static bool HasShape(Collider collider) =>
        collider && (collider switch
        {
            BoxCollider box => PositiveExtent(box.size),
            MeshCollider mesh => HasMeshSurface(mesh.sharedMesh),
            _ => false
        });

    private static bool ValidCapsule(CapsuleCollider capsule) =>
        capsule && capsule.radius > 0f && float.IsFinite(capsule.radius) &&
        capsule.height > 0f && float.IsFinite(capsule.height);

    private static bool PositiveExtent(Vector3 size) =>
        size.x > 0f && size.y > 0f && size.z > 0f &&
        float.IsFinite(size.x) && float.IsFinite(size.y) && float.IsFinite(size.z);

    private static bool HasMeshSurface(Mesh mesh)
    {
        if (!mesh || mesh.vertexCount < 3) return false;
        Vector3 size = mesh.bounds.size;
        return float.IsFinite(size.x) && float.IsFinite(size.y) && float.IsFinite(size.z) &&
            size.x >= 0f && size.y >= 0f && size.z >= 0f &&
            (size.x * size.y > 0f || size.x * size.z > 0f || size.y * size.z > 0f);
    }

    private static bool Near(Vector3 a, Vector3 b) => (a - b).sqrMagnitude < .0004f;

    internal static void Install(LevelGenerator generator, RaidPlan.End entrance, int seed)
    {
        var starter = generator.LevelParent.GetComponentsInChildren<StartRoom>().Single();
        var root = starter.transform;
        if (root.GetComponentInChildren<NativeRaidStartBay>()) return;
        const string cloneSuffix = "(Clone)";
        string prefabName = root.name.EndsWith(cloneSuffix, StringComparison.Ordinal)
            ? root.name.Substring(0, root.name.Length - cloneSuffix.Length) : root.name;
        NativeRaidFeature.VerifySpawnedStarter(generator, prefabName);
        if (!MatchesProfile(root, prefabName))
            throw new InvalidOperationException($"Invalid truck apron: {prefabName}.");
        Vector3 sill = root.InverseTransformPoint(entrance.Sill);
        if (sill.sqrMagnitude > .01f || Vector3.Dot(root.forward, -entrance.Outward) < .999f)
            throw new InvalidOperationException("The launch bay does not align with the native truck floor.");

        InstallShell(root, seed, entrance.Dock.Opening.X, entrance.Dock.Opening.Y);
    }

    internal static void InstallFixed(LevelGenerator generator, Vector2 opening)
    {
        var starter = generator.LevelParent.GetComponentsInChildren<StartRoom>().Single();
        if (!starter.GetComponentInChildren<NativeRaidStartBay>()) InstallShell(starter.transform, 0, opening.x, opening.y);
    }

    private static void InstallShell(Transform root, int seed, float width, float height)
    {
        bool serviceBay = (seed & 1) != 0;
        string id = serviceBay ? "service-garage" : "pressure-dock";
        var bay = RaidAssembly.Child(root, "Contour-4 start " + id).gameObject.AddComponent<NativeRaidStartBay>();
        bay.Build(serviceBay, width, height, new Vector3(-5f, 3.9f, -7.5f));
        Physics.SyncTransforms();
        Debug.Log($"[Contour4 Start] seed={seed}, starter={NativeRaidLevel.StarterName}, bay={id}, apron=15x10m, door={width:F2}x{height:F2}m.");
    }

    private void LateUpdate()
    {
        var controller = PlayerController.instance;
        var body = controller ? controller.rb : null;
        bool trace = NativeRaidFeature.MapDiagnostics != null && body && !body.isKinematic &&
            GameDirector.instance && GameDirector.instance.currentState == GameDirector.gameState.Main &&
            SemiFunc.LevelGenDone() && body.gameObject.scene == gameObject.scene &&
            NativeRaidApronContact.InApron(transform.parent, body.position);
        if (trace && (!apronContact || apronContact.Controller != controller || apronContact.gameObject != body.gameObject))
        {
            if (apronContact) apronContact.Unbind(this);
            if (!body.TryGetComponent(out apronContact))
                apronContact = body.gameObject.AddComponent<NativeRaidApronContact>();
            apronContact.Bind(this, controller);
        }
        else if (!trace && apronContact)
        {
            apronContact.Unbind(this);
            apronContact = null;
        }
        if (trace && apronContact) apronContact.Sample();
    }

    private void OnDisable()
    {
        if (apronContact) apronContact.Unbind(this);
        apronContact = null;
    }

    private void Build(bool serviceBay, float entranceWidth, float entranceHeight, Vector3 inset)
    {
        var shader = Shader.Find("Standard");
        if (!shader) throw new InvalidOperationException("The launch bay requires Unity's Standard shader.");
        floor = RoomFinish.CreateFloor(shader);
        structure = RoomFinish.CreateWall(shader);
        serviceFittings = Paint(shader, new Color(.37f, .43f, .47f));
        // The native ramp reaches the apron around z = -6.27. The visual-only
        // plate meets its toe and sits beneath the existing lane markings.
        threshold = Paint(shader, new Color(.19f, .23f, .26f));
        threshold.SetFloat("_Glossiness", RoomFinish.Glossiness);
        equipment = Paint(shader, new Color(.13f, .17f, .19f));
        var tint = serviceBay ? new Color(.84f, .49f, .15f) : new Color(.26f, .70f, .77f);
        accent = Paint(shader, tint);
        accent.EnableKeyword("_EMISSION");
        accent.SetColor("_EmissionColor", tint * .6f);
        var lensColor = new Color(.78f, .85f, .87f);
        lens = Paint(shader, lensColor);
        lens.EnableKeyword("_EMISSION");
        lens.SetColor("_EmissionColor", lensColor * .82f);

        float height = serviceBay ? 5.35f : 4.8f;
        float left = -7.5f;
        float right = 7.5f;
        float rightWall = WallThickness;
        Box("Apron surface", floor, (left + right) / 2, -.038f, -BayDepth / 2,
            right - left, .1f, BayDepth, solid: false);
        Box("Truck ramp toe plate", threshold, -.052f, .0115f, -6.03f,
            TruckOpening, .002f, .74f, solid: false);
        foreach (var (name, volume, fitting) in RaidStartOverhead.Blocks(serviceBay, inset,
            left, right, BayDepth, height, WallThickness, -5.2f, 5.2f))
            Box(name, fitting ? equipment : serviceFittings, volume.center.x, volume.center.y, volume.center.z,
                volume.size.x, volume.size.y, volume.size.z);
        // A 4 m open throat clears the moving tube and surplus outlet.
        foreach (float side in new[] { -1f, 1f })
        {
            Box("Chute collar", serviceFittings, inset.x + side * 2.25f, inset.y, inset.z, .5f, .12f, 5f);
            Box("Chute collar", serviceFittings, inset.x, inset.y, inset.z + side * 2.25f, 4f, .12f, .5f);
        }
        Box("Outer wall", structure, left + WallThickness / 2, height / 2, -BayDepth / 2,
            WallThickness, height, BayDepth);
        Box("Outer wall", structure, right - rightWall / 2, height / 2, -BayDepth / 2,
            rightWall, height, BayDepth);
        AddMapWall("Apron left map wall", new Vector3(left + WallThickness / 2, 0, -BayDepth), Vector3.forward, BayDepth);
        AddMapWall("Apron right map wall", new Vector3(right - rightWall / 2, 0, -BayDepth), Vector3.forward, BayDepth);
        foreach (float side in new[] { -1f, 1f })
        {
            Box("Lane edge", accent, side * 2.04f, .015f, -4f, .06f, .004f, 7f, solid: false);
        }
        EndWall("Station threshold", left, right, entranceWidth, entranceHeight, height, -WallThickness / 2);
        EndWall("Truck threshold", left, right, TruckOpening, TruckHeadroom, height, -BayDepth + WallThickness / 2);

        if (serviceBay)
        {
            Box("Service counter", equipment, 6.55f, .5f, -5.65f, 1.45f, 1f, 3.8f);
            Box("Equipment backboard", serviceFittings, 7.18f, 1.75f, -5.65f, .28f, 1.5f, 3.8f);
            Box("Tool drawers", serviceFittings, 6.55f, 1.3f, -6.65f, .67f, .6f, 1.3f);
        }
        else
        {
            Box("Pressure control", equipment, 6.72f, 1.12f, -5.75f, 1.15f, 2.24f, 1.85f);
            Box("Pressure control display", accent, 6.12f, 1.67f, -5.75f, .06f, .32f, 1.20f, solid: false);
        }

        interiorDetails.StartBay(transform, serviceBay, left + WallThickness, right - rightWall, height,
            new Vector2(entranceWidth, entranceHeight), new Vector2(TruckOpening, TruckHeadroom), BayDepth, WallThickness);
        var fixtures = RaidAssembly.Child(transform, "Ceiling luminaires");
        float intensity = serviceBay ? 1.16f : 1.03f;
        CeilingLight(fixtures, "Station approach left", -3.25f, height, -2.35f, intensity);
        CeilingLight(fixtures, "Station approach right", 3.25f, height, -2.35f, intensity);
        float quotaSide = inset.x + RaidStartOverhead.NativeTileSpan / 2 + 1.30f;
        CeilingLight(fixtures, "Truck approach left", quotaSide, height, -7.55f, intensity);
        CeilingLight(fixtures, "Truck approach right", 3.25f, height, -7.55f, intensity);
        interiorDetails.StartFixtureFinishes(fixtures);
    }

    private void EndWall(string name, float left, float right, float width, float openingHeight, float height, float z)
    {
        float edge = width / 2;
        Box(name + " jamb", structure, (left - edge) / 2, height / 2, z, -edge - left, height, WallThickness);
        Box(name + " jamb", structure, (right + edge) / 2, height / 2, z, right - edge, height, WallThickness);
        AddMapWall(name + " left map wall", new Vector3(left, 0, z), Vector3.right, -edge - left);
        AddMapWall(name + " right map wall", new Vector3(edge, 0, z), Vector3.right, right - edge);
        foreach (float side in new[] { -1f, 1f })
        {
            Box(name + " signal", accent, side * (edge + .14f), 2.08f, z + .13f,
                .12f, 1.4f, .028f, solid: false);
        }
        float header = height - openingHeight;
        Box(name + " header", equipment, 0, openingHeight + header / 2, z, width, header, WallThickness);
    }

    private void AddMapWall(string name, Vector3 start, Vector3 along, float length)
    {
        var marker = RaidAssembly.Child(transform, name);
        marker.SetLocalPositionAndRotation(start, Quaternion.LookRotation(Vector3.Cross(along, Vector3.up), Vector3.up));
        // Like the stock wall marker, the 5 m glyph extends from its origin along local X.
        marker.localScale = new Vector3(length / LevelGenerator.TileSize, 1f, 1f);
        marker.gameObject.AddComponent<DirtFinderMapWall>().Type = DirtFinderMapWall.WallType.Wall_1x1;
    }

    private MeshRenderer Box(string name, Material material, float x, float y, float z,
        float width, float height, float depth, bool solid = true, Transform parent = null)
    {
        var part = GameObject.CreatePrimitive(PrimitiveType.Cube);
        part.name = name;
        part.layer = LayerMask.NameToLayer("Default");
        part.transform.SetParent(parent ?? transform, false);
        part.transform.localPosition = new Vector3(x, y, z);
        part.transform.localScale = new Vector3(width, height, depth);
        var renderer = part.GetComponent<MeshRenderer>();
        renderer.sharedMaterial = material;
        if (!solid)
        {
            var collider = part.GetComponent<BoxCollider>();
            collider.enabled = false;
            if (Application.isPlaying) Destroy(collider);
            else DestroyImmediate(collider);
        }
        return renderer;
    }

    private void CeilingLight(Transform group, string name, float x, float ceiling, float z, float intensity)
    {
        var fixture = RaidAssembly.Child(group, name);
        fixture.localPosition = new Vector3(x, ceiling, z);
        Box("Housing", equipment, 0, -.05f, 0, 1.8f, .1f, .29f, solid: false, parent: fixture)
            .shadowCastingMode = ShadowCastingMode.Off;
        Box("Lens", lens, 0, -.11f, 0, 1.68f, .02f, .2f, solid: false, parent: fixture)
            .shadowCastingMode = ShadowCastingMode.Off;

        var emitter = RaidAssembly.Child(fixture, "Diffuse downlight");
        emitter.SetLocalPositionAndRotation(Vector3.down * .15f, Quaternion.Euler(90f, 0, 0));
        var light = emitter.gameObject.AddComponent<Light>();
        light.type = LightType.Spot;
        light.color = new Color(.87f, .94f, 1f);
        light.range = ceiling + 3.35f;
        light.intensity = intensity;
        light.spotAngle = 124f;
        light.innerSpotAngle = 44f;
        light.shadows = LightShadows.Soft;
        light.shadowStrength = .75f;
        light.shadowResolution = LightShadowResolution.Low;
        light.renderMode = LightRenderMode.ForcePixel;
    }

    private static Material Paint(Shader shader, Color color) => new(shader) { color = color };

    private void OnDestroy()
    {
        interiorDetails.Release();
        foreach (Material material in new[] { floor, structure, serviceFittings, threshold, equipment, accent, lens })
        {
            if (Application.isPlaying) Destroy(material);
            else DestroyImmediate(material);
        }
    }
}
