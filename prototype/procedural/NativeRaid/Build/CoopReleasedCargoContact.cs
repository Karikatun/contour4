using System.Collections.Generic;
using UnityEngine;

namespace Contour4.NativeRaid;

// A release at the stop must not turn stale spring momentum or a standing
// contact into an unheld crossing. A new incoming collision can still push it.
internal sealed class CoopReleasedCargoContact : MonoBehaviour
{
    private PhysGrabObject item;
    private bool retained, freeSample;
    private float lastHold;
    private Vector3 incoming;
    private readonly HashSet<Collider> newContacts = new();

    internal static void Record(PhysGrabObject item)
    {
        if (!item.TryGetComponent<CoopReleasedCargoContact>(out var contact))
            contact = item.gameObject.AddComponent<CoopReleasedCargoContact>();
        contact.item = item;
        contact.retained = true;
        contact.freeSample = false;
        contact.lastHold = Time.fixedTime;
        contact.incoming = Vector3.zero;
        contact.newContacts.Clear();
    }

    internal static bool Suppress(Rigidbody body, CargoMouth mouth)
    {
        if (!body.TryGetComponent<CoopReleasedCargoContact>(out var contact) || !contact.retained) return false;
        float elapsed = Time.fixedTime - contact.lastHold;
        if (Vector3.Dot(contact.incoming, mouth.Forward) > .5f)
        {
            contact.retained = false;
            return false;
        }
        if (elapsed > .20f && !PortalCargoDoor.TryLipHull(body, mouth, out _))
        {
            contact.retained = false;
            return false;
        }
        contact.freeSample = true;
        return true;
    }

    private void OnCollisionEnter(Collision collision)
    {
        if (!retained || !freeSample || !item || PortalCargoDoor.IsHeld(item) || !collision.rigidbody) return;
        newContacts.Add(collision.collider);
        OnCollisionStay(collision);
    }

    private void OnCollisionStay(Collision collision)
    {
        // Unity may report contact skin before the first solver impulse. Follow
        // only a newly entered pair until it applies a real force to the cargo.
        if (!retained || newContacts.Count == 0 || !newContacts.Contains(collision.collider) ||
            collision.impulse.sqrMagnitude <= .00000001f) return;
        incoming = (item.rb.worldCenterOfMass - collision.rigidbody.worldCenterOfMass).normalized;
    }

    private void OnCollisionExit(Collision collision) => newContacts.Remove(collision.collider);
}
