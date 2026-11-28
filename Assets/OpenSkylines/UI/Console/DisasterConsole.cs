using System.Globalization;
using System.Text;
using OpenSkylines.Commands;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Simulation.Disasters;
using Unity.Mathematics;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The <c>disaster</c> console command (issues #342, #343): the disaster
    /// kinds with their yearly rate on this map, the disasters going on, and
    /// god mode's trigger: any kind, at a severity and a point (see docs/COMMANDS.md).
    /// </summary>
    static class DisasterConsole
    {
        const string UsageText = "Usage: disaster [<kind> [severity 0-1] [x z] | end <id>]";

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        internal static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "disaster",
                Usage = "[<kind> [severity 0-1] [x z] | end <id>]",
                Help = "Lists the disaster kinds with how often each happens on this map, and the disasters going on; in god mode sets one off (at a severity from 0 to 1 and a point, or drawn and where it would happen) or ends one.",
                Run = Run,
            });
        }

        static string Run(string[] args)
        {
            DisasterScheduler s = DisasterSession.Scheduler;
            if (s == null) return Translations.T("No map is open.");
            DisasterSession.Configure();
            if (s.Site == null) DisasterSession.RebuildSite();

            if (args.Length == 0) return List(s);

            if (args[0].ToLowerInvariant() == "end")
            {
                if (args.Length < 2 || !int.TryParse(args[1], NumberStyles.Integer, Inv, out int id)) return UsageText;
                if (!s.Settings.GodMode) return Translations.T("Disasters can only be set off by hand in god mode.");
                CommandQueue.Enqueue(new EndDisasterCommand(id));
                return Translations.T("Disaster {0} ends at the next step.", id.ToString(Inv));
            }

            string kindId = args[0].ToLowerInvariant();
            DisasterKind kind = s.Registry.Get(kindId);
            if (kind == null) return Translations.T("No disaster kind '{0}'. Try 'disaster' for the list.", kindId);
            string cannot = s.CannotTrigger(kindId);
            if (cannot != null) return Translations.T(cannot);

            double severity = double.NaN;
            float2? at = null;
            if (args.Length >= 2)
            {
                if (!double.TryParse(args[1], NumberStyles.Float, Inv, out severity) || severity < 0 || severity > 1) return UsageText;
            }

            if (args.Length >= 4)
            {
                if (!float.TryParse(args[2], NumberStyles.Float, Inv, out float x) || !float.TryParse(args[3], NumberStyles.Float, Inv, out float z)) return UsageText;
                at = new float2(x, z);
            }
            else if (args.Length == 3)
            {
                return UsageText;
            }

            CommandQueue.Enqueue(new TriggerDisasterCommand(kindId, severity, at));
            return Translations.T("{0} strikes from the next step.", Translations.T(kind.Name));
        }

        static string List(DisasterScheduler s)
        {
            var sb = new StringBuilder();
            sb.Append(s.Settings.Natural
                ? Translations.T("Disasters are on, at {0} times the realistic rate.", DisplayUnits.Number(s.Settings.Frequency, "0.0#"))
                : Translations.T("Disasters are off: none happen by themselves."));
            if (s.Settings.GodMode) sb.Append(' ').Append(Translations.T("God mode: any of them can be set off by hand."));

            foreach (DisasterKind k in s.Registry.All)
            {
                sb.Append('\n');
                double rate = s.YearlyRate(k);
                string often = k.GodModeOnly ? Translations.T("god mode only")
                    : !k.AllowedAt(s.Site) ? Translations.T("cannot happen on this map")
                    : rate > 0 ? Translations.T("once in {0} years", DisplayUnits.Number(1d / rate, "#,0.#"))
                    : Translations.T("never by itself");
                sb.Append(Translations.T("{0} ({1}): {2}.", k.Id, Translations.T(k.Name), often));
            }

            if (s.Active.Count == 0)
            {
                sb.Append('\n').Append(Translations.T("No disaster is going on."));
            }

            foreach (Disaster d in s.Active)
            {
                sb.Append('\n').Append(Translations.T("Disaster {0}: {1}, severity {2}, {3}, at {4}, {5}.", d.Id.ToString(Inv), d.Name,
                    DisplayUnits.Number(d.Severity, "0.00"), PhaseName(d.Phase),
                    DisplayUnits.Number(d.Place.X, "0") + ", " + DisplayUnits.Number(d.Place.Z, "0"), DisplayUnits.Length(d.RadiusM)));
                if (d.Data is Tsunami tsunami) sb.Append(' ').Append(TsunamiReadout.Describe(tsunami));
            }

            return sb.ToString();
        }

        static string PhaseName(DisasterPhase phase) => phase switch
        {
            DisasterPhase.Warning => Translations.T("coming"),
            DisasterPhase.Impact => Translations.T("striking"),
            DisasterPhase.Aftermath => Translations.T("in its aftermath"),
            _ => Translations.T("over"),
        };
    }
}
