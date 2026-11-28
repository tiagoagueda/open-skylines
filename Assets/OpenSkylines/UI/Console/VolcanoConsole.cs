using System.Text;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.Disasters;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The <c>volcano</c> console command (issue #354): the map's volcanoes
    /// (the <c>volcano</c> feature's vents) and each eruption coming or going
    /// on: its size, stage and alert level, when it erupts and ends, its lava
    /// and ash, what it destroyed, and the airports ash has shut. Read only;
    /// setting one off is the <c>disaster volcano</c> command's (god mode).
    /// </summary>
    public static class VolcanoConsole
    {
        public static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "volcano",
                Usage = "",
                Help = "Shows the map's volcanoes and the eruptions coming or going on: size, alert level, lava, ash, damage and the airports shut.",
                Run = Run,
            });
        }

        // After the console's own commands (SubsystemRegistration).
        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.AfterAssembliesLoaded)]
        static void RegisterAtStart() => Register();

        static string Run(string[] args)
        {
            if (!MapSession.HasMap) return Translations.T("No map is open.");
            var sb = new StringBuilder();
            DisasterSite site = DisasterSession.Site;
            int vents = site == null ? 0 : site.SpotsOf(DisasterFeatures.Volcano).Count;
            sb.AppendLine(Translations.T("Volcanoes on the map: {0}.", DisplayUnits.Count(vents)));
            if (site != null)
            {
                foreach (DisasterSpot s in site.SpotsOf(DisasterFeatures.Volcano))
                {
                    sb.AppendLine(Translations.T("  vent at ({0}, {1}), {2} above the volcanic ground round it",
                        DisplayUnits.Number(s.X, "0"), DisplayUnits.Number(s.Z, "0"), DisplayUnits.Height(s.Weight)));
                }
            }

            int eruptions = 0;
            foreach (Disaster d in VolcanoSession.Active())
            {
                eruptions++;
                var e = (VolcanoEruption)d.Data;
                sb.AppendLine(Translations.T("#{0} VEI {1} at ({2}, {3}): {4}, alert {5}; erupts on day {6}, ends on day {7}; evacuation zone {8}.",
                    d.Id, e.Vei, DisplayUnits.Number(e.VentX, "0"), DisplayUnits.Number(e.VentZ, "0"), StageName(e.Stage), AlertName(e.Alert),
                    Core.Calendar.GameCalendar.DayNumber(e.EruptsMs), Core.Calendar.GameCalendar.DayNumber(e.EndsMs), DisplayUnits.Length(e.EvacuationRadiusM)));
                sb.AppendLine(Translations.T("  lava {0} m³ over {1}; ash fallen {2} m³; buildings buried {3}, roofs down {4}, roofs damaged {5}.",
                    DisplayUnits.Number(e.Lava?.PouredM3 ?? 0, "#,0"), DisplayUnits.Area(e.Lava?.CoveredM2 ?? 0), DisplayUnits.Number(e.AshM3, "#,0"),
                    DisplayUnits.Count(e.BuildingsBuried), DisplayUnits.Count(e.RoofsCollapsed), DisplayUnits.Count(e.RoofsDamaged)));
            }

            if (eruptions == 0) sb.AppendLine(Translations.T("No eruption is coming or going on."));
            sb.Append(Translations.T("Airports shut by ash: {0}.", DisplayUnits.Count(VolcanoSession.ShutAirports)));
            return sb.ToString();
        }

        static string StageName(VolcanoStage s) => s switch
        {
            VolcanoStage.Unrest => Translations.T("unrest"),
            VolcanoStage.Erupting => Translations.T("erupting"),
            VolcanoStage.Waning => Translations.T("waning"),
            _ => Translations.T("ended"),
        };

        static string AlertName(VolcanoAlert a) => a switch
        {
            VolcanoAlert.Advisory => Translations.T("yellow"),
            VolcanoAlert.Watch => Translations.T("orange"),
            VolcanoAlert.Warning => Translations.T("red"),
            _ => Translations.T("green"),
        };
    }
}
