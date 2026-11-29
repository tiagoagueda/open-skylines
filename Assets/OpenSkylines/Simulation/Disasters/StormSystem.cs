using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Forestry;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Services;
using OpenSkylines.Simulation.Sky;
using OpenSkylines.Simulation.Utilities;
using OpenSkylines.Simulation.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Disasters
{
    /// <summary>
    /// The game's storm book (issue #348): the lines storms brought down and
    /// their repair, the city's readiness, and the last calendar hour done.
    /// Main thread; saved by <see cref="StormSaveSection"/>.
    /// </summary>
    public static class StormSession
    {
        static StormLines s_Lines = new StormLines();
        static long s_LastHour = long.MinValue;
        static Core.Terrain.TerrainMap s_Map;

        /// <summary>The downed lines and the readiness; made afresh with a new map.</summary>
        public static StormLines Lines
        {
            get
            {
                CheckMap();
                return s_Lines;
            }
        }

        /// <summary>The last calendar hour the storms' damage and repairs were done for.</summary>
        public static long LastHour
        {
            get
            {
                CheckMap();
                return s_LastHour;
            }
            set => s_LastHour = value;
        }

        /// <summary>Whether a line is down (the utility system leaves it out of the power network).</summary>
        public static bool IsLineDown(ulong line) => Lines.Count > 0 && s_Lines.IsDown(line);

        /// <summary>No lines down, no readiness (a new game, a save without the section).</summary>
        public static void Reset()
        {
            s_Lines = new StormLines();
            s_LastHour = long.MinValue;
            s_Map = Core.Terrain.MapSession.HasMap ? Core.Terrain.MapSession.Current : null;
        }

        static void CheckMap()
        {
            Core.Terrain.TerrainMap map = Core.Terrain.MapSession.HasMap ? Core.Terrain.MapSession.Current : null;
            if (map != s_Map) Reset();
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Reset();
    }

    /// <summary>
    /// Storms in the game (issue #348, <see cref="StormKind"/>; docs/design/DISASTERS.md
    /// "Storms"). Once a calendar hour, for every storm of the disasters'
    /// scheduler that is striking: the sky is made to match it (a
    /// thunderstorm or a gale, <see cref="WeatherModel.SetOverride"/>), then
    /// its gust that hour brings down overhead power lines (more through
    /// woods, fewer where the trees are trimmed back), damages roofs and
    /// facades (through the shared damage model, <see cref="DisasterDamage.Hit"/>,
    /// which lowers their condition and pays the repair), blows down trees in the
    /// forest stands, and its lightning sets buildings alight (fought by the
    /// fire service, <see cref="FireSystem"/>). A strong windstorm on a coast
    /// sets off a storm surge (#345), a severe thunderstorm may spawn a
    /// tornado (#349). Then the line crews work, once the wind drops, and the
    /// power network is solved again whenever a line comes down or is mended.
    /// Every draw is keyed by (world seed, stream, hour, persistent id), and
    /// the things are walked in persistent-id order, so it replays alike.
    /// It posts the weather service's warning when a storm is forecast, a
    /// notice when it strikes and its toll after.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(WeatherSystem))]
    [UpdateBefore(typeof(SimClockSystem))]
    public partial class StormSystem : SystemBase
    {
        const uint LineStream = 0x57A10001u;
        const uint BuildingStream = 0x57A10002u;
        const uint DamageStream = 0x57A10003u;
        const uint LightningStream = 0x57A10004u;
        const uint ChainStream = 0x57A10005u;
        const uint TreeStream = 0x57A10006u;

        /// <summary>The budget line extra crews and line trimming are paid from.</summary>
        public const string BudgetLine = "repairs:storm-lines";

        /// <summary>At most this many hours are caught up after a calendar jump.</summary>
        const int MaxCatchUpHours = 48;

        uint m_SeenRevision;

        /// <summary>The downed lines <see cref="m_SeenRevision"/> is of: a new set (a new game, a load, another map) is taken as it is, not as a change.</summary>
        StormLines m_SeenLines;

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            DisasterEvents.Raised += OnDisasterEvent;
        }

        protected override void OnDestroy()
        {
            DisasterEvents.Raised -= OnDisasterEvent;
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            long hour = WeatherModel.HourNumber(clock.CalendarMs);
            if (StormSession.LastHour == long.MinValue || hour < StormSession.LastHour) StormSession.LastHour = hour;

            if (hour > StormSession.LastHour)
            {
                long from = Math.Max(StormSession.LastHour + 1, hour - MaxCatchUpHours + 1);
                StormSession.LastHour = hour;
                for (long h = from; h <= hour; h++) Hour(clock, h);
            }

            if (clock.StartedNewDay) PayTrimming(clock);

            // Only a change to the lines this game has had re-solves the power network. A set this
            // system has not seen yet (the first tick of a game, or of one just loaded) is the state
            // the network was saved or started with: bumping the network's version for it would make
            // a machine that loaded the game differ from the one that ran on (#373).
            StormLines lines = StormSession.Lines;
            if (lines != m_SeenLines)
            {
                m_SeenLines = lines;
                m_SeenRevision = lines.Revision;
            }
            else if (lines.Revision != m_SeenRevision)
            {
                m_SeenRevision = lines.Revision;
                BumpNetworks(EntityManager);
            }
        }

        // ------------------------------------------------------------------ the hour

        void Hour(in SimClock clock, long hour)
        {
            DisasterScheduler scheduler = DisasterSession.Scheduler;
            long hourMs = hour * DisasterTime.Hour;
            float gustNow = 0f;
            bool callIn = false;
            if (scheduler != null)
            {
                foreach (Disaster d in new List<Disaster>(scheduler.Active))
                {
                    if (d.KindId != DisasterIds.Storm || !(d.Data is StormRecord r)) continue;
                    if (d.Phase == DisasterPhase.Warning && r.Warning >= StormWarningLevel.Orange) callIn = true;
                    if (hourMs < d.ImpactMs || hourMs >= d.AftermathMs) continue;
                    callIn |= r.Warning >= StormWarningLevel.Orange;
                    if (!r.WeatherForced) ForceWeather(d, r, clock);
                    if (hour <= r.LastHour) continue;
                    r.LastHour = hour;
                    float gust = StormKind.GustNow(d, hourMs);
                    gustNow = Math.Max(gustNow, gust);
                    Damage(scheduler, d, r, clock, hour, gust);
                    Chain(scheduler, d, r, clock, hourMs);
                }
            }

            StormLines lines = StormSession.Lines;
            if (lines.Count > 0) ForgetDemolished(lines);
            long extraBefore = lines.ExtraCrewHours;
            callIn |= lines.Count > 0 && lines.Readiness.StandbyCrews && lines.Count > StormReadiness.BaseCrews;
            lines.RepairHour(gustNow, callIn);
            long extra = lines.ExtraCrewHours - extraBefore;
            if (extra > 0) EconomySession.Current?.Budget.Pay(BudgetLine, extra * StormReadiness.CrewCentsPerHour);
        }

        /// <summary>Downed lines that were demolished meanwhile need no crew.</summary>
        void ForgetDemolished(StormLines lines)
        {
            using EntityQuery q = EntityManager.CreateEntityQuery(ComponentType.ReadOnly<UtilityLine>(), ComponentType.ReadOnly<PersistentId>());
            using NativeArray<PersistentId> ids = q.ToComponentDataArray<PersistentId>(Allocator.Temp);
            var standing = new HashSet<ulong>();
            foreach (PersistentId id in ids) standing.Add(id.Value);
            var gone = new List<ulong>();
            foreach (DownedLine d in lines.Down)
            {
                if (!standing.Contains(d.Line)) gone.Add(d.Line);
            }

            foreach (ulong id in gone) lines.Forget(id);
        }

        /// <summary>Makes the sky match the storm while it blows: a thunderstorm's, or a gale for a windstorm.</summary>
        void ForceWeather(Disaster d, StormRecord r, in SimClock clock)
        {
            using EntityQuery q = EntityManager.CreateEntityQuery(typeof(WeatherNow));
            if (!q.TryGetSingletonEntity<WeatherNow>(out Entity entity)) return;
            r.WeatherForced = true;
            long until = GameCalendar.FloorDiv(d.AftermathMs + DisasterTime.Hour - 1, DisasterTime.Hour);
            WeatherNow now = EntityManager.GetComponentData<WeatherNow>(entity);
            WeatherOverride kind = r.Type == StormType.Thunderstorm ? WeatherOverride.Storm : WeatherOverride.Wind;
            WeatherModel.SetOverride(ref now.State, SkySession.Climate, clock.WorldSeed, kind, until, SkySession.Settings);
            EntityManager.SetComponentData(entity, now);
            WeatherReport.Publish(now.State, SkySession.Climate);
        }

        void Damage(DisasterScheduler scheduler, Disaster d, StormRecord r, in SimClock clock, long hour, float gust)
        {
            EntityManager em = EntityManager;
            uint seed = clock.WorldSeed;
            var toll = new DisasterToll();
            int linesDown = 0, damaged = 0, fires = 0;

            // Overhead power lines, by persistent id.
            if (gust > StormRules.PoleOnsetMs)
            {
                ForestStands forest = ForestrySession.Current;
                StormLines lines = StormSession.Lines;
                using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<UtilityLine>(), ComponentType.ReadOnly<PersistentId>());
                using NativeArray<UtilityLine> data = q.ToComponentDataArray<UtilityLine>(Allocator.Temp);
                using NativeArray<PersistentId> ids = q.ToComponentDataArray<PersistentId>(Allocator.Temp);
                foreach (int i in ByIds(ids))
                {
                    UtilityLine line = data[i];
                    ulong id = ids[i].Value;
                    LineType type = UtilityCatalog.Line(line.Type.ToString());
                    if (type == null || !type.Overhead || type.Kind != UtilityKind.Power || lines.IsDown(id)) continue;
                    float canopy = 0f;
                    if (forest != null && em.Exists(line.A) && em.Exists(line.B) && em.HasComponent<UtilityPoint>(line.A) && em.HasComponent<UtilityPoint>(line.B))
                    {
                        float3 mid = (em.GetComponentData<UtilityPoint>(line.A).Position + em.GetComponentData<UtilityPoint>(line.B).Position) * 0.5f;
                        canopy = Math.Max(0f, forest.CanopyAt(mid.x, mid.z));
                    }

                    int chance = StormRules.LineFaultPerMillion(gust, type.Rating, line.Length, canopy, lines.Readiness.TrimmedLines);
                    if (chance <= 0 || StormLines.Roll(seed, LineStream, hour, id) >= chance) continue;
                    if (!lines.BringDown(id, type.Rating, hour)) continue;
                    linesDown++;
                    toll.CostCents += StormRules.LineRepairCents(type.Rating);
                }
            }

            // Buildings: the wind on roofs and facades, and lightning.
            int strikes = StormRules.StrikesPerHour(r.Type, d.Severity);
            DisasterSite site = scheduler.Site;
            double mapArea = site != null ? Math.Max(0.0, (double)(site.MaxX - site.MinX) * (site.MaxZ - site.MinZ)) : 0.0;
            FireSystem fireSystem = World.GetExistingSystemManaged<FireSystem>();
            int year = GameCalendar.YearOf(clock.CalendarMs);
            using (EntityQuery q = em.CreateEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<PersistentId>() },
                None = new[] { ComponentType.ReadOnly<UnderConstruction>(), ComponentType.ReadOnly<UnderDemolition>() },
            }))
            {
                using NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp);
                using NativeArray<Building> buildings = q.ToComponentDataArray<Building>(Allocator.Temp);
                using NativeArray<PersistentId> ids = q.ToComponentDataArray<PersistentId>(Allocator.Temp);
                foreach (int i in ByIds(ids))
                {
                    Entity e = entities[i];
                    Building b = buildings[i];
                    ulong id = ids[i].Value;
                    WindConstruction c = TornadoDamage.ConstructionOf(b.Floors, b.FloorArea, b.IndustryArea, b.FarmingArea);
                    float roof = StormRules.GustAtRoof(gust, b.Floors);
                    BuildingCondition condition = em.HasComponent<BuildingCondition>(e)
                        ? em.GetComponentData<BuildingCondition>(e)
                        : new BuildingCondition { ConditionPermille = (short)BuildingAgeing.InitialCondition(b.BuiltYear > 0 ? year - b.BuiltYear : -1) };
                    int chance = StormRules.BuildingDamagePerMillion(roof, c, condition.ConditionPermille);
                    if (chance > 0 && StormLines.Roll(seed, BuildingStream, hour, id) < chance)
                    {
                        // The shared damage model (#360) lowers the condition, keeps the record and pays the repair.
                        int permille = StormRules.BuildingDamagePermille(roof, c, StormLines.Roll(seed, DamageStream, hour, id) / 1_000_000.0);
                        DamageOutcome o = DisasterDamage.Hit(em, e, permille, DisasterHazard.Wind, d.Id);
                        if (o.Worse)
                        {
                            damaged++;
                            DisasterToll t = o.Toll;
                            toll.Damaged += t.Damaged;
                            toll.Destroyed += t.Destroyed;
                            toll.CostCents += t.CostCents;
                        }
                    }

                    if (fireSystem == null || strikes <= 0 || mapArea <= 0) continue;
                    float radius = math.cmax(b.Footprint.HalfSize);
                    int fire = StormRules.LightningFirePerMillion(strikes, mapArea, radius, b.Floors);
                    if (fire > 0 && StormLines.Roll(seed, LightningStream, hour, id) < fire && fireSystem.Ignite(e, clock.Tick)) fires++;
                }
            }

            // Trees thrown across the roads through the woods (issue #580), before the stands thin: closed until the crews clear them.
            int blocked = BlockRoads(em, seed, hour, gust);

            // Trees in the forest stands.
            double thrown = 0;
            ForestStands stands = ForestrySession.Current;
            if (stands != null && gust > StormRules.WindthrowOnsetMs(true))
            {
                thrown = stands.Windthrow(k => StormRules.WindthrowShare(gust, k == TreeKind.Conifer));
            }

            r.LinesDown += linesDown;
            r.BuildingsDamaged += damaged;
            r.Fires += fires;
            r.TreesDownM3 += thrown;
            r.RoadsBlocked += blocked;
            scheduler.Report(d, toll, hour * DisasterTime.Hour);
        }

        /// <summary>
        /// Each road segment through woods, in persistent-id order, by a draw
        /// of (world seed, stream, hour, its id) against
        /// <see cref="StormRules.TreeOnRoadPerMillion"/> of the canopy at its
        /// middle: one a tree falls across is closed for
        /// <see cref="StormRules.TreeClearanceDays"/> (<see cref="RoadBlocks"/>).
        /// How many were blocked.
        /// </summary>
        static int BlockRoads(EntityManager em, uint seed, long hour, float gust)
        {
            ForestStands forest = ForestrySession.Current;
            if (forest == null || !(gust > StormRules.WindthrowOnsetMs(true))) return 0;
            int blocked = 0;
            var hit = new List<Entity>();
            using (EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<Core.Roads.RoadSegment>(), ComponentType.ReadOnly<PersistentId>()))
            {
                using NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp);
                using NativeArray<Core.Roads.RoadSegment> segments = q.ToComponentDataArray<Core.Roads.RoadSegment>(Allocator.Temp);
                using NativeArray<PersistentId> ids = q.ToComponentDataArray<PersistentId>(Allocator.Temp);
                foreach (int i in ByIds(ids))
                {
                    Core.Roads.RoadSegment s = segments[i];
                    float3 mid = s.Curve.Position(0.5f);
                    float canopy = forest.CanopyAt(mid.x, mid.z);
                    int chance = StormRules.TreeOnRoadPerMillion(gust, s.Length, canopy);
                    if (chance <= 0 || StormLines.Roll(seed, TreeStream, hour, ids[i].Value) >= chance) continue;
                    hit.Add(entities[i]);
                }
            }

            foreach (Entity e in hit)
            {
                if (RoadBlocks.Block(em, e, StormRules.TreeClearanceDays)) blocked++;
            }

            return blocked;
        }

        /// <summary>What a severe thunderstorm sets off: a tornado, by a roll of its own at its first hour (the surge of a windstorm is the kind's, when it is forecast).</summary>
        static void Chain(DisasterScheduler scheduler, Disaster d, StormRecord r, in SimClock clock, long hourMs)
        {
            if (r.Type != StormType.Thunderstorm || r.TornadoStarted) return;
            r.TornadoStarted = true;
            double chance = StormKind.TornadoChanceAtFull * d.Severity * d.Severity;
            DisasterRandom roll = DisasterRandom.For(clock.WorldSeed, ChainStream, d.Id, DisasterRandom.HashId(DisasterIds.Tornado));
            if (roll.NextDouble() < chance) scheduler.StartChained(d, DisasterIds.Tornado, double.NaN, null, hourMs);
        }

        static List<int> ByIds(NativeArray<PersistentId> ids)
        {
            var order = new List<int>(ids.Length);
            for (int i = 0; i < ids.Length; i++) order.Add(i);
            order.Sort((a, b) => ids[a].Value.CompareTo(ids[b].Value));
            return order;
        }

        /// <summary>The power network is solved again: a line came down or was mended.</summary>
        static void BumpNetworks(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(typeof(UtilityNetworks));
            if (!q.TryGetSingletonEntity<UtilityNetworks>(out Entity e)) return;
            UtilityNetworks n = em.GetComponentData<UtilityNetworks>(e);
            n.Version++;
            em.SetComponentData(e, n);
        }

        /// <summary>A day of trimming trees back from the overhead pole lines, when the city keeps them trimmed.</summary>
        void PayTrimming(in SimClock clock)
        {
            if (!StormSession.Lines.Readiness.TrimmedLines) return;
            double km = 0;
            using EntityQuery q = EntityManager.CreateEntityQuery(ComponentType.ReadOnly<UtilityLine>());
            using NativeArray<UtilityLine> lines = q.ToComponentDataArray<UtilityLine>(Allocator.Temp);
            foreach (UtilityLine l in lines)
            {
                LineType type = UtilityCatalog.Line(l.Type.ToString());
                if (type != null && type.Overhead && type.Kind == UtilityKind.Power && type.Rating < 600) km += l.Length / 1000.0;
            }

            long cents = (long)Math.Round(km * StormReadiness.TrimmingCentsPerKmYear / 365.0);
            if (cents > 0) EconomySession.Current?.Budget.Pay(BudgetLine, cents);
        }

        // ------------------------------------------------------------------ notices

        static void OnDisasterEvent(DisasterEvent e)
        {
            Disaster d = e.Disaster;
            if (d == null || d.KindId != DisasterIds.Storm || !(d.Data is StormRecord r)) return;
            string gust = DisplayUnits.Speed(r.PeakGustMs * 3.6);
            string kind = r.Type == StormType.Thunderstorm ? Translations.T("thunderstorm") : Translations.T("windstorm");
            switch (e.What)
            {
                case DisasterEventKind.Scheduled:
                {
                    if (r.Warning == StormWarningLevel.None) return;
                    string hours = DisplayUnits.Count(Math.Max(1, (d.ImpactMs - e.NowMs) / DisasterTime.Hour));
                    string title = r.Warning == StormWarningLevel.Red ? Translations.T("Red weather warning: {0}", kind)
                        : r.Warning == StormWarningLevel.Orange ? Translations.T("Orange weather warning: {0}", kind)
                        : Translations.T("Yellow weather warning: {0}", kind);
                    string body = r.Type == StormType.Thunderstorm
                        ? Translations.T("The weather service forecasts a severe thunderstorm in about {0} hours: gusts up to {1}, a downpour and lightning. Expect fallen trees, power cuts and flooded streets.", hours, gust)
                        : Translations.T("The weather service forecasts a windstorm in about {0} hours, blowing for {1} hours: gusts up to {2}. Expect fallen trees, roofs damaged and power cuts.", hours, DisplayUnits.Count(r.Hours), gust);
                    // A yellow warning is everyday weather: only orange and red pause the game (issue #709).
                    NotificationFeed.Post(e.NowMs, NotificationArea.Environment, r.Warning >= StormWarningLevel.Orange ? Importance.Warning : Importance.Notable, title, body, source: DisasterIds.Storm,
                        alert: r.Warning >= StormWarningLevel.Orange ? AlertKind.DisasterWarning : AlertKind.None);
                    break;
                }

                case DisasterEventKind.Impact:
                    r.WarnedInTime = d.Warned;
                    NotificationFeed.Post(e.NowMs, NotificationArea.Environment, r.Warning >= StormWarningLevel.Orange ? Importance.Critical : Importance.Warning,
                        r.Type == StormType.Thunderstorm ? Translations.T("Severe thunderstorm") : Translations.T("Windstorm"),
                        Translations.T("The storm is over the city, gusting up to {0}. Line crews wait for the wind to drop before they can mend the lines.", gust),
                        source: DisasterIds.Storm,
                        alert: !d.Warned && r.Warning >= StormWarningLevel.Orange ? AlertKind.DisasterWarning : AlertKind.None);
                    break;

                case DisasterEventKind.Aftermath:
                {
                    string body = Translations.T("Its toll: {0} power lines down, {1} buildings damaged, {2} fires from lightning, {3} of timber blown down in the woods. {4} lines are still waiting to be mended.",
                        DisplayUnits.Count(r.LinesDown), DisplayUnits.Count(r.BuildingsDamaged), DisplayUnits.Count(r.Fires), DisplayUnits.Volume(r.TreesDownM3),
                        DisplayUnits.Count(StormSession.Lines.Count));
                    if (r.RoadsBlocked > 0) body += " " + Translations.T("Fallen trees blocked {0} roads; the road crews are clearing them.", DisplayUnits.Count(r.RoadsBlocked));
                    NotificationFeed.Post(e.NowMs, NotificationArea.Environment, Importance.Notable, Translations.T("The storm has passed"), body, source: DisasterIds.Storm);
                    break;
                }
            }
        }
    }

    /// <summary>
    /// Storms in saved games (issue #348): the downed lines and their repair,
    /// the city's readiness (<see cref="StormLines.Write"/>) and the last
    /// calendar hour done. Each storm's own record is saved with the
    /// disasters (<see cref="StormKind.WriteData"/>). A save without it has no
    /// lines down and no readiness.
    /// </summary>
    [SaveSection]
    public sealed class StormSaveSection : SaveSection
    {
        public override string Id => "disasters.storms";
        public override int Version => 1;

        /// <summary>After the utility networks (150), whose lines it names.</summary>
        public override int Order => 167;

        public override void Write(SaveWriter w)
        {
            StormSession.Lines.Write(w.Out);
            w.Out.Write(StormSession.LastHour);
        }

        public override void Read(SaveReader r)
        {
            StormSession.Reset();
            StormSession.Lines.Read(r.In);
            StormSession.LastHour = r.In.ReadInt64();
        }

        public override void ReadMissing(SaveReader r) => StormSession.Reset();
    }
}
