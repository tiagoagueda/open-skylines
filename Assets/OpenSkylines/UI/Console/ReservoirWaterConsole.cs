using System;
using System.Globalization;
using OpenSkylines.Commands;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Simulation.Utilities;

namespace OpenSkylines.UI
{
    /// <summary>The <c>rationing</c> and <c>intake</c> console commands (issue #397): the city's drought policy for drinking water, and a dam's intake level (see docs/COMMANDS.md).</summary>
    static class ReservoirWaterConsole
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        internal static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "rationing",
                Usage = "[auto|off|restrict|severe]",
                Help = "Shows the drinking water restrictions in force and the policy; or sets the policy: automatic as the reservoirs run low, never, restrictions always (no garden watering), or severe restrictions always (lower pressure at night).",
                Run = Rationing,
            });
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "intake",
                Usage = "<dam id> <level m|lowest>",
                Help = "Sets the lowest offtake of the drinking water intakes on a dam, metres above sea level (lowest: down to the dead storage); they draw nothing from below it.",
                Run = Intake,
            });
        }

        static string Rationing(string[] args)
        {
            if (args.Length == 0)
            {
                return Translations.T("Restrictions: {0} (policy: {1}); buildings use {2} of their usual water.",
                    Translations.T(ReservoirIntakes.StageName(ReservoirWaterSession.Stage)), Translations.T(ReservoirIntakes.PolicyName(ReservoirWaterSession.Policy)),
                    Core.Setup.DisplayUnits.Permille(ReservoirWaterSession.DemandPermille));
            }

            RationingPolicy? policy = args[0].ToLowerInvariant() switch
            {
                "auto" or "automatic" => RationingPolicy.Automatic,
                "off" or "never" => RationingPolicy.Off,
                "restrict" or "restrictions" => RationingPolicy.Restrictions,
                "severe" => RationingPolicy.Severe,
                _ => null,
            };
            if (policy == null) return "Usage: rationing [auto|off|restrict|severe]";
            CommandQueue.Enqueue(new SetWaterRationingCommand(policy.Value));
            return Translations.T("Drought policy: {0}, from the next solve.", Translations.T(ReservoirIntakes.PolicyName(policy.Value)));
        }

        static string Intake(string[] args)
        {
            const string usage = "Usage: intake <dam id> <level m|lowest>";
            if (args.Length < 2 || !int.TryParse(args[0], NumberStyles.Integer, Inv, out int id)) return usage;
            DamWorks works = DamSession.Current;
            if (works == null) return Translations.T("No map is open.");
            Dam dam = works.Get(id);
            if (dam == null) return Translations.T("No dam {0}. Try 'dam' for the list.", id.ToString(Inv));

            float level = float.NaN;
            if (!args[1].Equals("lowest", StringComparison.OrdinalIgnoreCase) && !float.TryParse(args[1], NumberStyles.Float, Inv, out level)) return usage;
            CommandQueue.Enqueue(new SetIntakeLevelCommand(id, level));
            return Translations.T("Dam {0}: the new rules apply from the next step.", id.ToString(Inv));
        }
    }
}
