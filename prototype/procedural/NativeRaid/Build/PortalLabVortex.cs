using UnityEngine;
using UnityEngine.Rendering;

namespace Contour4.NativeRaid;

internal sealed class PortalLabVortex : MonoBehaviour
{
    private const int Sections = 42;
    private readonly LineRenderer[] strands = new LineRenderer[4];
    private readonly Vector3[] points = new Vector3[Sections];
    private Material material;
    private Light glow;

    internal static PortalLabVortex Create(Transform room)
    {
        var node = new GameObject("Chamber vortex");
        node.SetActive(false);
        node.transform.SetParent(room, false);
        node.transform.localPosition = PortalLabTeleport.Interior.center;
        var vortex = node.AddComponent<PortalLabVortex>();
        vortex.Initialize();
        return vortex;
    }

    private void Initialize()
    {
        Shader transparent = Shader.Find("Sprites/Default");
        Shader shader = transparent ? transparent : Shader.Find("Unlit/Color");
        if (shader)
        {
            material = new Material(shader) { name = "L-03 vortex" };
            for (int index = 0; index < strands.Length; index++)
            {
                var node = new GameObject("Spiral");
                node.transform.SetParent(transform, false);
                var line = node.AddComponent<LineRenderer>();
                line.useWorldSpace = false;
                line.positionCount = Sections;
                line.sharedMaterial = material;
                line.shadowCastingMode = ShadowCastingMode.Off;
                line.receiveShadows = false;
                line.startColor = index == 0 ? new Color(.9f, 1f, 1f, .9f) : new Color(.2f, .8f, 1f, .85f);
                line.endColor = new Color(.33f, .16f, 1f, .05f);
                line.startWidth = index == 0 ? .042f : .025f;
                line.endWidth = .006f;
                strands[index] = line;
            }
        }
        glow = gameObject.AddComponent<Light>();
        glow.type = LightType.Point;
        glow.color = new Color(.27f, .60f, 1f);
        glow.range = 1.65f;
        glow.shadows = LightShadows.None;
    }

    internal void Show(float progress)
    {
        if (!gameObject.activeSelf) gameObject.SetActive(true);
        float growth = Mathf.SmoothStep(.16f, 1f, Mathf.Clamp01(progress * 5f));
        float phase = Mathf.PI * 2f * progress * (2.1f + 1.65f * progress);
        for (int strand = 0; strand < strands.Length; strand++)
        {
            if (!strands[strand]) continue;
            for (int index = 0; index < points.Length; index++)
            {
                float t = index / (float)(points.Length - 1);
                float radius = Mathf.Lerp(.065f, .37f, t) * growth;
                float angle = phase + strand * Mathf.PI / 2f + t * Mathf.PI * 3.25f;
                points[index] = new Vector3(Mathf.Cos(angle) * radius, (t - .5f) * .76f * growth,
                    Mathf.Sin(angle) * radius);
            }
            strands[strand].SetPositions(points);
        }
        glow.intensity = growth * (.75f + progress * 1.8f);
    }

    internal void Hide() => gameObject.SetActive(false);

    private void OnDestroy()
    {
        if (material) Destroy(material);
    }
}
