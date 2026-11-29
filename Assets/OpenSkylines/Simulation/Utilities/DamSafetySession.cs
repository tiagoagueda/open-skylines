using System.Collections.Generic;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// The safety of the game's dams (issue #401, <see cref="DamSafetyWorks"/>),
    /// run by <see cref="DamSession.Step"/> around the reservoirs' water
    /// account: each dam's spillway sized for its design flood, floods routed
    /// through the reservoir, overtopping, ageing and inspections (paid
    /// monthly on the budget line <see cref="InspectionLine"/> for the
    /// municipality's dams), and dam breaks: the dam and its reservoir go, the
    /// breach's outflow goes down the river (<see cref="RiverFlow.SetRelease"/>
    /// on the stretch below) and a wave of <see cref="WaterBodyKind.Flood"/>
    /// bodies down the valley, which flood damage reads (<see cref="WaveSurfaceAt"/>).
    /// Notices for overtopping and breaks (with the evacuation warning).
    /// Saved by <see cref="DamSafetySaveSection"/>. Main thread.
    /// </summary>
    public static class DamSafetySession
    {
        /// <summary>The budget line of inspections, repairs and the warning plans of the municipality's dams.</summary>
        public const string InspectionLine = "dams:inspections";

        static DamSafetyWorks s_Works;
        static TerrainMap s_Map;
        static long s_CostMonth = long.MinValue;
        static readonly Dictionary<int, (uint revision, DamBreakWave wave)> s_Previews = new Dictionary<int, (uint, DamBreakWave)>();

        /// <summary>The dams' safety on the open map; null without a map.</summary>
        public static DamSafetyWorks Current
        {
            get
            {
                TerrainMap map = MapSession.Current;
                if (map == null) return null;
                if (s_Works == null || s_Map != map)
                {
                    s_Works = new DamSafetyWorks();
                    s_Map = map;
                    s_Previews.Clear();
                }

                // Every way a dam breaks comes through here: the game's choice (#765) is read each time.
                s_Works.NoFailures = !DisasterChoices.Allows(Core.Setup.GameSetup.Current, DisasterIds.DamBreak);
                return s_Works;
            }
        }

        /// <summary>Adds to a plan's cost the spillway for its default design flood above the 100-year one every dam has (#401).</summary>
        public static void PriceSpillway(DamPlan plan, double catchmentM2) => DamFloodDesign.Price(plan, catchmentM2);

        /// <summary>
        /// Links a dam just started to its safety with the spillway its plan chose (issue #584: design flood, gates
        /// and how they are worked), so a save made before the next step keeps the choice.
        /// </summary>
        internal static void Configure(DamWorks works, Dam dam, DamPlan plan)
        {
            DamSafetyWorks safety = Current;
            if (safety == null || works == null || dam == null || plan == null) return;
            BeforeStep(works);
            DamSafety s = dam.Safety ?? safety.Of(dam.Id);
            DamSafetyWorks.Configure(s, dam, plan.DesignReturnYears, plan.Gated, plan.GateMode, s?.MeanM3s ?? plan.MeanInflowM3s, s?.CatchmentM2 ?? 0);
        }

        /// <summary>Links the dams to their safety before the water account (<see cref="DamSession.Step"/>).</summary>
        internal static void BeforeStep(DamWorks works)
        {
            DamSafetyWorks safety = Current;
            if (safety == null || works == null) return;
            RiverFlow flow = RiverFlowSession.Current;
            safety.Attach(works, d =>
            {
                int r = DamSession.ReachOf(d, flow);
                if (r < 0) return (d.StandInMeanM3s, 0d);
                RiverReach reach = flow.Reach(r);
                return (reach.YearlyMeanM3s, reach.UpstreamM2);
            });
        }

        /// <summary>After the water account: ageing, inspections, overtopping, breaks, the waves; the notices; the month's costs.</summary>
        internal static void AfterStep(DamWorks works, long nowMs, long elapsedMs)
        {
            DamSafetyWorks safety = Current;
            TerrainMap map = MapSession.Current;
            if (safety == null || works == null || map == null) return;

            RiverFlow flow = RiverFlowSession.Current;
            safety.Step(works, nowMs, elapsedMs / 1000d, map.PlayWater, Ground(map), DamSession.ReleasedDam, (wave, m3s) => Surge(flow, wave, m3s));
            Notify(nowMs, safety.TakeEvents());

            // Inspections and repairs, paid once a month for the municipality's dams.
            long month = OpenSkylines.Core.Calendar.GameCalendar.MonthNumber(nowMs);
            if (s_CostMonth == long.MinValue) s_CostMonth = month;
            if (month != s_CostMonth)
            {
                s_CostMonth = month;
                long cents = safety.TakeCosts(id =>
                {
                    Dam d = works.Get(id);
                    return d == null || !DamSession.StateOwned(d);
                });
                if (cents > 0) EconomySession.Current?.Budget?.Pay(InspectionLine, cents);
            }
        }

        static System.Func<int, int, float> Ground(TerrainMap map) => (i, j) => map.Sample(0, i, j);

        /// <summary>
        /// The valley below warned (issue #584, <see cref="DamAlerts"/>), after the safety's step: a large release
        /// coming down the river gets a notice and an alert zone along its banks; a failing dam the evacuation of
        /// the valley its break would flood, through the city's evacuation (<see cref="People.EvacuationSystem"/>,
        /// as a warning's zone). Zones no longer needed are lifted. <paramref name="em"/> is the world whose
        /// evacuation orders them (none: the notices only).
        /// </summary>
        internal static void Alerts(EntityManager em, bool hasWorld, long nowMs)
        {
            DamWorks works = DamSession.Current;
            DamSafetyWorks safety = Current;
            TerrainMap map = MapSession.Current;
            if (works == null || safety == null || map == null) return;
            EvacuationLedger ledger = hasWorld ? People.EvacuationSystem.Of(em.World) : null;

            System.Func<EvacuationZoneSpec, int, int> order = null;
            if (ledger != null)
            {
                order = (spec, sourceId) =>
                {
                    var zone = new EvacuationZone
                    {
                        Reason = spec.Reason, Source = EvacuationSource.Warning, SourceId = sourceId,
                        ReachBp = spec.BroadcastOnly ? WarningRules.BroadcastBp : 10_000,
                    };
                    foreach ((float x, float z, float r) in spec.Circles) zone.Circles.Add(new EvacuationCircle(x, z, r));
                    return ledger.Order(zone, nowMs);
                };
            }

            List<DamAlertEvent> events = DamAlerts.Step(works, BreakArea, map.PlayWater.CellSize, order);
            if (hasWorld) events.AddRange(ForecastAhead(em, works));
            NotifyAlerts(nowMs, events);
            if (hasWorld) CloseRoads(em, works, safety, map, nowMs);

            if (ledger == null) return;
            List<int> lift = null;
            foreach (EvacuationZone z in ledger.Zones)
            {
                if (z.InForce && z.Source == EvacuationSource.Warning && DamAlerts.IsDamZone(z.SourceId) && !DamAlerts.StillNeeded(z.SourceId, works, safety.Waves))
                {
                    (lift ??= new List<int>()).Add(z.Id);
                }
            }

            if (lift != null)
            {
                foreach (int id in lift) ledger.Lift(id, nowMs);
            }
        }

        /// <summary>
        /// Tomorrow's forecast (issue #584): the day's rain from the weather outlook (<see cref="Core.Sky.WeatherOutlook"/>,
        /// a plain function of the saved weather); the dams a large release is likely from tell the valley a day
        /// ahead (<see cref="DamAlerts.Forecast"/>, said once for that day: kept with each dam's safety). Looked at
        /// each step while some dam has not been told of tomorrow, so a game loaded runs as it would have.
        /// </summary>
        static List<DamAlertEvent> ForecastAhead(EntityManager em, DamWorks works)
        {
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<Core.SimClock>());
            if (works.Dams.Count == 0 || !q.TryGetSingleton(out Core.SimClock clock)) return new List<DamAlertEvent>();
            long tomorrow = clock.DayNumber + 1;
            bool any = false;
            foreach (Dam d in works.Dams) any |= d.Built && d.Safety != null && !d.Safety.ReleaseAlert && d.Safety.ForecastDay < tomorrow;
            if (!any || !Core.Sky.WeatherOutlook.TryForDay(em, tomorrow, clock.WorldSeed, out Core.Sky.WeatherState outlook)) return new List<DamAlertEvent>();
            double rain = outlook.DayWet && outlook.PrecipitationKind != Core.Sky.PrecipitationKind.Snow ? outlook.DayAmount : 0;
            return DamAlerts.Forecast(works, tomorrow, rain, outlook.GroundWetness);
        }

        /// <summary>
        /// Roads closed just ahead of a dam's flood (issue #584, <see cref="DamAlerts.ClosingCircles"/>): those
        /// whose middle lies where a failing dam's break would reach within half an hour, or where a break's wave
        /// arrives within half an hour, until its water has gone; then opened again. Kept (saved) as the segments'
        /// middles; the lane network leaves them out (<see cref="ClosedRoads"/>, read by the road works' closures).
        /// </summary>
        static void CloseRoads(EntityManager em, DamWorks works, DamSafetyWorks safety, TerrainMap map, long nowMs)
        {
            List<(float x, float z, float r)> circles = DamAlerts.ClosingCircles(works, safety.Waves, BreakArea, map.PlayWater.CellSize, nowMs);
            if (circles.Count == 0 && safety.ClosedRoads.Count == 0) return;

            var middles = new List<(float x, float z)>();
            Entity touch = Entity.Null;
            using (var query = em.CreateEntityQuery(ComponentType.ReadOnly<Core.Roads.RoadSegment>()))
            using (Unity.Collections.NativeArray<Entity> entities = query.ToEntityArray(Unity.Collections.Allocator.Temp))
            using (Unity.Collections.NativeArray<Core.Roads.RoadSegment> segments = query.ToComponentDataArray<Core.Roads.RoadSegment>(Unity.Collections.Allocator.Temp))
            {
                HashSet<long> before = Keys(safety.ClosedRoads);
                for (int k = 0; k < segments.Length; k++)
                {
                    float3 mid = segments[k].Curve.Position(0.5f);
                    bool inside = false;
                    foreach ((float x, float z, float r) in circles)
                    {
                        float dx = mid.x - x, dz = mid.z - z;
                        if (dx * dx + dz * dz <= r * r)
                        {
                            inside = true;
                            break;
                        }
                    }

                    if (inside) middles.Add((mid.x, mid.z));
                    if (inside != before.Contains(Key(mid.x, mid.z)) && touch == Entity.Null) touch = segments[k].Start;
                }
            }

            int was = safety.ClosedRoads.Count;
            if (!safety.SetClosedRoads(middles)) return;
            if (touch != Entity.Null) Roads.RoadNetworkEditor.Touch(em, touch);   // the lanes are built again without them, or with them back
            int now = safety.ClosedRoads.Count;
            if (now > was)
            {
                NotificationFeed.Post(nowMs, NotificationArea.Transport, Importance.Warning, Translations.T("Roads closed ahead of the flood"),
                    Translations.T("{0} road stretches in the flood's path below the dam are closed until the water has gone.", now), null);
            }
            else if (now == 0)
            {
                NotificationFeed.Post(nowMs, NotificationArea.Transport, Importance.Info, Translations.T("Roads open again"),
                    Translations.T("The flood below the dam has gone; its roads are open again."), null);
            }
        }

        static long Key(float x, float z) => ((long)math.round(x * 2f) << 32) ^ (uint)(int)math.round(z * 2f);

        static HashSet<long> Keys(IReadOnlyList<(float x, float z)> points)
        {
            var keys = new HashSet<long>();
            foreach ((float x, float z) in points) keys.Add(Key(x, z));
            return keys;
        }

        /// <summary>The road segments closed ahead of a dam's flood now (issue #584), in entity order: for the road works' closures.</summary>
        public static List<Entity> ClosedRoads(EntityManager em)
        {
            var closed = new List<Entity>();
            DamSafetyWorks safety = s_Works;
            if (safety == null || safety.ClosedRoads.Count == 0) return closed;
            HashSet<long> keys = Keys(safety.ClosedRoads);
            using (var query = em.CreateEntityQuery(ComponentType.ReadOnly<Core.Roads.RoadSegment>()))
            using (Unity.Collections.NativeArray<Entity> entities = query.ToEntityArray(Unity.Collections.Allocator.Temp))
            using (Unity.Collections.NativeArray<Core.Roads.RoadSegment> segments = query.ToComponentDataArray<Core.Roads.RoadSegment>(Unity.Collections.Allocator.Temp))
            {
                for (int k = 0; k < segments.Length; k++)
                {
                    float3 mid = segments[k].Curve.Position(0.5f);
                    if (keys.Contains(Key(mid.x, mid.z))) closed.Add(entities[k]);
                }
            }

            closed.Sort((a, b) => a.Index.CompareTo(b.Index));
            return closed;
        }

        static void NotifyAlerts(long nowMs, List<DamAlertEvent> events)
        {
            foreach (DamAlertEvent e in events)
            {
                var where = new float3(e.X, 0f, e.Z);
                string name = Translations.T("{0} {1}", Translations.T(DamDesign.Name(e.Type)), e.DamId);
                switch (e.Kind)
                {
                    case DamAlertKind.Release:
                        NotificationFeed.Post(nowMs, NotificationArea.Utilities, Importance.Warning, Translations.T("Dam release warning"),
                            Translations.T("{0} is about to let {1} m³/s down the river, {2} times its usual flow. The banks for {3} below are on alert: keep away from the water.",
                                name, Core.Setup.DisplayUnits.Number(e.FlowM3s, "#,0.#"), Core.Setup.DisplayUnits.Number(e.TimesMean, "0.#"),
                                Core.Setup.DisplayUnits.Length(e.LengthM)),
                            where);
                        break;
                    case DamAlertKind.ReleaseOver:
                        NotificationFeed.Post(nowMs, NotificationArea.Utilities, Importance.Info, Translations.T("Dam release over"),
                            Translations.T("{0}: the river below is back within its banks; the alert is lifted.", name), where);
                        break;
                    case DamAlertKind.Failing:
                        NotificationFeed.Post(nowMs, NotificationArea.Utilities, Importance.Critical, Translations.T("Dam failing"),
                            Translations.T("{0} may break: the valley below is being evacuated, {1} down from the wall.", name, Core.Setup.DisplayUnits.Length(e.LengthM)),
                            where, alert: AlertKind.DisasterWarning);
                        break;
                    case DamAlertKind.Forecast:
                        NotificationFeed.Post(nowMs, NotificationArea.Utilities, Importance.Warning, Translations.T("Dam release forecast"),
                            Translations.T("{0}: tomorrow's rain may bring a flood of {1} m³/s, {2} times the river's usual flow, more than its reservoir can hold. A large release down the river is likely: keep away from the banks below.",
                                name, Core.Setup.DisplayUnits.Number(e.FlowM3s, "#,0.#"), Core.Setup.DisplayUnits.Number(e.TimesMean, "0.#")),
                            where);
                        break;
                    case DamAlertKind.FailingOver:
                        NotificationFeed.Post(nowMs, NotificationArea.Utilities, Importance.Notable, Translations.T("Dam held"),
                            Translations.T("{0} held and the water is back under its crest: the valley's evacuation is lifted. The dam will be inspected.", name), where);
                        break;
                }
            }
        }

        static void Surge(RiverFlow flow, DamBreakWave wave, double m3s)
        {
            if (flow == null) return;
            int r = flow.ReachAt(wave.X, wave.Z, 120f);
            if (r < 0) return;
            if (double.IsNaN(m3s)) flow.ClearRelease(r);
            else flow.SetRelease(r, m3s + flow.Reach(r).InflowM3s);   // the breach on top of the river itself
        }

        static void Notify(long nowMs, List<DamSafetyEvent> events)
        {
            foreach (DamSafetyEvent e in events)
            {
                var where = new float3(e.X, 0f, e.Z);
                string name = Translations.T("{0} {1}", Translations.T(DamDesign.Name(e.Type)), e.DamId);
                switch (e.Kind)
                {
                    case DamSafetyEventKind.Overtopping:
                        NotificationFeed.Post(nowMs, NotificationArea.Utilities, Importance.Critical, Translations.T("Dam overtopping"),
                            e.Type == DamType.Embankment
                                ? Translations.T("{0}: the flood is larger than its spillway and goes over the crest. An embankment can wash away: be ready to warn the valley below.", name)
                                : Translations.T("{0}: the flood is larger than its spillway and goes over the crest.", name),
                            where);
                        break;
                    case DamSafetyEventKind.Broke:
                        DamBreakWave w = e.Wave;
                        string body = Translations.T("{0} has broken ({1}). A flood wave {2} deep is going down {3} of the valley below.", name,
                            Translations.T(DamSafetyReadout.CauseName(w.Cause)), Core.Setup.DisplayUnits.Height(w.Stations.Count > 0 ? w.Stations[0].DepthM : 0),
                            Core.Setup.DisplayUnits.Length(w.LengthM));
                        body += " " + (w.Warned
                            ? Translations.T("The sirens have sounded: evacuate the valley below now.")
                            : Translations.T("There was no warning plan: the valley below had no warning."));
                        NotificationFeed.Post(nowMs, NotificationArea.Utilities, Importance.Critical, Translations.T("Dam break"), body, where,
                            alert: AlertKind.DisasterWarning);
                        Disasters.DamBreakKind.Record(e.DamId, w, nowMs);   // so warnings, response and damage hear of it (issue #342)
                        break;
                    case DamSafetyEventKind.SlideWave:
                        NotificationFeed.Post(nowMs, NotificationArea.Utilities, Importance.Critical, Translations.T("Landslide into a reservoir"),
                            Translations.T("{0}: a landslide into the reservoir sent a wave {1} over the crest. The dam held; it will be inspected.", name,
                                Core.Setup.DisplayUnits.Height(e.WaveM)),
                            where);
                        break;
                    case DamSafetyEventKind.GatesOpened:
                        // A release warning (#584): the river below rises before the flood itself arrives.
                        NotificationFeed.Post(nowMs, NotificationArea.Utilities, Importance.Warning, Translations.T("Dam gates opened"),
                            Translations.T("{0}: a flood is coming and the gates are open to make room for it. The river below carries {1} m³/s: keep away from its banks.",
                                name, Core.Setup.DisplayUnits.Number(e.FlowM3s, "#,0.#")),
                            where);
                        break;
                    case DamSafetyEventKind.Inspected:
                        NotificationFeed.Post(nowMs, NotificationArea.Utilities, Importance.Info, Translations.T("Dam inspected"),
                            Translations.T("{0} was inspected and repaired for {1}.", name, Core.Setup.DisplayUnits.Money(e.Cents / 100.0)), where);
                        break;
                }
            }
        }

        /// <summary>The surface of a dam break's flood at a point, metres; NaN where none stands.</summary>
        public static float WaveSurfaceAt(float x, float z)
        {
            // A dam break's wave, a high water (issue #38) or a tsunami's waves (#352): all stand as flood bodies.
            if ((s_Works == null || s_Works.Waves.Count == 0) && !WaterworksSession.HasHighWater && !Disasters.TsunamiSession.HasWater) return float.NaN;
            TerrainMap map = MapSession.Current;
            if (map == null) return float.NaN;
            PlayWater water = map.PlayWater;
            return DamSafetyWorks.WaveSurfaceAt(water, water.CellX(x), water.CellZ(z));
        }

        /// <summary>Breaks a dam now (god mode, a scenario, the disasters of M9). The wave, or null when there is no such built dam.</summary>
        public static DamBreakWave Break(int damId, DamFailureCause cause, long nowMs)
        {
            DamWorks works = DamSession.Current;
            DamSafetyWorks safety = Current;
            TerrainMap map = MapSession.Current;
            if (works == null || safety == null || map == null) return null;
            BeforeStep(works);
            DamBreakWave wave = safety.Break(works, works.Get(damId), cause, nowMs, map.PlayWater, Ground(map), DamSession.ReleasedDam);
            Notify(nowMs, safety.TakeEvents());
            return wave;
        }

        /// <summary>
        /// Shakes every built dam (an earthquake, #346): <paramref name="pgaAt"/>
        /// gives the peak ground acceleration at each, g; each breaks by its
        /// chance (<see cref="DamSafetyWorks.EarthquakeChance"/>: its date, type
        /// and condition). The waves of those that broke.
        /// </summary>
        public static List<DamBreakWave> Shake(System.Func<Dam, double> pgaAt, long nowMs)
        {
            DamWorks works = DamSession.Current;
            DamSafetyWorks safety = Current;
            TerrainMap map = MapSession.Current;
            if (works == null || safety == null || map == null || pgaAt == null) return new List<DamBreakWave>();
            BeforeStep(works);
            List<DamBreakWave> waves = safety.Shake(works, nowMs, pgaAt, map.PlayWater, Ground(map), DamSession.ReleasedDam);
            Notify(nowMs, safety.TakeEvents());
            return waves;
        }

        /// <summary>
        /// Earth that slid (issue #584, the landslides of #350): each cell's debris, metres thick on
        /// <paramref name="cellM2"/>, that came down into a dam's reservoir sends a wave at its wall
        /// (<see cref="DamSafetyWorks.Slide"/>), which may go over the crest and break it
        /// (<see cref="DamFailureCause.Landslide"/>). The waves of the dams that broke.
        /// </summary>
        public static List<DamBreakWave> SlideInto(IEnumerable<(float x, float z, float thicknessM)> debris, float cellM2, long nowMs)
        {
            var broke = new List<DamBreakWave>();
            DamWorks works = DamSession.Current;
            DamSafetyWorks safety = Current;
            TerrainMap map = MapSession.Current;
            if (works == null || safety == null || map == null || debris == null || works.Dams.Count == 0) return broke;

            PlayWater water = map.PlayWater;
            var byBody = new Dictionary<int, Dam>();
            foreach (Dam d in works.Dams)
            {
                if (d.Built && d.BodyId != 0) byBody[d.BodyId] = d;
            }

            if (byBody.Count == 0) return broke;
            var volume = new SortedDictionary<int, double>();   // by dam id: the same order on every machine
            foreach ((float x, float z, float thicknessM) in debris)
            {
                if (!(thicknessM > 0)) continue;
                int body = water.BodyAt(water.CellX(x), water.CellZ(z));
                if (body == 0 || !byBody.TryGetValue(body, out Dam d)) continue;
                volume.TryGetValue(d.Id, out double v);
                volume[d.Id] = v + (double)thicknessM * cellM2;
            }

            if (volume.Count == 0) return broke;
            BeforeStep(works);
            foreach (KeyValuePair<int, double> kv in volume)
            {
                DamBreakWave w = safety.Slide(works, works.Get(kv.Key), kv.Value, nowMs, water, Ground(map), DamSession.ReleasedDam);
                if (w != null) broke.Add(w);
            }

            Notify(nowMs, safety.TakeEvents());
            return broke;
        }

        /// <summary>A dam's safety in words, with what a break would flood now.</summary>
        public static string Describe(Dam d)
        {
            DamSafetyWorks safety = Current;
            TerrainMap map = MapSession.Current;
            if (d == null || safety == null || map == null) return string.Empty;
            DamSafety s = d.Safety ?? safety.Of(d.Id);
            if (s == null) return string.Empty;
            return DamSafetyReadout.Describe(d, s, BreakArea(d));
        }

        /// <summary>What a break of a dam would flood (the map of the area below), worked out again when the dams change.</summary>
        public static DamBreakWave BreakArea(Dam d)
        {
            TerrainMap map = MapSession.Current;
            DamWorks works = DamSession.Current;
            if (d == null || map == null || works == null) return null;
            uint revision = works.Revision;
            if (s_Previews.TryGetValue(d.Id, out (uint revision, DamBreakWave wave) cached) && cached.revision == revision) return cached.wave;
            DamBreakWave wave = DamSafetyWorks.Preview(d, map.PlayWater, Ground(map));
            s_Previews[d.Id] = (revision, wave);
            return wave;
        }

        // ------------------------------------------------------------------ saving

        public static void Write(System.IO.BinaryWriter w)
        {
            DamSafetyWorks works = Current ?? new DamSafetyWorks();
            works.Write(w);
            w.Write(s_CostMonth);
        }

        public static void Read(System.IO.BinaryReader r)
        {
            Reset();
            DamSafetyWorks works = Current ?? new DamSafetyWorks();
            works.Read(r);
            s_CostMonth = r.ReadInt64();
        }

        /// <summary>Forget the dams' safety (a new game, tests).</summary>
        public static void Reset()
        {
            s_Works = null;
            s_Map = null;
            s_CostMonth = long.MinValue;
            s_Previews.Clear();
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Reset();
    }

    /// <summary>
    /// The dams' safety (issue #401, <see cref="DamSafetySession"/>): each
    /// dam's spillway as sized, the wall's condition and inspections, the
    /// flood standing in it, and the waves of dams that broke (their flood
    /// bodies are in <c>core.play-water</c>). After the dams. A save without
    /// it (older games) sizes every dam's spillway for its default design
    /// flood, as new, at the next step.
    /// </summary>
    [SaveSection]
    public sealed class DamSafetySaveSection : SaveSection
    {
        public override string Id => "utilities.dam-safety";
        /// <summary>2: each dam's last landslide wave (issue #584, <see cref="DamSafetyWorks.SaveFormat"/>, read by its own format byte); version 1 reads as none.</summary>
        public override int Version => 4;   // 3: the spillway's gates (#584); 4: the valley's release and failing alerts (#584)

        /// <summary>After the dams (158).</summary>
        public override int Order => 159;

        public override void Write(SaveWriter w) => DamSafetySession.Write(w.Out);

        public override void Read(SaveReader r) => DamSafetySession.Read(r.In);

        public override void ReadMissing(SaveReader r) => DamSafetySession.Reset();
    }
}
