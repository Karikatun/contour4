using System.Collections.Generic;
using Contour4.NativeRaid.Runtime;
using Photon.Pun;
using UnityEngine;

namespace Contour4.NativeRaid;

// While the real group is simulated at the exit, its still-visible portion
// also occupies the source doorway. Use contact-only shapes there; selection
// and network identity continue to resolve to the original item collider.
internal sealed class CoopCargoContactImage : MonoBehaviour
{
    private Rigidbody source, image;
    private NativeRaidPortal crossing;
    private readonly List<(Collider Source, Collider Image)> shapes = new();

    internal Rigidbody Source => source;
    internal NativeRaidPortal Crossing => crossing;

    internal static CoopCargoContactImage Create(Rigidbody source, NativeRaidPortal crossing)
    {
        var node = RaidAssembly.Child(crossing.Entrance, "Cargo contact across portal");
        node.gameObject.layer = LayerMask.NameToLayer("Ignore Raycast");
        var contact = node.gameObject.AddComponent<CoopCargoContactImage>();
        contact.crossing = crossing;
        contact.source = source;
        contact.image = node.gameObject.AddComponent<Rigidbody>();
        contact.image.isKinematic = true;
        contact.image.useGravity = false;
        contact.image.detectCollisions = true;
        var map = crossing.OpticalMapping.Inverse();
        node.SetPositionAndRotation(map.MapPoint(source.position), map.Rotation * source.rotation);
        int players = LayerMask.GetMask("Player");
        int actors = players | PortalCargoDoor.ActorMask;
        foreach (var original in source.GetComponentsInChildren<Collider>())
        {
            if (!original.enabled || original.isTrigger || original.attachedRigidbody != source) continue;
            var child = RaidAssembly.Child(node, original.name);
            child.gameObject.layer = node.gameObject.layer;
            child.localPosition = Quaternion.Inverse(source.transform.rotation) * (original.transform.position - source.transform.position);
            child.localRotation = Quaternion.Inverse(source.transform.rotation) * original.transform.rotation;
            child.localScale = original.transform.lossyScale;
            Collider shape;
            switch (original)
            {
                case BoxCollider b:
                    var box = child.gameObject.AddComponent<BoxCollider>();
                    box.center = b.center; box.size = b.size; shape = box; break;
                case CapsuleCollider c:
                    var capsule = child.gameObject.AddComponent<CapsuleCollider>();
                    capsule.center = c.center; capsule.direction = c.direction;
                    capsule.height = c.height; capsule.radius = c.radius; shape = capsule; break;
                case SphereCollider s:
                    var sphere = child.gameObject.AddComponent<SphereCollider>();
                    sphere.center = s.center; sphere.radius = s.radius; shape = sphere; break;
                case MeshCollider m when m.convex && m.sharedMesh:
                    var mesh = child.gameObject.AddComponent<MeshCollider>();
                    mesh.convex = true; mesh.sharedMesh = m.sharedMesh; shape = mesh; break;
                default: Destroy(child.gameObject); continue;
            }
            shape.sharedMaterial = original.sharedMaterial;
            shape.contactOffset = original.contactOffset;
            int collides = PhotonNetwork.IsMasterClient ? actors : players;
            shape.includeLayers = collides;
            shape.excludeLayers = ~collides;
            shape.layerOverridePriority = 11;
            shape.enabled = false;
            contact.shapes.Add((original, shape));
        }
        return contact;
    }

    internal void Refresh(CargoMouth mouth)
    {
        var map = crossing.OpticalMapping.Inverse();
        image.position = map.MapPoint(source.position);
        image.rotation = map.Rotation * source.rotation;
        foreach (var (real, copy) in shapes)
            copy.enabled = real && real.enabled && real.gameObject.activeInHierarchy && mouth.Local(real).max.z > 0f;
    }

    private void OnCollisionEnter(Collision hit) => Push(hit);
    private void OnCollisionStay(Collision hit) => Push(hit);

    private void Push(Collision hit)
    {
        if (!PhotonNetwork.IsMasterClient || !source || source.isKinematic || !hit.rigidbody || hit.contactCount == 0) return;
        // Use the receiver's normal to orient the pair impulse onto the cart.
        for (int i = 0; i < hit.contactCount; i++)
        {
            var point = hit.GetContact(i);
            var impulse = Vector3.Dot(point.impulse, point.normal) < 0f ? -point.impulse : point.impulse;
            if (impulse.sqrMagnitude > 0f)
                source.AddForceAtPosition(crossing.Rotation * impulse, crossing.MapPoint(point.point), ForceMode.Impulse);
        }
    }
}
