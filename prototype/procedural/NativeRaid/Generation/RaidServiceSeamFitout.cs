using UnityEngine;

namespace Contour4.NativeRaid.Runtime
{
    internal sealed partial class RaidReferenceRoomFitout
    {
        private const float ServiceLevel = 3.47f;
        private const float DuctX = -.28f, DuctWidth = .55f, DuctHeight = .33f, Sheet = .02f;
        private const float PipeX = .133f, PipeDiameter = .126f, TrayX = .4275f;
        private const float RouteEnd = 1.58f;

        internal void InstallServiceSeam(Transform root)
        {
            var model = new Batch(this, root);
            Batch vent = model.Mount("Ventilation", Vector3.zero, Quaternion.identity);
            Batch pipe = model.Mount("Pipe", Vector3.zero, Quaternion.identity);
            Batch cables = model.Mount("Cables", Vector3.zero, Quaternion.identity);
            Batch sleeve = model.Mount("Sleeve", Vector3.zero, Quaternion.identity);
            Batch mounts = model.Mount("Ceiling supports", Vector3.zero, Quaternion.identity);
            float wall = RaidServiceSeam.WallDepth;

            // The central section meets the same section on each approach. Four real
            // walls leave the 0.51 x 0.29 m bore open through the entire bulkhead.
            RectangularRun(vent, Finish.Steel, DuctX, ServiceLevel, DuctWidth, DuctHeight, Sheet, -wall, wall);
            Run(pipe, Finish.Teal, PipeDiameter, .13f, new(PipeX, 3.96f, -RouteEnd),
                new(PipeX, ServiceLevel, -RouteEnd), new(PipeX, ServiceLevel, RouteEnd), new(PipeX, 3.96f, RouteEnd));
            Run(cables, Finish.CableBlue, .040f, .08f, new(.390f, 3.64f, -1.40f),
                new(.390f, ServiceLevel, -1.34f), new(.390f, ServiceLevel, 1.34f), new(.390f, 3.64f, 1.40f));
            Run(cables, Finish.Amber, .034f, .08f, new(.465f, 3.64f, -1.40f),
                new(.465f, ServiceLevel, -1.34f), new(.465f, ServiceLevel, 1.34f), new(.465f, 3.64f, 1.40f));

            foreach (float side in new[] { -1f, 1f })
            {
                BuildApproach(vent, pipe, cables, mounts, side, wall);
                SleeveFace(sleeve, side * wall);
            }

            vent.FinishGeometry();
            pipe.FinishGeometry();
            cables.FinishGeometry();
            sleeve.FinishGeometry();
            mounts.FinishGeometry();
        }

        private static void BuildApproach(Batch vent, Batch pipe, Batch cables, Batch mounts, float side, float wall)
        {
            float start = side * wall, finish = side * RouteEnd;
            RectangularRun(vent, Finish.Steel, DuctX, ServiceLevel, DuctWidth, DuctHeight, Sheet, start, finish);
            RectangularRun(vent, Finish.Edge, DuctX, ServiceLevel, .586f, .366f, .018f,
                side * .67f, side * .714f);
            RectangularRun(vent, Finish.Graphite, DuctX, ServiceLevel, .592f, .372f, .024f,
                side * 1.555f, side * 1.603f);
            for (int louver = -2; louver <= 2; louver++)
                vent.Box(Finish.Edge, DuctX, ServiceLevel + louver * .050f, side * 1.59f, .512f, .022f, .030f, tilt: 22);

            pipe.Rod(Finish.Edge, .197f, new(PipeX, ServiceLevel, side * .77f),
                new(PipeX, ServiceLevel, side * .823f));
            pipe.Rod(Finish.Graphite, .176f, new(PipeX, ServiceLevel, side * .823f),
                new(PipeX, ServiceLevel, side * .841f));
            pipe.Rod(Finish.Edge, .154f, new(PipeX, 3.946f, finish), new(PipeX, 4f, finish));

            foreach (float rail in new[] { -.092f, .092f })
                cables.Box(Finish.Steel, TrayX + rail, 3.452f, side * .792f, .021f, .072f, 1.084f);
            for (int rung = 0; rung < 7; rung++)
                cables.Box(Finish.Edge, TrayX, 3.431f, side * (.33f + rung * .155f), .184f, .024f, .051f);
            cables.Box(Finish.Graphite, TrayX, 3.76f, side * 1.45f, .235f, .30f, .235f);
            cables.Box(Finish.Steel, TrayX, 3.61f, side * 1.45f, .210f, .032f, .210f);
            cables.Box(Finish.Amber, TrayX, 3.59f, side * 1.45f, .078f, .010f, .104f);
            mounts.Box(Finish.Edge, TrayX, 3.95f, side * 1.45f, .19f, .10f, .18f);

            float hanger = side * 1.08f;
            mounts.Box(Finish.Graphite, -.015f, 3.273f, hanger, 1.12f, .045f, .083f);
            foreach (float post in new[] { -.585f, .555f })
            {
                mounts.Rod(Finish.Edge, .024f, new(post, 3.25f, hanger), new(post, 3.975f, hanger));
                mounts.Box(Finish.Steel, post, 3.982f, hanger, .141f, .036f, .143f);
            }
            mounts.Box(Finish.Edge, DuctX, 3.301f, hanger, .535f, .014f, .08f);
            mounts.Box(Finish.Edge, PipeX, 3.36f, hanger, .118f, .132f, .073f);
            mounts.Box(Finish.Edge, TrayX, 3.355f, hanger, .165f, .139f, .073f);
        }

        private static void SleeveFace(Batch plate, float z)
        {
            RectangularRun(plate, Finish.Graphite, 0, (RaidServiceSeam.SleeveBottom + RaidServiceSeam.SleeveTop) / 2,
                1.32f, .62f, .041f, z - .028f, z + .028f);
            const float top = 3.74f, bottom = 3.20f;
            Panel(-.62f, -.555f, bottom, top);
            Panel(-.555f, -.005f, bottom, ServiceLevel - DuctHeight / 2);
            Panel(-.555f, -.005f, ServiceLevel + DuctHeight / 2, top);
            Panel(-.005f, .035f, bottom, top);
            Panel(.035f, .231f, bottom, 3.372f);
            Panel(.035f, .231f, 3.568f, top);
            Panel(.231f, .337f, bottom, top);
            Panel(.337f, .518f, bottom, 3.407f);
            Panel(.337f, .518f, 3.524f, top);
            Panel(.518f, .62f, bottom, top);
            plate.Rod(Finish.Edge, .189f, new(PipeX, ServiceLevel, z - .038f), new(PipeX, ServiceLevel, z + .038f));

            foreach (float side in new[] { -1f, 1f })
            foreach (float height in new[] { 3.178f, 3.762f })
                plate.Rod(Finish.Edge, .028f, new(side * .642f, height, z - .031f),
                    new(side * .642f, height, z + .031f));

            void Panel(float left, float right, float low, float high) =>
                plate.Box(Finish.Steel, (left + right) / 2, (low + high) / 2, z, right - left, high - low, .032f);
        }

        private static void RectangularRun(Batch batch, Finish finish, float x, float y, float width,
            float height, float sheet, float start, float end)
        {
            float z = (start + end) / 2, length = Mathf.Abs(end - start);
            foreach (float side in new[] { -1f, 1f })
            {
                batch.Box(finish, x, y + side * (height - sheet) / 2, z, width, sheet, length);
                batch.Box(finish, x + side * (width - sheet) / 2, y, z, sheet, height - 2 * sheet, length);
            }
        }
    }
}
