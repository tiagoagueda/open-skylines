using System.Collections.Generic;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Utilities;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Disasters
{
    /// <summary>
    /// The coastal floods of the game in progress (issue #345): the world
    /// <see cref="CoastalFloodKind"/> acts on. The tide is the map's; the
    /// surge is Waterworks' storm surge high water (issue #38) raised at
    /// sea cells next to the coast spots near the disaster's place, so flood
    /// walls and levees hold, overtop or breach and the flood bodies do the
    /// damage (<see cref="FloodDamageSession"/>, issue #241). Warnings close
    /// the gates of the flood walls and levees in reach (opened again once
    /// the water has gone); an evacuation (<c>EvacuateCoastCommand</c>)
    /// counts the households below the forecast peak and pays their shelter
    /// (<see cref="ShelterLine"/>). Stepped from the utility solve
    /// (<see cref="Step"/>, before the waterworks), which also issues the
    /// forecasts of floods still coming. The sea's surge climate is the
    /// map's (<see cref="Climate"/>), saved by <see cref="CoastalFloodSaveSection"/>
    /// when set by hand. Main thread.
    /// </summary>
    public sealed class CoastalFloodSession : ICoastalFloodWorld
    {
        /// <summary>The budget line evacuees' shelter is paid from.</summary>
        public const string ShelterLine = "disasters:evacuation";

        /// <summary>A station's water is seeded at the sea within this of its coast spot, metres.</summary>
        public const float SeaSearchM = 300f;

        /// <summary>People below the forecast peak plus this are told to leave, metres.</summary>
        public const float EvacuationMarginM = 0.5f;

        static readonly CoastalFloodSession s_World = new CoastalFloodSession();
        static EntityManager s_Em;
        static bool s_HasEm;
        static bool s_ClimateSet;
        static SurgeClimate s_Climate;

        /// <summary>The game's world.</summary>
        public static CoastalFloodSession Instance => s_World;

        /// <summary>The surge climate set by hand (the console, a scenario), or none: the map's own.</summary>
        public static bool ClimateSet => s_ClimateSet;

        /// <summary>Sets the sea's surge climate (null: the map's own again).</summary>
        public static void SetClimate(SurgeClimate? climate)
        {
            s_ClimateSet = climate.HasValue;
            s_Climate = climate ?? default;
        }

        /// <summary>
        /// The sea's surge climate: set by hand, else by the map's tide (a sea
        /// with under 0.3 m of tide is an enclosed one; else the Atlantic's);
        /// none without a map.
        /// </summary>
        public SurgeClimate Climate
        {
            get
            {
                if (s_ClimateSet) return s_Climate;
                TerrainMap map = MapSession.HasMap ? MapSession.Current : null;
                if (map == null) return SurgeClimate.None;
                return map.Definition.Tide.MaxRise < 0.3f ? SurgeClimate.Enclosed : SurgeClimate.Atlantic;
            }
        }

        /// <summary>
        /// Moves the coastal floods still coming on (forecasts, warnings,
        /// gates, shelter); the scheduler steps them once they strike.
        /// From the utility solve, before the waterworks.
        /// </summary>
        public static void Step(EntityManager em, long nowMs)
        {
            Attach(em);
            CoastalFloodKind.StepComing(DisasterSession.Scheduler, nowMs);
        }

        /// <summary>The share of buildings' flood damage the coastal flood warnings save now, thousandths.</summary>
        public static int SavedPermille() => CoastalFloodKind.SavedPermille(DisasterSession.Scheduler?.Active);

        /// <summary>The coastal flood with an id, or the first active one (id 0); null when none.</summary>
        public static Disaster Find(int id)
        {
            DisasterScheduler scheduler = DisasterSession.Scheduler;
            if (scheduler == null) return null;
            foreach (Disaster d in scheduler.Active)
            {
                if (d.KindId == CoastalFloodKind.KindId && (id == 0 || d.Id == id)) return d;
            }

            return null;
        }

        /// <summary>Orders the low coast evacuated for a coastal flood (0: the first active); false when there is none to order.</summary>
        public static bool Evacuate(EntityManager em, int disasterId, long nowMs)
        {
            Attach(em);
            Disaster d = Find(disasterId);
            return d != null && CoastalFloodKind.Evacuate(d, nowMs);
        }

        static void Attach(EntityManager em)
        {
            s_Em = em;
            s_HasEm = true;
            CoastalFloodKind.World = s_World;
        }

        /// <summary>The simulation's entities: those of the last step, else the default world's (a disaster striking before the first utility solve).</summary>
        static bool TryEntities(out EntityManager em)
        {
            if (s_HasEm)
            {
                try
                {
                    if (s_Em.World != null && s_Em.World.IsCreated)
                    {
                        em = s_Em;
                        return true;
                    }
                }
                catch (System.Exception)
                {
                    // The world it belonged to is gone.
                }

                s_HasEm = false;
            }

            Unity.Entities.World world = Unity.Entities.World.DefaultGameObjectInjectionWorld;
            if (world != null && world.IsCreated)
            {
                em = world.EntityManager;
                return true;
            }

            em = default;
            return false;
        }

        // ------------------------------------------------------------------ the world

        static TerrainMap Map => MapSession.HasMap ? MapSession.Current : null;

        static float SeaLevel => Map?.Definition.SeaLevel ?? 0f;

        public float TideAtM(long calendarMs)
        {
            TerrainMap map = Map;
            return map == null ? 0f : map.Definition.Tide.Offset(calendarMs / 3_600_000.0);
        }

        static float Reach(Disaster d) => d.RadiusM + CoastalFloodKind.StationRadiusM;

        static bool InReach(Disaster d, float x, float z)
        {
            float r = Reach(d), dx = x - d.Place.X, dz = z - d.Place.Z;
            return dx * dx + dz * dz <= r * r;
        }

        public void Thresholds(Disaster d, CoastalSurge s, out float floodFromM, out float defenceCrestM)
        {
            floodFromM = float.NaN;
            defenceCrestM = float.NaN;
            float sea = SeaLevel;

            // The lowest doorstep within reach above the sea.
            if (TryEntities(out EntityManager em))
            {
                using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<Building>());
                using NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp);
                float lowest = float.PositiveInfinity;
                foreach (Building b in buildings)
                {
                    float2 c = b.Footprint.Centre;
                    if (!InReach(d, c.x, c.y) || b.GroundLevel < sea - 1f) continue;
                    lowest = math.min(lowest, b.GroundLevel);
                }

                if (!float.IsPositiveInfinity(lowest)) floodFromM = lowest - sea + FloodDamage.DoorstepMm / 1000f;
            }

            // The lowest crest of the flood walls and levees within reach.
            Waterworks works = WaterworksSession.Current;
            if (works == null) return;
            float crest = float.PositiveInfinity;
            foreach (WaterWall w in works.Walls)
            {
                if (w.Kind != WallKind.FloodWall && w.Kind != WallKind.Levee) continue;
                if (!WallInReach(d, w)) continue;
                crest = math.min(crest, w.TopY);
            }

            if (!float.IsPositiveInfinity(crest)) defenceCrestM = crest - sea;
        }

        static bool WallInReach(Disaster d, WaterWall w)
        {
            if (w.Xs == null) return false;
            for (int k = 0; k < w.Xs.Length; k++)
            {
                if (InReach(d, w.Xs[k], w.Zs[k])) return true;
            }

            return false;
        }

        public int RaiseSea(Disaster d, CoastalSurge s, long nowMs)
        {
            TerrainMap map = Map;
            Waterworks works = WaterworksSession.Current;
            if (map == null || works == null) return 0;
            float sea = map.Definition.SeaLevel;
            var stations = new List<(float x, float z, float baseLevel)>();
            foreach ((float x, float z) in s.Stations)
            {
                if (TrySea(map, x, z, out float2 at)) stations.Add((at.x, at.y, sea));
            }

            if (stations.Count == 0) return 0;
            HighWater hw = works.StartHighWater(HighWaterKind.StormSurge, stations, s.SurgeM, nowMs, s.RiseS, s.HoldS, s.RecedeS,
                CoastalFloodKind.StationRadiusM, map.Definition.Tide.MaxRise, map.PlayWater);
            return hw?.Id ?? 0;
        }

        /// <summary>The nearest point of the open sea to a coast spot, within <see cref="SeaSearchM"/> (rings outward, a fixed order).</summary>
        static bool TrySea(TerrainMap map, float x, float z, out float2 at)
        {
            float step = math.max(10f, map.Definition.CellSize);
            int rings = (int)math.ceil(SeaSearchM / step);
            for (int ring = 0; ring <= rings; ring++)
            {
                for (int a = -ring; a <= ring; a++)
                {
                    for (int b = -ring; b <= ring; b++)
                    {
                        if (math.max(math.abs(a), math.abs(b)) != ring) continue;
                        var p = new float2(x + a * step, z + b * step);
                        if (map.Definition.IsTidal(map.WaterSurfaceAt(p)))
                        {
                            at = p;
                            return true;
                        }
                    }
                }
            }

            at = default;
            return false;
        }

        public float SeaNowM(CoastalSurge s, long nowMs)
        {
            Waterworks works = WaterworksSession.Current;
            if (works == null || s.HighWaterId <= 0) return float.NaN;
            foreach (HighWater hw in works.HighWaters)
            {
                if (hw.Id != s.HighWaterId || hw.Stations.Count == 0) continue;
                return hw.LevelAt(hw.Stations[0], nowMs, TideAtM(nowMs)) - SeaLevel;
            }

            return float.NaN;
        }

        public float FloodDepthM(float x, float z)
        {
            TerrainMap map = Map;
            if (map == null) return 0f;
            float surface = DamSafetySession.WaveSurfaceAt(x, z);
            if (float.IsNaN(surface)) return 0f;
            return math.max(0f, surface - map.HeightAt(new float2(x, z)));
        }

        public void CloseGates(Disaster d, CoastalSurge s)
        {
            Waterworks works = WaterworksSession.Current;
            TerrainMap map = Map;
            if (works == null || map == null) return;
            foreach (WaterWall w in works.Walls)
            {
                if ((w.Kind != WallKind.FloodWall && w.Kind != WallKind.Levee) || !WallInReach(d, w)) continue;
                for (int g = 0; g < w.Gates.Count; g++)
                {
                    if (w.Gates[g].Closed) continue;
                    if (works.SetGate(w.Id, g, true, map.PlayWater)) s.ClosedGates.Add((w.Id, g));
                }
            }
        }

        public void OpenGates(CoastalSurge s)
        {
            Waterworks works = WaterworksSession.Current;
            TerrainMap map = Map;
            if (works != null && map != null)
            {
                foreach ((int wall, int gate) in s.ClosedGates) works.SetGate(wall, gate, false, map.PlayWater);
            }

            s.ClosedGates.Clear();
        }

        public void CountEvacuees(Disaster d, CoastalSurge s)
        {
            s.EvacuatedHouseholds = 0;
            s.EvacuatedPeople = 0;
            if (!TryEntities(out EntityManager em)) return;
            TerrainMap map = Map;
            float peak = s.ForecastPeakM;
            if (float.IsNaN(peak)) peak = s.SurgeM + (map != null ? map.Definition.Tide.MaxRise : 0f);
            float below = SeaLevel + peak + EvacuationMarginM;
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<Household>(), ComponentType.ReadOnly<Person>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<Household> households = query.ToComponentDataArray<Household>(Allocator.Temp);
            for (int k = 0; k < households.Length; k++)
            {
                Household h = households[k];
                if (h.HomeId < 0 || h.HomePosition.y >= below || !InReach(d, h.HomePosition.x, h.HomePosition.z)) continue;
                s.EvacuatedHouseholds++;
                s.EvacuatedPeople += em.GetBuffer<Person>(entities[k], true).Length;
            }
        }

        public void PayShelter(long cents) => EconomySession.Current?.Budget?.Pay(ShelterLine, cents);

        public DisasterToll Losses(Disaster d, CoastalSurge s)
        {
            FloodLosses l = FloodDamageSession.Event;
            return new DisasterToll { Damaged = l.Buildings, CostCents = l.TotalCents };
        }

        public void Notice(Disaster d, CoastalSurge s, CoastalFloodNotice what, long nowMs)
        {
            var where = new float3(d.Place.X, 0f, d.Place.Z);
            string surge = DisplayUnits.Height(float.IsNaN(s.ForecastM) ? s.SurgeM : s.ForecastM);
            string peak = DisplayUnits.Height(float.IsNaN(s.ForecastPeakM) ? s.SurgeM : s.ForecastPeakM);
            string hours = DisplayUnits.Number(math.max(0, (s.ArriveMs - nowMs) / (double)DisasterTime.Hour), "0");
            switch (what)
            {
                case CoastalFloodNotice.Forecast:
                    switch (s.Level)
                    {
                        case SurgeWarning.None:
                            NotificationFeed.Post(nowMs, NotificationArea.Environment, Importance.Info, Translations.T("Coastal flood warning lifted"),
                                Translations.T("The storm surge is now forecast at {0}: the sea should stay below the coast.", surge), where);
                            break;
                        case SurgeWarning.Watch:
                            NotificationFeed.Post(nowMs, NotificationArea.Environment, Importance.Info, Translations.T("Coastal flood watch"),
                                Translations.T("A storm surge of {0} is forecast in {1} hours, the sea reaching {2} above mean sea level with the tide: close to flooding the low coast. Be ready.",
                                    surge, hours, peak), where);
                            break;
                        case SurgeWarning.Warning:
                            NotificationFeed.Post(nowMs, NotificationArea.Environment, Importance.Warning, Translations.T("Coastal flood warning"),
                                Translations.T("A storm surge of {0} is forecast in {1} hours, the sea reaching {2} above mean sea level with the tide: the low coast will flood. The flood gates are being closed.",
                                    surge, hours, peak), where, alert: AlertKind.DisasterWarning);
                            break;
                        default:
                            NotificationFeed.Post(nowMs, NotificationArea.Environment, Importance.Critical, Translations.T("Severe coastal flood warning"),
                                Translations.T("A storm surge of {0} is forecast in {1} hours, the sea reaching {2} above mean sea level with the tide: over the flood defences or deep over the land. Danger to life: evacuate the low coast.",
                                    surge, hours, peak), where, alert: AlertKind.DisasterWarning);
                            break;
                    }

                    break;
                case CoastalFloodNotice.Arrives:
                    if (s.Level == SurgeWarning.None) break;   // a surge nobody was warned of is the waterworks' high water notice
                    NotificationFeed.Post(nowMs, NotificationArea.Environment, Importance.Warning, Translations.T("Storm surge"),
                        Translations.T("The sea is rising: a storm surge of {0} on top of the tide.", DisplayUnits.Height(s.SurgeM)), where);
                    break;
                case CoastalFloodNotice.Receded:
                    if (s.Level == SurgeWarning.None && d.Toll.Damaged == 0) break;
                    NotificationFeed.Post(nowMs, NotificationArea.Environment, Importance.Info, Translations.T("Coastal flood over"),
                        Translations.T("The sea has gone down. Buildings flooded: {0}; the damage and shelter came to {1}.",
                            d.Toll.Damaged, DisplayUnits.Money(d.Toll.CostCents / 100.0)), where);
                    break;
                case CoastalFloodNotice.Evacuated:
                    NotificationFeed.Post(nowMs, NotificationArea.Environment, Importance.Info, Translations.T("Coastal evacuation"),
                        Translations.T("{0} people from {1} households leave the low coast for shelters until the water has gone.", s.EvacuatedPeople, s.EvacuatedHouseholds), where);
                    break;
            }
        }

        // ------------------------------------------------------------------ saving

        /// <summary>No climate set by hand (a new game, a save without the section).</summary>
        public static void Reset() => SetClimate(null);

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Reset();
            s_HasEm = false;
            s_Em = default;
            CoastalFloodKind.World = s_World;
        }
    }

    /// <summary>
    /// The coastal floods' climate (issue #345, <see cref="CoastalFloodSession"/>):
    /// whether the sea's surge climate was set by hand and, if so, its
    /// Gumbel location, scale and threshold. Each coastal flood's own state
    /// is in the disasters' section (<c>disasters</c>). A save without it
    /// uses the map's own climate.
    /// </summary>
    [SaveSection]
    public sealed class CoastalFloodSaveSection : SaveSection
    {
        public override string Id => "disasters.coastal-flood";
        public override int Version => 1;
        public override int Order => 166;

        public override void Write(SaveWriter w)
        {
            w.Out.Write(CoastalFloodSession.ClimateSet);
            if (CoastalFloodSession.ClimateSet) CoastalFloodSession.Instance.Climate.Write(w.Out);
        }

        public override void Read(SaveReader r)
        {
            if (r.In.ReadBoolean()) CoastalFloodSession.SetClimate(SurgeClimate.Read(r.In));
            else CoastalFloodSession.Reset();
        }

        public override void ReadMissing(SaveReader r) => CoastalFloodSession.Reset();
    }
}
