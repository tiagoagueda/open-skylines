using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Simulation.People;
using OpenSkylines.Simulation.Utilities;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Disasters
{
    /// <summary>
    /// The people of the game's floods (issue #580, docs/design/DISASTERS.md
    /// "Flood water and people"): who the flood water has caught
    /// (<see cref="FloodExposure"/>), saved by <see cref="FloodPeopleSaveSection"/>.
    /// </summary>
    public static class FloodPeopleSession
    {
        static FloodExposure s_Exposure = new FloodExposure();
        static TerrainMap s_Map;

        /// <summary>The flood event now and who it caught; made afresh with a new map.</summary>
        public static FloodExposure Exposure
        {
            get
            {
                TerrainMap map = MapSession.HasMap ? MapSession.Current : null;
                if (map != s_Map) Reset();
                return s_Exposure;
            }
        }

        /// <summary>No event (a new game, a save without the section).</summary>
        public static void Reset()
        {
            s_Exposure = new FloodExposure();
            s_Map = MapSession.HasMap ? MapSession.Current : null;
        }

        public static void Write(System.IO.BinaryWriter w) => Exposure.Write(w);

        public static void Read(System.IO.BinaryReader r)
        {
            Reset();
            s_Exposure = FloodExposure.Read(r);
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Reset();
    }

    /// <summary>
    /// People and flood water (issue #580). Once a calendar hour:
    /// <list type="bullet">
    /// <item><b>The plain cleared on a river-flood warning.</b> Each stretch
    /// the river flood model (<see cref="RiverFloodSession"/>) warns of or
    /// floods gets an evacuation zone of its own (<see cref="EvacuationLedger.Order"/>,
    /// <see cref="EvacuationSource.Warning"/>, id <see cref="ZoneIdOf"/>): circles
    /// along it every <see cref="FloodPlain.SpacingM"/> as wide as the ground
    /// stays below the water a flood of twice the bankfull flow would bring
    /// (<see cref="FloodPlain"/>), once per flood (a zone the player lifts is
    /// not ordered again); door to door with hours of warning, else by the
    /// alerts' share. Lifted when the flood is over.</item>
    /// <item><b>People in deep or fast water.</b> Wherever each person is
    /// (<see cref="DisasterCasualties.SpotOf"/>), the flood water there
    /// (<see cref="FloodDepthSession"/>: river floods, high waters and storm
    /// surges, dam breaks) and its speed down the ground's slope give the
    /// hazard rating (<see cref="FloodHazard"/>); from "danger for some" up
    /// each person is drawn, again only when the water worsens for them
    /// (<see cref="FloodExposure"/>); the warned are half as vulnerable.
    /// The toll goes to the flood disaster striking, if any; a notice every
    /// six hours at most. While a tsunami's water stands it counts its own.</item>
    /// </list>
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(DisasterSystem))]
    public sealed partial class FloodPeopleSystem : SystemBase
    {
        /// <summary>Random stream of who the flood water takes or hurts (issue #580). Never reuse it.</summary>
        public const uint CasualtyStream = 0xF100_0580u;

        /// <summary>Water shallower than this is not looked at, metres (a street's rain).</summary>
        public const float IgnoreBelowM = 0.2f;

        /// <summary>The ground's slope is read this far either side, metres.</summary>
        public const float SlopeStepM = 8f;

        /// <summary>Hours between notices of the drowned and hurt.</summary>
        public const long NoticeEveryHours = 6;

        /// <summary>A warning this long before the water, hours, lets the civil protection go door to door.</summary>
        public const double DoorToDoorLeadHours = 2;

        /// <summary>The evacuation zone id of a river stretch's plain (negative: never a warning's own id).</summary>
        public static int ZoneIdOf(int reach) => -(1000 + reach);

        protected override void OnCreate() => RequireForUpdate<SimClock>();

        protected override void OnUpdate()
        {
            if (!MapSession.HasMap) return;
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            FloodExposure exposure = FloodPeopleSession.Exposure;
            long hour = GameCalendar.FloorDiv(clock.CalendarMs, GameCalendar.MsPerHour);
            if (exposure.LastHour == long.MinValue || hour < exposure.LastHour)
            {
                exposure.LastHour = hour;
                return;
            }

            if (hour == exposure.LastHour) return;
            exposure.LastHour = hour;
            CompleteDependency();
            EvacuatePlains(EntityManager, clock.CalendarMs);
            People(EntityManager, exposure, clock, hour);
        }

        // ------------------------------------------------------------------ the plain

        static void EvacuatePlains(EntityManager em, long nowMs)
        {
            EvacuationLedger ledger = EvacuationSystem.Of(em.World);
            RiverFloods floods = RiverFloodSession.Current;
            RiverFlow flow = RiverFlowSession.Current;
            TerrainMap map = MapSession.Current;
            if (ledger == null || floods == null || map == null) return;

            if (!floods.Active)
            {
                // The flood is over: our zones lifted.
                foreach (EvacuationZone z in ledger.Zones)
                {
                    if (z.InForce && z.Source == EvacuationSource.Warning && z.SourceId <= ZoneIdOf(0) && !DamAlerts.IsDamZone(z.SourceId)) ledger.Lift(z.Id, nowMs);   // a dam's zones are its own (#584)
                }

                return;
            }

            if (flow == null) return;
            foreach (RiverFloodReach r in floods.Reaches)
            {
                if (r.Stage == RiverFloodStage.Normal || r.Reach < 0 || r.Reach >= flow.Count) continue;
                int id = ZoneIdOf(r.Reach);
                if (OrderedSince(ledger, id, floods.StartMs)) continue;
                EvacuationZone zone = PlainOf(map, flow.Reach(r.Reach), r, id);
                if (zone == null) continue;
                zone.ReachBp = r.Stage == RiverFloodStage.Warning && r.LeadHours >= DoorToDoorLeadHours ? 10_000 : WarningRules.BroadcastBp;
                ledger.Order(zone, nowMs);
            }
        }

        /// <summary>Whether a zone of this id was ordered in this flood (in force or lifted by the player).</summary>
        static bool OrderedSince(EvacuationLedger ledger, int id, long sinceMs)
        {
            foreach (EvacuationZone z in ledger.Zones)
            {
                if (z.Source == EvacuationSource.Warning && z.SourceId == id && z.OrderedMs >= sinceMs) return true;
            }

            return false;
        }

        /// <summary>The plain along a stretch, as circles every <see cref="FloodPlain.SpacingM"/>; null without a line.</summary>
        static EvacuationZone PlainOf(TerrainMap map, RiverReach reach, RiverFloodReach r, int id)
        {
            int n = reach.PointCount;
            if (n < 2) return null;
            var zone = new EvacuationZone { Reason = Translations.Mark("River flood"), Source = EvacuationSource.Warning, SourceId = id };
            float maxM = RiverFloodDesign.RadiusM(reach.Width);
            Func<float, float, float> ground = (x, z) => map.HeightAt(new float2(x, z));
            float next = 0f, along = 0f;
            for (int p = 0; p + 1 < n; p++)
            {
                float ax = reach.PointX(p), az = reach.PointZ(p), dx = reach.PointX(p + 1) - ax, dz = reach.PointZ(p + 1) - az;
                float len = math.sqrt(dx * dx + dz * dz);
                while (len > 0f && next <= along + len)
                {
                    float t = (next - along) / len;
                    float x = ax + dx * t, z = az + dz * t;
                    float bank = SurfaceAt(map, x, z);
                    if (float.IsNaN(bank)) bank = ground(x, z);
                    float level = FloodPlain.LevelOver(bank, r.BankfullM3s, r.BankfullDepthM);
                    zone.Circles.Add(new EvacuationCircle(x, z, FloodPlain.HalfWidthM(ground, x, z, dx, dz, level, maxM)));
                    next += FloodPlain.SpacingM;
                }

                along += len;
            }

            return zone.Circles.Count > 0 ? zone : null;
        }

        /// <summary>The map's own water surface at a point (the river's), NaN where dry.</summary>
        static float SurfaceAt(TerrainMap map, float x, float z)
        {
            MapDefinition d = map.Definition;
            float2 g = (d.Clamp(new float2(x, z)) - d.Min) / d.CellSize;
            return map.FixedWaterSample(0, (int)math.round(g.x), (int)math.round(g.y));
        }

        // ------------------------------------------------------------------ people in the water

        static void People(EntityManager em, FloodExposure exposure, in SimClock clock, long hour)
        {
            NumberLayer layer = FloodDepthSession.Update();
            bool deep = false;
            if (layer != null && !layer.IsEmpty)
            {
                layer.Range(out _, out float deepest);
                deep = deepest >= FloodHazard.DangerFromDepthM;
            }

            if (!deep || TsunamiSession.HasWater)
            {
                exposure.CloseIfQuiet(hour);
                Notify(exposure, hour, clock.CalendarMs);
                return;
            }

            exposure.Exposed(hour);
            int target = FloodDisaster();
            bool riverWarned = RiverFloodSession.Current?.Active == true;
            uint stream = CasualtyStream ^ (uint)(exposure.EventId * 0x9E3779B1u);
            FloodFlowField flow = FlowField(MapSession.Current, clock.CalendarMs);
            CasualtyCount c = DisasterCasualties.TakePeople(em, target, stream, clock, (p, spot) =>
                {
                    if (spot.Where == Whereabouts.Out) return default; // inside somewhere else; out of doors (#580) they stand in the water where they are
                    double rating = RatingAt(layer, flow, spot.X, spot.Z);
                    int centis = FloodHazard.Centis(rating);
                    int worst = exposure.WorstOf(p.Id);
                    if (rating < FloodHazard.SomeFrom || centis <= worst) return default;
                    exposure.Raise(p.Id, centis);
                    WarningReach reach = WarningSession.ReachAt(spot.X, spot.Z);
                    bool warned = riverWarned || reach.ShareBp > 0;
                    return FloodHazard.ChanceBetween(worst / 100.0, rating, warned);
                },
                p => (ulong)exposure.WorstOf(p.Id) + 1);
            if (c.Deaths + c.Injured > 0)
            {
                exposure.Deaths += c.Deaths;
                exposure.Injured += c.Injured;
                exposure.UnreportedDeaths += c.Deaths;
                exposure.UnreportedInjured += c.Injured;
                DisasterScheduler scheduler = DisasterSession.Scheduler;
                Disaster d = target > 0 ? scheduler?.Get(target) : null;
                if (d != null) scheduler.Report(d, new DisasterToll { Deaths = c.Deaths, Injured = c.Injured }, clock.CalendarMs);
            }

            Notify(exposure, hour, clock.CalendarMs);
        }

        static readonly FloodFlowField s_Flow = new FloodFlowField();

        /// <summary>
        /// Where the water's own flow is known (issue #580): beside each place
        /// of a river over its banks, the flow over the banks, the water
        /// surface's fall along the river (between the stretch's places) and
        /// the wet width across at the flood's level; beside each station of a
        /// dam break's wave, the wave's own speed by the share of its depth
        /// standing there (<see cref="FloodHazard.DamBreakVelocityMs"/>); over a
        /// storm surge's coast, the front's speed from the surge's own rise or
        /// fall (<see cref="FloodHazard.SurgeLevelRateMs"/>). Worked out afresh
        /// each hour stepped, in the reaches', waves', stations' and disasters' order.
        /// </summary>
        static FloodFlowField FlowField(TerrainMap map, long nowMs)
        {
            s_Flow.Clear();
            if (map == null) return s_Flow;
            float cell = map.PlayWater.CellSize;
            DamSafetyWorks safety = DamSafetySession.Current;
            if (safety != null)
            {
                foreach (DamBreakWave wave in safety.Waves)
                {
                    foreach (DamBreakStation s in wave.Stations)
                    {
                        double share = wave.ShareAt(s, nowMs);
                        if (share > 0) s_Flow.AddSpeed(s.X, s.Z, s.Radius * cell, FloodHazard.DamBreakVelocityMs(share));
                    }
                }
            }

            foreach (Disaster d in DisasterSession.Scheduler?.Active ?? (IEnumerable<Disaster>)Array.Empty<Disaster>())
            {
                if (d.KindId != DisasterIds.CoastalFlood || d.Phase != DisasterPhase.Impact) continue;
                double rate = FloodHazard.SurgeLevelRateMs(CoastalFloodKind.SurgeOf(d), nowMs);
                s_Flow.AddFront(d.Place.X, d.Place.Z, d.RadiusM + CoastalFloodKind.StationRadiusM, rate);
            }

            RiverFloods floods = RiverFloodSession.Current;
            if (floods == null || !floods.Active) return s_Flow;
            Func<float, float, float> ground = (x, z) => map.HeightAt(new float2(x, z));
            foreach (RiverFloodReach r in floods.Reaches)
            {
                double overbank = r.FlowM3s - r.BankfullM3s;
                if (r.Stage != RiverFloodStage.Flooding || !(overbank > 0)) continue;
                List<RiverFloodStation> st = r.Stations;
                for (int k = 0; k < st.Count; k++)
                {
                    RiverFloodStation s = st[k];
                    if (s.BodyId <= 0) continue;
                    RiverFloodStation n = k + 1 < st.Count ? st[k + 1] : k > 0 ? st[k - 1] : null;
                    double slope = double.NaN, width = 0;
                    float half = s.Radius * cell;
                    if (n != null && math.abs(n.Along - s.Along) > 1f)
                    {
                        slope = math.abs(s.BaseLevel - n.BaseLevel) / math.abs(n.Along - s.Along);
                        float dx = n.X - s.X, dz = n.Z - s.Z, len = math.sqrt(dx * dx + dz * dz);
                        if (len > 0f)
                        {
                            float level = s.BaseLevel + r.RiseM;
                            float nx = -dz / len, nz = dx / len;
                            width = FloodPlain.ReachM(ground, s.X, s.Z, nx, nz, level, half) + FloodPlain.ReachM(ground, s.X, s.Z, -nx, -nz, level, half) + FloodPlain.StepM;
                        }
                    }

                    s_Flow.Add(s.X, s.Z, half, slope, overbank, width);
                }
            }

            return s_Flow;
        }

        /// <summary>
        /// The flood water's hazard rating at a point: its depth and its speed,
        /// from the water's own flow where the river flood model knows it
        /// (<see cref="FloodFlowField"/>: river floods, dam breaks, storm
        /// surges), else down the ground's slope (other high waters).
        /// </summary>
        static double RatingAt(NumberLayer layer, FloodFlowField flow, float x, float z)
        {
            float depth = FloodDepth.DepthAt(layer, x, z);
            if (!(depth >= IgnoreBelowM)) return 0;
            if (flow != null && flow.Count > 0 && flow.TryVelocity(x, z, depth, out double own, s_SlopeAt)) return FloodHazard.Rating(depth, own);
            double v = FloodHazard.VelocityMs(depth, GroundSlope(x, z));
            return FloodHazard.Rating(depth, v);
        }

        static readonly Func<float, float, double> s_SlopeAt = GroundSlope;

        /// <summary>The ground's slope at a point, read <see cref="SlopeStepM"/> either side.</summary>
        static double GroundSlope(float x, float z)
        {
            float gx = (MapSession.GroundHeight(x + SlopeStepM, z) - MapSession.GroundHeight(x - SlopeStepM, z)) / (2f * SlopeStepM);
            float gz = (MapSession.GroundHeight(x, z + SlopeStepM) - MapSession.GroundHeight(x, z - SlopeStepM)) / (2f * SlopeStepM);
            return math.sqrt(gx * gx + gz * gz);
        }

        /// <summary>The flood disaster striking whose toll the drowned go to (the oldest river flood, coastal flood or dam break), or 0.</summary>
        static int FloodDisaster()
        {
            DisasterScheduler s = DisasterSession.Scheduler;
            if (s == null) return 0;
            int best = 0;
            foreach (Disaster d in s.Active)
            {
                if (d.KindId != DisasterIds.RiverFlood && d.KindId != DisasterIds.CoastalFlood && d.KindId != DisasterIds.DamBreak) continue;
                if (d.Phase != DisasterPhase.Impact && d.Phase != DisasterPhase.Aftermath) continue;
                if (best == 0 || d.Id < best) best = d.Id;
            }

            return best;
        }

        /// <summary>
        /// People drowned or hurt in vehicles stalled in flood water (issue #580,
        /// drawn by the traffic, TrafficSystem.Incidents.cs): counted with the
        /// flood's event and toll, told in the next "Caught in the flood" notice.
        /// </summary>
        public static void CaughtInVehicles(int deaths, int injured, long nowMs)
        {
            if (deaths + injured <= 0) return;
            FloodExposure exposure = FloodPeopleSession.Exposure;
            exposure.Exposed(GameCalendar.FloorDiv(nowMs, GameCalendar.MsPerHour));
            exposure.Deaths += deaths;
            exposure.Injured += injured;
            exposure.UnreportedDeaths += deaths;
            exposure.UnreportedInjured += injured;
            int target = FloodDisaster();
            DisasterScheduler scheduler = DisasterSession.Scheduler;
            Disaster d = target > 0 ? scheduler?.Get(target) : null;
            if (d != null) scheduler.Report(d, new DisasterToll { Deaths = deaths, Injured = injured }, nowMs);
        }

        static void Notify(FloodExposure e, long hour, long nowMs)
        {
            if (e.UnreportedDeaths + e.UnreportedInjured == 0) return;
            if (e.LastNoticeHour != long.MinValue && hour - e.LastNoticeHour < NoticeEveryHours) return;
            NotificationFeed.Post(nowMs, NotificationArea.Environment, e.UnreportedDeaths > 0 ? Importance.Critical : Importance.Warning,
                Translations.T("Caught in the flood"),
                Translations.T("{0} people drowned and {1} were hurt in deep or fast flood water. Keep people out of the water and off flooded roads.",
                    DisplayUnits.Count(e.UnreportedDeaths), DisplayUnits.Count(e.UnreportedInjured)));
            e.UnreportedDeaths = e.UnreportedInjured = 0;
            e.LastNoticeHour = hour;
        }
    }

    /// <summary>
    /// Flood water and people in saved games (issue #580, <see cref="FloodExposure.Write"/>):
    /// the flood event and who it caught. The plain's evacuation zones are the
    /// evacuation's. A save without it has no event.
    /// </summary>
    [SaveSection]
    public sealed class FloodPeopleSaveSection : SaveSection
    {
        public override string Id => "disasters.flood-people";
        public override int Version => 1;

        /// <summary>After the disasters (600) and the volcanoes (601).</summary>
        public override int Order => 602;

        public override void Write(SaveWriter w) => FloodPeopleSession.Write(w.Out);

        public override void Read(SaveReader r) => FloodPeopleSession.Read(r.In);

        public override void ReadMissing(SaveReader r) => FloodPeopleSession.Reset();
    }
}
