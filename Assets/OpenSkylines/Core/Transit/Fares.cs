using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Transit
{
    /// <summary>How a single ticket is priced.</summary>
    public enum FareKind : byte
    {
        /// <summary>One price for any journey (most European cities).</summary>
        Flat,
        /// <summary>A base price and a price per kilometre ridden (coaches, regional rail).</summary>
        Distance,
        /// <summary>Nobody pays (Tallinn, Luxembourg, Dunkirk, Cascais).</summary>
        Free,
    }

    /// <summary>Who travels for less.</summary>
    public enum FareGroup : byte
    {
        Adult,
        Child,
        Student,
        Senior,
    }

    /// <summary>
    /// Ticket prices and concessions, from the ruleset's <c>transit.fares</c>
    /// table, the same for every mode unless the ruleset gives a mode its own.
    /// Discounts are in basis points off the price (5 000 = half price,
    /// 10 000 = free).
    /// </summary>
    public sealed class FareRules
    {
        public FareKind Kind = FareKind.Flat;

        /// <summary>A single ticket, or the base of a distance fare, cents.</summary>
        public long SingleCents = 180;

        /// <summary>Distance fares: cents per kilometre ridden.</summary>
        public long PerKmCents;

        /// <summary>Most a single may cost, cents (0: no cap).</summary>
        public long MaxSingleCents;

        /// <summary>Whether one ticket covers changes within <see cref="TransferMinutes"/> (an integrated fare); else every line is a new ticket.</summary>
        public bool Integrated = true;
        public int TransferMinutes = 60;

        /// <summary>A month of unlimited travel, cents; 0 when there is no pass.</summary>
        public long MonthlyPassCents = 4_000;

        /// <summary>Age up to which children travel at <see cref="ChildDiscountBp"/>, and from which seniors do.</summary>
        public int ChildMaxAge = 12;
        public int SeniorMinAge = 65;

        public int ChildDiscountBp = 10_000;
        public int StudentDiscountBp = 2_500;
        public int SeniorDiscountBp = 5_000;

        /// <summary>Fare zones (see <see cref="FareZones"/>), or null for one zone; set by the player's <see cref="FarePolicy"/>.</summary>
        public FareZones Zones;

        /// <summary>What each zone a ticket covers beyond the first adds, cents.</summary>
        public long PerZoneCents;

        /// <summary>Trips a commuter makes in a month (22 working days there and back): what spreads a pass over single trips.</summary>
        public const int CommuteTripsPerMonth = 44;

        /// <summary>A copy to change (the zones copied too).</summary>
        public FareRules Clone()
        {
            var c = (FareRules)MemberwiseClone();
            c.Zones = Zones?.Clone();
            return c;
        }

        public int DiscountBp(FareGroup group) => group switch
        {
            FareGroup.Child => ChildDiscountBp,
            FareGroup.Student => StudentDiscountBp,
            FareGroup.Senior => SeniorDiscountBp,
            _ => 0,
        };

        public FareGroup GroupOf(int age, bool student)
        {
            if (age <= ChildMaxAge) return FareGroup.Child;
            if (age >= SeniorMinAge) return FareGroup.Senior;
            return student ? FareGroup.Student : FareGroup.Adult;
        }

        /// <summary>A single ticket for one ride (or one integrated journey) of so many metres, before discounts.</summary>
        public long SingleFor(float metres)
        {
            if (Kind == FareKind.Free)
            {
                return 0;
            }

            long cents = SingleCents + (Kind == FareKind.Distance ? (long)Math.Round(PerKmCents * metres / 1000.0) : 0);
            return MaxSingleCents > 0 ? Math.Min(cents, MaxSingleCents) : cents;
        }

        /// <summary>
        /// What a person pays for a journey, cents: one ticket for the whole
        /// journey with an integrated fare (when it fits the transfer window),
        /// else one per leg; less their discount. Commuters with a pass pay
        /// a 44th of it a trip when that is cheaper than singles. With
        /// <see cref="Zones"/> and the <paramref name="graph"/> the stops are
        /// on, each ticket costs <see cref="PerZoneCents"/> more for every
        /// zone it covers beyond the first (the pass covers them all).
        /// </summary>
        public long FareFor(Journey journey, FareGroup group, bool commute, TransitGraph graph = null)
        {
            if (journey == null || journey.Legs.Count == 0 || Kind == FareKind.Free)
            {
                return 0;
            }

            long full;
            bool oneTicket = Integrated && journey.TotalSeconds <= TransferMinutes * 60f;
            bool zoned = Zones != null && graph != null && PerZoneCents > 0;
            if (oneTicket)
            {
                full = SingleFor(journey.InVehicleMetres);
                if (zoned)
                {
                    var stops = new List<long>(journey.BoardStops);
                    stops.AddRange(journey.AlightStops);
                    full += PerZoneCents * (Zones.ZonesCovered(graph, stops) - 1);
                }
            }
            else
            {
                // Without per-leg distances, distance fares split the metres evenly.
                full = SingleFor(journey.InVehicleMetres / journey.Legs.Count) * journey.Legs.Count;
                if (zoned)
                {
                    int legs = Math.Min(journey.BoardStops.Count, journey.AlightStops.Count);
                    for (int i = 0; i < legs; i++)
                    {
                        full += PerZoneCents * (Zones.ZonesCovered(graph, new[] { journey.BoardStops[i], journey.AlightStops[i] }) - 1);
                    }
                }
            }

            if (commute && MonthlyPassCents > 0)
            {
                full = Math.Min(full, MonthlyPassCents / CommuteTripsPerMonth);
            }

            return full * (10_000 - Math.Min(10_000, DiscountBp(group))) / 10_000;
        }
    }

    /// <summary>Who runs a line and on what terms.</summary>
    public enum OperatorKind : byte
    {
        /// <summary>The municipality's own company (Carris, STCP, BVG...): it keeps the fares and pays every cost.</summary>
        Municipal,

        /// <summary>
        /// A private company running the line under contract after a tender.
        /// Gross cost: the municipality keeps the fares and pays the operator
        /// a price per vehicle-kilometre. Net cost: the operator keeps the
        /// fares and gets a smaller subsidy per vehicle-kilometre.
        /// </summary>
        Concession,

        /// <summary>A regional authority or the state (metropolitan or national railways): the municipality neither pays nor earns.</summary>
        Authority,
    }

    public enum ConcessionContract : byte
    {
        GrossCost,
        NetCost,
    }

    /// <summary>A transit operator: the municipality's company, a concessionaire or an authority.</summary>
    public sealed class TransitOperator
    {
        public const string MunicipalId = "municipal";

        public string Id;

        /// <summary>English, translated when shown.</summary>
        public string Name;

        public OperatorKind Kind;
        public ConcessionContract Contract = ConcessionContract.GrossCost;

        /// <summary>Concessions: the price per vehicle-kilometre the municipality pays, cents.</summary>
        public long PricePerKmCents;
    }

    /// <summary>What a line did over a month: the basis for its accounts.</summary>
    public struct LineMonth
    {
        public double VehicleKm;
        public double VehicleHours;

        /// <summary>Vehicles it needs, spares included, for the fixed yearly costs.</summary>
        public int Fleet;

        /// <summary>Fares paid by its riders, cents.</summary>
        public long FaresCents;
    }

    /// <summary>A line's month as the municipal budget sees it, cents (positive both ways).</summary>
    public struct LineAccounts
    {
        public long FareIncomeCents;
        public long OperatingCostCents;
        public long ConcessionPaymentCents;

        /// <summary>What the operator itself spent (shown for every operator, paid by the municipality only for its own).</summary>
        public long OperatorCostCents;

        public long NetCents => FareIncomeCents - OperatingCostCents - ConcessionPaymentCents;

        /// <summary>Share of the operator's cost covered by fares, basis points (the farebox ratio).</summary>
        public int FareboxRatioBp(long faresCents) => OperatorCostCents <= 0 ? 0 : (int)Math.Min(100_000, faresCents * 10_000 / OperatorCostCents);
    }

    public static class TransitAccounting
    {
        /// <summary>What running a line cost its operator over a month, cents.</summary>
        public static long OperatorCost(TransitVehicleType type, in LineMonth m) =>
            (long)Math.Round(type.CostPerKmCents * m.VehicleKm + type.CostPerHourCents * m.VehicleHours)
            + type.CostPerYearCents * m.Fleet / 12;

        /// <summary>Who pays and earns what, by the operator's terms.</summary>
        public static LineAccounts Settle(TransitOperator op, TransitVehicleType type, in LineMonth m)
        {
            var a = new LineAccounts { OperatorCostCents = OperatorCost(type, m) };
            switch (op.Kind)
            {
                case OperatorKind.Municipal:
                    a.FareIncomeCents = m.FaresCents;
                    a.OperatingCostCents = a.OperatorCostCents;
                    break;
                case OperatorKind.Concession:
                    a.ConcessionPaymentCents = (long)Math.Round(op.PricePerKmCents * m.VehicleKm);
                    if (op.Contract == ConcessionContract.GrossCost)
                    {
                        a.FareIncomeCents = m.FaresCents;
                    }

                    break;
            }

            return a;
        }
    }
}
