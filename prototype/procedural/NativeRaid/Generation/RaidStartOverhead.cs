using System.Collections.Generic;
using UnityEngine;

namespace Contour4.NativeRaid.Runtime
{
    internal static class RaidStartOverhead
    {
        internal const float NativeTileSpan = 5f;

        internal static IEnumerable<(string Name, Bounds Volume, bool Fitting)> Blocks(bool serviceBay,
            Vector3 inset, float bayLeft, float bayRight, float bayDepth, float height, float wall,
            float leftDuct, float rightDuct)
        {
            var blocks = new List<(string, Bounds, bool)>();
            // Preserve the whole native ceiling tile for the rim and deep chute.
            float bayWidth = bayRight - bayLeft;
            float bayCenter = (bayLeft + bayRight) / 2;
            float leftEdge = inset.x - NativeTileSpan / 2, rightEdge = inset.x + NativeTileSpan / 2;
            float backEdge = inset.z - NativeTileSpan / 2, frontEdge = inset.z + NativeTileSpan / 2;
            Cut("Bay ceiling", bayCenter, height + wall / 2, -bayDepth / 2, bayWidth, wall, bayDepth);
            float returnHeight = height - inset.y;
            float returnCenter = inset.y + returnHeight / 2;
            const float tolerance = .02f;
            // The exterior walls already close the tile where it meets the apron perimeter.
            if (leftEdge > bayLeft + tolerance)
                Block("Extraction ceiling return", leftEdge - wall / 2, returnCenter, inset.z,
                    wall, returnHeight, NativeTileSpan);
            if (rightEdge < bayRight - tolerance)
                Block("Extraction ceiling return", rightEdge + wall / 2, returnCenter, inset.z,
                    wall, returnHeight, NativeTileSpan);
            if (backEdge > -bayDepth + tolerance)
                Block("Extraction ceiling return", inset.x, returnCenter, backEdge - wall / 2,
                    NativeTileSpan, returnHeight, wall);
            if (frontEdge < -tolerance)
                Block("Extraction ceiling return", inset.x, returnCenter, frontEdge + wall / 2,
                    NativeTileSpan, returnHeight, wall);
            if (serviceBay)
                Cut("Service gantry", bayCenter, height - .15f, -5.1f, bayWidth - wall, .3f, .42f, fitting: true);
            else
            {
                Cut("Duct trunk", rightDuct, height - .20f, -5f, 1.5f, .4f, 9.1f, fitting: true);
                Cut("Duct trunk", leftDuct, height - .20f, -5f, 1.5f, .4f, 9.1f, fitting: true);
            }
            return blocks;

            void Block(string name, float x, float y, float z, float width, float thickness, float depth,
                bool fitting = false) => blocks.Add((name, new Bounds(new Vector3(x, y, z),
                    new Vector3(width, thickness, depth)), fitting));

            void Cut(string name, float x, float y, float z, float width, float thickness, float depth, bool fitting = false)
            {
                float minX = x - width / 2, maxX = x + width / 2;
                float minZ = z - depth / 2, maxZ = z + depth / 2;
                float left = Mathf.Max(minX, leftEdge);
                float right = Mathf.Min(maxX, rightEdge);
                float back = Mathf.Max(minZ, backEdge);
                float front = Mathf.Min(maxZ, frontEdge);
                if (left >= right || back >= front)
                {
                    Block(name, x, y, z, width, thickness, depth, fitting);
                    return;
                }
                Section(minX, left, minZ, maxZ);
                Section(right, maxX, minZ, maxZ);
                Section(left, right, minZ, back);
                Section(left, right, front, maxZ);

                void Section(float x0, float x1, float z0, float z1)
                {
                    if (x1 - x0 < .001f || z1 - z0 < .001f) return;
                    Block(name, (x0 + x1) / 2, y, (z0 + z1) / 2, x1 - x0, thickness, z1 - z0, fitting);
                }
            }
        }
    }
}
