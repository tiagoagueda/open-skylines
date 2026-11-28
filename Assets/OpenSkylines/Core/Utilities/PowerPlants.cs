using System;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Traffic;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>What a dispatched power plant burns or runs on (issue #247).</summary>
    public enum PlantFuel : byte
    {
        None,
        /// <summary>Natural gas from the gas network: the plant is a consumer on it and stops when the gas does not reach it.</summary>
        Gas,
        /// <summary>Hard coal, delivered by rail or road and bought at <see cref="PowerPlants.CoalCentsPerKwh"/>.</summary>
        Coal,
        /// <summary>Enriched uranium fuel assemblies, at <see cref="PowerPlants.UraniumCentsPerKwh"/>.</summary>
        Uranium,
        /// <summary>Wood chips and forest residues, at <see cref="PowerPlants.BiomassCentsPerKwh"/>.</summary>
        Biomass,
        /// <summary>Water from a reservoir behind a dam (large hydro): free, but only as much as the reservoir gives.</summary>
        Water,
        /// <summary>
        /// Fuel oil (issue #428): through an oil products pipeline from a tanker jetty's tank farm at
        /// <see cref="PowerPlants.OilPipedCentsPerKwh"/>, else delivered by road at <see cref="PowerPlants.OilTruckedCentsPerKwh"/>.
        /// </summary>
        Oil,
    }

    /// <summary>
    /// Power plants dispatched by the grid (issue #247): gas (combined cycle
    /// and peaking turbines), coal, nuclear, biomass and large hydro. Unlike
    /// sun, wind and rivers, whose output is what the weather gives, these
    /// run as the demand calls for them:
    /// <list type="bullet">
    /// <item><b>Merit order.</b> Each plant's megawatt-hour costs its fuel
    /// through its efficiency, plus the emission allowances for its CO₂
    /// (<see cref="MeritCentsPerMwh"/>). The power solver takes the
    /// cheapest sources first (<see cref="UtilitySource.Merit"/>): sun, wind,
    /// rivers and waste at 0, then the plants and the national grid
    /// connections (at the ruleset's bulk electricity price) in order of
    /// cost. A plant dearer than the grid runs only for what the grid
    /// connections cannot bring in.</item>
    /// <item><b>Ramp rates.</b> A plant can raise its output only by
    /// <see cref="FacilityType.RampPermillePerMinute"/> of its rating a
    /// minute from what it gave at the last solve; a cold plant comes on at
    /// its minimum stable load (<see cref="FacilityType.MinLoadPermille"/>)
    /// at once. It can always drop at once (steam bypass, shutting a gate),
    /// so a sudden peak in demand that the plants cannot follow is met by
    /// the grid or shed, as a real system would.</item>
    /// <item><b>Fuel.</b> Gas plants take their gas from the gas network:
    /// one the gas does not reach (or that the mains cannot feed at full
    /// burn) gives nothing at the next solve. Coal, uranium and biomass are
    /// bought in (deliveries by rail or road are not yet modelled). Large
    /// hydro runs on the water its reservoir gives (<see cref="ReservoirWater"/>,
    /// the hook issue #396 links to the dams' reservoirs).</item>
    /// <item><b>Emissions.</b> CO₂ by fuel (<see cref="Co2GramsPerKwhFuel"/>; biomass
    /// counts as neutral, as in the EU trading scheme), fine particles by
    /// output (<see cref="Air.AirPollution.FacilityGramsPerHour"/> at full
    /// output, scaled by load), noise (<see cref="NoiseOf"/>) and cooling
    /// water for coal and nuclear plants, which must stand by a river, lake
    /// or the sea.</item>
    /// </list>
    /// Integers throughout, so the same state gives the same dispatch on
    /// every machine. What a plant gave at the last solve is saved with it.
    /// </summary>
    public static class PowerPlants
    {
        /// <summary>Hard coal at about €120 a tonne and 8.1 kWh a kilogram, cents a kWh of fuel.</summary>
        public const double CoalCentsPerKwh = 1.5;

        /// <summary>Nuclear fuel (enrichment and fabrication), cents a kWh of heat.</summary>
        public const double UraniumCentsPerKwh = 0.2;

        /// <summary>Wood chips at about €30 a MWh, cents a kWh of fuel.</summary>
        public const double BiomassCentsPerKwh = 3.0;

        /// <summary>Fuel oil delivered by road tanker, cents a kWh of fuel (about €450 a tonne at 11.4 kWh a kilogram, and the haul).</summary>
        public const double OilTruckedCentsPerKwh = 4.6;

        /// <summary>Fuel oil through a pipeline from a tank farm, cents a kWh of fuel: no haul.</summary>
        public const double OilPipedCentsPerKwh = 4.0;

        /// <summary>Energy in a kilogram of fuel oil, watt-hours (lower heating value).</summary>
        public const long OilWhPerKg = 11_400;

        /// <summary>Kilograms of fuel oil a day a plant burns at <paramref name="outputWatts"/>.</summary>
        public static long OilKgPerDay(FacilityType type, long outputWatts) => FuelWatts(type, outputWatts) * 24 / OilWhPerKg;

        /// <summary>What a megawatt-hour of large hydro is worth holding back in the reservoir, cents: it runs after sun, wind and rivers.</summary>
        public const long HydroWaterValueCentsPerMwh = 1_500;

        /// <summary>Emission allowances (the EU trading scheme), cents a tonne of CO₂.</summary>
        public const long CarbonCentsPerTonne = 8_000;

        /// <summary>Sound power of a large plant at full output (fans, transformers, turbine hall vents), dB(A), at 15 m up.</summary>
        public const float SoundPowerDb = 105f;

        /// <summary>Peaking gas turbines in their acoustic enclosures, dB(A).</summary>
        public const float PeakerSoundPowerDb = 108f;

        /// <summary>Height of a plant's noise source above its ground, metres (the boiler house roof, the cooling fans).</summary>
        public const float NoiseHeightM = 15f;

        /// <summary>Whether a facility is a plant the grid dispatches (merit order, ramp rates, fuel), rather than one that gives what the weather gives.</summary>
        public static bool IsDispatched(FacilityType type) =>
            type != null && type.Kind == Networks.UtilityKind.Power && type.Role == FacilityRole.Producer &&
            (type.Output == OutputProfile.Dispatched || type.Output == OutputProfile.Reservoir);

        /// <summary>
        /// The share of a large hydro plant's rating its reservoir can give now,
        /// thousandths, from where it stands and the rivers' flow (thousandths of
        /// their mean). Until dams have reservoirs of their own (issue #396), a
        /// reservoir is a lake: it stores the winter's water and swings far less
        /// than a river (<see cref="UtilityCatalog.SeasonalPermille"/>). Issue
        /// #396 sets this to read the reservoir behind the plant's dam.
        /// </summary>
        public static Func<float, float, int, int> ReservoirWater = (x, z, riverPermille) =>
            UtilityCatalog.SeasonalPermille(OutputProfile.LakeLevel, riverPermille);

        /// <summary>CO₂ given off per kWh of fuel burnt, grams (natural gas 202, hard coal 341; biomass counts as neutral).</summary>
        public static int Co2GramsPerKwhFuel(PlantFuel fuel) => fuel switch
        {
            PlantFuel.Gas => 202,
            PlantFuel.Coal => 341,
            PlantFuel.Oil => 279,
            _ => 0,
        };

        /// <summary>What a kWh of fuel costs a plant, cents; gas at the ruleset's bulk price; fuel oil delivered by road unless <paramref name="piped"/>.</summary>
        public static double FuelCentsPerKwh(PlantFuel fuel, RoadCostRules prices, bool piped = false) => fuel switch
        {
            PlantFuel.Gas => (prices ?? RoadCostRules.Current).BulkGasCentsPerKwh,
            PlantFuel.Coal => CoalCentsPerKwh,
            PlantFuel.Uranium => UraniumCentsPerKwh,
            PlantFuel.Biomass => BiomassCentsPerKwh,
            PlantFuel.Oil => piped ? OilPipedCentsPerKwh : OilTruckedCentsPerKwh,
            _ => 0,
        };

        /// <summary>Fuel a plant burns to give <paramref name="outputWatts"/>, watts of heat in the fuel (0 for hydro).</summary>
        public static long FuelWatts(FacilityType type, long outputWatts)
        {
            if (type == null || outputWatts <= 0 || type.Fuel == PlantFuel.None || type.Fuel == PlantFuel.Water || type.EfficiencyPermille <= 0)
            {
                return 0;
            }

            return outputWatts * 1000 / type.EfficiencyPermille;
        }

        /// <summary>CO₂ a plant gives off at <paramref name="outputWatts"/>, grams an hour.</summary>
        public static long Co2GramsPerHour(FacilityType type, long outputWatts) =>
            FuelWatts(type, outputWatts) * Co2GramsPerKwhFuel(type?.Fuel ?? PlantFuel.None) / 1000;

        /// <summary>
        /// The plant's place in the merit order: what a megawatt-hour from it
        /// costs in fuel and emission allowances, cents. Hydro at
        /// <see cref="HydroWaterValueCentsPerMwh"/>; 0 for anything not dispatched.
        /// </summary>
        public static long MeritCentsPerMwh(FacilityType type, RoadCostRules prices, bool piped = false)
        {
            if (!IsDispatched(type))
            {
                return 0;
            }

            if (type.Fuel == PlantFuel.Water)
            {
                return HydroWaterValueCentsPerMwh;
            }

            if (type.EfficiencyPermille <= 0)
            {
                return 0;
            }

            // A MWh of fuel: its price and its allowances (grams a kWh are kilograms a MWh).
            double perMwhFuel = FuelCentsPerKwh(type.Fuel, prices, piped) * 1000 + Co2GramsPerKwhFuel(type.Fuel) * (double)CarbonCentsPerTonne / 1000;
            return (long)Math.Round(perMwhFuel * 1000 / type.EfficiencyPermille);
        }

        /// <summary>
        /// A month of a plant's fuel at <paramref name="outputWatts"/>, cents:
        /// coal, uranium and wood chips bought in, and the emission allowances
        /// for its CO₂. A gas plant's gas comes through the city gate and is
        /// paid for there with the rest of the town's (<see cref="UtilityCosts.BoughtMonth"/>),
        /// so it pays only its allowances here.
        /// </summary>
        public static double MonthFuelCents(FacilityType type, long outputWatts, double hours, bool piped = false)
        {
            long fuel = FuelWatts(type, outputWatts);
            if (fuel <= 0)
            {
                return 0;
            }

            double kwh = fuel / 1000.0 * hours;
            double price = type.Fuel == PlantFuel.Gas ? 0 : FuelCentsPerKwh(type.Fuel, null, piped);
            return kwh * price + kwh * Co2GramsPerKwhFuel(type.Fuel) / 1_000_000.0 * CarbonCentsPerTonne;
        }

        /// <summary>The grid connections' place in the merit order: the ruleset's bulk electricity price, cents a MWh.</summary>
        public static long ImportMeritCentsPerMwh(RoadCostRules prices) => (prices ?? RoadCostRules.Current).BulkElectricityCentsPerKwh * 1000;

        /// <summary>
        /// The most a dispatched plant can give at this solve, watts: its
        /// rating (for large hydro, the share its reservoir gives), no more
        /// than its ramp allows above what it gave at the last solve, but a
        /// cold plant at least its minimum stable load. 0 without fuel.
        /// </summary>
        /// <param name="lastOutputW">What it gave at the last solve.</param>
        /// <param name="elapsedMs">Calendar time since the last solve.</param>
        /// <param name="waterPermille">Large hydro: <see cref="ReservoirWater"/> at its site; ignored for the others.</param>
        /// <param name="fuelShort">The gas did not reach it at the last solve.</param>
        public static long Available(FacilityType type, long lastOutputW, long elapsedMs, int waterPermille, bool fuelShort)
        {
            if (!IsDispatched(type) || type.Capacity <= 0 || (fuelShort && type.Fuel == PlantFuel.Gas))
            {
                return 0;
            }

            long rating = type.Fuel == PlantFuel.Water ? type.Capacity * Math.Clamp(waterPermille, 0, 1000) / 1000 : type.Capacity;
            if (rating <= 0)
            {
                return 0;
            }

            long minutes = Math.Max(1, elapsedMs / 60_000);
            long ramp = type.RampPermillePerMinute <= 0 ? rating : type.Capacity * type.RampPermillePerMinute / 1000 * minutes;
            long last = Math.Max(0, lastOutputW);
            long minimum = type.Capacity * Math.Clamp(type.MinLoadPermille, 0, 1000) / 1000;
            long up = Math.Max(last + ramp, minimum);
            return Math.Min(rating, up);
        }

        /// <summary>Fine particles at this output, grams an hour: the full-output rate scaled by load.</summary>
        public static float AirGrams(FacilityType type, float fullOutputGrams, long outputWatts)
        {
            if (type == null || type.Capacity <= 0 || fullOutputGrams <= 0f || outputWatts <= 0)
            {
                return 0f;
            }

            return fullOutputGrams * Math.Min(1f, outputWatts / (float)type.Capacity);
        }

        /// <summary>A plant for the noise model: a short line source at <see cref="NoiseHeightM"/>, heard as a point.</summary>
        public static NoiseLine NoiseOf(FacilityType type, float x, float baseY, float z)
        {
            const float length = 10f;
            float y = baseY + NoiseHeightM;
            float power = type != null && type.Id == "power.gas_peaker" ? PeakerSoundPowerDb : SoundPowerDb;
            return new NoiseLine(x - length / 2, y, z, x + length / 2, y, z, power - 10f * (float)Math.Log10(length));
        }
    }
}
