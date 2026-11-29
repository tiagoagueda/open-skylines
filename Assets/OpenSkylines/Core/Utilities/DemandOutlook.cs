using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>What an <see cref="DemandOutlook"/>'s growth was measured from.</summary>
    public enum OutlookBasis : byte
    {
        /// <summary>Too little history: demand is shown as it is now.</summary>
        None,

        /// <summary>The utility's own demand, the last twelve months against the twelve before.</summary>
        Demand,

        /// <summary>The city's residents, over up to the last twelve months, as a yearly rate.</summary>
        Residents,
    }

    /// <summary>
    /// A utility's demand against its capacity over the coming years (issue
    /// #746, docs/design/NETWORKS.md): today's peak demand grown at the rate of
    /// the recent past, beside today's capacity. A straight carry-forward, not
    /// a forecast of what the player will build. Pure.
    /// </summary>
    public sealed class DemandOutlook
    {
        /// <summary>Years looked ahead.</summary>
        public const int Years = 10;

        /// <summary>The fastest fall and growth a year carried forward, thousandths.</summary>
        public const int MinGrowthPermille = -100, MaxGrowthPermille = 250;

        /// <summary>Months of residents needed before their growth is carried forward.</summary>
        public const int MinResidentMonths = 3;

        public int GrowthPermille;
        public OutlookBasis Basis;

        /// <summary>Expected peak demand now (index 0) and in each of the next <see cref="Years"/> years.</summary>
        public readonly double[] Demand = new double[Years + 1];

        /// <summary>Today's capacity, in the same unit.</summary>
        public long Capacity;

        /// <summary>The first year (0: now) in which demand is over today's capacity, or -1 when it is not within the years shown.</summary>
        public int ShortfallYear
        {
            get
            {
                for (int y = 0; y < Demand.Length; y++)
                {
                    if (Demand[y] > Capacity) return y;
                }

                return -1;
            }
        }

        /// <param name="history">The utilities' closed months, oldest first.</param>
        /// <param name="kind">The index in <see cref="UtilitySample"/>.</param>
        /// <param name="demandNow">The demand at the last solve.</param>
        /// <param name="capacityNow">The capacity at the last solve.</param>
        /// <param name="residents">Residents at the end of each month and now, oldest first; may be null.</param>
        public static DemandOutlook Of(IReadOnlyList<UtilityMonth> history, int kind, long demandNow, long capacityNow, IReadOnlyList<int> residents)
        {
            var outlook = new DemandOutlook { Capacity = Math.Max(0, capacityNow) };

            // The highest of the last year: demand swings with the hour and the season.
            long peak = Math.Max(0, demandNow);
            int count = history?.Count ?? 0;
            for (int i = Math.Max(0, count - 12); i < count; i++)
            {
                peak = Math.Max(peak, history[i].PeakOf(kind));
            }

            if (count >= 24 && Sum(history, kind, count - 24) > 0)
            {
                outlook.Basis = OutlookBasis.Demand;
                outlook.GrowthPermille = Clamp((Sum(history, kind, count - 12) / (double)Sum(history, kind, count - 24) - 1.0) * 1000.0);
            }
            else if (residents != null && residents.Count > MinResidentMonths)
            {
                int months = Math.Min(12, residents.Count - 1);
                int then = residents[residents.Count - 1 - months], now = residents[residents.Count - 1];
                if (then > 0 && now > 0)
                {
                    outlook.Basis = OutlookBasis.Residents;
                    outlook.GrowthPermille = Clamp((Math.Pow(now / (double)then, 12.0 / months) - 1.0) * 1000.0);
                }
            }

            for (int y = 0; y <= Years; y++)
            {
                outlook.Demand[y] = peak * Math.Pow(1.0 + outlook.GrowthPermille / 1000.0, y);
            }

            return outlook;
        }

        static long Sum(IReadOnlyList<UtilityMonth> history, int kind, int from)
        {
            long sum = 0;
            for (int i = from; i < from + 12; i++) sum += history[i].Demand?[kind] ?? 0;
            return sum;
        }

        static int Clamp(double permille) => (int)Math.Round(Math.Max(MinGrowthPermille, Math.Min(MaxGrowthPermille, permille)));
    }
}
