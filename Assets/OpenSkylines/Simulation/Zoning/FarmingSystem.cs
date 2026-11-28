using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Farming;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Economy;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Zoning
{
    /// <summary>The farm fields of the map open now (issue #310; <see cref="FarmFields"/>). Main thread.</summary>
    public static class FarmingSession
    {
        static FarmFields s_Fields;
        static TerrainMap s_Map;

        /// <summary>The fields of the map open now (made empty for a new map).</summary>
        public static FarmFields Current
        {
            get
            {
                TerrainMap map = MapSession.Current;
                if (s_Fields == null || s_Map != map)
                {
                    s_Fields = new FarmFields();
                    s_Map = map;
                }

                return s_Fields;
            }
        }

        /// <summary>The fields read from a save, for the map open now.</summary>
        public static void Set(FarmFields fields)
        {
            s_Fields = fields ?? new FarmFields();
            s_Map = MapSession.Current;
        }

        public static void Reset() => Set(null);

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Fields = null;
            s_Map = null;
        }
    }

    /// <summary>
    /// Farming (issue #310; docs/design/FARMING.md). Every finished farm
    /// building lays out fields behind its farmstead (<see cref="FarmFields.Plan"/>);
    /// what they grow follows the firm working it (arable farms a rotation of
    /// cereals, roots and clover; market gardens vegetables; livestock farms
    /// grass; none: fallow). Each hour it gathers the weather; each day it
    /// brings the fields in line with the buildings and steps them a day
    /// (sowing, growth, frost and drought, harvest), then tells the economy
    /// each farm's yield (<see cref="EconomyWorld.SetFarmYields"/>), which
    /// scales its output. The fields wear the soil through
    /// <see cref="SoilFertilitySystem.Providers"/>, at their crops' rates, and
    /// their farms' plots are then left out of the plot-wide wear. Saved by
    /// <see cref="FarmingSaveSection"/>.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(SimTickBeginGroup))]
    [UpdateBefore(typeof(EconomySystem))]
    [UpdateBefore(typeof(SoilFertilitySystem))]
    public partial class FarmingSystem : SystemBase
    {
        /// <summary>Lets tests stop it.</summary>
        public static bool Enabled = true;

        /// <summary>Harvests brought in yesterday (for the console and notifications).</summary>
        public static readonly List<Harvest> LastHarvests = new List<Harvest>();

        static readonly Action<EntityManager, List<SoilUse>> s_Wear = (em, uses) => FarmingSession.Current.GatherUses(uses);

        readonly List<FieldPlan> m_Plans = new List<FieldPlan>();
        readonly Dictionary<int, int> m_Yields = new Dictionary<int, int>();
        EconomyWorld m_World;

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            if (!SoilFertilitySystem.Providers.Contains(s_Wear)) SoilFertilitySystem.Providers.Add(s_Wear);
            SoilFertilitySystem.PlotWornByFields = id => MapSession.HasMap && FarmingSession.Current.HasFields(id);
        }

        protected override void OnUpdate()
        {
            if (!Enabled || !MapSession.HasMap) return;
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            FarmFields fields = FarmingSession.Current;
            Climate climate = SkySession.Climate;
            EconomyWorld world = EconomySession.Current;
            long today = clock.DayNumber;
            long yesterday = today - 1;

            // A new day: yesterday's weather on the fields (before today's first hour is gathered).
            bool stepped = false;
            if (fields.LastDay < yesterday)
            {
                CompleteDependency();
                TerrainMap map = MapSession.Current;
                Sync(EntityManager, fields, climate, map, world, today);
                FarmDay day = fields.TakeDay(yesterday, WeatherModel.DayOfYear(yesterday), climate);
                LastHarvests.Clear();

                // Irrigation (#398): what each scheme's source gave, the fields in its district watered with that share.
                IrrigationSession.BeforeDay(fields, climate, map);
                if (fields.LastDay == long.MinValue)
                {
                    // The first day of farming (a new game, or a save from before #310): start from today.
                    fields.LastDay = yesterday;
                }
                else
                {
                    NumberLayer soil = SoilFertilitySession.Layer(map);
                    fields.StepDay(day, climate, area => soil?.Mean(area) ?? SoilFertility.Prime, LastHarvests);
                }

                // The next day's irrigation demand, from the day's weather, asked of the reservoirs.
                IrrigationSession.AfterDay(fields, day);
                stepped = true;
            }

            if (SystemAPI.TryGetSingleton(out WeatherNow weather))
            {
                fields.AddHour(weather.State.HourNumber, weather.State.Temperature, weather.State.PrecipitationRate,
                    WeatherEffects.FieldWorkPermille(weather.State));
            }

            // The economy hears the yields each day, and at once when it is new (a game just loaded).
            if (world != null && (stepped || world != m_World))
            {
                CompleteDependency();
                m_World = world;
                PushYields(EntityManager, fields, world);
            }
        }

        /// <summary>Lays out every farm building's fields and brings <paramref name="fields"/> in line (new farms, farms gone, a new firm).</summary>
        void Sync(EntityManager em, FarmFields fields, Climate climate, TerrainMap map, EconomyWorld world, long today)
        {
            m_Plans.Clear();
            var finished = new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<PersistentId>() },
                None = new[] { ComponentType.ReadOnly<UnderConstruction>(), ComponentType.ReadOnly<UnderDemolition>() },
            };
            using EntityQuery query = em.CreateEntityQuery(finished);
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp);
            using NativeArray<PersistentId> ids = query.ToComponentDataArray<PersistentId>(Allocator.Temp);
            float station = climate?.StationHeight ?? 0f;
            for (int i = 0; i < entities.Length; i++)
            {
                Building b = buildings[i];
                if (b.FarmingArea <= 0f || b.MainUse != BuildingUse.Farming || BuildingCondition.IsAbandoned(em, entities[i])) continue;
                Rect2 plot = b.Plot;
                if (!(plot.HalfSize.x > 0f) || !(plot.HalfSize.y > 0f)) continue;
                FarmRole role = RoleAt(em, entities[i], world);
                float coolerBy = (float)Math.Round((b.GroundLevel - station) * Climate.LapseRatePerMetre * 10f) / 10f;
                FarmFields.Plan(ids[i].Value, plot.Centre.x, plot.Centre.y, plot.Forward.x, plot.Forward.y, plot.HalfSize.x, plot.HalfSize.y,
                    b.Footprint.Centre.x, b.Footprint.Centre.y, math.max(b.Footprint.HalfSize.x, b.Footprint.HalfSize.y), role, coolerBy, m_Plans);
            }

            NumberLayer soil = SoilFertilitySession.Layer(map);
            fields.Sync(m_Plans, climate, area => soil?.Mean(area) ?? SoilFertility.Prime, today);
        }

        /// <summary>What the firm at a farm building grows: by the goods its industry makes.</summary>
        public static FarmRole RoleAt(EntityManager em, Entity building, EconomyWorld world)
        {
            if (world == null || !em.HasComponent<FirmSiteSlot>(building)) return FarmRole.None;
            int firmId = em.GetComponentData<FirmSiteSlot>(building).FirmId;
            if (firmId < 0 || firmId >= world.Firms.Count) return FarmRole.None;
            Firm firm = world.Firms[firmId];
            if (firm.State != FirmState.Active || firm.Industry.Kind != IndustryKind.Producer || firm.Industry.LandUse != "agricultural") return FarmRole.None;

            // A forestry firm's yard on a farmstead (issue #311): its fields lie fallow.
            if (firm.Industry.Resource != null) return FarmRole.None;
            return RoleOf(firm.Industry, world.Catalog);
        }

        /// <summary>Fruit and vegetables: a market garden; livestock or milk: pasture; anything else: arable.</summary>
        public static FarmRole RoleOf(IndustryDef industry, GoodsCatalog catalog)
        {
            bool garden = false, pasture = false;
            foreach (GoodRate r in industry.Outputs)
            {
                string good = catalog.Goods[r.Good].Id;
                if (good == "fruit_vegetables") garden = true;
                else if (good == "livestock" || good == "milk") pasture = true;
            }

            return pasture ? FarmRole.Pasture : garden ? FarmRole.Garden : FarmRole.Arable;
        }

        /// <summary>Each farm site's yield, from its building's fields, to the economy.</summary>
        void PushYields(EntityManager em, FarmFields fields, EconomyWorld world)
        {
            m_Yields.Clear();
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<PersistentId>(),
                ComponentType.ReadOnly<FirmSiteSlot>());
            using NativeArray<PersistentId> ids = query.ToComponentDataArray<PersistentId>(Allocator.Temp);
            using NativeArray<FirmSiteSlot> slots = query.ToComponentDataArray<FirmSiteSlot>(Allocator.Temp);
            for (int i = 0; i < ids.Length; i++)
            {
                int y = fields.FarmYieldPermille(ids[i].Value);
                if (y >= 0) m_Yields[slots[i].Id] = y;
            }

            world.SetFarmYields(m_Yields);
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Enabled = true;
            LastHarvests.Clear();
        }
    }

    /// <summary>
    /// The farm fields (issue #310, <see cref="FarmFields.Write"/>): the
    /// weather gathered since the last day, then every field by id with its
    /// shape, role, rotation, crop, stage, degree days, condition and last
    /// yield. A save without it (from before #310) lays the fields out afresh
    /// on the first day, bare, with the yields expected of their soil.
    /// </summary>
    [SaveSection]
    public sealed class FarmingSaveSection : SaveSection
    {
        public override string Id => "farming.fields";
        /// <summary>2: irrigation per field (#398; <see cref="FarmFields.Format"/> 2). Version 1 saves read as not irrigated.</summary>
        public override int Version => 2;

        /// <summary>After the buildings whose plots the fields lie on.</summary>
        public override int Order => 416;

        public override void Write(SaveWriter w) => FarmingSession.Current.Write(w.Out);

        public override void Read(SaveReader r) => FarmingSession.Set(FarmFields.Read(r.In));

        public override void ReadMissing(SaveReader r) => FarmingSession.Reset();
    }
}
