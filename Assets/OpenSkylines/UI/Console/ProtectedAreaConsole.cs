using System.Collections.Generic;
using System.Globalization;
using OpenSkylines.Commands;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>The <c>protected</c> console command: what is protected where, and painting protected areas in the scenario editor (see docs/COMMANDS.md).</summary>
    static class ProtectedAreaConsole
    {
        const string UsageText = "Usage: protected [<x> <z>] | add|remove heritage|nature|flood <x> <z> [radius]";

        internal static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "protected",
                Usage = "[<x> <z>] | add|remove heritage|nature|flood <x> <z> [radius]",
                Help = "Shows the protected areas (heritage, nature reserve, flood plain) where the camera looks (or at a map point) and what they refuse; or, in the scenario editor, adds or removes one within a radius.",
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
            string verb = args.Length > 0 ? args[0].ToLowerInvariant() : string.Empty;
            if (verb == "add" || verb == "remove")
            {
                return Paint(args, verb == "add");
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

            ProtectedKind kinds = ProtectedAreas.At(map, at);
            string where = Translations.T("At {0}, {1}", at.x.ToString("0", Inv), at.y.ToString("0", Inv));
            if (kinds == ProtectedKind.None)
            {
                return Translations.T("{0}: not protected.", where);
            }

            var names = new List<string>();
            foreach (ProtectedKind kind in ProtectedAreaRules.Kinds)
            {
                if ((kinds & kind) != 0) names.Add(Translations.T(ProtectedAreaRules.Label(kind)));
            }

            string text = Translations.T("{0}: {1}.", where, string.Join(", ", names));
            string homes = ProtectedAreaRules.ZoneRefusal(kinds, "residential");
            string services = ProtectedAreaRules.BuildingRefusal(kinds, ProtectedBuilding.PublicService);
            if (homes != null) text += "\n" + Translations.T(homes);
            if (services != null && services != homes) text += "\n" + Translations.T(services);
            return text;
        }

        static string Paint(string[] args, bool add)
        {
            ProtectedKind kind = args.Length > 1 ? ProtectedAreaRules.Parse(args[1]) : ProtectedKind.None;
            if (args.Length < 4 || kind == ProtectedKind.None ||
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
                return Translations.T("Protected areas can only be changed in the scenario editor.");
            }

            CommandQueue.Enqueue(new PaintProtectedAreaCommand(new float2(x, z), radius, kind, add));
            return add
                ? Translations.T("Protecting ({0}) within {1} m of {2}, {3}.", Translations.T(ProtectedAreaRules.Label(kind)), radius.ToString("0", Inv), x.ToString("0", Inv), z.ToString("0", Inv))
                : Translations.T("Lifting protection ({0}) within {1} m of {2}, {3}.", Translations.T(ProtectedAreaRules.Label(kind)), radius.ToString("0", Inv), x.ToString("0", Inv), z.ToString("0", Inv));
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
