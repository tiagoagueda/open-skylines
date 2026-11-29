using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Transit
{
    /// <summary>The vehicles of one type in a fleet, summed up for the lines panel (issue #613).</summary>
    public sealed class FleetTypeSummary
    {
        public string TypeId;
        public int Owned;
        public int InService;
        public int Spare;
        public int Idle;

        /// <summary>In the workshop, or held at the depot to charge.</summary>
        public int Held;

        public long AgeDaysTotal;
        public long ConditionBpTotal;
        public long ValueCents;

        /// <summary>The oldest idle vehicle's fleet number (the one "sell an idle one" sells), 0 when none is idle.</summary>
        public int IdleToSell;

        /// <summary>The oldest vehicle's fleet number, whatever it is doing, 0 when none.</summary>
        public int Oldest;

        /// <summary>Those past their service life, by fleet number.</summary>
        public readonly List<int> PastLife = new List<int>();

        public double AverageAgeYears => Owned == 0 ? 0 : AgeDaysTotal / (double)Owned / 365.0;
        public int AverageConditionBp => Owned == 0 ? 0 : (int)(ConditionBpTotal / Owned);
    }

    /// <summary>A fleet by vehicle type: what the lines panel's fleet view shows and sells from.</summary>
    public static class FleetSummary
    {
        /// <summary>
        /// The vehicles <paramref name="counts"/> (by operator; null: all)
        /// summed by type, types in order of their ids. Among vehicles of the
        /// same age the lower fleet number counts as the older.
        /// </summary>
        public static List<FleetTypeSummary> ByType(IEnumerable<FleetVehicle> vehicles, long day, Func<string, bool> counts = null)
        {
            var byType = new SortedDictionary<string, FleetTypeSummary>(StringComparer.Ordinal);
            var oldestAge = new Dictionary<string, long>();
            var idleAge = new Dictionary<string, long>();
            foreach (FleetVehicle v in vehicles)
            {
                if (counts != null && !counts(v.OperatorId)) continue;
                if (!byType.TryGetValue(v.TypeId, out FleetTypeSummary s))
                {
                    byType[v.TypeId] = s = new FleetTypeSummary { TypeId = v.TypeId };
                }

                s.Owned++;
                long age = v.AgeDays(day);
                s.AgeDaysTotal += age;
                s.ConditionBpTotal += v.ConditionBp;
                s.ValueCents += FleetEconomics.ValueCents(v, day);
                if (FleetEconomics.IsPastLife(v, day)) s.PastLife.Add(v.Id);
                switch (v.State)
                {
                    case FleetVehicleState.InService:
                        s.InService++;
                        break;
                    case FleetVehicleState.Spare:
                        s.Spare++;
                        break;
                    case FleetVehicleState.Idle:
                        s.Idle++;
                        if (s.IdleToSell == 0 || age > idleAge[v.TypeId])
                        {
                            s.IdleToSell = v.Id;
                            idleAge[v.TypeId] = age;
                        }

                        break;
                    default:
                        s.Held++;
                        break;
                }

                if (s.Oldest == 0 || age > oldestAge[v.TypeId])
                {
                    s.Oldest = v.Id;
                    oldestAge[v.TypeId] = age;
                }
            }

            return new List<FleetTypeSummary>(byType.Values);
        }
    }
}
