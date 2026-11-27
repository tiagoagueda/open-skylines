using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Bridges;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Transport;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Roads
{
    /// <summary>
    /// The state of every bridged segment of the game in progress
    /// (<see cref="BridgeCell"/>: when it was built, its decay, its last
    /// inspection, works under way), stepped by <see cref="BridgeUpkeepSystem"/>.
    /// Saved by <see cref="BridgeUpkeepSaveSection"/>; bridges of a save from
    /// before count as new from when it was loaded.
    /// </summary>
    public static class BridgeUpkeepSession
    {
        static readonly Dictionary<Entity, BridgeCell> s_Cells = new Dictionary<Entity, BridgeCell>();
        static TerrainMap s_Map;

        /// <summary>Every built bridged segment's state.</summary>
        public static IReadOnlyDictionary<Entity, BridgeCell> Cells => s_Cells;

        /// <summary>Calendar day last stepped (long.MinValue before the first).</summary>
        public static long LastDay { get; set; } = long.MinValue;

        /// <summary>What inspections and repairs have cost the city since the game started, cents.</summary>
        public static long PaidCents { get; set; }

        /// <summary>The city's bridges' yearly upkeep as last worked out, cents (for the console).</summary>
        public static long MunicipalUpkeepPerYearCents { get; set; }

        /// <summary>Bridges whose inspection or repairs wait for money (last day checked).</summary>
        public static int WaitingForMoney { get; set; }

        /// <summary>Deck area of every bridge, square metres (last day checked).</summary>
        public static double DeckArea { get; set; }

        public static bool TryGet(Entity segment, out BridgeCell cell) => s_Cells.TryGetValue(segment, out cell);

        public static void Set(Dictionary<Entity, BridgeCell> cells)
        {
            s_Cells.Clear();
            foreach (KeyValuePair<Entity, BridgeCell> kv in cells)
            {
                s_Cells[kv.Key] = kv.Value;
            }
        }

        /// <summary>Starts afresh when another map opened (a new game); a loaded game's section has set the bridges already.</summary>
        public static void FollowMap()
        {
            TerrainMap map = MapSession.HasMap ? MapSession.Current : null;
            if (map != s_Map)
            {
                Reset();
            }
        }

        public static void Reset()
        {
            s_Cells.Clear();
            LastDay = long.MinValue;
            PaidCents = 0;
            MunicipalUpkeepPerYearCents = 0;
            WaitingForMoney = 0;
            DeckArea = 0.0;
            s_Map = MapSession.HasMap ? MapSession.Current : null;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Reset();
    }

    /// <summary>
    /// Keeps the bridges and viaducts up (#153, <see cref="BridgeUpkeep"/>),
    /// once a calendar day: ages each bridged segment (faster with the roads
    /// department's maintenance put off), sets the city's bridges' upkeep as
    /// the monthly cost <c>roads.bridges</c> (by deck area, type and age),
    /// starts principal inspections when due and structural repairs when an
    /// inspection called for them, as phased road works
    /// (<see cref="RoadWorksSystem.Start"/>, <see cref="RoadWorksKind.BridgeInspection"/>,
    /// <see cref="RoadWorksKind.BridgeRepair"/>) paid up front on
    /// <c>repairs:bridges</c>. The city's bridges wait while it cannot pay
    /// (repairs also while the department has a backlog); the state's are
    /// kept at the state's expense. A bridge being built is not counted
    /// until it opens. Deterministic: segments in persistent-id order.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(LaneNetworkSystem))]
    public partial class BridgeUpkeepSystem : SystemBase
    {
        /// <summary>The monthly cost (paid by the roads department).</summary>
        public const string UpkeepId = "roads.bridges";

        /// <summary>The budget line inspections and repairs are paid on.</summary>
        public const string RepairsLine = "repairs:bridges";

        /// <summary>Most days aged at once (a jump of the calendar beyond is not aged).</summary>
        public const int MaxDaysAtOnce = 31;

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            BridgeUpkeepSession.FollowMap();
            long nowMs = SystemAPI.GetSingleton<SimClock>().CalendarMs;
            long day = nowMs / GameCalendar.MsPerDay;
            long last = BridgeUpkeepSession.LastDay;
            if (last != long.MinValue && day == last)
            {
                return;
            }

            int days = last == long.MinValue || day < last ? 0 : (int)Math.Min(MaxDaysAtOnce, day - last);
            BridgeUpkeepSession.LastDay = day;
            CompleteDependency();
            Step(EntityManager, nowMs, days, EconomySession.Current?.Budget, BridgeUpkeep.Current);
        }

        /// <summary>One bridged segment as the step sees it.</summary>
        struct Bridged
        {
            public Entity Segment;
            public double DeckArea;
            public double LongSpanDeckArea;
            public BridgeType Top;
            public bool Municipal;
            public bool UnderWorks;
            public float3 At;

            /// <summary>Deck by span type, square metres.</summary>
            public double[] ByType;
        }

        /// <summary>
        /// One day's step after <paramref name="days"/> days (0 the first day:
        /// nothing ages). Public for tests.
        /// </summary>
        public static void Step(EntityManager em, long nowMs, int days, MunicipalBudget budget, BridgeUpkeep rules)
        {
            long day = nowMs / GameCalendar.MsPerDay;
            List<Bridged> bridges = Inventory(em);
            float backlog = BacklogFactor(budget);
            int d = Departments.IndexOf(Departments.Roads);
            bool behind = budget != null && d >= 0 && d < budget.Spending.Count && budget.Spending[d].BacklogCents > 0;

            var cells = new Dictionary<Entity, BridgeCell>(bridges.Count);
            long municipalYearly = 0;
            double deck = 0.0;
            int repairing = 0;
            var repairsFound = new List<int>();
            var inspectionsDue = new List<int>();
            for (int i = 0; i < bridges.Count; i++)
            {
                Bridged b = bridges[i];
                if (!BridgeUpkeepSession.TryGet(b.Segment, out BridgeCell c))
                {
                    c = new BridgeCell { BuiltDay = day, InspectedDay = day };   // just opened (or from a save from before)
                }
                else
                {
                    if (c.Works != BridgeWorksKind.None && !b.UnderWorks)
                    {
                        // The works are done.
                        if (c.Works == BridgeWorksKind.Repair)
                        {
                            BridgeUpkeep.Repaired(ref c, day);
                        }
                        else
                        {
                            c.Works = BridgeWorksKind.None;
                            bool before = c.RepairFound;
                            rules.Inspect(ref c, day);
                            if (c.RepairFound && !before)
                            {
                                NotificationFeed.Post(nowMs, NotificationArea.Transport, Importance.Info, Translations.T("Bridge needs repairs"),
                                    Translations.T("An inspection found a bridge in need of structural repairs."), b.At);
                            }
                        }
                    }

                    rules.Age(ref c, days, backlog);
                }

                deck += b.DeckArea;
                double age = (day - c.BuiltDay) / BridgeUpkeep.DaysPerYear;
                if (b.Municipal)
                {
                    for (int t = 0; t < b.ByType.Length; t++)
                    {
                        if (b.ByType[t] > 0.0) municipalYearly += rules.UpkeepPerYearCents((BridgeType)t, b.ByType[t], age);
                    }
                }

                if (c.Works == BridgeWorksKind.Repair) repairing++;
                if (c.RepairFound && c.Works == BridgeWorksKind.None && !b.UnderWorks) repairsFound.Add(i);
                else if (rules.InspectionDue(c, day) && !b.UnderWorks) inspectionsDue.Add(i);
                cells[b.Segment] = c;
            }

            int waiting = 0;
            Entity started = Entity.Null;

            // Repairs first (worst first), as the crews allow.
            repairsFound.Sort((x, y) =>
            {
                int byDecay = cells[bridges[y].Segment].Decay.CompareTo(cells[bridges[x].Segment].Decay);
                return byDecay != 0 ? byDecay : x.CompareTo(y);
            });
            int slots = BridgeUpkeep.MaxConcurrentRepairs(bridges.Count) - repairing;
            foreach (int i in repairsFound)
            {
                if (slots <= 0)
                {
                    break;
                }

                Bridged b = bridges[i];
                long cost = 0;
                for (int t = 0; t < b.ByType.Length; t++)
                {
                    cost += rules.RepairCostCents((BridgeType)t, b.ByType[t], BridgeRules.Current);
                }

                if (b.Municipal && budget != null)
                {
                    if (behind || !budget.CanAfford(cost))
                    {
                        waiting++;
                        continue;
                    }

                    budget.Pay(RepairsLine, cost);
                    BridgeUpkeepSession.PaidCents += cost;
                }

                BridgeCell c = cells[b.Segment];
                int repairDays = rules.RepairDays(b.DeckArea, b.LongSpanDeckArea);
                if (RoadWorksSystem.Start(em, b.Segment, RoadWorksKind.BridgeRepair, repairDays, phased: true, TerraformContext.Game))
                {
                    c.Works = BridgeWorksKind.Repair;
                    started = b.Segment;
                }
                else
                {
                    BridgeUpkeep.Repaired(ref c, day);   // done at once (instant construction, no calendar)
                }

                cells[b.Segment] = c;
                slots--;
            }

            foreach (int i in inspectionsDue)
            {
                Bridged b = bridges[i];
                long cost = rules.InspectionCostCents(b.DeckArea);
                if (b.Municipal && budget != null)
                {
                    if (!budget.CanAfford(cost))
                    {
                        waiting++;
                        continue;
                    }

                    budget.Pay(RepairsLine, cost);
                    BridgeUpkeepSession.PaidCents += cost;
                }

                BridgeCell c = cells[b.Segment];
                if (RoadWorksSystem.Start(em, b.Segment, RoadWorksKind.BridgeInspection, rules.InspectionDays(b.DeckArea), phased: true, TerraformContext.Game))
                {
                    c.Works = BridgeWorksKind.Inspection;
                    started = b.Segment;
                }
                else
                {
                    rules.Inspect(ref c, day);
                }

                cells[b.Segment] = c;
            }

            BridgeUpkeepSession.Set(cells);
            BridgeUpkeepSession.MunicipalUpkeepPerYearCents = municipalYearly;
            BridgeUpkeepSession.WaitingForMoney = waiting;
            BridgeUpkeepSession.DeckArea = deck;
            budget?.SetRecurring(UpkeepId, Translations.Mark("Bridges and viaducts"), municipalYearly / 12);
            if (started != Entity.Null)
            {
                // Bumps the road network's version: the lanes are rebuilt with the works' closures.
                RoadNetworkEditor.Touch(em, em.GetComponentData<RoadSegment>(started).Start);
            }
        }

        /// <summary>
        /// Every segment carried on bridges and open (not being built), in
        /// persistent-id order, with its deck by span type.
        /// </summary>
        static List<Bridged> Inventory(EntityManager em)
        {
            var list = new List<(ulong id, Bridged b)>();
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>(), ComponentType.ReadOnly<RoadBridgeSpan>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            int types = Enum.GetValues(typeof(BridgeType)).Length;
            foreach (Entity e in entities)
            {
                bool underWorks = em.HasComponent<RoadWorks>(e);
                if (underWorks && em.GetComponentData<RoadWorks>(e).Kind == RoadWorksKind.Construction)
                {
                    continue; // counted once it opens
                }

                DynamicBuffer<RoadBridgeSpan> spans = em.GetBuffer<RoadBridgeSpan>(e, isReadOnly: true);
                if (spans.Length == 0)
                {
                    continue;
                }

                RoadSegment segment = em.GetComponentData<RoadSegment>(e);
                CrossSection section = SegmentCrossSection.Read(em, e);
                double width = section?.TotalWidth ?? SegmentCrossSection.HalfWidth(em, e) * 2.0;
                var b = new Bridged
                {
                    Segment = e,
                    ByType = new double[types],
                    Municipal = section == null || RoadCosts.OwnerOf(section) == TransportOwner.Municipal,
                    UnderWorks = underWorks,
                    At = segment.Curve.Position(0.5f),
                };
                for (int i = 0; i < spans.Length; i++)
                {
                    double area = math.max(0f, spans[i].T1 - spans[i].T0) * (double)segment.Length * width;
                    int t = math.clamp((int)spans[i].Type, 0, types - 1);
                    b.ByType[t] += area;
                    b.DeckArea += area;
                    if (spans[i].Type != BridgeType.Viaduct) b.LongSpanDeckArea += area;
                    if (spans[i].Type > b.Top) b.Top = spans[i].Type;
                }

                list.Add((PersistentIds.Of(em, e), b));
            }

            list.Sort((x, y) => x.id != y.id ? x.id.CompareTo(y.id) : x.b.Segment.Index.CompareTo(y.b.Segment.Index));
            var sorted = new List<Bridged>(list.Count);
            foreach ((ulong _, Bridged b) in list) sorted.Add(b);
            return sorted;
        }

        /// <summary>How much faster bridges decay with the roads department's maintenance put off (as roads wear, <see cref="RoadWear.BacklogFactor"/>).</summary>
        static float BacklogFactor(MunicipalBudget budget)
        {
            int d = Departments.IndexOf(Departments.Roads);
            if (budget == null || d < 0 || d >= budget.Spending.Count)
            {
                return 1f;
            }

            DepartmentSpending s = budget.Spending[d];
            return RoadWear.BacklogFactor(s.BacklogCents, Math.Max(s.NeedCents, budget.MonthlyNeedCents(Departments.Roads)));
        }
    }
}
