using System.Globalization;
using System.Text;
using OpenSkylines.Commands;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Territory;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>The <c>territory</c> console command: the governed municipality and its neighbours, and redrawing the boundary in the scenario editor (see docs/COMMANDS.md).</summary>
    static class TerritoryConsole
    {
        const string UsageText = "Usage: territory [<x> <z>] | paint <number> <x> <z> [radius]";

        internal static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "territory",
                Usage = "[<x> <z>] | paint <number> <x> <z> [radius]",
                Help = "Shows the governed municipality, its neighbours and which one is where the camera looks (or at a map point); or redraws the boundary in the scenario editor (1 the governed municipality, 2 to 254 a neighbour, 0 none).",
                Run = Run,
            });
        }

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        static string Run(string[] args)
        {
            if (!MapSession.HasMap)
            {
                return Translations.T("No map is open.");
            }

            TerrainMap map = MapSession.Current;
            if (args.Length > 0 && args[0].ToLowerInvariant() == "paint")
            {
                return Paint(args);
            }

            float2 at;
            if (args.Length >= 2)
            {
                if (!float.TryParse(args[0], NumberStyles.Float, Inv, out float x) || !float.TryParse(args[1], NumberStyles.Float, Inv, out float z))
                {
                    return UsageText;
                }

                at = new float2(x, z);
            }
            else
            {
                at = ViewCentre(map);
            }

            TerritorySet territory = map.Territory;
            var sb = new StringBuilder();
            string governed = TerritoryLayer.NameOf(map, TerritorySet.Governed) ?? Translations.T("the municipality");
            switch (territory.Kind)
            {
                case TerritoryKind.Imported:
                    sb.Append(Translations.T("Governed: {0} (OpenStreetMap admin_level {1}, {2}).", governed, territory.AdminLevel,
                        string.IsNullOrEmpty(territory.Country) ? "?" : territory.Country));
                    break;
                case TerritoryKind.Default:
                    sb.Append(Translations.T("Governed: {0}, with four neighbours around it.", governed));
                    break;
                default:
                    sb.Append(Translations.T("Governed: the whole map."));
                    break;
            }

            foreach (Municipality m in territory.All)
            {
                if (m.Number == TerritorySet.Governed) continue;
                sb.Append('\n').Append("  ").Append(m.Number.ToString(Inv)).Append(": ")
                    .Append(string.IsNullOrEmpty(m.Name) ? Translations.T("Neighbouring municipality") : m.Name);
            }

            byte here = TerritoryLayer.At(map, at);
            string where = here == TerritorySet.Governed ? governed
                : here == TerritorySet.Outside ? Translations.T("no municipality")
                : TerritoryLayer.NameOf(map, here) ?? Translations.T("Neighbouring municipality");
            sb.Append('\n').Append(Translations.T("At {0}, {1}: {2}.", at.x.ToString("0", Inv), at.y.ToString("0", Inv), where));
            return sb.ToString();
        }

        static string Paint(string[] args)
        {
            if (args.Length < 4 || !byte.TryParse(args[1], NumberStyles.Integer, Inv, out byte value) ||
                !float.TryParse(args[2], NumberStyles.Float, Inv, out float x) || !float.TryParse(args[3], NumberStyles.Float, Inv, out float z))
            {
                return UsageText;
            }

            float radius = 200f;
            if (args.Length > 4 && !float.TryParse(args[4], NumberStyles.Float, Inv, out radius))
            {
                return UsageText;
            }

            if (!Core.GameSession.IsScenarioEditor)
            {
                return Translations.T("The municipal boundary can only be changed in the scenario editor.");
            }

            if (value > TerritorySet.LastNeighbour)
            {
                return UsageText;
            }

            CommandQueue.Enqueue(new PaintTerritoryCommand(new float2(x, z), radius, value));
            return Translations.T("Redrawing the boundary within {0} m of {1}, {2}.", radius.ToString("0", Inv), x.ToString("0", Inv), z.ToString("0", Inv));
        }

        /// <summary>Where the camera looks, on the terrain.</summary>
        static float2 ViewCentre(TerrainMap map)
        {
            Camera camera = Camera.main;
            if (camera == null)
            {
                return float2.zero;
            }

            var ray = new Ray(camera.transform.position, camera.transform.forward);
            return map.Raycast(ray.origin, ray.direction, camera.farClipPlane, out float3 hit)
                ? hit.xz
                : new float2(camera.transform.position.x, camera.transform.position.z);
        }
    }
}
