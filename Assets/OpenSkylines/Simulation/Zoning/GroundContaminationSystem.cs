using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Core.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Zoning
{
    /// <summary>
    /// Ground contamination builds up (issue #113; <see cref="GroundContamination"/>,
    /// docs/design/LAYERS.md). Once a calendar month the map's saved
    /// <c>ground-contamination</c> layer takes a month from every source and
    /// fades a little. Sources:
    /// <list type="bullet">
    /// <item>Finished buildings with industrial floor (not abandoned), by
    /// their zone's pollution class (a real building outside any zone counts
    /// as class 1), over their plot.</item>
    /// <item>Utility facilities that store waste or fuel: the waste-to-energy
    /// plant (as a landfill), the boiler and biomass heating plants and the
    /// gas city gate (as fuel stores), and wastewater works (sludge leaks).</item>
    /// <item>Whatever a mod or later system adds through <see cref="Providers"/>
    /// (landfills, fuel stations).</item>
    /// </list>
    /// The layer itself is saved by <c>core.number-layers</c>; this system
    /// keeps no state of its own. What contamination does is read where it
    /// matters: developers shun it (<see cref="DevelopmentPermille"/>, in
    /// <see cref="DevelopmentSystem"/>) and homes on it draw fewer households
    /// (<c>ZonedHousingMarket</c>).
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(BuildingAgeingSystem))]
    public partial class GroundContaminationSystem : SystemBase
    {
        /// <summary>Lets tests stop it.</summary>
        public static bool Enabled = true;

        /// <summary>
        /// Other sources, added each month (a landfill or fuel station system,
        /// a mod). Order does not matter: <see cref="GroundContamination.StepMonth"/>
        /// sorts them; give each a persistent id.
        /// </summary>
        public static readonly List<Action<EntityManager, List<ContaminationSource>>> Providers = new List<Action<EntityManager, List<ContaminationSource>>>();

        /// <summary>Sources applied last month (for the console).</summary>
        public static int LastSources { get; private set; }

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

        /// <summary>One month of contamination on <paramref name="map"/>. Returns the sources applied.</summary>
        public static int Run(EntityManager em, TerrainMap map)
        {
            var sources = new List<ContaminationSource>();
            Gather(em, sources);
            NumberLayer layer = GroundContamination.Existing(map.NumberLayers);
            // Nothing to add and nothing to fade: do not make the layer at all.
            if (sources.Count == 0 && layer == null) return LastSources = 0;
            layer ??= GroundContamination.Layer(map.NumberLayers);
            return LastSources = GroundContamination.StepMonth(layer, sources);
        }

        /// <summary>Every source in the city now.</summary>
        public static void Gather(EntityManager em, List<ContaminationSource> sources)
        {
            Industry(em, sources);
            Facilities(em, sources);
            foreach (Action<EntityManager, List<ContaminationSource>> provider in Providers) provider(em, sources);
        }

        static void Industry(EntityManager em, List<ContaminationSource> sources)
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
                if (b.IndustryArea <= 0f || BuildingCondition.IsAbandoned(em, entities[i])) continue;
                ZoneRules zone = ZoneCatalog.FromValue(b.Zone);
                int pollution = zone?.MaxPollutionClass ?? 1;
                float perYear = GroundContamination.IndustryPerYear(pollution);
                if (perYear <= 0f) continue;
                // A building partly industrial contaminates in proportion.
                if (b.FloorArea > 0f) perYear *= math.saturate(b.IndustryArea / b.FloorArea);
                float2 c = b.Plot.HalfSize.x > 0f ? b.Plot.Centre : b.Footprint.Centre;
                float radius = math.length(b.Plot.HalfSize.x > 0f ? b.Plot.HalfSize : b.Footprint.HalfSize);
                sources.Add(new ContaminationSource(ContaminationSourceKind.Industry, ids[i].Value, c.x, c.y, radius, perYear));
            }
        }

        static void Facilities(EntityManager em, List<ContaminationSource> sources)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<UtilityFacility>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<UtilityFacility> facilities = query.ToComponentDataArray<UtilityFacility>(Allocator.Temp);
            for (int i = 0; i < entities.Length; i++)
            {
                UtilityFacility f = facilities[i];
                if (!FacilitySource(f.Type.ToString(), out ContaminationSourceKind kind, out float radius, out float perYear)) continue;
                ulong id = em.HasComponent<PersistentId>(entities[i]) ? em.GetComponentData<PersistentId>(entities[i]).Value : 0ul;
                sources.Add(new ContaminationSource(kind, id, f.Position.x, f.Position.z, radius, perYear));
            }
        }

        /// <summary>Which utility facilities contaminate the ground around them, and how.</summary>
        public static bool FacilitySource(string type, out ContaminationSourceKind kind, out float radius, out float perYear)
        {
            switch (type)
            {
                case "power.waste_to_energy":
                    (kind, radius, perYear) = (ContaminationSourceKind.Landfill, 60f, GroundContamination.LandfillPerYear);
                    return true;
                case "heat.boiler_plant":
                case "gas.city_gate":
                    (kind, radius, perYear) = (ContaminationSourceKind.Fuel, 25f, GroundContamination.FuelPerYear);
                    return true;
                case "power.coal":   // the coal yard and the ash (issue #247)
                    (kind, radius, perYear) = (ContaminationSourceKind.Fuel, 100f, GroundContamination.FuelPerYear * 2f);
                    return true;
                case "power.gas_ccgt":
                case "power.gas_peaker":
                    (kind, radius, perYear) = (ContaminationSourceKind.Fuel, 25f, GroundContamination.FuelPerYear * 0.5f);
                    return true;
                case "power.biomass":
                case "heat.biomass_plant":
                    (kind, radius, perYear) = (ContaminationSourceKind.Fuel, 25f, GroundContamination.FuelPerYear * 0.5f);
                    return true;
                case "sewage.treatment_small":
                case "sewage.treatment_large":
                    (kind, radius, perYear) = (ContaminationSourceKind.Leak, 40f, GroundContamination.IndustryPerYear(1));
                    return true;
                default:
                    (kind, radius, perYear) = (ContaminationSourceKind.Leak, 0f, 0f);
                    return false;
            }
        }

        /// <summary>
        /// How willing developers are to build what <paramref name="zone"/> is
        /// for at a point, thousandths, from the ground there: homes and farms
        /// shun contamination, shops and offices mind less, industry not at all.
        /// 1000 where nothing is contaminated.
        /// </summary>
        public static int DevelopmentPermille(TerrainMap map, ZoneRules zone, float2 at)
        {
            NumberLayer layer = map != null ? GroundContamination.Existing(map.NumberLayers) : null;
            if (layer == null || layer.IsEmpty || zone == null) return 1000;
            float value = layer.Sample(at.x, at.y);
            return zone.MainUse switch
            {
                BuildingUse.Housing or BuildingUse.Farming => GroundContamination.SensitivePermille(value),
                BuildingUse.Shops or BuildingUse.Offices => GroundContamination.TolerantPermille(value),
                _ => 1000,
            };
        }

        /// <summary>The contamination at a point, 0 where there is none.</summary>
        public static float At(TerrainMap map, float x, float z)
        {
            NumberLayer layer = map != null ? GroundContamination.Existing(map.NumberLayers) : null;
            return layer == null ? 0f : layer.Sample(x, z);
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Enabled = true;
            LastSources = 0;
            // Providers are registered by code at start-up and kept.
        }
    }
}
