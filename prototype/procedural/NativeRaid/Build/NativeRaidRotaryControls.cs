using System.Collections.Generic;
using System.Linq;
using Contour4.NativeRaid.Runtime;
using Contour4.Procedural.Catalog;
using UnityEngine;

namespace Contour4.NativeRaid;

// Visuals are deliberately non-solid. The cabin and landing own all collision.
internal sealed class NativeRaidRotaryControls : MonoBehaviour
{
    private readonly List<Transform> pinions = new();
    private readonly List<float> pinionPhases = new();
    private readonly List<Material> ownedMaterials = new();
    private readonly List<Mesh> ownedMeshes = new();
    private Material readyCap, idleCap, busyCap, rejectedCap;
    private Transform rotor;
    private (bool Turning, bool AtFar, Transform Feedback, bool Rejected)? lastStatus;
    internal Transform Transfer { get; private set; }
    internal Transform NearRecall { get; private set; }
    internal Transform FarRecall { get; private set; }

    internal static NativeRaidRotaryControls Create(RaidQuotaRotaryCabin cabin, Material metal, int layer)
    {
        var art = cabin.gameObject.AddComponent<NativeRaidRotaryControls>();
        art.rotor = cabin.Rotor;
        var dark = art.MakeMaterial(metal, new Color(.12f, .13f, .13f));
        var steel = art.MakeMaterial(metal, new Color(.35f, .36f, .35f));
        var rim = art.MakeMaterial(metal, new Color(.23f, .25f, .25f));
        var pinionSteel = art.MakeMaterial(metal, new Color(.40f, .37f, .31f));
        pinionSteel.EnableKeyword("_EMISSION");
        if (pinionSteel.HasProperty("_EmissionColor")) pinionSteel.SetColor("_EmissionColor", new Color(.025f, .020f, .013f));
        art.readyCap = art.Cap(metal, new Color(.04f, .90f, .12f));
        art.idleCap = art.Cap(metal, new Color(.14f, .17f, .18f));
        art.busyCap = art.Cap(metal, new Color(1f, .32f, .035f));
        art.rejectedCap = art.Cap(metal, new Color(.95f, .055f, .03f));
        foreach (var (id, frame, position, facing, pedestal) in RaidQuotaRotaryFinish.Buttons)
        {
            Transform parent = frame == RaidQuotaRotaryFinish.Mount.Carriage ? cabin.Rotor :
                cabin.DockFrame(frame == RaidQuotaRotaryFinish.Mount.FarDock);
            var control = art.Button(parent, new Vector3(position.X, position.Y, position.Z),
                Quaternion.LookRotation(new Vector3(facing.X, facing.Y, facing.Z), Vector3.up),
                steel, dark, layer, pedestal);
            switch (id)
            {
                case RaidQuotaRotaryFinish.Button.Transfer: art.Transfer = control; break;
                case RaidQuotaRotaryFinish.Button.NearRecall: art.NearRecall = control; break;
                case RaidQuotaRotaryFinish.Button.FarRecall: art.FarRecall = control; break;
            }
        }
        art.Decorate(cabin, steel, rim, pinionSteel, layer);
        art.DressCarriage(cabin.Rotor, metal, layer);
        art.SetStatus(false, false, null, false);
        return art;
    }

    internal void SetStatus(bool turning, bool atFar, Transform feedback, bool rejected)
    {
        var status = (turning, atFar, feedback, rejected);
        if (lastStatus.HasValue && lastStatus.Value.Equals(status)) return;
        lastStatus = status;
        Show(Transfer, readyCap);
        Show(NearRecall, atFar ? readyCap : idleCap);
        Show(FarRecall, atFar ? idleCap : readyCap);

        void Show(Transform button, Material atRest)
        {
            Material material = turning ? busyCap : button != feedback ? atRest : rejected ? rejectedCap : busyCap;
            button.GetComponent<Renderer>().sharedMaterial = material;
        }
    }

    private Material Cap(Material metal, Color color)
    {
        Material material = MakeMaterial(metal, color);
        material.EnableKeyword("_EMISSION");
        if (material.HasProperty("_EmissionColor")) material.SetColor("_EmissionColor", color * .65f);
        return material;
    }

    private Material MakeMaterial(Material template, Color color)
    {
        // A plain lit metal material avoids inheriting a wall's concrete albedo.
        Shader shader = Shader.Find("Standard");
        var result = shader ? new Material(shader) : new Material(template);
        result.color = color;
        if (result.HasProperty("_Metallic")) result.SetFloat("_Metallic", .48f);
        if (result.HasProperty("_Glossiness")) result.SetFloat("_Glossiness", .38f);
        ownedMaterials.Add(result);
        return result;
    }

    private Transform Button(Transform parent, Vector3 position, Quaternion rotation, Material steel, Material dark, int layer, bool pedestal)
    {
        Transform panel = Node(parent, "Rotary button", position, rotation, layer);
        var body = new MeshParts();
        body.Box(Vector3.zero, new Vector3(.48f, .48f, RaidQuotaRotaryFinish.ButtonHousingHalfDepth * 2));
        body.Box(new Vector3(0, 0, .10f), new Vector3(.39f, .39f, .06f));
        for (int x = -1; x <= 1; x += 2)
            for (int y = -1; y <= 1; y += 2)
                body.Cylinder(new Vector3(x * .185f, y * .185f, .141f), .025f, .018f, 8);
        ownedMeshes.Add(body.Render(panel, "Button housing and bolts", steel, layer));
        var bezel = new MeshParts();
        bezel.Cylinder(new Vector3(0, 0, .15f), .152f, .05f, 16);
        ownedMeshes.Add(bezel.Render(panel, "Button bezel", dark, layer));
        var cap = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        cap.name = "Rounded illuminated cap";
        cap.layer = layer;
        cap.GetComponent<Collider>().enabled = false;
        Destroy(cap.GetComponent<Collider>());
        cap.transform.SetParent(panel, false);
        cap.transform.localPosition = new Vector3(0, 0, .195f);
        cap.transform.localScale = new Vector3(.245f, .245f, .105f);
        // Cabling remains entirely in the same moving or stationary frame as the switch.
        var cable = new MeshParts();
        if (pedestal)
        {
            cable.Box(new Vector3(0, -.72f, -.08f), new Vector3(.10f, 1.05f, .10f));
            cable.Box(new Vector3(0, -.29f, -.08f), new Vector3(.055f, .25f, .055f));
            cable.Box(new Vector3(-.33f, -1.21f, -.08f), new Vector3(.72f, .055f, .055f));
        }
        else
        {
            cable.Box(new Vector3(0, -.32f, -.05f), new Vector3(.05f, .22f, .05f));
        }
        ownedMeshes.Add(cable.Render(panel, "Switch conduit", dark, layer));
        return cap.transform;
    }

    private void Decorate(RaidQuotaRotaryCabin cabin, Material steel, Material dark, Material pinionSteel, int layer)
    {
        // The full tooth depth fits between the stationary ramp and the rotating floor.
        const float z = RaidQuotaRotaryFinish.DriveDepth;
        const float toothDepth = RaidQuotaRotaryFinish.DrivePlateDepth;
        const float radialScale = RaidQuotaRotaryFinish.DriveScale;
        var radialFit = new Vector3(radialScale, radialScale, 1f);
        var ring = new MeshParts();
        ring.Gear(Vector3.zero, 120, RaidQuotaRotaryFinish.RingPitch, .04f, RaidQuotaRotaryFinish.RingTeethOuterRadius, toothDepth, true, 0f);
        Transform fixedRing = Node(cabin.transform, "Fixed internal ring gear", new Vector3(0, 0, z), Quaternion.identity, layer);
        fixedRing.localScale = radialFit;
        ownedMeshes.Add(ring.Render(fixedRing, "Fixed toothed ring", dark, layer));
        var rim = new MeshParts();
        // A thicker backplate starts outside the deck's full swept radius
        // and ends ahead of the first rotating corner plate.
        rim.Annulus(new Vector3(0, 0, RaidQuotaRotaryFinish.RingRimOffset), RaidQuotaRotaryFinish.RingRimInnerRadius,
            RaidQuotaRotaryFinish.RingRimOuterRadius, RaidQuotaRotaryFinish.RingRimDepth, 96);
        ownedMeshes.Add(rim.Render(fixedRing, "Ring rim", steel, layer));

        Transform pinionCarrier = Node(cabin.Rotor, "Near drive pinions", new Vector3(0, 0, z), Quaternion.identity, layer);
        pinionCarrier.localScale = radialFit;
        foreach (int x in new[] { -1, 1 }) foreach (int y in new[] { -1, 1 })
        {
            // The rack and pinions use the 120:15 pitch ratio. The axle
            // centers sit on the actual corner uprights of the carriage.
            Vector2 corner = new Vector2(x * RaidQuotaRotaryFinish.CornerX / radialScale,
                y * RaidQuotaRotaryFinish.CornerY / radialScale);
            float angle = Mathf.Atan2(corner.y, corner.x);
            var mount = Node(pinionCarrier, "Pinion mount", new Vector3(corner.x, corner.y, 0), Quaternion.identity, layer);
            var bracket = new MeshParts();
            bracket.Box(new Vector3(0, 0, .067f), new Vector3(.30f, .33f, .075f));
            bracket.Cylinder(new Vector3(0, 0, .063f), .115f, .16f, 12);
            for (int side = -1; side <= 1; side += 2)
                bracket.Cylinder(new Vector3(side * .113f, y * .112f, .022f), .032f, .023f, 8);
            ownedMeshes.Add(bracket.Render(mount, "Axle and corner bracket", steel, layer));
            Transform wheel = Node(mount, "Driven pinion", Vector3.zero, Quaternion.identity, layer);
            var gear = new MeshParts();
            gear.Gear(Vector3.zero, 15, RaidQuotaRotaryFinish.PinionPitch, .055f, .23f, toothDepth, false, 0f);
            gear.Cylinder(new Vector3(0, 0, -.018f), .15f, .036f, 12);
            gear.Cylinder(new Vector3(0, 0, -.029f), .085f, .018f, 8);
            ownedMeshes.Add(gear.Render(wheel, "Pinion teeth and hub", pinionSteel, layer));
            pinions.Add(wheel);
            pinionPhases.Add(-7f * angle * Mathf.Rad2Deg);
        }
    }

    private void DressCarriage(Transform rotor, Material metal, int layer)
    {
        foreach (var group in RaidQuotaRotaryFinish.Carriage().GroupBy(piece => piece.Finish))
        {
            var (color, metallic, gloss, emission) = RaidQuotaRotaryFinish.Finish(group.Key);
            var tint = new Color(color.X, color.Y, color.Z);
            var material = MakeMaterial(metal, tint);
            if (material.HasProperty("_Metallic")) material.SetFloat("_Metallic", metallic);
            if (material.HasProperty("_Glossiness")) material.SetFloat("_Glossiness", gloss);
            if (emission > 0)
            {
                material.EnableKeyword("_EMISSION");
                if (material.HasProperty("_EmissionColor")) material.SetColor("_EmissionColor", tint * emission);
            }
            var mesh = new MeshParts();
            foreach (var (piece, _) in group) mesh.Add(piece);
            ownedMeshes.Add(mesh.Render(rotor, "Cabin frame " + group.Key, material, layer));
        }
    }

    private void OnDestroy()
    {
        foreach (Mesh mesh in ownedMeshes) if (mesh) Destroy(mesh);
        foreach (Material material in ownedMaterials) if (material) Destroy(material);
    }
    private void LateUpdate()
    {
        if (!rotor) return;
        float carrier = rotor.localEulerAngles.z;
        for (int i = 0; i < pinions.Count; i++)
            if (pinions[i]) pinions[i].localRotation = Quaternion.Euler(0, 0, pinionPhases[i] - 8f * carrier);
    }

    private static Transform Node(Transform parent, string name, Vector3 position, Quaternion rotation, int layer)
    {
        var go = new GameObject(name);
        go.layer = layer;
        go.transform.SetParent(parent, false);
        go.transform.SetLocalPositionAndRotation(position, rotation);
        return go.transform;
    }

    // Flat-shaded extruded geometry, batched by material and moving part.
    private sealed class MeshParts
    {
        private readonly List<Vector3> vertices = new();
        private readonly List<int> triangles = new();
        internal void Add(Block block)
        {
            int offset = vertices.Count;
            vertices.AddRange(block.Vertices.Select(vertex => new Vector3(vertex.X, vertex.Y, vertex.Z)));
            triangles.AddRange(block.Faces.Select(index => offset + index));
        }

        private void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
        {
            int n = vertices.Count;
            vertices.Add(a); vertices.Add(b); vertices.Add(c); vertices.Add(d);
            triangles.Add(n); triangles.Add(n + 1); triangles.Add(n + 2);
            triangles.Add(n); triangles.Add(n + 2); triangles.Add(n + 3);
        }
        internal void Box(Vector3 c, Vector3 s)
        {
            Vector3 h = s * .5f;
            Vector3 a = c + new Vector3(-h.x,-h.y,-h.z), b = c + new Vector3(h.x,-h.y,-h.z);
            Vector3 d = c + new Vector3(-h.x,h.y,-h.z), e = c + new Vector3(h.x,h.y,-h.z);
            Vector3 f = c + new Vector3(-h.x,-h.y,h.z), g = c + new Vector3(h.x,-h.y,h.z);
            Vector3 i = c + new Vector3(-h.x,h.y,h.z), j = c + new Vector3(h.x,h.y,h.z);
            Quad(a,d,e,b); Quad(f,g,j,i); Quad(a,b,g,f); Quad(d,i,j,e); Quad(a,f,i,d); Quad(b,e,j,g);
        }
        internal void Cylinder(Vector3 c, float radius, float depth, int segments) => Annulus(c, 0, radius, depth, segments);
        internal void Annulus(Vector3 c, float inner, float outer, float depth, int segments)
        {
            for (int k = 0; k < segments; k++)
            {
                float a = 2 * Mathf.PI * k / segments, b = 2 * Mathf.PI * (k + 1) / segments;
                Segment(c, a, b, inner, inner, outer, outer, depth);
            }
        }
        internal void Gear(Vector3 c, int teeth, float pitch, float tooth, float otherRadius, float depth, bool internalTeeth, float phase)
        {
            int count = teeth * 4;
            for (int k = 0; k < count; k++)
            {
                float a = 2 * Mathf.PI * k / count + phase, b = 2 * Mathf.PI * (k + 1) / count + phase;
                float r1 = pitch + ((k % 4 == 1 || k % 4 == 2) ? tooth : -tooth);
                int next = (k + 1) % 4;
                float r2 = pitch + ((next == 1 || next == 2) ? tooth : -tooth);
                if (internalTeeth) Segment(c, a, b, r1, r2, otherRadius, otherRadius, depth);
                else Segment(c, a, b, otherRadius, otherRadius, r1, r2, depth);
            }
        }
        private void Segment(Vector3 c, float a, float b, float ia, float ib, float oa, float ob, float depth)
        {
            Vector3 P(float angle, float radius, float z) => c + new Vector3(Mathf.Cos(angle) * radius, Mathf.Sin(angle) * radius, z);
            float z0 = -depth * .5f, z1 = depth * .5f;
            Vector3 a0=P(a,ia,z0), b0=P(b,ib,z0), c0=P(b,ob,z0), d0=P(a,oa,z0);
            Vector3 a1=P(a,ia,z1), b1=P(b,ib,z1), c1=P(b,ob,z1), d1=P(a,oa,z1);
            Quad(a0,b0,c0,d0); Quad(a1,d1,c1,b1); Quad(d0,c0,c1,d1); Quad(b0,a0,a1,b1);
        }
        internal Mesh Render(Transform parent, string name, Material material, int layer)
        {
            var go = new GameObject(name);
            go.layer = layer;
            go.transform.SetParent(parent, false);
            var mesh = new Mesh { name = name };
            mesh.SetVertices(vertices); mesh.SetTriangles(triangles, 0); mesh.RecalculateNormals(); mesh.RecalculateBounds();
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = material;
            return mesh;
        }
    }
}
