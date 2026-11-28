using System.Globalization;
using System.Text;
using OpenSkylines.Commands;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.Disasters;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The <c>surge</c> console command (issue #345): the sea's storm surge
    /// climate and the coastal floods coming or striking (forecast, warning,
    /// gates closed, evacuation), ordering the low coast evacuated
    /// (<see cref="EvacuateCoastCommand"/>) and setting the climate
    /// (<see cref="SetSurgeClimateCommand"/>). Setting one off is the
    /// <c>disaster flood.coastal</c> command's (god mode).
    /// </summary>
    public static class CoastalFloodConsole
    {
        const string Usage = "Usage: surge [status] | evacuate [id] | climate <atlantic|northsea|enclosed|none|map>";
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "surge",
                Usage = "[status] | evacuate [id] | climate <atlantic|northsea|enclosed|none|map>",
                Help = "Shows the sea's storm surge climate and the coastal floods coming or striking, orders the low coast evacuated, or sets how big surges get.",
                Run = Run,
            });
        }

        // After the console's own commands (SubsystemRegistration).
        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.AfterAssembliesLoaded)]
        static void RegisterAtStart() => Register();

        static string Run(string[] args)
        {
            if (!MapSession.HasMap) return Translations.T("No map is open.");
            string verb = args.Length == 0 ? "status" : args[0].ToLowerInvariant();
            switch (verb)
            {
                case "status":
                    return Status();
                case "evacuate":
                    int id = 0;
                    if (args.Length > 1 && !int.TryParse(args[1], NumberStyles.Integer, Inv, out id)) return Usage;
                    CommandQueue.Enqueue(new EvacuateCoastCommand(id));
                    return Translations.T("Ordering the low coast evacuated.");
                case "climate":
                    if (args.Length < 2) return Usage;
                    SurgeClimate? climate;
                    switch (args[1].ToLowerInvariant())
                    {
                        case "atlantic": climate = SurgeClimate.Atlantic; break;
                        case "northsea": climate = SurgeClimate.NorthSea; break;
                        case "enclosed": climate = SurgeClimate.Enclosed; break;
                        case "none": climate = SurgeClimate.None; break;
                        case "map": climate = null; break;
                        default: return Usage;
                    }

                    CommandQueue.Enqueue(new SetSurgeClimateCommand(climate));
                    return Translations.T("Storm surge climate set.");
                default:
                    return Usage;
            }
        }

        static string Status()
        {
            SurgeClimate c = CoastalFloodSession.Instance.Climate;
            var sb = new StringBuilder();
            if (!c.Active)
            {
                sb.Append(Translations.T("No storm surges on this map."));
            }
            else
            {
                sb.Append(Translations.T("Storm surges: {0} storms worth watching a year; {1} once in 10 years, {2} once in 100, {3} once in 1000.",
                    DisplayUnits.Number(c.StormsPerYear, "0.0"), DisplayUnits.Height(c.ReturnLevelM(10)), DisplayUnits.Height(c.ReturnLevelM(100)),
                    DisplayUnits.Height(c.ReturnLevelM(1000))));
            }

            DisasterScheduler scheduler = DisasterSession.Scheduler;
            if (scheduler == null) return sb.ToString();
            foreach (Disaster d in scheduler.Active)
            {
                CoastalSurge s = CoastalFloodKind.SurgeOf(d);
                if (s == null) continue;
                sb.Append('\n').Append(Translations.T("Coastal flood {0} ({1}): forecast surge {2}, sea up to {3} above mean sea level; warning: {4}.",
                    d.Id, Phase(d.Phase), float.IsNaN(s.ForecastM) ? "-" : DisplayUnits.Height(s.ForecastM),
                    float.IsNaN(s.ForecastPeakM) ? "-" : DisplayUnits.Height(s.ForecastPeakM), WarningName(s.Level)));
                if (s.ClosedGates.Count > 0) sb.Append(' ').Append(Translations.T("Gates closed: {0}.", s.ClosedGates.Count));
                if (s.Evacuated) sb.Append(' ').Append(Translations.T("Evacuated: {0} people.", s.EvacuatedPeople));
            }

            return sb.ToString();
        }

        static string Phase(DisasterPhase p) => p switch
        {
            DisasterPhase.Warning => Translations.T("coming"),
            DisasterPhase.Impact => Translations.T("striking"),
            DisasterPhase.Aftermath => Translations.T("aftermath"),
            _ => Translations.T("over"),
        };

        static string WarningName(SurgeWarning w) => w switch
        {
            SurgeWarning.Watch => Translations.T("watch"),
            SurgeWarning.Warning => Translations.T("warning"),
            SurgeWarning.Severe => Translations.T("severe"),
            _ => Translations.T("none"),
        };
    }
}
