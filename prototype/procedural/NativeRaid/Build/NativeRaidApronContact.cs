using HarmonyLib;
using UnityEngine;

namespace Contour4.NativeRaid;

internal sealed class NativeRaidApronContact : MonoBehaviour
{
    private static readonly AccessTools.FieldRef<PlayerController, Collider> BodyCollider =
        AccessTools.FieldRefAccess<PlayerController, Collider>("col");
    private static readonly AccessTools.FieldRef<PlayerCollisionGrounded, bool> Grounded =
        AccessTools.FieldRefAccess<PlayerCollisionGrounded, bool>("Grounded");
    private readonly RaycastHit[] hits = new RaycastHit[16];
    private NativeRaidStartBay owner;
    private CapsuleCollider shape;
    private float nextSample;
    private double contactAt = double.NegativeInfinity;
    private ContactPoint contact;
    internal PlayerController Controller { get; private set; }

    internal static bool InApron(Transform root, Vector3 position)
    {
        Vector3 local = root.InverseTransformPoint(position);
        return Mathf.Abs(local.x) <= 7.65f && local.y is >= -.6f and <= 2.4f &&
            local.z is >= -10.15f and <= 1.25f;
    }

    internal void Bind(NativeRaidStartBay bay, PlayerController controller)
    {
        owner = bay;
        Controller = controller;
        shape = BodyCollider(controller) as CapsuleCollider;
        nextSample = 0f;
        contactAt = double.NegativeInfinity;
        enabled = true;
    }

    internal void Unbind(NativeRaidStartBay bay)
    {
        if (owner != bay) return;
        enabled = false;
        owner = null;
        Controller = null;
        shape = null;
        contact = default;
    }

    private void OnCollisionEnter(Collision collision) => Record(collision);
    private void OnCollisionStay(Collision collision) => Record(collision);

    private void Record(Collision collision)
    {
        if (!enabled || !owner || !shape || NativeRaidFeature.MapDiagnostics == null) return;
        Vector3 up = owner.transform.parent.up;
        double now = Time.fixedTimeAsDouble;
        for (int i = 0; i < collision.contactCount; i++)
        {
            ContactPoint point = collision.GetContact(i);
            float alignment = Vector3.Dot(point.normal, up);
            if (point.thisCollider != shape || !point.otherCollider || alignment < .65f ||
                contactAt == now && alignment <= Vector3.Dot(contact.normal, up)) continue;
            contact = point;
            contactAt = now;
        }
    }

    internal void Sample()
    {
        if (Time.unscaledTime < nextSample || !Controller ||
            NativeRaidFeature.MapDiagnostics is not { } log || !Controller.rb)
            return;
        nextSample = Time.unscaledTime + .25f;
        var body = Controller.rb;
        var root = owner.transform.parent;
        Vector3 up = root.up;
        if (!shape || !shape.enabled || shape.isTrigger) return;
        var pose = new NativeRaidPortalCargo.Motion(body.position, body.position, Quaternion.identity);
        var (a, b, radius) = PortalColliderSweep.Capsule(shape, PortalColliderSweep.At(shape, pose));
        Vector3 bottom = (Vector3.Dot(a, up) <= Vector3.Dot(b, up) ? a : b) - up * radius;
        Vector3 ray = bottom + up * .24f;
        int count = gameObject.scene.GetPhysicsScene().Raycast(ray, -up, hits, .84f, Physics.DefaultRaycastLayers,
            QueryTriggerInteraction.Ignore);
        var support = default(RaycastHit);
        for (int i = 0; i < count; i++)
        {
            var hit = hits[i];
            var collider = hit.collider;
            if (collider && collider.attachedRigidbody != body && Vector3.Dot(hit.normal, up) >= .65f &&
                !Physics.GetIgnoreLayerCollision(shape.gameObject.layer, collider.gameObject.layer) &&
                !Physics.GetIgnoreCollision(shape, collider) && (!support.collider || hit.distance < support.distance))
                support = hit;
        }
        bool grounded = Controller.CollisionGrounded && Grounded(Controller.CollisionGrounded);
        bool current = contact.otherCollider && contactAt == Time.fixedTimeAsDouble;
        string rayResult = count == hits.Length ? "overfull" : support.collider
            ? $"{Describe(support.collider)} point={support.point:F4} normal={support.normal:F3} gap={support.distance - .24f:F4}m"
            : "none";
        string contactResult = current
            ? $"{Describe(contact.otherCollider)} point={contact.point:F4} normal={contact.normal:F3} separation={contact.separation:F4}m"
            : "none";
        string eye = CameraPosition.instance ? CameraPosition.instance.transform.position.ToString("F4") : "none";
        log.LogInfo($"[Contour4 Apron] frame={Time.frameCount} step={Time.fixedTimeAsDouble:F3} " +
            $"feet={body.position:F4} local={root.InverseTransformPoint(body.position):F4} capsuleBottom={bottom:F4} " +
            $"up={up:F3} eye={eye} stockGrounded={grounded} ray=[{rayResult}] contact=[{contactResult}]");
    }

    private static string Describe(Collider collider) =>
        $"{collider.transform.parent?.name}/{collider.name} layer={collider.gameObject.layer}";
}
