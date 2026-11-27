using System.Globalization;
using OpenSkylines.Commands;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Simulation.Zoning;
using Unity.Mathematics;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The <c>contamination</c> console command (issue #113): how contaminated
    /// the ground is at a point and what cleaning it would cost; cleaning it
    /// up; and, in the scenario editor, laying old contamination under the
    /// land-use plan's industry.
    /// </summary>
    public static class ContaminationConsole
    {
        const string Usage = "Usage: contamination [<x> <z>] | clean <x> <z> [radius] | seed <x> <z> [radius]";
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static void Register() => ConsoleCommands.Register(new ConsoleCommand
        {
            Name = "contamination",
            Usage = "[<x> <z>] | clean <x> <z> [radius] | seed <x> <z> [radius]",
            Help = "Shows the ground contamination over the map or at a point and what cleaning it up costs; cleans it up within a radius (metres, 50 by default); or, in the scenario editor, lays old contamination under the land-use plan's industry.",
            Run = Run,
        });

        // After the console's own commands (SubsystemRegistration).
        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.AfterAssembliesLoaded)]
        static void RegisterAtStart() => Register();

        static string Run(string[] args)
        {
            if (!MapSession.HasMap) return Translations.T("No map is open.");
            if (args.Length == 0) return Overview();
            string verb = args[0].ToLowerInvariant();
            if (verb == "clean" || verb == "seed")
            {
                if (args.Length < 3 || !TryPoint(args, 1, out float2 at)) return Usage;
                float radius = ContaminationOverlay.CleanUpRadius;
                if (args.Length > 3 && !float.TryParse(args[3], NumberStyles.Float, Inv, out radius)) return Usage;
                if (verb == "seed")
                {
                    if (!Core.GameSession.IsScenarioEditor) return Translations.T("Old contamination can only be laid in the scenario editor.");
                    CommandQueue.Enqueue(new SeedContaminationCommand(at, radius));
                    return Translations.T("Laying old contamination under industry within {0} m.", DisplayUnits.Number(radius, "0"));
                }

                CommandQueue.Enqueue(new CleanUpContaminationCommand(at, radius));
                return Translations.T("Cleaning up the ground within {0} m.", DisplayUnits.Number(radius, "0"));
            }

            if (args.Length >= 2 && TryPoint(args, 0, out float2 point)) return AtPoint(point);
            return Usage;
        }

        static bool TryPoint(string[] args, int first, out float2 at)
        {
            at = default;
            if (!float.TryParse(args[first], NumberStyles.Float, Inv, out float x) || !float.TryParse(args[first + 1], NumberStyles.Float, Inv, out float z)) return false;
            at = new float2(x, z);
            return true;
        }

        static string Overview()
        {
            NumberLayer layer = GroundContamination.Existing(MapSession.Current.NumberLayers);
            if (layer == null || layer.IsEmpty)
            {
                return Translations.T("No contaminated ground. Sources last month: {0}.", GroundContaminationSystem.LastSources);
            }

            layer.Range(out _, out float high);
            return Translations.T("Ground contamination: worst {0} × the intervention value, {1} tiles of 64 × 64 cells hold some. Sources last month: {2}.",
                DisplayUnits.Number(high, "0.00"), layer.TileCount, GroundContaminationSystem.LastSources);
        }

        static string AtPoint(float2 at)
        {
            NumberLayer layer = GroundContamination.Existing(MapSession.Current.NumberLayers);
            float here = layer?.Sample(at.x, at.y) ?? 0f;
            long cost = GroundContamination.Quote(layer, at.x, at.y, ContaminationOverlay.CleanUpRadius, out _, out int cells);
            string level = Translations.T(GroundContamination.Label(GroundContamination.LevelOf(here)));
            if (cells == 0) return Translations.T("{0} ({1} × the intervention value). Nothing to clean up.", level, DisplayUnits.Number(here, "0.00"));
            return Translations.T("{0} ({1} × the intervention value). Cleaning up {2} m around costs {3}.", level, DisplayUnits.Number(here, "0.00"),
                DisplayUnits.Number(ContaminationOverlay.CleanUpRadius, "0"), DisplayUnits.Money(cost / 100.0));
        }
    }
}
