using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Contour4.NativeRaid.Runtime;
using Contour4.Procedural.Catalog;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace SpaceJourney
{
    internal sealed class L03RoomPack : IDisposable
    {
        private const string ModuleId = PortalPrototypeLab.Id;
        internal const string FileName = "contour4-l03.roompack";
        private const string ChamberLight = "chamber-violet-light";
        private const int MiB = 1024 * 1024;
        private const int VertexStride = 8 * sizeof(float);
        private const int MeshLimit = 64 * MiB;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private readonly List<Object> assets = new List<Object>();
        private GameObject template;
        internal RaidRoomPrefabs.PreparedModule Module { get; private set; }

        internal static L03RoomPack TryLoad(string path, GrayModule module, Action<string> reportError)
        {
            if (!File.Exists(path)) return null;

            L03RoomPack pack = null;
            try
            {
                var data = Read(path, module);
                pack = new L03RoomPack();
                pack.Build(data, module);
                return pack;
            }
            catch (Exception error)
            {
                pack?.Abort();
                if (InvalidSource(error))
                {
                    reportError($"Contour-4 {ModuleId}: {FileName} is unusable; room disabled. {error.Message}");
                    return null;
                }
                throw;
            }
        }

        internal static bool InvalidSource(Exception error) =>
            error is IOException || error is InvalidDataException || error is UnauthorizedAccessException ||
            error is JsonException || error is ArgumentException || error is InvalidOperationException ||
            error is FormatException || error is OverflowException || error is UnityException;

        private static Payload Read(string path, GrayModule module)
        {
            using var file = File.OpenRead(path);
            Check(file.Length > 0 && file.Length <= 64 * MiB, "Archive size out of range.");
            using var archive = new ZipArchive(file, ZipArchiveMode.Read);
            Check(archive.Entries.Count <= 68, "Too many archive entries.");
            var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
            long total = 0;
            foreach (var entry in archive.Entries)
            {
                Check(entry.Length > 0 && entry.Length <= MeshLimit && (total += entry.Length) <= 128 * MiB,
                    "Archive entry size out of range.");
                Check(entries.TryAdd(entry.FullName, entry), $"Duplicate asset {entry.FullName}.");
            }

            var serializer = JsonSerializer.Create(new JsonSerializerSettings { MetadataPropertyHandling = MetadataPropertyHandling.Ignore });
            var manifest = Parse(ReadText(Take("room.json"), 4 * MiB)).ToObject<Manifest>(serializer);
            Check(manifest != null && manifest.schemaVersion == 1 && manifest.moduleId == ModuleId,
                "Wrong manifest version or module identity.");
            Check(manifest.nodes != null && manifest.nodes.Length is > 0 and <= 8192 &&
                manifest.meshes != null && manifest.meshes.Length is > 0 and <= 1024 &&
                manifest.materials != null && manifest.materials.Length is > 0 and <= 256 &&
                manifest.textures != null && manifest.textures.Length <= 64, "Asset inventory out of range.");
            Check(manifest.meshDataSize is > 0 and <= MeshLimit && BitConverter.IsLittleEndian, "Invalid mesh buffer size or byte order.");

            var textureEntries = new ZipArchiveEntry[manifest.textures.Length];
            long pixels = 0;
            for (int i = 0; i < manifest.textures.Length; i++)
            {
                var texture = manifest.textures[i];
                Check(texture != null && Name(texture.name) && texture.guid != null && texture.guid.Length == 32 &&
                    texture.guid.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f') &&
                    texture.width is > 0 and <= 4096 && texture.height is > 0 and <= 4096 &&
                    (pixels += (long)texture.width * texture.height) <= 32 * MiB &&
                    Enum.IsDefined(typeof(FilterMode), texture.filterMode) && texture.anisoLevel is >= 0 and <= 16 &&
                    Finite(texture.mipMapBias) && Enum.IsDefined(typeof(TextureWrapMode), texture.wrapU) &&
                    Enum.IsDefined(typeof(TextureWrapMode), texture.wrapV) && Enum.IsDefined(typeof(TextureWrapMode), texture.wrapW),
                    "Invalid texture descriptor.");
                textureEntries[i] = Take($"textures/{texture.guid}.png");
            }
            var meshEntry = Take("meshes.bin");
            Check(meshEntry.Length == manifest.meshDataSize, "Mesh buffer size differs from the manifest.");
            var catalog = ReadText(Take("catalog.json"), 2 * MiB);
            var loot = ReadText(Take("loot.json"), 2 * MiB);
            Check(entries.Count == 0, "Unexpected archive entries.");
            ValidateMetadata(catalog, loot);
            ValidateScene(manifest, module);

            var meshes = ReadBytes(meshEntry, MeshLimit);
            ValidateMeshes(manifest, meshes);
            var pngs = new byte[textureEntries.Length][];
            for (int i = 0; i < textureEntries.Length; i++)
            {
                var png = ReadBytes(textureEntries[i], 16 * MiB);
                var texture = manifest.textures[i];
                Check(png.Length >= 33 && BinaryPrimitives.ReadUInt64BigEndian(png) == 0x89504E470D0A1A0A &&
                    BinaryPrimitives.ReadUInt64BigEndian(png.AsSpan(8)) == 0x0000000D49484452 &&
                    BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16)) == texture.width &&
                    BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20)) == texture.height,
                    $"Unexpected PNG dimensions for {texture.name}.");
                pngs[i] = png;
            }
            return new Payload(manifest, meshes, pngs, catalog, loot);

            ZipArchiveEntry Take(string entryName)
            {
                Check(entries.Remove(entryName, out var entry), $"Missing asset {entryName}.");
                return entry;
            }
        }

        internal static void ValidateMetadata(string catalog, string loot)
        {
            var catalogDescriptor = Parse(catalog);
            var lootDescriptor = Parse(loot);
            var version = catalogDescriptor["schemaVersion"];
            var catalogId = catalogDescriptor["id"];
            var lootId = lootDescriptor["moduleId"];
            Check(version?.Type == JTokenType.Integer && (int)version == 1 &&
                catalogId?.Type == JTokenType.String && (string)catalogId == ModuleId &&
                lootId?.Type == JTokenType.String && (string)lootId == ModuleId, "Wrong prepared sidecar identity.");
            foreach (string frames in new[] { "floors", "docks", "haulRoutes" })
                Check(MetadataEntries(catalogDescriptor[frames]), $"Invalid catalog {frames} entries.");
            Check(MetadataEntries(lootDescriptor["sites"]), "Invalid loot sites.");
        }

        internal static void ValidateChamberLight(GameObject source)
        {
            var child = source.transform.Find(ChamberLight);
            Check(child && child.gameObject.activeSelf && child.TryGetComponent<Light>(out var light) && light.enabled,
                "Missing or disabled chamber light.");
        }

        private static void ValidateScene(Manifest manifest, GrayModule module)
        {
            var depths = new int[manifest.nodes.Length];
            var active = new bool[manifest.nodes.Length];
            var parts = new Dictionary<string, Node>(StringComparer.Ordinal);
            int chamberLights = 0;
            for (int i = 0; i < manifest.nodes.Length; i++)
            {
                var node = manifest.nodes[i];
                Check(node != null && Name(node.name) && node.layer is >= 0 and <= 31 && Name(node.tag) &&
                    Vector(node.position, 3) && Vector(node.rotation, 4) && Vector(node.scale, 3) &&
                    Math.Abs(node.rotation.Sum(value => value * value) - 1f) < .01f &&
                    node.scale.All(value => value != 0) && node.mesh >= -1 && node.mesh < manifest.meshes.Length,
                    $"Invalid transform or mesh reference at node {i}.");
                if (i == 0)
                    Check(node.parent == -1 && node.name == ModuleId && node.active && node.scale.All(value => value == 1),
                        "Invalid room root.");
                else
                {
                    Check(node.parent >= 0 && node.parent < i, $"Invalid parent at node {i}.");
                    depths[i] = depths[node.parent] + 1;
                    Check(depths[i] <= 64, "Room hierarchy is too deep.");
                }
                active[i] = node.active && (i == 0 || active[node.parent]);

                var renderer = node.renderer;
                if (renderer != null)
                    Check(node.mesh >= 0 && renderer.materials != null && renderer.materials.Length is > 0 and <= 32 &&
                        renderer.materials.All(index => index >= -1 && index < manifest.materials.Length) &&
                        Enum.IsDefined(typeof(ShadowCastingMode), renderer.shadowCastingMode) &&
                        Enum.IsDefined(typeof(MotionVectorGenerationMode), renderer.motionVectorGenerationMode) &&
                        Enum.IsDefined(typeof(LightProbeUsage), renderer.lightProbeUsage) &&
                        Enum.IsDefined(typeof(ReflectionProbeUsage), renderer.reflectionProbeUsage), $"Invalid renderer at node {i}.");
                var collider = node.collider;
                if (collider != null)
                    Check(active[i] && collider.enabled && !collider.isTrigger && parts.TryAdd(node.name, node) &&
                        collider.mesh >= 0 && collider.mesh < manifest.meshes.Length &&
                        (collider.cookingOptions & ~(int)(MeshColliderCookingOptions.CookForFasterSimulation |
                            MeshColliderCookingOptions.EnableMeshCleaning | MeshColliderCookingOptions.WeldColocatedVertices |
                            MeshColliderCookingOptions.UseFastMidphase)) == 0 && Mask(collider.includeLayers) && Mask(collider.excludeLayers),
                        $"Invalid collider at node {i}.");
                var light = node.light;
                if (node.parent == 0 && node.name == ChamberLight)
                {
                    chamberLights++;
                    Check(active[i] && light != null && light.enabled, "Missing or disabled chamber light.");
                }
                if (light != null)
                    Check(Enum.IsDefined(typeof(LightType), light.type) && Enum.IsDefined(typeof(LightShadows), light.shadows) &&
                        Enum.IsDefined(typeof(LightShadowResolution), light.shadowResolution) &&
                        Enum.IsDefined(typeof(LightRenderMode), light.renderMode) && Vector(light.color, 4) && Mask(light.cullingMask) &&
                        Finite(light.intensity) && Finite(light.range) && Finite(light.spotAngle) && Finite(light.innerSpotAngle) &&
                        Finite(light.shadowStrength) && Finite(light.shadowBias) && Finite(light.shadowNormalBias) &&
                        Finite(light.shadowNearPlane) && Finite(light.bounceIntensity) && Finite(light.colorTemperature),
                        $"Invalid light at node {i}.");
            }
            Check(chamberLights == 1, "Missing or duplicate chamber light.");

            Check(parts.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(module.Geometry
                .Where(block => block.Role != BlockRole.Free).Select(block => block.Id)), "Collision inventory differs from the catalog.");
            var door = parts[PortalPrototypeLab.DoorCollider];
            var pivot = manifest.nodes[door.parent];
            Check(door.collider.convex && pivot.parent > 0 && pivot.name == PortalPrototypeLab.DoorCollider + " pivot" &&
                manifest.nodes[pivot.parent].name == "Mechanisms" && manifest.nodes[pivot.parent].parent == 0 &&
                parts[PortalPrototypeLab.ButtonCollider].collider.convex,
                "Invalid chamber door or separate button collider.");
            foreach (string locker in PortalPrototypeLab.LockerNames)
            {
                string prefix = "L03_Collider_Locker" + locker;
                var leaf = parts[prefix + "_Door"];
                var pull = parts[prefix + "_Pull"];
                var hinge = manifest.nodes[leaf.parent];
                Check(leaf.collider.convex && pull.collider.convex && pull.parent == leaf.parent &&
                    hinge.parent > 0 && hinge.name == prefix + "_Door pivot" &&
                    manifest.nodes[hinge.parent].name == "Mechanisms" && manifest.nodes[hinge.parent].parent == 0,
                    $"Invalid cabinet mechanism for {locker}.");
            }

            foreach (var material in manifest.materials)
                Check(material != null && Name(material.name) && material.shader == "Standard" &&
                    material.keywords != null && material.keywords.Length <= 32 && material.keywords.All(Name) &&
                    Slots(material.tags, Name) && Slots(material.floats, Finite) && Slots(material.ints, _ => true) &&
                    Slots(material.colors, value => Vector(value, 4)) && Slots(material.textures, texture =>
                        texture != null && texture.index >= -1 && texture.index < manifest.textures.Length &&
                        Vector(texture.scale, 2) && Vector(texture.offset, 2)), "Invalid Standard material descriptor.");
        }

        private static void ValidateMeshes(Manifest manifest, byte[] data)
        {
            var ranges = new List<(int Start, int End)>();
            foreach (var mesh in manifest.meshes)
            {
                Check(mesh != null && Name(mesh.name) && mesh.vertexCount is > 0 and <= 1000000 &&
                    mesh.indexCount is > 0 and <= 3000000 && mesh.indexFormat is 0 or 1 &&
                    Vector(mesh.center, 3) && Extents(mesh.extents) && mesh.subMeshes != null &&
                    mesh.subMeshes.Length is > 0 and <= 32, "Invalid mesh descriptor.");
                int indexStride = mesh.indexFormat == 0 ? 2 : 4;
                var vertices = Span(mesh.vertexOffset, mesh.vertexCount * VertexStride);
                var indices = Span(mesh.indexOffset, mesh.indexCount * indexStride);
                foreach (float component in MemoryMarshal.Cast<byte, float>(vertices))
                    if (!Finite(component)) throw new InvalidDataException($"Invalid vertex data in {mesh.name}.");

                int last = 0;
                foreach (var sub in mesh.subMeshes)
                {
                    Check(sub != null && sub.indexStart >= last && sub.indexCount > 0 &&
                        (long)sub.indexStart + sub.indexCount <= mesh.indexCount &&
                        sub.firstVertex >= 0 && sub.vertexCount > 0 && (long)sub.firstVertex + sub.vertexCount <= mesh.vertexCount &&
                        Vector(sub.center, 3) && Extents(sub.extents) && Topology(sub.topology, sub.indexCount),
                        $"Invalid submesh descriptor in {mesh.name}.");
                    last = sub.indexStart + sub.indexCount;
                    for (int i = sub.indexStart; i < last; i++)
                    {
                        var index = indices.Slice(i * indexStride, indexStride);
                        long absolute = (indexStride == 2 ? BinaryPrimitives.ReadUInt16LittleEndian(index) :
                            BinaryPrimitives.ReadUInt32LittleEndian(index)) + (long)sub.baseVertex;
                        if (absolute < sub.firstVertex || absolute >= sub.firstVertex + sub.vertexCount)
                            throw new InvalidDataException($"Index outside the vertex range of {mesh.name}.");
                    }
                }
            }
            int end = 0;
            foreach (var range in ranges.OrderBy(range => range.Start))
            {
                Check(range.Start == end, "Mesh regions overlap or leave a gap.");
                end = range.End;
            }
            Check(end == data.Length, "Trailing mesh data.");

            ReadOnlySpan<byte> Span(int offset, int length)
            {
                Check(offset >= 0 && (long)offset + length <= data.Length, "Mesh region outside its buffer.");
                ranges.Add((offset, offset + length));
                return data.AsSpan(offset, length);
            }
        }

        private static bool Topology(int value, int count) => (MeshTopology)value switch
        {
            MeshTopology.Triangles => count % 3 == 0,
            MeshTopology.Quads => count % 4 == 0,
            MeshTopology.Lines => count % 2 == 0,
            MeshTopology.LineStrip => count >= 2,
            MeshTopology.Points => true,
            _ => false
        };

        private static bool Name(string value) => !string.IsNullOrEmpty(value) && value.Length <= 512 && !value.Any(char.IsControl);
        private static bool Finite(float value) => value >= -1000000f && value <= 1000000f;
        private static bool Mask(long value) => value >= int.MinValue && value <= uint.MaxValue;
        private static bool Vector(float[] value, int size) => value != null && value.Length == size && value.All(Finite);
        private static bool Extents(float[] value) => Vector(value, 3) && value.All(component => component >= 0);
        private static bool Slots<T>(Dictionary<string, T> values, Func<T, bool> valid) =>
            values != null && values.Count <= 64 && values.All(pair => Name(pair.Key) && valid(pair.Value));
        private static bool MetadataEntries(JToken token) => token is JArray entries && entries.Count <= 1024 &&
            entries.All(entry => entry is JObject && entry["id"]?.Type == JTokenType.String && Name((string)entry["id"]));

        private static void Check(bool valid, string message)
        {
            if (!valid) throw new InvalidDataException(message);
        }

        private static JObject Parse(string text)
        {
            using var reader = new JsonTextReader(new StringReader(text)) { MaxDepth = 24, DateParseHandling = DateParseHandling.None };
            var result = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            Check(!reader.Read(), "Trailing JSON data.");
            foreach (var obj in result.DescendantsAndSelf().OfType<JObject>())
                Check(obj.Properties().Select(prop => prop.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == obj.Count,
                    "Case-insensitive duplicate JSON fields.");
            return result;
        }

        private static string ReadText(ZipArchiveEntry entry, int max)
        {
            var bytes = ReadBytes(entry, max);
            int start = bytes.Length >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf ? 3 : 0;
            return Utf8.GetString(bytes, start, bytes.Length - start);
        }

        private static byte[] ReadBytes(ZipArchiveEntry entry, int max)
        {
            Check(entry.Length <= max, $"Asset {entry.FullName} exceeds its size limit.");
            var result = new byte[(int)entry.Length];
            using var stream = entry.Open();
            int offset = 0;
            while (offset < result.Length)
            {
                int read = stream.Read(result, offset, result.Length - offset);
                Check(read > 0, $"Truncated asset {entry.FullName}.");
                offset += read;
            }
            Check(stream.ReadByte() == -1, $"Asset {entry.FullName} exceeds its declared size.");
            return result;
        }

        private void Build(Payload data, GrayModule module)
        {
            var shader = Shader.Find("Standard");
            if (!shader) throw new InvalidOperationException("Built-in Standard shader unavailable.");

            var textures = new Texture2D[data.Manifest.textures.Length];
            for (int i = 0; i < textures.Length; i++)
            {
                var source = data.Manifest.textures[i];
                var texture = Keep(new Texture2D(2, 2, TextureFormat.RGBA32, source.mipmaps, !source.srgb));
                texture.name = source.name;
                Check(texture.LoadImage(data.Pngs[i], markNonReadable: true) && texture.width == source.width && texture.height == source.height,
                    $"Cannot decode texture {source.name}.");
                texture.filterMode = (FilterMode)source.filterMode;
                texture.anisoLevel = source.anisoLevel;
                texture.mipMapBias = source.mipMapBias;
                texture.wrapModeU = (TextureWrapMode)source.wrapU;
                texture.wrapModeV = (TextureWrapMode)source.wrapV;
                texture.wrapModeW = (TextureWrapMode)source.wrapW;
                textures[i] = texture;
            }

            var materials = data.Manifest.materials.Select(source =>
            {
                var material = Keep(new Material(shader));
                material.name = source.name;
                foreach (var property in source.floats) material.SetFloat(property.Key, property.Value);
                foreach (var property in source.ints) material.SetInteger(property.Key, property.Value);
                foreach (var property in source.colors) material.SetColor(property.Key, ColorOf(property.Value));
                foreach (var property in source.textures)
                {
                    var slot = property.Value;
                    material.SetTexture(property.Key, slot.index < 0 ? null : textures[slot.index]);
                    material.SetTextureScale(property.Key, new Vector2(slot.scale[0], slot.scale[1]));
                    material.SetTextureOffset(property.Key, new Vector2(slot.offset[0], slot.offset[1]));
                }
                foreach (var tag in source.tags) material.SetOverrideTag(tag.Key, tag.Value);
                material.shaderKeywords = source.keywords;
                material.renderQueue = source.renderQueue;
                material.globalIlluminationFlags = (MaterialGlobalIlluminationFlags)source.globalIlluminationFlags;
                material.enableInstancing = source.enableInstancing;
                material.doubleSidedGI = source.doubleSidedGI;
                return material;
            }).ToArray();
            var normalMappedMeshes = data.Manifest.nodes.Where(node => node.renderer != null &&
                    node.renderer.materials.Any(index => index >= 0 && data.Manifest.materials[index].keywords.Contains("_NORMALMAP")))
                .Select(node => node.mesh).ToHashSet();
            var meshes = data.Manifest.meshes.Select((mesh, index) => BuildMesh(mesh, data.Meshes,
                normalMappedMeshes.Contains(index))).ToArray();

            // The source stays inactive across scenes. A normal room clone inherits the authored activeSelf flag.
            template = new GameObject("Contour-4 L03 prefab source") { hideFlags = HideFlags.HideInHierarchy };
            template.SetActive(false);
            if (Application.isPlaying) Object.DontDestroyOnLoad(template);
            var instances = new GameObject[data.Manifest.nodes.Length];
            for (int i = 0; i < instances.Length; i++)
            {
                var source = data.Manifest.nodes[i];
                var instance = new GameObject(source.name);
                instance.transform.SetParent(source.parent == -1 ? template.transform : instances[source.parent].transform, false);
                instance.transform.localPosition = Vector3Of(source.position);
                instance.transform.localRotation = new Quaternion(source.rotation[0], source.rotation[1], source.rotation[2], source.rotation[3]);
                instance.transform.localScale = Vector3Of(source.scale);
                instance.layer = source.layer;
                instance.tag = source.tag;
                instance.SetActive(source.active);
                if (source.mesh >= 0) instance.AddComponent<MeshFilter>().sharedMesh = meshes[source.mesh];
                if (source.renderer != null) BuildRenderer(instance, source.renderer, materials);
                if (source.collider != null) BuildCollider(instance, source.collider, meshes);
                if (source.light != null) BuildLight(instance, source.light);
                instances[i] = instance;
            }

            TextAsset catalog = null, loot = null;
            try
            {
                catalog = new TextAsset(data.Catalog) { name = ModuleId + "-catalog" };
                loot = new TextAsset(data.Loot) { name = ModuleId + "-loot" };
                Module = new RaidRoomPrefabs.PreparedModule(module, instances[0], catalog, loot);
            }
            finally
            {
                Destroy(catalog);
                Destroy(loot);
            }
        }

        private Mesh BuildMesh(MeshData source, byte[] data, bool recalculateTangents)
        {
            var mesh = Keep(new Mesh { name = source.name });
            mesh.SetVertexBufferParams(source.vertexCount,
                new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3),
                new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.Float32, 3),
                new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 2));
            var vertices = MemoryMarshal.Cast<byte, Vertex>(data.AsSpan(source.vertexOffset, source.vertexCount * VertexStride)).ToArray();
            mesh.SetVertexBufferData(vertices, 0, 0, vertices.Length);
            mesh.SetIndexBufferParams(source.indexCount, (IndexFormat)source.indexFormat);
            if (source.indexFormat == 0)
            {
                var indices = MemoryMarshal.Cast<byte, ushort>(data.AsSpan(source.indexOffset, source.indexCount * sizeof(ushort))).ToArray();
                mesh.SetIndexBufferData(indices, 0, 0, indices.Length);
            }
            else
            {
                var indices = MemoryMarshal.Cast<byte, uint>(data.AsSpan(source.indexOffset, source.indexCount * sizeof(uint))).ToArray();
                mesh.SetIndexBufferData(indices, 0, 0, indices.Length);
            }
            mesh.subMeshCount = source.subMeshes.Length;
            for (int i = 0; i < source.subMeshes.Length; i++)
            {
                var sub = source.subMeshes[i];
                mesh.SetSubMesh(i, new SubMeshDescriptor(sub.indexStart, sub.indexCount, (MeshTopology)sub.topology)
                {
                    baseVertex = sub.baseVertex,
                    firstVertex = sub.firstVertex,
                    vertexCount = sub.vertexCount,
                    bounds = BoundsOf(sub.center, sub.extents)
                }, MeshUpdateFlags.DontRecalculateBounds);
            }
            mesh.bounds = BoundsOf(source.center, source.extents);
            if (recalculateTangents) mesh.RecalculateTangents();
            return mesh;
        }

        private static void BuildRenderer(GameObject instance, RendererData source, Material[] materials)
        {
            var renderer = instance.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = source.materials.Select(index => index < 0 ? null : materials[index]).ToArray();
            renderer.enabled = source.enabled;
            renderer.shadowCastingMode = (ShadowCastingMode)source.shadowCastingMode;
            renderer.receiveShadows = source.receiveShadows;
            renderer.allowOcclusionWhenDynamic = source.allowOcclusionWhenDynamic;
            renderer.staticShadowCaster = source.staticShadowCaster;
            renderer.motionVectorGenerationMode = (MotionVectorGenerationMode)source.motionVectorGenerationMode;
            renderer.lightProbeUsage = (LightProbeUsage)source.lightProbeUsage;
            renderer.reflectionProbeUsage = (ReflectionProbeUsage)source.reflectionProbeUsage;
            renderer.renderingLayerMask = source.renderingLayerMask;
            renderer.rendererPriority = source.rendererPriority;
            renderer.sortingLayerID = source.sortingLayerID;
            renderer.sortingOrder = source.sortingOrder;
        }

        private static void BuildCollider(GameObject instance, ColliderData source, Mesh[] meshes)
        {
            var collider = instance.AddComponent<MeshCollider>();
            collider.cookingOptions = (MeshColliderCookingOptions)source.cookingOptions;
            collider.convex = source.convex;
            collider.sharedMesh = meshes[source.mesh];
            collider.includeLayers = unchecked((int)source.includeLayers);
            collider.excludeLayers = unchecked((int)source.excludeLayers);
            collider.layerOverridePriority = source.layerOverridePriority;
            collider.providesContacts = source.providesContacts;
            collider.isTrigger = source.isTrigger;
            collider.enabled = source.enabled;
        }

        private static void BuildLight(GameObject instance, LightData source)
        {
            var light = instance.AddComponent<Light>();
            light.type = (LightType)source.type;
            light.color = ColorOf(source.color);
            light.intensity = source.intensity;
            light.range = source.range;
            light.spotAngle = source.spotAngle;
            light.innerSpotAngle = source.innerSpotAngle;
            light.shadows = (LightShadows)source.shadows;
            light.shadowResolution = (LightShadowResolution)source.shadowResolution;
            light.shadowCustomResolution = source.shadowCustomResolution;
            light.shadowStrength = source.shadowStrength;
            light.shadowBias = source.shadowBias;
            light.shadowNormalBias = source.shadowNormalBias;
            light.shadowNearPlane = source.shadowNearPlane;
            light.renderMode = (LightRenderMode)source.renderMode;
            light.cullingMask = unchecked((int)source.cullingMask);
            light.renderingLayerMask = unchecked((int)source.renderingLayerMask);
            light.bounceIntensity = source.bounceIntensity;
            light.colorTemperature = source.colorTemperature;
            light.useColorTemperature = source.useColorTemperature;
            light.enabled = source.enabled;
        }

        private static Vector3 Vector3Of(float[] value) => new Vector3(value[0], value[1], value[2]);
        private static Color ColorOf(float[] value) => new Color(value[0], value[1], value[2], value[3]);
        private static Bounds BoundsOf(float[] center, float[] extents) => new Bounds(Vector3Of(center), Vector3Of(extents) * 2);

        private T Keep<T>(T asset) where T : Object
        {
            assets.Add(asset);
            return asset;
        }

        internal void Abort()
        {
            Destroy(template);
            for (int i = assets.Count - 1; i >= 0; i--) Destroy(assets[i]);
            assets.Clear();
            template = null;
            Module = null;
        }

        public void Dispose()
        {
            Destroy(template);
            template = null;
            Module = null;
            // Existing room clones still reference these assets, as with AssetBundle.Unload(false).
            assets.Clear();
        }

        private static void Destroy(Object value)
        {
            if (!value) return;
            if (Application.isPlaying) Object.Destroy(value);
            else Object.DestroyImmediate(value);
        }

        private sealed class Payload
        {
            internal readonly Manifest Manifest;
            internal readonly byte[] Meshes;
            internal readonly byte[][] Pngs;
            internal readonly string Catalog, Loot;

            internal Payload(Manifest manifest, byte[] meshes, byte[][] pngs, string catalog, string loot)
            {
                Manifest = manifest;
                Meshes = meshes;
                Pngs = pngs;
                Catalog = catalog;
                Loot = loot;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Vertex
        {
            public Vector3 Position, Normal;
            public Vector2 Uv;
        }

#pragma warning disable CS0649 // Fields populated by the roompack JSON reader.
        [JsonObject(ItemRequired = Required.Always)]
        private sealed class Manifest
        {
            public string moduleId;
            public int schemaVersion, meshDataSize;
            public Node[] nodes;
            public MeshData[] meshes;
            public MaterialData[] materials;
            public TextureData[] textures;
        }

        [JsonObject(ItemRequired = Required.Always)]
        private sealed class Node
        {
            public string name, tag;
            public int parent, layer, mesh;
            public bool active;
            public float[] position, rotation, scale;
            [JsonProperty(Required = Required.AllowNull)] public RendererData renderer;
            [JsonProperty(Required = Required.AllowNull)] public ColliderData collider;
            [JsonProperty(Required = Required.AllowNull)] public LightData light;
        }

        [JsonObject(ItemRequired = Required.Always)]
        private sealed class RendererData
        {
            public int[] materials;
            public bool enabled, receiveShadows, allowOcclusionWhenDynamic, staticShadowCaster;
            public int shadowCastingMode, motionVectorGenerationMode, lightProbeUsage, reflectionProbeUsage;
            public uint renderingLayerMask;
            public int rendererPriority, sortingLayerID, sortingOrder;
        }

        [JsonObject(ItemRequired = Required.Always)]
        private sealed class ColliderData
        {
            public int mesh, cookingOptions, layerOverridePriority;
            public long includeLayers, excludeLayers;
            public bool enabled, convex, isTrigger, providesContacts;
        }

        [JsonObject(ItemRequired = Required.Always)]
        private sealed class LightData
        {
            public bool enabled, useColorTemperature;
            public int type, shadows, shadowResolution, shadowCustomResolution, renderMode;
            public long cullingMask;
            public uint renderingLayerMask;
            public float[] color;
            public float intensity, range, spotAngle, innerSpotAngle, shadowStrength, shadowBias, shadowNormalBias,
                shadowNearPlane, bounceIntensity, colorTemperature;
        }

        [JsonObject(ItemRequired = Required.Always)]
        private sealed class MeshData
        {
            public string name;
            public int vertexOffset, vertexCount, indexOffset, indexCount, indexFormat;
            public float[] center, extents;
            public SubMeshData[] subMeshes;
        }

        [JsonObject(ItemRequired = Required.Always)]
        private sealed class SubMeshData
        {
            public int indexStart, indexCount, topology, baseVertex, firstVertex, vertexCount;
            public float[] center, extents;
        }

        [JsonObject(ItemRequired = Required.Always)]
        private sealed class MaterialData
        {
            public string name, shader;
            public string[] keywords;
            public int renderQueue, globalIlluminationFlags;
            public bool enableInstancing, doubleSidedGI;
            public Dictionary<string, string> tags;
            public Dictionary<string, float> floats;
            public Dictionary<string, int> ints;
            public Dictionary<string, float[]> colors;
            public Dictionary<string, TextureSlot> textures;
        }

        [JsonObject(ItemRequired = Required.Always)]
        private sealed class TextureSlot
        {
            public int index;
            public float[] scale, offset;
        }

        [JsonObject(ItemRequired = Required.Always)]
        private sealed class TextureData
        {
            public string guid, name;
            public int width, height, filterMode, anisoLevel, wrapU, wrapV, wrapW;
            public bool srgb, mipmaps;
            public float mipMapBias;
        }
#pragma warning restore CS0649
    }
}
