using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.Roads;
using OpenSkylines.Simulation.Sky;
using Unity.Entities;

namespace OpenSkylines.Simulation.Traffic
{
    /// <summary>
    /// The snow on each road of the game in progress (<see cref="RoadSnow"/>)
    /// and the winter service level: stepped by <see cref="RoadSnowSystem"/>,
    /// read by traffic (the speed each road's snow takes, put on its lanes)
    /// and by the road meshes (how white each road looks). Saved by
    /// <see cref="RoadSnowSaveSection"/>; a new game starts with clear roads.
    /// </summary>
    public static class RoadSnowSession
    {
        /// <summary>The level a new game, and a save from before the winter service, starts with.</summary>
        public const WinterServiceLevel DefaultLevel = WinterServiceLevel.Basic;

        static readonly Dictionary<Entity, RoadSnowCell> s_Cells = new Dictionary<Entity, RoadSnowCell>();
        static readonly Dictionary<Entity, short> s_Loss = new Dictionary<Entity, short>();

        /// <summary>Roads with snow or salt on them (clear roads left out).</summary>
        public static IReadOnlyDictionary<Entity, RoadSnowCell> Cells => s_Cells;

        /// <summary>Ploughs and gritters the city keeps. Changed by <c>SetWinterServiceCommand</c>.</summary>
        public static WinterServiceLevel Level { get; set; } = DefaultLevel;

        /// <summary>Weather hour the roads were last stepped for (long.MinValue before the first).</summary>
        public static long LastHour { get; set; } = long.MinValue;

        /// <summary>What the service did in the last hour stepped.</summary>
        public static WinterWork LastWork { get; set; }

        /// <summary>Changes whenever the speed any road's snow takes changes, or a road's snow does.</summary>
        public static uint Revision { get; private set; }

        /// <summary>Speed the snow and ice on a road take from its users, thousandths (0 when clear).</summary>
        public static int SpeedLossPermilleOf(Entity segment) =>
            segment != Entity.Null && s_Loss.TryGetValue(segment, out short loss) ? loss : 0;

        /// <summary>Whether snow or ice slows any road now.</summary>
        public static bool AnyLoss => s_Loss.Count > 0;

        /// <summary>Roads the snow or ice slows now.</summary>
        public static IEnumerable<Entity> LossKeys => s_Loss.Keys;

        static TerrainMap s_Map;

        /// <summary>Starts afresh when another map opened (a new game); a loaded game's section has set the roads already.</summary>
        public static void FollowMap()
        {
            TerrainMap map = MapSession.HasMap ? MapSession.Current : null;
            if (map != s_Map)
            {
                Reset();
            }
        }

        /// <summary>How white a road looks, 0 to 1 (<see cref="RoadSnow.Cover"/>).</summary>
        public static float CoverOf(Entity segment) =>
            s_Cells.TryGetValue(segment, out RoadSnowCell c) ? RoadSnow.Cover(c) : 0f;

        /// <summary>Replaces every road's snow (clear ones are dropped) and the speed it takes.</summary>
        public static void Set(Dictionary<Entity, RoadSnowCell> cells, Dictionary<Entity, short> loss)
        {
            s_Cells.Clear();
            foreach (KeyValuePair<Entity, RoadSnowCell> kv in cells)
            {
                if (!kv.Value.IsClear)
                {
                    s_Cells[kv.Key] = kv.Value;
                }
            }

            s_Loss.Clear();
            foreach (KeyValuePair<Entity, short> kv in loss)
            {
                if (kv.Value > 0)
                {
                    s_Loss[kv.Key] = kv.Value;
                }
            }

            Revision++;
        }

        /// <summary>Clear roads and the default service (a new game, a save without the section, tests).</summary>
        public static void Reset()
        {
            s_Cells.Clear();
            s_Loss.Clear();
            Level = DefaultLevel;
            LastHour = long.MinValue;
            LastWork = default;
            s_Map = MapSession.HasMap ? MapSession.Current : null;
            Revision++;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Reset();
    }

    /// <summary>
    /// Steps the snow on every road once per weather hour (<see cref="RoadSnow.Step"/>):
    /// the hour's snowfall, melt (warmth, rain, sun, salt) and packing by the
    /// road users counted on each segment, then the winter service, which
    /// ploughs and grits by road class as far as the fleet gets. Pays the
    /// service: the fleet as the monthly cost <c>upkeep:winter</c>, each hour's
    /// work on the same line. Cheap: nothing at all while no snow or salt lies
    /// and nothing freezes, one pass over the segments an hour otherwise.
    /// Deterministic: segments in the lane network's (persistent-id) order, the
    /// weather from the saved <see cref="WeatherNow"/>.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(WeatherSystem))]
    [UpdateAfter(typeof(LaneNetworkSystem))]
    public partial class RoadSnowSystem : SystemBase
    {
        /// <summary>The budget's recurring-cost id: line <c>upkeep:winter</c>.</summary>
        public const string FleetId = "winter";

        MunicipalBudget m_Budget;
        WinterServiceLevel m_BudgetLevel;
        readonly Dictionary<Entity, int> m_Users = new Dictionary<Entity, int>();

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            RoadSnowSession.FollowMap();
            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (budget != m_Budget || RoadSnowSession.Level != m_BudgetLevel)
            {
                m_Budget = budget;
                m_BudgetLevel = RoadSnowSession.Level;
                budget?.SetRecurring(FleetId, Translations.Mark("Winter service: ploughs and gritters"), RoadSnow.FleetMonthlyCents(m_BudgetLevel));
            }

            if (!SystemAPI.TryGetSingleton(out WeatherNow now))
            {
                return;
            }

            long hour = now.State.HourNumber;
            long last = RoadSnowSession.LastHour;
            if (last == long.MinValue || hour < last)
            {
                RoadSnowSession.LastHour = hour; // a new game: start from this hour
                return;
            }

            if (hour == last)
            {
                return;
            }

            int hours = (int)Math.Min(24, hour - last);
            RoadSnowSession.LastHour = hour;
            WeatherState w = now.State;
            if (!RoadSnow.Matters(w, RoadSnowSession.Cells.Count > 0))
            {
                // Nothing lying and nothing freezing: clear roads, nothing to do (most of the year).
                if (RoadSnowSession.AnyLoss)
                {
                    RoadSnowSession.Set(new Dictionary<Entity, RoadSnowCell>(), new Dictionary<Entity, short>());
                }

                return;
            }

            Step(w, hours, SystemAPI.GetSingleton<SimClock>().CalendarMs);
        }

        void Step(in WeatherState w, int hours, long calendarMs)
        {
            LaneNetworkSingleton singleton = LaneNetworkSystem.Get(EntityManager);
            Entity[] segments = singleton?.Segments;
            LaneNetwork lanes = singleton?.Network;
            if (segments == null || lanes?.SegmentLaneStart == null)
            {
                return;
            }

            m_Users.Clear();
            World.GetExistingSystemManaged<TrafficSystem>()?.CountUsersBySegment(m_Users);

            int count = 0;
            var entities = new Entity[segments.Length];
            var cells = new RoadSnowCell[segments.Length];
            var roads = new RoadSnowRoad[segments.Length];
            for (int s = 0; s < segments.Length; s++)
            {
                Entity e = segments[s];
                if (e == Entity.Null || !EntityManager.HasComponent<RoadSegment>(e))
                {
                    continue;
                }

                int roadLanes = 0;
                if (s + 1 < lanes.SegmentLaneStart.Length)
                {
                    for (int l = lanes.SegmentLaneStart[s]; l < lanes.SegmentLaneStart[s + 1]; l++)
                    {
                        LaneType type = lanes.Lanes[l].Type;
                        if (type == LaneType.Driving || type == LaneType.Bus || type == LaneType.Biking || type == LaneType.SharedLeftTurn)
                        {
                            roadLanes++;
                        }
                    }
                }

                RoadClass roadClass = EntityManager.HasComponent<RoadCrossSectionInfo>(e)
                    ? EntityManager.GetComponentData<RoadCrossSectionInfo>(e).Class
                    : RoadClass.Local;
                if (roadLanes == 0)
                {
                    roadClass = RoadClass.Footway; // paths and track only: the trucks leave them be
                }

                float length = EntityManager.GetComponentData<RoadSegment>(e).Length;
                entities[count] = e;
                RoadSnowSession.Cells.TryGetValue(e, out cells[count]);
                m_Users.TryGetValue(e, out int users);
                roads[count] = new RoadSnowRoad
                {
                    Class = roadClass,
                    Lanes = Math.Max(1, roadLanes),
                    LaneKm = length * Math.Max(1, roadLanes) / 1000f,
                    Users = users,
                };
                count++;
            }

            SkyNow sky = SkySession.SkyAt(calendarMs);
            float sun = WeatherEffects.SolarIrradiance(sky.Sun.ElevationDegrees, w.CloudCover);

            var work = new WinterWork();
            WinterServiceLevel level = RoadSnowSession.Level;
            for (int h = 0; h < hours; h++)
            {
                WinterWork one = RoadSnow.Step(cells, roads, count, w, sun, level);
                work.Ploughed += one.Ploughed;
                work.Gritted += one.Gritted;
                work.PloughedLaneKm += one.PloughedLaneKm;
                work.GrittedLaneKm += one.GrittedLaneKm;
                work.TruckHours += one.TruckHours;
                work.CostCents += one.CostCents;
            }

            var keep = new Dictionary<Entity, RoadSnowCell>();
            var loss = new Dictionary<Entity, short>();
            for (int i = 0; i < count; i++)
            {
                if (!cells[i].IsClear)
                {
                    keep[entities[i]] = cells[i];
                }

                int permille = RoadSnow.SpeedLossPermille(cells[i], w);
                if (permille > 0)
                {
                    loss[entities[i]] = (short)permille;
                }
            }

            RoadSnowSession.Set(keep, loss);
            RoadSnowSession.LastWork = work;
            if (work.CostCents > 0)
            {
                EconomySession.Current?.Budget?.Pay("upkeep:" + FleetId, work.CostCents);
            }
        }
    }
}
