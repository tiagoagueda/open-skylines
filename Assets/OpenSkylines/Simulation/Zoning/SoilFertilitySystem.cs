using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Zoning
{
    /// <summary>
    /// Keeps the map's soil fertility layers (<see cref="SoilFertility"/>,
    /// issue #120; docs/design/LAYERS.md) current. Derived layers, rebuilt
    /// the first time they are read after an input changes, so they depend
    /// only on saved state and a loaded game reads what the saved one did:
    /// <list type="bullet">
    /// <item>The natural fertility, when another map opens or the geology,
    /// its scenario overrides, the land-use plan or the climate change. It
    /// reads the ground and water as the map made them (earthworks and
    /// water raised in play do not change it).</item>
    /// <item>The fertility now, when the natural layer, the saved depletion
    /// or the ground contamination change.</item>
    /// </list>
    /// Main thread.
    /// </summary>
    public static class SoilFertilitySession
    {
        static TerrainMap s_Map;
        static NumberLayer s_Natural, s_Fertility, s_Depletion, s_Contamination, s_AshBoost;
        static uint s_Geology, s_Plan, s_Strata, s_WaterTable;
        static Climate s_Climate;
        static GeologyModel s_Model;
        static uint s_NaturalRevision, s_DepletionRevision, s_ContaminationRevision, s_AshBoostRevision;
        static bool s_NaturalBuilt, s_Built;

        /// <summary>Changes every time the fertility layer is rebuilt.</summary>
        public static uint Revision { get; private set; }

        /// <summary>The fertility layer (0 to 1), brought up to date; null without a map.</summary>
        public static NumberLayer Layer() => MapSession.HasMap ? Layer(MapSession.Current) : null;

        /// <summary>The fertility layer of <paramref name="map"/>, brought up to date.</summary>
        public static NumberLayer Layer(TerrainMap map)
        {
            if (map == null) return null;
            NumberLayer natural = Natural(map);
            NumberLayer fertility = SoilFertility.Layer(map.NumberLayers);
            NumberLayer depletion = SoilFertility.ExistingDepletion(map.NumberLayers);
            NumberLayer contamination = GroundContamination.Existing(map.NumberLayers);
            NumberLayer ashBoost = SoilFertility.ExistingAshBoost(map.NumberLayers);   // volcanic ash weathered in (issue #580)
            uint dRev = depletion?.Revision ?? 0u, cRev = contamination?.Revision ?? 0u, aRev = ashBoost?.Revision ?? 0u;
            if (s_Built && fertility == s_Fertility && natural.Revision == s_NaturalRevision && depletion == s_Depletion
                && dRev == s_DepletionRevision && contamination == s_Contamination && cRev == s_ContaminationRevision
                && ashBoost == s_AshBoost && aRev == s_AshBoostRevision)
            {
                return fertility;
            }

            SoilFertility.Rebuild(fertility, natural, depletion, contamination, ashBoost);
            s_AshBoost = ashBoost;
            s_AshBoostRevision = aRev;
            s_Fertility = fertility;
            s_NaturalRevision = natural.Revision;
            s_Depletion = depletion;
            s_DepletionRevision = dRev;
            s_Contamination = contamination;
            s_ContaminationRevision = cRev;
            s_Built = true;
            Revision++;
            return fertility;
        }

        /// <summary>The natural fertility layer of <paramref name="map"/>, brought up to date.</summary>
        public static NumberLayer Natural(TerrainMap map)
        {
            NumberLayer natural = SoilFertility.Natural(map.NumberLayers);
            CategoryLayer geology = map.Geology;
            CategoryLayer plan = map.Layer(LandUsePlan.LayerName);
            CategoryLayer strata = map.Layer(GeologyOverrides.StrataLayerName);
            CategoryLayer waterTable = map.Layer(GeologyOverrides.WaterTableLayerName);
            Climate climate = SkySession.Climate;
            GeologyModel model = MapGeology.Current ?? (s_Map == map && s_Model != null ? s_Model : GeologyLayer.ModelFor(map));
            if (s_NaturalBuilt && s_Map == map && natural == s_Natural && geology.Revision == s_Geology && plan.Revision == s_Plan
                && strata.Revision == s_Strata && waterTable.Revision == s_WaterTable && climate == s_Climate && model == s_Model)
            {
                return natural;
            }

            s_Map = map;
            s_Natural = natural;
            s_Geology = geology.Revision;
            s_Plan = plan.Revision;
            s_Strata = strata.Revision;
            s_WaterTable = waterTable.Revision;
            s_Climate = climate;
            s_Model = model;
            s_NaturalBuilt = true;

            SoilClimate soilClimate = climate == null
                ? SoilClimate.Temperate
                : new SoilClimate(climate.AnnualMeanTemperature, climate.AnnualPrecipitation, climate.StationHeight);
            // Slopes over the cell's own width, on the ground as the map made it.
            float d = SoilFertility.CellMetres * 0.5f;
            SoilFertility.RebuildNatural(natural, (x, z) =>
            {
                var xz = new float2(x, z);
                float ground = map.BaseHeightAt(xz);
                float surface = map.WaterSurfaceAt(xz);
                if (!float.IsNaN(surface) && surface > ground + 0.05f) return new SoilGround(GeologyUnit.Unknown, 0, 0f, 0f, ground, true);
                float hx = map.BaseHeightAt(xz + new float2(d, 0f)) - map.BaseHeightAt(xz - new float2(d, 0f));
                float hz = map.BaseHeightAt(xz + new float2(0f, d)) - map.BaseHeightAt(xz - new float2(0f, d));
                float grade = (float)Math.Sqrt(hx * hx + hz * hz) / (2f * d);
                GroundColumn column = model.ColumnAt(x, z);
                return new SoilGround(column.Unit, plan.At(xz), grade, column.OriginalSurfaceY - column.WaterTableY, ground, false);
            }, soilClimate);
            return natural;
        }

        /// <summary>The fertility at a point now, 0 to 1 (0 without a map).</summary>
        public static float At(float x, float z)
        {
            NumberLayer layer = Layer();
            return layer == null ? 0f : layer.Sample(x, z);
        }

        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Map = null;
            s_Natural = s_Fertility = s_Depletion = s_Contamination = s_AshBoost = null;
            s_Climate = null;
            s_Model = null;
            s_NaturalBuilt = s_Built = false;
            Revision = 0;
        }
    }

    /// <summary>
    /// Farming wears the soil (issue #120; <see cref="SoilFertility"/>). Once a
    /// calendar month the saved <c>soil-depletion</c> layer takes a month of
    /// wear from every use of the ground and recovers a little everywhere
    /// (fallow), then the fertility layer is brought up to date. Uses:
    /// <list type="bullet">
    /// <item>Finished, not abandoned buildings with farm floor, over their
    /// plot, at <see cref="SoilFertility.FarmWearPerYear"/> times the farming
    /// share of their floor.</item>
    /// <item>Whatever farming (#310's fields and crops, <c>FarmingSystem</c>:
    /// each field at its crop's wear, the farm's plot then left out through
    /// <see cref="PlotWornByFields"/>) or a mod adds through
    /// <see cref="Providers"/>.</item>
    /// </list>
    /// The layer is saved by <c>core.number-layers</c>; this system keeps no
    /// state of its own. Developers of farms read the fertility
    /// (<see cref="DevelopmentPermille"/>, in <see cref="DevelopmentSystem"/>).
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(GroundContaminationSystem))]
    public partial class SoilFertilitySystem : SystemBase
    {
        /// <summary>Lets tests stop it.</summary>
        public static bool Enabled = true;

        /// <summary>
        /// Other uses of the soil, gathered each month (fields with their crops'
        /// own wear, pasture, rested or manured ground with a negative rate).
        /// Order does not matter: <see cref="SoilFertility.StepMonth"/> sorts
        /// them; give each a persistent id.
        /// </summary>
        public static readonly List<Action<EntityManager, List<SoilUse>>> Providers = new List<Action<EntityManager, List<SoilUse>>>();

        /// <summary>
        /// Farm buildings (by persistent id) whose plot is worn through its
        /// fields instead (#310's <c>FarmingSystem</c>, a provider above): the
        /// plot is then left out of <see cref="Farms"/>. Null: none.
        /// </summary>
        public static Func<ulong, bool> PlotWornByFields;

        /// <summary>Uses applied last month (for the console).</summary>
        public static int LastUses { get; private set; }

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            if (!Enabled || !clock.StartedNewMonth || !MapSession.HasMap) return;
            CompleteDependency();
            Run(EntityManager, MapSession.Current);
        }

        /// <summary>One month of wear and recovery on <paramref name="map"/>, then the fertility brought up to date. Returns the uses applied.</summary>
        public static int Run(EntityManager em, TerrainMap map)
        {
            var uses = new List<SoilUse>();
            Gather(em, uses);
            NumberLayer depletion = SoilFertility.ExistingDepletion(map.NumberLayers);
            // Nothing farmed and nothing to recover: do not make the layer at all.
            if (uses.Count == 0 && depletion == null)
            {
                LastUses = 0;
            }
            else
            {
                depletion ??= SoilFertility.Depletion(map.NumberLayers);
                LastUses = SoilFertility.StepMonth(depletion, uses);
            }

            SoilFertilitySession.Layer(map);
            return LastUses;
        }

        /// <summary>Every use of the soil in the city now.</summary>
        public static void Gather(EntityManager em, List<SoilUse> uses)
        {
            Farms(em, uses);
            foreach (Action<EntityManager, List<SoilUse>> provider in Providers) provider(em, uses);
        }

        static void Farms(EntityManager em, List<SoilUse> uses)
        {
            var finished = new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<PersistentId>() },
                None = new[] { ComponentType.ReadOnly<UnderConstruction>(), ComponentType.ReadOnly<UnderDemolition>() },
            };
            using EntityQuery query = em.CreateEntityQuery(finished);
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp);
            using NativeArray<PersistentId> ids = query.ToComponentDataArray<PersistentId>(Allocator.Temp);
            for (int i = 0; i < entities.Length; i++)
            {
                Building b = buildings[i];
                if (b.FarmingArea <= 0f || b.FloorArea <= 0f || BuildingCondition.IsAbandoned(em, entities[i])) continue;
                if (PlotWornByFields != null && PlotWornByFields(ids[i].Value)) continue;
                Rect2 r = b.Plot.HalfSize.x > 0f ? b.Plot : b.Footprint;
                if (!(r.HalfSize.x > 0f) || !(r.HalfSize.y > 0f)) continue;
                float perYear = SoilFertility.FarmWearPerYear * math.saturate(b.FarmingArea / b.FloorArea);
                uses.Add(new SoilUse(ids[i].Value, r.Centre.x, r.Centre.y, r.Forward.x, r.Forward.y, r.HalfSize.x, r.HalfSize.y, perYear));
            }
        }

        /// <summary>
        /// How willing developers are to build what <paramref name="zone"/> is
        /// for at a point, thousandths, from the soil there: farms want fertile
        /// ground (<see cref="SoilFertility.DevelopmentPermille"/>); nothing
        /// else minds. 1000 without a map.
        /// </summary>
        public static int DevelopmentPermille(TerrainMap map, ZoneRules zone, float2 at)
        {
            if (map == null || zone == null || zone.MainUse != BuildingUse.Farming) return 1000;
            NumberLayer layer = SoilFertilitySession.Layer(map);
            return layer == null ? 1000 : SoilFertility.DevelopmentPermille(layer.Sample(at.x, at.y));
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Enabled = true;
            LastUses = 0;
            // Providers are registered by code at start-up and kept.
        }
    }
}
