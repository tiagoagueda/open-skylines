using System;
using OpenSkylines.Core.Networks;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>How well off a household is, for rooftop solar: by monthly income per adult.</summary>
    public enum IncomeClass : byte
    {
        Low,
        Medium,
        High,
    }

    /// <summary>
    /// What a ruleset says about rooftop solar (issue #36): the year panels
    /// reach homes, and the state's own subsidy for medium- and low-income
    /// households (a share of the install cost, in force for some years).
    /// From the ruleset's <c>rooftop_solar</c> table (docs/RULESETS.md);
    /// <see cref="Default"/> until a ruleset sets them.
    /// </summary>
    public sealed class RooftopSolarRules
    {
        static RooftopSolarRules s_Current;

        public static RooftopSolarRules Current
        {
            get => s_Current ??= Default();
            set => s_Current = value;
        }

        /// <summary>First year households put panels on their roofs.</summary>
        public int FromYear = 2000;

        /// <summary>The state's share of a medium- or low-income household's install cost, basis points; 0 for none.</summary>
        public int StateSubsidyBp;

        /// <summary>Years the state's subsidy runs, inclusive; 0 for no limit.</summary>
        public int StateSubsidyFromYear, StateSubsidyUntilYear;

        public static RooftopSolarRules Default() => new RooftopSolarRules();

        public RooftopSolarRules Clone() => (RooftopSolarRules)MemberwiseClone();

        /// <summary>The state's share in <paramref name="year"/>, basis points.</summary>
        public int StateShareBp(int year) =>
            StateSubsidyBp <= 0 || (StateSubsidyFromYear > 0 && year < StateSubsidyFromYear) || (StateSubsidyUntilYear > 0 && year > StateSubsidyUntilYear)
                ? 0 : Math.Min(10_000, StateSubsidyBp);
    }

    /// <summary>
    /// The city's rooftop solar subsidy (issue #36), a policy the player sets:
    /// a share of a medium- or low-income household's install cost, paid from
    /// the budget, up to a yearly cap. Part of the save format.
    /// </summary>
    public struct RooftopSolarSubsidy
    {
        /// <summary>Share of the install cost the city pays, basis points; 0 when there is no subsidy.</summary>
        public int ShareBp;

        /// <summary>Most the city pays out in a calendar year, cents; 0 or less for no cap.</summary>
        public long YearlyCapCents;

        /// <summary>The calendar year <see cref="SpentThisYearCents"/> and <see cref="HomesThisYear"/> count.</summary>
        public int Year;

        public long SpentThisYearCents;
        public int HomesThisYear;

        public readonly bool On => ShareBp > 0;

        /// <summary>What is left of the cap in <paramref name="year"/>, cents.</summary>
        public readonly long Remaining(int year) =>
            YearlyCapCents <= 0 ? long.MaxValue : year != Year ? YearlyCapCents : Math.Max(0, YearlyCapCents - SpentThisYearCents);

        /// <summary>Books a grant paid in <paramref name="year"/>; a new year starts the count again.</summary>
        public void Spend(int year, long cents)
        {
            if (year != Year)
            {
                Year = year;
                SpentThisYearCents = 0;
                HomesThisYear = 0;
            }

            SpentThisYearCents += Math.Max(0, cents);
            HomesThisYear++;
        }
    }

    /// <summary>What putting panels on one home costs, and who pays it, in cents.</summary>
    public struct RooftopQuote
    {
        public long CostCents;
        public long CityCents;
        public long StateCents;
        public long HouseholdCents;
    }

    /// <summary>
    /// Rooftop solar for households (issue #36). A home with it has
    /// photovoltaic panels on the roof, solar thermal panels for hot water and
    /// a heat pump: it draws less from the grid by day (and feeds back what it
    /// does not use), heats on electricity and burns no gas. High-income
    /// households put them in on their own; medium- and low-income ones only
    /// with a subsidy from the city (<see cref="RooftopSolarSubsidy"/>) or the
    /// state (<see cref="RooftopSolarRules"/>). Panels spread from the
    /// ruleset's year, cheaper over time. They belong to the home: the
    /// simulation counts the homes with panels per building.
    /// Plain integer arithmetic and a fixed hash except the sun on the panels,
    /// which reuses the solar plants' model (<see cref="SolarFarm.OutputPermille"/>).
    /// </summary>
    public static class RooftopSolar
    {
        /// <summary>Monthly income per adult (cents) from which a household is medium, and high, income.</summary>
        public const int MediumIncomeCents = 1000_00, HighIncomeCents = 1600_00;

        /// <summary>Share of a roof panels can use: a flat roof's (parapets, plant, access) and a pitched roof's (its sunny side, less the edges), thousandths.</summary>
        public const int FlatUsablePermille = 500, PitchedUsablePermille = 400;

        /// <summary>
        /// Roof a panel takes, square decimetres: flush on a pitched roof, and
        /// on a flat roof tilted in rows spaced against their own shade.
        /// </summary>
        public const int PitchedDm2PerPanel = 230, FlatDm2PerPanel = 400;

        /// <summary>Panels one home puts up at most (8 × 450 W = 3.6 kWp), and the fewest worth putting up.</summary>
        public const int MaxPanelsPerHome = 8, MinPanelsPerHome = 2;

        /// <summary>Pitch of a pitched roof, degrees.</summary>
        public const double RoofPitchDegrees = 30.0;

        /// <summary>Pitched roofs do not all face the equator: their panels give this share of ideally facing ones, thousandths.</summary>
        public const int PitchedFacingPermille = 900;

        /// <summary>Share of a home's hot water the solar thermal panels make over a year, thousandths.</summary>
        public const int SolarThermalPermille = 600;

        /// <summary>Heat a heat pump gives per unit of electricity (its seasonal coefficient of performance), tenths.</summary>
        public const int HeatPumpCopTenths = 30;

        // ------------------------------------------------------------ who

        /// <summary>A household's income class from its monthly income and its adults.</summary>
        public static IncomeClass ClassOf(int monthlyIncomeCents, int adults)
        {
            int perAdult = Math.Max(0, monthlyIncomeCents) / Math.Max(1, adults);
            return perAdult >= HighIncomeCents ? IncomeClass.High : perAdult >= MediumIncomeCents ? IncomeClass.Medium : IncomeClass.Low;
        }

        /// <summary>
        /// Panels each home of a building can put up: the usable part of its
        /// roof shared among its homes, at most <see cref="MaxPanelsPerHome"/>;
        /// 0 when that is under <see cref="MinPanelsPerHome"/> (a tower has
        /// too little roof for its many homes).
        /// </summary>
        public static int PanelsPerHome(float roofSquareMetres, bool pitched, int homes)
        {
            if (homes <= 0 || roofSquareMetres <= 0f)
            {
                return 0;
            }

            long dm2 = (long)roofSquareMetres * 100 * (pitched ? PitchedUsablePermille : FlatUsablePermille) / 1000;
            long panels = dm2 / (pitched ? PitchedDm2PerPanel : FlatDm2PerPanel) / homes;
            return panels < MinPanelsPerHome ? 0 : (int)Math.Min(MaxPanelsPerHome, panels);
        }

        // ------------------------------------------------------------ when and for how much

        /// <summary>
        /// Monthly chance in ten thousand that a high-income household without
        /// panels puts them up, by the years since panels came
        /// (<see cref="RooftopSolarRules.FromYear"/>): none before, a few early
        /// adopters, more as they get cheaper.
        /// </summary>
        public static int MonthlyChancePer10000(int year, int fromYear)
        {
            if (year < fromYear)
            {
                return 0;
            }

            int y = year - fromYear;
            return Lerp(y, new[] { 0, 5, 15, 25, 35 }, new[] { 2, 5, 15, 30, 50 });
        }

        /// <summary>Photovoltaic panels installed, cents per watt of peak, by year (European prices for homes).</summary>
        public static int CentsPerPeakWatt(int year) =>
            Lerp(year, new[] { 2000, 2010, 2015, 2020, 2025, 2035 }, new[] { 700, 350, 180, 130, 110, 90 });

        /// <summary>The heat pump and solar thermal panels that replace gas, installed, cents, by year.</summary>
        public static long HeatingKitCents(int year) =>
            Lerp(year, new[] { 2000, 2015, 2025, 2035 }, new[] { 9000, 8000, 7000, 6000 }) * 100L;

        /// <summary>What it costs one home to put up <paramref name="panels"/> panels, with the heating kit, in <paramref name="year"/>.</summary>
        public static long InstallCostCents(int year, int panels) =>
            Math.Max(0, panels) * (long)SolarFarm.PanelWatts * CentsPerPeakWatt(year) + HeatingKitCents(year);

        /// <summary>
        /// Whether a household puts panels on its home this month, and who pays.
        /// High-income households pay it all, medium- and low-income ones only
        /// go ahead with a subsidy (the state's share first, then the city's,
        /// within what is left of its cap). Either way the household must have
        /// saved its own part. A medium-income household is a bit less keen
        /// than a high-income one, a low-income one less again, and both more
        /// the bigger the subsidy. <paramref name="roll"/> is a fixed hash
        /// (<see cref="Roll"/>).
        /// </summary>
        public static bool Decide(int year, IncomeClass income, long cashCents, int panels, RooftopSolarRules rules, in RooftopSolarSubsidy city,
            uint roll, out RooftopQuote quote)
        {
            quote = default;
            rules ??= RooftopSolarRules.Current;
            int chance = MonthlyChancePer10000(year, rules.FromYear);
            if (panels <= 0 || chance <= 0)
            {
                return false;
            }

            quote.CostCents = InstallCostCents(year, panels);
            if (income != IncomeClass.High)
            {
                int stateBp = rules.StateShareBp(year);
                quote.StateCents = quote.CostCents * stateBp / 10_000;
                if (city.On)
                {
                    long cityCents = quote.CostCents * Math.Min(10_000, city.ShareBp) / 10_000;
                    quote.CityCents = Math.Min(Math.Min(cityCents, quote.CostCents - quote.StateCents), city.Remaining(year));
                }

                long subsidy = quote.StateCents + quote.CityCents;
                if (subsidy <= 0)
                {
                    return false;
                }

                // Keener the more the subsidy covers: half the cost or more gives the class's full chance.
                long shareBp = subsidy * 10_000 / Math.Max(1, quote.CostCents);
                chance = (int)(chance * (income == IncomeClass.Medium ? 700 : 450) / 1000 * Math.Min(10_000, shareBp * 2) / 10_000);
            }

            quote.HouseholdCents = quote.CostCents - quote.StateCents - quote.CityCents;
            if (cashCents < quote.HouseholdCents || roll % 10_000 >= (uint)chance)
            {
                return false;
            }

            return true;
        }

        // ------------------------------------------------------------ power

        /// <summary>
        /// What a home's panels give now, thousandths of their peak: the solar
        /// plants' model (<see cref="SolarFarm.OutputPermille"/>) for panels
        /// facing the equator, at the roof's pitch or the best tilt on a flat
        /// roof, with no row shading; pitched roofs a little less, as they do
        /// not all face the sun.
        /// </summary>
        public static int OutputPermille(double sunAzimuthDegrees, double sunElevationDegrees, double cloudCover, double latitude, bool pitched)
        {
            double tilt = pitched ? RoofPitchDegrees : SolarFarm.OptimalTiltDegrees(latitude);
            int permille = SolarFarm.OutputPermille(sunAzimuthDegrees, sunElevationDegrees, cloudCover, tilt,
                SolarFarm.EquatorAzimuthDegrees(latitude), 0.0, 0.0);
            return pitched ? permille * PitchedFacingPermille / 1000 : permille;
        }

        /// <summary>Peak watts of <paramref name="homes"/> homes' panels.</summary>
        public static long PeakWatts(int homes, int panelsPerHome) => Math.Max(0, homes) * (long)Math.Max(0, panelsPerHome) * SolarFarm.PanelWatts;

        /// <summary>
        /// Electricity a heat pump draws for <paramref name="homes"/> homes now,
        /// watts: the hot water the solar thermal panels do not make and the
        /// space heating (<see cref="DemandModel.HeatWatts"/>), over its
        /// coefficient of performance.
        /// </summary>
        public static long HeatPumpWatts(int homes, in WeatherSample weather)
        {
            if (homes <= 0)
            {
                return 0;
            }

            var mild = new WeatherSample(Math.Max(DemandModel.HeatingBelowDeci, weather.TemperatureDeci), weather.CloudPermille);
            long hotWater = DemandModel.HeatWatts(ConsumerCategory.Residential, homes, mild);
            long space = DemandModel.HeatWatts(ConsumerCategory.Residential, homes, weather) - hotWater;
            return (hotWater * (1000 - SolarThermalPermille) / 1000 + Math.Max(0, space)) * 10 / HeatPumpCopTenths;
        }

        /// <summary>
        /// What a building draws from the grid now, watts, when
        /// <paramref name="solarHomes"/> of its <paramref name="units"/> homes
        /// have panels: the other homes as before (<paramref name="othersHeatElectric"/>:
        /// heating on electricity, else on gas or district heat); the homes with
        /// panels with their heat pump and no electric heaters, less what their
        /// panels make. What the panels make beyond the building's own use
        /// goes back into the grid (<paramref name="exportWatts"/>). A
        /// building of jobs has no rooftop solar here.
        /// </summary>
        public static long GridWatts(ConsumerCategory category, int units, int solarHomes, int panelsPerHome, int outputPermille,
            long calendarMs, in WeatherSample felt, bool othersHeatElectric, out long exportWatts)
        {
            int solar = category == ConsumerCategory.Residential ? Math.Max(0, Math.Min(units, solarHomes)) : 0;
            WeatherSample noHeaters = DemandModel.WithoutElectricHeating(felt);
            long others = DemandModel.Demand(UtilityKind.Power, category, units - solar, calendarMs, othersHeatElectric ? felt : noHeaters);
            long own = DemandModel.Demand(UtilityKind.Power, ConsumerCategory.Residential, solar, calendarMs, noHeaters) + HeatPumpWatts(solar, felt);
            long made = PeakWatts(solar, panelsPerHome) * Math.Max(0, outputPermille) / 1000;
            long net = others + own - made;
            exportWatts = Math.Max(0, -net);
            return Math.Max(0, net);
        }

        // ------------------------------------------------------------ helpers

        /// <summary>A household's draw for a month: a fixed integer hash, the same on every machine.</summary>
        public static uint Roll(uint householdId, long month, uint salt)
        {
            uint h = householdId * 0x9E3779B1u ^ (uint)month * 0x85EBCA77u ^ ((uint)((ulong)month >> 32) + salt) * 0xC2B2AE3Du ^ 0x524F4F46u;
            h ^= h >> 15;
            h *= 0x2C1B3C6Du;
            h ^= h >> 12;
            h *= 0x297A2D39u;
            h ^= h >> 15;
            return h;
        }

        /// <summary>Straight lines between points (x ascending); flat beyond the ends.</summary>
        static int Lerp(int x, int[] xs, int[] ys)
        {
            if (x <= xs[0]) return ys[0];
            for (int i = 1; i < xs.Length; i++)
            {
                if (x <= xs[i])
                {
                    return ys[i - 1] + (ys[i] - ys[i - 1]) * (x - xs[i - 1]) / (xs[i] - xs[i - 1]);
                }
            }

            return ys[ys.Length - 1];
        }
    }
}
