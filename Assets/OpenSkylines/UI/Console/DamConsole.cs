using System;
using System.Globalization;
using System.Text;
using OpenSkylines.Commands;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.Utilities;
using Unity.Mathematics;

namespace OpenSkylines.UI
{
    /// <summary>The <c>dam</c> console command (issue #395): the dams' water accounts, and setting how one is operated (see docs/COMMANDS.md).</summary>
    static class DamConsole
    {
        const string UsageText = "Usage: dam [<id> [mode automatic|conserve|flood|manual [<m3/s>] | target <month|all> <percent> | order <purpose> <purpose> <purpose> <purpose> | power <percent>]]";

        internal static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "dam",
                Usage = "[<id> [mode automatic|conserve|flood|manual [<m3/s>] | target <month|all> <percent> | order <purposes> | power <percent>]]",
                Help = "Lists the dams with how full each is; one dam's water account (level, volume, inflow and each outflow, days of supply, the past year); or sets how it is operated: the mode (manual with its release), a month's target level, the order of purposes when short (drinking, minimum, irrigation, power), the share of power made below the target.",
                Run = Run,
            });
        }

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        static string Run(string[] args)
        {
            DamWorks works = DamSession.Current;
            if (works == null)
            {
                return Translations.T("No map is open.");
            }

            if (args.Length == 0)
            {
                if (works.Dams.Count == 0) return Translations.T("No dams.");
                var list = new StringBuilder();
                foreach (Dam d in works.Dams)
                {
                    if (list.Length > 0) list.Append('\n');
                    list.Append(Translations.T("{0}: {1}, {2}, {3} full; in {4} m³/s, out {5} m³/s.", d.Id.ToString(Inv), Translations.T(DamDesign.Name(d.Type)),
                        Translations.T(DamDesign.StageName(d.Stage)), Core.Setup.DisplayUnits.Permille(d.FullPermille),
                        Core.Setup.DisplayUnits.Number(d.InflowM3s, "0.##"), Core.Setup.DisplayUnits.Number(d.ReleaseM3s, "0.##")));
                    if (d.Drought) list.Append(' ').Append(Translations.T("Drought."));
                }

                return list.ToString();
            }

            if (!int.TryParse(args[0], NumberStyles.Integer, Inv, out int id))
            {
                return UsageText;
            }

            Dam dam = works.Get(id);
            if (dam == null)
            {
                return Translations.T("No dam {0}. Try 'dam' for the list.", id.ToString(Inv));
            }

            if (args.Length == 1)
            {
                return DamSession.Describe(dam);
            }

            var command = new SetDamRulesCommand(dam.Id);
            string what = args[1].ToLowerInvariant();
            switch (what)
            {
                case "mode" when args.Length >= 3:
                    DamMode? mode = args[2].ToLowerInvariant() switch
                    {
                        "automatic" or "auto" => DamMode.Automatic,
                        "conserve" or "save" => DamMode.Conserve,
                        "flood" => DamMode.FloodSpace,
                        "manual" => DamMode.Manual,
                        _ => null,
                    };
                    if (mode == null) return UsageText;
                    command.Mode = mode;
                    if (args.Length >= 4)
                    {
                        if (!double.TryParse(args[3], NumberStyles.Float, Inv, out double m3s) || m3s < 0) return UsageText;
                        command.ManualReleaseM3s = m3s;
                    }

                    break;
                case "target" when args.Length >= 4:
                    int month = 0;
                    if (!args[2].Equals("all", StringComparison.OrdinalIgnoreCase) && (!int.TryParse(args[2], NumberStyles.Integer, Inv, out month) || month < 1 || month > 12)) return UsageText;
                    if (!double.TryParse(args[3], NumberStyles.Float, Inv, out double percent) || percent < 0 || percent > 100) return UsageText;
                    command.TargetMonth = month;
                    command.TargetPermille = (int)math.round(percent * 10);
                    break;
                case "order" when args.Length >= 6:
                    var order = new DamPurpose[4];
                    for (int k = 0; k < 4; k++)
                    {
                        DamPurpose? p = args[2 + k].ToLowerInvariant() switch
                        {
                            "drinking" => DamPurpose.Drinking,
                            "minimum" => DamPurpose.MinimumFlow,
                            "irrigation" => DamPurpose.Irrigation,
                            "power" => DamPurpose.Power,
                            _ => null,
                        };
                        if (p == null) return UsageText;
                        order[k] = p.Value;
                    }

                    command.Order = order;
                    break;
                case "power" when args.Length >= 3:
                    if (!double.TryParse(args[2], NumberStyles.Float, Inv, out double share) || share < 0 || share > 100) return UsageText;
                    command.PowerBelowTargetPermille = (int)math.round(share * 10);
                    break;
                default:
                    return UsageText;
            }

            CommandQueue.Enqueue(command);
            return Translations.T("Dam {0}: the new rules apply from the next step.", id.ToString(Inv));
        }
    }
}
