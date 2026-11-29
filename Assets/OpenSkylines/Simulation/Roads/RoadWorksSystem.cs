using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.Underground;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Roads
{
    /// <summary>
    /// Road works over time (#152). A new road is laid at once but stays closed
    /// until it is built (<see cref="RoadWorksRules.BuildDays"/>: by its length,
    /// kind, earthworks, ground and viaducts); works on a built road (a rebuild,
    /// repairs) close it, or half of it at a time when phased. Every closure the
    /// lane network applies goes through <see cref="Closures"/>: these works and
    /// tunnels being dug (<see cref="TunnelConstructionSystem"/>). Closed strips
    /// keep their place but as roadworks (<see cref="LaneType.Construction"/>),
    /// which nobody uses. This system moves phased works on to their second
    /// half and ends works when their time comes, rebuilding the lanes.
    /// Deterministic: segments in entity order, checked by the calendar.
    /// </summary>
    /// <remarks>
    /// Other works (repairs of worn roads, #154; bridge inspections and repairs, #153, <see cref="BridgeUpkeepSystem"/>) start with
    /// <see cref="Start"/> and are closed and saved the same way.
    /// </remarks>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(SimTickBeginGroup))]
    [UpdateBefore(typeof(LaneNetworkSystem))]
    public partial class RoadWorksSystem : SystemBase
    {
        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            RequireForUpdate(GetEntityQuery(ComponentType.ReadOnly<RoadSegment>(), ComponentType.ReadWrite<RoadWorks>()));
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            if (!clock.StartedNewDay && clock.Tick % SimConstants.TicksPerSecond != 0)
            {
                return;
            }

            CompleteDependency();
            if (GameSetup.Current.Has(Cheats.InstantConstruction))
            {
                // The cheat turned on mid-game: everything under way is done.
                FinishAll(EntityManager);
                return;
            }

            Run(EntityManager, clock.CalendarMs);
        }

        /// <summary>
        /// When works asked for now start and how long they take: from now, for
        /// <paramref name="days"/>; none (done at once) in the scenario editor,
        /// with the instant-construction cheat, or without a calendar.
        /// </summary>
        public static void Schedule(EntityManager em, TerraformContext context, int days, out long startMs, out int worksDays)
        {
            startMs = 0;
            worksDays = 0;
            if (days <= 0 || context == TerraformContext.ScenarioEditor || GameSetup.Current.Has(Cheats.InstantConstruction))
            {
                return;
            }

            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            if (q.CalculateEntityCount() != 1)
            {
                return;
            }

            startMs = q.GetSingleton<SimClock>().CalendarMs;
            worksDays = days;
        }

        /// <summary>
        /// Starts works of <paramref name="days"/> on a segment, if the context
        /// takes time (<see cref="Schedule"/>). Works already under way there
        /// carry on, ending at the later of the two; they stay phased only if
        /// both are. Returns whether the segment is now under works. The caller
        /// commits the road network (<see cref="RoadNetworkEditor.Touch"/>) so
        /// the lanes close.
        /// </summary>
        public static bool Start(EntityManager em, Entity segment, RoadWorksKind kind, int days, bool phased, TerraformContext context)
        {
            if (!em.Exists(segment) || !em.HasComponent<RoadSegment>(segment))
            {
                return false;
            }

            // Building and rebuilding go at the game's construction speed (#633); repairs and inspections keep their time.
            if (kind == RoadWorksKind.Construction || kind == RoadWorksKind.Rebuild)
            {
                days = ConstructionSpeeds.Days(days, GameSetup.Current.ConstructionSpeed);
            }

            Schedule(em, context, days, out long startMs, out int worksDays);
            if (worksDays <= 0)
            {
                return em.HasComponent<RoadWorks>(segment);
            }

            var works = new RoadWorks { Kind = kind, StartMs = startMs, Days = worksDays, Phased = phased };
            if (em.HasComponent<RoadWorks>(segment))
            {
                RoadWorks under = em.GetComponentData<RoadWorks>(segment);
                long end = math.max(under.EndMs, works.EndMs);
                under.Days = (int)((end - under.StartMs + GameCalendar.MsPerDay - 1) / GameCalendar.MsPerDay);
                under.Phased &= phased;
                under.Phase = under.PhaseAt(startMs);
                em.SetComponentData(segment, under);
                return true;
            }

            em.AddComponentData(segment, works);
            return true;
        }

        /// <summary>
        /// One check: moves phased works on to their second half and ends the
        /// works that are done, rebuilding the lane network when anything
        /// changed. Returns how many segments' works ended.
        /// </summary>
        public static int Run(EntityManager em, long nowMs)
        {
            List<Entity> sorted = Sorted(em);
            int built = 0, ended = 0;
            bool changed = false;
            float3? at = null;
            Entity node = Entity.Null;
            foreach (Entity e in sorted)
            {
                RoadWorks w = em.GetComponentData<RoadWorks>(e);
                if (nowMs >= w.EndMs)
                {
                    RoadSegment s = em.GetComponentData<RoadSegment>(e);
                    at ??= s.Curve.Position(0.5f);
                    node = s.Start;
                    em.RemoveComponent<RoadWorks>(e);
                    if (w.Kind == RoadWorksKind.Construction) built++;
                    else ended++;
                    changed = true;
                    continue;
                }

                byte phase = w.PhaseAt(nowMs);
                if (phase != w.Phase)
                {
                    w.Phase = phase;
                    em.SetComponentData(e, w);
                    node = em.GetComponentData<RoadSegment>(e).Start;
                    changed = true;
                }
            }

            if (changed)
            {
                // Bumps the road network's version: the lanes are rebuilt with the works' new closures.
                RoadNetworkEditor.Touch(em, node);
            }

            if (built > 0)
            {
                NotificationFeed.Post(nowMs, NotificationArea.Transport, Importance.Info, Translations.T("Road open"),
                    Translations.T("The road works are done and traffic can use the new road."), at);
            }
            else if (ended > 0)
            {
                NotificationFeed.Post(nowMs, NotificationArea.Transport, Importance.Info, Translations.T("Roadworks finished"),
                    Translations.T("The road is open again."), at);
            }

            return built + ended;
        }

        /// <summary>Ends every works at once (the instant-construction cheat, tests). Returns how many there were.</summary>
        public static int FinishAll(EntityManager em)
        {
            List<Entity> sorted = Sorted(em);
            if (sorted.Count == 0)
            {
                return 0;
            }

            Entity node = em.GetComponentData<RoadSegment>(sorted[0]).Start;
            foreach (Entity e in sorted)
            {
                em.RemoveComponent<RoadWorks>(e);
            }

            RoadNetworkEditor.Touch(em, node);
            return sorted.Count;
        }

        /// <summary>
        /// Every segment closed to traffic now, and how: null when the whole
        /// segment is closed (a road or tunnel being built, works that close it
        /// all, the roads over a cut and cover trench), else which strips of its
        /// cross-section are (phased works). Segments not in it are open.
        /// </summary>
        public static Dictionary<Entity, bool[]> Closures(EntityManager em)
        {
            var closures = new Dictionary<Entity, bool[]>();
            foreach (Entity e in TunnelConstructionSystem.Closed(em))
            {
                closures[e] = null;
            }

            // Tunnels a fire has closed for hours (issue #235).
            foreach (Entity e in TunnelOperationsSystem.ClosedByFire(em))
            {
                closures[e] = null;
            }

            // Roads closed just ahead of a dam's flood (issue #584).
            foreach (Entity e in OpenSkylines.Simulation.Utilities.DamSafetySession.ClosedRoads(em))
            {
                closures[e] = null;
            }

            foreach (Entity e in Sorted(em))
            {
                RoadWorks w = em.GetComponentData<RoadWorks>(e);
                if (closures.TryGetValue(e, out bool[] already) && already == null)
                {
                    continue;
                }

                closures[e] = w.Phased ? ClosedStrips(SegmentCrossSection.Read(em, e), w.Phase) : null;
            }

            return closures;
        }

        /// <summary>The strips of a cross-section phased works close in a phase.</summary>
        public static bool[] ClosedStrips(CrossSection section, int phase)
        {
            int n = section.Lanes.Count;
            var types = new LaneType[n];
            var directions = new LaneDirection[n];
            for (int i = 0; i < n; i++)
            {
                types[i] = section.Lanes[i].Type;
                directions[i] = section.Lanes[i].Direction;
            }

            return RoadWorksRules.ClosedStrips(types, directions, phase);
        }

        /// <summary>
        /// How many metres of a cross-section's width rebuilding it into another
        /// reworks: all of the new one when the strips change in number, else the
        /// strips whose kind, width or surface changes. Speed limits, turn
        /// markings and the lines under the road take no works.
        /// </summary>
        public static float ReworkedWidth(CrossSection from, CrossSection to)
        {
            if (from == null || to == null)
            {
                return 0f;
            }

            if (from.Lanes.Count != to.Lanes.Count)
            {
                return to.TotalWidth;
            }

            float width = 0f;
            for (int i = 0; i < to.Lanes.Count; i++)
            {
                LaneSpec a = from.Lanes[i], b = to.Lanes[i];
                if (a.Type != b.Type || math.abs(a.Width - b.Width) > 0.01f || a.Surface != b.Surface)
                {
                    width += math.max(a.Width, b.Width);
                }
            }

            return width;
        }

        /// <summary>The segments under works, in entity order.</summary>
        static List<Entity> Sorted(EntityManager em)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>(), ComponentType.ReadOnly<RoadWorks>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            var sorted = new List<Entity>(entities.Length);
            foreach (Entity e in entities) sorted.Add(e);
            sorted.Sort((a, b) => a.Index.CompareTo(b.Index));
            return sorted;
        }
    }
}
