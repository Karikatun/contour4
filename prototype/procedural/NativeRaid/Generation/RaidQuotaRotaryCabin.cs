using System;
using System.Collections.Generic;
using UnityEngine;

namespace Contour4.NativeRaid.Runtime
{
    internal sealed class RaidQuotaRotaryCabin : MonoBehaviour
    {
        internal const float Duration = 2.8f;
        private const float LossDepth = 30f;
        private const float MaxContinuousStep = 6f;
        private const float HalfLength = RaidQuotaRotaryRoom.DeckHalfLength;
        private const float HalfWidth = RaidQuotaRotaryRoom.DeckHalfWidth;
        private const float FloorDepth = RaidQuotaRotaryRoom.DeckFloorDepth;
        private const float FloorTolerance = .12f;
        private const float Headroom = 3.8f;
        private const float DockSampleReach = 1.2f;
        private static readonly Vector3 CabinContactCenter = Vector3.up * (-FloorDepth + (Headroom - FloorTolerance) / 2f);
        private static readonly Vector3 CabinContactExtents = new Vector3(HalfWidth, (Headroom + FloorTolerance) / 2f, HalfLength);
        internal enum Field { Near, Cabin, Far }
        private readonly HashSet<Rigidbody> passengers = new();
        private readonly List<PassengerPose> poses = new();
        private readonly Dictionary<Rigidbody, (Vector3 Point, bool Detached)> traversals = new();
        private readonly List<Rigidbody> inactiveTraversals = new();
        private Collider[] cageContacts = new Collider[32];
        private Transform rotor, nearDock, farDock;
        private Bounds farField, farShaftField, roomField;
        private float travel, turnDegrees, angle;
        private bool atFar, turning;

        internal Transform Rotor => rotor;
        internal bool IsTurning => turning;
        internal bool AtFar => atFar;
        internal IEnumerable<Rigidbody> Passengers => passengers;
        internal Transform DockFrame(bool far) => far ? farDock : nearDock;

        // The fixed landing frames use the landing floor, below the end of each ramp.
        internal static Pose Doorway(Vector3 center, Quaternion nearRotation, bool far, float turnDegrees)
        {
            Quaternion rotation = nearRotation * Quaternion.AngleAxis(far ? turnDegrees : 0f, Vector3.forward);
            float z = far ? RaidQuotaRotaryRoom.DockHalfLength : -RaidQuotaRotaryRoom.DockHalfLength;
            Vector3 position = center + rotation * new Vector3(0, -RaidQuotaRotaryRoom.Center.y, z);
            return new Pose(position, rotation);
        }

        internal static RaidQuotaRotaryCabin Create(Transform room, Vector3 center, Quaternion nearRotation,
            Bounds farField, float turnDegrees, Bounds roomField, Bounds farShaftField)
        {
            var anchor = RaidAssembly.Child(room, "Quota rotary transfer chamber");
            anchor.SetLocalPositionAndRotation(center, nearRotation);
            var cabin = anchor.gameObject.AddComponent<RaidQuotaRotaryCabin>();
            cabin.turnDegrees = turnDegrees;
            cabin.farField = farField;
            cabin.farShaftField = farShaftField;
            cabin.roomField = roomField;
            cabin.rotor = RaidAssembly.Child(anchor, "Rotating cabin");
            cabin.nearDock = Dock(false);
            cabin.farDock = Dock(true);
            return cabin;

            Transform Dock(bool far)
            {
                var frame = RaidAssembly.Child(anchor, far ? "Far landing frame" : "Near landing frame");
                var pose = Doorway(Vector3.zero, Quaternion.identity, far, turnDegrees);
                frame.SetLocalPositionAndRotation(pose.position, pose.rotation);
                return frame;
            }
        }

        internal bool CanBoard(Vector3 feet) => !turning && ContainsCabin(feet);

        internal bool TryBegin(Rigidbody player, Func<Rigidbody, bool> eligible)
        {
            if (!player || !CanBoard(player.position)) return false;
            Begin(eligible);
            return true;
        }

        internal bool CanCall(bool far, Vector3 feet)
        {
            if (turning || atFar == far) return false;
            Vector3 local = DockFrame(far).InverseTransformPoint(feet);
            return Mathf.Abs(local.x) <= 4.75f && local.y >= -.12f && local.y <= 1.0f &&
                (far ? local.z >= .12f && local.z <= 5.5f : local.z >= -4f && local.z <= -.12f);
        }

        internal bool TryCall(Rigidbody player, bool far, Func<Rigidbody, bool> eligible)
        {
            if (!player || !CanCall(far, player.position)) return false;
            Begin(eligible);
            return true;
        }

        internal bool CanStartSharedTrip(Vector3 feet, bool? destination) =>
            destination is bool far ? CanCall(far, feet) : CanBoard(feet);

        internal Quaternion RigidTurn(float degrees) => Quaternion.AngleAxis(degrees, transform.forward);

        internal void SetSharedTrip(bool fromFar, float progress, Action<Vector3, float> movePassengers)
        {
            turning = progress < 1f;
            atFar = turning ? fromFar : !fromFar;
            float turn = Mathf.SmoothStep(0f, 1f, progress);
            float target = turnDegrees * (fromFar ? 1f - turn : turn);
            movePassengers?.Invoke(transform.position, target - angle);
            SetAngle(target);
            Physics.SyncTransforms();
        }

        private void Begin(Func<Rigidbody, bool> eligible)
        {
            passengers.Clear();
            foreach (Collider hit in Physics.OverlapBox(rotor.TransformPoint(CabinContactCenter), CabinContactExtents,
                rotor.rotation, ~0, QueryTriggerInteraction.Ignore))
            {
                var body = hit.attachedRigidbody;
                if (body && eligible(body) && ContainsCabin(body.worldCenterOfMass)) passengers.Add(body);
            }
            travel = 0f;
            turning = true;
        }

        private void SetAngle(float target)
        {
            angle = target;
            rotor.localRotation = Quaternion.AngleAxis(angle, Vector3.forward);
        }

        internal void TrackEntrants(List<Rigidbody> actors, Func<Rigidbody, bool> eligible, float thresholdReach = 0f)
        {
            int count;
            Vector3 extents = CabinContactExtents + Vector3.forward * thresholdReach;
            while ((count = Physics.OverlapBoxNonAlloc(rotor.TransformPoint(CabinContactCenter), extents,
                cageContacts, rotor.rotation, ~0, QueryTriggerInteraction.Ignore)) == cageContacts.Length)
                Array.Resize(ref cageContacts, cageContacts.Length * 2);
            for (int i = 0; i < count; i++)
            {
                Rigidbody body = cageContacts[i].attachedRigidbody;
                if (body && !actors.Contains(body) && eligible(body)) actors.Add(body);
            }
            Array.Clear(cageContacts, 0, count);
        }

        internal bool Step(float deltaTime, Rigidbody player, Action<Vector3, Quaternion, ISet<Rigidbody>> rebase,
            Action<Rigidbody, Vector3, Quaternion> moveCartHistory, IEnumerable<Rigidbody> nearbyActors)
        {
            if (!turning || deltaTime <= 0f) return false;
            if (player && ContainsCabin(player.position))
                LevelObserver(player, rotor.up, rebase);
            bool observerAboard = player && ContainsCabin(player.position);

            travel = Mathf.Min(travel + deltaTime / Duration, 1f);
            float turn = Mathf.SmoothStep(0, 1, travel);
            float target = turnDegrees * (atFar ? 1f - turn : turn);
            float change = target - angle;
            Vector3 pivot = transform.position;
            Quaternion rigidTurn = RigidTurn(change);
            Quaternion observerTurn = observerAboard ? rigidTurn : Quaternion.identity;
            Quaternion inverseObserver = Quaternion.Inverse(observerTurn);

            passengers.RemoveWhere(body => !IsPassenger(body));
            foreach (var body in nearbyActors)
                if (IsPassenger(body)) passengers.Add(body);
            foreach (var body in passengers)
            {
                var passengerTurn = inverseObserver * rigidTurn;
                poses.Add(new PassengerPose(body, pivot, passengerTurn));
                moveCartHistory(body, pivot, passengerTurn);
            }
            if (observerAboard)
                rebase(pivot + observerTurn * (player.position - pivot), inverseObserver, passengers);
            SetAngle(target);
            foreach (var pose in poses) pose.Restore();
            poses.Clear();

            if (travel >= 1f)
            {
                atFar = !atFar;
                turning = false;
                passengers.Clear();
            }
            Physics.SyncTransforms();
            return observerAboard;

            bool IsPassenger(Rigidbody body) => body && body != player && ContainsCabin(body.worldCenterOfMass);
        }

        internal bool ContainsCabin(Vector3 point) => ContainsFlatCabin(rotor.InverseTransformPoint(point));

        internal static bool ContainsFlatCabin(Vector3 local) => Mathf.Abs(local.z) < HalfLength &&
            Mathf.Abs(local.x) <= HalfWidth && local.y >= -FloorDepth - FloorTolerance && local.y <= -FloorDepth + Headroom;

        internal bool TryUp(Vector3 point, out Vector3 up) =>
            TryCabinOrDockUp(point, out up) || TryRoomUp(point, out up);

        internal bool TryCabinOrDockUp(Vector3 point, out Vector3 up)
        {
            if (ContainsCabin(point))
            {
                up = rotor.up;
                return true;
            }
            if (InFarField(point))
            {
                up = farDock.up;
                return true;
            }
            up = default;
            return false;
        }

        // Hold the sample in the room frame: the solo gravity controller can
        // rebase the whole scene between consecutive physics ticks.
        internal bool TryFieldSample(Vector3 feet, out Vector3 point, out Vector3 up, out Field field)
        {
            point = transform.InverseTransformPoint(feet);
            if (ContainsFlatCabin(rotor.InverseTransformPoint(feet)))
            {
                up = rotor.localRotation * Vector3.up;
                field = Field.Cabin;
                return true;
            }
            if (Mathf.Abs(Mathf.Abs(point.z) - HalfLength) > DockSampleReach ||
                Mathf.Abs(point.x) > RaidQuotaRotaryRoom.DeckEdgeRadius + .4f ||
                Mathf.Abs(point.y) > RaidQuotaRotaryRoom.DeckEdgeRadius + .4f)
            {
                up = default;
                field = default;
                return false;
            }
            bool far = InFarField(feet);
            up = far ? farDock.localRotation * Vector3.up : Vector3.up;
            field = far ? Field.Far : Field.Near;
            return true;
        }

        internal void ObserveBody(Rigidbody body, Vector3 point)
        {
            if (!body) return;
            if (body.isKinematic || !body.useGravity)
            {
                ForgetBody(body);
                return;
            }
            Vector3 local = transform.parent.InverseTransformPoint(point);
            if (ContainsCabin(point)) traversals[body] = (local, false);
            else if (traversals.TryGetValue(body, out var previous))
            {
                if (InFarField(point) || !Continuous(previous.Point, local))
                    ForgetBody(body);
                else traversals[body] = (local, true);
            }
            else if (local.y < -.12f && roomField.Contains(local) &&
                Mathf.Abs(transform.InverseTransformPoint(point).z) <= HalfLength &&
                Vector3.Dot(body.linearVelocity, transform.up) < 0f)
                traversals[body] = (local, true);
        }

        internal bool TracksBody(Rigidbody body) => body && traversals.ContainsKey(body);

        internal void TransferObserverBody(Rigidbody previous, Rigidbody current)
        {
            if (!previous || !current || !traversals.TryGetValue(previous, out var traversal)) return;
            ForgetBody(previous);
            Vector3 local = transform.parent.InverseTransformPoint(current.position);
            if (!Continuous(traversal.Point, local)) return;
            traversals[current] = (local, traversal.Detached);
        }

        internal void ForgetBody(Rigidbody body)
        {
            if (!ReferenceEquals(body, null)) traversals.Remove(body);
        }

        internal void ClearTraversals() => traversals.Clear();

        internal void PruneTraversals()
        {
            foreach (var body in traversals.Keys)
                if (!body || !body.gameObject.activeInHierarchy) inactiveTraversals.Add(body);
            foreach (var body in inactiveTraversals) ForgetBody(body);
            inactiveTraversals.Clear();
        }

        private static bool Continuous(Vector3 previous, Vector3 current) =>
            (current - previous).sqrMagnitude <= MaxContinuousStep * MaxContinuousStep;

        private bool DetachedInRoom(Rigidbody body, Vector3 local) =>
            body && traversals.TryGetValue(body, out var traversal) && traversal.Detached &&
            Continuous(traversal.Point, local);

        internal bool TryRoomUp(Vector3 point, out Vector3 up, Rigidbody body = null)
        {
            Vector3 local = transform.parent.InverseTransformPoint(point);
            if (roomField.Contains(local) || DetachedInRoom(body, local))
            {
                up = transform.up;
                return true;
            }
            up = default;
            return false;
        }

        private bool InFarField(Vector3 point)
        {
            Vector3 dockPoint = farDock.InverseTransformPoint(point);
            return TryProjectFarGap(ref dockPoint) && (RaidQuotaRotaryRoom.FarEntryField.Contains(dockPoint) ||
                RaidQuotaRotaryRoom.FarUnderlipField.Contains(dockPoint) || farField.Contains(dockPoint) || farShaftField.Contains(dockPoint));
        }

        internal static bool TryProjectFarGap(ref Vector3 dockPoint)
        {
            // The lip stops short of the fixed ramp. A body stepping across
            // that clearance is already in the landing field, so it cannot
            // pick up an intervening tick of entrance gravity at a matched stop.
            const float gap = RaidQuotaRotaryRoom.DockHalfLength - HalfLength;
            if (dockPoint.z < -gap - .001f) return false;
            dockPoint.z = Mathf.Max(0f, dockPoint.z);
            return true;
        }

        internal bool FellInVoid(Vector3 point, Vector3 velocity, Rigidbody body = null)
        {
            Vector3 local = transform.parent.InverseTransformPoint(point);
            if (local.y > -LossDepth || Vector3.Dot(velocity, transform.up) >= 0f || InFarField(point)) return false;
            // A delayed stock Update can miss the band. Only a fall tracked here
            // can still be lost after it has passed below the room.
            return roomField.Contains(local) || DetachedInRoom(body, local);
        }

        internal Quaternion LevelFrom(Vector3 up) => Vector3.Dot(up, Vector3.up) < -.999999f
            ? Quaternion.AngleAxis(180f, transform.forward)
            : Quaternion.FromToRotation(up, Vector3.up);

        internal void LevelObserver(Rigidbody player, Vector3 up, Action<Vector3, Quaternion, ISet<Rigidbody>> rebase)
        {
            if (Vector3.Dot(up, Vector3.up) >= .999999f) return;
            Quaternion level = LevelFrom(up);
            Vector3 velocity = player.linearVelocity;
            Vector3 spin = player.angularVelocity;
            rebase(player.position, level, null);
            if (player.isKinematic) return;
            player.linearVelocity = level * velocity;
            player.angularVelocity = level * spin;
        }

        private readonly struct PassengerPose
        {
            private readonly Rigidbody body;
            private readonly Vector3 position, velocity, spin;
            private readonly Quaternion rotation;
            private readonly bool asleep;

            internal PassengerPose(Rigidbody body, Vector3 pivot, Quaternion turn)
            {
                this.body = body;
                position = pivot + turn * (body.position - pivot);
                rotation = turn * body.rotation;
                velocity = turn * body.linearVelocity;
                spin = turn * body.angularVelocity;
                asleep = body.IsSleeping();
            }

            internal void Restore()
            {
                if (!body) return;
                body.position = position;
                body.rotation = rotation;
                body.transform.SetPositionAndRotation(position, rotation);
                if (body.isKinematic) return;
                body.linearVelocity = velocity;
                body.angularVelocity = spin;
                if (asleep) body.Sleep();
            }
        }
    }
}
