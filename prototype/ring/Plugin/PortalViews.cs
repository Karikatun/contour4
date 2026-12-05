using System.Collections.Generic;
using FormattableString = System.FormattableString;
using Contour4.NativeRaid;
using Contour4.NativeRaid.Runtime;
using Contour4.Procedural.Navigation;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.PostProcessing;

namespace SpaceJourney;

[DefaultExecutionOrder(1000)]
internal sealed class PortalViews : MonoBehaviour
{
    private const float ArrivalDuration = .20f;
    private const float ArrivalSettleStart = .14f;
    private const float ArrivalSettleEnd = .18f;
    private const float DoorClipDepth = .001f;
    private const float DoorEyeSkin = .002f;
    private const float ArrivalClipFade = .08f;
    private const float FlushDoorArrivalDuration = .12f;
    private const float FlushDoorFirstRenderTimeout = 1f;
    private static readonly List<PortalViews> active = new();
    private static int lastBudgetRender = -1;
    private readonly List<View> views = new();
    private readonly List<VisibleSurface> visible = new();
    private int budgetWidth;
    private int budgetHeight;
    private Texture2D budgetCap;
    private readonly List<View> rendered = new();
    private readonly TargetPool targets = new();
    private bool hasInsetDoors;
    private readonly Plane[] frustum = new Plane[6];
    private CommandBuffer panels;
    private Camera source;
    private RingRuntime ring;
    private PortalCargoPresentation cargoPresentation;
    private PortalPlayerPresentation playerPresentation;
    private System.Func<Vector3, float, NativeRaidPortal> proceduralCameraSide;
    private System.Func<Vector3, float, NativeRaidPortal> proceduralCameraClamp;
    private Light portalFlashlight;
    private readonly PortalFlashlightAperture shiftedFlashlightAperture = new();
    private Light shiftedFlashlight;
    private Matrix4x4 originalMainView;
    private Vector3 originalEye;
    private bool wasDefaultView;
    private bool shiftedEye;
    private bool listening;
    private NativeRaidPortal doorArrival;
    private Vector3 arrivalOffset;
    private Vector3? arrivalReferenceEye;
    private double arrivalTime;
    private int arrivalFrame;
    private Matrix4x4 originalProjection;
    private bool wasDefaultProjection;
    private bool clippedArrival;
    private NativeRaidPortal tracedDoor;
    private double traceUntil;
    private double traceFixedTime;
    private DoorFrameSample previousDoorFrame;

    internal void Initialize(RingRuntime ring)
    {
        this.ring = ring;
        var crossings = new List<(Aperture Entry, Aperture Exit)>();
        foreach (var portal in ring.Portals)
        {
            var a = new Aperture(portal.A);
            var b = new Aperture(portal.B);
            crossings.Add((a, b));
            crossings.Add((b, a));
        }
        Initialize(crossings);
    }

    internal void Initialize(IReadOnlyList<(Aperture Entry, Aperture Exit)> crossings,
        System.Func<Vector3, float, NativeRaidPortal> proceduralCameraSide = null)
    {
        this.proceduralCameraSide = proceduralCameraSide;
        panels = new CommandBuffer { name = "Contour-4 portal surfaces" };
        var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
        quad.SetActive(false);
        Mesh mesh = quad.GetComponent<MeshFilter>().sharedMesh;
        Destroy(quad);
        foreach (var (entry, exit) in crossings)
        {
            views.Add(new View(transform, mesh, entry, exit));
            hasInsetDoors |= entry.DoorInset > 0f;
        }
        foreach (var view in views)
            view.PrepareNestedViews(views);
        visible.Capacity = views.Count;
        if (UsesBudget() && GameDirector.instance && SemiFunc.MainCamera() is Camera main && main)
            PrepareBudget(main);
        StartRendering();
    }

    private void OnEnable() => StartRendering();

    internal void BindCargoPresentation(IReadOnlyList<NativeRaidPortal> portals, bool cooperative = false) =>
        cargoPresentation = new PortalCargoPresentation(gameObject.scene, portals, cooperative);

    internal void ShowCartTransit(PhysGrabObject[] items, NativeRaidPortal crossing, Vector3 departure) =>
        cargoPresentation?.StartTransit(items, crossing, departure);

    internal void StopCartTransit(PhysGrabObject item) => cargoPresentation?.StopTransit(item);

    internal void BindPlayerPresentation(IReadOnlyList<NativeRaidPortal> portals) =>
        playerPresentation = new PortalPlayerPresentation(gameObject.scene, portals);

    internal void BindCameraClamp(System.Func<Vector3, float, NativeRaidPortal> cameraClamp) =>
        proceduralCameraClamp = cameraClamp;

    internal void ShowDoorArrival(NativeRaidPortal portal, Vector3 previousFeet, Vector3 departure, Quaternion departureRotation,
        Rigidbody body, bool crossed, bool compensate, Vector3? departureEye = null)
    {
        if (!portal.Door) return;
        Vector3 landing = body.position;
        Vector3 opticalLanding = portal.MapPoint(departure);
        if (NativeRaidFeature.MapDiagnostics is { } diagnostics && (crossed || tracedDoor != portal))
            StartDoorTrace(portal, previousFeet, departure, departureRotation, body, crossed, opticalLanding, diagnostics);
        if (!crossed || !compensate) return;
        ClearDoorArrival();
        Vector3 difference = opticalLanding - landing;
        if (portal.DoorInset == 0f && departureEye is Vector3 eye && Finite(eye))
            arrivalReferenceEye = portal.Exit.InverseTransformPoint(portal.MapPoint(eye));
        if (!arrivalReferenceEye.HasValue && difference.sqrMagnitude <= .0001f) return;
        doorArrival = portal;
        arrivalOffset = portal.Exit.InverseTransformDirection(difference);
        arrivalTime = Time.realtimeSinceStartupAsDouble;
        arrivalFrame = Time.frameCount;
    }

    internal void ClearDoorArrival()
    {
        doorArrival = null;
        arrivalReferenceEye = null;
    }

    private bool TryGetArrivalEye(Camera main, Vector3 eye, Quaternion rotation, NativeRaidPortal clamp,
        out Vector3 corrected, out float clipBlend, out float clipDepth)
    {
        corrected = eye;
        clipBlend = clipDepth = 0f;
        if (doorArrival == null) return false;
        double now = Time.realtimeSinceStartupAsDouble;
        float elapsed = (float)(now - arrivalTime);
        bool inset = doorArrival.DoorInset > 0f;
        // Give the first valid view a separate timeout from the rendered settle.
        float duration = inset ? ArrivalDuration :
            arrivalReferenceEye.HasValue ? FlushDoorFirstRenderTimeout : FlushDoorArrivalDuration;
        if (!doorArrival.Exit || elapsed >= duration || main.orthographic || main.stereoEnabled)
        {
            ClearDoorArrival();
            return false;
        }

        if (clamp != null && clamp.Entrance != doorArrival.Exit) return false;

        if (Time.frameCount == arrivalFrame) elapsed = 0f;
        var mouth = doorArrival.Exit;
        Vector3 native = mouth.InverseTransformPoint(eye);
        if (!Finite(native)) return false;
        if (!inset)
        {
            Vector3 roomEye = FlushDoorRoomEye(native);
            // The stock eye can advance again in LateUpdate after the physics transfer.
            // Anchor the first rendered pose to the same optical sample from the other side.
            if (arrivalReferenceEye is Vector3 reference)
            {
                arrivalOffset = FlushDoorRoomEye(reference) - roomEye;
                arrivalReferenceEye = null;
                arrivalTime = now;
                arrivalFrame = Time.frameCount;
                elapsed = 0f;
            }
            roomEye = FlushDoorRoomEye(roomEye + arrivalOffset *
                (1f - Mathf.SmoothStep(0f, 1f, elapsed / FlushDoorArrivalDuration)));
            if (!Finite(roomEye)) return false;
            corrected = mouth.TransformPoint(roomEye);
            return (corrected - eye).sqrMagnitude > 1e-8f;
        }

        float weight = ArrivalWeight(elapsed);
        Vector3 optical = native + arrivalOffset * weight;
        if (!Finite(optical)) return false;
        Vector3 look = mouth.InverseTransformDirection(rotation * Vector3.forward);
        ResolveArrivalDepth(native.z, optical, look, doorArrival.HalfWidth, doorArrival.HalfHeight, elapsed, clamp != null,
            out optical.z, out clipBlend, out clipDepth);
        corrected = mouth.TransformPoint(optical);
        return true;
    }

    private static Vector3 FlushDoorRoomEye(Vector3 eye)
    {
        eye.z = Mathf.Min(eye.z, -DoorEyeSkin);
        return eye;
    }

    private static bool Finite(Vector3 point) =>
        float.IsFinite(point.x) && float.IsFinite(point.y) && float.IsFinite(point.z);

    private static void ResolveArrivalDepth(float nativeDepth, Vector3 optical, Vector3 look, float halfWidth, float halfHeight,
        float elapsed, bool clampAtMouth,
        out float depth, out float clipBlend, out float clipDepth)
    {
        float inside = Mathf.Clamp(-nativeDepth, DoorEyeSkin, ArrivalClipFade);
        float safeDepth = Mathf.Min(-inside, optical.z);
        float lookWeight = 0f;
        if (float.IsFinite(look.x) && float.IsFinite(look.y) && float.IsFinite(look.z) && look.z < -.05f)
        {
            float distance = Mathf.Max(0f, optical.z + DoorClipDepth) / -look.z;
            float clearance = Mathf.Min(halfWidth - Mathf.Abs(optical.x + look.x * distance),
                halfHeight - Mathf.Abs(optical.y + look.y * distance));
            lookWeight = Mathf.SmoothStep(0f, 1f, clearance / .20f) *
                Mathf.SmoothStep(0f, 1f, (-look.z - .05f) / .20f);
        }
        float stockDepth = clampAtMouth ? -DoorEyeSkin : nativeDepth;
        float roomDepth = Mathf.Min(-inside, stockDepth);
        float settle = Mathf.SmoothStep(0f, 1f, (elapsed - ArrivalSettleStart) / (ArrivalSettleEnd - ArrivalSettleStart));
        depth = Mathf.Lerp(Mathf.Lerp(safeDepth, optical.z, lookWeight), roomDepth, settle);
        // Keep full portal clipping until the eye is inside. Finish the projection
        // handoff at the room-side depth before releasing the last eye offset.
        clipBlend = Mathf.SmoothStep(0f, 1f, (depth + inside) / inside);
        float release = Mathf.SmoothStep(0f, 1f, (elapsed - ArrivalSettleEnd) / (ArrivalDuration - ArrivalSettleEnd));
        depth = Mathf.Lerp(depth, stockDepth, release);
        clipDepth = Mathf.Max(DoorClipDepth, DoorClipDepth - depth);
    }

    private void StartDoorTrace(NativeRaidPortal portal, Vector3 previousFeet, Vector3 departure, Quaternion departureRotation,
        Rigidbody body, bool crossed, Vector3 opticalLanding, BepInEx.Logging.ManualLogSource diagnostics)
    {
        tracedDoor = portal;
        traceFixedTime = Time.fixedTimeAsDouble;
        traceUntil = Time.realtimeSinceStartupAsDouble + ArrivalDuration + .06;
        var entry = portal.Entrance;
        var exit = portal.Exit;
        Vector3 landing = body.position;
        string entrySupport = DoorSupport(portal.EntryFloor, entry, portal.HalfHeight, departure);
        string exitSupport = crossed ? DoorSupport(portal.ExitFloor, exit, portal.HalfHeight, landing) : "unprobed";
        diagnostics.LogInfo(FormattableString.Invariant($"[Contour4 Door] portal={portal.Id} fixed={traceFixedTime:F5} frame={Time.frameCount} crossed={crossed} inset={portal.DoorInset:F4} halfSize=({portal.HalfWidth:F4},{portal.HalfHeight:F4}) entry={entry.position:F4}/{entry.rotation:F5} exit={exit.position:F4}/{exit.rotation:F5} entryUp={portal.EntryFloor.Up:F5} exitUp={portal.ExitFloor.Up:F5} previousFeet={previousFeet:F5} departure={departure:F5}/{departureRotation:F5} opticalFeet={opticalLanding:F5} actualFeet={landing:F5}/{body.rotation:F5} support.entry={entrySupport} support.exit={exitSupport}"));
        if (previousDoorFrame.Ready)
            LogDoorFrame(previousDoorFrame, "previous", diagnostics);
    }

    private static string DoorSupport(RaidFloor floor, Transform frame, float halfHeight, Vector3 feet)
    {
        string identity = floor.RoomId + "/" + floor.FloorId;
        return CoopPortalClearance.TryDoorDeckSupport(floor, frame, halfHeight, feet, out var support)
            ? FormattableString.Invariant($"{identity}/{support.collider.name}#{support.collider.GetInstanceID()}:{support.point:F5}/{support.normal:F5}")
            : identity + "/none";
    }

    private void RecordDoorFrame(Camera main, Vector3 nativeEye, Quaternion nativeRotation, Vector3 eye, Quaternion rotation,
        Matrix4x4 projection, string mode, float clipBlend, float clipDepth)
    {
        if (NativeRaidFeature.MapDiagnostics is not { } diagnostics) return;
        previousDoorFrame = new DoorFrameSample(Time.frameCount, Time.realtimeSinceStartupAsDouble, nativeEye,
            nativeRotation, eye, rotation, projection.GetRow(2), main.projectionMatrix.GetRow(2), mode, clipBlend, clipDepth);
        if (tracedDoor == null) return;
        RaidFrameDiagnostics.RecordDoorTrace();
        LogDoorFrame(previousDoorFrame, "render", diagnostics);
        if (previousDoorFrame.Time >= traceUntil) tracedDoor = null;
    }

    private void LogDoorFrame(DoorFrameSample sample, string phase, BepInEx.Logging.ManualLogSource diagnostics) =>
        diagnostics.LogInfo(FormattableString.Invariant($"[Contour4 Door Frame] portal={tracedDoor.Id} fixed={traceFixedTime:F5} frame={sample.Frame} realtime={sample.Time:F5} phase={phase} mode={sample.Mode} native={sample.NativeEye:F5}/{sample.NativeRotation:F5} drawn={sample.Eye:F5}/{sample.Rotation:F5} nativeProjectionZ={sample.Projection:F6} drawnProjectionZ={sample.RenderProjection:F6} clipBlend={sample.ClipBlend:F5} clipDepth={sample.ClipDepth:F5}"));

    private readonly struct DoorFrameSample(int frame, double time, Vector3 nativeEye, Quaternion nativeRotation,
        Vector3 eye, Quaternion rotation, Vector4 projection, Vector4 renderProjection, string mode, float clipBlend, float clipDepth)
    {
        internal readonly int Frame = frame;
        internal readonly double Time = time;
        internal readonly Vector3 NativeEye = nativeEye, Eye = eye;
        internal readonly Quaternion NativeRotation = nativeRotation, Rotation = rotation;
        internal readonly Vector4 Projection = projection, RenderProjection = renderProjection;
        internal readonly string Mode = mode;
        internal readonly float ClipBlend = clipBlend, ClipDepth = clipDepth;
        internal bool Ready => Mode != null;
    }

    private static float ArrivalWeight(float elapsed) => 1f - Mathf.SmoothStep(0f, 1f, elapsed / ArrivalDuration);

    private static float PanelDepthBias(float inset) => inset > 0f ? .002f : 0f;

    private void StartRendering()
    {
        if (listening || views.Count == 0 || !isActiveAndEnabled)
            return;
        listening = true;
        active.Add(this);
        Camera.onPreCull += RenderPortals;
        Camera.onPostRender += RestoreMainView;
    }

    // On the pinned game build the stock Mirror Quality setting defaults to 2.
    // Apply the shared portal budget at its lowest value.
    private static bool UsesBudget() => DataDirector.instance &&
        DataDirector.instance.SettingValueFetch(DataDirector.Setting.MirrorQuality) == 0;

    private void BeginFrame(Camera main)
    {
        if (main != source)
        {
            if (source)
            {
                RestoreMainView(source);
                source.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha, panels);
            }
            source = main;
            source.AddCommandBuffer(CameraEvent.BeforeForwardAlpha, panels);
        }
        panels.Clear();
        cargoPresentation?.Refresh(main);
        playerPresentation?.BeginFrame();
        if (ring)
            ring.RefreshPortalImages();
    }

    private void RenderPortals(Camera main)
    {
        if (!GameDirector.instance || main != SemiFunc.MainCamera())
            return;
        bool budgeted = UsesBudget();
        if (budgeted && (active.Count == 0 || active[0] != this))
            return;

        try
        {
            RenderPortals(main, budgeted);
        }
        catch
        {
            if (budgeted)
            {
                foreach (var host in active)
                    host.RestoreMainView(main);
            }
            else
                RestoreMainView(main);
            throw;
        }
    }

    private void RenderPortals(Camera main, bool budgeted)
    {
        if (budgeted)
        {
            foreach (var host in active)
            {
                host.BeginFrame(main);
                host.PrepareBudget(main);
            }
        }
        else
        {
            BeginFrame(main);
            targets.Prepare(main, hasInsetDoors);
        }

        Matrix4x4 cameraToWorld = main.cameraToWorldMatrix;
        Vector3 eye = cameraToWorld.GetColumn(3);
        Quaternion viewRotation = Quaternion.LookRotation(-(Vector3)cameraToWorld.GetColumn(2), cameraToWorld.GetColumn(1));
        Vector3 nativeEye = eye;
        Quaternion nativeRotation = viewRotation;
        float nearCorner = RingRuntime.NearCorner(main);
        var flashlight = FlashlightController.Instance ? FlashlightController.Instance.spotlight : null;
        var postProcessing = main.GetComponent<PostProcessLayer>();
        Fog fog = main.actualRenderingPath == RenderingPath.DeferredShading && postProcessing && postProcessing.isActiveAndEnabled
            && postProcessing.fog != null && postProcessing.fog.enabled && RenderSettings.fog ? postProcessing.fog : null;
        Matrix4x4 projection = main.projectionMatrix;
        Light beam = null;
        bool flashlightPrepared = false;
        bool flashlightWasEnabled = flashlight && flashlight.enabled;
        PortalViews owner = this;
        Crossing? ringSide = null;
        NativeRaidPortal nativeSide = null, clamp = null;
        if (budgeted)
        {
            foreach (var host in active)
            {
                if (!host.TryFindCameraSide(eye, nearCorner, out ringSide, out nativeSide, out clamp))
                    continue;
                owner = host;
                break;
            }
        }
        else
            TryFindCameraSide(eye, nearCorner, out ringSide, out nativeSide, out clamp);

        bool mappedEye = ringSide.HasValue || nativeSide != null;
        Vector3 arrivalEye = eye;
        float clipBlend = 0f, clipDepth = 0f;
        bool arriving = false;
        if (!mappedEye && budgeted)
        {
            foreach (var host in active)
            {
                if (!host.TryGetArrivalEye(main, eye, viewRotation, clamp, out arrivalEye, out clipBlend, out clipDepth)) continue;
                owner = host;
                arriving = true;
                break;
            }
        }
        else if (!mappedEye)
            arriving = TryGetArrivalEye(main, eye, viewRotation, clamp, out arrivalEye, out clipBlend, out clipDepth);
        try
        {
            if (mappedEye || clamp != null || arriving)
            {
                owner.originalEye = eye;
                owner.originalMainView = main.worldToCameraMatrix;
                owner.wasDefaultView = NearDefaultView(owner.originalMainView, main.transform);
                owner.shiftedEye = true;
            }
            if (mappedEye)
            {
                // The camera can enter the linked room before the player's center reorients the ring.
                Quaternion turn = ringSide is Crossing eyeSide ? eyeSide.Rotation : nativeSide.Rotation;
                Vector3 Map(Vector3 point) => ringSide is Crossing crossing ? crossing.TransformPoint(point) : nativeSide.MapPoint(point);
                beam = owner.PrepareFlashlight(flashlight);
                flashlightPrepared = true;
                if (beam)
                {
                    owner.shiftedFlashlight = flashlight;
                    flashlight.enabled = false;
                    Transform marker = ringSide is Crossing side ? side.Entry.Marker : nativeSide.Entrance;
                    if (owner.ClipShiftedFlashlight(beam, marker))
                    {
                        Transform light = beam.transform;
                        light.SetPositionAndRotation(Map(light.position), turn * light.rotation);
                    }
                    else
                        beam = null;
                }
                eye = Map(eye);
                viewRotation = turn * viewRotation;
            }
            else if (arriving)
                eye = arrivalEye;
            else if (clamp != null)
            {
                // The physical threshold can reject a step while the smoothed eye
                // is beyond the visual opening. Keep that eye on the visible side.
                var mouth = clamp.Entrance;
                eye -= mouth.forward * (Vector3.Dot(eye - mouth.position, mouth.forward) + DoorEyeSkin);
            }
            if (owner.shiftedEye)
                main.worldToCameraMatrix = WorldToCamera(eye, viewRotation);
            if (clipBlend > 0f)
                owner.ClipArrivalView(main, projection, owner.doorArrival.Exit, clipBlend, clipDepth);

            string mode = mappedEye ? "mapped" : arriving ? "arrival" : clamp != null ? "clamp" : "native";
            if (budgeted)
                foreach (var host in active)
                    host.RecordDoorFrame(main, nativeEye, nativeRotation, eye, viewRotation, projection, mode, clipBlend, clipDepth);
            else
                RecordDoorFrame(main, nativeEye, nativeRotation, eye, viewRotation, projection, mode, clipBlend, clipDepth);

            GeometryUtility.CalculateFrustumPlanes(main, frustum);
            if (budgeted)
            {
                owner.DrawBudgeted(main, projection, eye, viewRotation, nearCorner, frustum, flashlight, beam, fog, mappedEye);
            }
            else
            {
                Camera visibilityCamera = shiftedEye ? null : main;
                Matrix4x4 worldToClip = projection * main.worldToCameraMatrix;
                foreach (var view in views)
                {
                    if (!view.TryGetSurface(eye, nearCorner, frustum, out Matrix4x4 surface, out bool atDoor, visibilityCamera))
                        continue;
                    if (!view.PreparePrimarySurface(worldToClip, surface, atDoor || main.stereoEnabled, out bool reduced)) continue;
                    if (!flashlightPrepared)
                    {
                        beam = PrepareFlashlight(flashlight);
                        if (beam)
                            flashlight.enabled = false;
                        flashlightPrepared = true;
                    }
                    rendered.Add(view);
                    view.Draw(main, projection, eye, viewRotation, nearCorner, surface, atDoor, panels, beam, fog, targets,
                        reduced: reduced);
                }
            }
            if (mappedEye && beam)
                beam.enabled = true;
        }
        finally
        {
            if (!mappedEye && flashlight)
                flashlight.enabled = flashlightWasEnabled;
        }
    }

    private bool ClipShiftedFlashlight(Light beam, Transform marker)
    {
        foreach (var view in views)
            if (view.HasEntry(marker))
                return view.ClipFlashlight(beam, shiftedFlashlightAperture);
        return false;
    }

    private bool TryFindCameraSide(Vector3 eye, float nearCorner, out Crossing? ringSide, out NativeRaidPortal nativeSide,
        out NativeRaidPortal clamp)
    {
        ringSide = ring ? ring.CameraSide(eye, nearCorner) : null;
        nativeSide = !ring ? proceduralCameraSide?.Invoke(eye, nearCorner) : null;
        clamp = !ring && nativeSide == null ? proceduralCameraClamp?.Invoke(eye, nearCorner) : null;
        return ringSide.HasValue || nativeSide != null || clamp != null;
    }

    private void PrepareBudget(Camera main)
    {
        RenderTexture gameTarget = main.targetTexture;
        int width = Mathf.Max(1, gameTarget ? gameTarget.width : main.pixelWidth);
        int height = Mathf.Max(1, gameTarget ? gameTarget.height : main.pixelHeight);
        if (width == budgetWidth && height == budgetHeight)
            return;
        budgetWidth = width;
        budgetHeight = height;

        // Two fixed sizes for this viewport. Moving through a doorway only switches textures.
        float scale = Mathf.Min(.5f, Mathf.Min(512f / width, 288f / height));
        int nearWidth = Mathf.Max(1, Mathf.RoundToInt(width * scale));
        int nearHeight = Mathf.Max(1, Mathf.RoundToInt(height * scale));
        foreach (var view in views)
            view.PrepareBudgetTargets(nearWidth, nearHeight);
        if (!budgetCap)
        {
            budgetCap = new Texture2D(1, 1, TextureFormat.RGBA32, false) { name = "Contour-4 portal cap" };
            budgetCap.SetPixel(0, 0, new Color32(34, 41, 48, 255));
            budgetCap.Apply(false, true);
        }
        EnsurePortalFlashlight();
    }

    private void DrawBudgeted(Camera main, Matrix4x4 projection, Vector3 eye, Quaternion rotation, float nearCorner,
        Plane[] planes, Light flashlight, Light shiftedBeam, Fog fog, bool mappedEye)
    {
        int frame = Time.frameCount;
        Matrix4x4 worldToClip = projection * main.worldToCameraMatrix;
        Camera visibilityCamera = shiftedEye ? null : main;
        var light = new FlashlightAppearance(mappedEye ? shiftedBeam : flashlight, mappedEye);
        View selected = null;
        BudgetPriority best = default;
        foreach (var host in active)
        {
            host.visible.Clear();
            foreach (var view in host.views)
            {
                if (!view.TryGetSurface(eye, nearCorner, planes, out Matrix4x4 surface, out bool atDoor, visibilityCamera))
                    continue;
                float coverage = atDoor ? 1 : ScreenCoverage(worldToClip * surface);
                int age = view.CacheAge(frame);
                bool lightChanged = view.FlashlightChanged(light);
                bool bodyAtDoor = host.playerPresentation?.ChangedAt(view.EntryMarker) == true ||
                    host.cargoPresentation?.ChangedAt(view.EntryMarker) == true;
                host.visible.Add(new VisibleSurface(view, surface, atDoor, coverage));
                var priority = new BudgetPriority(bodyAtDoor || atDoor && (lightChanged ||
                    !view.HasCompatibleImage(eye, rotation, projection, age, true, light)), lightChanged, age, coverage);
                if (selected != null && !priority.Beats(best))
                    continue;
                selected = view;
                best = priority;
            }
        }

        bool refresh = selected != null && lastBudgetRender != frame;
        Light beam = shiftedBeam;
        if (refresh && !mappedEye)
        {
            beam = PrepareFlashlight(flashlight);
            if (beam)
                flashlight.enabled = false;
        }

        foreach (var host in active)
        {
            foreach (var item in host.visible)
            {
                if (refresh && item.View == selected)
                {
                    lastBudgetRender = frame;
                    item.View.RefreshBudgeted(main, projection, eye, rotation, nearCorner,
                        item.Coverage >= .08f, beam, fog, host.budgetCap, frame, light);
                }
                item.View.DrawBudgetedPanel(main, eye, rotation, projection, item.Surface, item.AtDoor,
                    host.panels, host.budgetCap, frame, light);
            }
        }
    }

    private static float ScreenCoverage(Matrix4x4 clip)
    {
        float left = 1, right = -1, bottom = 1, top = -1;
        for (int corner = 0; corner < 4; corner++)
        {
            Vector4 point = clip * new Vector4((corner & 1) == 0 ? -.5f : .5f, (corner & 2) == 0 ? -.5f : .5f, 0, 1);
            float divisor = Mathf.Max(.0001f, point.w);
            float x = Mathf.Clamp(point.x / divisor, -1, 1);
            float y = Mathf.Clamp(point.y / divisor, -1, 1);
            left = Mathf.Min(left, x);
            right = Mathf.Max(right, x);
            bottom = Mathf.Min(bottom, y);
            top = Mathf.Max(top, y);
        }
        return (right - left) * (top - bottom) * .25f;
    }

    private readonly struct VisibleSurface
    {
        internal readonly View View;
        internal readonly Matrix4x4 Surface;
        internal readonly bool AtDoor;
        internal readonly float Coverage;

        internal VisibleSurface(View view, Matrix4x4 surface, bool atDoor, float coverage)
        {
            View = view;
            Surface = surface;
            AtDoor = atDoor;
            Coverage = coverage;
        }
    }

    private readonly struct BudgetPriority
    {
        private readonly bool urgent;
        private readonly bool lightChanged;
        private readonly int age;
        private readonly float coverage;

        internal BudgetPriority(bool urgent, bool lightChanged, int age, float coverage)
        {
            this.urgent = urgent;
            this.lightChanged = lightChanged;
            this.age = age;
            this.coverage = coverage;
        }

        internal bool Beats(BudgetPriority best)
        {
            if (urgent != best.urgent)
                return urgent;
            bool due = age >= 3;
            bool bestDue = best.age >= 3;
            if (due != bestDue)
                return due;
            if (due && age != best.age)
                return age > best.age;
            if (lightChanged != best.lightChanged)
                return lightChanged;
            return coverage > best.coverage;
        }
    }

    private readonly struct FlashlightAppearance
    {
        internal readonly bool On;
        private readonly Vector3 position;
        private readonly Quaternion rotation;
        private readonly Color color;
        private readonly Texture cookie;
        private readonly float intensity, range, angle;

        internal FlashlightAppearance(Light light, bool shifted)
        {
            this = default;
            On = light && (shifted || light.isActiveAndEnabled);
            if (!On)
                return;
            Transform pose = light.transform;
            position = pose.position;
            rotation = pose.rotation;
            color = light.color;
            cookie = light.cookie;
            intensity = light.intensity;
            range = light.range;
            angle = light.spotAngle;
        }

        internal bool Changed(FlashlightAppearance previous) => On != previous.On || On &&
            ((position - previous.position).sqrMagnitude > .01f ||
             Mathf.Abs(Quaternion.Dot(rotation, previous.rotation)) < .9997f ||
             color != previous.color || cookie != previous.cookie ||
             Mathf.Abs(intensity - previous.intensity) > .01f ||
             Mathf.Abs(range - previous.range) > .05f || Mathf.Abs(angle - previous.angle) > .2f);
    }

    private void RestoreMainView(Camera main)
    {
        if (main != source)
            return;
        playerPresentation?.EndFrame();
        foreach (var view in rendered)
            view.ReturnTarget(targets);
        rendered.Clear();
        if (!shiftedEye)
            return;
        shiftedEye = false;
        if (wasDefaultView)
            source.ResetWorldToCameraMatrix();
        else
            source.worldToCameraMatrix = originalMainView;
        if (clippedArrival)
        {
            clippedArrival = false;
            if (wasDefaultProjection) source.ResetProjectionMatrix();
            else source.projectionMatrix = originalProjection;
        }
        if (shiftedFlashlight)
            shiftedFlashlight.enabled = true;
        shiftedFlashlight = null;
        if (portalFlashlight)
            portalFlashlight.enabled = false;
    }

    private void ClipArrivalView(Camera main, Matrix4x4 projection, Transform mouth, float blend, float depth)
    {
        originalProjection = projection;
        wasDefaultProjection = projection == Matrix4x4.Perspective(main.fieldOfView, main.aspect,
            main.nearClipPlane, main.farClipPlane);
        clippedArrival = true;
        Matrix4x4 clipped = main.CalculateObliqueMatrix(ApertureClipPlane(main.worldToCameraMatrix,
            mouth.position, -mouth.forward, depth));
        main.projectionMatrix = BlendArrivalProjection(projection, clipped, blend);
    }

    private static Matrix4x4 BlendArrivalProjection(Matrix4x4 projection, Matrix4x4 clipped, float blend)
    {
        projection.SetRow(2, Vector4.LerpUnclamped(projection.GetRow(2), clipped.GetRow(2), blend));
        return projection;
    }

    private static Vector4 ApertureClipPlane(Matrix4x4 worldToCamera, Vector3 center, Vector3 inward, float depth)
    {
        Vector3 normal = worldToCamera.MultiplyVector(inward).normalized;
        Vector3 point = worldToCamera.MultiplyPoint(center + inward * depth);
        return new Vector4(normal.x, normal.y, normal.z, -Vector3.Dot(normal, point));
    }

    internal Vector3 UnshiftedEye(Camera camera)
    {
        foreach (var host in active)
            if (host.shiftedEye && host.source == camera)
                return host.originalEye;
        return camera.cameraToWorldMatrix.GetColumn(3);
    }

    private static Matrix4x4 WorldToCamera(Vector3 eye, Quaternion rotation) =>
        Matrix4x4.Scale(new Vector3(1, 1, -1)) * Matrix4x4.TRS(eye, rotation, Vector3.one).inverse;

    private static bool TryProjectedBounds(Matrix4x4 clip, out Rect bounds)
    {
        bounds = default;
        Vector2 low = new(float.PositiveInfinity, float.PositiveInfinity);
        Vector2 high = new(float.NegativeInfinity, float.NegativeInfinity);
        for (int corner = 0; corner < 4; corner++)
        {
            Vector4 point = clip * new Vector4((corner & 1) == 0 ? -.5f : .5f, (corner & 2) == 0 ? -.5f : .5f, 0, 1);
            if (!float.IsFinite(point.w) || point.w < .001f) return false;
            Vector2 uv = new(point.x / point.w, point.y / point.w);
            if (!float.IsFinite(uv.x) || !float.IsFinite(uv.y)) return false;
            low = Vector2.Min(low, uv);
            high = Vector2.Max(high, uv);
        }
        bounds = Rect.MinMaxRect(low.x, low.y, high.x, high.y);
        return true;
    }

    private static bool InsetPrimaryFootprint(Rect bounds, bool previouslyReduced, out bool reduced)
    {
        reduced = false;
        // Leave a small raster border for a panel that clips the view edge.
        if (bounds.xMin > 1.002f || bounds.xMax < -1.002f || bounds.yMin > 1.002f || bounds.yMax < -1.002f)
            return false;
        float width = Mathf.Clamp(bounds.xMax, -1f, 1f) - Mathf.Clamp(bounds.xMin, -1f, 1f);
        float height = Mathf.Clamp(bounds.yMax, -1f, 1f) - Mathf.Clamp(bounds.yMin, -1f, 1f);
        reduced = width <= 1.5f && height <= 1.5f && width * height * .25f <= (previouslyReduced ? .24f : .18f);
        return true;
    }

    private static bool NearDefaultView(Matrix4x4 view, Transform camera)
    {
        Matrix4x4 native = WorldToCamera(camera.position, camera.rotation);
        for (int index = 0; index < 16; index++)
            if (Mathf.Abs(view[index] - native[index]) > .0005f)
                return false;
        return true;
    }

    private void EnsurePortalFlashlight()
    {
        if (!portalFlashlight)
        {
            var helper = new GameObject("Contour-4 portal flashlight");
            helper.SetActive(false);
            portalFlashlight = helper.AddComponent<Light>();
            portalFlashlight.enabled = false;
            helper.SetActive(true);
        }

    }

    private Light PrepareFlashlight(Light native)
    {
        if (!native || !native.isActiveAndEnabled)
            return null;
        EnsurePortalFlashlight();

        // The game owns the native flashlight pose. The portal camera needs a light with its own world transform.
        Light beam = portalFlashlight;
        beam.transform.SetPositionAndRotation(native.transform.position, native.transform.rotation);
        beam.gameObject.layer = native.gameObject.layer;
        beam.type = native.type;
        beam.color = native.color;
        beam.colorTemperature = native.colorTemperature;
        beam.useColorTemperature = native.useColorTemperature;
        beam.intensity = native.intensity;
        beam.range = native.range;
        beam.spotAngle = native.spotAngle;
        beam.innerSpotAngle = native.innerSpotAngle;
        beam.cullingMask = native.cullingMask;
        beam.renderingLayerMask = native.renderingLayerMask;
        beam.renderMode = native.renderMode;
        beam.cookie = native.cookie;
        beam.cookieSize2D = native.cookieSize2D;
        beam.shadows = native.shadows;
        beam.shadowStrength = native.shadowStrength;
        beam.shadowBias = native.shadowBias;
        beam.shadowNormalBias = native.shadowNormalBias;
        beam.shadowNearPlane = native.shadowNearPlane;
        beam.shadowResolution = native.shadowResolution;
        beam.shadowCustomResolution = native.shadowCustomResolution;
        beam.lightShadowCasterMode = native.lightShadowCasterMode;
        return beam;
    }

    private void OnDisable()
    {
        ClearDoorArrival();
        tracedDoor = null;
        previousDoorFrame = default;
        cargoPresentation?.Clear();
        playerPresentation?.Clear();
        if (!listening)
            return;
        listening = false;
        active.Remove(this);
        Camera.onPreCull -= RenderPortals;
        Camera.onPostRender -= RestoreMainView;
        if (source)
        {
            RestoreMainView(source);
            source.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha, panels);
        }
        source = null;
        panels.Clear();
    }

    private void OnDestroy()
    {
        OnDisable();
        panels?.Dispose();
        foreach (var view in views)
            view.Dispose();
        targets.Dispose();
        if (budgetCap)
            Destroy(budgetCap);
        if (portalFlashlight)
            Destroy(portalFlashlight.gameObject);
        shiftedFlashlightAperture.Dispose();
    }

    internal sealed class Aperture
    {
        private readonly PortalEnd ring;
        private readonly float width;
        private readonly float height;
        internal Transform Marker { get; }
        internal Transform Room { get; }
        internal string RoomId { get; }
        internal bool Upper { get; }
        internal float Width => ring != null ? ring.Width : width;
        internal float Height => ring != null ? ring.Height : height;
        internal Vector3 Center => ring != null ? ring.Center : Marker.position;
        // A compound door can share its exact plane with the perpendicular room's deck.
        internal Vector3 PanelCenter => Center - Normal * PanelDepthBias(DoorInset);
        internal Quaternion Orientation => ring != null ? ring.Orientation : Marker.rotation;
        internal Vector3 Normal => ring != null ? ring.Normal : Marker.forward;
        internal Vector3 ScreenUp => ring != null ? ring.ScreenUp : Marker.up;
        internal float DoorInset { get; }

        internal Aperture(PortalEnd ring)
        {
            this.ring = ring;
            Marker = ring.Marker;
            Room = ring.Room;
            Upper = ring.Upper;
        }

        internal Aperture(Transform marker, string roomId, float width, float height, bool upper, float doorInset = 0f)
        {
            Marker = marker;
            RoomId = roomId;
            this.width = width;
            this.height = height;
            Upper = upper;
            DoorInset = doorInset;
        }

        internal bool SharesRoom(Aperture other) => RoomId != null ? RoomId == other.RoomId : other.RoomId == null && Room == other.Room;

        internal bool NearAperture(Vector3 point)
        {
            if (ring != null)
                return ring.NearAperture(point);
            Vector3 local = Quaternion.Inverse(Orientation) * (point - Center);
            return Mathf.Abs(local.x) <= Width * .5f + .75f && Mathf.Abs(local.y) <= Height * .5f + .75f &&
                Mathf.Abs(local.z) <= 2.5f;
        }
    }

    // A render target is kept until the camera that composites it finishes. One small pool
    // serves the visible views, so crossing a previously unseen door doesn't allocate a new
    // full-screen color and depth texture just for that doorway.
    private sealed class TargetPool
    {
        private readonly Stack<Target> free = new();
        private readonly Stack<Target> halfSize = new();
        private int width, height;

        internal void Prepare(Camera source, bool hasInsetDoors)
        {
            RenderTexture gameTarget = source.targetTexture;
            int nextWidth = Mathf.Max(1, gameTarget ? gameTarget.width : source.pixelWidth);
            int nextHeight = Mathf.Max(1, gameTarget ? gameTarget.height : source.pixelHeight);
            if (nextWidth == width && nextHeight == height)
                return;

            Dispose();
            width = nextWidth;
            height = nextHeight;
            // Provision two main views and one nested view before the player reaches a door.
            while (free.Count < 3)
                free.Push(new Target(width, height));
            if (hasInsetDoors)
                halfSize.Push(NewHalfSize());
        }

        private Target NewHalfSize() => new(Mathf.Max(1, (width + 1) / 2), Mathf.Max(1, (height + 1) / 2), reduced: true);

        internal Target Take(bool reduced)
        {
            if (reduced) return halfSize.Count == 0 ? NewHalfSize() : halfSize.Pop();
            return free.Count == 0 ? new Target(width, height) : free.Pop();
        }

        internal void Return(Target target) => (target.Reduced ? halfSize : free).Push(target);

        internal void Dispose()
        {
            while (free.Count > 0)
                free.Pop().Dispose();
            while (halfSize.Count > 0)
                halfSize.Pop().Dispose();
        }
    }

    private sealed class Target
    {
        internal readonly RenderTexture Color;
        internal readonly RenderTexture Depth;
        internal readonly RenderTexture FogCopy;
        internal readonly bool Reduced;

        internal Target(int width, int height, bool persistent = false, bool reduced = false)
        {
            Reduced = reduced;
            Color = new RenderTexture(width, height, 0) { name = "Contour-4 portal view" };
            Depth = new RenderTexture(width, height, 24, RenderTextureFormat.Depth)
            {
                name = "Contour-4 portal depth",
                filterMode = FilterMode.Point
            };
            Color.Create();
            Depth.Create();
            if (persistent)
            {
                FogCopy = new RenderTexture(Color.descriptor) { name = "Contour-4 portal fog", filterMode = FilterMode.Point };
                FogCopy.Create();
            }
        }

        internal void Dispose()
        {
            Color.Release();
            Object.Destroy(Color);
            Depth.Release();
            Object.Destroy(Depth);
            if (FogCopy)
            {
                FogCopy.Release();
                Object.Destroy(FogCopy);
            }
        }
    }

    private sealed class View
    {
        private readonly Aperture entry;
        private readonly Aperture exit;
        private readonly Transform cameraParent;
        private readonly Material material;
        private readonly Mesh mesh;
        private readonly Bounds meshBounds;
        private readonly List<View> nestedViews = new();
        private readonly List<View> renderedNested = new();
        private readonly MaterialPropertyBlock nearSurface = new();
        private readonly PortalFlashlightAperture flashlightAperture = new();
        private readonly Plane[] nestedFrustum = new Plane[6];
        private readonly CommandBuffer overlays = new() { name = "Contour-4 portal effects and surfaces" };
        private static readonly int FogCopy = Shader.PropertyToID("_Contour4PortalFogCopy");
        private readonly Camera camera;
        private Target target;
        private Target budgetNear;
        private Target budgetFar;
        private Target cachedBudget;
        private Vector3 cachedEye;
        private Quaternion cachedRotation;
        private int cachedFrame;
        private Vector2 cachedProjectionScale;
        private FlashlightAppearance cachedFlashlight;
        private readonly Material fogMaterial;
        private bool usesReducedPrimary;

        internal View(Transform cameraParent, Mesh mesh, Aperture entry, Aperture exit)
        {
            this.cameraParent = cameraParent;
            this.mesh = mesh;
            meshBounds = mesh.bounds;
            this.entry = entry;
            this.exit = exit;
            material = new Material(Contour4.PortalShader);
            fogMaterial = new Material(Contour4.PortalShader);
            var helper = new GameObject("Contour-4 portal camera");
            helper.transform.SetParent(cameraParent, false);
            camera = helper.AddComponent<Camera>();
            camera.enabled = false;
            camera.AddCommandBuffer(CameraEvent.BeforeForwardAlpha, overlays);
        }

        internal void PrepareNestedViews(IReadOnlyList<View> available)
        {
            foreach (var next in available)
            {
                if (next.entry.SharesRoom(exit) && next.entry.Marker != exit.Marker)
                    nestedViews.Add(new View(cameraParent, mesh, next.entry, next.exit));
            }
        }

        internal bool PreparePrimarySurface(Matrix4x4 worldToClip, Matrix4x4 surface, bool fullView, out bool reduced)
        {
            reduced = false;
            if (entry.DoorInset <= 0f || fullView || !TryProjectedBounds(worldToClip * surface, out Rect bounds))
            {
                usesReducedPrimary = false;
                return true;
            }

            bool visible = InsetPrimaryFootprint(bounds, usesReducedPrimary, out reduced);
            usesReducedPrimary = reduced;
            return visible;
        }

        internal void Draw(Camera source, Matrix4x4 projection, Vector3 eye, Quaternion viewRotation, float nearCorner,
            Matrix4x4 surface, bool atDoor, CommandBuffer panels, Light flashlight, Fog fog, TargetPool targets,
            bool reduced = false, bool nested = false)
        {
            target = targets.Take(reduced);
            Rect? sampled = null;
            if (nestedViews.Count > 0 && !atDoor &&
                TryProjectedBounds(projection * source.worldToCameraMatrix * surface, out Rect bounds))
            {
                // Leave one texel of room on each side for the panel's bilinear sample.
                float x = 2f / target.Color.width, y = 2f / target.Color.height;
                sampled = Rect.MinMaxRect(bounds.xMin - x, bounds.yMin - y, bounds.xMax + x, bounds.yMax + y);
            }
            RenderView(source, projection, eye, viewRotation, nearCorner, flashlight, fog, targets, null, sampled, nested);
            DrawPanel(source, eye, surface, atDoor, panels, target.Color);
        }

        internal void PrepareBudgetTargets(int width, int height)
        {
            budgetNear?.Dispose();
            budgetFar?.Dispose();
            budgetNear = new Target(width, height, true);
            budgetFar = new Target(Mathf.Max(1, width / 2), Mathf.Max(1, height / 2), true);
            cachedBudget = null;
        }

        internal int CacheAge(int frame) => cachedBudget != null ? frame - cachedFrame : int.MaxValue;

        internal Transform EntryMarker => entry.Marker;

        internal bool HasEntry(Transform marker) => entry.Marker == marker;

        internal bool ClipFlashlight(Light light, PortalFlashlightAperture aperture) => aperture.Apply(light, entry, exit);

        internal bool FlashlightChanged(FlashlightAppearance light) => light.Changed(cachedFlashlight);

        internal bool HasCompatibleImage(Vector3 eye, Quaternion rotation, Matrix4x4 projection, int age, bool atDoor,
            FlashlightAppearance light) =>
            age <= 8 && light.On == cachedFlashlight.On && cachedBudget.Color.IsCreated() &&
            (eye - cachedEye).sqrMagnitude <= (atDoor ? .0225f : .2025f) &&
            Mathf.Abs(Quaternion.Dot(rotation, cachedRotation)) >= (atDoor ? .99905f : .9945f) &&
            (new Vector2(projection.m00, projection.m11) - cachedProjectionScale).sqrMagnitude <= .0025f;

        internal void RefreshBudgeted(Camera source, Matrix4x4 projection, Vector3 eye, Quaternion rotation,
            float nearCorner, bool large, Light flashlight, Fog fog, Texture cap, int frame, FlashlightAppearance light)
        {
            target = large ? budgetNear : budgetFar;
            cachedBudget = null;
            try
            {
                RenderView(source, projection, eye, rotation, nearCorner, flashlight, fog, null, cap);
                cachedBudget = target;
                cachedEye = eye;
                cachedRotation = rotation;
                cachedFrame = frame;
                cachedFlashlight = light;
                cachedProjectionScale = new Vector2(projection.m00, projection.m11);
            }
            finally
            {
                camera.targetTexture = null;
                target = null;
            }
        }

        internal void DrawBudgetedPanel(Camera source, Vector3 eye, Quaternion rotation, Matrix4x4 projection,
            Matrix4x4 surface, bool atDoor, CommandBuffer panels, Texture cap, int frame, FlashlightAppearance light) =>
            DrawPanel(source, eye, surface, atDoor, panels,
                HasCompatibleImage(eye, rotation, projection, CacheAge(frame), atDoor, light) ? cachedBudget.Color : cap);

        private void RenderView(Camera source, Matrix4x4 projection, Vector3 eye, Quaternion viewRotation,
            float nearCorner, Light flashlight, Fog fog, TargetPool targets, Texture cap, Rect? sampled = null, bool nested = false)
        {
            PrepareCamera(source);
            var pose = camera.transform;
            Vector3 entryCenter = entry.Center;
            Vector3 exitCenter = exit.Center;
            var mapping = PortalMapping.Between(entryCenter, entry.Orientation, exitCenter, exit.Orientation);
            Quaternion rotation = mapping.Rotation;
            pose.SetPositionAndRotation(mapping.MapPoint(eye), rotation * viewRotation);
            float clipDepth = exit.Upper ? .035f : DoorClipDepth;
            camera.projectionMatrix = projection;
            camera.projectionMatrix = camera.CalculateObliqueMatrix(
                ApertureClipPlane(camera.worldToCameraMatrix, exitCenter, -exit.Normal, clipDepth));
            Render(projection, nearCorner, flashlight, fog, targets, cap, rotation, entryCenter, exitCenter, sampled, nested);
        }

        private void DrawPanel(Camera source, Vector3 eye, Matrix4x4 surface, bool atDoor, CommandBuffer panels, Texture image)
        {
            material.mainTexture = image;
            panels.DrawMesh(mesh, surface, material, 0, 0);
            if (atDoor)
                DrawNearSurface(source, eye, panels);
        }

        private void DrawNearSurface(Camera source, Vector3 eye, CommandBuffer panels)
        {
            Matrix4x4 projection = GL.GetGPUProjectionMatrix(source.projectionMatrix, source.targetTexture);
            nearSurface.SetMatrix("_PortalClipToWorld", (projection * source.worldToCameraMatrix).inverse);
            nearSurface.SetVector("_PortalEye", eye);
            nearSurface.SetVector("_PortalCenter", entry.Center);
            nearSurface.SetVector("_PortalNormal", entry.Normal);
            nearSurface.SetVector("_PortalRight", entry.Orientation * Vector3.right);
            nearSurface.SetVector("_PortalUp", entry.ScreenUp);
            nearSurface.SetVector("_PortalHalfSize", new Vector4(entry.Width * .5f, entry.Height * .5f, 0, 0));
            panels.DrawMesh(mesh, Matrix4x4.identity, material, 0, 2, nearSurface);
        }

        internal bool TryGetSurface(Vector3 eye, float nearCorner, Plane[] frustum, out Matrix4x4 surface, out bool atDoor,
            Camera visibilityCamera = null)
        {
            surface = default;
            atDoor = false;
            if (!entry.Marker || !exit.Marker)
                return false;
            float eyeDepth = Vector3.Dot(eye - entry.Center, entry.Normal);
            atDoor = !entry.Upper && eyeDepth >= -nearCorner && entry.NearAperture(eye);
            if (eyeDepth > 0)
                return false;
            Vector3 center = entry.PanelCenter;
            Quaternion orientation = entry.Orientation;
            Vector3 right = orientation * Vector3.right * entry.Width;
            Vector3 up = orientation * Vector3.up * entry.Height;
            Vector3 size = new(Mathf.Abs(right.x) + Mathf.Abs(up.x), Mathf.Abs(right.y) + Mathf.Abs(up.y),
                Mathf.Abs(right.z) + Mathf.Abs(up.z));
            if (!atDoor && !GeometryUtility.TestPlanesAABB(frustum, new Bounds(center, size + Vector3.one * .1f)))
                return false;
            surface = Matrix4x4.TRS(center, orientation, new Vector3(entry.Width, entry.Height, 1));
            return !atDoor || eyeDepth >= -.001f || !visibilityCamera ||
                !HiddenFromMainCamera(visibilityCamera, surface, meshBounds, entry.Normal);
        }

        private static bool HiddenFromMainCamera(Camera source, Matrix4x4 surface, Bounds meshBounds, Vector3 normal)
        {
            if (source.orthographic || source.stereoEnabled || !Finite(surface)) return false;
            float fieldOfView = source.fieldOfView;
            float aspect = source.aspect;
            float near = source.nearClipPlane;
            float far = source.farClipPlane;
            if (!(fieldOfView > 0f && fieldOfView < 180f && aspect > 0f && near > 0f && far > near) ||
                !float.IsFinite(aspect) || !float.IsFinite(far))
                return false;
            Matrix4x4 projection = source.projectionMatrix;
            if (!StockPerspective(projection, Matrix4x4.Perspective(fieldOfView, aspect, near, far)))
                return false;

            Matrix4x4 view = source.worldToCameraMatrix;
            Matrix4x4 inverse = source.cameraToWorldMatrix;
            Transform pose = source.transform;
            if (!pose.lossyScale.Equals(Vector3.one) || !RigidView(view) || !RigidView(inverse))
                return false;
            if (!view.Equals(WorldToCamera(pose.position, pose.rotation)) &&
                !view.Equals(Matrix4x4.Scale(new Vector3(1f, 1f, -1f)) * pose.worldToLocalMatrix))
                return false;

            // The conventional projection gives clip W = -view Z. Bound that value over
            // the complete mesh used by DrawPanel, including the current surface scale.
            Vector4 depth = -(view * surface).GetRow(2);
            var gradient = new Vector3(depth.x, depth.y, depth.z);
            var extent = new Vector3(Mathf.Abs(depth.x), Mathf.Abs(depth.y), Mathf.Abs(depth.z));
            float furthest = Vector3.Dot(gradient, meshBounds.center) + depth.w + Vector3.Dot(extent, meshBounds.extents);
            if (!float.IsFinite(furthest) || furthest >= -.002f) return false;

            // The near pass rejects rays pointing away from the aperture before applying its
            // width or ScreenUp. These are the extrema over the four perspective corner rays.
            float facing = -Vector3.Dot(normal, inverse.GetColumn(2)) +
                Mathf.Abs(Vector3.Dot(normal, inverse.GetColumn(0)) / projection.m00) +
                Mathf.Abs(Vector3.Dot(normal, inverse.GetColumn(1)) / projection.m11);
            return float.IsFinite(facing) && facing < -.002f;
        }

        private static bool StockPerspective(Matrix4x4 projection, Matrix4x4 stock)
        {
            if (!Finite(projection) || !Finite(stock) || projection.m00 <= 0f || projection.m11 <= 0f ||
                projection.m22 > -1f || projection.m23 >= 0f || projection.m32 != -1f ||
                projection.m01 != 0f || projection.m02 != 0f || projection.m03 != 0f ||
                projection.m10 != 0f || projection.m12 != 0f || projection.m13 != 0f ||
                projection.m20 != 0f || projection.m21 != 0f ||
                projection.m30 != 0f || projection.m31 != 0f || projection.m33 != 0f)
                return false;
            const float tolerance = .00001f;
            return Mathf.Abs(projection.m00 - stock.m00) <= tolerance &&
                Mathf.Abs(projection.m11 - stock.m11) <= tolerance &&
                Mathf.Abs(projection.m22 - stock.m22) <= tolerance &&
                Mathf.Abs(projection.m23 - stock.m23) <= tolerance;
        }

        private static bool RigidView(Matrix4x4 view)
        {
            if (!Finite(view) || view.m30 != 0f || view.m31 != 0f || view.m32 != 0f || view.m33 != 1f)
                return false;
            Vector3 x = view.GetRow(0), y = view.GetRow(1), z = view.GetRow(2);
            const float tolerance = .00001f;
            return Mathf.Abs(x.sqrMagnitude - 1f) <= tolerance &&
                Mathf.Abs(y.sqrMagnitude - 1f) <= tolerance &&
                Mathf.Abs(z.sqrMagnitude - 1f) <= tolerance &&
                Mathf.Abs(Vector3.Dot(x, y)) <= tolerance &&
                Mathf.Abs(Vector3.Dot(x, z)) <= tolerance &&
                Mathf.Abs(Vector3.Dot(y, z)) <= tolerance;
        }

        private static bool Finite(Matrix4x4 matrix)
        {
            for (int i = 0; i < 16; i++)
                if (!float.IsFinite(matrix[i])) return false;
            return true;
        }

        private void Render(Matrix4x4 projection, float nearCorner, Light flashlight, Fog fog, TargetPool targets,
            Texture cap, Quaternion rotation, Vector3 entryCenter, Vector3 exitCenter, Rect? sampled, bool nested)
        {
            overlays.Clear();
            if (fog != null)
                AddFog(fog);

            Transform lightPose = flashlight ? flashlight.transform : null;
            bool lightWasEnabled = flashlight && flashlight.enabled;
            Vector3 oldPosition = lightPose ? lightPose.position : default;
            Quaternion oldRotation = lightPose ? lightPose.rotation : default;
            Texture oldCookie = flashlight ? flashlight.cookie : null;
            LightRenderMode oldRenderMode = flashlight ? flashlight.renderMode : default;
            bool fogWasEnabled = RenderSettings.fog;
            try
            {
                bool lightPasses = flashlight && ClipFlashlight(flashlight, flashlightAperture);
                if (lightPose)
                {
                    if (lightPasses)
                        lightPose.SetPositionAndRotation(exitCenter + rotation * (oldPosition - entryCenter), rotation * oldRotation);
                    flashlight.enabled = lightPasses;
                }
                if (nestedViews.Count > 0)
                    DrawNested(projection, nearCorner, lightPasses ? flashlight : null, fog, targets, cap, sampled);
                if (fog != null)
                    RenderSettings.fog = false;
                long renderStarted = RaidFrameDiagnostics.BeginPortalRender();
                try { camera.Render(); }
                finally
                {
                    if (renderStarted != 0)
                        RaidFrameDiagnostics.EndPortalRender(renderStarted, nested, target.Color.width, target.Color.height, target.Reduced);
                }
            }
            finally
            {
                foreach (var child in renderedNested)
                    child.ReturnTarget(targets);
                renderedNested.Clear();
                if (lightPose)
                {
                    lightPose.SetPositionAndRotation(oldPosition, oldRotation);
                    flashlight.cookie = oldCookie;
                    flashlight.renderMode = oldRenderMode;
                    flashlight.enabled = lightWasEnabled;
                }
                if (fog != null)
                    RenderSettings.fog = fogWasEnabled;
            }
        }

        private void AddFog(Fog fog)
        {
            Color color = RenderSettings.fogColor;
            fogMaterial.SetVector("_PortalFogColor", QualitySettings.activeColorSpace == ColorSpace.Linear ? color.linear : color);
            fogMaterial.SetVector("_PortalFogSettings", new Vector4(RenderSettings.fogStartDistance,
                RenderSettings.fogEndDistance, RenderSettings.fogDensity, fog.excludeSkybox ? 1 : 0));
            fogMaterial.SetFloat("_PortalNear", camera.nearClipPlane);
            fogMaterial.SetFloat("_FogMode", (int)RenderSettings.fogMode);
            fogMaterial.SetTexture("_PortalDepth", target.Depth);
            fogMaterial.SetMatrix("_PortalInverseProjection", GL.GetGPUProjectionMatrix(camera.projectionMatrix, true).inverse);
            // Apply opaque fog before compositing the next portal and drawing transparent geometry.
            if (target.FogCopy)
            {
                overlays.Blit(target.Color, target.FogCopy);
                overlays.Blit(target.FogCopy, target.Color, fogMaterial, 1);
                overlays.SetRenderTarget(target.Color, target.Depth);
            }
            else
            {
                overlays.GetTemporaryRT(FogCopy, target.Color.descriptor, FilterMode.Point);
                overlays.Blit(target.Color, FogCopy);
                overlays.Blit(FogCopy, target.Color, fogMaterial, 1);
                overlays.SetRenderTarget(target.Color, target.Depth);
                overlays.ReleaseTemporaryRT(FogCopy);
            }
        }

        private void DrawNested(Matrix4x4 projection, float nearCorner, Light flashlight, Fog fog, TargetPool targets,
            Texture cap, Rect? sampled)
        {
            GeometryUtility.CalculateFrustumPlanes(camera, nestedFrustum);
            var pose = camera.transform;
            Matrix4x4 clip = camera.projectionMatrix * camera.worldToCameraMatrix;
            foreach (var nested in nestedViews)
            {
                if (!nested.TryGetSurface(pose.position, nearCorner, nestedFrustum, out Matrix4x4 surface, out bool atDoor))
                    continue;
                // The panel samples the same screen coordinates. With positive W, the projected
                // quad stays inside its corner bounds. The near pass needs the full view.
                if (!atDoor && sampled is Rect parent && TryProjectedBounds(clip * surface, out Rect child) &&
                    !parent.Overlaps(child)) continue;

                if (cap)
                    nested.DrawPanel(camera, pose.position, surface, atDoor, overlays, cap);
                else
                {
                    renderedNested.Add(nested);
                    nested.Draw(camera, projection, pose.position, pose.rotation, nearCorner, surface, atDoor,
                        overlays, flashlight, fog, targets, nested: true);
                }
            }
        }

        private void PrepareCamera(Camera source)
        {
            camera.CopyFrom(source);
            // Copy camera settings without inheriting any temporary main-camera view.
            camera.ResetWorldToCameraMatrix();
            camera.ResetCullingMatrix();
            camera.enabled = false; // The portal texture must be ready before the main camera draws the panel.
            camera.targetTexture = target.Color;
            camera.SetTargetBuffers(target.Color.colorBuffer, target.Depth.depthBuffer);
            camera.cullingMask = source.cullingMask;
            camera.aspect = source.aspect;
            camera.fieldOfView = source.fieldOfView;
            camera.farClipPlane = source.farClipPlane;
            camera.useOcclusionCulling = false;
            camera.allowMSAA = false;
            camera.rect = new Rect(0, 0, 1, 1);
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.stereoTargetEye = StereoTargetEyeMask.None;
        }

        internal void Dispose()
        {
            foreach (var nested in nestedViews)
                nested.Dispose();
            if (target != null)
                target.Dispose();
            budgetNear?.Dispose();
            budgetFar?.Dispose();
            flashlightAperture.Dispose();
            if (camera)
            {
                camera.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha, overlays);
                Object.Destroy(camera.gameObject);
            }
            overlays.Dispose();
            Object.Destroy(fogMaterial);
            Object.Destroy(material);
        }

        internal void ReturnTarget(TargetPool targets)
        {
            if (target == null)
                return;
            camera.targetTexture = null;
            material.mainTexture = null;
            targets.Return(target);
            target = null;
        }
    }
}
