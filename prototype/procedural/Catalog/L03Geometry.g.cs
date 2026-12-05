// Generated from the approved L03 v109 scene by Build-L03V109Roompack.py.
using System.Numerics;

namespace Contour4.Procedural.Catalog
{
    internal static class L03Geometry
    {
        internal static void AddColliders(GrayModule module)
        {
            module.Geometry.Add(Block.Box("L03_Collider_CeilingBeam_-1.26", BlockRole.Shell,
                new ModulePose(new Vector3(0f, 3.3599999f, -1.25999999f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -5.5f, 5.5f, -0.15f, 0.15f, -0.1f, 0.1f));
            module.Geometry.Add(Block.Box("L03_Collider_CeilingBeam_-3.85", BlockRole.Shell,
                new ModulePose(new Vector3(0f, 3.3599999f, -3.8499999f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -5.5f, 5.5f, -0.15f, 0.15f, -0.1f, 0.1f));
            module.Geometry.Add(Block.Box("L03_Collider_CeilingBeam_1.61", BlockRole.Shell,
                new ModulePose(new Vector3(0f, 3.3599999f, 1.61000001f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -5.5f, 5.5f, -0.15f, 0.15f, -0.1f, 0.1f));
            module.Geometry.Add(Block.Box("L03_Collider_CeilingBeam_4.03", BlockRole.Shell,
                new ModulePose(new Vector3(0f, 3.3599999f, 4.03000021f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -5.5f, 5.5f, -0.15f, 0.15f, -0.1f, 0.1f));
            module.Geometry.Add(Block.Box("L03_Collider_ChamberBack", BlockRole.Fixture,
                new ModulePose(new Vector3(3.07999992f, 1.64999998f, 2.05500007f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.50999999f, 0.50999999f, -0.5f, 0.5f, -0.045f, 0.045f));
            module.Geometry.Add(Block.Box("L03_Collider_ChamberBase", BlockRole.Fixture,
                new ModulePose(new Vector3(3.07999992f, 1.10000002f, 1.54999995f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.63f, 0.63f, -0.05f, 0.05f, -0.55000001f, 0.55000001f));
            module.Geometry.Add(Block.Box("L03_Collider_ChamberCap", BlockRole.Fixture,
                new ModulePose(new Vector3(3.07999992f, 2.2249999f, 1.54999995f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.63f, 0.63f, -0.075f, 0.075f, -0.55000001f, 0.55000001f));
            module.Geometry.Add(Block.Box("L03_Collider_ChamberLeft", BlockRole.Fixture,
                new ModulePose(new Vector3(2.51499987f, 1.64999998f, 1.54999995f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.065f, 0.065f, -0.5f, 0.5f, -0.55000001f, 0.55000001f));
            module.Geometry.Add(Block.Box("L03_Collider_ChamberRight", BlockRole.Fixture,
                new ModulePose(new Vector3(3.64499998f, 1.64999998f, 1.54999995f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.065f, 0.065f, -0.5f, 0.5f, -0.55000001f, 0.55000001f));
            module.Geometry.Add(Block.Box("L03_Collider_Door", BlockRole.Fixture,
                new ModulePose(new Vector3(3.07999992f, 1.64999998f, 0.96200001f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.55000001f, 0.55000001f, -0.55000001f, 0.55000001f, -0.05f, 0.05f));
            module.Geometry.Add(Block.Box("L03_Collider_EastHeader", BlockRole.Shell,
                new ModulePose(new Vector3(5.61000013f, 3.3900001f, -2.70000005f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.11f, 0.11f, -0.31f, 0.31f, -1.14999998f, 1.14999998f));
            module.Geometry.Add(Block.Box("L03_Collider_EastNorth", BlockRole.Shell,
                new ModulePose(new Vector3(5.61000013f, 1.85000002f, 1.52499998f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.11f, 0.11f, -1.85000002f, 1.85000002f, -3.07500005f, 3.07500005f));
            module.Geometry.Add(Block.Box("L03_Collider_EastSouth", BlockRole.Shell,
                new ModulePose(new Vector3(5.61000013f, 1.85000002f, -4.32499981f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.11f, 0.11f, -1.85000002f, 1.85000002f, -0.475f, 0.475f));
            module.Geometry.Add(Block.Box("L03_Collider_Floor", BlockRole.Floor,
                new ModulePose(new Vector3(0f, -0.07f, -0.1f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -5.67999983f, 5.67999983f, -0.07f, 0.07f, -4.88000011f, 4.88000011f));
            module.Geometry.Add(Block.Box("L03_Collider_LockerNorth_Back", BlockRole.Fixture,
                new ModulePose(new Vector3(-5.46500015f, 1.08500004f, 1.96000004f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.02f, 0.02f, -1.08500004f, 1.08500004f, -0.44100002f, 0.44100002f));
            module.Geometry.Add(Block.Box("L03_Collider_LockerNorth_LootDeck", BlockRole.Fixture,
                new ModulePose(new Vector3(-5.02699995f, 1.56799996f, 1.96000004f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.41499999f, 0.41499999f, -0.027f, 0.027f, -0.39849999f, 0.39849999f));
            module.Geometry.Add(Block.Box("L03_Collider_LockerNorth_Roof", BlockRole.Fixture,
                new ModulePose(new Vector3(-4.98699999f, 2.15300012f, 1.96000004f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.45699998f, 0.45699998f, -0.017f, 0.017f, -0.44100002f, 0.44100002f));
            module.Geometry.Add(Block.Box("L03_Collider_LockerNorth_SideFar", BlockRole.Fixture,
                new ModulePose(new Vector3(-4.98699999f, 1.0675f, 2.38100004f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.45699998f, 0.45699998f, -1.06749999f, 1.06749999f, -0.02f, 0.02f));
            module.Geometry.Add(Block.Box("L03_Collider_LockerNorth_SideNear", BlockRole.Fixture,
                new ModulePose(new Vector3(-4.98699999f, 1.0675f, 1.53900003f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.45699998f, 0.45699998f, -1.06749999f, 1.06749999f, -0.02f, 0.02f));
            module.Geometry.Add(Block.Box("L03_Collider_LockerSouth_Back", BlockRole.Fixture,
                new ModulePose(new Vector3(-5.46500015f, 1.08500004f, 1f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.02f, 0.02f, -1.08500004f, 1.08500004f, -0.44100002f, 0.44100002f));
            module.Geometry.Add(Block.Box("L03_Collider_LockerSouth_LootDeck", BlockRole.Fixture,
                new ModulePose(new Vector3(-5.02699995f, 1.56799996f, 1f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.41499999f, 0.41499999f, -0.027f, 0.027f, -0.39849999f, 0.39849999f));
            module.Geometry.Add(Block.Box("L03_Collider_LockerSouth_Roof", BlockRole.Fixture,
                new ModulePose(new Vector3(-4.98699999f, 2.15300012f, 1f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.45699998f, 0.45699998f, -0.017f, 0.017f, -0.44100002f, 0.44100002f));
            module.Geometry.Add(Block.Box("L03_Collider_LockerSouth_SideFar", BlockRole.Fixture,
                new ModulePose(new Vector3(-4.98699999f, 1.0675f, 1.421f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.45699998f, 0.45699998f, -1.06749999f, 1.06749999f, -0.02f, 0.02f));
            module.Geometry.Add(Block.Box("L03_Collider_LockerSouth_SideNear", BlockRole.Fixture,
                new ModulePose(new Vector3(-4.98699999f, 1.0675f, 0.579f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.45699998f, 0.45699998f, -1.06749999f, 1.06749999f, -0.02f, 0.02f));
            module.Geometry.Add(Block.Box("L03_Collider_North", BlockRole.Shell,
                new ModulePose(new Vector3(0f, 1.85000002f, 4.71000004f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -5.71999979f, 5.71999979f, -1.85000002f, 1.85000002f, -0.11f, 0.11f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_1_Deck_3", BlockRole.Fixture,
                new ModulePose(new Vector3(-0.44999999f, 1.56999997f, 4.19500017f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -1.20000005f, 1.20000005f, -0.0525f, 0.0525f, -0.32870001f, 0.32870001f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_1_Deck_4", BlockRole.Fixture,
                new ModulePose(new Vector3(-0.44999999f, 2.21999998f, 4.19500017f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -1.20000005f, 1.20000005f, -0.0525f, 0.0525f, -0.32870001f, 0.32870001f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_1_Deck_Hide", BlockRole.Fixture,
                new ModulePose(new Vector3(-0.44999999f, 1.14749996f, 4.19500017f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -1.20000005f, 1.20000005f, -0.0525f, 0.0525f, -0.32870001f, 0.32870001f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_1_FootEastBack", BlockRole.Fixture,
                new ModulePose(new Vector3(0.70300001f, 0.03f, 4.48909998f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.08f, 0.08f, -0.029f, 0.029f, -0.08649999f, 0.08649999f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_1_FootEastFront", BlockRole.Fixture,
                new ModulePose(new Vector3(0.70300001f, 0.03f, 3.90089989f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.08f, 0.08f, -0.029f, 0.029f, -0.08649999f, 0.08649999f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_1_FootWestBack", BlockRole.Fixture,
                new ModulePose(new Vector3(-1.60300004f, 0.03f, 4.48909998f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.08f, 0.08f, -0.029f, 0.029f, -0.08649999f, 0.08649999f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_1_FootWestFront", BlockRole.Fixture,
                new ModulePose(new Vector3(-1.60300004f, 0.03f, 3.90089989f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.08f, 0.08f, -0.029f, 0.029f, -0.08649999f, 0.08649999f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_1_HideScreen", BlockRole.Fixture,
                new ModulePose(new Vector3(-1.13999999f, 0.79000002f, 3.82737494f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.44999999f, 0.44999999f, -0.745f, 0.745f, -0.021625f, 0.021625f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_1_Lip_3", BlockRole.Fixture,
                new ModulePose(new Vector3(-0.44999999f, 1.56999997f, 3.8645699f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -1.20000005f, 1.20000005f, -0.0375f, 0.0375f, -0.0151375f, 0.0151375f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_1_Lip_4", BlockRole.Fixture,
                new ModulePose(new Vector3(-0.44999999f, 2.21999998f, 3.8645699f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -1.20000005f, 1.20000005f, -0.0375f, 0.0375f, -0.0151375f, 0.0151375f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_1_Lip_Hide", BlockRole.Fixture,
                new ModulePose(new Vector3(-0.44999999f, 1.14749996f, 3.8645699f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -1.20000005f, 1.20000005f, -0.0375f, 0.0375f, -0.0151375f, 0.0151375f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_1_PostEastBack", BlockRole.Fixture,
                new ModulePose(new Vector3(0.70300001f, 1.42999995f, 4.48909998f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.0415f, 0.0415f, -1.40999996f, 1.40999996f, -0.0358975f, 0.0358975f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_1_PostEastFront", BlockRole.Fixture,
                new ModulePose(new Vector3(0.70300001f, 1.42999995f, 3.90089989f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.0415f, 0.0415f, -1.40999996f, 1.40999996f, -0.0358975f, 0.0358975f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_1_PostWestBack", BlockRole.Fixture,
                new ModulePose(new Vector3(-1.60300004f, 1.42999995f, 4.48909998f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.0415f, 0.0415f, -1.40999996f, 1.40999996f, -0.0358975f, 0.0358975f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_1_PostWestFront", BlockRole.Fixture,
                new ModulePose(new Vector3(-1.60300004f, 1.42999995f, 3.90089989f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.0415f, 0.0415f, -1.40999996f, 1.40999996f, -0.0358975f, 0.0358975f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_1_RearGuard", BlockRole.Fixture,
                new ModulePose(new Vector3(-0.44999999f, 2.20499992f, 4.50553513f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -1.12999999f, 1.12999999f, -0.42500001f, 0.42500001f, -0.02076f, 0.02076f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_2_Deck_3", BlockRole.Fixture,
                new ModulePose(new Vector3(2.22000003f, 1.56999997f, 4.19500017f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -1.28999996f, 1.28999996f, -0.0525f, 0.0525f, -0.32870001f, 0.32870001f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_2_Deck_4", BlockRole.Fixture,
                new ModulePose(new Vector3(2.22000003f, 2.21999998f, 4.19500017f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -1.28999996f, 1.28999996f, -0.0525f, 0.0525f, -0.32870001f, 0.32870001f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_2_Deck_Hide", BlockRole.Fixture,
                new ModulePose(new Vector3(2.22000003f, 1.14749996f, 4.19500017f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -1.28999996f, 1.28999996f, -0.0525f, 0.0525f, -0.32870001f, 0.32870001f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_2_FootEastBack", BlockRole.Fixture,
                new ModulePose(new Vector3(3.46300006f, 0.03f, 4.48909998f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.08f, 0.08f, -0.029f, 0.029f, -0.08649999f, 0.08649999f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_2_FootEastFront", BlockRole.Fixture,
                new ModulePose(new Vector3(3.46300006f, 0.03f, 3.90089989f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.08f, 0.08f, -0.029f, 0.029f, -0.08649999f, 0.08649999f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_2_FootWestBack", BlockRole.Fixture,
                new ModulePose(new Vector3(0.977f, 0.03f, 4.48909998f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.08f, 0.08f, -0.029f, 0.029f, -0.08649999f, 0.08649999f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_2_FootWestFront", BlockRole.Fixture,
                new ModulePose(new Vector3(0.977f, 0.03f, 3.90089989f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.08f, 0.08f, -0.029f, 0.029f, -0.08649999f, 0.08649999f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_2_HideScreen", BlockRole.Fixture,
                new ModulePose(new Vector3(2.99000001f, 0.79000002f, 3.82737494f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.44999999f, 0.44999999f, -0.745f, 0.745f, -0.021625f, 0.021625f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_2_Lip_3", BlockRole.Fixture,
                new ModulePose(new Vector3(2.22000003f, 1.56999997f, 3.8645699f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -1.28999996f, 1.28999996f, -0.0375f, 0.0375f, -0.0151375f, 0.0151375f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_2_Lip_4", BlockRole.Fixture,
                new ModulePose(new Vector3(2.22000003f, 2.21999998f, 3.8645699f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -1.28999996f, 1.28999996f, -0.0375f, 0.0375f, -0.0151375f, 0.0151375f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_2_Lip_Hide", BlockRole.Fixture,
                new ModulePose(new Vector3(2.22000003f, 1.14749996f, 3.8645699f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -1.28999996f, 1.28999996f, -0.0375f, 0.0375f, -0.0151375f, 0.0151375f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_2_PostEastBack", BlockRole.Fixture,
                new ModulePose(new Vector3(3.46300006f, 1.42999995f, 4.48909998f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.0415f, 0.0415f, -1.40999996f, 1.40999996f, -0.0358975f, 0.0358975f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_2_PostEastFront", BlockRole.Fixture,
                new ModulePose(new Vector3(3.46300006f, 1.42999995f, 3.90089989f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.0415f, 0.0415f, -1.40999996f, 1.40999996f, -0.0358975f, 0.0358975f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_2_PostWestBack", BlockRole.Fixture,
                new ModulePose(new Vector3(0.977f, 1.42999995f, 4.48909998f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.0415f, 0.0415f, -1.40999996f, 1.40999996f, -0.0358975f, 0.0358975f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_2_PostWestFront", BlockRole.Fixture,
                new ModulePose(new Vector3(0.977f, 1.42999995f, 3.90089989f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.0415f, 0.0415f, -1.40999996f, 1.40999996f, -0.0358975f, 0.0358975f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_2_RearGuard", BlockRole.Fixture,
                new ModulePose(new Vector3(2.22000003f, 2.20499992f, 4.50553513f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -1.22000003f, 1.22000003f, -0.42500001f, 0.42500001f, -0.02076f, 0.02076f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_3_Deck_1", BlockRole.Fixture,
                new ModulePose(new Vector3(4.48999977f, 0.23999999f, 4.19500017f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.76999998f, 0.76999998f, -0.0525f, 0.0525f, -0.32870001f, 0.32870001f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_3_Deck_2", BlockRole.Fixture,
                new ModulePose(new Vector3(4.48999977f, 0.90999997f, 4.19500017f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.76999998f, 0.76999998f, -0.0525f, 0.0525f, -0.32870001f, 0.32870001f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_3_Deck_3", BlockRole.Fixture,
                new ModulePose(new Vector3(4.48999977f, 1.56999997f, 4.19500017f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.76999998f, 0.76999998f, -0.0525f, 0.0525f, -0.32870001f, 0.32870001f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_3_Deck_4", BlockRole.Fixture,
                new ModulePose(new Vector3(4.48999977f, 2.21999998f, 4.19500017f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.76999998f, 0.76999998f, -0.0525f, 0.0525f, -0.32870001f, 0.32870001f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_3_FootEastBack", BlockRole.Fixture,
                new ModulePose(new Vector3(5.21299982f, 0.03f, 4.48909998f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.08f, 0.08f, -0.029f, 0.029f, -0.08649999f, 0.08649999f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_3_FootEastFront", BlockRole.Fixture,
                new ModulePose(new Vector3(5.21299982f, 0.03f, 3.90089989f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.08f, 0.08f, -0.029f, 0.029f, -0.08649999f, 0.08649999f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_3_FootWestBack", BlockRole.Fixture,
                new ModulePose(new Vector3(3.76699996f, 0.03f, 4.48909998f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.08f, 0.08f, -0.029f, 0.029f, -0.08649999f, 0.08649999f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_3_FootWestFront", BlockRole.Fixture,
                new ModulePose(new Vector3(3.76699996f, 0.03f, 3.90089989f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.08f, 0.08f, -0.029f, 0.029f, -0.08649999f, 0.08649999f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_3_Lip_1", BlockRole.Fixture,
                new ModulePose(new Vector3(4.48999977f, 0.23999999f, 3.8645699f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.76999998f, 0.76999998f, -0.0375f, 0.0375f, -0.0151375f, 0.0151375f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_3_Lip_2", BlockRole.Fixture,
                new ModulePose(new Vector3(4.48999977f, 0.90999997f, 3.8645699f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.76999998f, 0.76999998f, -0.0375f, 0.0375f, -0.0151375f, 0.0151375f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_3_Lip_3", BlockRole.Fixture,
                new ModulePose(new Vector3(4.48999977f, 1.56999997f, 3.8645699f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.76999998f, 0.76999998f, -0.0375f, 0.0375f, -0.0151375f, 0.0151375f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_3_Lip_4", BlockRole.Fixture,
                new ModulePose(new Vector3(4.48999977f, 2.21999998f, 3.8645699f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.76999998f, 0.76999998f, -0.0375f, 0.0375f, -0.0151375f, 0.0151375f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_3_PostEastBack", BlockRole.Fixture,
                new ModulePose(new Vector3(5.21299982f, 1.42999995f, 4.48909998f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.0415f, 0.0415f, -1.40999996f, 1.40999996f, -0.0358975f, 0.0358975f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_3_PostEastFront", BlockRole.Fixture,
                new ModulePose(new Vector3(5.21299982f, 1.42999995f, 3.90089989f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.0415f, 0.0415f, -1.40999996f, 1.40999996f, -0.0358975f, 0.0358975f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_3_PostWestBack", BlockRole.Fixture,
                new ModulePose(new Vector3(3.76699996f, 1.42999995f, 4.48909998f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.0415f, 0.0415f, -1.40999996f, 1.40999996f, -0.0358975f, 0.0358975f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_3_PostWestFront", BlockRole.Fixture,
                new ModulePose(new Vector3(3.76699996f, 1.42999995f, 3.90089989f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.0415f, 0.0415f, -1.40999996f, 1.40999996f, -0.0358975f, 0.0358975f));
            module.Geometry.Add(Block.Box("L03_Collider_Rack_3_RearGuard", BlockRole.Fixture,
                new ModulePose(new Vector3(4.48999977f, 1.42499995f, 4.50553513f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.69999999f, 0.69999999f, -1.20500005f, 1.20500005f, -0.02076f, 0.02076f));
            module.Geometry.Add(Block.Box("L03_Collider_SouthEast", BlockRole.Shell,
                new ModulePose(new Vector3(3.32500005f, 1.85000002f, -4.90999985f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -2.17499995f, 2.17499995f, -1.85000002f, 1.85000002f, -0.11f, 0.11f));
            module.Geometry.Add(Block.Box("L03_Collider_SouthHeader", BlockRole.Shell,
                new ModulePose(new Vector3(0f, 3.3900001f, -4.90999985f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -1.14999998f, 1.14999998f, -0.31f, 0.31f, -0.11f, 0.11f));
            module.Geometry.Add(Block.Box("L03_Collider_SouthWest", BlockRole.Shell,
                new ModulePose(new Vector3(-3.32500005f, 1.85000002f, -4.90999985f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -2.17499995f, 2.17499995f, -1.85000002f, 1.85000002f, -0.11f, 0.11f));
            module.Geometry.Add(Block.Box("L03_Collider_StationConsole", BlockRole.Fixture,
                new ModulePose(new Vector3(2.04999995f, 1.20500004f, 1.43499994f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.33500001f, 0.33500001f, -0.155f, 0.155f, -0.275f, 0.275f));
            module.Geometry.Add(Block.Box("L03_Collider_WeaponDisplay", BlockRole.Fixture,
                new ModulePose(new Vector3(-2.19999981f, 1.50699997f, 0.43499988f), new Vector3(0f, 0f, -0.99999994f),
                    new Vector3(0f, 0.99999994f, 0f)), -0.5255f, 0.5255f, -0.23749999f, 0.23749999f, -0.159f, 0.159f));
            module.Geometry.Add(Block.Box("L03_Collider_West", BlockRole.Shell,
                new ModulePose(new Vector3(-5.61000013f, 1.85000002f, -0.1f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.11f, 0.11f, -1.85000002f, 1.85000002f, -4.69999981f, 4.69999981f));
            module.Geometry.Add(Block.Box("L03_Collider_ProjectorBench", BlockRole.Fixture,
                new ModulePose(new Vector3(-2.26f, 0.925f, 0.38f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.765f, 0.765f, -0.055f, 0.055f, -1.725f, 1.725f));
            module.Geometry.Add(Block.Box("L03_Collider_ProjectorBench_Leg00", BlockRole.Fixture,
                new ModulePose(new Vector3(-2.88f, 0.4575f, -1.16f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.065f, 0.065f, -0.4575f, 0.4575f, -0.065f, 0.065f));
            module.Geometry.Add(Block.Box("L03_Collider_ProjectorBench_Leg01", BlockRole.Fixture,
                new ModulePose(new Vector3(-2.88f, 0.4575f, 1.92f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.065f, 0.065f, -0.4575f, 0.4575f, -0.065f, 0.065f));
            module.Geometry.Add(Block.Box("L03_Collider_ProjectorBench_Leg10", BlockRole.Fixture,
                new ModulePose(new Vector3(-1.64f, 0.4575f, -1.16f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.065f, 0.065f, -0.4575f, 0.4575f, -0.065f, 0.065f));
            module.Geometry.Add(Block.Box("L03_Collider_ProjectorBench_Leg11", BlockRole.Fixture,
                new ModulePose(new Vector3(-1.64f, 0.4575f, 1.92f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.065f, 0.065f, -0.4575f, 0.4575f, -0.065f, 0.065f));
            module.Geometry.Add(Block.Box("L03_Collider_StationTable", BlockRole.Fixture,
                new ModulePose(new Vector3(3.08f, 0.99f, 1.51f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -1.625f, 1.625f, -0.06f, 0.06f, -0.6f, 0.6f));
            module.Geometry.Add(Block.Box("L03_Collider_StationTable_Leg00", BlockRole.Fixture,
                new ModulePose(new Vector3(1.59f, 0.465f, 1.065f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.0525f, 0.0525f, -0.465f, 0.465f, -0.0525f, 0.0525f));
            module.Geometry.Add(Block.Box("L03_Collider_StationTable_Leg01", BlockRole.Fixture,
                new ModulePose(new Vector3(1.59f, 0.465f, 1.955f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.0525f, 0.0525f, -0.465f, 0.465f, -0.0525f, 0.0525f));
            module.Geometry.Add(Block.Box("L03_Collider_StationTable_Leg10", BlockRole.Fixture,
                new ModulePose(new Vector3(4.57f, 0.465f, 1.065f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.0525f, 0.0525f, -0.465f, 0.465f, -0.0525f, 0.0525f));
            module.Geometry.Add(Block.Box("L03_Collider_StationTable_Leg11", BlockRole.Fixture,
                new ModulePose(new Vector3(4.57f, 0.465f, 1.955f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.0525f, 0.0525f, -0.465f, 0.465f, -0.0525f, 0.0525f));
            module.Geometry.Add(Block.Box("L03_Collider_LockerClosed", BlockRole.Fixture,
                new ModulePose(new Vector3(-4.97f, 2.084f, 2.83f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.4f, 0.4f, -0.021f, 0.021f, -0.3325f, 0.3325f));
            module.Geometry.Add(Block.Box("L03_Collider_LockerSupply_Back", BlockRole.Fixture,
                new ModulePose(new Vector3(-5.348f, 1.0315f, 2.83f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.022f, 0.022f, -1.0315f, 1.0315f, -0.3325f, 0.3325f));
            module.Geometry.Add(Block.Box("L03_Collider_LockerSupply_Left", BlockRole.Fixture,
                new ModulePose(new Vector3(-4.97f, 1.0315f, 2.517f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.4f, 0.4f, -1.0315f, 1.0315f, -0.0195f, 0.0195f));
            module.Geometry.Add(Block.Box("L03_Collider_LockerSupply_Right", BlockRole.Fixture,
                new ModulePose(new Vector3(-4.97f, 1.0315f, 3.143f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.4f, 0.4f, -1.0315f, 1.0315f, -0.0195f, 0.0195f));
            module.Geometry.Add(Block.Box("L03_Collider_LockerSouth_Shelf1", BlockRole.Fixture,
                new ModulePose(new Vector3(-4.975f, 1.02f, 1f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.415f, 0.415f, -0.0235f, 0.0235f, -0.3785f, 0.3785f));
            module.Geometry.Add(Block.Box("L03_Collider_LockerSouth_Door", BlockRole.Fixture,
                new ModulePose(new Vector3(-4.52f, 1.069f, 1f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.02f, 0.02f, -1.009f, 1.009f, -0.3875f, 0.3875f));
            module.Geometry.Add(Block.Box("L03_Collider_LockerSouth_Pull", BlockRole.Fixture,
                new ModulePose(new Vector3(-4.468f, 1.08918f, 1.2925f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.032f, 0.032f, -0.085f, 0.085f, -0.019f, 0.019f));
            module.Geometry.Add(Block.Box("L03_Collider_LockerNorth_Shelf1", BlockRole.Fixture,
                new ModulePose(new Vector3(-4.975f, 1.02f, 1.96f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.415f, 0.415f, -0.0235f, 0.0235f, -0.3785f, 0.3785f));
            module.Geometry.Add(Block.Box("L03_Collider_LockerNorth_Door", BlockRole.Fixture,
                new ModulePose(new Vector3(-4.52f, 1.069f, 1.96f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.02f, 0.02f, -1.009f, 1.009f, -0.3875f, 0.3875f));
            module.Geometry.Add(Block.Box("L03_Collider_LockerNorth_Pull", BlockRole.Fixture,
                new ModulePose(new Vector3(-4.468f, 1.08918f, 2.2525f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.032f, 0.032f, -0.085f, 0.085f, -0.019f, 0.019f));
            module.Geometry.Add(Block.Box("L03_Collider_LockerSupply_Shelf1", BlockRole.Fixture,
                new ModulePose(new Vector3(-4.939f, 0.57f, 2.83f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.35f, 0.35f, -0.0235f, 0.0235f, -0.274f, 0.274f));
            module.Geometry.Add(Block.Box("L03_Collider_LockerSupply_Shelf2", BlockRole.Fixture,
                new ModulePose(new Vector3(-4.939f, 1.16f, 2.83f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.35f, 0.35f, -0.0235f, 0.0235f, -0.274f, 0.274f));
            module.Geometry.Add(Block.Box("L03_Collider_LockerSupply_Shelf3", BlockRole.Fixture,
                new ModulePose(new Vector3(-4.939f, 1.72f, 2.83f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.35f, 0.35f, -0.0235f, 0.0235f, -0.274f, 0.274f));
            module.Geometry.Add(Block.Box("L03_Collider_LockerSupply_Door", BlockRole.Fixture,
                new ModulePose(new Vector3(-4.549f, 1.03f, 2.83f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.02f, 0.02f, -0.97f, 0.97f, -0.283f, 0.283f));
            module.Geometry.Add(Block.Box("L03_Collider_LockerSupply_Pull", BlockRole.Fixture,
                new ModulePose(new Vector3(-4.497f, 1.0494f, 3.018f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.032f, 0.032f, -0.085f, 0.085f, -0.019f, 0.019f));
            module.Geometry.Add(Block.Box("L03_Collider_Floor_SouthDock", BlockRole.Floor,
                new ModulePose(new Vector3(0f, -0.07f, -5f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -1.15f, 1.15f, -0.07f, 0.07f, -0.02f, 0.02f));
            module.Geometry.Add(Block.Box("L03_Collider_Floor_EastDock", BlockRole.Floor,
                new ModulePose(new Vector3(5.7f, -0.07f, -2.7f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -0.02f, 0.02f, -0.07f, 0.07f, -1.15f, 1.15f));
            module.Geometry.Add(Block.Box("L03_Collider_RoofClosure", BlockRole.Shell,
                new ModulePose(new Vector3(0f, 3.7f, -0.0875f), new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)), -5.5f, 5.5f, -0.085f, 0.085f, -4.7925f, 4.7925f));
            module.Geometry.Add(Block.FromMesh("L03_ButtonCap", BlockRole.Fixture,
                new Vector3[]
                {
                    new Vector3(2.13089633f, 1.18405879f, 1.07843554f),
                    new Vector3(2.14299989f, 1.19051445f, 1.06832004f),
                    new Vector3(2.13945484f, 1.18594956f, 1.07547283f),
                    new Vector3(2.13983107f, 1.2108047f, 1.08126915f),
                    new Vector3(2.12813997f, 1.20170832f, 1.08969951f),
                    new Vector3(2.1364069f, 1.20546639f, 1.08792841f),
                    new Vector3(2.13054037f, 1.22971213f, 1.09333587f),
                    new Vector3(2.1200583f, 1.21815503f, 1.10019577f),
                    new Vector3(2.12747025f, 1.22365308f, 1.09953511f),
                    new Vector3(2.1157608f, 1.24594831f, 1.10369778f),
                    new Vector3(2.10720229f, 1.23227823f, 1.10920906f),
                    new Vector3(2.11325407f, 1.23927045f, 1.10950196f),
                    new Vector3(2.09649992f, 1.25840688f, 1.1116488f),
                    new Vector3(2.09044814f, 1.24311531f, 1.11612523f),
                    new Vector3(2.09472752f, 1.25125396f, 1.11714983f),
                    new Vector3(2.07407022f, 1.26623857f, 1.11664689f),
                    new Vector3(2.0709374f, 1.24992776f, 1.12047291f),
                    new Vector3(2.07315254f, 1.25878716f, 1.12195754f),
                    new Vector3(2.04999995f, 1.26890981f, 1.1183517f),
                    new Vector3(2.04999995f, 1.25225127f, 1.12195587f),
                    new Vector3(2.04999995f, 1.26135659f, 1.12359738f),
                    new Vector3(2.02592969f, 1.26623857f, 1.11664689f),
                    new Vector3(2.02906251f, 1.24992776f, 1.12047291f),
                    new Vector3(2.02684736f, 1.25878716f, 1.12195754f),
                    new Vector3(2.00349998f, 1.25840688f, 1.1116488f),
                    new Vector3(2.00955176f, 1.24311531f, 1.11612523f),
                    new Vector3(2.00527239f, 1.25125396f, 1.11714983f),
                    new Vector3(1.98423898f, 1.24594831f, 1.10369778f),
                    new Vector3(1.99279749f, 1.23227823f, 1.10920906f),
                    new Vector3(1.98674572f, 1.23927045f, 1.10950196f),
                    new Vector3(1.96945953f, 1.22971213f, 1.09333587f),
                    new Vector3(1.97994161f, 1.21815503f, 1.10019577f),
                    new Vector3(1.97252965f, 1.22365308f, 1.09953511f),
                    new Vector3(1.96016884f, 1.2108047f, 1.08126915f),
                    new Vector3(1.97185993f, 1.20170832f, 1.08969951f),
                    new Vector3(1.96359313f, 1.20546639f, 1.08792841f),
                    new Vector3(1.9569999f, 1.19051445f, 1.06832004f),
                    new Vector3(1.96910346f, 1.18405879f, 1.07843554f),
                    new Vector3(1.96054494f, 1.18594956f, 1.07547283f),
                    new Vector3(1.96016884f, 1.17022431f, 1.05537093f),
                    new Vector3(1.97185993f, 1.16640925f, 1.06717169f),
                    new Vector3(1.96359313f, 1.16643286f, 1.06301725f),
                    new Vector3(1.96945953f, 1.15131676f, 1.0433042f),
                    new Vector3(1.97994161f, 1.14996254f, 1.05667543f),
                    new Vector3(1.97252965f, 1.14824605f, 1.05141056f),
                    new Vector3(1.98423898f, 1.13508058f, 1.0329423f),
                    new Vector3(1.99279749f, 1.13583934f, 1.04766214f),
                    new Vector3(1.98674572f, 1.1326288f, 1.04144359f),
                    new Vector3(2.00349998f, 1.12262213f, 1.02499139f),
                    new Vector3(2.00955176f, 1.12500226f, 1.04074597f),
                    new Vector3(2.00527239f, 1.12064517f, 1.03379571f),
                    new Vector3(2.02592969f, 1.11479032f, 1.01999319f),
                    new Vector3(2.02906251f, 1.11818981f, 1.03639829f),
                    new Vector3(2.02684736f, 1.11311197f, 1.02898812f),
                    new Vector3(2.04999995f, 1.11211908f, 1.01828837f),
                    new Vector3(2.04999995f, 1.11586618f, 1.03491533f),
                    new Vector3(2.04999995f, 1.11054254f, 1.02734828f),
                    new Vector3(2.07407022f, 1.11479032f, 1.01999319f),
                    new Vector3(2.0709374f, 1.11818981f, 1.03639829f),
                    new Vector3(2.07315254f, 1.11311197f, 1.02898812f),
                    new Vector3(2.09649992f, 1.12262213f, 1.02499139f),
                    new Vector3(2.09044814f, 1.12500226f, 1.04074597f),
                    new Vector3(2.09472752f, 1.12064517f, 1.03379571f),
                    new Vector3(2.1157608f, 1.13508058f, 1.0329423f),
                    new Vector3(2.10720229f, 1.13583934f, 1.04766214f),
                    new Vector3(2.11325407f, 1.1326288f, 1.04144359f),
                    new Vector3(2.13054037f, 1.15131676f, 1.0433042f),
                    new Vector3(2.1200583f, 1.14996254f, 1.05667543f),
                    new Vector3(2.12747025f, 1.14824605f, 1.05141056f),
                    new Vector3(2.13983107f, 1.17022431f, 1.05537093f),
                    new Vector3(2.12813997f, 1.16640925f, 1.06717169f),
                    new Vector3(2.1364069f, 1.16643286f, 1.06301725f),
                    new Vector3(2.14299989f, 1.21526134f, 1.02954388f),
                    new Vector3(2.13089633f, 1.221717f, 1.01942837f),
                    new Vector3(2.13945484f, 1.21982622f, 1.02239108f),
                    new Vector3(2.13983107f, 1.23555148f, 1.04249299f),
                    new Vector3(2.12813997f, 1.23936653f, 1.03069222f),
                    new Vector3(2.1364069f, 1.23934293f, 1.03484666f),
                    new Vector3(2.13054037f, 1.25445902f, 1.05455971f),
                    new Vector3(2.1200583f, 1.25581324f, 1.04118848f),
                    new Vector3(2.12747025f, 1.25752974f, 1.04645336f),
                    new Vector3(2.1157608f, 1.27069521f, 1.06492162f),
                    new Vector3(2.10720229f, 1.26993644f, 1.05020177f),
                    new Vector3(2.11325407f, 1.27314699f, 1.05642033f),
                    new Vector3(2.09649992f, 1.28315365f, 1.07287252f),
                    new Vector3(2.09044814f, 1.28077352f, 1.05711794f),
                    new Vector3(2.09472752f, 1.28513062f, 1.0640682f),
                    new Vector3(2.07407022f, 1.29098547f, 1.07787073f),
                    new Vector3(2.0709374f, 1.28758597f, 1.06146562f),
                    new Vector3(2.07315254f, 1.29266381f, 1.06887579f),
                    new Vector3(2.04999995f, 1.29365671f, 1.07957554f),
                    new Vector3(2.04999995f, 1.2899096f, 1.06294858f),
                    new Vector3(2.04999995f, 1.29523325f, 1.07051563f),
                    new Vector3(2.02592969f, 1.29098547f, 1.07787073f),
                    new Vector3(2.02906251f, 1.28758597f, 1.06146562f),
                    new Vector3(2.02684736f, 1.29266381f, 1.06887579f),
                    new Vector3(2.00349998f, 1.28315365f, 1.07287252f),
                    new Vector3(2.00955176f, 1.28077352f, 1.05711794f),
                    new Vector3(2.00527239f, 1.28513062f, 1.0640682f),
                    new Vector3(1.98423898f, 1.27069521f, 1.06492162f),
                    new Vector3(1.99279749f, 1.26993644f, 1.05020177f),
                    new Vector3(1.98674572f, 1.27314699f, 1.05642033f),
                    new Vector3(1.96945953f, 1.25445902f, 1.05455971f),
                    new Vector3(1.97994161f, 1.25581324f, 1.04118848f),
                    new Vector3(1.97252965f, 1.25752974f, 1.04645336f),
                    new Vector3(1.96016884f, 1.23555148f, 1.04249299f),
                    new Vector3(1.97185993f, 1.23936653f, 1.03069222f),
                    new Vector3(1.96359313f, 1.23934293f, 1.03484666f),
                    new Vector3(1.9569999f, 1.21526134f, 1.02954388f),
                    new Vector3(1.96910346f, 1.221717f, 1.01942837f),
                    new Vector3(1.96054494f, 1.21982622f, 1.02239108f),
                    new Vector3(1.96016884f, 1.19497108f, 1.01659477f),
                    new Vector3(1.97185993f, 1.20406747f, 1.00816441f),
                    new Vector3(1.96359313f, 1.2003094f, 1.0099355f),
                    new Vector3(1.96945953f, 1.17606366f, 1.00452805f),
                    new Vector3(1.97994161f, 1.18762076f, 0.99766821f),
                    new Vector3(1.97252965f, 1.18212271f, 0.99832886f),
                    new Vector3(1.98423898f, 1.15982747f, 0.99416614f),
                    new Vector3(1.99279749f, 1.17349756f, 0.98865485f),
                    new Vector3(1.98674572f, 1.16650534f, 0.98836195f),
                    new Vector3(2.00349998f, 1.14736891f, 0.98621517f),
                    new Vector3(2.00955176f, 1.16266048f, 0.98173869f),
                    new Vector3(2.00527239f, 1.15452182f, 0.98071402f),
                    new Vector3(2.02592969f, 1.13953722f, 0.98121697f),
                    new Vector3(2.02906251f, 1.15584803f, 0.977391f),
                    new Vector3(2.02684736f, 1.14698863f, 0.97590637f),
                    new Vector3(2.04999995f, 1.13686597f, 0.97951221f),
                    new Vector3(2.04999995f, 1.15352452f, 0.97590804f),
                    new Vector3(2.04999995f, 1.14441919f, 0.97426659f),
                    new Vector3(2.07407022f, 1.13953722f, 0.98121697f),
                    new Vector3(2.0709374f, 1.15584803f, 0.977391f),
                    new Vector3(2.07315254f, 1.14698863f, 0.97590637f),
                    new Vector3(2.09649992f, 1.14736891f, 0.98621517f),
                    new Vector3(2.09044814f, 1.16266048f, 0.98173869f),
                    new Vector3(2.09472752f, 1.15452182f, 0.98071402f),
                    new Vector3(2.1157608f, 1.15982747f, 0.99416614f),
                    new Vector3(2.10720229f, 1.17349756f, 0.98865485f),
                    new Vector3(2.11325407f, 1.16650534f, 0.98836195f),
                    new Vector3(2.13054037f, 1.17606366f, 1.00452805f),
                    new Vector3(2.1200583f, 1.18762076f, 0.99766821f),
                    new Vector3(2.12747025f, 1.18212271f, 0.99832886f),
                    new Vector3(2.12813997f, 1.20406747f, 1.00816441f),
                    new Vector3(2.13983107f, 1.19497108f, 1.01659477f),
                    new Vector3(2.1364069f, 1.2003094f, 1.0099355f),
                },
                new int[]
                {
                    1, 71, 69, 1, 2, 71, 2, 70, 71, 2, 0, 70, 67, 71, 70, 67, 68, 71,
                    68, 69, 71, 68, 66, 69, 64, 68, 67, 64, 65, 68, 65, 66, 68, 65, 63, 66,
                    61, 65, 64, 61, 62, 65, 62, 63, 65, 62, 60, 63, 58, 62, 61, 58, 59, 62,
                    59, 60, 62, 59, 57, 60, 55, 59, 58, 55, 56, 59, 56, 57, 59, 56, 54, 57,
                    52, 56, 55, 52, 53, 56, 53, 54, 56, 53, 51, 54, 49, 53, 52, 49, 50, 53,
                    50, 51, 53, 50, 48, 51, 46, 50, 49, 46, 47, 50, 47, 48, 50, 47, 45, 48,
                    43, 47, 46, 43, 44, 47, 44, 45, 47, 44, 42, 45, 40, 44, 43, 40, 41, 44,
                    41, 42, 44, 41, 39, 42, 37, 41, 40, 37, 38, 41, 38, 39, 41, 38, 36, 39,
                    34, 38, 37, 34, 35, 38, 35, 36, 38, 35, 33, 36, 31, 35, 34, 31, 32, 35,
                    32, 33, 35, 32, 30, 33, 28, 32, 31, 28, 29, 32, 29, 30, 32, 29, 27, 30,
                    25, 29, 28, 25, 26, 29, 26, 27, 29, 26, 24, 27, 22, 26, 25, 22, 23, 26,
                    23, 24, 26, 23, 21, 24, 19, 23, 22, 19, 20, 23, 20, 21, 23, 20, 18, 21,
                    16, 20, 19, 16, 17, 20, 17, 18, 20, 17, 15, 18, 13, 17, 16, 13, 14, 17,
                    14, 15, 17, 14, 12, 15, 10, 14, 13, 10, 11, 14, 11, 12, 14, 11, 9, 12,
                    7, 11, 10, 7, 8, 11, 8, 9, 11, 8, 6, 9, 4, 8, 7, 4, 5, 8,
                    5, 6, 8, 5, 3, 6, 0, 5, 4, 0, 2, 5, 2, 3, 5, 2, 1, 3,
                    73, 143, 141, 73, 74, 143, 74, 142, 143, 74, 72, 142, 72, 77, 75, 72, 74, 77,
                    74, 76, 77, 74, 73, 76, 75, 80, 78, 75, 77, 80, 77, 79, 80, 77, 76, 79,
                    78, 83, 81, 78, 80, 83, 80, 82, 83, 80, 79, 82, 81, 86, 84, 81, 83, 86,
                    83, 85, 86, 83, 82, 85, 84, 89, 87, 84, 86, 89, 86, 88, 89, 86, 85, 88,
                    87, 92, 90, 87, 89, 92, 89, 91, 92, 89, 88, 91, 90, 95, 93, 90, 92, 95,
                    92, 94, 95, 92, 91, 94, 93, 98, 96, 93, 95, 98, 95, 97, 98, 95, 94, 97,
                    96, 101, 99, 96, 98, 101, 98, 100, 101, 98, 97, 100, 99, 104, 102, 99, 101, 104,
                    101, 103, 104, 101, 100, 103, 102, 107, 105, 102, 104, 107, 104, 106, 107, 104, 103, 106,
                    105, 110, 108, 105, 107, 110, 107, 109, 110, 107, 106, 109, 108, 113, 111, 108, 110, 113,
                    110, 112, 113, 110, 109, 112, 111, 116, 114, 111, 113, 116, 113, 115, 116, 113, 112, 115,
                    114, 119, 117, 114, 116, 119, 116, 118, 119, 116, 115, 118, 117, 122, 120, 117, 119, 122,
                    119, 121, 122, 119, 118, 121, 120, 125, 123, 120, 122, 125, 122, 124, 125, 122, 121, 124,
                    123, 128, 126, 123, 125, 128, 125, 127, 128, 125, 124, 127, 126, 131, 129, 126, 128, 131,
                    128, 130, 131, 128, 127, 130, 129, 134, 132, 129, 131, 134, 131, 133, 134, 131, 130, 133,
                    132, 137, 135, 132, 134, 137, 134, 136, 137, 134, 133, 136, 135, 140, 138, 135, 137, 140,
                    137, 139, 140, 137, 136, 139, 138, 143, 142, 138, 140, 143, 140, 141, 143, 140, 139, 141,
                    69, 72, 1, 69, 142, 72, 0, 67, 70, 67, 61, 64, 61, 55, 58, 55, 49, 52,
                    49, 43, 46, 43, 37, 40, 37, 31, 34, 31, 25, 28, 25, 19, 22, 19, 13, 16,
                    13, 7, 10, 7, 0, 4, 0, 61, 67, 61, 49, 55, 49, 37, 43, 37, 25, 31,
                    25, 13, 19, 13, 0, 7, 0, 49, 61, 49, 25, 37, 25, 0, 13, 49, 0, 25,
                    1, 75, 3, 1, 72, 75, 3, 78, 6, 3, 75, 78, 6, 81, 9, 6, 78, 81,
                    9, 84, 12, 9, 81, 84, 12, 87, 15, 12, 84, 87, 15, 90, 18, 15, 87, 90,
                    18, 93, 21, 18, 90, 93, 21, 96, 24, 21, 93, 96, 24, 99, 27, 24, 96, 99,
                    27, 102, 30, 27, 99, 102, 30, 105, 33, 30, 102, 105, 33, 108, 36, 33, 105, 108,
                    36, 111, 39, 36, 108, 111, 39, 114, 42, 39, 111, 114, 42, 117, 45, 42, 114, 117,
                    45, 120, 48, 45, 117, 120, 48, 123, 51, 48, 120, 123, 51, 126, 54, 51, 123, 126,
                    54, 129, 57, 54, 126, 129, 57, 132, 60, 57, 129, 132, 60, 135, 63, 60, 132, 135,
                    63, 138, 66, 63, 135, 138, 66, 142, 69, 66, 138, 142, 141, 76, 73, 76, 82, 79,
                    82, 88, 85, 88, 94, 91, 94, 100, 97, 100, 106, 103, 106, 112, 109, 112, 118, 115,
                    118, 124, 121, 124, 130, 127, 130, 136, 133, 136, 141, 139, 141, 82, 76, 82, 94, 88,
                    94, 106, 100, 106, 118, 112, 118, 130, 124, 130, 141, 136, 141, 94, 82, 94, 118, 106,
                    118, 141, 130, 94, 141, 118,
                }));
            module.Geometry.Add(Block.FromMesh("south-collar-floor", BlockRole.Floor,
                new Vector3[]
                {
                    new Vector3(1.37f, -0.14f, -5.01999998f),
                    new Vector3(-1.37f, -0.14f, -5.01999998f),
                    new Vector3(-1.37f, 0f, -5.01999998f),
                    new Vector3(1.37f, 0f, -5.01999998f),
                    new Vector3(2.47000003f, -0.14f, -7.22000027f),
                    new Vector3(-2.47000003f, -0.14f, -7.22000027f),
                    new Vector3(-2.47000003f, 0f, -7.22000027f),
                    new Vector3(2.47000003f, 0f, -7.22000027f),
                },
                new int[]
                {
                    0, 3, 2, 0, 2, 1, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4,
                    1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7,
                }));
            module.Geometry.Add(Block.FromMesh("south-collar-left", BlockRole.Shell,
                new Vector3[]
                {
                    new Vector3(1.37f, 0f, -5.01999998f),
                    new Vector3(1.14999998f, 0f, -5.01999998f),
                    new Vector3(1.14999998f, 3.07999992f, -5.01999998f),
                    new Vector3(1.37f, 3.07999992f, -5.01999998f),
                    new Vector3(2.47000003f, 0f, -7.22000027f),
                    new Vector3(2.25f, 0f, -7.22000027f),
                    new Vector3(2.25f, 4f, -7.22000027f),
                    new Vector3(2.47000003f, 4f, -7.22000027f),
                },
                new int[]
                {
                    0, 3, 2, 0, 2, 1, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4,
                    1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7,
                }));
            module.Geometry.Add(Block.FromMesh("south-collar-right", BlockRole.Shell,
                new Vector3[]
                {
                    new Vector3(-1.14999998f, 0f, -5.01999998f),
                    new Vector3(-1.37f, 0f, -5.01999998f),
                    new Vector3(-1.37f, 3.07999992f, -5.01999998f),
                    new Vector3(-1.14999998f, 3.07999992f, -5.01999998f),
                    new Vector3(-2.25f, 0f, -7.22000027f),
                    new Vector3(-2.47000003f, 0f, -7.22000027f),
                    new Vector3(-2.47000003f, 4f, -7.22000027f),
                    new Vector3(-2.25f, 4f, -7.22000027f),
                },
                new int[]
                {
                    0, 3, 2, 0, 2, 1, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4,
                    1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7,
                }));
            module.Geometry.Add(Block.FromMesh("south-collar-roof", BlockRole.Shell,
                new Vector3[]
                {
                    new Vector3(1.37f, 3.07999992f, -5.01999998f),
                    new Vector3(-1.37f, 3.07999992f, -5.01999998f),
                    new Vector3(-1.37f, 3.29999995f, -5.01999998f),
                    new Vector3(1.37f, 3.29999995f, -5.01999998f),
                    new Vector3(2.47000003f, 4f, -7.22000027f),
                    new Vector3(-2.47000003f, 4f, -7.22000027f),
                    new Vector3(-2.47000003f, 4.21999979f, -7.22000027f),
                    new Vector3(2.47000003f, 4.21999979f, -7.22000027f),
                },
                new int[]
                {
                    0, 3, 2, 0, 2, 1, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4,
                    1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7,
                }));
            module.Geometry.Add(Block.FromMesh("south-plug", BlockRole.Plug,
                new Vector3[]
                {
                    new Vector3(2.25f, 0f, -7f),
                    new Vector3(-2.25f, 0f, -7f),
                    new Vector3(-2.25f, 4f, -7f),
                    new Vector3(2.25f, 4f, -7f),
                    new Vector3(2.25f, 0f, -7.22000027f),
                    new Vector3(-2.25f, 0f, -7.22000027f),
                    new Vector3(-2.25f, 4f, -7.22000027f),
                    new Vector3(2.25f, 4f, -7.22000027f),
                },
                new int[]
                {
                    0, 3, 2, 0, 2, 1, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4,
                    1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7,
                }));
            module.Geometry.Add(Block.FromMesh("east-collar-floor", BlockRole.Floor,
                new Vector3[]
                {
                    new Vector3(5.71999979f, -0.14f, -1.33000004f),
                    new Vector3(5.71999979f, -0.14f, -4.07000017f),
                    new Vector3(5.71999979f, 0f, -4.07000017f),
                    new Vector3(5.71999979f, 0f, -1.33000004f),
                    new Vector3(7.92000008f, -0.14f, -0.23000002f),
                    new Vector3(7.92000008f, -0.14f, -5.17000008f),
                    new Vector3(7.92000008f, 0f, -5.17000008f),
                    new Vector3(7.92000008f, 0f, -0.23000002f),
                },
                new int[]
                {
                    0, 3, 2, 0, 2, 1, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4,
                    1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7,
                }));
            module.Geometry.Add(Block.FromMesh("east-collar-left", BlockRole.Shell,
                new Vector3[]
                {
                    new Vector3(5.71999979f, 0f, -1.33000004f),
                    new Vector3(5.71999979f, 0f, -1.55000007f),
                    new Vector3(5.71999979f, 3.07999992f, -1.55000007f),
                    new Vector3(5.71999979f, 3.07999992f, -1.33000004f),
                    new Vector3(7.92000008f, 0f, -0.23000002f),
                    new Vector3(7.92000008f, 0f, -0.45000005f),
                    new Vector3(7.92000008f, 4f, -0.45000005f),
                    new Vector3(7.92000008f, 4f, -0.23000002f),
                },
                new int[]
                {
                    0, 3, 2, 0, 2, 1, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4,
                    1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7,
                }));
            module.Geometry.Add(Block.FromMesh("east-collar-right", BlockRole.Shell,
                new Vector3[]
                {
                    new Vector3(5.71999979f, 0f, -3.8499999f),
                    new Vector3(5.71999979f, 0f, -4.07000017f),
                    new Vector3(5.71999979f, 3.07999992f, -4.07000017f),
                    new Vector3(5.71999979f, 3.07999992f, -3.8499999f),
                    new Vector3(7.92000008f, 0f, -4.94999981f),
                    new Vector3(7.92000008f, 0f, -5.17000008f),
                    new Vector3(7.92000008f, 4f, -5.17000008f),
                    new Vector3(7.92000008f, 4f, -4.94999981f),
                },
                new int[]
                {
                    0, 3, 2, 0, 2, 1, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4,
                    1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7,
                }));
            module.Geometry.Add(Block.FromMesh("east-collar-roof", BlockRole.Shell,
                new Vector3[]
                {
                    new Vector3(5.71999979f, 3.07999992f, -1.33000004f),
                    new Vector3(5.71999979f, 3.07999992f, -4.07000017f),
                    new Vector3(5.71999979f, 3.29999995f, -4.07000017f),
                    new Vector3(5.71999979f, 3.29999995f, -1.33000004f),
                    new Vector3(7.92000008f, 4f, -0.23000002f),
                    new Vector3(7.92000008f, 4f, -5.17000008f),
                    new Vector3(7.92000008f, 4.21999979f, -5.17000008f),
                    new Vector3(7.92000008f, 4.21999979f, -0.23000002f),
                },
                new int[]
                {
                    0, 3, 2, 0, 2, 1, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4,
                    1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7,
                }));
            module.Geometry.Add(Block.FromMesh("east-plug", BlockRole.Plug,
                new Vector3[]
                {
                    new Vector3(7.69999981f, 0f, -0.45000005f),
                    new Vector3(7.69999981f, 0f, -4.94999981f),
                    new Vector3(7.69999981f, 4f, -4.94999981f),
                    new Vector3(7.69999981f, 4f, -0.45000005f),
                    new Vector3(7.92000008f, 0f, -0.45000005f),
                    new Vector3(7.92000008f, 0f, -4.94999981f),
                    new Vector3(7.92000008f, 4f, -4.94999981f),
                    new Vector3(7.92000008f, 4f, -0.45000005f),
                },
                new int[]
                {
                    0, 3, 2, 0, 2, 1, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4,
                    1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7,
                }));
        }
    }
}
