using System.Collections.Concurrent;
using System.Collections.Generic;
using Contour4.NativeRaid.Runtime;
using HarmonyLib;
using Photon.Pun;
using Photon.Realtime;
using Unity.Collections;
using UnityEngine;

namespace Contour4.NativeRaid;

internal sealed class CoopLoosePortalCargo : MonoBehaviour
{
    private static readonly AccessTools.FieldRef<PhysGrabObject, PhotonView> ItemView =
        AccessTools.FieldRefAccess<PhysGrabObject, PhotonView>("photonView");
    private static readonly AccessTools.FieldRef<PhysGrabObject, PhotonTransformView> ItemTransform =
        AccessTools.FieldRefAccess<PhysGrabObject, PhotonTransformView>("photonTransformView");
    private static readonly AccessTools.FieldRef<PhysGrabObject, bool> IsPlayer =
        AccessTools.FieldRefAccess<PhysGrabObject, bool>("isPlayer");
    private static readonly AccessTools.FieldRef<PhysGrabObject, bool> IsEnemy =
        AccessTools.FieldRefAccess<PhysGrabObject, bool>("isEnemy");
    private static readonly AccessTools.FieldRef<PhysGrabObject, bool> Frozen =
        AccessTools.FieldRefAccess<PhysGrabObject, bool>("frozen");
    private static readonly AccessTools.FieldRef<PlayerAvatar, int> RemoteRidingId =
        AccessTools.FieldRefAccess<PlayerAvatar, int>("clientPhysRidingID");

    private RaidAssembly raid;
    private CoopPortalCargo held;
    private PhotonView entry;
    private LevelGenerator generator;
    private Room room;
    private int masterActor;
    private readonly List<Door> doors = new();
    private readonly HashSet<Rigidbody> sampled = new();
    private readonly HashSet<Rigidbody> moved = new();
    private readonly Collider[] nearby = new Collider[96];

    internal static void Attach(RaidAssembly raid, CoopPortalCargo held, PhotonView entry,
        IReadOnlyDictionary<Transform, Collider> stops)
    {
        if (!PhotonNetwork.IsMasterClient) return;
        var transit = raid.gameObject.AddComponent<CoopLoosePortalCargo>();
        transit.raid = raid;
        transit.held = held;
        transit.entry = entry;
        transit.generator = LevelGenerator.Instance;
        transit.room = PhotonNetwork.CurrentRoom;
        transit.masterActor = PhotonNetwork.MasterClient.ActorNumber;
        transit.BindStops(stops);
    }

    private void BindStops(IReadOnlyDictionary<Transform, Collider> stops)
    {
        foreach (var portal in raid.Context.Portals)
        foreach (var reverse in raid.Context.Portals)
            if (CoopMotion.AllowsPortal(portal) && PortalGrip.AreOpposite(portal.Entrance, portal.Exit, reverse.Entrance, reverse.Exit) &&
                stops.TryGetValue(portal.Entrance, out var entryStop) && stops.TryGetValue(portal.Exit, out var exitStop))
            {
                var contact = entryStop.GetComponent<CoopPortalStopContact>();
                contact.TrackPushes = true;
                doors.Add(new Door(portal, reverse, entryStop, exitStop, contact));
                break;
            }
    }

    private bool Ready => raid && raid.Context != null && held && held.isActiveAndEnabled && entry &&
        entry.isActiveAndEnabled && entry.ViewID > 0 && generator && generator == LevelGenerator.Instance &&
        PhotonNetwork.InRoom && PhotonNetwork.IsMasterClient && ReferenceEquals(PhotonNetwork.CurrentRoom, room) &&
        PhotonNetwork.MasterClient?.ActorNumber == masterActor && !NativeRaidCoopSession.LeavingRoom &&
        SemiFunc.LevelGenDone() && GameDirector.instance && GameDirector.instance.currentState == GameDirector.gameState.Main;

    private void FixedUpdate()
    {
        if (!Ready) return;
        moved.Clear();
        foreach (var door in doors)
        {
            if (!door.EntryStop || !door.ExitStop || !door.EntryStop.enabled || !door.ExitStop.enabled) continue;
            sampled.Clear();
            // Include the full supported approach step so a fast, small object is sampled
            // while still in front of the solid stop.
            var mouth = door.Entry;
            var center = mouth.Point(Vector3.forward * mouth.Depth);
            var half = new Vector3(mouth.HalfWidth + .25f, mouth.HalfHeight + .25f, PortalCargoDoor.MaxStep + .5f);
            int mask = PortalCargoDoor.ActorMask;
            int count = Physics.OverlapBoxNonAlloc(center, half, nearby, mouth.Rotation, mask, QueryTriggerInteraction.Ignore);
            var hits = count < nearby.Length ? nearby : Physics.OverlapBox(center, half, mouth.Rotation, mask, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < (hits == nearby ? count : hits.Length); i++)
            {
                var body = hits[i].attachedRigidbody;
                if (!body || moved.Contains(body) || !sampled.Add(body) || !TryGetLoose(body, out var item) ||
                    CoopReleasedCargoContact.Suppress(body, mouth) ||
                    !TryPrepare(door, item, out var motion, out var load))
                    continue;
                bool blocked = false;
                foreach (var member in load.Items)
                {
                    if (!moved.Contains(member.rb) && TryGetLoose(member.rb, out _) &&
                        !IsRiding(ItemView(member).ViewID) && !held.Conflicts(null, member, door.Portal)) continue;
                    blocked = true;
                    break;
                }
                if (blocked || !Ready) continue;

                moved.UnionWith(load.Bodies);
                held.CommitLooseCargo(load, motion, door.Portal);
            }
            door.Contact.Pushed.Clear();
        }
    }

    private bool TryGetLoose(Rigidbody body, out PhysGrabObject item)
    {
        item = null;
        if (!body || body.gameObject.scene != gameObject.scene || !PortalCargoDoor.TryActor(body, out item) ||
            IsPlayer(item) || IsEnemy(item) || Frozen(item) || PortalCargoDoor.IsHeld(item)) return false;

        var view = ItemView(item);
        var transform = ItemTransform(item);
        return view && view.isActiveAndEnabled && view.IsMine && view.ViewID > 0 && transform && transform.isActiveAndEnabled &&
            view.ObservedComponents?.Contains(transform) == true;
    }

    private static bool IsRiding(int viewId)
    {
        var local = PlayerController.instance;
        if (local && local.CollisionGrounded && local.CollisionGrounded.physRiding &&
            local.CollisionGrounded.physRidingID == viewId) return true;
        foreach (var avatar in GameDirector.instance.PlayerList)
            if (CoopMotion.CanUseAvatar(avatar) && RemoteRidingId(avatar) == viewId) return true;
        return false;
    }

    private bool TryPrepare(Door door, PhysGrabObject item, out NativeRaidPortalCargo.Motion motion, out CoopPortalLoad load)
        => TryPrepareAtLip(raid, door.Portal, door.Reverse, door.EntryStop, door.ExitStop, item,
            door.Contact.Pushed.Contains(item.rb), null, out motion, out load, out _);

    internal static bool TryPrepareAtLip(RaidAssembly raid, NativeRaidPortal portal, NativeRaidPortal reverse,
        Collider entryStop, Collider exitStop, PhysGrabObject item, bool pushed, Vector3? heldTarget,
        out NativeRaidPortalCargo.Motion motion, out CoopPortalLoad load, out string rejection)
    {
        motion = default;
        load = null;
        rejection = "disabled stop or ineligible load";
        if (!item || !item.rb) return false;
        var mouth = CargoMouth.ForPortal(portal);
        if (!heldTarget.HasValue && !PortalCargoDoor.ApproachesLip(PortalCargoDoor.ApproachStep(mouth, item.rb), pushed))
        {
            rejection = "body or target moved away from the threshold";
            return false;
        }
        if (!CoopPortalLoad.TryCapture(item, out load)) return false;
        var bodies = load.Bodies;
        if (load.Cart && (!CoopMotion.AllowsPortal(portal) || !CoopMotion.AllowsPortal(reverse)))
        {
            rejection = "cart requires a floor-aligned doorway in both directions";
            return false;
        }
        return PortalCargoDoor.TryPlanAtLip(mouth, CargoMouth.ForPortal(reverse),
            portal.TravelRotation, item.rb, load.Cart, bodies, entryStop, exitStop, pushed, heldTarget,
            point => CoopPortalClearance.HasCartSupport(portal.EntryFloor, point, bodies),
            point => CoopPortalClearance.HasCartSupport(portal.ExitFloor, point, bodies),
            out motion, out rejection, exitCenterSupport: point => raid.HasPortalSupport(portal.ExitFloor, point)) &&
            (load.Cart || !PortalCargoDoor.IsBasketCargo(item.rb));
    }

    private readonly struct Door(NativeRaidPortal portal, NativeRaidPortal reverse, Collider entryStop, Collider exitStop,
        CoopPortalStopContact contact)
    {
        internal NativeRaidPortal Portal => portal;
        internal NativeRaidPortal Reverse => reverse;
        internal Collider EntryStop => entryStop;
        internal Collider ExitStop => exitStop;
        internal CoopPortalStopContact Contact => contact;
        internal CargoMouth Entry => CargoMouth.ForPortal(portal);
    }
}

// A slow push can already be resolved by the solver when the next FixedUpdate sees the body.
// Only a physical impulse on the room-side face provides the missing approach evidence.
internal sealed class CoopPortalStopContact : MonoBehaviour
{
    private static readonly ConcurrentDictionary<int, byte> Stops = new();
    private static readonly ConcurrentDictionary<int, ConcurrentDictionary<int, byte>> Supports = new();
    private static readonly Dictionary<Transform, CoopPortalStopContact> Doors = new();
    private static readonly Dictionary<Rigidbody, CoopPortalStopContact> Arrivals = new();
    private readonly ConcurrentDictionary<int, byte> supported = new();
    private readonly Dictionary<Rigidbody, List<(Collider Shape, int Id, bool Restore)>> passages = new();
    private readonly Dictionary<Rigidbody, CoopCargoContactImage> images = new();
    private readonly List<(PhysGrabObject Item, int View, ushort Revision, NativeRaidPortal Route, Pose Pose)> suspended = new();
    private readonly List<Collider> suspendedIgnores = new();
    private readonly List<int> supportIds = new(4);
    private Room suspendedRoom;
    private int suspendedMaster;
    private readonly List<Rigidbody> finished = new();
    private BoxCollider stop, sill, left, right, back;
    private float pocketDepth;
    private int stopId;
    internal Transform Frame;
    internal float Depth;
    internal bool TrackPushes;
    internal readonly HashSet<Rigidbody> Pushed = new();

    internal static bool IsStop(Collider collider) =>
        collider && !Stops.IsEmpty && Stops.ContainsKey(collider.GetInstanceID());

    internal static bool Contains(Transform frame, Rigidbody body) =>
        frame && body && Doors.TryGetValue(frame, out var door) && door.Contains(body);

    internal bool Contains(Rigidbody body) => passages.ContainsKey(body);

    internal static void Forget(Rigidbody body)
    {
        if (body && Arrivals.TryGetValue(body, out var door)) door.Release(body);
    }

    internal static bool TryPassageUp(Rigidbody body, out Vector3 up)
    {
        if (Arrivals.TryGetValue(body, out var door) && door && door.Frame)
        {
            up = door.Frame.up;
            return true;
        }
        up = default;
        return false;
    }

    internal static bool ExposedHit(NativeRaidPortal portal, Vector3 eye, Vector3 direction, float range, int mask,
        out RaycastHit closest)
    {
        closest = default;
        if (!Doors.TryGetValue(portal.Exit, out var door) || door.passages.Count == 0 ||
            portal.Entrance.InverseTransformPoint(eye).z > .01f) return false;
        var ray = new Ray(portal.MapPoint(eye), portal.Rotation * direction);
        foreach (var (_, parts) in door.passages)
        foreach (var (shape, _, _) in parts)
        {
            if (!shape || !shape.enabled || !shape.gameObject.activeInHierarchy ||
                (mask & (1 << shape.gameObject.layer)) == 0 || !shape.Raycast(ray, out var hit, range)) continue;
            var local = portal.Exit.InverseTransformPoint(hit.point);
            if (local.z <= 0f || Mathf.Abs(local.x) > portal.HalfWidth || Mathf.Abs(local.y) > portal.HalfHeight) continue;
            closest = hit;
            range = hit.distance;
        }
        return closest.collider;
    }

    internal void Register(Transform frame, float depth)
    {
        Frame = frame;
        Depth = depth;
        if (isActiveAndEnabled) Doors[frame] = this;
    }

    internal static void Receive(NativeRaidPortal crossing, PhysGrabObject[] members)
    {
        if (crossing == null || !crossing.Door || !Doors.TryGetValue(crossing.Exit, out var arriving)) return;
        foreach (var item in members)
        {
            if (!item || !item.rb) continue;
            if (Arrivals.TryGetValue(item.rb, out var previous) && previous != arriving) previous.Release(item.rb);
            arriving.Admit(item.rb, crossing);
        }
    }

    private void Admit(Rigidbody body, NativeRaidPortal crossing)
    {
        if (Contains(body)) return;
        var shapes = new List<(Collider, int, bool)>();
        float depth = Depth;
        var mouth = new CargoMouth(Frame.position, Frame.rotation, stop.size.x / 2f, stop.size.y / 2f);
        foreach (var shape in body.GetComponentsInChildren<Collider>())
        {
            if (!shape.enabled || shape.isTrigger || shape.attachedRigidbody != body) continue;
            depth = Mathf.Max(depth, mouth.Local(shape).max.z);
            int id = shape.GetInstanceID();
            bool restore = !Physics.GetIgnoreCollision(shape, stop);
            if (restore) Physics.IgnoreCollision(shape, stop);
            shapes.Add((shape, id, restore));
            supported.TryAdd(id, 0);
        }
        if (shapes.Count == 0) return;
        passages.Add(body, shapes);
        Arrivals[body] = this;
        // Keep the tiny pocket on the back of this room's sill private to
        // the colliders from this accepted crossing. Players and other loads
        // remain subject to the ordinary room geometry and the closed stop.
        if (PhotonNetwork.IsMasterClient && (!sill || depth + .20f > pocketDepth))
            SizePocket(depth + .20f);
        else pocketDepth = Mathf.Max(pocketDepth, depth + .20f);
        var image = CoopCargoContactImage.Create(body, crossing);
        images.Add(body, image);
        image.Refresh(mouth);
    }

    private void SizePocket(float end)
    {
        pocketDepth = Mathf.Max(Depth + .25f, end);
        float length = pocketDepth - Depth;
        float width = stop.size.x, height = stop.size.y;
        float mid = Depth + length * .5f;
        Set(ref sill, "floor", new Vector3(0f, -height * .5f - .06f, mid), new Vector3(width, .12f, length));
        Set(ref left, "left jamb", new Vector3(-(width + .1f) * .5f, 0f, mid), new Vector3(.10f, height, length));
        Set(ref right, "right jamb", new Vector3((width + .1f) * .5f, 0f, mid), new Vector3(.10f, height, length));
        Set(ref back, "back", new Vector3(0f, 0f, pocketDepth + .05f), new Vector3(width, height, .10f));
        Stops.TryAdd(back.GetInstanceID(), 0);

        void Set(ref BoxCollider collider, string name, Vector3 center, Vector3 size)
        {
            if (!collider)
            {
                var node = RaidAssembly.Child(Frame, "Cargo passage " + name).gameObject;
                node.layer = gameObject.layer;
                collider = node.AddComponent<BoxCollider>();
                collider.includeLayers = stop.includeLayers;
                collider.excludeLayers = stop.excludeLayers;
                collider.layerOverridePriority = stop.layerOverridePriority;
                collider.hasModifiableContacts = true;
                int id = collider.GetInstanceID();
                Supports[id] = supported;
                supportIds.Add(id);
            }
            collider.center = center;
            collider.size = size;
            collider.enabled = true;
        }
    }

    private void FixedUpdate()
    {
        if (suspended.Count != 0 || suspendedIgnores.Count != 0) ResumePassages(afterActivation: true);
        if (passages.Count == 0) return;
        var mouth = new CargoMouth(Frame.position, Frame.rotation, stop.size.x / 2f, stop.size.y / 2f);
        finished.Clear();
        foreach (var (body, parts) in passages)
        {
            bool inside = false;
            if (body && body.gameObject.activeInHierarchy)
                foreach (var (shape, _, _) in parts)
                    if (shape && shape.enabled)
                    {
                        Bounds part = mouth.Local(shape);
                        if (part.max.z < Depth - .08f || part.min.z > Mathf.Max(pocketDepth, Depth) + .15f ||
                            part.min.x > mouth.HalfWidth || part.max.x < -mouth.HalfWidth ||
                            part.min.y > mouth.HalfHeight || part.max.y < -mouth.HalfHeight) continue;
                        inside = true;
                        break;
                    }
            if (!inside) finished.Add(body);
            else images[body].Refresh(mouth);
        }
        foreach (var body in finished) Release(body);
    }

    private void Release(Rigidbody body)
    {
        if (!passages.TryGetValue(body, out var parts)) return;
        passages.Remove(body);
        Arrivals.Remove(body);
        if (images.TryGetValue(body, out var image))
        {
            if (image)
            {
                image.gameObject.SetActive(false);
                Destroy(image.gameObject);
            }
            images.Remove(body);
        }
        foreach (var (shape, id, restore) in parts)
        {
            supported.TryRemove(id, out _);
            if (restore && shape && stop && shape.enabled && shape.gameObject.activeInHierarchy)
                Physics.IgnoreCollision(shape, stop, false);
        }
        if (passages.Count != 0) return;
        if (sill) sill.enabled = left.enabled = right.enabled = back.enabled = false;
        pocketDepth = float.NegativeInfinity;
    }

    private void OnEnable()
    {
        stop = GetComponent<BoxCollider>();
        stopId = stop.GetInstanceID();
        if (Stops.IsEmpty)
        {
            Physics.ContactModifyEvent += RemoveFriction;
            Physics.ContactModifyEventCCD += RemoveFriction;
        }
        Stops.TryAdd(stopId, 0);
        stop.hasModifiableContacts = true;
        if (!Frame) return; // BlockCargo calls Register after AddComponent.
        Doors[Frame] = this;
        ResumePassages(afterActivation: false);
    }

    private void LateUpdate()
    {
        if (suspended.Count != 0 || suspendedIgnores.Count != 0) ResumePassages(afterActivation: true);
    }

    private void ResumePassages(bool afterActivation)
    {
        // A chassis nested under the raid can still be inactive when a sibling
        // doorway gets OnEnable. Retry once after hierarchy activation, before
        // the next physics solve or rendered frame.
        for (int i = suspendedIgnores.Count - 1; i >= 0; i--)
        {
            var shape = suspendedIgnores[i];
            if (shape && shape.enabled && shape.gameObject.activeInHierarchy)
            {
                if (Physics.GetIgnoreCollision(shape, stop)) Physics.IgnoreCollision(shape, stop, false);
            }
            else if (!afterActivation) continue;
            suspendedIgnores.RemoveAt(i);
        }
        bool sameRoom = ReferenceEquals(suspendedRoom, PhotonNetwork.CurrentRoom) && PhotonNetwork.InRoom &&
            suspendedMaster == PhotonNetwork.MasterClient?.ActorNumber;
        for (int i = suspended.Count - 1; i >= 0; i--)
        {
            var (item, view, revision, route, pose) = suspended[i];
            if (sameRoom && item && item.isActiveAndEnabled && !item.dead && item.rb && route.Entrance &&
                PhotonView.Find(view) is { } owner && owner.gameObject == item.gameObject &&
                CoopPortalCargo.ItemPoseRevision(item) == revision &&
                (item.rb.position - pose.position).sqrMagnitude < .0004f && Quaternion.Angle(item.rb.rotation, pose.rotation) < 1f)
            {
                Admit(item.rb, route);
                if (Contains(item.rb))
                {
                    GetComponentInParent<SpaceJourney.PortalViews>(true)?.ShowCartTransit(new[] { item }, route, default);
                    suspended.RemoveAt(i);
                    continue;
                }
            }
            if (afterActivation || !sameRoom) suspended.RemoveAt(i);
        }
        if (suspended.Count == 0) suspendedRoom = null;
    }

    private void OnDisable()
    {
        if (Frame && Doors.TryGetValue(Frame, out var bound) && bound == this) Doors.Remove(Frame);
        if (!ReferenceEquals(suspendedRoom, PhotonNetwork.CurrentRoom)) suspended.Clear();
        suspendedRoom = PhotonNetwork.CurrentRoom;
        suspendedMaster = PhotonNetwork.MasterClient?.ActorNumber ?? 0;
        Pushed.Clear();
        finished.Clear();
        finished.AddRange(passages.Keys);
        foreach (var body in finished)
        {
            foreach (var (shape, _, restore) in passages[body])
                if (shape && restore) suspendedIgnores.Add(shape);
            if (body && body.TryGetComponent<PhysGrabObject>(out var item) && item && !item.dead &&
                body.TryGetComponent<PhotonView>(out var view) && view.ViewID > 0 && images.TryGetValue(body, out var image) && image)
                suspended.Add((item, view.ViewID, CoopPortalCargo.ItemPoseRevision(item), image.Crossing, new Pose(body.position, body.rotation)));
            Release(body);
        }
        foreach (int id in supportIds)
        {
            Supports.TryRemove(id, out _);
            Stops.TryRemove(id, out _);
        }
        supportIds.Clear();
        foreach (var collider in new[] { sill, left, right, back })
            if (collider) Destroy(collider.gameObject);
        Stops.TryRemove(stopId, out _);
        sill = left = right = back = null;
        if (!Stops.IsEmpty) return;
        Physics.ContactModifyEvent -= RemoveFriction;
        Physics.ContactModifyEventCCD -= RemoveFriction;
    }

    private static void RemoveFriction(PhysicsScene scene, NativeArray<ModifiableContactPair> pairs)
    {
        // The solver callback can run off the main thread. Use the registered
        // IDs so other initialized contact modifiers and real surfaces are untouched.
        foreach (var pair in pairs)
        {
            if (Supports.TryGetValue(pair.colliderInstanceID, out var allowed) && !allowed.ContainsKey(pair.otherColliderInstanceID) ||
                Supports.TryGetValue(pair.otherColliderInstanceID, out allowed) && !allowed.ContainsKey(pair.colliderInstanceID))
            {
                for (int i = 0; i < pair.contactCount; i++) pair.IgnoreContact(i);
                continue;
            }
            if (!Stops.ContainsKey(pair.colliderInstanceID) && !Stops.ContainsKey(pair.otherColliderInstanceID)) continue;
            for (int i = 0; i < pair.contactCount; i++)
            {
                pair.SetStaticFriction(i, 0f);
                pair.SetDynamicFriction(i, 0f);
            }
        }
    }

    private void OnCollisionEnter(Collision collision) => RecordPush(collision, entering: true);
    private void OnCollisionStay(Collision collision) => RecordPush(collision, entering: false);

    private void RecordPush(Collision collision, bool entering)
    {
        var body = collision.rigidbody;
        if (!body || body.isKinematic || collision.impulse.sqrMagnitude <= 1e-10f)
            return;

        bool master = PhotonNetwork.IsMasterClient;
        // NetworkSync can measure impacts on the guest's locally simulated body.
        if (!master && (!PortalCargoDoor.TryActor(body, out var actor) || !CoopActorGravity.OwnsLooseObject(actor)))
            return;

        Vector3 impulse = Vector3.zero;
        Vector3 torque = Vector3.zero;
        Vector3 center = body.worldCenterOfMass;
        bool pushesOut = false;
        for (int i = 0; i < collision.contactCount; i++)
        {
            var contact = collision.GetContact(i);
            // Unity flips the contact normal with the receiver, but returns the same
            // impulse vector. Use the sign acting on the cargo, away from this stop.
            Vector3 applied = Vector3.Dot(contact.impulse, contact.normal) > 0f ? -contact.impulse : contact.impulse;
            impulse += applied;
            torque += Vector3.Cross(contact.point - center, applied);
            pushesOut |= master && TrackPushes && Mathf.Abs(Vector3.Dot(applied, Frame.forward)) > .00001f &&
                Mathf.Abs(Vector3.Dot(contact.normal, Frame.forward)) >= .9f &&
                Frame.InverseTransformPoint(contact.point).z <= Depth + PortalCargoDoor.ContactTolerance;
        }
        PortalImpactMotion.RecordSyntheticMotion(body, impulse / body.mass,
            AngularVelocityChange(body, torque));
        if (entering) PortalImpactMotion.TraceStop(body, Frame, impulse);
        if (pushesOut) Pushed.Add(body);
    }

    private static Vector3 AngularVelocityChange(Rigidbody body, Vector3 torque)
    {
        if (body.freezeRotation) return Vector3.zero;
        Quaternion axes = body.rotation * body.inertiaTensorRotation;
        Vector3 local = Quaternion.Inverse(axes) * torque;
        Vector3 inertia = body.inertiaTensor;
        return axes * new Vector3(inertia.x > 0f ? local.x / inertia.x : 0f,
            inertia.y > 0f ? local.y / inertia.y : 0f, inertia.z > 0f ? local.z / inertia.z : 0f);
    }
}
