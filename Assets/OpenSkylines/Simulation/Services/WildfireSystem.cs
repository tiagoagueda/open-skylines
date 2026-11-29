using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Disasters;
using OpenSkylines.Simulation.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Services
{
    /// <summary>
    /// Wildfires in the running game (issue #347, docs/design/SERVICES.md
    /// "Wildfire"): steps the game's <see cref="Wildfires"/>
    /// (<see cref="WildfireSession.Current"/>) every
    /// <see cref="WildfireRules.StepSeconds"/> of the movement clock through
    /// the fire fuel layer (<see cref="FireRiskSession"/>, issue #125), in
    /// today's wind, danger and slope, and hears the fire engines it calls.
    /// What the fires do it applies: buildings they touch are set alight as
    /// building fires (<see cref="FireSystem.Ignite"/>), forest stands they
    /// burn lose their timber (<see cref="Core.Forestry.ForestStands.BurnAt"/>),
    /// the map mode's layer follows. A fierce building fire next to dry
    /// vegetation can start one. It is the disaster kind's host
    /// (<see cref="IWildfireHost"/>: <see cref="WildfireKind"/> lights fires
    /// through it) and adds the map's vegetation to the disaster site. The
    /// warning: the fire danger rating, posted once a day when it is high
    /// or worse (with disasters on), and a notice when a fire comes within
    /// <see cref="ThreatMetres"/> of the city. Saved by <see cref="WildfireSaveSection"/>.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(FireSystem))]
    public sealed partial class WildfireSystem : SystemBase, IWildfireHost
    {
        /// <summary>Random stream for building fires sparking wildfires and for picking where a disaster's fire starts. Never reuse it.</summary>
        public const uint SparkStream = 0xF12E3347u;

        /// <summary>A building fire at least this fierce, per cent, and not being fought, can light the vegetation next to it.</summary>
        public const int SparkFromIntensityPercent = 60;

        /// <summary>Chance a wildfire step, out of 10 000, that it does (times the fuel there; only from a high danger).</summary>
        public const int SparkPer10000 = 200;

        /// <summary>A fire this close to a building, metres, is a threat to the city: the warning goes out.</summary>
        public const float ThreatMetres = 300f;

        /// <summary>Calendar hours between the canopy being worked out again while forests burn (it costs a whole-map rebuild).</summary>
        public const int CanopyEveryHours = 1;

        ServiceDispatcher m_Handled;
        readonly List<WildfireEvent> m_Events = new List<WildfireEvent>();
        readonly HashSet<int> m_Threatened = new HashSet<int>();
        long m_LastDay = long.MinValue;
        FireDanger m_PostedDanger = FireDanger.Low;
        bool m_ForestBurnt;
        long m_ForestHour = long.MinValue;
        float m_Danger = 0.3f;
        Wildfires m_Seen;
        NumberLayer m_Display;

        /// <summary>The calendar day of the last update, for the site builder (which has no clock).</summary>
        static long s_Today;

        /// <summary>Fire danger now, 0 to 1, as last worked out (each tick).</summary>
        public float Danger => m_Danger;

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            WildfireSession.Host = this;
            DisasterSite.RegisterBuilder("wildfire.vegetation", AddVegetation);
        }

        protected override void OnDestroy()
        {
            if (WildfireSession.Host == this) WildfireSession.Host = null;
        }

        /// <summary>The system of a world, or null.</summary>
        public static WildfireSystem Of(World world) => world == null || !world.IsCreated ? null : world.GetExistingSystemManaged<WildfireSystem>();

        protected override void OnUpdate()
        {
            if (!MapSession.HasMap) return;
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            CompleteDependency();
            WildfireSession.Host = this;
            Wildfires fires = WildfireSession.Current;
            fires.Seed = clock.WorldSeed;
            ServiceDispatcher dispatcher = Dispatcher(fires);
            EntityManager em = EntityManager;
            m_Danger = FireRiskSession.DangerNow(em);
            long today = clock.DayNumber;
            NumberLayerSet layers = MapSession.Current.NumberLayers;
            NumberLayer display = FireRisk.Wildfire(layers);

            s_Today = today;
            if (fires != m_Seen || display != m_Display)
            {
                // A new game or a loaded one: its fires, painted afresh.
                m_Seen = fires;
                m_Display = display;
                m_Threatened.Clear();
                fires.Paint(display, today);
            }

            if (today != m_LastDay)
            {
                bool first = m_LastDay == long.MinValue;
                m_LastDay = today;
                fires.Regrow(today);
                fires.Paint(display, today);
                if (!first) DangerNotice(clock);
            }

            ulong period = (ulong)WildfireRules.StepSeconds * SimConstants.TicksPerSecond;
            if (clock.Tick % period != 0) return;
            NumberLayer fuel = FireRiskSession.Fuel(em);
            if (fuel == null || fuel.IsEmpty) return;
            WildfireWeather weather = FireRiskSession.WildfireWeatherNow(em);
            if (weather.Danger >= 0.4f) Sparks(clock, fires, fuel, today, weather);
            if (fires.ActiveCount == 0)
            {
                CanopyCatchUp(clock, true);
                return;
            }

            TerrainMap map = MapSession.Current;
            Dictionary<ulong, Entity> byId = Sites(em, out List<FireSite> sites);
            m_Events.Clear();
            fires.Step(clock.Tick, today, fuel, (x, z) => map.HeightAt(new float2(x, z)), weather, sites, dispatcher, m_Events);
            Apply(clock, fires, display, byId, sites);
            CanopyCatchUp(clock, false);
        }

        /// <summary>The world's dispatcher, with the wildfire handler registered on it.</summary>
        ServiceDispatcher Dispatcher(Wildfires fires)
        {
            ServiceDispatcher dispatcher = ServiceDispatchSystem.Of(World);
            if (dispatcher != null && (dispatcher != m_Handled || m_HandledFires != fires))
            {
                dispatcher.Handle(WildfireRules.Kind, fires);
                m_Handled = dispatcher;
                m_HandledFires = fires;
            }

            return dispatcher;
        }

        Wildfires m_HandledFires;

        /// <summary>What the step did: the map layer, the forests, the buildings set alight, the notices.</summary>
        void Apply(in SimClock clock, Wildfires fires, NumberLayer display, Dictionary<ulong, Entity> byId, List<FireSite> sites)
        {
            EntityManager em = EntityManager;
            FireSystem buildingFires = World.GetExistingSystemManaged<FireSystem>();
            Core.Forestry.ForestStands forest = ForestrySession.Current;
            float cellShare = (float)(FireRisk.CellMetres * FireRisk.CellMetres / (Core.Forestry.ForestStands.CellMetres * Core.Forestry.ForestStands.CellMetres));
            bool touched = false;
            foreach (WildfireEvent e in m_Events)
            {
                switch (e.Kind)
                {
                    case WildfireEventKind.CellCaught:
                        display.CellOf(e.X, e.Z, out int ci, out int cj);
                        display.Set(ci, cj, 1f);
                        touched = true;
                        break;
                    case WildfireEventKind.CellBurnt:
                        display.CellOf(e.X, e.Z, out int bi, out int bj);
                        display.Set(bi, bj, 0.5f * e.BurntShare);
                        touched = true;
                        if (forest != null && forest.BurnAt(e.X, e.Z, cellShare * e.BurntShare) > 0) m_ForestBurnt = true;
                        break;
                    case WildfireEventKind.BuildingCaught:
                        if (buildingFires != null && byId.TryGetValue(e.Building, out Entity b)) buildingFires.Ignite(b, clock.Tick);
                        break;
                    case WildfireEventKind.ReachedCity:
                        Post(clock, Importance.Critical, Translations.T("Wildfire in the city"),
                            Translations.T("The wildfire has reached the buildings: they are catching fire. Fire engines are on their way."), e.X, e.Z,
                            AlertKind.DisasterWarning);
                        break;
                    case WildfireEventKind.Out:
                        Out(clock, fires.Incident(e.Incident));
                        break;
                }
            }

            if (touched) display.Flush();
            foreach (WildfireIncident inc in fires.Incidents) Threat(clock, inc, sites);
        }

        /// <summary>The fire comes near the city: a warning, and the disaster counts as warned.</summary>
        void Threat(in SimClock clock, WildfireIncident inc, List<FireSite> sites)
        {
            if (inc.ReachedCity || m_Threatened.Contains(inc.Id) || sites.Count == 0) return;
            // Only the buildings round what it burnt so far (a fire deep in the woods has none).
            var near = new List<FireSite>();
            foreach (FireSite s in sites)
            {
                if (s.X < inc.MinX - ThreatMetres || s.X > inc.MaxX + ThreatMetres || s.Z < inc.MinZ - ThreatMetres || s.Z > inc.MaxZ + ThreatMetres) continue;
                near.Add(s);
            }

            if (near.Count == 0) return;
            float best = float.MaxValue;
            float bx = 0f, bz = 0f;
            foreach (WildfireCell c in WildfireSession.Current.Cells)
            {
                if (c.Incident != inc.Id) continue;
                foreach (FireSite s in near)
                {
                    float dx = s.X - c.X, dz = s.Z - c.Z;
                    if (System.Math.Abs(dx) > ThreatMetres || System.Math.Abs(dz) > ThreatMetres) continue;
                    float d2 = dx * dx + dz * dz;
                    if (d2 < best)
                    {
                        best = d2;
                        bx = c.X;
                        bz = c.Z;
                    }
                }
            }

            if (best > ThreatMetres * ThreatMetres) return;
            m_Threatened.Add(inc.Id);
            Post(clock, Importance.Critical, Translations.T("Wildfire threatens the city"),
                Translations.T("A wildfire is {0} from the nearest buildings. Keep fire engines free and clear the way.", Core.Setup.DisplayUnits.Length(System.Math.Sqrt(best))), bx, bz,
                AlertKind.DisasterWarning);
            DisasterScheduler scheduler = DisasterSession.Scheduler;
            Disaster d = inc.DisasterId != 0 ? scheduler?.Get(inc.DisasterId) : null;
            if (d != null) scheduler.Warn(d, clock.CalendarMs);
        }

        void Out(in SimClock clock, WildfireIncident inc)
        {
            if (inc == null) return;
            m_Threatened.Remove(inc.Id);
            m_ForestBurnt |= inc.CellsBurnt > 0;
            Post(clock, Importance.Notable, Translations.T("Wildfire out"),
                Translations.T("The wildfire is out. It burnt {0} and set {1} buildings alight.", Core.Setup.DisplayUnits.Area(inc.Hectares * 10_000.0), inc.Buildings.Count), inc.X, inc.Z);
        }

        /// <summary>Works the tree cover out again from the burnt stands, at most once a calendar hour (or now, once every fire is out).</summary>
        void CanopyCatchUp(in SimClock clock, bool now)
        {
            if (!m_ForestBurnt) return;
            long hour = clock.CalendarMs / (3_600_000L * CanopyEveryHours);
            if (!now && hour == m_ForestHour) return;
            m_ForestHour = hour;
            m_ForestBurnt = false;
            ForestrySession.Current?.CanopyChanged();
        }

        /// <summary>
        /// A fierce building fire, not being fought, next to dry vegetation
        /// can light it (on days of high danger or worse): a wildfire of its own.
        /// </summary>
        void Sparks(in SimClock clock, Wildfires fires, NumberLayer fuel, long today, in WildfireWeather weather)
        {
            CityFires city = FireSystem.Of(World);
            if (city == null || city.Count == 0) return;
            // Wildfires switched off (#765): a building fire does not become one.
            if (DisasterSession.Scheduler?.Allows(DisasterIds.Wildfire) == false) return;
            long step = (long)(clock.Tick / ((ulong)WildfireRules.StepSeconds * SimConstants.TicksPerSecond));
            foreach (BuildingFireRecord f in city.Fires)
            {
                if (f.Fought || f.IntensityPercent < SparkFromIntensityPercent) continue;
                fuel.CellOf(f.X, f.Z, out int i, out int j);
                // The richest cell round the building (its own is mostly roof).
                int bi = -1, bj = -1;
                float bf = 0f;
                for (int b = -1; b <= 1; b++)
                {
                    for (int a = -1; a <= 1; a++)
                    {
                        float v = fires.FuelAt(fuel, i + a, j + b, today);
                        if (v > bf && !fires.IsBurning(i + a, j + b))
                        {
                            bf = v;
                            bi = i + a;
                            bj = j + b;
                        }
                    }
                }

                if (bf < WildfireRules.IgnitionMinFuel) continue;
                int chance = (int)System.Math.Round(SparkPer10000 * bf * weather.Danger);
                if (FireRules.Roll(clock.WorldSeed, SparkStream, step, f.Building) % 10_000 >= chance) continue;
                int id = fires.Start(fuel, fuel.CellX(bi), fuel.CellZ(bj), clock.Tick, today);
                if (id == 0) continue;
                Post(clock, Importance.Critical, Translations.T("Wildfire"),
                    Translations.T("Sparks from a burning building have set the vegetation alight."), fuel.CellX(bi), fuel.CellZ(bj));
            }
        }

        /// <summary>Once a day with disasters on: the fire danger rating when it rises to high or worse, and when it falls back.</summary>
        void DangerNotice(in SimClock clock)
        {
            DisasterScheduler scheduler = DisasterSession.Scheduler;
            if (scheduler == null || !scheduler.Settings.Natural || !scheduler.Allows(DisasterIds.Wildfire)) return;
            NumberLayer fuel = FireRiskSession.Fuel(EntityManager);
            if (fuel == null || fuel.IsEmpty) return;
            FireDanger now = FireRisk.ClassOf(m_Danger);
            if (now >= FireDanger.High && now > m_PostedDanger)
            {
                Post(clock, Importance.Warning, Translations.T("Fire danger: {0}", DangerName(now)),
                    Translations.T("Hot, dry weather: woods and fields catch fire easily. Wildfires spread fast in the wind."), float.NaN, float.NaN);
                m_PostedDanger = now;
            }
            else if (now < FireDanger.High && m_PostedDanger >= FireDanger.High)
            {
                Post(clock, Importance.Info, Translations.T("Fire danger: {0}", DangerName(now)), null, float.NaN, float.NaN);
                m_PostedDanger = now;
            }
        }

        /// <summary>The rating's name, translated.</summary>
        public static string DangerName(FireDanger d) => d switch
        {
            FireDanger.Moderate => Translations.T("moderate"),
            FireDanger.High => Translations.T("high"),
            FireDanger.VeryHigh => Translations.T("very high"),
            FireDanger.Extreme => Translations.T("extreme"),
            _ => Translations.T("low"),
        };

        static void Post(in SimClock clock, Importance importance, string title, string body, float x, float z, AlertKind alert = AlertKind.None) =>
            NotificationFeed.Post(clock.CalendarMs, NotificationArea.Services, importance, title, body,
                float.IsNaN(x) ? (float3?)null : new float3(x, 0f, z), "wildfire", alert);

        /// <summary>Every finished building by persistent id, and those that can catch fire as sites, in id order.</summary>
        static Dictionary<ulong, Entity> Sites(EntityManager em, out List<FireSite> sites)
        {
            using EntityQuery query = em.CreateEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<PersistentId>() },
                None = new[] { ComponentType.ReadOnly<UnderConstruction>(), ComponentType.ReadOnly<UnderDemolition>() },
            });
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp);
            using NativeArray<PersistentId> ids = query.ToComponentDataArray<PersistentId>(Allocator.Temp);
            var byId = new Dictionary<ulong, Entity>(entities.Length);
            sites = new List<FireSite>(entities.Length);
            for (int i = 0; i < entities.Length; i++)
            {
                byId[ids[i].Value] = entities[i];
                if (BuildingFire.StateOf(em, entities[i]) != FireState.None) continue; // burning, scorched or a shell: not again
                Building b = buildings[i];
                sites.Add(new FireSite
                {
                    Id = ids[i].Value, X = b.Footprint.Centre.x, Z = b.Footprint.Centre.y,
                    Radius = (b.Footprint.HalfSize.x + b.Footprint.HalfSize.y) * 0.5f,
                });
            }

            sites.Sort((a, c) => a.Id.CompareTo(c.Id));
            return byId;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => s_Today = 0;

        // ---------- The disaster kind's host ----------

        /// <summary>Lights a disaster's fire: the cell of most fuel near its place (a roll keyed by the disaster picks among them).</summary>
        public int Start(float x, float z, float searchMetres, int radiusCells, int disasterId)
        {
            if (!MapSession.HasMap) return 0;
            EntityManager em = EntityManager;
            using EntityQuery q = em.CreateEntityQuery(typeof(SimClock));
            if (!q.TryGetSingleton(out SimClock clock)) return 0;
            NumberLayer fuel = FireRiskSession.Fuel(em);
            if (fuel == null || fuel.IsEmpty) return 0;
            Wildfires fires = WildfireSession.Current;
            fires.Seed = clock.WorldSeed;
            long today = clock.DayNumber;
            double roll = FireRules.Roll(clock.WorldSeed, SparkStream, disasterId, 0x347UL) / (double)FireRules.Whole;
            if (!fires.PickIgnition(fuel, today, roll, out float px, out float pz, x, z, searchMetres)) return 0;
            int id = fires.Start(fuel, px, pz, clock.Tick, today, radiusCells, disasterId);
            if (id != 0)
            {
                Post(clock, Importance.Critical, Translations.T("Wildfire"),
                    Translations.T("A wildfire has broken out. Fire danger: {0}.", DangerName(FireRisk.ClassOf(m_Danger))), px, pz);
            }

            return id;
        }

        /// <summary>What a fire cost: the buildings it set alight that were lost (burnt out) or damaged (scorched).</summary>
        public DisasterToll TollOf(int incident)
        {
            var toll = new DisasterToll();
            WildfireIncident inc = WildfireSession.Current.Incident(incident);
            if (inc == null || inc.Buildings.Count == 0) return toll;
            EntityManager em = EntityManager;
            var wanted = new HashSet<ulong>(inc.Buildings);
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<BuildingFire>(), ComponentType.ReadOnly<PersistentId>());
            using NativeArray<BuildingFire> marks = query.ToComponentDataArray<BuildingFire>(Allocator.Temp);
            using NativeArray<PersistentId> ids = query.ToComponentDataArray<PersistentId>(Allocator.Temp);
            for (int i = 0; i < ids.Length; i++)
            {
                if (!wanted.Contains(ids[i].Value)) continue;
                if (marks[i].State == FireState.BurntOut) toll.Destroyed++;
                else if (marks[i].State != FireState.None) toll.Damaged++;
            }

            return toll;
        }

        /// <summary>The disaster site's vegetation (<see cref="DisasterFeatures.Vegetation"/>): a spot per 128 m square of the fuel layer, weighted by its hectares of full fuel, in row order.</summary>
        static void AddVegetation(DisasterSite site)
        {
            if (!MapSession.HasMap) return;
            NumberLayer fuel = FireRisk.Fuel(MapSession.Current.NumberLayers);
            if (fuel.IsEmpty) return;
            const int block = 8;
            float cellHa = fuel.CellSize * fuel.CellSize / 10_000f;
            Wildfires fires = WildfireSession.Current;
            for (int j0 = 0; j0 < fuel.CellsZ; j0 += block)
            {
                for (int i0 = 0; i0 < fuel.CellsX; i0 += block)
                {
                    if (!fuel.HasTile(i0 >> NumberLayer.TileShift, j0 >> NumberLayer.TileShift)) continue;
                    double sum = 0;
                    for (int j = j0; j < System.Math.Min(fuel.CellsZ, j0 + block); j++)
                    {
                        for (int i = i0; i < System.Math.Min(fuel.CellsX, i0 + block); i++)
                        {
                            float f = fuel.Get(i, j);
                            if (f >= WildfireRules.IgnitionMinFuel) sum += f * fires.FuelLeft(i, j, s_Today);
                        }
                    }

                    if (sum * cellHa < 0.5) continue;
                    float cx = fuel.CellX(System.Math.Min(fuel.CellsX - 1, i0 + block / 2));
                    float cz = fuel.CellZ(System.Math.Min(fuel.CellsZ - 1, j0 + block / 2));
                    site.Add(DisasterFeatures.Vegetation, cx, cz, (float)(sum * cellHa));
                }
            }
        }
    }

    /// <summary>
    /// Wildfires in saved games (issue #347): the fires burning, the fires
    /// recently out and the burnt ground growing back (<see cref="Wildfires.Write"/>).
    /// After the building fires (546), whose buildings they set alight, and
    /// the service vehicles, whose calls they hold. A save without it had none.
    /// </summary>
    [SaveSection]
    public sealed class WildfireSaveSection : SaveSection
    {
        public override string Id => "services.wildfires";
        public override int Version => Wildfires.SaveVersion;
        public override int Order => 547;

        public override void Write(SaveWriter w) => WildfireSession.Current.Write(w.Out);

        public override void Read(SaveReader r)
        {
            var fires = new Wildfires();
            fires.Read(r.In, r.Version);
            WildfireSession.Set(fires);
        }

        public override void ReadMissing(SaveReader r) => WildfireSession.Reset();
    }
}
