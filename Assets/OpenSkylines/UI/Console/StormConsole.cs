using System.Text;
using OpenSkylines.Commands;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Simulation.Disasters;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The <c>storms</c> console command (issue #348): the storms coming and
    /// blowing, the lines down, the city's readiness; trimming trees back
    /// from the lines and line crews on standby (see docs/COMMANDS.md). A
    /// storm is set off in god mode with <c>disaster storm [severity]</c>.
    /// </summary>
    static class StormConsole
    {
        const string UsageText = "Usage: storms [trim on|off | crews on|off]";

        internal static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "storms",
                Usage = "[trim on|off | crews on|off]",
                Help = "Lists the storms forecast or blowing, the power lines they brought down and the city's storm readiness; or keeps the trees trimmed back from the overhead lines, or line crews on standby for storm warnings.",
                Run = Run,
            });
        }

        static string Run(string[] args)
        {
            if (args.Length == 0) return Describe();
            if (args.Length != 2) return UsageText;
            bool? on = args[1].ToLowerInvariant() switch
            {
                "on" => true,
                "off" => false,
                _ => null,
            };
            if (on == null) return UsageText;
            var command = new SetStormReadinessCommand();
            switch (args[0].ToLowerInvariant())
            {
                case "trim":
                    command.TrimmedLines = on;
                    break;
                case "crews":
                    command.StandbyCrews = on;
                    break;
                default:
                    return UsageText;
            }

            CommandQueue.Enqueue(command);
            return Translations.T("Storm readiness changed from the next step.");
        }

        static string Describe()
        {
            var text = new StringBuilder();
            DisasterScheduler scheduler = DisasterSession.Scheduler;
            if (scheduler != null)
            {
                foreach (Disaster d in scheduler.Active)
                {
                    if (d.KindId != DisasterIds.Storm || !(d.Data is StormRecord r)) continue;
                    string kind = r.Type == StormType.Thunderstorm ? Translations.T("Thunderstorm") : Translations.T("Windstorm");
                    string phase = d.Phase == DisasterPhase.Warning ? Translations.T("forecast")
                        : d.Phase == DisasterPhase.Impact ? Translations.T("blowing")
                        : Translations.T("passed");
                    text.AppendLine(Translations.T("{0} #{1}, {2}: gusts up to {3} for {4} hours; {5} lines down, {6} buildings damaged, {7} fires.",
                        kind, DisplayUnits.Count(d.Id), phase, DisplayUnits.Speed(r.PeakGustMs * 3.6), DisplayUnits.Count(r.Hours),
                        DisplayUnits.Count(r.LinesDown), DisplayUnits.Count(r.BuildingsDamaged), DisplayUnits.Count(r.Fires)));
                }
            }

            StormLines lines = StormSession.Lines;
            text.AppendLine(Translations.T("Power lines down: {0}; mended so far: {1}.", DisplayUnits.Count(lines.Count), DisplayUnits.Count(lines.Mended)));
            text.Append(Translations.T("Trees trimmed back from the lines: {0}. Line crews on standby: {1}.",
                lines.Readiness.TrimmedLines ? Translations.T("yes") : Translations.T("no"),
                lines.Readiness.StandbyCrews ? Translations.T("yes") : Translations.T("no")));
            return text.ToString();
        }
    }
}
