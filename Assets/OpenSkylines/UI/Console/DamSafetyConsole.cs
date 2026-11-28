using System.Globalization;
using System.Text;
using OpenSkylines.Commands;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.Utilities;

namespace OpenSkylines.UI
{
    /// <summary>The <c>damsafety</c> console command (issue #401): the dams' spillways, condition and floods; sizing a spillway, inspections, the warning plan; breaking a dam in god mode (see docs/COMMANDS.md).</summary>
    static class DamSafetyConsole
    {
        const string UsageText = "Usage: damsafety [<id> [spillway 100|1000|10000 | inspections on|off | warning on|off | break]]";

        internal static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "damsafety",
                Usage = "[<id> [spillway 100|1000|10000 | inspections on|off | warning on|off | break]]",
                Help = "Lists the dams with their condition and the flood each spillway is sized for; one dam's safety (spillway, outlet, condition, inspections, the flood standing in it, what a break would flood); or sizes its spillway for a rarer flood (the difference is paid), stops or restarts its inspections and its warning plan, or breaks it (god mode).",
                Run = Run,
            });
        }

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        static string Run(string[] args)
        {
            DamWorks works = DamSession.Current;
            DamSafetyWorks safety = DamSafetySession.Current;
            if (works == null || safety == null)
            {
                return Translations.T("No map is open.");
            }

            if (args.Length == 0)
            {
                if (works.Dams.Count == 0) return Translations.T("No dams.");
                var list = new StringBuilder();
                foreach (Dam d in works.Dams)
                {
                    DamSafety s = d.Safety ?? safety.Of(d.Id);
                    if (list.Length > 0) list.Append('\n');
                    if (s == null)
                    {
                        list.Append(Translations.T("{0}: {1}, {2}.", d.Id.ToString(Inv), Translations.T(DamDesign.Name(d.Type)), Translations.T(DamDesign.StageName(d.Stage))));
                        continue;
                    }

                    list.Append(Translations.T("{0}: {1}, condition {2}, spillway for the 1 in {3} year flood.", d.Id.ToString(Inv), Translations.T(DamDesign.Name(d.Type)),
                        Core.Setup.DisplayUnits.Permille(s.ConditionPermille), Core.Setup.DisplayUnits.Count(s.ReturnYears)));
                    if (s.OvertopM > 0) list.Append(' ').Append(Translations.T("Overtopping."));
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
                string text = DamSafetySession.Describe(dam);
                return string.IsNullOrEmpty(text) ? Translations.T("Dam {0} is not finished yet.", id.ToString(Inv)) : text;
            }

            string what = args[1].ToLowerInvariant();
            if (what == "break")
            {
                CommandQueue.Enqueue(new BreakDamCommand(id));
                return Translations.T("Dam {0} breaks at the next step.", id.ToString(Inv));
            }

            var command = new SetDamSafetyCommand(id);
            bool? OnOff(string arg) => arg.ToLowerInvariant() switch
            {
                "on" => true,
                "off" => false,
                _ => null,
            };

            switch (what)
            {
                case "spillway" when args.Length >= 3:
                    if (!int.TryParse(args[2], NumberStyles.Integer, Inv, out int years)) return UsageText;
                    command.ReturnYears = years;
                    break;
                case "inspections" when args.Length >= 3:
                    command.Inspections = OnOff(args[2]);
                    if (command.Inspections == null) return UsageText;
                    break;
                case "warning" when args.Length >= 3:
                    command.WarningPlan = OnOff(args[2]);
                    if (command.WarningPlan == null) return UsageText;
                    break;
                default:
                    return UsageText;
            }

            CommandQueue.Enqueue(command);
            return Translations.T("Dam {0}: changed from the next step.", id.ToString(Inv));
        }
    }
}
