using System.Linq;
using System.Text;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Rail;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Setup;
using OpenSkylines.Presentation.Tools;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The <c>rail</c> console command: chooses and describes the railway
    /// preset (kind, tracks, electrification, power system, gauge) the track
    /// tool lays, as the Tracks menu's rows do. Choosing is local to this
    /// computer (see docs/COMMANDS.md).
    /// </summary>
    static class RailConsoleCommands
    {
        /// <summary>The preset being chosen: read from the track tool's railway, when it holds one.</summary>
        public static readonly RailPresetChoice Choice = new RailPresetChoice();

        public static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "rail",
                Usage = "[list [words...] | <kind> <tracks> <electrification> <system> <gauge> | dual | <preset>]",
                Help = "Chooses the railway preset: kind (light, metro, commuter, heavy, hs), tracks (single, double, triple, quad), electrification (none, overhead, third), power (25kV, 15kV, 3kV DC, 1.5kV DC, 750V DC) and gauge (standard, iberian, dual), in any order. Without arguments, shows it.",
                Run = Rail,
            });
        }

        static string Rail(string[] args)
        {
            RailRules rules = RailRules.Current;
            if (args.Length > 0 && args[0].ToLowerInvariant() == "list")
            {
                string[] filter = args.Skip(1).Select(a => a.ToLowerInvariant()).ToArray();
                string[] ids = RailPresets.Ids.Where(id => filter.All(f => id.Contains(f))).ToArray();
                return ids.Length == 0
                    ? Translations.T("No railway preset matches.")
                    : string.Join("\n", ids) + "\n" + Translations.T("{0} presets", ids.Length);
            }

            // The choice is the road tool's railway (issue #612): the words change only their own axes of it.
            if (RailSections.RailOf(RoadTool.Section) is RailCrossSection inHand)
            {
                Choice.From(inHand);
                if (args.Length == 0)
                {
                    return Describe(inHand, rules);
                }
            }

            if (args.Length > 0)
            {
                string unknown = Choice.Apply(args, rules);
                if (unknown != null)
                {
                    return Translations.T("'{0}' is not a kind, number of tracks, electrification, power system, gauge or preset.", unknown);
                }
            }

            RailCrossSection chosen = Choice.Section(rules);
            if (args.Length == 0)
            {
                return Describe(chosen, rules);
            }

            CrossSection section = RoadPresets.Get(chosen.Id, GameSetup.Current.TrafficSides);
            if (section == null || RailPresets.Get(chosen.Id) == null)
            {
                return Describe(chosen, rules) + "\n" + Translations.T("The rules offer no such track: the track tool keeps the one it had.");
            }

            RoadTool.Section = section;
            return Describe(chosen, rules) + "\n" + Translations.T("The track tool lays this now.");
        }

        static string Owner(Core.Transport.TransportOwner owner) => owner switch
        {
            Core.Transport.TransportOwner.Municipal => Translations.T("the municipality"),
            Core.Transport.TransportOwner.Regional => Translations.T("the metropolitan authority"),
            Core.Transport.TransportOwner.State => Translations.T("the state"),
            _ => Translations.T("private operators"),
        };

        static string Describe(RailCrossSection s, RailRules rules)
        {
            s = RailPresets.Get(s.Id, GameSetup.Current.TrafficSides) ?? s;
            (string kind, string tracks, string power) = RailPresets.NameParts(s.Kind, s.TrackCount, s.Electrification);
            string gauge = s.IsDualGauge
                ? Translations.T("dual gauge {0} + {1} mm", s.GaugeMm, s.SecondGaugeMm)
                : Translations.T("{0} mm gauge", s.GaugeMm);
            RailKindRules k = rules.Kind(s.Kind);
            var text = new StringBuilder();
            text.Append(s.Id).Append('\n');
            text.Append($"{Translations.T(kind)} · {Translations.T(tracks)} · {Translations.T(power)}");
            if (!s.Power.IsNone)
            {
                text.Append($" {s.Power}");
            }

            text.Append($" · {gauge}\n");
            text.Append(Translations.T("{0} m wide · {1} km/h · clearance {2} m · curves from {3} m · grades to {4} %",
                s.TotalWidth.ToString("0.##", Translations.Culture), (s.SpeedLimit * 3.6f).ToString("0", Translations.Culture),
                s.Clearance.ToString("0.0", Translations.Culture), rules.MinCurveRadius(s.Kind, s.SpeedLimit, s.IsDualGauge ? 0 : s.GaugeMm).ToString("0", Translations.Culture),
                (k.MaxGrade * 100f).ToString("0.##", Translations.Culture)));
            text.Append('\n');
            text.Append(Translations.T("{0} a km to build, {1} a km a year to run · built by: {2}",
                MunicipalBudget.Money(rules.CostPerMetreCents(s) * 1000), MunicipalBudget.Money(rules.UpkeepPerKmCents(s)),
                Owner(rules.OwnerOf(s.Kind))));
            if (s.Fenced)
            {
                text.Append('\n').Append(Translations.T("Fenced, no level crossings."));
            }

            text.Append('\n').Append(s.ToString());
            return text.ToString();
        }
    }
}
