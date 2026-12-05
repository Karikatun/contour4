using System.Collections.Generic;
using System.Linq;
using Contour4.Procedural.Catalog;
using UnityEngine;

namespace Contour4.NativeRaid.Runtime
{
    internal sealed class RaidFreightSeam
    {
        private const float SleeveOffset = 3.10f;
        private const float ApertureHalfWidth = RoomOpening.CartWidth / 2;
        private const float DispatchHalfWidth = 4.375f, StorageHalfWidth = 7.50f;

        internal RaidPlan.End Dispatch { get; }
        internal RaidPlan.End Storage { get; }
        internal Block DispatchShoulder { get; }
        internal Block StorageShoulder { get; }
        private readonly Block dispatchShell, storageShell;

        private RaidFreightSeam(RaidPlan.End dispatch, RaidPlan.End storage, Block dispatchShell, Block storageShell)
        {
            Dispatch = dispatch;
            Storage = storage;
            this.dispatchShell = dispatchShell;
            this.storageShell = storageShell;
            // Catalog right opposes the Unity fitout's X, and opposite thresholds mirror it again.
            DispatchShoulder = RaidServiceSeam.CutSleeve(dispatch, dispatchShell.Id, -DispatchHalfWidth,
                -ApertureHalfWidth, 0, RaidServiceSeam.CeilingHeight, -SleeveOffset);
            StorageShoulder = RaidServiceSeam.CutSleeve(storage, storageShell.Id, ApertureHalfWidth,
                StorageHalfWidth, 0, RaidServiceSeam.CeilingHeight, SleeveOffset);
        }

        internal static RaidFreightSeam Find(IReadOnlyList<(RaidPlan.End From, RaidPlan.End To)> passages)
        {
            foreach (var (from, to) in passages)
                if (TryCreate(from, to, out RaidFreightSeam seam)) return seam;
            return null;
        }

        internal static bool TryCreate(RaidPlan.End first, RaidPlan.End second, out RaidFreightSeam seam)
        {
            seam = null;
            if (Is(second, FreightServiceRoom.Dispatch, "east")) (first, second) = (second, first);
            if (!Is(first, FreightServiceRoom.Dispatch, "east") || !Is(second, "sample-storage", "main-entry") ||
                !OpenCartDock(first) || !OpenCartDock(second) || !RaidServiceSeam.FramesMatch(first, second) ||
                !TryShoulder(first, "east-wall-left", -DispatchHalfWidth, -ApertureHalfWidth, out Block dispatch) ||
                !TryShoulder(second, "west-wall-right", ApertureHalfWidth, StorageHalfWidth, out Block storage))
                return false;

            seam = new RaidFreightSeam(first, second, dispatch, storage);
            return true;
        }

        private static bool Is(RaidPlan.End end, string room, string dock) =>
            end.Room != null && end.Room.Module.Id == room && end.Dock.Id == dock;

        private static bool OpenCartDock(RaidPlan.End end) => end.Dock.Use == DockUse.Physical &&
            end.Dock.MaxCargo == Cargo.Cart && end.Dock.Opening == RoomOpening.Cart &&
            end.Room.OpenPlugs.Contains(end.Dock.PlugId);

        private static bool TryShoulder(RaidPlan.End end, string id, float left, float right, out Block shell)
        {
            shell = end.Room.Module.Geometry.SingleOrDefault(block => block.Id == id && block.Role == BlockRole.Shell);
            if (shell == null || shell.Vertices.Length != 8) return false;
            var expected = Block.Box(id, BlockRole.Shell, end.Dock.Threshold, -RaidServiceSeam.WallDepth, 0,
                0, RaidServiceSeam.CeilingHeight, left, right);
            return RaidServiceSeam.SameCorners(shell.Vertices.Select(RaidPlan.Vector).ToArray(),
                expected.Vertices.Select(RaidPlan.Vector).ToArray());
        }

        internal bool Install(Transform raid, BakedRoom dispatch, BakedRoom storage, RaidInteriorFitout fitout,
            int layer, ICollection<Mesh> meshes)
        {
            if (!RaidServiceSeam.TryMount(dispatch, dispatchShell, out var dispatchMount, generatedBox: true) ||
                !RaidServiceSeam.TryMount(storage, storageShell, out var storageMount)) return false;

            Mesh a = RaidServiceSeam.MeshFor(DispatchShoulder, dispatchMount.FromRoom);
            Mesh b = RaidServiceSeam.MeshFor(StorageShoulder, storageMount.FromRoom);
            meshes.Add(a);
            meshes.Add(b);
            var work = RaidAssembly.Child(raid, $"Shared freight seam {Dispatch.Room.Index} {Storage.Room.Index}");
            work.gameObject.SetActive(false);
            work.SetPositionAndRotation(Dispatch.Sill, Quaternion.LookRotation(Dispatch.Outward, Dispatch.Up));
            work.gameObject.layer = layer;
            var sleeve = RaidAssembly.Child(work, "Shoulder sleeve");
            sleeve.localPosition = Vector3.right * SleeveOffset;
            sleeve.gameObject.layer = layer;
            fitout.InstallServiceSeam(sleeve);
            dispatchMount.Filter.sharedMesh = a;
            storageMount.Filter.sharedMesh = b;
            work.gameObject.SetActive(true);
            return true;
        }
    }
}
