using System;
using System.Collections.Generic;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Roads;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>What a facility did at the last solve, for its running costs.</summary>
    public struct FacilityRun
    {
        public FacilityType Type;

        /// <summary>Electricity it draws (pumps, treatment, desalination), watts.</summary>
        public long PowerDrawW;

        /// <summary>What it gives out: watts of power or heat, millilitres per second of water.</summary>
        public long Output;

        /// <summary>What it cost to build when that is not its type's cost (a drawn solar plant's panels, issue #42), cents; 0 for the type's.</summary>
        public long BuiltCents;

        /// <summary>The most it could have given at the last solve (after sun, river flow and power): what it could still sell to a neighbour is this less <see cref="Output"/> (issue #245).</summary>
        public long Available;

        /// <summary>An oil-fired plant fed through a pipeline from a tank farm (issue #428), not by road: its fuel at the pipeline price.</summary>
        public bool FuelPiped;
    }

    /// <summary>A month of the utilities the municipality pays for, in euro cents.</summary>
    public struct UtilityMonthlyCosts
    {
        /// <summary>Upkeep of lines and facilities: a share of what they cost to build.</summary>
        public long UpkeepCents;

        /// <summary>The people who run the works.</summary>
        public long StaffCents;

        /// <summary>Electricity for pumping, treatment and desalination.</summary>
        public long EnergyCents;

        /// <summary>Fuel for heating plants.</summary>
        public long FuelCents;

        /// <summary>Bulk supply bought through outside connections: electricity, water and gas.</summary>
        public long PowerBoughtCents, WaterBoughtCents, GasBoughtCents;

        /// <summary>How much was bought, a month: kWh of electricity, m³ of water, kWh of gas.</summary>
        public long PowerBoughtKwh, WaterBoughtM3, GasBoughtKwh;

        /// <summary>Lines and facilities paid for, and those other levels or a concessionaire pay for.</summary>
        public int Paid, NotPaid;

        /// <summary>Of the upkeep and running above, the city's share of regional bodies' networks (issue #578; within the other figures, not on top).</summary>
        public long RegionalCents;

        public readonly long RunningCents => StaffCents + EnergyCents + FuelCents;
        public readonly long BoughtCents => PowerBoughtCents + WaterBoughtCents + GasBoughtCents;
        public readonly long TotalCents => UpkeepCents + RunningCents + BoughtCents;
    }

    /// <summary>
    /// What the utility networks cost the municipality to keep and to run,
    /// a month at a time. The city pays for what it owns and runs itself: the
    /// layers the ruleset gives the municipality, run directly (a
    /// concessionaire pays its own way and pays the city rent instead), and
    /// what it builds on a layer another level owns where it may (municipal
    /// solar, a town well). Lines and facilities of state or regional
    /// networks, and the outside connections where those reach the map, cost
    /// it nothing to keep. What comes in through a connection is bought by
    /// whoever runs the network it feeds: the city pays for the electricity,
    /// water and gas its own networks take (<see cref="CityBuys"/>).
    /// <list type="bullet">
    /// <item>Upkeep, a year: drawn lines the ruleset's <c>road_costs.upkeep.utilities</c> share of their
    /// building cost (1 %, as for mains under roads); facilities a share by role (<see cref="UpkeepBp"/>).</item>
    /// <item>Staff: people on the works (<see cref="Staff"/>) at <see cref="StaffCentsPerYear"/> each.</item>
    /// <item>Energy: what pumps, treatment and desalination draw, at <see cref="ElectricityCentsPerKwh"/>.</item>
    /// <item>Fuel: heat from biomass plants, through their efficiency; a gas boiler plant's CO2 allowances (its gas
    /// comes through the city gate, issue #251); a dispatched power
    /// plant's coal, uranium or chips and its CO2 allowances (<see cref="PowerPlants.MonthFuelCents"/>). A waste-to-energy
    /// plant burns the city's waste, which costs it nothing more, and a waste heat exchanger
    /// (<see cref="WasteHeat"/>) passes on heat that would be thrown away, for nothing.</item>
    /// <item>Bulk supply: what came in through the connections at the last solve, a kWh of electricity, a m³
    /// of water and a kWh of gas, at the ruleset's <c>road_costs.bulk_supply</c> prices.</item>
    /// </list>
    /// </summary>
    public static class UtilityCosts
    {
        /// <summary>Hours in an average month.</summary>
        public const double HoursPerMonth = 730.0;

        /// <summary>A worker on the utilities, with overheads, a year.</summary>
        public const long StaffCentsPerYear = 4_500_000;

        /// <summary>Electricity bought by the utilities, a kWh.</summary>
        public const long ElectricityCentsPerKwh = 15;

        /// <summary>Natural gas for heating plants, a kWh of fuel: their place in the merit order (the gas itself is bought at the city gate, issue #251).</summary>
        public const long GasCentsPerKwh = 6;

        /// <summary>Wood chips for biomass plants, a kWh of fuel.</summary>
        public const long BiomassCentsPerKwh = 3;

        /// <summary>Heat out for fuel in: gas boilers and biomass plants.</summary>
        public const double GasBoilerEfficiency = 0.92;
        public const double BiomassEfficiency = 0.85;

        /// <summary>A facility's yearly upkeep, basis points of its building cost.</summary>
        public static int UpkeepBp(FacilityType f) => f.Role switch
        {
            FacilityRole.Producer => 300,
            FacilityRole.Treatment => 300,
            FacilityRole.WaterTreatment => 300,
            FacilityRole.Pump => 250,
            FacilityRole.Transmitter => 300,
            FacilityRole.Transformer => 150,
            FacilityRole.Reservoir => 100,
            FacilityRole.Basin => 100,
            FacilityRole.Outfall => 100,
            _ => 0,
        };

        /// <summary>People who run a facility, full-time equivalents (a share for those that are only visited).</summary>
        public static double Staff(FacilityType f) => f.Id switch
        {
            "power.waste_to_energy" => 25,
            "power.solar" or SolarFarm.FacilityTypeId => 1,
            "power.small_hydro" => 2,
            "power.gas_ccgt" => 25,                    // dispatched plants (issue #247)
            "power.gas_peaker" => 3,
            "power.coal" => 60,
            "power.nuclear" => 90,
            "power.biomass" => 20,
            "power.oil" => 25,                         // fed by pipeline or road tanker (issue #428)
            Regasification.TypeId => 30,               // an LNG terminal's regasification and send-out (issue #428)
            "power.large_hydro" => 6,
            PowerStorage.BatteryTypeId => 0.5,         // storage (issue #248): a battery is run remotely and visited
            PowerStorage.PumpedTypeId => 6,
            "power.wind_turbine" => 0.05,              // a visiting technician's share (issue #43)
            "power.wind_turbine_offshore" => 0.15,     // by boat, more often
            "power.wind_substation" or "power.wind_substation_mv" => 1,
            "water.river_works" => 8,
            "water.treatment_works" => 7,
            "water.river_intake" or "water.lake_intake" or "water.reservoir_intake" => 0.5,
            "water.desalination" => 10,
            "water.well" => 0.2,
            "water.wellfield" => 0.5,
            "sewage.treatment_small" => 5,
            "sewage.treatment_large" => 15,
            "heat.boiler_plant" => 6,
            "heat.biomass_plant" => 5,
            WasteHeat.ExchangerTypeId => 0.5,       // visited, like a pumping station (issue #250)
            "fibre.exchange" or "copper.exchange" => 2,
            "gas.city_gate" => 1,
            GasPressure.RegulatorTypeId => 0.1,      // a kiosk visited for its checks (issue #254)
            GasWells.TypeId => 1,                    // a wellhead and its processing, run remotely and visited (issue #256)
            _ => f.Role switch
            {
                FacilityRole.Pump => 0.3,
                FacilityRole.Reservoir or FacilityRole.Basin => 0.2,
                FacilityRole.Transmitter => 0.1,
                _ => 0,
            },
        };

        /// <summary>
        /// Whether the municipality pays for what stands on a layer: it owns
        /// the layer and runs it itself, or another level owns it but the city
        /// may build its own there. Never for outside connections or stand-ins.
        /// </summary>
        public static bool CityPays(UtilityLayer layer, FacilityRole role, UtilityRules rules, Func<UtilityLayer, UtilityOperator> operatorOf)
        {
            if (role == FacilityRole.OutsideConnection || role == FacilityRole.Consumer)
            {
                return false;
            }

            UtilityLayerRule rule = rules.Layer(layer);
            if (rule.Owner == UtilityOwner.Municipal)
            {
                return (operatorOf?.Invoke(layer) ?? UtilityOperator.Direct) == UtilityOperator.Direct;
            }

            return rule.MunicipalMayBuild && role != FacilityRole.Transformer;
        }

        /// <summary>
        /// The layer an outside connection's supply goes into: a 60 kV grid
        /// connection feeds the high-voltage lines, a city gate the gas mains;
        /// the others feed the layer they stand on (a 15 kV feeder, a bulk
        /// water main).
        /// </summary>
        public static UtilityLayer SupplyLayer(FacilityType f) => f.Layer switch
        {
            UtilityLayer.PowerTransmission => UtilityLayer.PowerHighVoltage,
            UtilityLayer.GasTransmission => UtilityLayer.GasDistribution,
            _ => f.Layer,
        };

        /// <summary>
        /// Whether the municipality buys what comes in through an outside
        /// connection: electricity, water or gas, into a layer it runs itself,
        /// alone or with its neighbours (an intermunicipal company). A
        /// concessionaire, or the state when the layer is the state's, buys
        /// its own.
        /// </summary>
        public static bool CityBuys(FacilityType f, UtilityRules rules, Func<UtilityLayer, UtilityOperator> operatorOf)
        {
            if (f == null || f.Role != FacilityRole.OutsideConnection ||
                (f.Kind != UtilityKind.Power && f.Kind != UtilityKind.Water && f.Kind != UtilityKind.Gas))
            {
                return false;
            }

            UtilityLayer layer = SupplyLayer(f);
            return rules.Layer(layer).Owner != UtilityOwner.State &&
                (operatorOf?.Invoke(layer) ?? UtilityOperator.Direct) == UtilityOperator.Direct;
        }

        /// <summary>
        /// A month of what came in through an outside connection at the rate
        /// of the last solve, at <paramref name="prices"/>: watts of
        /// electricity or gas as kWh, millilitres a second of water as m³.
        /// </summary>
        public static UtilityMonthlyCosts BoughtMonth(in FacilityRun run, RoadCostRules prices)
        {
            var m = new UtilityMonthlyCosts();
            double rate = Math.Max(0, run.Output);
            switch (run.Type?.Kind)
            {
                case UtilityKind.Power:
                    double power = rate / 1000.0 * HoursPerMonth;
                    m.PowerBoughtKwh = (long)Math.Round(power);
                    m.PowerBoughtCents = (long)Math.Round(power * prices.BulkElectricityCentsPerKwh);
                    break;
                case UtilityKind.Water:
                    double water = rate / 1_000_000.0 * 3600.0 * HoursPerMonth;
                    m.WaterBoughtM3 = (long)Math.Round(water);
                    m.WaterBoughtCents = (long)Math.Round(water * prices.BulkWaterCentsPerM3);
                    break;
                case UtilityKind.Gas:
                    double gas = rate / 1000.0 * HoursPerMonth;
                    m.GasBoughtKwh = (long)Math.Round(gas);
                    m.GasBoughtCents = (long)Math.Round(gas * prices.BulkGasCentsPerKwh);
                    break;
            }

            return m;
        }

        /// <summary>A line's upkeep a month, cents.</summary>
        public static long LineUpkeepCents(LineType line, double metres, RoadCostRules roadRules) =>
            (long)Math.Round(line.CostCentsPerKm * metres / 1000.0 * roadRules.UtilitiesUpkeepBp / RoadCostRules.BasisPoints / 12.0);

        /// <summary>A facility's month: upkeep, staff, energy and fuel, cents.</summary>
        public static UtilityMonthlyCosts FacilityMonth(in FacilityRun run)
        {
            FacilityType f = run.Type;
            double kwh(long watts) => Math.Max(0, watts) / 1000.0 * HoursPerMonth;
            double fuel = f.Id switch
            {
                // A boiler plant's gas comes through the city gate like a gas plant's (issue #251): only its allowances here.
                _ when DistrictHeating.BurnsNetworkGas(f) => PowerPlants.MonthFuelCents(f, run.Output, HoursPerMonth),
                "heat.biomass_plant" => kwh(run.Output) / BiomassEfficiency * BiomassCentsPerKwh,
                // Dispatched power plants (issue #247): coal, uranium and chips bought in, and the allowances for their CO2;
                // a gas plant's gas comes through the city gate and is bought there with the town's.
                _ when PowerPlants.IsDispatched(f) => PowerPlants.MonthFuelCents(f, run.Output, HoursPerMonth, run.FuelPiped),
                // An LNG regasification terminal (issue #428): the cargoes it sends out, at the LNG price.
                _ when Regasification.IsTerminal(f) => kwh(run.Output) * Regasification.LngCentsPerKwh(null),
                _ => 0,
            };

            return new UtilityMonthlyCosts
            {
                UpkeepCents = (long)Math.Round((run.BuiltCents > 0 ? run.BuiltCents : f.CostCents) * (double)UpkeepBp(f) / 10_000.0 / 12.0),
                StaffCents = (long)Math.Round(Staff(f) * StaffCentsPerYear / 12.0),
                EnergyCents = (long)Math.Round(kwh(run.PowerDrawW) * ElectricityCentsPerKwh),
                FuelCents = (long)Math.Round(fuel),
            };
        }

        /// <summary>
        /// The month the municipality pays for everything drawn and placed:
        /// <paramref name="lines"/> as (type, metres), <paramref name="facilities"/>
        /// as they ran at the last solve.
        /// </summary>
        public static UtilityMonthlyCosts Month(IEnumerable<(LineType type, double metres)> lines, IEnumerable<FacilityRun> facilities,
            UtilityRules rules, RoadCostRules roadRules, Func<UtilityLayer, UtilityOperator> operatorOf)
        {
            var total = new UtilityMonthlyCosts();
            foreach ((LineType type, double metres) in lines)
            {
                if (type == null) continue;
                if (!CityPays(type.Layer, FacilityRole.Producer, rules, operatorOf) || !OwnsLine(type.Layer, rules))
                {
                    // A regional body's line: the city pays the ruleset's share of its upkeep (issue #578).
                    if (SharesRegional(type.Layer, rules))
                    {
                        long share = Share(LineUpkeepCents(type, metres, roadRules), rules.RegionalCostShareBp);
                        total.UpkeepCents += share;
                        total.RegionalCents += share;
                    }

                    total.NotPaid++;
                    continue;
                }

                total.UpkeepCents += LineUpkeepCents(type, metres, roadRules);
                total.Paid++;
            }

            foreach (FacilityRun run in facilities)
            {
                if (run.Type == null) continue;
                if (CityBuys(run.Type, rules, operatorOf))
                {
                    UtilityMonthlyCosts b = BoughtMonth(run, roadRules);
                    total.PowerBoughtCents += b.PowerBoughtCents;
                    total.WaterBoughtCents += b.WaterBoughtCents;
                    total.GasBoughtCents += b.GasBoughtCents;
                    total.PowerBoughtKwh += b.PowerBoughtKwh;
                    total.WaterBoughtM3 += b.WaterBoughtM3;
                    total.GasBoughtKwh += b.GasBoughtKwh;
                }

                if (!CityPays(run.Type.Layer, run.Type.Role, rules, operatorOf))
                {
                    // A regional body's works (not its outside connections, which sell by the unit): the ruleset's share.
                    if (run.Type.Role != FacilityRole.OutsideConnection && run.Type.Role != FacilityRole.Consumer && SharesRegional(run.Type.Layer, rules))
                    {
                        UtilityMonthlyCosts r = FacilityMonth(run);
                        total.UpkeepCents += Share(r.UpkeepCents, rules.RegionalCostShareBp);
                        total.StaffCents += Share(r.StaffCents, rules.RegionalCostShareBp);
                        total.EnergyCents += Share(r.EnergyCents, rules.RegionalCostShareBp);
                        total.FuelCents += Share(r.FuelCents, rules.RegionalCostShareBp);
                        total.RegionalCents += Share(r.UpkeepCents, rules.RegionalCostShareBp) + Share(r.StaffCents, rules.RegionalCostShareBp)
                            + Share(r.EnergyCents, rules.RegionalCostShareBp) + Share(r.FuelCents, rules.RegionalCostShareBp);
                    }

                    if (run.Type.Role != FacilityRole.Consumer) total.NotPaid++;
                    continue;
                }

                UtilityMonthlyCosts m = FacilityMonth(run);
                total.UpkeepCents += m.UpkeepCents;
                total.StaffCents += m.StaffCents;
                total.EnergyCents += m.EnergyCents;
                total.FuelCents += m.FuelCents;
                total.Paid++;
            }

            return total;
        }

        /// <summary>Whether the city pays a share of what stands on a layer: a regional body owns it and the ruleset gives the city a share.</summary>
        static bool SharesRegional(UtilityLayer layer, UtilityRules rules) =>
            rules.RegionalCostShareBp > 0 && rules.Layer(layer).Owner == UtilityOwner.Regional;

        static long Share(long cents, int bp) => (long)Math.Round(cents * (double)Math.Min(10_000, bp) / 10_000.0);

        /// <summary>Lines are the layer owner's: the city may build its own plant on another's layer, not its lines.</summary>
        static bool OwnsLine(UtilityLayer layer, UtilityRules rules) => rules.Layer(layer).Owner == UtilityOwner.Municipal;
    }
}
