using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Transport;
using OpenSkylines.Simulation.Traffic;
using Unity.Entities;

namespace OpenSkylines.Simulation.Roads
{
    /// <summary>
    /// The wear on each road of the game in progress and the repair works on
    /// it (<see cref="RoadWear"/>): stepped by <see cref="RoadWearSystem"/>,
    /// read by traffic (the speed each road's wear takes, put on its lanes).
    /// The repair works themselves are road works (<see cref="RoadWorksSystem"/>,
    /// <see cref="RoadWorksKind.Repair"/>), which close the lanes and are saved
    /// with them. Saved by <see cref="RoadWearSaveSection"/>; a new game starts with new roads.
    /// </summary>
    public static class RoadWearSession
    {
        static readonly Dictionary<Entity, RoadWearCell> s_Cells = new Dictionary<Entity, RoadWearCell>();
        static readonly Dictionary<Entity, short> s_Loss = new Dictionary<Entity, short>();
        static TerrainMap s_Map;

        /// <summary>Roads with any wear or under repair (new roads left out).</summary>
        public static IReadOnlyDictionary<Entity, RoadWearCell> Cells => s_Cells;

        /// <summary>Calendar hour the roads were last stepped for (long.MinValue before the first).</summary>
        public static long LastHour { get; set; } = long.MinValue;

        /// <summary>What resurfacing has cost the city since the game started, cents (for the console).</summary>
        public static long RepairsPaidCents { get; set; }

        /// <summary>Roads due for repair the department could not start for want of money (last day checked).</summary>
        public static int WaitingForMoney { get; set; }

        /// <summary>Changes whenever the speed any road's wear takes changes.</summary>
        public static uint Revision { get; private set; }

        /// <summary>A road's wear (default: new, not being repaired).</summary>
        public static RoadWearCell CellOf(Entity segment) =>
            segment != Entity.Null && s_Cells.TryGetValue(segment, out RoadWearCell c) ? c : default;

        /// <summary>Speed a road's wear takes from its users, thousandths (0 on a road in fair condition).</summary>
        public static int SpeedLossPermilleOf(Entity segment) =>
            segment != Entity.Null && s_Loss.TryGetValue(segment, out short loss) ? loss : 0;

        /// <summary>Whether any road is worn enough to slow its users.</summary>
        public static bool AnyLoss => s_Loss.Count > 0;

        /// <summary>Starts afresh when another map opened (a new game); a loaded game's section has set the roads already.</summary>
        public static void FollowMap()
        {
            TerrainMap map = MapSession.HasMap ? MapSession.Current : null;
            if (map != s_Map)
            {
                Reset();
            }
        }

        /// <summary>Replaces every road's wear (new roads not being repaired are dropped) and works out the speed it takes.</summary>
        public static void Set(Dictionary<Entity, RoadWearCell> cells)
        {
            s_Cells.Clear();
            bool changed = false;
            var loss = new Dictionary<Entity, short>();
            foreach (KeyValuePair<Entity, RoadWearCell> kv in cells)
            {
                if (kv.Value.Wear <= 0f && !kv.Value.Repairing && kv.Value.SettledClass == 0)
                {
                    continue; // (a new road over sunken ground keeps what it was laid over, #572)
                }

                s_Cells[kv.Key] = kv.Value;
                int permille = RoadWear.SpeedLossPermille(kv.Value.Wear);
                if (permille > 0)
                {
                    loss[kv.Key] = (short)permille;
                    changed |= !s_Loss.TryGetValue(kv.Key, out short before) || before != permille;
                }
            }

            changed |= loss.Count != s_Loss.Count;
            if (changed)
            {
                s_Loss.Clear();
                foreach (KeyValuePair<Entity, short> kv in loss)
                {
                    s_Loss[kv.Key] = kv.Value;
                }

                Revision++;
            }
        }

        /// <summary>New roads, no works (a new game, a save without the section, tests).</summary>
        public static void Reset()
        {
            s_Cells.Clear();
            s_Loss.Clear();
            LastHour = long.MinValue;
            RepairsPaidCents = 0;
            WaitingForMoney = 0;
            s_Map = MapSession.HasMap ? MapSession.Current : null;
            Revision++;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Reset();
    }

    /// <summary>
    /// Wears the roads once per calendar hour (<see cref="RoadWear.Step"/>):
    /// their age, and the cars and the lorries and buses counted on each
    /// segment, faster while the roads department has maintenance put off.
    /// Once a day the department starts resurfacing the worst roads, as many
    /// at once as its crews allow (<see cref="RoadWear.MaxConcurrentRepairs"/>):
    /// the city's own roads only when it has the money and no backlog, paid
    /// up front on the line <c>repairs:roads</c>; the state's roads at the
    /// state's expense. The works are phased road works (<see cref="RoadWorksSystem.Start"/>,
    /// <see cref="RoadWorksKind.Repair"/>), half the road at a time, taking
    /// <see cref="RoadWorksRules.RebuildDays"/> for the carriageway; when they
    /// end the road is new again. Roads closed for any works do not wear.
    /// Deterministic: segments in the lane network's (persistent-id) order,
    /// stepped by the calendar.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(LaneNetworkSystem))]
    public partial class RoadWearSystem : SystemBase
    {
        /// <summary>The budget line repairs are paid on.</summary>
        public const string RepairsLine = "repairs:roads";

        /// <summary>Most hours stepped at once (a jump of the calendar beyond is not worn).</summary>
        public const int MaxHoursAtOnce = 7 * 24;

        readonly Dictionary<Entity, int> m_Light = new Dictionary<Entity, int>();
        readonly Dictionary<Entity, int> m_Heavy = new Dictionary<Entity, int>();

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            RoadWearSession.FollowMap();
            long nowMs = SystemAPI.GetSingleton<SimClock>().CalendarMs;
            long hour = nowMs / GameCalendar.MsPerHour;
            long last = RoadWearSession.LastHour;
            if (last == long.MinValue || hour < last)
            {
                RoadWearSession.LastHour = hour; // a new game: start from this hour
                return;
            }

            if (hour == last)
            {
                return;
            }

            int hours = (int)Math.Min(MaxHoursAtOnce, hour - last);
            bool newDay = hour / 24 != last / 24;
            RoadWearSession.LastHour = hour;
            Step(hours, newDay);
        }

        void Step(int hours, bool newDay)
        {
            LaneNetworkSingleton singleton = LaneNetworkSystem.Get(EntityManager);
            Entity[] segments = singleton?.Segments;
            if (segments == null)
            {
                return;
            }

            m_Light.Clear();
            m_Heavy.Clear();
            World.GetExistingSystemManaged<TrafficSystem>()?.CountRoadVehiclesBySegment(m_Light, m_Heavy);

            int count = 0;
            var entities = new Entity[segments.Length];
            var cells = new RoadWearCell[segments.Length];
            var roads = new RoadWearRoad[segments.Length];
            var sections = new CrossSection[segments.Length];
            for (int s = 0; s < segments.Length; s++)
            {
                Entity e = segments[s];
                if (e == Entity.Null || !EntityManager.HasComponent<RoadSegment>(e))
                {
                    continue;
                }

                CrossSection section = SegmentCrossSection.Read(EntityManager, e);
                if (section == null || RailSections.RailOf(section) != null)
                {
                    continue; // railways are not worn by road traffic
                }

                int lanes = 0, surfaced = 0;
                float wearRate = 0f;
                foreach (LaneSpec lane in section.Lanes)
                {
                    if (!RoadWear.IsCarriageway(lane.Type))
                    {
                        continue;
                    }

                    surfaced++;
                    wearRate += SurfaceInfo.Of(lane.Surface).WearRate;
                    if (lane.Type == LaneType.Driving || lane.Type == LaneType.Bus || lane.Type == LaneType.SharedLeftTurn)
                    {
                        lanes++;
                    }
                }

                if (lanes == 0)
                {
                    continue; // paths: nothing heavy drives on them
                }

                m_Light.TryGetValue(e, out int light);
                m_Heavy.TryGetValue(e, out int heavy);
                bool underWorks = EntityManager.HasComponent<RoadWorks>(e);
                entities[count] = e;
                sections[count] = section;
                cells[count] = RoadWearSession.CellOf(e);
                byte settled = SettlementClassUnder(EntityManager, e, out bool sinking); // the ground under it (#572)
                if (cells[count].Repairing && !underWorks)
                {
                    // The repair works are done: resurfaced, as new, over the ground as it lies now.
                    cells[count] = new RoadWearCell { SettledClass = settled };
                }
                else if (settled > cells[count].SettledClass)
                {
                    // The ground sank a class further under it: the surface cracks and breaks (#572). Ground that
                    // has stopped sinking breaks nothing new: the road was laid over it as it lies.
                    if (sinking)
                    {
                        cells[count].Wear = RoadWear.AfterSettlement(cells[count].Wear, cells[count].SettledClass, settled);
                    }

                    cells[count].SettledClass = settled;
                }

                roads[count] = new RoadWearRoad
                {
                    Class = section.Class,
                    Length = EntityManager.GetComponentData<RoadSegment>(e).Length,
                    Lanes = lanes,
                    SurfaceWearRate = surfaced > 0 ? wearRate / surfaced : 1f,
                    Light = light,
                    Heavy = heavy,
                    UnderWorks = underWorks,
                };
                count++;
            }

            MunicipalBudget budget = EconomySession.Current?.Budget;
            float backlog = BacklogFactor(budget);
            for (int h = 0; h < hours; h++)
            {
                RoadWear.Step(cells, roads, count, backlog);
            }

            Entity started = Entity.Null;
            if (newDay)
            {
                started = StartRepairs(EntityManager, entities, cells, roads, sections, count, budget);
            }

            var keep = new Dictionary<Entity, RoadWearCell>(count);
            for (int i = 0; i < count; i++)
            {
                keep[entities[i]] = cells[i];
            }

            RoadWearSession.Set(keep);
            if (started != Entity.Null)
            {
                // Bumps the road network's version: the lanes are rebuilt with the works' closures.
                RoadNetworkEditor.Touch(EntityManager, EntityManager.GetComponentData<RoadSegment>(started).Start);
            }
        }

        /// <summary>How much faster roads wear with the roads department's maintenance put off (<see cref="RoadWear.BacklogFactor"/>).</summary>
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

        /// <summary>
        /// Starts resurfacing the worst roads due for it, as crews allow: the
        /// city's when it can pay and has no maintenance put off, the state's
        /// at the state's expense. Returns a segment whose works started (to
        /// rebuild the lanes), or Entity.Null.
        /// </summary>
        /// <summary>
        /// The worst ground settlement class under a road (#572; the groundwater works' cells,
        /// <c>SettlementClass</c> as a byte), sampled along it at half the field's cell size, and
        /// whether the ground there is still sinking. None where nothing has sunk.
        /// </summary>
        public static byte SettlementClassUnder(EntityManager em, Entity segment, out bool sinking)
        {
            sinking = false;
            (Core.Utilities.GroundwaterWorks works, Core.Utilities.GroundwaterField field) = Utilities.GroundwaterWorksSession.Existing;
            if (works == null || works.SettledCells == 0 || !em.HasComponent<RoadSegment>(segment))
            {
                return 0;
            }

            RoadSegment road = em.GetComponentData<RoadSegment>(segment);
            int samples = Math.Max(1, (int)Math.Ceiling(road.Length / Math.Max(1f, field.CellSizeM * 0.5f)));
            byte worst = 0;
            for (int i = 0; i <= samples; i++)
            {
                Unity.Mathematics.float3 p = road.Curve.Position(i / (float)samples);
                int cell = field.CellOf(p.x, p.z);
                byte c = (byte)works.ClassAt(cell);
                if (c >= worst && c > 0)
                {
                    worst = c;
                    sinking |= works.FinalSettlementUm(cell) > works.SettlementUm(cell) + 1_000; // still a millimetre or more to go
                }
            }

            return worst;
        }

        static Entity StartRepairs(EntityManager em, Entity[] entities, RoadWearCell[] cells, RoadWearRoad[] roads, CrossSection[] sections, int count,
            MunicipalBudget budget)
        {
            int busy = 0;
            for (int i = 0; i < count; i++)
            {
                if (cells[i].Repairing) busy++;
            }

            int slots = RoadWear.MaxConcurrentRepairs(count) - busy;
            int d = Departments.IndexOf(Departments.Roads);
            bool behind = budget != null && d >= 0 && d < budget.Spending.Count && budget.Spending[d].BacklogCents > 0;
            int waiting = 0;
            Entity started = Entity.Null;
            foreach (int i in RoadWear.RepairQueue(cells, count))
            {
                if (slots <= 0)
                {
                    break;
                }

                if (roads[i].UnderWorks)
                {
                    continue; // other works under way there: after them
                }

                CrossSection section = sections[i];
                long cost = 0;
                float width = 0f;
                foreach (LaneSpec lane in section.Lanes)
                {
                    if (!RoadWear.IsCarriageway(lane.Type))
                    {
                        continue;
                    }

                    double m2 = lane.Width * (double)roads[i].Length;
                    cost += RoadWear.RepairCostCents(m2, RoadCostRules.Current.SurfacePerSquareMetreCents[(int)lane.Surface]);
                    width += lane.Width;
                }

                if (RoadCosts.OwnerOf(section) == TransportOwner.Municipal && budget != null)
                {
                    if (behind || !budget.CanAfford(cost))
                    {
                        waiting++;
                        continue;
                    }

                    budget.Pay(RepairsLine, cost);
                    RoadWearSession.RepairsPaidCents += cost;
                }

                // Half the road at a time, so the rest stays open (#152's phased works).
                int days = RoadWorksRules.Current.RebuildDays(roads[i].Class, roads[i].Length, width, phased: true);
                if (RoadWorksSystem.Start(em, entities[i], RoadWorksKind.Repair, days, phased: true, TerraformContext.Game))
                {
                    cells[i].Repairing = true;
                    started = entities[i];
                }
                else
                {
                    cells[i] = default; // done at once (instant construction)
                }

                slots--;
            }

            RoadWearSession.WaitingForMoney = waiting;
            return started;
        }
    }
}
