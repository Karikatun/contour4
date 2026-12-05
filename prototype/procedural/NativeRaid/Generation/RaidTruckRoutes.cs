using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Contour4.Procedural;
using Contour4.Procedural.Catalog;
using Newtonsoft.Json.Linq;

namespace Contour4.NativeRaid.Runtime
{
    internal static class RaidTruckRoutes
    {
        internal const float MinimumWidth = 1.5f;
        // Surveyed with the physical stock medium cart. Width of the continuous corridor
        // (1.50 m) and width of the moving body at a turn (1.25 m) are separate checks.
        internal const float CartLength = 2.27f, CartHeight = 1.05f, CartWidth = 1.25f;
        private static readonly Vector3 MediumCart = new(CartLength, CartHeight, CartWidth);
        internal static bool FitsOpening(float width, float height) => width >= MinimumWidth && height >= MediumCart.Y;

        internal static Dictionary<string, (string Entry, HaulRoute[] Routes)[]> Load()
        {
            using var input = typeof(RaidTruckRoutes).Assembly.GetManifestResourceStream("Contour4.TruckRoutes.json")
                ?? throw new InvalidDataException("Missing mounted room survey for truck routes.");
            using var reader = new StreamReader(input);
            var catalog = JObject.Parse(reader.ReadToEnd());
            if ((int)catalog["schema"] != 1 || (float)catalog["width"] != MinimumWidth)
                throw new InvalidDataException("Unsupported truck route survey.");
            var rooms = new Dictionary<string, (string, HaulRoute[])[]>(StringComparer.Ordinal);
            foreach (var room in ((JObject)catalog["rooms"]).Properties())
            {
                var entries = new[] { room.Value }.Concat((room.Value["alternatives"] as JArray) ?? new JArray());
                rooms.Add(room.Name, entries.Select(ReadEntry).ToArray());
            }
            return rooms;
        }

        private static (string, HaulRoute[]) ReadEntry(JToken orientation)
        {
            string entry = (string)orientation["entry"];
            var routes = new List<HaulRoute>();
            foreach (var exit in ((JObject)orientation["exits"]).Properties().OrderBy(item => item.Name, StringComparer.Ordinal))
            {
                var route = exit.Value;
                var knots = ((JArray)route["knots"]).Select(k =>
                {
                    var position = new Vector3((float)k[0], (float)k[1], (float)k[2]);
                    var rotation = Quaternion.Normalize(new Quaternion((float)k[3], (float)k[4], (float)k[5], (float)k[6]));
                    return new ModulePose(position, Vector3.Transform(Vector3.UnitZ, rotation), Vector3.Transform(Vector3.UnitY, rotation));
                }).ToArray();
                if (knots.Length < 2) throw new InvalidDataException($"Truck route {entry}/{exit.Name} is incomplete.");
                routes.Add(new HaulRoute((string)route["id"], entry, exit.Name, Cargo.Cart, knots,
                    stepClearance: (float)route["step"], envelope: MediumCart));
            }
            return (entry, routes.ToArray());
        }
    }
}
