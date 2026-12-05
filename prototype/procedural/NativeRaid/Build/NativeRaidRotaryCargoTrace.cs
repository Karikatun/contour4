using System.Collections.Generic;
using System.Linq;
using BepInEx.Logging;
using Contour4.NativeRaid.Runtime;
using Photon.Pun;
using UnityEngine;

namespace Contour4.NativeRaid;

internal sealed class NativeRaidRotaryCargoTrace
{
    private const float SampleInterval = .25f;
    private const float ThresholdReach = 1.5f;
    private const int MaxCarts = 2;
    private const int MaxCargoPerCart = 8;
    private readonly List<Rigidbody> nearby = new();
    private readonly HashSet<Rigidbody> basket = new();
    private readonly Collider[] basketBuffer = new Collider[32];
    private readonly Dictionary<Rigidbody, (bool Inside, bool Turning, int Items)> last = new();
    private float nextSample;

    internal void Observe(RaidQuotaRotaryCabin cabin, int seed, ManualLogSource log)
    {
        float time = Time.fixedTime;
        if (time < nextSample) return;
        nextSample = time + SampleInterval;
        nearby.Clear();
        cabin.TrackEntrants(nearby, body => body.GetComponentInChildren<PhysGrabCart>(), ThresholdReach);
        int written = 0;
        foreach (var root in nearby)
        {
            if (!root.TryGetComponent<PhysGrabObject>(out var actor)) continue;
            var cart = PortalCargoDoor.CartFor(actor);
            if (!PortalCargoDoor.IsValidCart(cart, root)) continue;
            basket.Clear();
            PortalCargoDoor.CaptureBasket(cart, root, basket, basketBuffer);
            var state = (Inside: cabin.ContainsCabin(root.worldCenterOfMass), Turning: cabin.IsTurning, Items: basket.Count);
            bool changed = !last.TryGetValue(root, out var previous) || previous != state;
            last[root] = state;
            if (!changed && !state.Turning && root.IsSleeping() && basket.All(item => item.IsSleeping()))
                continue;

            Transform rotor = cabin.Rotor;
            var items = basket.OrderBy(body => body.GetInstanceID()).Take(MaxCargoPerCart).Select(item =>
            {
                Vector3 fromCart = Quaternion.Inverse(root.rotation) * (item.worldCenterOfMass - root.worldCenterOfMass);
                Vector3 slip = item.linearVelocity - root.GetPointVelocity(item.worldCenterOfMass);
                return $"{Describe(cabin, item)} cartDelta={fromCart:F3} slip={rotor.InverseTransformDirection(slip):F3}";
            });
            string phase = state.Turning ? "turning" : state.Inside ? "parked" : "threshold";
            string role = !PhotonNetwork.InRoom ? "solo" : PhotonNetwork.IsMasterClient ? "host" : "guest";
            log.LogInfo($"[Contour4 Rotary Cargo] seed={seed} role={role} step={time:F3} phase={phase} " +
                $"atFar={cabin.AtFar} angle={Mathf.DeltaAngle(0f, rotor.localEulerAngles.z):F1} " +
                $"cart=[{Describe(cabin, root)}] basketOverlap={state.Items} cargo=[{string.Join(" | ", items)}]");
            if (++written >= MaxCarts) break;
        }
        foreach (var body in last.Keys.ToArray())
            if (!nearby.Contains(body)) last.Remove(body);
    }

    private static string Describe(RaidQuotaRotaryCabin cabin, Rigidbody body)
    {
        Transform rotor = cabin.Rotor;
        var view = body.GetComponent<PhotonView>();
        bool looseAuthority = body.TryGetComponent<PhysGrabObject>(out var actor) && CoopActorGravity.OwnsLooseObject(actor);
        return $"{body.name} id={body.GetInstanceID()} view={(view ? view.ViewID : 0)} owner={(view ? view.OwnerActorNr : 0)} " +
            $"localSim={looseAuthority} kinematic={body.isKinematic} inCabin={cabin.ContainsCabin(body.worldCenterOfMass)} " +
            $"pos={rotor.InverseTransformPoint(body.worldCenterOfMass):F3} rot={(Quaternion.Inverse(rotor.rotation) * body.rotation):F3} " +
            $"vel={rotor.InverseTransformDirection(body.linearVelocity):F3} angular={rotor.InverseTransformDirection(body.angularVelocity):F3}";
    }

    internal void Clear()
    {
        nearby.Clear();
        basket.Clear();
        last.Clear();
        nextSample = 0f;
    }
}
