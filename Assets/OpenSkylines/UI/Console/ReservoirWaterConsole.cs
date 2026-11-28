using System;
using System.Globalization;
using OpenSkylines.Commands;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Simulation.Utilities;

namespace OpenSkylines.UI
{
    /// <summary>The <c>rationing</c> and <c>intake</c> console commands (issue #397): the city's drought policy for drinking water, and a dam's intake level; and the <c>drought</c> monitor's readout (issue #351). See docs/COMMANDS.md.</summary>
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
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "drought",
                Help = "Shows the drought monitor (issue #351): the rain over the last three months and the last year against the normal, the level declared, any dry spell under way, and what the drought does now. In god mode 'disaster drought [severity]' sets one off.",
                Run = DroughtReadout,
            });
        }

        static string DroughtReadout(string[] args)
        {
            Drought d = DroughtSession.Current;
            string text = Translations.T("Drought: {0}. Rain over the last three months: {1} of normal; over the last year: {2}.",
                Translations.T(Core.Disasters.Drought.LevelName(d.Level)), Core.Setup.DisplayUnits.Permille(d.ShortPermille), Core.Setup.DisplayUnits.Permille(d.LongPermille));
            long today = d.LastDay == long.MinValue ? long.MinValue : d.LastDay + 1;
            if (today != long.MinValue && d.SpellOn(today))
            {
                text += "\n" + Translations.T("A dry spell is under way: {0} days left, dryness {1}.",
                    (d.SpellFromDay + d.SpellDays - today).ToString(Inv), Core.Setup.DisplayUnits.Permille((int)Math.Round(d.SpellStrength * 1000f)));
            }

            text += "\n" + Translations.T("Rivers from beyond the map bring {0} of their usual; the aquifer misses {1} of its recharge; drought for the fire danger {2}; restrictions it calls for: {3}.",
                Core.Setup.DisplayUnits.Permille(d.EdgePermille), Core.Setup.DisplayUnits.Permille(d.MissedRechargePermille),
                Core.Setup.DisplayUnits.Permille((int)Math.Round(d.Strength * 1000f)), Translations.T(ReservoirIntakes.StageName(d.CallsFor)));
            return text;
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
