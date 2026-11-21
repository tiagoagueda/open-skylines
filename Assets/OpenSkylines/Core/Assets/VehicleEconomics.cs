using System;

namespace OpenSkylines.Core.Assets
{
    /// <summary>
    /// What a vehicle is worth, costs to keep, wears and draws as it ages and
    /// runs, from its <see cref="VehicleSpec"/>. Integer arithmetic only (cents,
    /// metres, days, basis points where 10 000 = 100 %), so every machine gets
    /// the same answer and the simulation stays deterministic. Failures are
    /// given as odds; the caller rolls them with the simulation's seeded RNG.
    /// </summary>
    public static class VehicleEconomics
    {
        public const int FullBp = 10_000;
        public const int DaysPerYear = 365;

        /// <summary>Wear runs this many times faster while maintenance is not paid or the depot is out of reach.</summary>
        public const int NeglectWearFactor = 3;

        /// <summary>A vehicle in condition 0 fails this share as often apart as a new one (2 500 bp: four times as often).</summary>
        public const int WornReliabilityBp = 2_500;

        /// <summary>Value in cents after <paramref name="ageDays"/> days, following the vehicle's depreciation curve, never below its residual value.</summary>
        public static long ValueCents(VehicleSpec s, long ageDays)
        {
            long price = s.PriceCents;
            long residual = price * Clamp(s.ResidualBp, 0, FullBp) / FullBp;
            if (ageDays <= 0)
            {
                return price;
            }

            if (s.Depreciation == DepreciationCurve.DecliningBalance)
            {
                long keep = FullBp - Clamp(s.DepreciationBpPerYear, 0, FullBp);
                long value = price;
                long years = ageDays / DaysPerYear;
                for (long y = 0; y < years && value > residual; y++)
                {
                    value = value * keep / FullBp;
                }

                long next = value * keep / FullBp;
                value -= (value - next) * (ageDays % DaysPerYear) / DaysPerYear;
                return Math.Max(residual, value);
            }

            long life = s.LifeDays;
            if (life <= 0)
            {
                return price;
            }

            return price - (price - residual) * Math.Min(ageDays, life) / life;
        }

        /// <summary>Maintenance in cents for a period of <paramref name="days"/> in which it ran <paramref name="metres"/>, at its age: the per-year and per-km costs, growing with age.</summary>
        public static long MaintenanceCents(VehicleSpec s, long ageDays, long days, long metres)
        {
            long baseCost = s.MaintenanceCentsPerYear * days / DaysPerYear + s.MaintenanceCentsPerKm * metres / 1000;
            long growthBp = (long)s.MaintenanceGrowthBpPerYear * Math.Max(0, ageDays) / DaysPerYear;
            return baseCost * (FullBp + growthBp) / FullBp;
        }

        /// <summary>Condition lost (basis points of 10 000) over <paramref name="days"/> and <paramref name="metres"/>; <see cref="NeglectWearFactor"/> times more when not maintained.</summary>
        public static long WearBp(VehicleSpec s, long days, long metres, bool maintained)
        {
            long wear = (long)s.WearBpPerYear * days / DaysPerYear + (long)s.WearBpPer100kKm * metres / 100_000_000;
            return maintained ? wear : wear * NeglectWearFactor;
        }

        /// <summary>Condition (10 000 = new) after wear, never below 0.</summary>
        public static int ConditionAfter(int conditionBp, long wearBp) => (int)Math.Max(0, Math.Min(FullBp, conditionBp - wearBp));

        /// <summary>Mean metres between failures in this condition: the new figure at full condition, a quarter of it when worn out.</summary>
        public static long MdbfMetres(VehicleSpec s, int conditionBp)
        {
            long factor = WornReliabilityBp + (long)(FullBp - WornReliabilityBp) * Clamp(conditionBp, 0, FullBp) / FullBp;
            return s.MdbfMetres * factor / FullBp;
        }

        /// <summary>Chance, in parts per million, that it fails over the next <paramref name="metres"/>; roll against the simulation's seeded RNG.</summary>
        public static long FailureChancePpm(VehicleSpec s, int conditionBp, long metres)
        {
            long mdbf = MdbfMetres(s, conditionBp);
            if (mdbf <= 0 || metres <= 0)
            {
                return mdbf <= 0 && metres > 0 ? 1_000_000 : 0;
            }

            return Math.Min(1_000_000, metres * 1_000_000 / mdbf);
        }

        /// <summary>Whether it has reached the end of its service life, by age or by distance, whichever comes first.</summary>
        public static bool IsPastLife(VehicleSpec s, long ageDays, long metres) =>
            (s.LifeDays > 0 && ageDays >= s.LifeDays) || (s.LifeMetres > 0 && metres >= s.LifeMetres);

        /// <summary>
        /// Energy drawn over <paramref name="metres"/>, in thousandths of each
        /// source's unit (millilitres, grams, watt-hours). For a dual-mode
        /// vehicle <paramref name="onSecondaryMetres"/> of the distance ran on
        /// the secondary source (off the wires); series and parallel hybrids
        /// draw both all the way.
        /// </summary>
        public static (long primaryMilli, long secondaryMilli) Energy(VehicleSpec s, long metres, long onSecondaryMetres = 0)
        {
            if (s.Powertrain == PowertrainKind.DualMode)
            {
                long second = Math.Max(0, Math.Min(metres, onSecondaryMetres));
                return (s.PrimaryMilliPerKm * (metres - second) / 1000, s.SecondaryMilliPerKm * second / 1000);
            }

            long secondary = s.Secondary == EnergySource.None ? 0 : s.SecondaryMilliPerKm * metres / 1000;
            return (s.PrimaryMilliPerKm * metres / 1000, secondary);
        }

        /// <summary>Seconds a stop takes for this many people boarding and alighting, spread over the doors (at least one).</summary>
        public static long DwellSeconds(VehicleSpec s, int boarding, int alighting)
        {
            int doors = Math.Max(1, s.Doors);
            long perPersonMs = (long)Math.Round(s.BoardingSeconds * 1000, MidpointRounding.AwayFromZero);
            long busiestDoor = (Math.Max(0, boarding) + Math.Max(0, alighting) + doors - 1) / doors;
            return (busiestDoor * perPersonMs + 999) / 1000;
        }

        static long Clamp(long v, long lo, long hi) => Math.Max(lo, Math.Min(hi, v));
    }
}
