using System;
using System.Collections.Generic;
using System.Linq;

namespace Contour4.Procedural.Catalog
{
    public static class ModuleCatalog
    {
        public static IEnumerable<GrayModule> Rooms() => Factories().Select(create => create());

        internal static IEnumerable<Func<GrayModule>> Factories(bool freightThrough = false)
        {
            yield return () => StorageCupboard.Create();
            // With a physical far exit the designated cart lane passes the overhead feed
            // on the far side of the stand; the other aisle crosses its floor cable.
            yield return () => freightThrough ? CalibrationSector.CreateWithFreightExit() : CalibrationSector.Create();
            yield return () => freightThrough ? SampleStorage.CreateWithFreightExit() : SampleStorage.Create();
            yield return () => StraightCorridor.Create();
            yield return () => StraightCorridor.Create(longForm: true);
            yield return () => ElbowCorridor.Create();
            yield return () => JunctionCorridor.Create();
            yield return () => ObservationLab.Create();
            yield return () => UpperExitCorridor.Create();
            yield return () => ShaftPlant.Create();
            yield return () => SampleStorage.Create(narrow: true);
            yield return () => ObservationLab.Create(brokenFloor: true);
            yield return () => QuarterTurnBridge.Create();
            yield return () => SpiralCorridor.Create();
            yield return () => OpposedChambers.Create();
            yield return () => OpposedChambers.Create(floorToFloor: true);
            yield return () => RightAngleChambers.Create();
            yield return () => UShapeShaft.Create();
            yield return () => GalleryChamber.Create();
            yield return () => NicheChamber.Create();
            yield return () => MaintenanceTrench.Create();
            foreach (int mask in SphericalChamber.VariantMasks)
                yield return () => SphericalChamber.Create(mask);
            yield return () => MobiusHall.Create();
            yield return PortalPrototypeLab.Create;
        }
    }
}
