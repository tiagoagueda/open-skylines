using OpenSquare.Core;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Roads;
using OpenSquare.Core.Saving;
using OpenSquare.Core.Services;
using OpenSquare.Core.Terrain;
using OpenSquare.Core.Terrain.Layers;
using OpenSquare.Core.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSquare.Simulation.Zoning
{
    /// <summary>
    /// Keeps the map's land value layer (<see cref="LandValue"/>, issue #109)
    /// worked out from the city, and answers what a plot is worth. It is
    /// rebuilt the first time it is read after the roads or the service
    /// buildings (placed, moved or removed) change or a new calendar month
    /// starts. New buildings do not rebuild it (they change only the demand,
    /// read then). Inputs gathered here: road points (not tunnels or
    /// viaducts), service buildings' quality and leisure points (by building
    /// id), parks and nature from the land-use plan, water, ground height,
    /// and the city's demand for space; the noise, air, tree cover and
    /// walkability layers are read by name in <see cref="LandValue.Build"/>.
    ///
    /// <para>Saved with what it was built from (<see cref="LandValueSaveSection"/>),
    /// so a loaded game goes on with the very same values and rebuilds on the
    /// same tick as the game that was never saved: rebuilding at load would
    /// read that moment's noise, air and demand instead of those it was built
    /// from. The rebuild key is made only of restored state (the road
    /// network's version, a hash of the service buildings, the month). Main thread.</para>
    /// </summary>
    public static class LandValueSession
    {
        static TerrainMap s_Map;
        static NumberLayer s_Layer;
        static World s_World;
        static uint s_Roads;
        static ulong s_Services;
        static long s_Month = long.MinValue;
        static bool s_Built;

        // The service hash, worked out again only when the buildings' version moves (placing or removing bumps it).
        static World s_HashWorld;
        static uint s_HashVersion;
        static ulong s_Hash;

        /// <summary>Changes every time the layer is rebuilt or loaded, for caches of rents and values.</summary>
        public static uint Revision { get; private set; }

        /// <summary>The layer, brought up to date; null without a map.</summary>
        public static NumberLayer Layer(EntityManager em)
        {
            if (!MapSession.HasMap) return null;
            TerrainMap map = MapSession.Current;
            uint roads = RoadVersion(em);
            ulong services = ServiceHash(em);
            long month = Month(em);
            NumberLayer layer = map.NumberLayers.Get(LandValue.LayerName);
            if (s_Built && s_Map == map && layer != null && layer == s_Layer && s_World == em.World
                && roads == s_Roads && services == s_Services && month == s_Month)
            {
                return s_Layer;
            }

            s_Map = map;
            s_Roads = roads;
            s_Services = services;
            s_World = em.World;
            s_Month = month;
            s_Built = true;
            s_Layer = LandValue.Build(map.NumberLayers, Gather(em, map));
            Revision++;
            return s_Layer;
        }

        // What Explain reads, gathered once for each rebuild of the layer: for the panels only, never read by the simulation.
        static LandValueSources s_Explained;
        static uint s_ExplainedRevision;
        static World s_ExplainedWorld;
        static TerrainMap s_ExplainedMap;

        /// <summary>
        /// Why the square of half side <paramref name="halfMetres"/> about
        /// <paramref name="centre"/> is worth what it is (issue #750); null
        /// without a map. For the panels: it never rebuilds the layer, so
        /// looking changes nothing the city computes. Noise, air, trees and
        /// crime are read as they are now, the rest as gathered since the last
        /// rebuild, so it can differ a little from the month's map.
        /// </summary>
        public static LandValueExplanation Explain(EntityManager em, float2 centre, float halfMetres)
        {
            if (!MapSession.HasMap) return null;
            TerrainMap map = MapSession.Current;
            if (s_Explained == null || s_ExplainedRevision != Revision || s_ExplainedWorld != em.World || s_ExplainedMap != map)
            {
                s_Explained = Gather(em, map);
                s_ExplainedRevision = Revision;
                s_ExplainedWorld = em.World;
                s_ExplainedMap = map;
            }

            LandValueExplanation why = LandValue.Explain(map.NumberLayers, s_Explained, centre.x, centre.y, halfMetres);
            AddNuisances(why, em.World, centre, halfMetres);
            return why;
        }

        /// <summary>
        /// The nuisances that scale a plot's value but are not in the layer
        /// (issue #829): sewage and floods, uncollected waste, a waste facility
        /// and a tanker terminal's safety distance, each averaged over a
        /// 3 by 3 grid of the square, as things stand now.
        /// </summary>
        static void AddNuisances(LandValueExplanation why, World world, float2 centre, float halfMetres)
        {
            if (why == null || why.Places == 0) return;
            int steps = halfMetres <= 4f ? 1 : 3;
            long sewage = 0, waste = 0, facility = 0, hazard = 0;
            int count = 0;
            for (int j = 0; j < steps; j++)
            {
                for (int i = 0; i < steps; i++)
                {
                    float x = centre.x + (steps == 1 ? 0f : (i - 1) * halfMetres * 0.66f);
                    float z = centre.y + (steps == 1 ? 0f : (j - 1) * halfMetres * 0.66f);
                    sewage += Utilities.SanitationSession.LandValuePermille(new float3(x, 0f, z));
                    waste += WasteRules.LandValuePermille(Services.WasteCollectionSystem.Of(world)?.NuisanceAt(x, z) ?? 0);
                    facility += WasteFacilityRules.LandValuePermille(Services.WasteFacilitySystem.NuisanceAt(world, x, z));
                    hazard += Transport.TankerSession.LandValuePermilleAt(x, z);
                    count++;
                }
            }

            LandValue.AddMultiplier(why, LandValueFactorKind.Sewage, (int)(sewage / count));
            LandValue.AddMultiplier(why, LandValueFactorKind.Waste, (int)(waste / count));
            LandValue.AddMultiplier(why, LandValueFactorKind.WasteFacility, (int)(facility / count));
            LandValue.AddMultiplier(why, LandValueFactorKind.Tanker, (int)(hazard / count));
        }

        /// <summary>FNV-1a of the service buildings' ids, types and places, in id order: what a load restores exactly.</summary>
        static ulong ServiceHash(EntityManager em)
        {
            uint version = Services.ServiceBuildings.Version(em);
            if (s_HashWorld == em.World && s_HashVersion == version) return s_Hash;
            ulong h = 14695981039346656037UL;
            void Mix(uint v)
            {
                for (int b = 0; b < 4; b++)
                {
                    h ^= (v >> (8 * b)) & 0xFF;
                    h *= 1099511628211UL;
                }
            }

            foreach (ServicePoint p in Services.ServiceBuildings.Points(em))
            {
                Mix((uint)p.Id);
                Mix(p.TypeKey);
                Mix(math.asuint(p.X));
                Mix(math.asuint(p.Z));
            }

            s_HashWorld = em.World;
            s_HashVersion = version;
            s_Hash = h;
            return h;
        }

        /// <summary>Writes the layer and what it was built from; nothing (a flag) when it has not been built for this map and world.</summary>
        internal static void Write(EntityManager em, System.IO.BinaryWriter o)
        {
            bool built = s_Built && MapSession.HasMap && s_Map == MapSession.Current && s_World == em.World && s_Layer != null
                && MapSession.Current.NumberLayers.Get(LandValue.LayerName) == s_Layer;
            o.Write(built);
            if (!built) return;
            o.Write(s_Roads);
            o.Write(s_Services);
            o.Write(s_Month);
            s_Layer.Write(o);
        }

        /// <summary>Takes back the layer and its key as saved; without them it is rebuilt when first read.</summary>
        internal static void Read(EntityManager em, System.IO.BinaryReader i)
        {
            s_Built = false;
            if (!i.ReadBoolean()) return;
            uint roads = i.ReadUInt32();
            ulong services = i.ReadUInt64();
            long month = i.ReadInt64();
            NumberLayer.Header header = NumberLayer.ReadHeader(i);
            if (!MapSession.HasMap)
            {
                // No map to put it on: skip its tiles.
                int tiles = i.ReadInt32();
                for (int n = 0; n < tiles; n++) i.BaseStream.Seek(4L + 4L * NumberLayer.TileCells, System.IO.SeekOrigin.Current);
                return;
            }

            NumberLayer layer = LandValue.Layer(MapSession.Current.NumberLayers);
            layer.ReadCells(i, header);
            s_Map = MapSession.Current;
            s_World = em.World;
            s_Layer = layer;
            s_Roads = roads;
            s_Services = services;
            s_Month = month;
            s_Built = true;
            Revision++;
        }

        /// <summary>Forgets the layer: rebuilt when next read (a save from before land value).</summary>
        internal static void Forget() => s_Built = false;

        /// <summary>
        /// A plot's value against an ordinary one, thousandths (1000 ordinary):
        /// the land value layer's mean over the plot, times what sewage
        /// problems and floods take off there (<see cref="Utilities.SanitationSession.LandValuePermille"/>),
        /// uncollected waste at the building (<see cref="WasteRules.LandValuePermille"/>, issue #283)
        /// a smelly waste facility nearby (<see cref="WasteFacilityRules.LandValuePermille"/>, issue #284)
        /// and a tanker terminal's safety distance (<see cref="Transport.TankerSession.LandValuePermilleAt"/>, issue #428).
        /// </summary>
        public static int PlotPermille(EntityManager em, in Rect2 footprint) => PlotPermille(Layer(em), footprint);

        /// <summary><see cref="PlotPermille(EntityManager, in Rect2)"/> with the layer already fetched (once for a loop over buildings).</summary>
        public static int PlotPermille(NumberLayer layer, in Rect2 footprint)
        {
            float2 c = footprint.Centre;
            float r = math.max(4f, math.cmax(footprint.HalfSize));
            int place = LandValue.PlotPermille(layer, new LayerArea(c.x - r, c.y - r, c.x + r, c.y + r));
            int nuisance = Utilities.SanitationSession.LandValuePermille(new float3(c.x, 0f, c.y));
            // Uncollected waste piled up at the building (issue #283).
            int waste = WasteRules.LandValuePermille(Services.WasteCollectionSystem.Of(s_World)?.NuisanceAt(c.x, c.y) ?? 0);
            // The smell and noise of a waste facility nearby (issue #284).
            int facility = WasteFacilityRules.LandValuePermille(Services.WasteFacilitySystem.NuisanceAt(s_World, c.x, c.y));
            // Inside a tanker jetty's or tank farm's safety distance (issue #428).
            int hazard = Transport.TankerSession.LandValuePermilleAt(c.x, c.y);
            return (int)LandValue.Scale(LandValue.Scale(LandValue.Scale(LandValue.Scale(place, nuisance), waste), facility), hazard);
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

        static LandValueSources Gather(EntityManager em, TerrainMap map)
        {
            var sources = new LandValueSources();

            // Roads on the ground: a viaduct or a tunnel gives the land beside it no access.
            using (EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>()))
            using (NativeArray<RoadSegment> segments = q.ToComponentDataArray<RoadSegment>(Allocator.Temp))
            {
                foreach (RoadSegment s in segments)
                {
                    int steps = math.max(1, (int)math.ceil(s.Length / LandValue.RoadStepMetres));
                    for (int k = 0; k <= steps; k++)
                    {
                        float3 p = s.Curve.Position(k / (float)steps);
                        float ground = map.HeightAt(p.xz);
                        if (math.abs(p.y - ground) > 6f) continue;
                        sources.RoadPoints.Add((p.x, p.z));
                    }
                }
            }

            // Services that make life better, by building id.
            ServiceRegistry registry = ServiceRegistry.Current;
            foreach (ServicePoint p in Services.ServiceBuildings.Points(em))
            {
                ServiceType type = registry?.Find(p.TypeKey);
                // Parks and squares (issue #294) count as green near by, open or not.
                if (type != null && type.PointsOf(ServiceEffects.GreenSpace) > 0) sources.GreenPoints.Add((p.X, p.Z));
                if (!p.Open || type == null) continue;
                int points = type.PointsOf(ServiceEffects.Quality) + type.PointsOf(ServiceEffects.Leisure);
                if (points <= 0) continue;
                float staffing = math.clamp(p.StaffingBp, 0, 10000) / 10000f;
                sources.Amenities.Add(new LandValueAmenity { X = p.X, Z = p.Z, RadiusMetres = math.min(type.RangeMetres, 2000), Points = points * staffing });
            }

            CategoryLayer plan = map.LandUsePlan;
            sources.Ground = (x, z) =>
            {
                var xz = new float2(x, z);
                if (map.IsWater(xz)) return LandValueGround.Water;
                if (plan == null) return LandValueGround.Other;
                var use = (LandUse)plan.At(xz);
                return use == LandUse.Park || use == LandUse.Natural || use == LandUse.Protected ? LandValueGround.Green : LandValueGround.Other;
            };
            sources.Height = (x, z) => map.HeightAt(new float2(x, z));

            // Demand for space: the mean of homes' and premises' (from vacancy, as developers see it).
            var finished = new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Building>() },
                None = new[] { ComponentType.ReadOnly<UnderConstruction>(), ComponentType.ReadOnly<UnderDemolition>() },
            };
            using (EntityQuery q = em.CreateEntityQuery(finished))
            using (NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp))
            using (NativeArray<Building> buildings = q.ToComponentDataArray<Building>(Allocator.Temp))
            {
                if (entities.Length > 0)
                {
                    RedevelopmentSystem.Demand(em, entities, buildings, out int housing, out int business);
                    sources.DemandPermille = (housing + business) / 2;
                }
            }

            return sources;
        }

#if UNITY_5_3_OR_NEWER
        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Map = null;
            s_World = null;
            s_HashWorld = null;
            s_Layer = null;
            s_Explained = null;
            s_ExplainedWorld = null;
            s_ExplainedMap = null;
            s_Built = false;
            s_Month = long.MinValue;
        }
#endif
    }

    /// <summary>
    /// The land value layer and the key it was built with (issue #109), so a
    /// loaded game does not rebuild it from other inputs than the game that was
    /// never saved (see <see cref="LandValueSession"/>). Read last, after
    /// every other section, so whatever those read leaves behind is replaced
    /// by the saved values. A save without it rebuilds the layer when first read.
    /// </summary>
    [SaveSection]
    public sealed class LandValueSaveSection : SaveSection
    {
        public override string Id => "zoning.land-value";
        public override int Version => 1;
        public override int Order => 100_000;

        public override void Write(SaveWriter w) => LandValueSession.Write(w.EntityManager, w.Out);

        public override void Read(SaveReader r) => LandValueSession.Read(r.EntityManager, r.In);

        public override void ReadMissing(SaveReader reader) => LandValueSession.Forget();
    }

    /// <summary>
    /// Brings the land value layer up to date at the start of each tick, so it
    /// is rebuilt on the tick a month starts or the roads change (whether or
    /// not anything reads it that day) and the map mode has something to show.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(SimTickBeginGroup))]
    public partial class LandValueSystem : SystemBase
    {
        /// <summary>Lets tests and demos stop the per-tick check (readers still rebuild it when they need it).</summary>
        public static bool Enabled = true;

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            if (!Enabled || !MapSession.HasMap) return;
            CompleteDependency();
            LandValueSession.Layer(EntityManager);
        }
    }
}
