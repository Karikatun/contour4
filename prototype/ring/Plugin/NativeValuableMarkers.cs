using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace SpaceJourney;

internal sealed partial class ProceduralRaidMap
{
    private readonly Dictionary<ValuableObject, MapValuable> valuableMarkers = new();
    private Transform valuableMarkerOverlay;

    private void ReleaseValuableMarkers()
    {
        valuableMarkers.Clear();
        valuableMarkerOverlay = null;
    }

    private void BindValuableMarkerOverlay(Transform overlay)
    {
        if (valuableMarkerOverlay == overlay) return;
        valuableMarkers.Clear();
        valuableMarkerOverlay = overlay;
        foreach (Transform child in overlay)
            if (child.TryGetComponent(out MapValuable marker) && marker.target && !valuableMarkers.ContainsKey(marker.target))
                TrackValuableMarker(marker);
    }

    private void TrackValuableMarker(MapValuable marker)
    {
        valuableMarkers[marker.target] = marker;
        if (!marker.TryGetComponent(out ValuableMarkerLifetime lifetime))
            lifetime = marker.gameObject.AddComponent<ValuableMarkerLifetime>();
        lifetime.Owner = this;
        lifetime.Target = marker.target;
        lifetime.Marker = marker;
    }

    private sealed class ValuableMarkerLifetime : MonoBehaviour
    {
        internal ProceduralRaidMap Owner;
        internal ValuableObject Target;
        internal MapValuable Marker;

        private void OnDestroy()
        {
            if (Owner && Owner.valuableMarkers.TryGetValue(Target, out MapValuable current) && ReferenceEquals(current, Marker))
                Owner.valuableMarkers.Remove(Target);
        }
    }

    [HarmonyPatch(typeof(Map), nameof(Map.AddValuable))]
    private static class NativeValuableAddPatch
    {
        [HarmonyPriority(Priority.Last)]
        private static bool Prefix(Map __instance, ValuableObject __0, out (ProceduralRaidMap Owner, int ChildCount) __state)
        {
            __state = default;
            var map = For(__instance);
            if (!map || map.setupFailed || !__0 || !__instance.OverLayerParent) return true;

            Transform overlay = __instance.OverLayerParent;
            map.BindValuableMarkerOverlay(overlay);
            // DiscoverRPC and scan mods can both add the same target before its marker starts.
            if (map.valuableMarkers.TryGetValue(__0, out MapValuable existing) && existing &&
                existing.target == __0 && existing.transform.parent == overlay)
                return false;

            __state = (map, overlay.childCount);
            return true;
        }

        private static void Postfix(Map __instance, ValuableObject __0, (ProceduralRaidMap Owner, int ChildCount) __state)
        {
            var (map, firstAdded) = __state;
            if (!map || !__0 || !__instance.OverLayerParent || map.valuableMarkerOverlay != __instance.OverLayerParent)
                return;

            Transform overlay = map.valuableMarkerOverlay;
            for (int index = firstAdded; index < overlay.childCount; index++)
            {
                if (!overlay.GetChild(index).TryGetComponent(out MapValuable added) || added.target != __0) continue;
                map.TrackValuableMarker(added);
                return;
            }
        }
    }
}
