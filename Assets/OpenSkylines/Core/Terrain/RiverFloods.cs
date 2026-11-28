using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Terrain
{
    /// <summary>Where a stretch of river stands in a flood (issue #344); kept in saves, so values never change.</summary>
    public enum RiverFloodStage : byte
    {
        /// <summary>Within its banks.</summary>
        Normal = 0,

        /// <summary>Expected to go over its banks soon: a flood warning stands.</summary>
        Warning = 1,

        /// <summary>Over its banks: flood water stands on the plain beside it.</summary>
        Flooding = 2,
    }

    /// <summary>One place along a stretch a river flood raises (issue #344): a <see cref="WaterBodyKind.Flood"/> body there while the river is over its banks.</summary>
    public sealed class RiverFloodStation
    {
        /// <summary>World X/Z and the level-0 sample.</summary>
        public float X, Z;
        public int I, J;

        /// <summary>Metres along its stretch from the upper end.</summary>
        public float Along;

        /// <summary>The river's own surface there (its banks' level), metres.</summary>
        public float BaseLevel;

        /// <summary>Half the side of its flood body's extent, samples.</summary>
        public int Radius;

        /// <summary>Its flood body in the play-time water, 0 while there is none.</summary>
        public int BodyId;
    }

    /// <summary>A stretch of river as the flood model keeps it (issue #344): the flow its channel is shaped by, and its flood now.</summary>
    public sealed class RiverFloodReach
    {
        /// <summary>The stretch (<see cref="RiverFlow.Reach"/>).</summary>
        public int Reach { get; internal set; }

        public RiverFloodStage Stage { get; internal set; }

        /// <summary>The long-run mean flow, m³/s: what the channel is shaped by (an average over <see cref="RiverFloodDesign.MeanYears"/>, starting from the stand-in climate).</summary>
        public double MeanM3s { get; internal set; }

        /// <summary>The land that drains to it, m², the part beyond the map's edge included (as much as its river's mean flow needs).</summary>
        public double CatchmentM2 { get; internal set; }

        /// <summary>The most the channel holds before the water goes over its banks, m³/s (the 2-year flood).</summary>
        public double BankfullM3s { get; internal set; }

        /// <summary>How deep the channel is at that flow, metres.</summary>
        public float BankfullDepthM { get; internal set; }

        /// <summary>The flow at the last look, m³/s (NaN before the first).</summary>
        public double FlowM3s { get; internal set; } = double.NaN;

        /// <summary>How far the water stands above the banks now, metres (0 within them).</summary>
        public float RiseM { get; internal set; }

        /// <summary>The highest it stood above the banks in this flood, metres.</summary>
        public float PeakRiseM { get; internal set; }

        /// <summary>When the warning was given, the hours it expected before the water went over the banks.</summary>
        public double LeadHours { get; internal set; }

        /// <summary>When it went over its banks (long.MinValue: not in flood).</summary>
        public long FloodSinceMs { get; internal set; } = long.MinValue;

        /// <summary>Where it floods: laid out the first time it goes over its banks, kept after.</summary>
        public readonly List<RiverFloodStation> Stations = new List<RiverFloodStation>();
    }

    /// <summary>
    /// A flood coming down from beyond the map (issue #344): heavy rain on
    /// the land upstream, sent into a stretch as extra water, rising to
    /// <see cref="PeakM3s"/> over <see cref="RiseS"/> and falling over <see cref="RecedeS"/>.
    /// </summary>
    public sealed class RiverFloodSurge
    {
        public int Reach;
        public long StartMs;
        public double PeakM3s, RiseS, RecedeS;

        /// <summary>The extra water at a time, m³/s (0 before and after).</summary>
        public double FlowAt(long nowMs)
        {
            double t = (nowMs - StartMs) / 1000d;
            if (t <= 0 || t >= RiseS + RecedeS) return 0;
            return t < RiseS ? PeakM3s * t / RiseS : PeakM3s * (1 - (t - RiseS) / RecedeS);
        }

        public bool Over(long nowMs) => (nowMs - StartMs) / 1000d >= RiseS + RecedeS;
    }

    /// <summary>What happened in a river flood at a step (issue #344), for notices.</summary>
    public enum RiverFloodEventKind : byte
    {
        /// <summary>A stretch is expected to go over its banks (<see cref="RiverFloodEvent.LeadHours"/>).</summary>
        Warning = 1,

        /// <summary>A stretch went over its banks.</summary>
        Flooding = 2,

        /// <summary>A stretch is back within its banks.</summary>
        Receded = 3,

        /// <summary>Every stretch is back within its banks and no warning stands: the flood is over (<see cref="RiverFloodEvent.Count"/> stretches flooded, the highest rise).</summary>
        Over = 4,

        /// <summary>The flood gates of the flood walls and levees were closed on the warning (<see cref="RiverFloodEvent.Count"/> gates).</summary>
        GatesClosed = 5,

        /// <summary>The gates closed for the flood were opened again.</summary>
        GatesOpened = 6,

        /// <summary>A flood was set coming down from beyond the map (<see cref="RiverFloods.Trigger"/>).</summary>
        Surge = 7,
    }

    public struct RiverFloodEvent
    {
        public RiverFloodEventKind Kind;
        public int Reach;
        public float X, Z;

        /// <summary>The water above the banks (or the highest it stood, at the end), metres.</summary>
        public float RiseM;

        /// <summary>Hours before the water goes over the banks, as forecast at a warning.</summary>
        public double LeadHours;

        public double FlowM3s, BankfullM3s;
        public int Count;
    }

    /// <summary>
    /// The numbers of the river flood model (issue #344). A channel holds
    /// about its 2-year flood (the bankfull flow: Leopold, Wolman and Miller,
    /// 1964), worked out as a dam's design flood is (<see cref="DamFloodDesign"/>)
    /// from the stretch's mean flow and its land; above it the water rises as
    /// a wide channel's does by Manning's formula (depth as flow^0.6), from
    /// the channel's depth at bankfull (Leopold and Maddock's hydraulic
    /// geometry: 0.27 Q^0.3 metres).
    /// </summary>
    public static class RiverFloodDesign
    {
        /// <summary>The flood a channel holds, a once in so many years.</summary>
        public const int BankfullYears = 2;

        /// <summary>Depth grows as flow to this power over the banks.</summary>
        public const double StageExponent = 0.6;

        /// <summary>Water less than this far above the banks floods nothing, metres.</summary>
        public const float MinRiseM = 0.05f;

        /// <summary>The highest a river rises above its banks, metres.</summary>
        public const float MaxRiseM = 8f;

        /// <summary>A warning is given when the flow rises past this share of bankfull, or what comes in from above will pass it.</summary>
        public const double WarnShare = 0.8;

        /// <summary>A warning stands while the flow stays above this share of bankfull.</summary>
        public const double KeepWarningShare = 0.7;

        /// <summary>A station every this many metres along a stretch.</summary>
        public const float StationSpacingM = 400f;

        /// <summary>How far each station's flood reaches from the river, metres: thirty times its width, within these.</summary>
        public const float MinRadiusM = 400f, MaxRadiusM = 1500f;

        /// <summary>The channel is shaped by the mean flow of about this many years.</summary>
        public const double MeanYears = 5;

        const double YearSeconds = 365.25 * 86_400d;

        /// <summary>The bankfull flow for a mean flow (m³/s) and the land that drains to it (m²), m³/s.</summary>
        public static double BankfullM3s(double meanM3s, double catchmentM2) =>
            Math.Max(0.05, DamFloodDesign.PeakM3s(meanM3s, catchmentM2, BankfullYears));

        /// <summary>The channel's depth at bankfull, metres.</summary>
        public static float BankfullDepthM(double bankfullM3s) =>
            (float)Math.Max(0.3, Math.Min(6, 0.27 * Math.Pow(Math.Max(0, bankfullM3s), 0.3)));

        /// <summary>The highest the water can rise above the banks of a channel this deep, metres.</summary>
        public static float MaxRise(float bankfullDepthM) => Math.Min(MaxRiseM, Math.Max(1f, 4f * bankfullDepthM));

        /// <summary>How far the water stands above the banks at a flow, metres: 0 within them.</summary>
        public static float RiseM(double flowM3s, double bankfullM3s, float bankfullDepthM)
        {
            if (!(bankfullM3s > 0) || !(flowM3s > bankfullM3s)) return 0f;
            double rise = bankfullDepthM * (Math.Pow(flowM3s / bankfullM3s, StageExponent) - 1);
            return (float)Math.Min(MaxRise(bankfullDepthM), rise);
        }

        /// <summary>How far a station's flood reaches from a river this wide, metres.</summary>
        public static float RadiusM(float widthM) => Math.Max(MinRadiusM, Math.Min(MaxRadiusM, 30f * widthM));

        /// <summary>The land a river with this mean flow drains, m², at the stand-in climate's runoff (<see cref="RiverFlow.WarmStartRunoffMmPerYear"/>).</summary>
        public static double CatchmentForMean(double meanM3s) =>
            Math.Max(0, meanM3s) * YearSeconds / (RiverFlow.WarmStartRunoffMmPerYear / 1000d);

        /// <summary>The mean flow the stand-in climate gives this much land, m³/s.</summary>
        public static double MeanForCatchment(double catchmentM2) =>
            Math.Max(0, catchmentM2) * (RiverFlow.WarmStartRunoffMmPerYear / 1000d) / YearSeconds;
    }

    /// <summary>
    /// River floods (issue #344): rivers going over their banks after heavy
    /// rain or a flood coming down from upstream, and flooding the plain.
    ///
    /// Each time the rivers move on (<see cref="RiverFlow.Step"/>), every
    /// stretch's flow is set against its bankfull flow
    /// (<see cref="RiverFloodDesign"/>). Above it the stretch floods: the
    /// first time, stations are laid out along it every
    /// <see cref="RiverFloodDesign.StationSpacingM"/>, and each becomes a
    /// <see cref="WaterBodyKind.Flood"/> body in the play-time water at the
    /// river's surface plus the rise, over the ground connected to the river
    /// below that level. So flood walls and levees hold it below their
    /// crests (and are overtopped and breached, <see cref="Waterworks.Step"/>),
    /// the flood depth raster (<see cref="Layers.FloodDepth"/>) has it, and
    /// flood damage and traffic read it as any flood. Back within its banks,
    /// the bodies go.
    ///
    /// Warning: a stretch whose flow passes <see cref="RiverFloodDesign.WarnShare"/>
    /// of bankfull and rising, whose inflow from above will pass bankfull,
    /// or below a stretch in flood, gets a warning with the hours expected
    /// before it goes over (the rise extrapolated, or the travel time from
    /// above). Response: on the first warning of a flood the gates of every
    /// flood wall and levee are closed (<see cref="CloseGates"/>, on by
    /// default), and opened again when it is over.
    ///
    /// A flood from beyond the map (<see cref="Trigger"/>, for scenarios and
    /// the disasters) is extra water sent into a stretch, which the rivers
    /// carry down (<see cref="AddExchanges"/>).
    ///
    /// Deterministic (stretches upstream first, stations in a fixed order,
    /// no time or random input) and saved (<see cref="Write"/>); the flood
    /// bodies themselves are in <c>core.play-water</c>.
    /// </summary>
    public sealed class RiverFloods
    {
        const byte FormatVersion = 1;

        RiverFloodReach[] m_Reaches = Array.Empty<RiverFloodReach>();
        uint m_Signature;
        bool m_Attached;
        uint m_FlowRevision;
        bool m_Looked;
        long m_LastMs = long.MinValue;

        readonly List<RiverFloodSurge> m_Surges = new List<RiverFloodSurge>();
        readonly List<RiverFloodEvent> m_Events = new List<RiverFloodEvent>();
        readonly List<int> m_Orphans = new List<int>();
        readonly List<(int wall, float along)> m_ClosedGates = new List<(int wall, float along)>();

        // A save read before the rivers were worked out: taken up at the next attach.
        uint m_LoadedSignature;
        RiverFloodReach[] m_Loaded;

        /// <summary>Close the gates of every flood wall and levee on a flood warning, and open them when it is over (the city's flood response).</summary>
        public bool CloseGates = true;

        /// <summary>A flood stands or is warned of: from the first warning until every stretch is back to normal.</summary>
        public bool Active { get; private set; }

        /// <summary>When the flood now (or the last) began, calendar ms.</summary>
        public long StartMs { get; private set; } = long.MinValue;

        /// <summary>Stretches that went over their banks in the flood now (or the last).</summary>
        public int ReachesFlooded { get; private set; }

        /// <summary>The highest the water stood above the banks in it, metres; and where that was.</summary>
        public float PeakRiseM { get; private set; }
        public float PeakX { get; private set; }
        public float PeakZ { get; private set; }

        /// <summary>Goes up when a stretch goes over its banks or back, or a flood begins or ends.</summary>
        public uint Revision { get; private set; }

        public IReadOnlyList<RiverFloodReach> Reaches => m_Reaches;

        public IReadOnlyList<RiverFloodSurge> Surges => m_Surges;

        /// <summary>The gates closed for the flood now, by wall and place along it.</summary>
        public IReadOnlyList<(int wall, float along)> ClosedGates => m_ClosedGates;

        /// <summary>What happened since <see cref="TakeEvents"/> was last called.</summary>
        public IReadOnlyList<RiverFloodEvent> Events => m_Events;

        public RiverFloodReach Of(int reach) => reach >= 0 && reach < m_Reaches.Length ? m_Reaches[reach] : null;

        /// <summary>Stretches in flood now.</summary>
        public int Flooding
        {
            get
            {
                int n = 0;
                foreach (RiverFloodReach r in m_Reaches)
                {
                    if (r.Stage == RiverFloodStage.Flooding) n++;
                }

                return n;
            }
        }

        public List<RiverFloodEvent> TakeEvents()
        {
            var list = new List<RiverFloodEvent>(m_Events);
            m_Events.Clear();
            return list;
        }

        // ------------------------------------------------------------------ the network

        /// <summary>
        /// Takes up a river network: one state per stretch, with its land
        /// (beyond the map's edge too) and a stand-in mean flow. Kept while the
        /// network is the same (<see cref="RiverFlow.Signature"/>); a save read
        /// for it is taken up here.
        /// </summary>
        public void Attach(RiverFlow flow)
        {
            if (flow == null) return;
            if (m_Attached && flow.Signature == m_Signature && m_Reaches.Length == flow.Count) return;

            // Bodies of a network that is gone go at the next step.
            foreach (RiverFloodReach old in m_Reaches) CollectBodies(old, m_Orphans);
            m_Signature = flow.Signature;
            m_Attached = true;
            m_Looked = false;

            int n = flow.Count;
            var edgeUp = new double[n];
            var landUp = new double[n];
            foreach (int r in flow.UpstreamFirst)
            {
                RiverReach reach = flow.Reach(r);
                edgeUp[r] += reach.EdgeMeanM3s;
                landUp[r] += reach.CatchmentM2;
                if (reach.Down >= 0)
                {
                    edgeUp[reach.Down] += edgeUp[r];
                    landUp[reach.Down] += landUp[r];
                }
            }

            bool loaded = m_Loaded != null && m_LoadedSignature == flow.Signature && m_Loaded.Length == n;
            if (m_Loaded != null && !loaded)
            {
                foreach (RiverFloodReach old in m_Loaded) CollectBodies(old, m_Orphans);
            }

            m_Reaches = new RiverFloodReach[n];
            for (int r = 0; r < n; r++)
            {
                RiverFloodReach s = loaded ? m_Loaded[r] : new RiverFloodReach();
                s.Reach = r;
                s.CatchmentM2 = landUp[r] + RiverFloodDesign.CatchmentForMean(edgeUp[r]);
                if (!loaded || !(s.MeanM3s > 0)) s.MeanM3s = Math.Max(1e-4, RiverFloodDesign.MeanForCatchment(landUp[r]) + edgeUp[r]);
                Shape(s);
                m_Reaches[r] = s;
            }

            m_Loaded = null;
            Revision++;
        }

        static void Shape(RiverFloodReach s)
        {
            s.BankfullM3s = RiverFloodDesign.BankfullM3s(s.MeanM3s, s.CatchmentM2);
            s.BankfullDepthM = RiverFloodDesign.BankfullDepthM(s.BankfullM3s);
        }

        static void CollectBodies(RiverFloodReach s, List<int> into)
        {
            if (s == null) return;
            foreach (RiverFloodStation st in s.Stations)
            {
                if (st.BodyId > 0) into.Add(st.BodyId);
                st.BodyId = 0;
            }
        }

        // ------------------------------------------------------------------ floods from upstream

        /// <summary>
        /// Sends a flood down from beyond the map (heavy rain upstream): extra
        /// water into stretch <paramref name="reach"/> (-1: the head of the
        /// river that brings the most water onto the map) whose peak, on top of
        /// its mean, makes the flood of <paramref name="years"/> there, rising
        /// over 40 % of <paramref name="hours"/> and falling over the rest.
        /// Null without rivers.
        /// </summary>
        public RiverFloodSurge Trigger(RiverFlow flow, int reach, int years, double hours, long nowMs)
        {
            if (flow == null || flow.Count == 0) return null;
            Attach(flow);
            if (reach < 0 || reach >= flow.Count) reach = SurgeReach(flow);
            RiverFloodReach s = m_Reaches[reach];
            double peak = DamFloodDesign.PeakM3s(s.MeanM3s, s.CatchmentM2, Math.Max(2, years));
            double seconds = Math.Max(3_600d, hours * 3_600d);
            var surge = new RiverFloodSurge
            {
                Reach = reach, StartMs = nowMs, PeakM3s = Math.Max(0, peak - s.MeanM3s), RiseS = 0.4 * seconds, RecedeS = 0.6 * seconds,
            };
            m_Surges.Add(surge);
            RiverReach at = flow.Reach(reach);
            m_Events.Add(new RiverFloodEvent
            {
                Kind = RiverFloodEventKind.Surge, Reach = reach, X = at.StartX, Z = at.StartZ, FlowM3s = surge.PeakM3s, BankfullM3s = s.BankfullM3s,
                LeadHours = surge.RiseS / 3_600d + TravelHours(at),
            });
            return surge;
        }

        /// <summary>Where a flood from beyond the map comes in: the stretch bringing the most water across the edge; else the head of the largest river.</summary>
        public static int SurgeReach(RiverFlow flow)
        {
            var fed = new bool[flow.Count];
            foreach (RiverReach r in flow.Reaches)
            {
                if (r.Down >= 0) fed[r.Down] = true;
            }

            int best = -1;
            double bestEdge = 0, bestLand = -1;
            foreach (RiverReach r in flow.Reaches)
            {
                if (r.EdgeMeanM3s > bestEdge)
                {
                    bestEdge = r.EdgeMeanM3s;
                    best = r.Index;
                }
            }

            if (best >= 0) return best;

            // No river comes from beyond: the head (no stretch above it) that the most land drains through.
            foreach (RiverReach r in flow.Reaches)
            {
                if (fed[r.Index]) continue;
                double land = 0;
                for (int down = r.Index, guard = 0; down >= 0 && guard <= flow.Count; down = flow.Reach(down).Down, guard++) land = flow.Reach(down).UpstreamM2;
                if (land > bestLand)
                {
                    bestLand = land;
                    best = r.Index;
                }
            }

            return Math.Max(0, best);
        }

        /// <summary>Adds the water of the floods from upstream now to the rivers' exchanges for their next step.</summary>
        public void AddExchanges(List<RiverExchange> into, long nowMs)
        {
            if (into == null) return;
            foreach (RiverFloodSurge s in m_Surges)
            {
                double q = s.FlowAt(nowMs);
                if (q > 0) into.Add(new RiverExchange(s.Reach, q));
            }
        }

        static double TravelHours(RiverReach reach) => reach.LengthM / RiverFlow.ChannelSpeed / 3_600d;

        // ------------------------------------------------------------------ stepping

        /// <summary>
        /// Looks at the rivers once they have moved on (nothing to do until
        /// they do): each stretch's flow against its bankfull, warnings, the
        /// flood bodies raised, moved and taken away; then the flood response
        /// (the gates of <paramref name="works"/>). <paramref name="surfaceAt"/>
        /// is the map's own water surface at a point (NaN where dry),
        /// <paramref name="ground"/> the ground at a level-0 sample of
        /// <paramref name="water"/>.
        /// </summary>
        public void Step(RiverFlow flow, long nowMs, PlayWater water, Func<float, float, float> surfaceAt, Func<int, int, float> ground,
            Waterworks works = null)
        {
            m_Surges.RemoveAll(s => s.Over(nowMs));
            if (flow != null) Attach(flow);
            if (water != null && m_Orphans.Count > 0)
            {
                water.RemoveMany(m_Orphans);
                m_Orphans.Clear();
            }

            if (flow == null || water == null) return;
            if (m_Looked && flow.Revision == m_FlowRevision) return;

            double hours = m_LastMs == long.MinValue ? 0 : Math.Max(0, (nowMs - m_LastMs) / 3_600_000d);
            m_Looked = true;
            m_FlowRevision = flow.Revision;
            m_LastMs = nowMs;
            double keep = hours > 0 ? Math.Exp(-hours / (RiverFloodDesign.MeanYears * 8766d)) : 1;

            var fromAbove = new bool[m_Reaches.Length];
            var goneBodies = new List<int>();
            bool changed = false;
            foreach (int r in flow.UpstreamFirst)
            {
                RiverReach reach = flow.Reach(r);
                RiverFloodReach s = m_Reaches[r];
                double q = reach.FlowM3s;
                double last = s.FlowM3s;
                s.MeanM3s = Math.Max(1e-4, s.MeanM3s * keep + q * (1 - keep));
                Shape(s);

                float rise = RiverFloodDesign.RiseM(q, s.BankfullM3s, s.BankfullDepthM);
                bool flooding = rise >= RiverFloodDesign.MinRiseM;
                double rate = !double.IsNaN(last) && hours > 0 ? (q - last) / hours : 0;
                bool coming = Math.Max(q, reach.InflowM3s) >= s.BankfullM3s || fromAbove[r];
                bool warn = coming || (rate > 0 && q >= RiverFloodDesign.WarnShare * s.BankfullM3s)
                                   || (s.Stage != RiverFloodStage.Normal && q >= RiverFloodDesign.KeepWarningShare * s.BankfullM3s);

                if ((flooding || warn) && !Active) Begin(nowMs);
                if (flooding)
                {
                    if (s.Stage != RiverFloodStage.Flooding)
                    {
                        s.Stage = RiverFloodStage.Flooding;
                        s.FloodSinceMs = nowMs;
                        s.PeakRiseM = 0f;
                        ReachesFlooded++;
                        changed = true;
                        if (s.Stations.Count == 0) LayOut(s, reach, water, surfaceAt, ground);
                        m_Events.Add(Event(RiverFloodEventKind.Flooding, s, reach, rise));
                    }

                    s.RiseM = rise;
                    s.PeakRiseM = Math.Max(s.PeakRiseM, rise);
                    Raise(s, reach, water, rise);
                    if (rise > PeakRiseM)
                    {
                        PeakRiseM = rise;
                        PeakX = s.Stations.Count > 0 ? s.Stations[0].X : reach.StartX;
                        PeakZ = s.Stations.Count > 0 ? s.Stations[0].Z : reach.StartZ;
                    }
                }
                else if (s.Stage == RiverFloodStage.Flooding)
                {
                    CollectBodies(s, goneBodies);
                    s.Stage = warn ? RiverFloodStage.Warning : RiverFloodStage.Normal;
                    s.RiseM = 0f;
                    s.FloodSinceMs = long.MinValue;
                    changed = true;
                    m_Events.Add(Event(RiverFloodEventKind.Receded, s, reach, s.PeakRiseM));
                }
                else if (warn && s.Stage == RiverFloodStage.Normal)
                {
                    s.Stage = RiverFloodStage.Warning;

                    // What comes in from above reaches the lower end in the travel time; a rising river passes bankfull at the rate it rises.
                    double lead = coming ? TravelHours(reach) : double.MaxValue;
                    if (rate > 0) lead = Math.Min(lead, Math.Max(0, (s.BankfullM3s - q) / rate));
                    s.LeadHours = lead == double.MaxValue ? TravelHours(reach) : lead;
                    changed = true;
                    m_Events.Add(Event(RiverFloodEventKind.Warning, s, reach, 0f));
                }
                else if (!warn && s.Stage == RiverFloodStage.Warning)
                {
                    s.Stage = RiverFloodStage.Normal;
                    changed = true;
                }

                s.FlowM3s = q;
                if (s.Stage == RiverFloodStage.Flooding && reach.Down >= 0) fromAbove[reach.Down] = true;
            }

            if (goneBodies.Count > 0) water.RemoveMany(goneBodies);

            bool any = false;
            foreach (RiverFloodReach s in m_Reaches)
            {
                if (s.Stage != RiverFloodStage.Normal) any = true;
            }

            if (any && m_Beginning)
            {
                // The response to a new flood: every flood gate shut.
                m_Beginning = false;
                changed = true;
                if (CloseGates && works != null) CloseAllGates(works, water);
            }
            else if (!any && Active)
            {
                Active = false;
                changed = true;
                m_Events.Add(new RiverFloodEvent { Kind = RiverFloodEventKind.Over, X = PeakX, Z = PeakZ, RiseM = PeakRiseM, Count = ReachesFlooded });
                if (works != null) OpenClosedGates(works, water);
            }

            if (changed) Revision++;
        }

        bool m_Beginning;

        /// <summary>A new flood: its tally starts afresh.</summary>
        void Begin(long nowMs)
        {
            Active = true;
            m_Beginning = true;
            StartMs = nowMs;
            ReachesFlooded = 0;
            PeakRiseM = 0f;
        }

        RiverFloodEvent Event(RiverFloodEventKind kind, RiverFloodReach s, RiverReach reach, float rise)
        {
            RiverFloodStation first = s.Stations.Count > 0 ? s.Stations[s.Stations.Count / 2] : null;
            return new RiverFloodEvent
            {
                Kind = kind, Reach = s.Reach, X = first?.X ?? (reach.StartX + reach.EndX) * 0.5f, Z = first?.Z ?? (reach.StartZ + reach.EndZ) * 0.5f,
                RiseM = rise, LeadHours = s.LeadHours, FlowM3s = reach.FlowM3s, BankfullM3s = s.BankfullM3s,
            };
        }

        /// <summary>Stations along a stretch every <see cref="RiverFloodDesign.StationSpacingM"/>, each at the river's surface there.</summary>
        static void LayOut(RiverFloodReach s, RiverReach reach, PlayWater water, Func<float, float, float> surfaceAt, Func<int, int, float> ground)
        {
            int radius = Math.Max(2, Math.Min(1000, (int)Math.Ceiling(RiverFloodDesign.RadiusM(reach.Width) / water.CellSize)));
            float spacing = RiverFloodDesign.StationSpacingM;
            float along = 0f, next = 0f;
            float[] xs = reach.Xs, zs = reach.Zs;
            void Put(float x, float z, float at)
            {
                int i = water.CellX(x), j = water.CellZ(z);
                float surface = surfaceAt != null ? surfaceAt(x, z) : float.NaN;
                if (float.IsNaN(surface)) surface = ground(i, j);
                s.Stations.Add(new RiverFloodStation { X = x, Z = z, I = i, J = j, Along = at, BaseLevel = surface, Radius = radius });
            }

            for (int p = 0; p + 1 < xs.Length; p++)
            {
                float dx = xs[p + 1] - xs[p], dz = zs[p + 1] - zs[p];
                float len = (float)Math.Sqrt(dx * dx + dz * dz);
                while (next <= along + len && len > 0f)
                {
                    float t = (next - along) / len;
                    Put(xs[p] + dx * t, zs[p] + dz * t, next);
                    next += spacing;
                }

                along += len;
            }

            // The lower end, unless a station stands near it.
            if (s.Stations.Count == 0 || along - (next - spacing) > spacing * 0.5f) Put(xs[xs.Length - 1], zs[zs.Length - 1], along);
        }

        /// <summary>
        /// Every station's body to the river's surface plus <paramref name="rise"/>:
        /// made the first time (the lowest end first), moved after. Each body is
        /// held between two lines across the valley halfway to the stations
        /// either side (half a spacing beyond the end ones), so each stands over
        /// its own stretch of the plain: the water surface follows the river
        /// down in steps, as cross-sections do.
        /// </summary>
        static void Raise(RiverFloodReach s, RiverReach reach, PlayWater water, float rise)
        {
            float most = RiverFloodDesign.MaxRise(s.BankfullDepthM);
            rise = Math.Min(rise, most);
            float half = RiverFloodDesign.StationSpacingM * 0.5f;
            for (int k = s.Stations.Count - 1; k >= 0; k--)
            {
                RiverFloodStation st = s.Stations[k];
                float level = st.BaseLevel + rise;
                if (st.BodyId > 0 && water.Get(st.BodyId) == null) st.BodyId = 0;
                if (st.BodyId == 0)
                {
                    float up = k > 0 ? (s.Stations[k - 1].Along + st.Along) * 0.5f : st.Along - half;
                    float down = k + 1 < s.Stations.Count ? (s.Stations[k + 1].Along + st.Along) * 0.5f : st.Along + half;
                    float across = (st.Radius + 1) * water.CellSize * 1.5f;
                    var barrier = new List<(int i, int j)>();
                    var seen = new HashSet<long>();
                    Across(reach, up, across, water, barrier, seen);
                    Across(reach, down, across, water, barrier, seen);
                    WaterBody body = water.Add(WaterBodyKind.Flood, st.I, st.J, st.I - st.Radius, st.J - st.Radius, st.I + st.Radius, st.J + st.Radius,
                        st.BaseLevel + most, level, barrier);
                    st.BodyId = body.Id;
                }
                else
                {
                    water.SetLevel(st.BodyId, level);
                }
            }
        }

        /// <summary>The point <paramref name="along"/> metres down a stretch and its direction there, carried straight on past either end.</summary>
        static void PointAt(RiverReach reach, float along, out float x, out float z, out float dx, out float dz)
        {
            float[] xs = reach.Xs, zs = reach.Zs;
            float acc = 0f;
            int last = xs.Length - 2;
            for (int p = 0; p <= last; p++)
            {
                float ex = xs[p + 1] - xs[p], ez = zs[p + 1] - zs[p];
                float len = (float)Math.Sqrt(ex * ex + ez * ez);
                if (len <= 0f) continue;
                if (along <= acc + len || p == last)
                {
                    float t = (along - acc) / len;
                    dx = ex / len;
                    dz = ez / len;
                    x = xs[p] + ex * t;
                    z = zs[p] + ez * t;
                    return;
                }

                acc += len;
            }

            x = xs[0];
            z = zs[0];
            dx = 1f;
            dz = 0f;
        }

        /// <summary>The samples of a line across the river at <paramref name="along"/>, <paramref name="halfLength"/> metres each way: a line the flood's 4-way spread cannot cross.</summary>
        static void Across(RiverReach reach, float along, float halfLength, PlayWater water, List<(int i, int j)> into, HashSet<long> seen)
        {
            PointAt(reach, along, out float x, out float z, out float dx, out float dz);
            float nx = -dz, nz = dx, step = water.CellSize * 0.5f;
            int n = (int)Math.Ceiling(halfLength / step);
            for (int k = -n; k <= n; k++)
            {
                float px = x + nx * k * step, pz = z + nz * k * step;
                int i = (int)Math.Round((px - water.OriginX) / water.CellSize), j = (int)Math.Round((pz - water.OriginZ) / water.CellSize);
                if (i < 0 || j < 0 || i >= water.SamplesX || j >= water.SamplesZ) continue;
                if (seen.Add(((long)j << 32) | (uint)i)) into.Add((i, j));
            }
        }

        // ------------------------------------------------------------------ the response

        void CloseAllGates(Waterworks works, PlayWater water)
        {
            int closed = 0;
            float x = 0f, z = 0f;
            foreach (WaterWall w in works.Walls)
            {
                if (w.Kind != WallKind.FloodWall && w.Kind != WallKind.Levee) continue;
                foreach (WallGate g in w.Gates)
                {
                    if (g.Closed) continue;
                    g.Closed = true;
                    m_ClosedGates.Add((w.Id, g.Along));
                    if (closed++ == 0 && w.Xs != null && w.Xs.Length > 0)
                    {
                        x = w.Xs[0];
                        z = w.Zs[0];
                    }
                }
            }

            if (closed == 0) return;
            works.RefreshCrests(water);
            m_Events.Add(new RiverFloodEvent { Kind = RiverFloodEventKind.GatesClosed, Reach = -1, X = x, Z = z, Count = closed });
        }

        void OpenClosedGates(Waterworks works, PlayWater water)
        {
            if (m_ClosedGates.Count == 0) return;
            int opened = 0;
            foreach ((int wallId, float along) in m_ClosedGates)
            {
                WaterWall w = works.Wall(wallId);
                if (w == null) continue;
                foreach (WallGate g in w.Gates)
                {
                    if (g.Along == along && g.Closed)
                    {
                        g.Closed = false;
                        opened++;
                    }
                }
            }

            m_ClosedGates.Clear();
            if (opened == 0) return;
            works.RefreshCrests(water);
            m_Events.Add(new RiverFloodEvent { Kind = RiverFloodEventKind.GatesOpened, Reach = -1, Count = opened });
        }

        // ------------------------------------------------------------------ ending

        /// <summary>Ends every flood at once (a new game, the console): its water goes, the gates closed for it open, the floods from upstream stop.</summary>
        public void Clear(PlayWater water, Waterworks works = null)
        {
            var bodies = new List<int>(m_Orphans);
            m_Orphans.Clear();
            foreach (RiverFloodReach s in m_Reaches)
            {
                CollectBodies(s, bodies);
                s.Stage = RiverFloodStage.Normal;
                s.RiseM = 0f;
                s.FloodSinceMs = long.MinValue;
            }

            if (m_Loaded != null)
            {
                foreach (RiverFloodReach s in m_Loaded) CollectBodies(s, bodies);
                m_Loaded = null;
            }

            water?.RemoveMany(bodies);
            if (works != null && water != null) OpenClosedGates(works, water);
            m_ClosedGates.Clear();
            m_Surges.Clear();
            m_Events.Clear();
            Active = false;
            m_Beginning = false;
            Revision++;
        }

        // ------------------------------------------------------------------ saving

        /// <summary>The network's signature, each stretch's state and stations, the flood now, the floods from upstream and the gates closed; for <c>utilities.river-floods</c>.</summary>
        public void Write(BinaryWriter w)
        {
            w.Write(FormatVersion);
            w.Write(CloseGates);
            RiverFloodReach[] reaches = m_Attached ? m_Reaches : m_Loaded ?? Array.Empty<RiverFloodReach>();
            w.Write(m_Attached ? m_Signature : m_LoadedSignature);
            w.Write(reaches.Length);
            foreach (RiverFloodReach s in reaches)
            {
                w.Write((byte)s.Stage);
                w.Write(s.MeanM3s);
                w.Write(s.FlowM3s);
                w.Write(s.RiseM);
                w.Write(s.PeakRiseM);
                w.Write(s.LeadHours);
                w.Write(s.FloodSinceMs);
                w.Write(s.Stations.Count);
                foreach (RiverFloodStation st in s.Stations)
                {
                    w.Write(st.X);
                    w.Write(st.Z);
                    w.Write(st.I);
                    w.Write(st.J);
                    w.Write(st.Along);
                    w.Write(st.BaseLevel);
                    w.Write(st.Radius);
                    w.Write(st.BodyId);
                }
            }

            w.Write(m_LastMs);
            w.Write(Active);
            w.Write(StartMs);
            w.Write(ReachesFlooded);
            w.Write(PeakRiseM);
            w.Write(PeakX);
            w.Write(PeakZ);
            w.Write(m_Surges.Count);
            foreach (RiverFloodSurge s in m_Surges)
            {
                w.Write(s.Reach);
                w.Write(s.StartMs);
                w.Write(s.PeakM3s);
                w.Write(s.RiseS);
                w.Write(s.RecedeS);
            }

            w.Write(m_ClosedGates.Count);
            foreach ((int wall, float along) in m_ClosedGates)
            {
                w.Write(wall);
                w.Write(along);
            }

            w.Write(m_Orphans.Count);
            foreach (int id in m_Orphans) w.Write(id);
        }

        /// <summary>
        /// Reads what <see cref="Write"/> wrote. The stretches are taken up at
        /// the next <see cref="Attach"/>; saved for another network (the map's
        /// rivers changed), their flood bodies are taken away at the next step.
        /// </summary>
        public void Read(BinaryReader r)
        {
            byte version = r.ReadByte();
            if (version > FormatVersion) throw new InvalidDataException("River flood format " + version + " is newer than this game reads");
            m_Reaches = Array.Empty<RiverFloodReach>();
            m_Attached = false;
            m_Looked = false;
            m_Surges.Clear();
            m_Events.Clear();
            m_Orphans.Clear();
            m_ClosedGates.Clear();
            CloseGates = r.ReadBoolean();
            m_LoadedSignature = r.ReadUInt32();
            int n = global::OpenSkylines.Core.Saving.BoundedRead.Count(r, 41, what: "the river reaches");
            m_Loaded = new RiverFloodReach[n];
            for (int k = 0; k < n; k++)
            {
                var s = new RiverFloodReach
                {
                    Reach = k, Stage = (RiverFloodStage)r.ReadByte(), MeanM3s = r.ReadDouble(), FlowM3s = r.ReadDouble(), RiseM = r.ReadSingle(),
                    PeakRiseM = r.ReadSingle(), LeadHours = r.ReadDouble(), FloodSinceMs = r.ReadInt64(),
                };
                int stations = r.ReadInt32();
                for (int m = 0; m < stations; m++)
                {
                    s.Stations.Add(new RiverFloodStation
                    {
                        X = r.ReadSingle(), Z = r.ReadSingle(), I = r.ReadInt32(), J = r.ReadInt32(), Along = r.ReadSingle(), BaseLevel = r.ReadSingle(), Radius = r.ReadInt32(),
                        BodyId = r.ReadInt32(),
                    });
                }

                m_Loaded[k] = s;
            }

            m_LastMs = r.ReadInt64();
            Active = r.ReadBoolean();
            StartMs = r.ReadInt64();
            ReachesFlooded = r.ReadInt32();
            PeakRiseM = r.ReadSingle();
            PeakX = r.ReadSingle();
            PeakZ = r.ReadSingle();
            int surges = r.ReadInt32();
            for (int k = 0; k < surges; k++)
            {
                m_Surges.Add(new RiverFloodSurge { Reach = r.ReadInt32(), StartMs = r.ReadInt64(), PeakM3s = r.ReadDouble(), RiseS = r.ReadDouble(), RecedeS = r.ReadDouble() });
            }

            int gates = r.ReadInt32();
            for (int k = 0; k < gates; k++) m_ClosedGates.Add((r.ReadInt32(), r.ReadSingle()));
            int orphans = r.ReadInt32();
            for (int k = 0; k < orphans; k++) m_Orphans.Add(r.ReadInt32());
            Revision++;
        }
    }
}
