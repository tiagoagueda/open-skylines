using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Underground;
using OpenSkylines.Simulation.Roads;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Vector3 = System.Numerics.Vector3;

namespace OpenSkylines.Simulation.Underground
{
    /// <summary>
    /// Tunnels take time to build (<see cref="TunnelConstruction"/>): a tunnel
    /// is laid at once but stays closed to traffic until its works are done,
    /// <see cref="RoadTunnel.WorksDays"/> after <see cref="RoadTunnel.WorksStartMs"/>
    /// on the calendar, and a cut and cover tunnel closes the roads over it
    /// meanwhile. Closed segments keep their lanes but as roadworks
    /// (<see cref="LaneType.Construction"/>, which nobody uses), read by the
    /// lane network (<see cref="Closed"/>); this system opens each tunnel when
    /// its time comes and rebuilds the lanes. Deterministic: segments in entity
    /// order, checked by the calendar.
    /// </summary>
    /// <remarks>
    /// The lane network reads every closure through <see cref="Simulation.Roads.RoadWorksSystem.Closures"/>,
    /// which adds these to the works on ordinary roads (#152: roads being built,
    /// rebuilds, repairs).
    /// </remarks>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(SimTickBeginGroup))]
    [UpdateBefore(typeof(LaneNetworkSystem))]
    public partial class TunnelConstructionSystem : SystemBase
    {
        EntityQuery m_Tunnels;

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            m_Tunnels = GetEntityQuery(ComponentType.ReadOnly<RoadSegment>(), ComponentType.ReadWrite<RoadTunnel>());
            RequireForUpdate(m_Tunnels);
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            if (!clock.StartedNewDay && clock.Tick % SimConstants.TicksPerSecond != 0)
            {
                return;
            }

            CompleteDependency();
            Run(EntityManager, clock.CalendarMs);
        }

        /// <summary>
        /// When works on a tunnel laid now start and how long they take: from
        /// now, for <paramref name="days"/>; none (open at once) in the scenario
        /// editor, with the instant-construction cheat, or without a calendar.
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
            if (q.IsEmpty)
            {
                return;
            }

            startMs = q.GetSingleton<SimClock>().CalendarMs;
            worksDays = ConstructionSpeeds.Days(days, GameSetup.Current.ConstructionSpeed);
        }

        /// <summary>The calendar time works on a tunnel end.</summary>
        public static long EndMs(in RoadTunnel t) => t.WorksStartMs + t.WorksDays * GameCalendar.MsPerDay;

        /// <summary>
        /// One check: opens the tunnels whose works are done, rebuilding the
        /// lane network so traffic uses them. Returns how many segments opened.
        /// </summary>
        public static int Run(EntityManager em, long nowMs)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>(), ComponentType.ReadWrite<RoadTunnel>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            var sorted = new List<Entity>(entities.Length);
            foreach (Entity e in entities) sorted.Add(e);
            sorted.Sort((a, b) => a.Index.CompareTo(b.Index));

            int opened = 0;
            float3? at = null;
            Entity node = Entity.Null;
            foreach (Entity e in sorted)
            {
                RoadTunnel t = em.GetComponentData<RoadTunnel>(e);
                if (!t.UnderConstruction || nowMs < EndMs(t))
                {
                    continue;
                }

                t.WorksDays = 0;
                em.SetComponentData(e, t);
                RoadSegment s = em.GetComponentData<RoadSegment>(e);
                at ??= s.Curve.Position(0.5f);
                node = s.Start;
                opened++;
            }

            if (opened > 0)
            {
                // Bumps the road network's version: the lanes are rebuilt with the tunnel open.
                RoadNetworkEditor.Touch(em, node);
                NotificationFeed.Post(nowMs, NotificationArea.Transport, Importance.Notable, Translations.T("Tunnel open"),
                    Translations.T("The works are done and traffic can use it."), at);
            }

            return opened;
        }

        /// <summary>
        /// The road segments closed to traffic now: tunnels under construction,
        /// and the roads over a cut and cover tunnel being built (within the
        /// box, its walls and the site either side, and above the tunnel's road).
        /// In entity order. Empty when nothing is being built.
        /// </summary>
        public static HashSet<Entity> Closed(EntityManager em)
        {
            var closed = new HashSet<Entity>();
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>(), ComponentType.ReadOnly<RoadTunnel>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            List<(Entity segment, Vector3[] line, float halfWidth)> trenches = null;
            foreach (Entity e in entities)
            {
                RoadTunnel t = em.GetComponentData<RoadTunnel>(e);
                if (!t.UnderConstruction)
                {
                    continue;
                }

                closed.Add(e);
                if (TunnelConstruction.ClosesSurface(t.Method))
                {
                    float3[] profile = RoadGrading.CurveProfile(em.GetComponentData<RoadSegment>(e).Curve);
                    var line = new Vector3[profile.Length];
                    for (int k = 0; k < profile.Length; k++) line[k] = new Vector3(profile[k].x, profile[k].y, profile[k].z);
                    float half = UndergroundTunnels.Width(SegmentCrossSection.HalfWidth(em, e)) * 0.5f + TunnelConstruction.SiteMargin;
                    (trenches ??= new List<(Entity, Vector3[], float)>()).Add((e, line, half));
                }
            }

            if (trenches == null)
            {
                return closed;
            }

            // The roads over the trenches.
            using EntityQuery roads = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>());
            using NativeArray<Entity> all = roads.ToEntityArray(Allocator.Temp);
            foreach (Entity e in all)
            {
                if (closed.Contains(e))
                {
                    continue;
                }

                RoadSegment s = em.GetComponentData<RoadSegment>(e);
                float own = SegmentCrossSection.HalfWidth(em, e);
                float3[] profile = RoadGrading.CurveProfile(s.Curve);
                bool over = false;
                foreach (var (_, line, half) in trenches)
                {
                    for (int k = 0; k < profile.Length && !over; k++)
                    {
                        over = TunnelConstruction.Over(line, half + own, new Vector3(profile[k].x, profile[k].y, profile[k].z));
                    }

                    if (over) break;
                }

                if (over)
                {
                    closed.Add(e);
                }
            }

            return closed;
        }

        /// <summary>
        /// A tunnel segment's construction now. Its length is the whole tunnel's,
        /// the segments under the same works joined end to end underground.
        /// </summary>
        public static TunnelConstructionState State(EntityManager em, Entity segment, long nowMs)
        {
            RoadTunnel t = em.GetComponentData<RoadTunnel>(segment);
            if (!t.UnderConstruction)
            {
                return TunnelConstruction.At(t.Method, em.GetComponentData<RoadSegment>(segment).Length, 0, 0.0);
            }

            double elapsed = (nowMs - t.WorksStartMs) / (double)GameCalendar.MsPerDay;
            return TunnelConstruction.At(t.Method, TunnelLength(em, segment), t.WorksDays, elapsed, GameSetup.Current.ConstructionSpeed);
        }

        /// <summary>The length of the tunnel a segment is part of: the tunnel segments under the same works joined to it.</summary>
        static float TunnelLength(EntityManager em, Entity segment)
        {
            RoadTunnel works = em.GetComponentData<RoadTunnel>(segment);
            var seen = new HashSet<Entity> { segment };
            var open = new Stack<Entity>();
            open.Push(segment);
            float length = 0f;
            while (open.Count > 0)
            {
                Entity e = open.Pop();
                RoadSegment s = em.GetComponentData<RoadSegment>(e);
                length += s.Length;
                foreach (Entity n in new[] { s.Start, s.End })
                {
                    if (!em.HasBuffer<NodeSegment>(n)) continue;
                    DynamicBuffer<NodeSegment> arms = em.GetBuffer<NodeSegment>(n, isReadOnly: true);
                    for (int i = 0; i < arms.Length; i++)
                    {
                        Entity next = arms[i].Segment;
                        if (seen.Contains(next) || !em.HasComponent<RoadTunnel>(next)) continue;
                        RoadTunnel other = em.GetComponentData<RoadTunnel>(next);
                        if (other.WorksStartMs != works.WorksStartMs || other.WorksDays != works.WorksDays) continue;
                        seen.Add(next);
                        open.Push(next);
                    }
                }
            }

            return length;
        }
    }
}
