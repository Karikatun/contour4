using System;
using System.Collections.Generic;
using System.Linq;
using Contour4.Procedural.Catalog;
using UnityEngine;

namespace Contour4.NativeRaid.Runtime
{
    internal sealed class RaidRoomInteractions : MonoBehaviour
    {
        private readonly List<CabinetFront> panels = new();
        private readonly List<FallZone> pits = new();
        private readonly List<InspectionShutter> shutters = new();
        private readonly List<Material> materials = new();
        internal IReadOnlyList<CabinetFront> Cabinets => panels;
        internal IReadOnlyList<InspectionShutter> Shutters => shutters;

        internal void AddCabinets(IEnumerable<CabinetFront> fronts) => panels.AddRange(fronts);

        internal static RaidRoomInteractions Attach(RaidAssembly raid)
        {
            var existing = raid.GetComponent<RaidRoomInteractions>();
            if (existing) return existing;
            var runtime = raid.gameObject.AddComponent<RaidRoomInteractions>();
            runtime.Mount(raid.Rooms);
            return runtime;
        }

        private void Mount(IEnumerable<BakedRoom> rooms)
        {
            Material leaf = Tinted("Standard", new Color(.33f, .43f, .45f));
            Material handle = Tinted("Standard", new Color(.79f, .56f, .24f));
            foreach (BakedRoom room in rooms)
            {
                if (room.Prepared && room.Plan.Module.Id == PortalPrototypeLab.Id)
                    MountLabLockers(room);
                foreach (var volume in room.Plan.Module.FallVolumes)
                {
                    if (room.QuotaBridge is { } bridge &&
                        volume.Id.StartsWith(RaidQuotaBridgeRoom.DockFallVolume, StringComparison.Ordinal))
                    {
                        pits.Add(FallZone.ForDock(room.Root, bridge.DockFrame, volume));
                        continue;
                    }
                    var (min, max) = volume.Bounds;
                    Vector3 low = RaidPlan.Vector(min), high = RaidPlan.Vector(max);
                    pits.Add(new FallZone(room.Root, new Bounds((low + high) / 2, high - low)));
                }
                Rigidbody cabinetAnchor = null;
                foreach (var dressing in room.Plan.Module.Dressing)
                foreach (var front in dressing.MovingFronts)
                {
                    var panel = Find(room.Root, dressing.Name(front.Panel));
                    var pull = Find(room.Root, dressing.Name(front.Handle));
                    var pivot = room.Prepared ? room.Root.Find("Mechanisms/" + dressing.Name(front.Panel) + " pivot") :
                        RaidAssembly.Child(room.Root, dressing.Name(front.Panel) + " pivot");
                    if (!pivot) throw new InvalidOperationException($"{room.Plan.Module.Id}: missing prepared cabinet pivot.");
                    if (!room.Prepared)
                    {
                        pivot.localPosition = RaidPlan.Vector(dressing.Point(front.Pivot));
                        pivot.localRotation = Quaternion.LookRotation(RaidPlan.Vector(dressing.Direction(System.Numerics.Vector3.UnitZ)),
                            RaidPlan.Vector(dressing.Frame.Up));
                    }
                    var parts = new List<Collider> { panel.GetComponent<Collider>(), pull.GetComponent<Collider>() };
                    if (front.Tray != null) parts.Add(Find(room.Root, dressing.Name(front.Tray)).GetComponent<Collider>());
                    if (!room.Authored)
                    {
                        panel.GetComponent<Renderer>().sharedMaterial = leaf;
                        pull.GetComponent<Renderer>().sharedMaterial = handle;
                    }
                    foreach (var part in parts)
                    {
                        if (room.Prepared && (part.transform.parent != pivot || part is not MeshCollider { convex: true }))
                            throw new InvalidOperationException($"{room.Plan.Module.Id}/{part.name}: invalid prepared moving collider.");
                        if (!room.Prepared) part.transform.SetParent(pivot, true);
                    }
                    cabinetAnchor ??= CabinetFront.MountAnchor(room.Root);
                    panels.Add(new CabinetFront(room.Plan.Index + "/" + dressing.Name(front.Panel), pivot,
                        parts.ToArray(), cabinetAnchor, front.Angle, front.Travel));
                }
                if (room.Plan.Module.Id != MaintenanceTrench.Id) continue;
                var support = Find(room.Root, MaintenanceTrench.Bridge).GetComponent<Renderer>();
                support.enabled = false;
                float halfThickness = MaintenanceTrench.PlankThickness / 2;
                void Surface(string name, float from, float to, Material material) => Indicator(room.Root, name,
                    new Vector3((from + to) / 2, -halfThickness, MaintenanceTrench.BridgeZ),
                    new Vector3(to - from, MaintenanceTrench.PlankThickness, 2 * MaintenanceTrench.PlankHalfWidth), material);
                Surface("Plank landing west", 0, MaintenanceTrench.PitStart, support.sharedMaterial);
                Surface("Plank landing east", MaintenanceTrench.PitEnd, MaintenanceTrench.Length, support.sharedMaterial);
                Surface("Wood over shaft", MaintenanceTrench.PitStart, MaintenanceTrench.PitEnd,
                    Tinted("Standard", new Color(.39f, .23f, .12f)));
                Transform gate = Find(room.Root, MaintenanceTrench.Gate);
                gate.GetComponent<Renderer>().sharedMaterial = Tinted("Standard", new Color(.27f, .29f, .29f));
                Material signal = Tinted("Unlit/Color", InspectionShutter.ReadyColor);
                foreach (float sign in new[] { -1f, 1f })
                {
                    Indicator(room.Root, "Shutter status", new Vector3(MaintenanceTrench.GateX + sign * .17f,
                        2.24f, MaintenanceTrench.BridgeZ), new Vector3(.13f, .14f, .68f), signal);
                    Indicator(room.Root, "Trench edge", new Vector3(sign < 0 ? 5.98f : 11.52f, -.18f,
                        -3.28f), new Vector3(.045f, .15f, 1.3f), handle);
                    Indicator(room.Root, "Trench edge", new Vector3(sign < 0 ? 5.98f : 11.52f, -.18f,
                        -6.0f), new Vector3(.045f, .15f, 1.45f), handle);
                }
                shutters.Add(new InspectionShutter(room.Root, gate, signal));
            }
        }

        private void MountLabLockers(BakedRoom room)
        {
            var anchor = CabinetFront.MountAnchor(room.Root);
            foreach (string locker in PortalPrototypeLab.LockerNames)
            {
                string prefix = "L03_Collider_Locker" + locker;
                var door = room.CollidersById[prefix + "_Door"];
                var pull = room.CollidersById[prefix + "_Pull"];
                var pivot = door.transform.parent;
                var front = new CabinetFront(room.Plan.Index + "/" + prefix, pivot,
                    new[] { door, pull }, anchor, PortalPrototypeLab.LockerOpenAngle, 0f) { Detachable = true };
                var hinge = pivot.GetComponent<HingeJoint>();
                // Offset the pin into the aisle to clear the jamb past a right angle.
                // The authored closed pose of the door and handle stays in place.
                hinge.anchor = new Vector3(.025f, 0f, 0f);
                hinge.connectedAnchor = anchor.transform.InverseTransformPoint(pivot.TransformPoint(hinge.anchor));
                // Arctic Study Passage Gym Locker uses these same joint break limits.
                hinge.breakForce = hinge.breakTorque = 600f;
                panels.Add(front);
            }
        }

        private static Transform Find(Transform root, string id)
        {
            var transform = root.Find(id);
            if (!transform)
                foreach (var part in root.GetComponentsInChildren<Collider>(true))
                    if (part.name == id) { transform = part.transform; break; }
            return transform ? transform : throw new InvalidOperationException($"Missing raid fixture {root.name}/{id}.");
        }

        private Material Tinted(string shaderName, Color color)
        {
            var shader = Shader.Find(shaderName);
            if (!shader) shader = Shader.Find("Standard");
            var material = new Material(shader) { color = color };
            materials.Add(material);
            return material;
        }

        private static void Indicator(Transform root, string name, Vector3 center, Vector3 size, Material color)
        {
            var marker = GameObject.CreatePrimitive(PrimitiveType.Cube);
            marker.name = name;
            marker.transform.SetParent(root, false);
            marker.transform.localPosition = center;
            marker.transform.localScale = size;
            marker.GetComponent<BoxCollider>().enabled = false;
            marker.GetComponent<Renderer>().sharedMaterial = color;
        }

        internal bool CatchesFall(Vector3 previous, Vector3 current)
        {
            foreach (var pit in pits)
                if (pit.Catches(previous, current)) return true;
            return false;
        }

        internal bool TryShaftUp(Vector3 point, out Vector3 up)
        {
            foreach (var pit in pits)
                if (pit.TryUp(point, out up)) return true;
            up = default;
            return false;
        }

        internal bool Advance(Vector3 feet, float height, float elapsed, int occupiedLayers)
        {
            bool hurt = false;
            foreach (var shutter in shutters) hurt |= shutter.Move(feet, height, elapsed, occupiedLayers);
            return hurt;
        }

        private void OnDestroy()
        {
            foreach (Material material in materials)
                if (Application.isPlaying) Destroy(material); else DestroyImmediate(material);
        }

        private readonly struct FallZone
        {
            private readonly Transform root;
            private readonly Bounds bounds;
            private readonly float lateralSlope;

            internal FallZone(Transform root, Bounds bounds, float lateralSlope = 0)
            {
                this.root = root;
                this.bounds = bounds;
                this.lateralSlope = lateralSlope;
            }

            internal static FallZone ForDock(Transform room, Transform dock, Block volume)
            {
                var corners = volume.Vertices.Select(point =>
                    dock.InverseTransformPoint(room.TransformPoint(RaidPlan.Vector(point)))).ToArray();
                // Block.Span preserves corresponding cross-section corners.
                // Remove their lateral change to get exact box coordinates for
                // both straight strips and the flared entrance shoulders.
                Vector3 edge = corners[4] - corners[0];
                float slope = edge.x / edge.z;
                return new FallZone(dock, RaidPlan.BoundsOf(corners.Select(point => Shear(point, slope))), slope);
            }

            internal bool Catches(Vector3 previous, Vector3 current)
            {
                Vector3 end = Local(current);
                if (bounds.Contains(end)) return true;
                Vector3 start = Local(previous);
                Vector3 move = end - start;
                // A bounded sweep catches high-speed falls without connecting unrelated teleported positions.
                return move.y < 0 && (current - previous).sqrMagnitude <= 25 &&
                    bounds.IntersectRay(new Ray(start, move), out float distance) &&
                    distance <= move.magnitude;
            }

            internal bool TryUp(Vector3 point, out Vector3 up)
            {
                Vector3 local = Local(point);
                Vector3 min = bounds.min, max = bounds.max;
                up = root.up;
                return local.y >= min.y && local.y <= .5f && local.x >= min.x && local.x <= max.x &&
                    local.z >= min.z && local.z <= max.z;
            }

            private Vector3 Local(Vector3 point) => Shear(root.InverseTransformPoint(point), lateralSlope);
            private static Vector3 Shear(Vector3 local, float slope) =>
                new Vector3(local.x - slope * local.z, local.y, local.z);
        }
    }

    internal sealed class InspectionShutter
    {
        internal static readonly Color ReadyColor = new(.16f, .72f, .42f);
        private static readonly Color WarningColor = new(1f, .66f, .08f);
        private static readonly Color ClosedColor = new(.92f, .18f, .07f);
        internal enum Stage { Armed, Warning, Closing, Closed, Opening, Rearming }

        private readonly Transform room, gate;
        private readonly Vector3 raised, bladeCenter, bladeSize;
        private readonly Material signal;
        private float timer, depth;
        internal Stage State { get; private set; }

        internal InspectionShutter(Transform room, Transform gate, Material signal)
        {
            this.room = room;
            this.gate = gate.parent == room ? gate : gate.parent;
            this.signal = signal;
            raised = this.gate.localPosition;
            var collider = gate.GetComponent<Collider>();
            Bounds shape = collider switch
            {
                BoxCollider box => new Bounds(box.center, box.size),
                MeshCollider mesh => mesh.sharedMesh.bounds,
                _ => throw new InvalidOperationException("The inspection shutter requires a solid blade."),
            };
            bladeCenter = room.InverseTransformPoint(gate.TransformPoint(shape.center));
            bladeSize = Vector3.Scale(shape.size, gate.localScale);
        }

        internal bool Move(Vector3 feet, float height, float elapsed, int occupiedLayers)
        {
            Vector3 local = room.InverseTransformPoint(feet);
            float x = Mathf.Abs(local.x - MaintenanceTrench.GateX);
            float z = Mathf.Abs(local.z - MaintenanceTrench.BridgeZ);
            bool approached = x < 1.8f && z < MaintenanceTrench.Opening / 2 && local.y > -.18f && local.y < 1.4f;
            switch (State)
            {
                case Stage.Armed:
                    if (approached) { timer = 1.35f; Set(Stage.Warning, WarningColor); }
                    break;
                case Stage.Warning:
                    if ((timer -= elapsed) <= 0) Set(Stage.Closing, WarningColor);
                    break;
                case Stage.Closing:
                    float next = Mathf.MoveTowards(depth, MaintenanceTrench.GateTravel, elapsed * 2.25f);
                    float edge = bladeCenter.y - next - bladeSize.y / 2;
                    bool hit = local.y + height >= edge && local.y < edge + bladeSize.y &&
                        x < bladeSize.x / 2 + .32f && z < MaintenanceTrench.Opening / 2 + .24f;
                    if (hit || Physics.CheckBox(room.TransformPoint(bladeCenter - Vector3.up * next), bladeSize / 2,
                        room.rotation, occupiedLayers, QueryTriggerInteraction.Ignore))
                    {
                        Set(Stage.Opening, ClosedColor);
                        return hit;
                    }
                    Slide(next);
                    if (next == MaintenanceTrench.GateTravel) { timer = 1.65f; Set(Stage.Closed, ClosedColor); }
                    break;
                case Stage.Closed:
                    if ((timer -= elapsed) <= 0) Set(Stage.Opening, ClosedColor);
                    break;
                case Stage.Opening:
                    Slide(Mathf.MoveTowards(depth, 0, elapsed * 3f));
                    if (depth == 0) Set(Stage.Rearming, ReadyColor);
                    break;
                case Stage.Rearming:
                    if (!approached) Set(Stage.Armed, ReadyColor);
                    break;
            }
            return false;
        }

        private void Slide(float extension)
        {
            depth = extension;
            gate.localPosition = raised - Vector3.up * depth;
        }

        private void Set(Stage stage, Color color)
        {
            State = stage;
            signal.color = color;
        }
    }
}
