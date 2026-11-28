using System.Globalization;
using OpenSkylines.Commands;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Simulation.Utilities;
using Unity.Entities;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>The <c>rooftop_solar</c> console command: homes with panels and the city's subsidy (issue #36; see docs/COMMANDS.md).</summary>
    public static class RooftopSolarConsole
    {
        public static void Register() => ConsoleCommands.Register(new ConsoleCommand
        {
            Name = "rooftop_solar",
            Usage = "[subsidy <percent> [yearly cap in euros]]",
            Help = "Shows the homes with rooftop solar, what panels cost this year and the subsidies; subsidy sets the share of the cost the city pays medium- and low-income households, up to a yearly cap (0 for none).",
            Run = Run,
        });

        // After the console's own commands (SubsystemRegistration).
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterAssembliesLoaded)]
        static void RegisterAtStart() => Register();

        static string Run(string[] args)
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return Translations.T("No game is running.");
            }

            EntityManager em = world.EntityManager;
            if (args.Length == 0)
            {
                return Summary(em);
            }

            if (args[0].ToLowerInvariant() != "subsidy" || args.Length < 2
                || !double.TryParse(args[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double percent))
            {
                return Translations.T("Use: rooftop_solar, or rooftop_solar subsidy <percent> [yearly cap in euros].");
            }

            double capEuros = 0;
            if (args.Length >= 3 && !double.TryParse(args[2], NumberStyles.Float, CultureInfo.InvariantCulture, out capEuros))
            {
                return Translations.T("Use: rooftop_solar, or rooftop_solar subsidy <percent> [yearly cap in euros].");
            }

            CommandQueue.Enqueue(new SetRooftopSolarSubsidyCommand((int)System.Math.Round(percent * 100), (long)System.Math.Round(capEuros * 100)));
            return percent <= 0 ? Translations.T("Ending the rooftop solar subsidy.")
                : Translations.T("The city will pay {0} of rooftop solar for medium- and low-income households, up to {1} a year.",
                    DisplayUnits.Permille((int)System.Math.Round(percent * 10)), capEuros > 0 ? MunicipalBudget.Money((long)System.Math.Round(capEuros * 100)) : Translations.T("no cap"));
        }

        static string Summary(EntityManager em)
        {
            int year = DateTimeYear(em);
            RooftopSolarRules rules = RooftopSolarRules.Current;
            RooftopSolarSubsidy s = RooftopSolarOps.Subsidy(em);
            RooftopSolarTotals t = UtilityStatus.Rooftop;
            string text = Translations.T("Rooftop solar: {0} homes in {1} buildings, {2} of panels. Households put them up from {3}.",
                t.Homes, t.Buildings, UtilityHud.Watts(t.PeakWatts), rules.FromYear);
            text += "\n" + Translations.T("A home's panels and heat pump cost {0} this year ({1} of panels).",
                MunicipalBudget.Money(RooftopSolar.InstallCostCents(year, RooftopSolar.MaxPanelsPerHome)), MunicipalBudget.Money(RooftopSolar.InstallCostCents(year, RooftopSolar.MaxPanelsPerHome) - RooftopSolar.HeatingKitCents(year)));
            int state = rules.StateShareBp(year);
            text += "\n" + (state > 0 ? Translations.T("The state pays {0} of the cost for medium- and low-income households.", DisplayUnits.Permille(state / 10))
                : Translations.T("The state pays no subsidy."));
            text += "\n" + (s.On
                ? Translations.T("The city pays {0}, up to {1} a year; this year {2} for {3} homes.", DisplayUnits.Permille(s.ShareBp / 10),
                    s.YearlyCapCents > 0 ? MunicipalBudget.Money(s.YearlyCapCents) : Translations.T("no cap"),
                    MunicipalBudget.Money(s.Year == year ? s.SpentThisYearCents : 0), s.Year == year ? s.HomesThisYear : 0)
                : Translations.T("The city pays no subsidy."));
            return text;
        }

        static int DateTimeYear(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<OpenSkylines.Core.SimClock>());
            if (!q.TryGetSingleton(out OpenSkylines.Core.SimClock clock))
            {
                return 2000;
            }

            GameCalendar.CivilFromDays((int)clock.DayNumber, out int year, out _, out _);
            return year;
        }
    }
}
