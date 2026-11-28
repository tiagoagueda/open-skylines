using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Air;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Simulation.People;
using OpenSkylines.Simulation.Roads;
using OpenSkylines.Simulation.Sky;
using OpenSkylines.Simulation.Traffic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Air
{
    /// <summary>
    /// The air of the game in progress (issue #112): the hour it was last
    /// stepped, what was emitted then and the weather it drifted in. The field
    /// itself is the map's saved number layer <see cref="AirPollution.LayerName"/>
    /// (<see cref="AirPollution.Layer"/>), saved with the number layers; the
    /// hour is saved by <see cref="AirPollutionSaveSection"/>.
    /// </summary>
    public static class AirPollutionSession
    {
        static TerrainMap s_Map;

        /// <summary>Calendar hour last stepped (long.MinValue before the first).</summary>
        public static long LastHour { get; set; } = long.MinValue;

        /// <summary>Grams emitted in the last hour stepped, by <see cref="AirSourceKind"/> (for the legend and the console; not saved).</summary>
        public static readonly float[] LastGrams = new float[5];

        /// <summary>The weather of the last hour stepped (the default before the first).</summary>
        public static AirWeather LastWeather { get; set; } = AirWeather.Default;

        /// <summary>The current map's air pollution layer, or null with no map.</summary>
        public static NumberLayer Layer => MapSession.HasMap ? AirPollution.Layer(MapSession.Current.NumberLayers) : null;

        /// <summary>µg/m³ of fine particles above the background at a place (0 with no map).</summary>
        public static float At(float x, float z)
        {
            NumberLayer layer = Layer;
            return layer == null ? 0f : layer.Sample(x, z);
        }

        /// <summary>Health points the pollution at a home takes (<see cref="AirPollution.HealthPenalty"/>).</summary>
        public static int HealthPenaltyAt(float3 home) => AirPollution.HealthPenalty(At(home.x, home.z));

        /// <summary>Starts afresh when another map opened (a new game); a loaded game's section has set the hour already.</summary>
        public static void FollowMap()
        {
            TerrainMap map = MapSession.HasMap ? MapSession.Current : null;
            if (map != s_Map)
            {
                Reset();
            }
        }

        /// <summary>Not yet stepped (a new game, a save without the section, tests).</summary>
        public static void Reset()
        {
            LastHour = long.MinValue;
            Array.Clear(LastGrams, 0, LastGrams.Length);
            LastWeather = AirWeather.Default;
            s_Map = MapSession.HasMap ? MapSession.Current : null;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Reset();
    }

    /// <summary>
    /// Steps the air once per calendar hour (<see cref="AirPollution.Step"/>):
    /// gathers the hour's emitters in a fixed order (roads in the lane
    /// network's persistent-id order with the vehicles counted on each, firms
    /// in id order, burning utility plants in persistent-id order, homes in
    /// household id order), then lets the hour's wind from the saved weather
    /// (<see cref="WeatherNow"/>; a light westerly when there is none) carry,
    /// spread and clear the field. Deterministic: same city, same air.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(WeatherSystem))]
    [UpdateAfter(typeof(LaneNetworkSystem))]
    public partial class AirPollutionSystem : SystemBase
    {
        /// <summary>Most hours stepped at once (a jump of the calendar beyond is not stepped).</summary>
        public const int MaxHoursAtOnce = 24;

        readonly List<AirSource> m_Sources = new List<AirSource>();
        readonly Dictionary<Entity, int> m_Light = new Dictionary<Entity, int>();
        readonly Dictionary<Entity, int> m_Heavy = new Dictionary<Entity, int>();
        EntityQuery m_Facilities;

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            m_Facilities = GetEntityQuery(ComponentType.ReadOnly<UtilityFacility>());
        }

        protected override void OnUpdate()
        {
            AirPollutionSession.FollowMap();
            if (!MapSession.HasMap)
            {
                return;
            }

            long ms = SystemAPI.GetSingleton<SimClock>().CalendarMs;
            long hour = ms >= 0 ? ms / GameCalendar.MsPerHour : -((-ms + GameCalendar.MsPerHour - 1) / GameCalendar.MsPerHour);
            long last = AirPollutionSession.LastHour;
            if (last == long.MinValue || hour < last)
            {
                AirPollutionSession.LastHour = hour; // a new game: start from this hour
                return;
            }

            if (hour == last)
            {
                return;
            }

            int hours = (int)Math.Min(MaxHoursAtOnce, hour - last);
            AirPollutionSession.LastHour = hour;

            AirWeather weather = SystemAPI.TryGetSingleton(out WeatherNow now) ? AirWeather.Of(now.State) : AirWeather.Default;
            GatherSources(weather);

            NumberLayer layer = AirPollutionSession.Layer;
            for (int h = 0; h < hours; h++)
            {
                AirPollution.Step(layer, m_Sources, weather);
            }

            Array.Clear(AirPollutionSession.LastGrams, 0, AirPollutionSession.LastGrams.Length);
            foreach (AirSource s in m_Sources)
            {
                AirPollutionSession.LastGrams[(int)s.Kind] += s.GramsPerHour;
            }

            AirPollutionSession.LastWeather = weather;
        }

        void GatherSources(in AirWeather weather)
        {
            m_Sources.Clear();
            AddTraffic();
            AddIndustry();
            AddFacilities(weather.Temperature);
            AddHomes(weather.Temperature);
            AddWildfires();
        }

        /// <summary>Each cell a wildfire is burning now, in row order: its smoke (issue #580, <see cref="Core.Disasters.WildfireSmoke"/>).</summary>
        void AddWildfires()
        {
            Core.Services.Wildfires fires = Core.Disasters.WildfireSession.Current;
            if (fires == null || fires.BurningCount == 0) return;
            foreach (Core.Services.WildfireCell c in fires.Cells)
            {
                if (c.Out) continue;
                float grams = Core.Disasters.WildfireSmoke.GramsPerHour(c.Fuel, c.BurnSeconds, FireRisk.CellMetres);
                if (grams > 0f) m_Sources.Add(new AirSource(c.X, c.Z, grams, AirSourceKind.Fire));
            }
        }

        /// <summary>Each road's cars and lorries counted now, spread along it a point per layer cell.</summary>
        void AddTraffic()
        {
            Entity[] segments = LaneNetworkSystem.Get(EntityManager)?.Segments;
            if (segments == null)
            {
                return;
            }

            m_Light.Clear();
            m_Heavy.Clear();
            World.GetExistingSystemManaged<TrafficSystem>()?.CountRoadVehiclesBySegment(m_Light, m_Heavy);
            if (m_Light.Count == 0 && m_Heavy.Count == 0)
            {
                return;
            }

            foreach (Entity e in segments)
            {
                if (e == Entity.Null)
                {
                    continue;
                }

                m_Light.TryGetValue(e, out int light);
                m_Heavy.TryGetValue(e, out int heavy);
                float grams = AirPollution.TrafficGrams(light, heavy);
                if (!(grams > 0f) || !EntityManager.HasComponent<RoadSegment>(e))
                {
                    continue;
                }

                RoadSegment road = EntityManager.GetComponentData<RoadSegment>(e);
                int points = Math.Max(1, Math.Min(64, (int)Math.Ceiling(road.Length / AirPollution.CellMetres)));
                float each = grams / points;
                for (int k = 0; k < points; k++)
                {
                    float3 p = road.Curve.Position((k + 0.5f) / points);
                    m_Sources.Add(new AirSource(p.x, p.z, each, AirSourceKind.Traffic));
                }
            }
        }

        /// <summary>Active firms whose industry pollutes, by their workforce, in id order.</summary>
        void AddIndustry()
        {
            EconomyWorld economy = EconomySession.Current;
            if (economy == null)
            {
                return;
            }

            foreach (Firm f in economy.Firms)
            {
                if (f.State != FirmState.Active || f.Industry == null)
                {
                    continue;
                }

                float grams = AirPollution.IndustryGrams(f.Industry.PollutionClass, f.Workers);
                if (grams > 0f)
                {
                    m_Sources.Add(new AirSource(f.Position.X, f.Position.Z, grams, AirSourceKind.Industry));
                }
            }
        }

        /// <summary>Utility plants that burn something (<see cref="AirPollution.FacilityGramsPerHour"/>), in persistent-id order.</summary>
        void AddFacilities(float temperature)
        {
            using NativeArray<Entity> entities = m_Facilities.ToEntityArray(Allocator.Temp);
            var burning = new List<(ulong id, float x, float z, float grams, AirSourceKind kind)>();
            foreach (Entity e in entities)
            {
                UtilityFacility f = EntityManager.GetComponentData<UtilityFacility>(e);
                float grams = AirPollution.FacilityGrams(f.Type.ToString(), temperature, out AirSourceKind kind);
                // A dispatched power plant (issue #247) burns as hard as it runs: by its output at the last solve.
                FacilityType type = UtilityCatalog.Facility(f.Type.ToString());
                if (grams > 0f && PowerPlants.IsDispatched(type))
                {
                    long output = EntityManager.HasComponent<OpenSkylines.Simulation.Utilities.PowerPlantState>(e) ? EntityManager.GetComponentData<OpenSkylines.Simulation.Utilities.PowerPlantState>(e).OutputW : 0;
                    grams = PowerPlants.AirGrams(type, grams, output);
                }

                if (grams > 0f)
                {
                    burning.Add((PersistentIds.Of(EntityManager, e), f.Position.x, f.Position.z, grams, kind));
                }
            }

            burning.Sort((a, b) =>
            {
                int c = a.id.CompareTo(b.id);
                if (c != 0) return c;
                c = a.x.CompareTo(b.x);
                return c != 0 ? c : a.z.CompareTo(b.z);
            });
            foreach (var b in burning)
            {
                m_Sources.Add(new AirSource(b.x, b.z, b.grams, b.kind));
            }
        }

        /// <summary>Homes' own heating when it is cold, in household id order.</summary>
        void AddHomes(float temperature)
        {
            float grams = AirPollution.HomeHeatingGrams(temperature);
            if (!(grams > 0f))
            {
                return;
            }

            using NativeArray<Entity> households = HouseholdOps.SortedHouseholds(EntityManager, Allocator.Temp);
            foreach (Entity e in households)
            {
                Household h = EntityManager.GetComponentData<Household>(e);
                if (h.IsHomeless)
                {
                    continue;
                }

                m_Sources.Add(new AirSource(h.HomePosition.x, h.HomePosition.z, grams, AirSourceKind.Heating));
            }
        }
    }
}
