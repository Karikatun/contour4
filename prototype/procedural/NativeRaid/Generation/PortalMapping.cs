using UnityEngine;

namespace Contour4.NativeRaid.Runtime
{
    internal readonly struct PortalMapping
    {
        private static readonly Quaternion HalfTurn = Quaternion.AngleAxis(180f, Vector3.up);

        internal Vector3 Source { get; }
        internal Vector3 Destination { get; }
        internal Quaternion Rotation { get; }

        internal PortalMapping(Vector3 source, Vector3 destination, Quaternion rotation)
        {
            Source = source;
            Destination = destination;
            Rotation = rotation;
        }

        internal static PortalMapping Between(Vector3 source, Quaternion sourceOrientation,
            Vector3 destination, Quaternion destinationOrientation) =>
            new PortalMapping(source, destination, destinationOrientation * HalfTurn * Quaternion.Inverse(sourceOrientation));

        internal Vector3 MapPoint(Vector3 point) => Destination + Rotation * (point - Source);

        internal PortalMapping Inverse() => new PortalMapping(Destination, Source, Quaternion.Inverse(Rotation));

        internal static bool TryCrossing(Vector3 before, Vector3 after, float depth, out float fraction)
        {
            fraction = float.PositiveInfinity;
            if (!(before.z < depth && after.z >= depth)) return false;
            fraction = (depth - before.z) / (after.z - before.z);
            return true;
        }
    }
}
