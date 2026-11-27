using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Assets;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Zoning
{
    /// <summary>
    /// Keeps the map's heat island layer (<see cref="HeatIsland"/>, issue #116)
    /// worked out from the city: every building's roof and plot, every road on
    /// the ground, the floor area, the tree cover and green space (#115) and
    /// the water. Derived, never saved: rebuilt the first time it is read after
    /// the roads, the buildings, the greenery or the terrain change, a new
    /// calendar month starts (water levels) or another map opens (so after a
    /// load too). Main thread.
    /// </summary>
    public static class HeatIslandSession
    {
        /// <summary>Share of a plot round its building that is sealed (drives, yards, car parks), against 1 under the roof.</summary>
        public const float PlotSealedShare = 0.35f;

        static World s_World;
        static TerrainMap s_Map;
        static NumberLayer s_Layer;
        static uint s_Roads, s_Buildings, s_Green, s_Terrain;
        static long s_Month = long.MinValue;
        static bool s_Built;

        /// <summary>Changes every time the layer is rebuilt.</summary>
        public static uint Revision { get; private set; }

        /// <summary>
        /// °C the homes of the city are warmer than the country on a still,
        /// clear day, the mean over households (for health: #339's heat deaths).
        /// Worked out with the layer.
        /// </summary>
        public static float HomesDegrees { get; private set; }

        /// <summary><see cref="HomesDegrees"/> with the layer brought up to date first; 0 without a map.</summary>
        public static float HomesDegreesNow(EntityManager em) => Layer(em) == null ? 0f : HomesDegrees;

        /// <summary>The layer, brought up to date; null without a map.</summary>
        public static NumberLayer Layer(EntityManager em)
        {
            if (!MapSession.HasMap) return null;
            TerrainMap map = MapSession.Current;
            GreenCoverSession.Update(em);
            uint roads = RoadVersion(em);
            uint buildings = BuildingPlacement.Version(em);
            uint green = GreenCoverSession.Revision;
            uint terrain = map.DeltaRevision;
            long month = Month(em);
            NumberLayer layer = HeatIsland.Layer(map.NumberLayers);
            if (s_Built && s_World == em.World && s_Map == map && layer == s_Layer && roads == s_Roads && buildings == s_Buildings
                && green == s_Green && terrain == s_Terrain && month == s_Month)
            {
                return s_Layer;
            }

            s_World = em.World;
            s_Map = map;
            s_Layer = layer;
            s_Roads = roads;
            s_Buildings = buildings;
            s_Green = green;
            s_Terrain = terrain;
            s_Month = month;
            s_Built = true;

            var surfaces = new List<HeatIsland.Surface>();
            var floors = new List<HeatIsland.Floors>();
            var homes = new List<HeatIsland.Floors>();
            Buildings(em, surfaces, floors, homes);
            Roads(em, map, surfaces);
            HeatIsland.Rebuild(layer, GreenCover.TreeCover(map.NumberLayers), GreenCover.GreenSpace(map.NumberLayers),
                (x, z) => map.IsWater(new float2(x, z)), surfaces, floors);
            HomesDegrees = HeatIsland.MeanAtHomes(layer, homes);
            Revision++;
            return layer;
        }

        /// <summary>The weather now as a street at (<paramref name="x"/>, <paramref name="z"/>) feels it: warmer by the island there.</summary>
        public static float DegreesAt(EntityManager em, float x, float z, in WeatherState weather) =>
            HeatIsland.DegreesAt(Layer(em), x, z, HeatIsland.WeatherFactor(weather));

        /// <summary>Roofs and plots (by persistent id), their floor area, and the households living there.</summary>
        static void Buildings(EntityManager em, List<HeatIsland.Surface> surfaces, List<HeatIsland.Floors> floors, List<HeatIsland.Floors> homes)
        {
            var standing = new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Building>() },
                None = new[] { ComponentType.ReadOnly<UnderDemolition>() },
            };
            using EntityQuery query = em.CreateEntityQuery(standing);
            using NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp);
            // Rebuild sorts the surfaces by position, so the query's order does not matter.
            for (int i = 0; i < buildings.Length; i++)
            {
                Building b = buildings[i];
                Rect2 roof = b.Footprint;
                bool hasRoof = roof.HalfSize.x > 0f && roof.HalfSize.y > 0f;
                Rect2 plot = b.Plot;
                bool hasPlot = plot.HalfSize.x > 0f && plot.HalfSize.y > 0f;
                if (hasPlot)
                {
                    surfaces.Add(Surface(plot, hasRoof ? PlotSealedShare : 1f));
                }

                if (hasRoof)
                {
                    surfaces.Add(Surface(roof, hasPlot ? 1f - PlotSealedShare : 1f));
                }

                float2 c = hasRoof ? roof.Centre : plot.Centre;
                if (b.FloorArea > 0f) floors.Add(new HeatIsland.Floors(c.x, c.y, b.FloorArea));
                if (b.Homes > 0) homes.Add(new HeatIsland.Floors(c.x, c.y, b.Homes));
            }
        }

        static HeatIsland.Surface Surface(in Rect2 r, float share) =>
            new HeatIsland.Surface(r.Centre.x, r.Centre.y, r.Forward.x, r.Forward.y, r.HalfSize.x, r.HalfSize.y, share);

        /// <summary>Roads on the ground, in straight pieces of up to 40 m: not in tunnels, not on viaducts (they shade, not seal).</summary>
        static void Roads(EntityManager em, TerrainMap map, List<HeatIsland.Surface> surfaces)
        {
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>());
            using NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp);
            using NativeArray<RoadSegment> segments = q.ToComponentDataArray<RoadSegment>(Allocator.Temp);
            for (int i = 0; i < segments.Length; i++)
            {
                RoadSegment s = segments[i];
                float half = SegmentCrossSection.HalfWidth(em, entities[i]);
                int pieces = math.clamp((int)math.ceil(s.Length / 40f), 1, 64);
                float3 from = s.Curve.Position(0f);
                for (int p = 1; p <= pieces; p++)
                {
                    float3 to = s.Curve.Position(p / (float)pieces);
                    float3 mid = s.Curve.Position((p - 0.5f) / pieces);
                    if (math.abs(mid.y - map.HeightAt(mid.xz)) <= 6f)
                    {
                        surfaces.Add(HeatIsland.Surface.Strip(from.x, from.z, to.x, to.z, half));
                    }

                    from = to;
                }
            }
        }

        static uint RoadVersion(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(typeof(RoadNetwork));
            return q.TryGetSingleton(out RoadNetwork n) ? n.Version : 0u;
        }

        static long Month(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(typeof(SimClock));
            return q.TryGetSingleton(out SimClock clock) ? GameCalendar.MonthNumber(clock.CalendarMs) : 0L;
        }

        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_World = null;
            s_Map = null;
            s_Layer = null;
            s_Built = false;
            s_Month = long.MinValue;
            HomesDegrees = 0f;
        }
    }

    /// <summary>Brings the heat island up to date each tick after the greenery, so the map mode and readers find it current.</summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(GreenCoverSystem))]
    public partial class HeatIslandSystem : SystemBase
    {
        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            if (!MapSession.HasMap) return;
            CompleteDependency();
            HeatIslandSession.Layer(EntityManager);
        }
    }
}
