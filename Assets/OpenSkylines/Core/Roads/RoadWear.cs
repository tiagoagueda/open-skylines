using System;
using System.Collections.Generic;
using OpenSkylines.Core.Roads.Lanes;

namespace OpenSkylines.Core.Roads
{
    /// <summary>The wear on one road segment. Part of the save.</summary>
    public struct RoadWearCell
    {
        /// <summary>How worn the surface is: 0 new, 1 worn out (<see cref="RoadWear.Condition"/> is 1 minus this).</summary>
        public float Wear;

        /// <summary>The roads department is resurfacing it: works under way (the road works, #152, close its lanes); new again when they end.</summary>
        public bool Repairing;

        /// <summary>
        /// The worst ground settlement class under the road its surface has been broken by, or
        /// was laid over (#572; the groundwater works' <c>SettlementClass</c>, 0 none to 4 severe):
        /// only sinking beyond it breaks the surface again. Saved (roads.wear version 2).
        /// </summary>
        public byte SettledClass;
    }

    /// <summary>What the wear model needs to know about one road segment.</summary>
    public struct RoadWearRoad
    {
        public RoadClass Class;

        /// <summary>Length, metres.</summary>
        public float Length;

        /// <summary>Lanes that carry vehicles (driving, bus, shared turn), at least 1.</summary>
        public float Lanes;

        /// <summary>Wear per vehicle of the carriageway's surface against asphalt (<see cref="SurfaceInfo.WearRate"/>).</summary>
        public float SurfaceWearRate;

        /// <summary>Cars, vans and bikes on the segment when the hour was sampled.</summary>
        public int Light;

        /// <summary>Lorries and buses on the segment when the hour was sampled (<c>AgentProfile.IsHeavy</c>).</summary>
        public int Heavy;

        /// <summary>Closed for works (being built, rebuilt or repaired): it does not wear meanwhile.</summary>
        public bool UnderWorks;
    }

    /// <summary>
    /// Roads wearing out and being repaired, one cell per road segment.
    /// Every hour a road ages a little (sun, frost and rain), and wears with
    /// the traffic on it: each passing vehicle by its load on the road in
    /// standard axles, a lorry or a bus thousands of times a car (the fourth
    /// power of the axle load), against what its class is built to carry
    /// (<see cref="DesignAxlesPerLane"/>). Maintenance put off by the roads
    /// department (a backlog) lets the wear go faster. Worn roads slow road
    /// users (<see cref="SpeedLossPermille"/>, potholes and ruts), and below
    /// <see cref="RepairBelow"/> the roads department resurfaces them: works
    /// that cost money (<see cref="RepairCostCents"/>) and take time, closing
    /// half the road at a time (the simulation starts them as phased road
    /// works, <c>RoadWorksKind.Repair</c>).
    ///
    /// Deterministic: plain arithmetic in a fixed order (segment order, which
    /// the caller keeps in persistent-id order). Plain C#, no Unity.
    /// </summary>
    public static class RoadWear
    {
        /// <summary>Years a road takes to wear out with no traffic at all (weather and age).</summary>
        public const float AgeingYears = 40f;

        /// <summary>Hours in a year, for the ageing.</summary>
        public const float HoursPerYear = 365f * 24f;

        /// <summary>Standard axles (80 kN) one car or van puts on the road.</summary>
        public const float LightAxles = 0.0004f;

        /// <summary>Standard axles one lorry or bus puts on the road (a mix of rigid and articulated lorries, buses).</summary>
        public const float HeavyAxles = 1.2f;

        /// <summary>The speed at which a road user is taken to cross a segment, m/s, to turn the users counted on it into vehicles an hour.</summary>
        public const float PassingSpeed = 10f;

        /// <summary>Most vehicles a lane carries in an hour (a saturated lane), whatever the count says.</summary>
        public const float MaxPassesPerLaneHour = 2000f;

        /// <summary>Wear (condition below 1 minus this) from which road users start to slow.</summary>
        public const float SlowFrom = 0.4f;

        /// <summary>Speed a road worn out entirely takes from its road users.</summary>
        public const float MaxSpeedLoss = 0.3f;

        /// <summary>Condition below which the roads department resurfaces a road.</summary>
        public const float RepairBelow = 0.45f;

        /// <summary>Milling, tack coat and setting out, per square metre, besides the new surface's own price.</summary>
        public const long MillingPerSquareMetreCents = 800;

        /// <summary>Repairs the department runs at once, before the size of the network adds more (<see cref="MaxConcurrentRepairs"/>).</summary>
        public const int BaseConcurrentRepairs = 2;

        /// <summary>
        /// Standard axles one lane of a road of the class carries over its
        /// life before it is worn out: a motorway is built for heavy lorries,
        /// a local street for a bin lorry a week.
        /// </summary>
        public static float DesignAxlesPerLane(RoadClass roadClass) => roadClass switch
        {
            RoadClass.Motorway => 40_000_000f,
            RoadClass.Trunk => 15_000_000f,
            RoadClass.Arterial => 5_000_000f,
            RoadClass.Collector => 1_000_000f,
            RoadClass.Rural => 1_000_000f,
            RoadClass.Footway => 50_000f,
            _ => 300_000f,
        };

        /// <summary>The road's condition, 1 new to 0 worn out.</summary>
        public static float Condition(in RoadWearCell c) => 1f - c.Wear;

        /// <summary>Vehicles crossing a segment in an hour, from the users counted on it at one moment; at most a saturated lane's worth per lane.</summary>
        public static float PassesPerHour(int users, float length, float lanes)
        {
            if (users <= 0)
            {
                return 0f;
            }

            float passes = users * 3600f * PassingSpeed / Math.Max(10f, length);
            return Math.Min(passes, MaxPassesPerLaneHour * Math.Max(1f, lanes));
        }

        /// <summary>
        /// How much faster roads wear with maintenance put off: 1 with no
        /// backlog, up to 2 with a backlog of a month's upkeep or more.
        /// </summary>
        public static float BacklogFactor(long backlogCents, long monthlyNeedCents)
        {
            if (backlogCents <= 0)
            {
                return 1f;
            }

            if (monthlyNeedCents <= 0)
            {
                return 2f;
            }

            return 1f + Math.Min(1f, backlogCents / (float)monthlyNeedCents);
        }

        /// <summary>Wear one hour adds to a road: its age, and the traffic counted on it against what its lanes are built to carry.</summary>
        public static float HourWear(in RoadWearRoad road, float backlogFactor)
        {
            float lanes = Math.Max(1f, road.Lanes);
            int users = Math.Max(0, road.Light) + Math.Max(0, road.Heavy);
            float passes = PassesPerHour(users, road.Length, lanes);
            float axles = 0f;
            if (users > 0)
            {
                float perVehicle = (Math.Max(0, road.Light) * LightAxles + Math.Max(0, road.Heavy) * HeavyAxles) / users;
                axles = passes * perVehicle;
            }

            float surface = road.SurfaceWearRate > 0f ? road.SurfaceWearRate : 1f;
            float traffic = axles * surface / (lanes * DesignAxlesPerLane(road.Class));
            float age = 1f / (AgeingYears * HoursPerYear);
            return (age + traffic) * Math.Max(1f, backlogFactor);
        }

        /// <summary>
        /// The speed a road's wear takes from its road users, thousandths: none
        /// while it is in fair condition, up to <see cref="MaxSpeedLoss"/> on a
        /// road worn out (potholes, ruts, broken edges).
        /// </summary>
        public static int SpeedLossPermille(float wear)
        {
            if (wear <= SlowFrom)
            {
                return 0;
            }

            float loss = (Math.Min(1f, wear) - SlowFrom) / (1f - SlowFrom) * MaxSpeedLoss;
            return (int)Math.Round(loss * 1000f);
        }

        /// <summary>
        /// Wear a road's surface is broken to by the ground sinking under it (#572), by the
        /// settlement class reached (<c>SettlementClass</c>: 2 slight, 3 moderate, 4 severe): cracked
        /// paving slows traffic a little (0.45: 2.5 %), broken kerbs and a stepped surface more and
        /// call for resurfacing (0.6), a sunken road a lot (0.85). Below slight, none.
        /// </summary>
        public static float SettlementWear(int settlementClass) => settlementClass switch
        {
            >= 4 => 0.85f,
            3 => 0.6f,
            2 => 0.45f,
            _ => 0f,
        };

        /// <summary>
        /// A road's wear after the ground under it sank from class <paramref name="before"/> (what its
        /// surface already took, <see cref="RoadWearCell.SettledClass"/>) to <paramref name="now"/>:
        /// at least the new class's wear; unchanged when it sank no further class.
        /// </summary>
        public static float AfterSettlement(float wear, int before, int now) =>
            now > before ? Math.Max(wear, SettlementWear(now)) : wear;

        /// <summary>Whether a road is worn enough for resurfacing and not already being repaired.</summary>
        public static bool NeedsRepair(in RoadWearCell c) => !c.Repairing && Condition(c) < RepairBelow;

        /// <summary>What resurfacing <paramref name="squareMetres"/> of carriageway costs, with a new surface at <paramref name="surfacePerSquareMetreCents"/>.</summary>
        public static long RepairCostCents(double squareMetres, long surfacePerSquareMetreCents) =>
            (long)Math.Round(Math.Max(0.0, squareMetres) * (Math.Max(0L, surfacePerSquareMetreCents) + MillingPerSquareMetreCents));

        /// <summary>Repairs the roads department runs at once on a network of <paramref name="roads"/> segments.</summary>
        public static int MaxConcurrentRepairs(int roads) => BaseConcurrentRepairs + Math.Max(0, roads) / 200;

        /// <summary>
        /// The roads due for repair, worst first, then in segment order: the
        /// order the roads department works through them.
        /// </summary>
        public static List<int> RepairQueue(RoadWearCell[] cells, int count)
        {
            var due = new List<int>();
            for (int i = 0; i < count; i++)
            {
                if (NeedsRepair(cells[i]))
                {
                    due.Add(i);
                }
            }

            due.Sort((a, b) =>
            {
                int byWear = cells[b].Wear.CompareTo(cells[a].Wear);
                return byWear != 0 ? byWear : a.CompareTo(b);
            });
            return due;
        }

        /// <summary>
        /// One hour on every road: each wears (<see cref="HourWear"/>) unless it
        /// is being repaired or is otherwise closed for works.
        /// </summary>
        public static void Step(RoadWearCell[] cells, RoadWearRoad[] roads, int count, float backlogFactor)
        {
            for (int i = 0; i < count; i++)
            {
                if (cells[i].Repairing || roads[i].UnderWorks)
                {
                    continue;
                }

                cells[i].Wear = Math.Min(1f, cells[i].Wear + HourWear(roads[i], backlogFactor));
            }
        }

        /// <summary>Whether a lane is part of the carriageway the works resurface (and close).</summary>
        public static bool IsCarriageway(LaneType type) =>
            type == LaneType.Driving || type == LaneType.Bus || type == LaneType.SharedLeftTurn || type == LaneType.Parking || type == LaneType.Biking;
    }
}
