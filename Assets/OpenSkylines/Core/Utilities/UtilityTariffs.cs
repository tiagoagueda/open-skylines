using System;
using System.Collections.Generic;
using OpenSkylines.Core.Roads;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>The networks a customer is billed for, one line each on the bill and on the budget.</summary>
    public enum UtilityBillLine : byte
    {
        Electricity,
        Water,
        /// <summary>Wastewater, charged on the water a building lets into a sewer.</summary>
        Sewage,
        Gas,
        Heating,
    }

    /// <summary>
    /// What a customer used at the last solve, as rates: watts of electricity,
    /// gas and district heat, millilitres a second of water and of water let
    /// into a sewer. A month of it is the rate for <see cref="UtilityCosts.HoursPerMonth"/>.
    /// </summary>
    public struct UtilityMeter
    {
        public long PowerW;

        /// <summary>The share of an electricity standing charge it pays, basis points: 10 000 for one connection to the grid.</summary>
        public int PowerStandingBp;

        public long WaterMlps;

        /// <summary>The part of <see cref="WaterMlps"/> that goes into a sewer that takes it.</summary>
        public long SewerMlps;

        public long GasW;
        public long HeatW;

        /// <summary>What a building used, all of it.</summary>
        public void Add(in UtilityMeter m)
        {
            PowerW += m.PowerW;
            PowerStandingBp += m.PowerStandingBp;
            WaterMlps += m.WaterMlps;
            SewerMlps += m.SewerMlps;
            GasW += m.GasW;
            HeatW += m.HeatW;
        }

        /// <summary>One of <paramref name="units"/> equal shares (a home of a block), rounded down.</summary>
        public readonly UtilityMeter Share(int units)
        {
            if (units <= 1) return this;
            return new UtilityMeter
            {
                PowerW = PowerW / units,
                PowerStandingBp = PowerStandingBp / units,
                WaterMlps = WaterMlps / units,
                SewerMlps = SewerMlps / units,
                GasW = GasW / units,
                HeatW = HeatW / units,
            };
        }
    }

    /// <summary>A month of one customer's utility bills, in euro cents, and which lines the municipality collects.</summary>
    public struct UtilityBill
    {
        public long ElectricityCents, WaterCents, SewageCents, GasCents, HeatingCents;

        /// <summary>A bit per <see cref="UtilityBillLine"/> the city collects; the others go to a concessionaire or the state's companies.</summary>
        public byte CityLines;

        public readonly long this[UtilityBillLine line] => line switch
        {
            UtilityBillLine.Electricity => ElectricityCents,
            UtilityBillLine.Water => WaterCents,
            UtilityBillLine.Sewage => SewageCents,
            UtilityBillLine.Gas => GasCents,
            _ => HeatingCents,
        };

        public readonly bool CityCollects(UtilityBillLine line) => (CityLines & (1 << (int)line)) != 0;

        public readonly long TotalCents => ElectricityCents + WaterCents + SewageCents + GasCents + HeatingCents;

        /// <summary>The part of the bill that is the municipality's revenue.</summary>
        public readonly long CityCents
        {
            get
            {
                long sum = 0;
                foreach (UtilityBillLine line in UtilityTariffs.Lines)
                {
                    if (CityCollects(line)) sum += this[line];
                }

                return sum;
            }
        }
    }

    /// <summary>
    /// Utility bills: households and firms pay for what they used at the last
    /// solve, a month at a time, at the ruleset's <c>road_costs.tariffs</c>
    /// (<see cref="RoadCostRules"/>): electricity a kWh plus a standing charge
    /// a month for each connection, water a m³, sewage a m³ of the water let
    /// into a sewer, gas and district heat a kWh. Whoever runs the network that
    /// reaches the customer is paid: the municipality when it runs that layer
    /// itself or with its neighbours (as for bulk supply, <see cref="UtilityCosts.CityBuys"/>),
    /// a concessionaire or the state's companies otherwise.
    /// </summary>
    public static class UtilityTariffs
    {
        public static readonly UtilityBillLine[] Lines =
        {
            UtilityBillLine.Electricity, UtilityBillLine.Water, UtilityBillLine.Sewage, UtilityBillLine.Gas, UtilityBillLine.Heating,
        };

        /// <summary>The budget line's id after "tariff:".</summary>
        public static string Id(UtilityBillLine line) => line switch
        {
            UtilityBillLine.Electricity => "electricity",
            UtilityBillLine.Water => "water",
            UtilityBillLine.Sewage => "sewage",
            UtilityBillLine.Gas => "gas",
            _ => "heating",
        };

        /// <summary>The layer that reaches customers, whose operator sends the bill.</summary>
        public static UtilityLayer LayerOf(UtilityBillLine line) => line switch
        {
            UtilityBillLine.Electricity => UtilityLayer.PowerLowVoltage,
            UtilityBillLine.Water => UtilityLayer.WaterDistribution,
            UtilityBillLine.Sewage => UtilityLayer.SewageCollection,
            UtilityBillLine.Gas => UtilityLayer.GasDistribution,
            _ => UtilityLayer.HeatingDistribution,
        };

        /// <summary>
        /// Whether the municipality collects a line: it owns the layer that reaches
        /// customers, alone or with its neighbours, and runs it without a concessionaire.
        /// </summary>
        public static bool CityCollects(UtilityBillLine line, UtilityRules rules, Func<UtilityLayer, UtilityOperator> operatorOf)
        {
            UtilityLayer layer = LayerOf(line);
            return rules != null && rules.Layer(layer).Owner != UtilityOwner.State &&
                (operatorOf?.Invoke(layer) ?? UtilityOperator.Direct) == UtilityOperator.Direct;
        }

        /// <summary>
        /// What one home uses, on average, from what the blocks of homes used
        /// (<paramref name="buildings"/>, each with its meter and number of
        /// homes): use shared equally, and each home connected to the grid one
        /// standing charge. Homes without a supply bring the average down. Zero
        /// when there are no homes (<paramref name="homes"/> is 0).
        /// </summary>
        public static UtilityMeter TypicalHome(IEnumerable<(UtilityMeter meter, int homes)> buildings, out long homes)
        {
            homes = 0;
            long power = 0, standing = 0, water = 0, sewer = 0, gas = 0, heat = 0;
            foreach ((UtilityMeter m, int units) in buildings)
            {
                int n = Math.Max(1, units);
                homes += n;
                power += m.PowerW;
                standing += (long)Math.Max(0, m.PowerStandingBp) * n;
                water += m.WaterMlps;
                sewer += m.SewerMlps;
                gas += m.GasW;
                heat += m.HeatW;
            }

            if (homes == 0) return default;
            return new UtilityMeter
            {
                PowerW = power / homes,
                PowerStandingBp = (int)(standing / homes),
                WaterMlps = water / homes,
                SewerMlps = sewer / homes,
                GasW = gas / homes,
                HeatW = heat / homes,
            };
        }

        /// <summary>A month of <paramref name="meter"/> at <paramref name="tariffs"/>, with the lines the city collects.</summary>
        public static UtilityBill Bill(in UtilityMeter meter, RoadCostRules tariffs, UtilityRules rules, Func<UtilityLayer, UtilityOperator> operatorOf)
        {
            static double Kwh(long watts) => Math.Max(0, watts) / 1000.0 * UtilityCosts.HoursPerMonth;
            static double M3(long mlps) => Math.Max(0, mlps) / 1_000_000.0 * 3600.0 * UtilityCosts.HoursPerMonth;

            var bill = new UtilityBill
            {
                ElectricityCents = (long)Math.Round(Kwh(meter.PowerW) * tariffs.TariffElectricityCentsPerKwh) +
                    Math.Max(0, meter.PowerStandingBp) * tariffs.TariffElectricityStandingCents / RoadCostRules.BasisPoints,
                WaterCents = (long)Math.Round(M3(meter.WaterMlps) * tariffs.TariffWaterCentsPerM3),
                SewageCents = (long)Math.Round(M3(meter.SewerMlps) * tariffs.TariffSewageCentsPerM3),
                GasCents = (long)Math.Round(Kwh(meter.GasW) * tariffs.TariffGasCentsPerKwh),
                HeatingCents = (long)Math.Round(Kwh(meter.HeatW) * tariffs.TariffHeatingCentsPerKwh),
            };

            foreach (UtilityBillLine line in Lines)
            {
                if (CityCollects(line, rules, operatorOf)) bill.CityLines |= (byte)(1 << (int)line);
            }

            return bill;
        }
    }
}
