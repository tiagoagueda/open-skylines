using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// River floods in the game in progress (issue #344, <see cref="RiverFloods"/>):
    /// stepped by the utility solve after the dams and before the waterworks
    /// (<see cref="Step"/>), so the rivers go over their banks after heavy
    /// rain, the flood walls and levees are checked against the water the
    /// same solve, and floods from upstream (<see cref="Trigger"/>, the
    /// <see cref="RiverFloodDisaster"/>) go into the rivers' next step
    /// (<see cref="AddExchanges"/>). Posts the warning, the flood, the gates
    /// closed and opened, and the end. Saved by <see cref="RiverFloodSaveSection"/>.
    /// Without river lines (invented maps) nothing floods. Main thread.
    /// </summary>
    public static class RiverFloodSession
    {
        static RiverFloods s_Floods;
        static TerrainMap s_Map;
        static long s_NowMs = long.MinValue;
        static bool s_WarnedThisFlood, s_FloodedThisFlood;

        /// <summary>The river floods on the open map; null without a map.</summary>
        public static RiverFloods Current
        {
            get
            {
                TerrainMap map = MapSession.Current;
                if (map == null) return null;
                if (s_Floods == null || s_Map != map)
                {
                    s_Floods = new RiverFloods();
                    s_Map = map;
                    s_WarnedThisFlood = s_FloodedThisFlood = false;
                }

                return s_Floods;
            }
        }

        /// <summary>A flood stands or is warned of now.</summary>
        public static bool Active => s_Floods != null && s_Floods.Active;

        /// <summary>A flood warning stands somewhere (or a river is over its banks).</summary>
        public static bool Warning
        {
            get
            {
                if (s_Floods == null) return false;
                foreach (RiverFloodReach r in s_Floods.Reaches)
                {
                    if (r.Stage != RiverFloodStage.Normal) return true;
                }

                return false;
            }
        }

        /// <summary>The map's own water surface at a point (rivers, lakes, the sea; not play-time water), NaN where dry.</summary>
        static float FixedSurfaceAt(TerrainMap map, float x, float z)
        {
            MapDefinition d = map.Definition;
            float2 g = (d.Clamp(new float2(x, z)) - d.Min) / d.CellSize;
            return map.FixedWaterSample(0, (int)math.round(g.x), (int)math.round(g.y));
        }

        /// <summary>Moves the floods on once the rivers have (from the utility solve, after the dams); posts the notices.</summary>
        public static void Step(long nowMs)
        {
            s_NowMs = nowMs;
            RiverFloods floods = Current;
            TerrainMap map = MapSession.Current;
            if (floods == null || map == null) return;
            floods.Step(RiverFlowSession.Current, nowMs, map.PlayWater, (x, z) => FixedSurfaceAt(map, x, z), (i, j) => map.Sample(0, i, j),
                WaterworksSession.Current);
            Notify(nowMs, floods.TakeEvents());
        }

        /// <summary>The water of floods coming down from upstream, for the rivers' next step (from the utility solve's exchanges).</summary>
        public static void AddExchanges(List<RiverExchange> exchanges)
        {
            if (s_Floods == null || s_NowMs == long.MinValue) return;
            s_Floods.AddExchanges(exchanges, s_NowMs);
        }

        /// <summary>
        /// Sends a flood down a river from beyond the map: into the stretch
        /// nearest (x, z) within 1 km (NaN, or none near: where the most water
        /// comes onto the map), the flood of <paramref name="years"/> there,
        /// over <paramref name="hours"/>. Null without rivers.
        /// </summary>
        public static RiverFloodSurge Trigger(float x, float z, int years, double hours, long nowMs)
        {
            RiverFloods floods = Current;
            RiverFlow flow = RiverFlowSession.Current;
            if (floods == null || flow == null) return null;
            int reach = float.IsNaN(x) || float.IsNaN(z) ? -1 : flow.ReachAt(x, z, 1000f);
            RiverFloodSurge surge = floods.Trigger(flow, reach, years, hours, nowMs);
            if (s_NowMs == long.MinValue) s_NowMs = nowMs;
            Notify(nowMs, floods.TakeEvents());
            return surge;
        }

        /// <summary>Whether the gates of the flood walls and levees are closed on a flood warning.</summary>
        public static bool CloseGates
        {
            get => Current?.CloseGates ?? true;
            set
            {
                RiverFloods floods = Current;
                if (floods != null) floods.CloseGates = value;
            }
        }

        /// <summary>The river gauges' warning is the city's warning of a flood coming from upstream (<see cref="RiverFloodDisaster"/>): <see cref="DisasterScheduler.Warn"/>.</summary>
        static void WarnDisasters(long nowMs)
        {
            DisasterScheduler scheduler = OpenSkylines.Simulation.Disasters.DisasterSession.Scheduler;
            if (scheduler == null) return;
            var coming = new List<Disaster>();
            foreach (Disaster d in scheduler.Active)
            {
                if (d.KindId == DisasterIds.RiverFlood && !d.Warned) coming.Add(d);
            }

            foreach (Disaster d in coming) scheduler.Warn(d, nowMs);
        }

        static string Hours(double hours) => Core.Setup.DisplayUnits.Number(Math.Max(1, Math.Round(hours)), "#,0");

        static void Notify(long nowMs, List<RiverFloodEvent> events)
        {
            foreach (RiverFloodEvent e in events)
            {
                var where = new float3(e.X, 0f, e.Z);
                switch (e.Kind)
                {
                    case RiverFloodEventKind.Surge:
                        NotificationFeed.Post(nowMs, NotificationArea.Utilities, Importance.Warning, Translations.T("Flood coming down the river"),
                            Translations.T("Heavy rain upstream is sending a flood down the river: it reaches the map's edge and peaks in about {0} hours.", Hours(e.LeadHours)),
                            where);
                        break;
                    case RiverFloodEventKind.Warning:
                        WarnDisasters(nowMs);
                        if (s_WarnedThisFlood || s_FloodedThisFlood) break;
                        s_WarnedThisFlood = true;
                        NotificationFeed.Post(nowMs, NotificationArea.Utilities, Importance.Warning, Translations.T("Flood warning"),
                            Translations.T("The river is rising and is expected to burst its banks in about {0} hours. Keep away from the riverside; roads under water will close.",
                                Hours(e.LeadHours)), where, alert: AlertKind.DisasterWarning);
                        break;
                    case RiverFloodEventKind.Flooding:
                        WarnDisasters(nowMs);
                        if (s_FloodedThisFlood) break;
                        s_FloodedThisFlood = true;
                        NotificationFeed.Post(nowMs, NotificationArea.Utilities, Importance.Critical, Translations.T("River flood"),
                            Translations.T("The river has burst its banks and is flooding the plain, {0} above them. Roads under water are closed; buildings in the water are damaged.",
                                Core.Setup.DisplayUnits.Height(e.RiseM)), where,
                            alert: s_WarnedThisFlood ? AlertKind.None : AlertKind.DisasterWarning);
                        break;
                    case RiverFloodEventKind.Over:
                        s_WarnedThisFlood = s_FloodedThisFlood = false;
                        NotificationFeed.Post(nowMs, NotificationArea.Utilities, Importance.Info, Translations.T("The river flood is over"),
                            e.Count > 0
                                ? Translations.T("The rivers are back within their banks. {0} stretches went over them, the water at most {1} above them.",
                                    Core.Setup.DisplayUnits.Count(e.Count), Core.Setup.DisplayUnits.Height(e.RiseM))
                                : Translations.T("The rivers stayed within their banks; the warning is lifted."),
                            where);
                        break;
                    case RiverFloodEventKind.GatesClosed:
                        NotificationFeed.Post(nowMs, NotificationArea.Utilities, Importance.Info, Translations.T("Flood gates closed"),
                            Translations.T("{0} flood gates in the flood walls and levees were closed against the coming flood.", Core.Setup.DisplayUnits.Count(e.Count)),
                            where);
                        break;
                    case RiverFloodEventKind.GatesOpened:
                        NotificationFeed.Post(nowMs, NotificationArea.Utilities, Importance.Info, Translations.T("Flood gates opened"),
                            Translations.T("The flood is over: {0} flood gates were opened again.", Core.Setup.DisplayUnits.Count(e.Count)));
                        break;
                }
            }
        }

        /// <summary>The floods in words, for the console: the flood now, then each stretch warned of or over its banks.</summary>
        public static string Describe()
        {
            RiverFloods floods = Current;
            RiverFlow flow = RiverFlowSession.Current;
            if (floods == null) return Translations.T("No map is open.");
            if (flow == null) return Translations.T("This map has no rivers.");
            floods.Attach(flow);
            string text = floods.Active
                ? Translations.T("A river flood: {0} stretches over their banks now, {1} in this flood, the water at most {2} above them.",
                    Core.Setup.DisplayUnits.Count(floods.Flooding), Core.Setup.DisplayUnits.Count(floods.ReachesFlooded), Core.Setup.DisplayUnits.Height(floods.PeakRiseM))
                : Translations.T("The rivers are within their banks.");
            text += " " + (floods.CloseGates
                ? Translations.T("Flood gates close on a warning.")
                : Translations.T("Flood gates are left as they are on a warning."));
            foreach (RiverFloodReach r in floods.Reaches)
            {
                if (r.Stage == RiverFloodStage.Normal) continue;
                RiverReach reach = flow.Reach(r.Reach);
                text += "\n" + (r.Stage == RiverFloodStage.Flooding
                    ? Translations.T("Stretch {0}: {1} m³/s, bankfull {2} m³/s; {3} above the banks.", r.Reach.ToString(Translations.Culture),
                        Core.Setup.DisplayUnits.Number(reach.FlowM3s, "#,0.#"), Core.Setup.DisplayUnits.Number(r.BankfullM3s, "#,0.#"), Core.Setup.DisplayUnits.Height(r.RiseM))
                    : Translations.T("Stretch {0}: {1} m³/s, bankfull {2} m³/s; flood warning.", r.Reach.ToString(Translations.Culture),
                        Core.Setup.DisplayUnits.Number(reach.FlowM3s, "#,0.#"), Core.Setup.DisplayUnits.Number(r.BankfullM3s, "#,0.#")));
            }

            foreach (RiverFloodSurge s in floods.Surges)
            {
                text += "\n" + Translations.T("A flood from upstream into stretch {0}: {1} m³/s more at its peak.", s.Reach.ToString(Translations.Culture),
                    Core.Setup.DisplayUnits.Number(s.PeakM3s, "#,0"));
            }

            return text;
        }

        // ------------------------------------------------------------------ saving

        public static void Write(BinaryWriter w)
        {
            RiverFloods floods = Current ?? new RiverFloods();
            floods.Write(w);
            w.Write(s_WarnedThisFlood);
            w.Write(s_FloodedThisFlood);
        }

        public static void Read(BinaryReader r)
        {
            Reset();
            RiverFloods floods = Current ?? new RiverFloods();
            floods.Read(r);
            s_WarnedThisFlood = r.ReadBoolean();
            s_FloodedThisFlood = r.ReadBoolean();
        }

        /// <summary>No floods (a save without them): flood bodies of ours left in the water would be orphans, but a save without the section has none.</summary>
        public static void Reset()
        {
            s_Floods = null;
            s_Map = null;
            s_NowMs = long.MinValue;
            s_WarnedThisFlood = s_FloodedThisFlood = false;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Reset();
    }

    /// <summary>
    /// River floods (issue #344, <see cref="RiverFloodSession"/>,
    /// <see cref="RiverFloods.Write"/>): each stretch's flood state and
    /// stations, the flood now, the floods coming from upstream and the gates
    /// closed for it. The flood bodies are in <c>core.play-water</c>. After
    /// the rivers and the dams. A save without it has no floods.
    /// </summary>
    [SaveSection]
    public sealed class RiverFloodSaveSection : SaveSection
    {
        public override string Id => "utilities.river-floods";
        public override int Version => 1;

        /// <summary>After the rivers (157), the dams (158) and their safety (159).</summary>
        public override int Order => 160;

        public override void Write(SaveWriter w) => RiverFloodSession.Write(w.Out);

        public override void Read(SaveReader r) => RiverFloodSession.Read(r.In);

        public override void ReadMissing(SaveReader r) => RiverFloodSession.Reset();
    }

    /// <summary>
    /// The river flood as a disaster (issue #344 through the scheduler,
    /// #342): a flood coming down from beyond the map after heavy rain on the
    /// land upstream (<see cref="RiverFloodSession.Trigger"/>), at the
    /// stretch nearest its place, the 1 in 10 year flood at the least
    /// severity to the 1 in 1 000 at the worst. The river gauges upstream see
    /// it coming: the city is warned at once, and the warning phase lasts
    /// while the water rises to its peak; it strikes while it passes and
    /// the plain drains. Rivers also flood from the rain on the map itself,
    /// without the scheduler (<see cref="RiverFloods"/>). Its intensity is the
    /// flood depth raster (2 m of water or more: 1); its toll the flood
    /// damage charged meanwhile (#241).
    /// </summary>
    public sealed class RiverFloodDisaster : DisasterKind
    {
        public override string Id => DisasterIds.RiverFlood;

        public override string Name => Translations.Mark("River flood");

        public override DisasterHazard Hazards => DisasterHazard.Water;

        /// <summary>A flood from beyond the map worth calling a disaster: about once in ten years where there is a river.</summary>
        public override double YearlyRate => 0.1;

        public override IReadOnlyList<string> Needs => new[] { DisasterFeatures.River };

        /// <summary>The rarity of the flood for a severity: 10 years at 0, 100 at 0.5, 1 000 at 1.</summary>
        public static int ReturnYears(double severity) => (int)Math.Round(10 * Math.Pow(100, Unit01(severity)));

        /// <summary>How long the flood from upstream lasts, hours: one to three days.</summary>
        public static double Hours(double severity) => 24 + 48 * Unit01(severity);

        /// <summary>The water rises to its peak: 40 % of the flood.</summary>
        public override long LeadTimeMs(double severity) => (long)(0.4 * Hours(severity) * DisasterTime.Hour);

        /// <summary>The peak passes, the river goes down and the plain drains (two days more).</summary>
        public override long ImpactMs(double severity) => (long)((0.6 * Hours(severity) + 48) * DisasterTime.Hour);

        public override long AftermathMs(double severity) => 7 * DisasterTime.Day;

        public override float RadiusM(double severity) => (float)(1_000 + 4_000 * Unit01(severity));

        public override bool PostsOwnNotices => true;

        /// <summary>The people in deep or fast flood water are drawn from the households (issue #580, <c>FloodPeopleSystem</c>).</summary>
        public override bool CountsOwnCasualties => true;

        /// <summary>The flood's depth where it stands, a metre of water half, two metres or more all.</summary>
        public override float IntensityAt(Disaster d, float x, float z, long nowMs)
        {
            if (d == null || d.Phase == DisasterPhase.Over) return 0f;
            return math.saturate(FloodDepthSession.DepthAt(x, z) / 2f);
        }

        sealed class Data
        {
            public int Reach = -1;
            public long SeenCents;
            public int SeenBuildings;
        }

        public override void OnScheduled(Disaster d, DisasterContext ctx)
        {
            RiverFloodSurge surge = RiverFloodSession.Trigger(d.Place.X, d.Place.Z, ReturnYears(d.Severity), Hours(d.Severity), ctx.NowMs);
            var data = new Data { Reach = surge?.Reach ?? -1, SeenCents = FloodDamageSession.Total.TotalCents, SeenBuildings = FloodDamageSession.Total.Buildings };
            d.Data = data;

            // Where the flood comes in.
            RiverFlow flow = RiverFlowSession.Current;
            if (surge != null && flow != null && surge.Reach < flow.Count)
            {
                RiverReach reach = flow.Reach(surge.Reach);
                d.Place.X = reach.StartX;
                d.Place.Z = reach.StartZ;
                d.Place.TargetId = surge.Reach;
            }
        }

        /// <summary>What the flood damage charged since the last step is this flood's toll.</summary>
        public override void OnStep(Disaster d, DisasterContext ctx)
        {
            if (!(d.Data is Data data)) d.Data = data = new Data { SeenCents = FloodDamageSession.Total.TotalCents, SeenBuildings = FloodDamageSession.Total.Buildings };
            long cents = FloodDamageSession.Total.TotalCents;
            int buildings = FloodDamageSession.Total.Buildings;
            var toll = new DisasterToll { CostCents = Math.Max(0, cents - data.SeenCents), Damaged = Math.Max(0, buildings - data.SeenBuildings) };
            data.SeenCents = cents;
            data.SeenBuildings = buildings;
            ctx.Scheduler.Report(d, toll, ctx.NowMs);
        }

        public override void WriteData(Disaster d, BinaryWriter w)
        {
            var data = d.Data as Data ?? new Data();
            w.Write(data.Reach);
            w.Write(data.SeenCents);
            w.Write(data.SeenBuildings);
        }

        public override void ReadData(Disaster d, BinaryReader r, int length)
        {
            d.Data = new Data { Reach = r.ReadInt32(), SeenCents = r.ReadInt64(), SeenBuildings = r.ReadInt32() };
        }

        static double Unit01(double v) => v < 0 ? 0 : v > 1 ? 1 : double.IsNaN(v) ? 0 : v;
    }
}
