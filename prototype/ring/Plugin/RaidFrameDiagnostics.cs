using System;
using System.Diagnostics;
using Contour4.NativeRaid;
using Photon.Pun;
using UnityEngine;

namespace SpaceJourney;

internal sealed class RaidFrameDiagnostics : MonoBehaviour
{
    private const double WindowSeconds = 10;
    private static RaidFrameDiagnostics active;

    private readonly float[] frameMs = new float[2048];
    private double windowStart;
    private double previousFrame;
    private int seed;
    private int frames;
    private RenderTally topLevel;
    private RenderTally nested;
    private bool renderedLastFrame;
    private int noPortalFrames;
    private float noPortalMaxMs;
    private int reducedTopLevel;
    private int doorTraceRenders;
    private bool started;

    internal static void Attach(GameObject owner, int raidSeed)
    {
        if (NativeRaidFeature.MapDiagnostics != null)
            owner.AddComponent<RaidFrameDiagnostics>().seed = raidSeed;
    }

    private void OnDisable()
    {
        if (ReferenceEquals(active, this))
            active = null;
        started = false;
        ClearWindow();
        renderedLastFrame = false;
    }

    internal static long BeginPortalRender() => active is null ? 0 : Stopwatch.GetTimestamp();

    internal static void RecordDoorTrace()
    {
        if (active is { } diagnostics) diagnostics.doorTraceRenders++;
    }

    internal static void EndPortalRender(long startedAt, bool nested, int width, int height, bool reduced)
    {
        if (startedAt == 0 || active is null)
            return;
        active.renderedLastFrame = true;
        if (nested)
            active.nested.Add(startedAt, width, height);
        else
        {
            active.topLevel.Add(startedAt, width, height);
            if (reduced) active.reducedTopLevel++;
        }
    }

    private void LateUpdate()
    {
        double now = Time.realtimeSinceStartupAsDouble;
        if (!started)
        {
            if (!SemiFunc.LevelGenDone())
                return;
            started = true;
            active = this;
            windowStart = previousFrame = now;
            return;
        }

        float frame = (float)((now - previousFrame) * 1000);
        frameMs[frames++] = frame;
        if (!renderedLastFrame)
        {
            noPortalFrames++;
            noPortalMaxMs = Mathf.Max(noPortalMaxMs, frame);
        }
        renderedLastFrame = false;
        previousFrame = now;
        double seconds = now - windowStart;
        if (seconds < WindowSeconds && frames < frameMs.Length)
            return;

        if (NativeRaidFeature.MapDiagnostics is { } diagnostics && seconds > 0)
        {
            Array.Sort(frameMs, 0, frames);
            double topLevelMs = topLevel.MsPerFrame(frames), nestedMs = nested.MsPerFrame(frames);
            string role = !GameManager.Multiplayer() ? "solo" : PhotonNetwork.IsMasterClient ? "host" : "client";
            int mirrorQuality = DataDirector.instance ? DataDirector.instance.SettingValueFetch(DataDirector.Setting.MirrorQuality) : -1;
            diagnostics.LogInfo(FormattableString.Invariant(
                $"[Contour4 Performance] seed={seed} role={role} seconds={seconds:F2} frames={frames} fps={frames / seconds:F1} frameMs.p50={Percentile(.50):F2} frameMs.p95={Percentile(.95):F2} frameMs.p99={Percentile(.99):F2} frameMs.max={frameMs[frames - 1]:F2} portalRenders={topLevel.Count + nested.Count} portalCameraCallMs/frame={topLevelMs + nestedMs:F2} portalTopRenders={topLevel.Count} portalTopReduced={reducedTopLevel} portalTopCameraCallMs/frame={topLevelMs:F2} portalTopPixels/frame={(double)topLevel.Pixels / frames:F0} portalNestedRenders={nested.Count} portalNestedCameraCallMs/frame={nestedMs:F2} portalNestedPixels/frame={(double)nested.Pixels / frames:F0} noPortalFrames={noPortalFrames} noPortalFrameMs.max={noPortalMaxMs:F2} doorTraceRenders={doorTraceRenders} screen={Screen.width}x{Screen.height} mirrorQuality={mirrorQuality} vSync={QualitySettings.vSyncCount} targetFps={Application.targetFrameRate}"));
        }

        windowStart = now;
        ClearWindow();
    }

    private void ClearWindow()
    {
        frames = 0;
        topLevel = nested = default;
        reducedTopLevel = noPortalFrames = doorTraceRenders = 0;
        noPortalMaxMs = 0f;
    }

    private float Percentile(double rank) => frameMs[(int)Math.Ceiling(frames * rank) - 1];

    private struct RenderTally
    {
        internal int Count;
        internal long Pixels;
        private long ticks;

        internal void Add(long startedAt, int width, int height)
        {
            ticks += Stopwatch.GetTimestamp() - startedAt;
            Pixels += (long)width * height;
            Count++;
        }

        internal double MsPerFrame(int frames) => ticks * 1000.0 / Stopwatch.Frequency / frames;
    }
}
