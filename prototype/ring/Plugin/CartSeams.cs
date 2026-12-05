using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using Contour4.NativeRaid;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SpaceJourney;

internal sealed class CartSeams
{
    private const float ApproachDistance = 2.6f;
    private static readonly Dictionary<Rigidbody, Vector3> supportAxes = new();

    private readonly List<Crossing> doors = new();
    private readonly Dictionary<Rigidbody, Cart> carts = new();
    private readonly Dictionary<Rigidbody, PortalEnd> claimed = new();

    internal CartSeams(IEnumerable<Portal> portals)
    {
        foreach (var portal in portals)
        {
            if (portal.A.Upper)
                continue;
            doors.Add(new Crossing(portal.A, portal.B));
            doors.Add(new Crossing(portal.B, portal.A));
            PrepareThreshold(portal.A);
            PrepareThreshold(portal.B);
        }
    }

    private static void PrepareThreshold(PortalEnd end)
    {
        const float length = 3.4f;
        var floor = new GameObject("Doorway support");
        floor.transform.SetParent(end.Marker, false);
        var scale = end.Marker.lossyScale;
        var collider = floor.AddComponent<BoxCollider>();
        collider.center = new Vector3(0, -.10f / scale.y, length * .5f / scale.z);
        collider.size = new Vector3((end.Width - .10f) / scale.x, .20f / scale.y, length / scale.z);

        // A lamp inside the jamb lights the same floor before and after the viewer crosses.
        var fixture = new GameObject("Doorway light").transform;
        fixture.SetParent(end.Marker, false);
        fixture.localPosition = new Vector3(0, 2.64f, -.44f);
        fixture.localRotation = Quaternion.LookRotation(new Vector3(0, -.54f, -1f), Vector3.up);
        var lamp = fixture.gameObject.AddComponent<Light>();
        lamp.type = LightType.Spot;
        lamp.spotAngle = 110f;
        lamp.range = 14f;
        lamp.intensity = 2.4f;
        lamp.color = new Color(.92f, .95f, 1f);
        lamp.renderMode = LightRenderMode.ForcePixel;
    }

    internal void Register(PhysGrabCart cart)
    {
        var obj = cart.GetComponentInParent<PhysGrabObject>();
        if (!obj)
            obj = cart.GetComponentInChildren<PhysGrabObject>();
        if (!obj || !obj.rb || carts.ContainsKey(obj.rb))
            return;
        carts.Add(obj.rb, new Cart(cart, obj.rb));
        supportAxes[obj.rb] = Vector3.up;
    }

    internal bool TryGetSupport(Rigidbody body, out PortalEnd end) => claimed.TryGetValue(body, out end);
    internal bool IsCart(Rigidbody body) => carts.ContainsKey(body);

    internal void SetSupportAxis(Rigidbody body, Vector3 up)
    {
        if (IsCart(body))
            supportAxes[body] = up;
    }

    internal void PhysicsStep(Transform frame, Func<Rigidbody, bool> canCross, Action<Rigidbody, Crossing> onMoved)
    {
        claimed.Clear();
        foreach (var cart in carts.Values)
        {
            var body = cart.Body;
            bool mayTraverse = canCross(body);
            // Stock's cached grab flags can outlive the player's release. Keep
            // an existing cart and load on their support while transport is ineligible.
            if (!PortalCargoDoor.IsValidCart(cart.Component, body) ||
                !mayTraverse && (!cart.Crossing.HasValue || !PortalCargoDoor.TryActor(body, out _)))
            {
                cart.ClearHistory();
                continue;
            }

            Vector3 finish = body.worldCenterOfMass;
            Vector3? previous = cart.LastCenter;
            cart.LastCenter = frame.InverseTransformPoint(finish);
            if (previous is Vector3 sample && PortalCargoDoor.Continuous(frame, sample, finish, out var start))
            {
                if (PortalCargoDoor.TryFirstCrossing(doors, start, finish, static door => door.Entry.CargoMouth,
                    out Crossing crossed, out _, mayTraverse ? null : door => cart.Crossing?.Entry == door.Entry))
                {
                    cart.Crossing = crossed;
                    cart.PassedSill = true;
                }
            }
            else
                cart.Cancel();
            if (cart.Crossing is not Crossing crossing)
            {
                if (!mayTraverse) continue;
                foreach (var door in doors)
                {
                    Vector3 center = body.worldCenterOfMass;
                    float distance = door.Entry.DistanceFromPlane(center);
                    if (distance <= 0 && distance > -ApproachDistance && door.Entry.NearAperture(center))
                    {
                        cart.Crossing = door;
                        break;
                    }
                }
                if (cart.Crossing is not Crossing active)
                    continue;
                crossing = active;
            }

            Vector3 position = body.worldCenterOfMass;
            if (!crossing.Entry.NearAperture(position) ||
                crossing.Entry.DistanceFromPlane(position) < -ApproachDistance)
            {
                cart.Cancel();
                continue;
            }

            if (crossing.Entry.DistanceFromPlane(position) < 0f)
                cart.PassedSill = false;

            cart.CaptureCargo();
            bool unavailable = false;
            claimed[body] = crossing.Entry;
            foreach (var cargo in cart.Cargo)
                if (!claimed.TryAdd(cargo, crossing.Entry)) unavailable = true;

            if (!mayTraverse || unavailable) continue;

            Bounds hull = cart.HullBounds();
            float rear = BackOf(hull, crossing.Entry);
            foreach (var item in cart.Cargo)
                rear = Mathf.Min(rear, BackOf(cart.CargoBounds(item), crossing.Entry));
            if (!cart.PassedSill || rear <= .035f)
                continue;

            cart.Cargo.Add(body);
            var result = PortalCargoDoor.Traverse(crossing.Entry.CargoMouth, crossing.Exit.CargoMouth,
                crossing.Rotation, body, cart.Component, cart.Cargo,
                body.worldCenterOfMass - crossing.Entry.Normal * crossing.Entry.DistanceFromPlane(body.worldCenterOfMass),
                true, crossing.Entry.HasCargoSupport, crossing.Exit.HasCargoSupport);
            cart.Cargo.Remove(body);
            cart.LastCenter = frame.InverseTransformPoint(body.worldCenterOfMass);
            if (result != CargoTraversalResult.Moved)
            {
                if (result == CargoTraversalResult.Retreated) cart.Cancel();
                continue;
            }
            Debug.Log($"[Contour4Ring] Cart and {cart.Cargo.Count} cargo bodies rolled through {crossing.Entry.Room.name} -> {crossing.Exit.Room.name}.");
            claimed[body] = crossing.Exit;
            onMoved(body, crossing);
            foreach (var cargo in cart.Cargo)
            {
                claimed[cargo] = crossing.Exit;
                onMoved(cargo, crossing);
            }
            cart.Cancel();
        }
    }

    private static float BackOf(Bounds bounds, PortalEnd end)
    {
        Vector3 normal = end.Normal;
        float radius = Vector3.Dot(bounds.extents, new Vector3(Mathf.Abs(normal.x), Mathf.Abs(normal.y), Mathf.Abs(normal.z)));
        return end.DistanceFromPlane(bounds.center) - radius;
    }

    private static float FrontOf(Bounds bounds, PortalEnd end) =>
        2f * end.DistanceFromPlane(bounds.center) - BackOf(bounds, end);

    internal void ClearClaims()
    {
        claimed.Clear();
        foreach (Cart cart in carts.Values) cart.ClearHistory();
    }

    internal void ReorientNativeHistory(Vector3 pivot, Vector3 destination, Quaternion delta)
    {
        foreach (var cart in carts.Values)
            if (cart.Component)
                cart.MoveNativeHistory(point => destination + delta * (point - pivot), delta);
    }

    internal void RefreshVisuals()
    {
        foreach (var cart in carts.Values)
            cart.RefreshVisuals();
    }

    internal void Dispose()
    {
        foreach (var cart in carts.Values)
        {
            supportAxes.Remove(cart.Body);
            cart.Cancel();
        }
    }

    [HarmonyPatch(typeof(PhysGrabCart), "FixedUpdate")]
    private static class CartUpright
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var rotation = AccessTools.Method(typeof(Rigidbody), nameof(Rigidbody.MoveRotation), new[] { typeof(Quaternion) });
            var spin = AccessTools.PropertySetter(typeof(Rigidbody), nameof(Rigidbody.angularVelocity));
            foreach (var instruction in instructions)
            {
                if (instruction.Calls(rotation))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = AccessTools.Method(typeof(CartUpright), nameof(ApplyRotation));
                }
                else if (instruction.Calls(spin))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = AccessTools.Method(typeof(CartUpright), nameof(ApplySpin));
                }
                yield return instruction;
            }
        }

        private static void ApplyRotation(Rigidbody body, Quaternion original)
        {
            if (!TrySupportAxis(body, out var up) || Vector3.Dot(up, Vector3.up) > .99999f)
            {
                body.MoveRotation(original);
                return;
            }

            Quaternion current = body.rotation;
            Vector3 forward = Vector3.ProjectOnPlane(current * Vector3.forward, up);
            if (forward.sqrMagnitude < .01f)
                forward = Vector3.Cross(current * Vector3.right, up);
            body.MoveRotation(Quaternion.LookRotation(forward, up));
        }

        private static void ApplySpin(Rigidbody body, Vector3 original)
        {
            body.angularVelocity = TrySupportAxis(body, out var up) && Vector3.Dot(up, Vector3.up) <= .99999f
                ? Vector3.Project(body.angularVelocity, up)
                : original;
        }

        private static bool TrySupportAxis(Rigidbody body, out Vector3 up) =>
            NativeRaidGravity.TryGetCartSupport(body, out up) || CoopActorGravity.TryGetCartUp(body, out up) ||
            supportAxes.TryGetValue(body, out up);
    }

    private sealed class Cart
    {
        private readonly Collider[] hull;
        private readonly Dictionary<Rigidbody, SeamImage[]> copies = new();
        private readonly Dictionary<Rigidbody, Collider[]> cargoColliders = new();
        private readonly List<Rigidbody> obsolete = new();
        internal PhysGrabCart Component { get; }
        internal Rigidbody Body { get; }
        internal Crossing? Crossing { get; set; }
        internal Vector3? LastCenter { get; set; }
        internal bool PassedSill { get; set; }
        internal readonly HashSet<Rigidbody> Cargo = new();

        internal Cart(PhysGrabCart component, Rigidbody body)
        {
            Component = component;
            Body = body;
            hull = body.GetComponentsInChildren<Collider>(true)
                .Where(collider => !collider.isTrigger && collider.attachedRigidbody == body).ToArray();
        }

        internal Bounds HullBounds()
        {
            Bounds bounds = new Bounds(Body.worldCenterOfMass, Vector3.zero);
            foreach (var collider in hull)
                if (collider && collider.enabled && collider.gameObject.activeInHierarchy)
                    bounds.Encapsulate(collider.bounds);
            return bounds;
        }

        internal Bounds CargoBounds(Rigidbody body)
        {
            if (!cargoColliders.TryGetValue(body, out var colliders))
            {
                colliders = body.GetComponentsInChildren<Collider>(true)
                    .Where(collider => !collider.isTrigger && collider.attachedRigidbody == body).ToArray();
                cargoColliders.Add(body, colliders);
            }

            var bounds = new Bounds(body.worldCenterOfMass, Vector3.zero);
            foreach (var collider in colliders)
                if (collider && collider.enabled && collider.gameObject.activeInHierarchy)
                    bounds.Encapsulate(collider.bounds);
            return bounds;
        }

        internal void CaptureCargo()
        {
            Cargo.Clear();
            PortalCargoDoor.CaptureBasket(Component, Body, Cargo);
        }

        internal void ClearHistory()
        {
            LastCenter = null;
            Cancel();
        }

        internal void MoveNativeHistory(Func<Vector3, Vector3> map, Quaternion turn)
        {
            NativeRaidGravity.TransformCartHistory(Component, map, turn);
        }

        internal void RefreshVisuals()
        {
            if (Crossing is not Crossing crossing || !Body)
                return;
            bool visibleAcrossPlane = FrontOf(HullBounds(), crossing.Entry) > 0f ||
                Cargo.Any(item => item && FrontOf(CargoBounds(item), crossing.Entry) > 0f);
            if (!visibleAcrossPlane)
            {
                ClearCopies();
                return;
            }
            obsolete.Clear();
            foreach (var previous in copies.Keys)
                if (!previous || (previous != Body && !Cargo.Contains(previous)))
                    obsolete.Add(previous);
            foreach (var previous in obsolete)
            {
                foreach (var copy in copies[previous])
                    copy.Dispose();
                copies.Remove(previous);
            }
            Show(Body, crossing);
            foreach (var cargo in Cargo)
                if (cargo)
                    Show(cargo, crossing);
        }

        private void Show(Rigidbody body, Crossing crossing)
        {
            if (!copies.TryGetValue(body, out var parts))
            {
                parts = body.GetComponentsInChildren<MeshRenderer>()
                    .Where(renderer => renderer.GetComponent<MeshFilter>()?.sharedMesh)
                    .Select(renderer => new SeamImage(renderer, crossing.Exit.Marker, "Portal load image")).ToArray();
                copies.Add(body, parts);
            }
            foreach (var part in parts)
                part.Update(crossing);
        }

        internal void Cancel()
        {
            Crossing = null;
            PassedSill = false;
            Cargo.Clear();
            cargoColliders.Clear();
            ClearCopies();
        }

        private void ClearCopies()
        {
            foreach (var parts in copies.Values)
            foreach (var copy in parts)
                copy.Dispose();
            copies.Clear();
        }
    }

    internal sealed class SeamImage
    {
        internal MeshRenderer Original { get; }
        private readonly MeshRenderer renderer;
        private readonly MaterialPropertyBlock properties = new();

        internal SeamImage(MeshRenderer original, Transform exit, string name)
        {
            Original = original;
            var obj = new GameObject(name) { layer = original.gameObject.layer };
            obj.transform.SetParent(exit, false);
            obj.AddComponent<MeshFilter>().sharedMesh = original.GetComponent<MeshFilter>().sharedMesh;
            renderer = obj.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = original.sharedMaterials;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }

        internal void Update(Crossing crossing)
        {
            renderer.enabled = Original && Original.enabled && Original.gameObject.activeInHierarchy;
            if (!renderer.enabled)
                return;
            var pose = Original.transform;
            var target = renderer.transform;
            target.SetPositionAndRotation(crossing.TransformPoint(pose.position), crossing.Rotation * pose.rotation);
            var scale = target.parent.lossyScale;
            target.localScale = new Vector3(pose.lossyScale.x / scale.x, pose.lossyScale.y / scale.y, pose.lossyScale.z / scale.z);
            Original.GetPropertyBlock(properties);
            renderer.SetPropertyBlock(properties);
        }

        internal void Dispose()
        {
            renderer.enabled = false;
            Object.Destroy(renderer.gameObject);
        }
    }
}
