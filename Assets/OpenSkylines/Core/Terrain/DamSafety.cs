using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Terrain
{
    /// <summary>Why a dam broke (issue #401); kept in saves, so values never change.</summary>
    public enum DamFailureCause : byte
    {
        None = 0,

        /// <summary>A flood larger than the spillway could pass went over the crest (embankments wash away).</summary>
        Overtopping = 1,

        /// <summary>Old age, poor upkeep and missed inspections.</summary>
        Condition = 2,

        /// <summary>Shaking stronger than the dam was built for (#346).</summary>
        Earthquake = 3,

        /// <summary>A landslide into the reservoir (not yet caused by anything in the game).</summary>
        Landslide = 4,

        /// <summary>Set off on purpose: god mode, a scenario, the disasters of M9.</summary>
        Triggered = 5,
    }

    /// <summary>How a gated spillway's gates are worked (issue #584); kept in saves and commands, so values never change.</summary>
    public enum DamGateMode : byte
    {
        /// <summary>The gates hold the reservoir at its full level and open as a flood fills it: the rule curve does the rest.</summary>
        RuleCurve = 0,

        /// <summary>The gates open ahead of a flood, as the river rises (<see cref="DamFloodDesign.FloodAheadTimesMean"/> times its mean), letting the reservoir down to make room for it.</summary>
        AheadOfFlood = 1,
    }

    /// <summary>
    /// The design flood of a dam's spillway (issue #401): the peak of the
    /// flood of a chosen rarity at the wall, worked out from the river's mean
    /// flow and the land that drains to it. An index flood (the mean of the
    /// yearly highest flows, a multiple of the mean flow that is larger for
    /// small, flashy catchments) times a growth factor for the rarity (a
    /// Gumbel distribution with a coefficient of variation of 0.6): about 2.9
    /// for the 100-year flood, 4.0 for 1 000 years and 5.0 for 10 000.
    /// </summary>
    public static class DamFloodDesign
    {
        /// <summary>The rarities a spillway may be sized for, years.</summary>
        public static readonly int[] ReturnPeriods = { 100, 1000, 10000 };

        /// <summary>Coefficient of variation of the yearly highest flows.</summary>
        public const double FloodCv = 0.6;

        /// <summary>A spillway's capacity above the 100-year flood's costs this much a m³/s, cents (30 000 EUR): the base cost of a dam covers a 100-year spillway.</summary>
        public const long SpillwayCentsPerM3s = 3_000_000;

        /// <summary>Gates on a spillway cost this much a m³/s of its capacity, cents (15 000 EUR), on top of the spillway (issue #584).</summary>
        public const long GateCentsPerM3s = 1_500_000;

        /// <summary>A flood is on its way when the river comes in at this many times its mean flow: gates worked <see cref="DamGateMode.AheadOfFlood"/> open.</summary>
        public const double FloodAheadTimesMean = 3;

        /// <summary>Ahead of a flood the gates let the reservoir down by at most this share of its full volume, thousandths.</summary>
        public const int FloodAheadPermille = 100;

        /// <summary>Whether a rarity is one a spillway may be sized for (<see cref="ReturnPeriods"/>).</summary>
        public static bool IsReturnPeriod(int years) => Array.IndexOf(ReturnPeriods, years) >= 0;

        /// <summary>
        /// Prices a plan's spillway as chosen (issue #584): its design flood (<see cref="DamPlan.DesignReturnYears"/>,
        /// the type's default when 0 or not one of <see cref="ReturnPeriods"/>), its peak at the wall, and what the
        /// spillway beyond the 100-year one and its gates (none on a weir) add to the cost. Adds that to the plan's cost.
        /// </summary>
        public static void Price(DamPlan plan, double catchmentM2)
        {
            if (plan == null || plan.Reason != null) return;
            int years = IsReturnPeriod(plan.DesignReturnYears) ? plan.DesignReturnYears : DefaultReturnYears(plan.Type, plan.Large);
            bool gated = plan.Gated && plan.Type != DamType.Weir;
            plan.SpillwayYears = years;
            plan.DesignPeakM3s = PeakM3s(plan.MeanInflowM3s, catchmentM2, years);
            plan.SpillwayExtraCents = ExtraCostCents(plan.MeanInflowM3s, catchmentM2, years) + (gated ? GateCostCents(plan.MeanInflowM3s, catchmentM2, years) : 0);
            plan.CostCents += plan.SpillwayExtraCents;
        }

        /// <summary>
        /// A priced plan's spillway in words, for the dam tool's preview (issue #584): the design flood and the
        /// spillway's capacity for it, against the rarest flood offered, the gates and what they all add to the cost.
        /// </summary>
        public static string Describe(DamPlan plan)
        {
            if (plan == null || plan.Reason != null || plan.SpillwayYears <= 0) return string.Empty;
            string flow = Setup.DisplayUnits.Number(plan.DesignPeakM3s, "#,0.#");
            int rarest = ReturnPeriods[ReturnPeriods.Length - 1];
            string text = Translations.T("Spillway for the 1 in {0} year flood: it passes {1} m³/s.", Setup.DisplayUnits.Count(plan.SpillwayYears), flow);
            if (plan.SpillwayYears < rarest)
            {
                double rare = plan.DesignPeakM3s * GrowthFactor(rarest) / GrowthFactor(plan.SpillwayYears);
                text += " " + Translations.T("The 1 in {0} year flood would bring {1} m³/s and go over the crest.", Setup.DisplayUnits.Count(rarest),
                    Setup.DisplayUnits.Number(rare, "#,0.#"));
            }

            if (plan.Type == DamType.Weir) text += " " + Translations.T("A weir has no gates: water goes over its crest.");
            else if (plan.Gated)
            {
                text += " " + (plan.GateMode == DamGateMode.AheadOfFlood
                    ? Translations.T("Gated, opened ahead of a flood.")
                    : Translations.T("Gated, holding the full level."));
            }
            else text += " " + Translations.T("A free crest, without gates.");

            if (plan.SpillwayExtraCents > 0)
            {
                text += " " + Translations.T("It adds {0} to the cost.", Setup.DisplayUnits.Money(plan.SpillwayExtraCents / 100.0));
            }

            return text;
        }

        /// <summary>What a gated spillway's gates cost for a design flood of <paramref name="years"/>, cents.</summary>
        public static long GateCostCents(double meanM3s, double catchmentM2, int years) =>
            (long)Math.Round(PeakM3s(meanM3s, catchmentM2, years) * GateCentsPerM3s);

        /// <summary>A broad crest's discharge coefficient (m^½/s): water over a wall of length L, h deep, flows at C·L·h^1.5.</summary>
        public const double CrestCoefficient = 1.7;

        /// <summary>The flood of <paramref name="years"/> is this many times the index flood.</summary>
        public static double GrowthFactor(int years)
        {
            double t = Math.Max(2, years);
            double k = -(Math.Sqrt(6) / Math.PI) * (0.5772 + Math.Log(-Math.Log(1 - 1 / t)));
            return Math.Max(1, 1 + FloodCv * k);
        }

        /// <summary>The index flood (mean of the yearly highest flows) as a multiple of the mean flow: 60 for a square kilometre, 24 for 100 km², 9.5 for 10 000 km²; 20 when the catchment is unknown.</summary>
        public static double IndexFloodRatio(double catchmentM2)
        {
            if (!(catchmentM2 > 0)) return 20;
            double km2 = Math.Max(0.01, catchmentM2 / 1e6);
            return Math.Max(5, Math.Min(60, 60 * Math.Pow(km2, -0.2)));
        }

        /// <summary>The peak of the flood of <paramref name="years"/> at a river with this mean flow (m³/s) and catchment (m²), m³/s.</summary>
        public static double PeakM3s(double meanM3s, double catchmentM2, int years) =>
            Math.Max(0, double.IsNaN(meanM3s) ? 0 : meanM3s) * IndexFloodRatio(catchmentM2) * GrowthFactor(years);

        /// <summary>The rarity a new dam's spillway is sized for: a large embankment (which washes away when overtopped) for 10 000 years, other dams for 1 000, weirs (built to be overtopped) 100.</summary>
        public static int DefaultReturnYears(DamType type, bool large) =>
            type == DamType.Weir ? 100 : large && type == DamType.Embankment ? 10000 : 1000;

        /// <summary>What a spillway for <paramref name="years"/> costs above the 100-year one's included in every dam, cents.</summary>
        public static long ExtraCostCents(double meanM3s, double catchmentM2, int years) =>
            (long)Math.Round(Math.Max(0, PeakM3s(meanM3s, catchmentM2, years) - PeakM3s(meanM3s, catchmentM2, 100)) * SpillwayCentsPerM3s);

        /// <summary>The spillway passes its capacity with the water this far above the full level (its sill), metres: two thirds of the freeboard, leaving a third to the crest.</summary>
        public static double DesignHeadM(double freeboardM) => Math.Max(0.3, freeboardM * 2 / 3);

        /// <summary>Water going over a crest <paramref name="lengthM"/> long, <paramref name="depthM"/> deep above it, m³/s.</summary>
        public static double OverCrestM3s(double depthM, double lengthM) =>
            depthM > 0 ? CrestCoefficient * Math.Max(1, lengthM) * Math.Pow(depthM, 1.5) : 0;

        /// <summary>The bottom outlet's capacity, m³/s: twice the mean flow, or the whole reservoir in <see cref="DamWorks.EmptyDays"/>.</summary>
        public static double OutletM3s(double meanM3s, double fullM3) =>
            Math.Max(2 * Math.Max(0, meanM3s), Math.Max(0, fullM3) / (DamWorks.EmptyDays * 86_400d));
    }

    /// <summary>
    /// A dam's safety (issue #401): the spillway as sized, the condition of
    /// the wall as it ages, its inspections (as bridges', #153), the water
    /// standing above the full level when a flood comes faster than the
    /// spillway passes it, overtopping, and the embankment wearing away.
    /// Kept by <see cref="DamSafetyWorks"/>, linked to its dam
    /// (<see cref="Dam.Safety"/>); while linked, the dam's water account
    /// routes floods through the reservoir (<see cref="Route"/>) instead of
    /// spilling whatever stands above full at once.
    /// </summary>
    public sealed class DamSafety
    {
        internal DamSafety(int damId) => DamId = damId;

        public int DamId { get; }

        // ---- the spillway, as sized

        /// <summary>The flood the spillway is sized for, a once in so many years.</summary>
        public int ReturnYears { get; internal set; }

        /// <summary>That flood's peak at the wall, m³/s.</summary>
        public double DesignPeakM3s { get; internal set; }

        /// <summary>What the spillway passes with the water <see cref="DesignHeadM"/> above the full level, m³/s.</summary>
        public double SpillwayM3s { get; internal set; }

        /// <summary>The water's height over the spillway's sill (the full level) at its capacity, metres.</summary>
        public double DesignHeadM { get; internal set; }

        /// <summary>The bottom outlet's capacity, m³/s (fixed by design, not by what flows in).</summary>
        public double OutletM3s { get; internal set; }

        /// <summary>A weir: water goes over its whole crest by design; never overtopped.</summary>
        public bool Unlimited { get; internal set; }

        /// <summary>The mean flow and catchment the spillway was sized from (m³/s, m²).</summary>
        public double MeanM3s { get; internal set; }
        public double CatchmentM2 { get; internal set; }

        /// <summary>
        /// Gates on the spillway (issue #584): its whole capacity passes as soon as the water is at the full level
        /// (a free crest needs the design head over it), so floods stand lower; worked by <see cref="GateMode"/>.
        /// Saved from format 3.
        /// </summary>
        public bool Gated { get; internal set; }

        /// <summary>How the gates are worked (the dam's rules; <c>SetDamRulesCommand</c>).</summary>
        public DamGateMode GateMode { get; set; }

        /// <summary>What the gates let down ahead of a flood at the last step, m³/s (0 when they did not).</summary>
        public double AheadM3s { get; internal set; }

        /// <summary>The gates are open ahead of a flood (for the notice once a flood).</summary>
        internal bool AheadNoticed;

        // ---- the wall's condition

        double m_Condition = 1000;

        /// <summary>The wall's condition, thousandths (1000 new): ages each year, faster with inspections missed; inspections repair it.</summary>
        public int ConditionPermille => (int)Math.Round(m_Condition);

        internal double Condition
        {
            get => m_Condition;
            set => m_Condition = Math.Max(0, Math.Min(1000, value));
        }

        /// <summary>Game day it was finished, and last inspected (long.MinValue: not yet).</summary>
        public long BuiltDay { get; internal set; } = long.MinValue;
        public long InspectedDay { get; internal set; } = long.MinValue;

        /// <summary>Years between inspections (large dams 5, others 10).</summary>
        public int InspectionYears { get; internal set; } = 10;

        /// <summary>Whether inspections are made when due (the player may stop them to save money; the wall then ages faster).</summary>
        public bool Inspections { get; set; } = true;

        /// <summary>Warning sirens and an evacuation plan for the valley below (part of the upkeep): people are warned and leave before a break's wave arrives.</summary>
        public bool WarningPlan { get; set; } = true;

        /// <summary>An embankment worn away by water going over it, thousandths: it breaks at 1000. Repaired by an inspection.</summary>
        public double ErosionPermille { get; internal set; }

        /// <summary>How well this wall resists overtopping, from the seed (0.6 to 1.4).</summary>
        public double Resistance { get; internal set; } = 1;

        /// <summary>Inspections, repairs and the warning plan not yet paid, cents.</summary>
        public long PendingCents { get; internal set; }

        /// <summary>An inspection is made at the next step (after an overtopping).</summary>
        internal bool InspectNow;

        internal bool OvertopNoticed;

        /// <summary>Whether an inspection is waiting (after an overtopping or a landslide's wave), for the info panel.</summary>
        public bool InspectionWaiting => InspectNow;

        /// <summary>The last landslide wave over the crest that the dam held (issue #584): metres over it, and the game day (long.MinValue: none). Saved from format 2.</summary>
        public double SlideWaveM { get; internal set; }
        public long SlideDay { get; internal set; } = long.MinValue;

        /// <summary>
        /// The valley below has been warned (issue #584, <see cref="DamAlerts"/>): of a large release coming down
        /// the river, and that the dam is failing (an evacuation along the path a break's wave would take). Kept
        /// while the danger lasts, so each is said and ordered once. Saved from format 4.
        /// </summary>
        public bool ReleaseAlert { get; internal set; }
        public bool FailingAlert { get; internal set; }

        /// <summary>The game day a large release was last forecast for (<see cref="DamAlerts.Forecast"/>, long.MinValue: none): said once a day ahead. Saved from format 4.</summary>
        public long ForecastDay { get; internal set; } = long.MinValue;

        // ---- the last step's flood

        /// <summary>Water standing above the full level, m³, and its height above it, metres.</summary>
        public double SurchargeM3 { get; internal set; }
        public double HeadM { get; internal set; }

        /// <summary>Deepest water over the crest in the last step, metres; what went over it, m³/s; and how long it did, seconds.</summary>
        public double OvertopM { get; internal set; }
        public double OvertopM3s { get; internal set; }
        public double OvertopSeconds { get; internal set; }

        /// <summary>Hours the dam has been overtopped in its life, and the deepest water over it, metres.</summary>
        public double OvertopHours { get; internal set; }
        public double MaxOvertopM { get; internal set; }

        /// <summary>The highest inflow seen and the highest outflow it was let down as, m³/s (the attenuation of the last big flood).</summary>
        public double PeakInM3s { get; internal set; }
        public double PeakOutM3s { get; internal set; }

        /// <summary>What the spillway passes with the water <paramref name="headM"/> above the full level, m³/s.</summary>
        public double SpillwayAt(double headM) =>
            headM <= 0 || DesignHeadM <= 0 ? 0
            : Gated ? SpillwayM3s * Math.Max(1, Math.Pow(headM / DesignHeadM, 1.5))   // gates open: the whole capacity at once
            : SpillwayM3s * Math.Pow(headM / DesignHeadM, 1.5);

        /// <summary>Whether an inspection is due on a game day.</summary>
        public bool InspectionDue(long day) =>
            InspectNow || (InspectedDay != long.MinValue && day - InspectedDay >= InspectionYears * 365L);

        /// <summary>Whether inspections are overdue (stopped, and the interval passed).</summary>
        public bool Overdue(long day) =>
            !Inspections && InspectedDay != long.MinValue && day - InspectedDay > InspectionYears * 365L;

        /// <summary>
        /// Routes a flood through the reservoir for a step of the water account
        /// (#401's hook in <c>DamWorks.StepOne</c>): <paramref name="v"/> is the
        /// water held after everything else this step, perhaps above the
        /// full volume. The spillway lets out what stands above full at a
        /// flow that grows with its height (level-pool routing, in twelve
        /// sub-steps), so a flood's peak below is lower and later than above;
        /// what stands above the crest goes over it too (overtopping). A
        /// weir spills all above full at once. Returns what went over the
        /// spillway and the crest, m³/s; leaves what still stands above full in <paramref name="v"/>.
        /// </summary>
        internal double Route(ref double v, double full, double area, double seconds, double freeboardM, double lengthM, double inflowM3s = 0)
        {
            OvertopM = OvertopM3s = OvertopSeconds = 0;
            double ahead = AheadOfFlood(ref v, full, seconds, inflowM3s);
            double spill;
            if (Unlimited || area <= 0 || seconds <= 0)
            {
                spill = v > full && seconds > 0 ? (v - full) / seconds : 0;
                if (v > full) v = full;
                SurchargeM3 = HeadM = 0;
                return spill + ahead;
            }

            if (v <= full)
            {
                SurchargeM3 = HeadM = 0;
                return ahead;
            }

            // What stood above full before this step is there from the start; what came in on top arrives evenly through it.
            const int Parts = 24;
            double dt = seconds / Parts, outM3 = 0, overM3 = 0;
            double total = v - full, start = Math.Max(0, Math.Min(total, SurchargeM3));
            double arriving = total > start ? (total - start) / Parts : 0;
            v = full + start;
            for (int k = 0; k < Parts; k++)
            {
                v += arriving;
                double above = v - full;
                if (above <= 1e-9) continue;
                double h = above / area;
                double q = SpillwayAt(h);
                double over = h > freeboardM ? DamFloodDesign.OverCrestM3s(h - freeboardM, lengthM) : 0;
                double take = Math.Min((q + over) * dt, above);
                v -= take;
                outM3 += take;
                if (over > 0)
                {
                    overM3 += take * over / (q + over);
                    OvertopM = Math.Max(OvertopM, h - freeboardM);
                    OvertopSeconds += dt;
                }
            }

            SurchargeM3 = Math.Max(0, v - full);
            HeadM = SurchargeM3 / area;
            OvertopM3s = overM3 / seconds;
            OvertopHours += OvertopSeconds / 3_600d;
            MaxOvertopM = Math.Max(MaxOvertopM, OvertopM);
            spill = outM3 / seconds;
            return spill + ahead;
        }

        /// <summary>
        /// Gates worked <see cref="DamGateMode.AheadOfFlood"/> (issue #584): while the river comes in at
        /// <see cref="DamFloodDesign.FloodAheadTimesMean"/> times its mean or more, they let the reservoir down
        /// towards <see cref="DamFloodDesign.FloodAheadPermille"/> below full, up to the spillway's capacity, so the
        /// flood finds room. Takes it out of <paramref name="v"/>; returns it, m³/s.
        /// </summary>
        double AheadOfFlood(ref double v, double full, double seconds, double inflowM3s)
        {
            AheadM3s = 0;
            if (!Gated || GateMode != DamGateMode.AheadOfFlood || Unlimited || seconds <= 0 || !(MeanM3s > 0)
                || inflowM3s < DamFloodDesign.FloodAheadTimesMean * MeanM3s)
            {
                AheadNoticed = false;
                return 0;
            }

            double floor = full * (1000 - DamFloodDesign.FloodAheadPermille) / 1000d;
            double room = Math.Max(0, Math.Min(v, full) - floor);
            double ahead = Math.Min(SpillwayM3s, room / seconds);
            v -= ahead * seconds;
            AheadM3s = ahead;
            return ahead;
        }

        internal void Write(BinaryWriter w)
        {
            w.Write(DamId);
            w.Write(ReturnYears);
            w.Write(DesignPeakM3s);
            w.Write(SpillwayM3s);
            w.Write(DesignHeadM);
            w.Write(OutletM3s);
            w.Write(Unlimited);
            w.Write(MeanM3s);
            w.Write(CatchmentM2);
            w.Write(m_Condition);
            w.Write(BuiltDay);
            w.Write(InspectedDay);
            w.Write(InspectionYears);
            w.Write(Inspections);
            w.Write(WarningPlan);
            w.Write(ErosionPermille);
            w.Write(Resistance);
            w.Write(PendingCents);
            w.Write(InspectNow);
            w.Write(OvertopNoticed);
            w.Write(SurchargeM3);
            w.Write(HeadM);
            w.Write(OvertopM);
            w.Write(OvertopM3s);
            w.Write(OvertopSeconds);
            w.Write(OvertopHours);
            w.Write(MaxOvertopM);
            w.Write(PeakInM3s);
            w.Write(PeakOutM3s);
            w.Write(SlideWaveM);   // format 2 (issue #584)
            w.Write(SlideDay);
            w.Write(Gated);        // format 3 (issue #584)
            w.Write((byte)GateMode);
            w.Write(AheadNoticed);
            w.Write(ReleaseAlert);   // format 4 (issue #584)
            w.Write(FailingAlert);
            w.Write(ForecastDay);
        }

        internal static DamSafety Read(BinaryReader r, int version = DamSafetyWorks.SaveFormat)
        {
            var s = new DamSafety(r.ReadInt32())
            {
                ReturnYears = r.ReadInt32(), DesignPeakM3s = r.ReadDouble(), SpillwayM3s = r.ReadDouble(), DesignHeadM = r.ReadDouble(),
                OutletM3s = r.ReadDouble(), Unlimited = r.ReadBoolean(), MeanM3s = r.ReadDouble(), CatchmentM2 = r.ReadDouble(),
            };
            s.m_Condition = r.ReadDouble();
            s.BuiltDay = r.ReadInt64();
            s.InspectedDay = r.ReadInt64();
            s.InspectionYears = r.ReadInt32();
            s.Inspections = r.ReadBoolean();
            s.WarningPlan = r.ReadBoolean();
            s.ErosionPermille = r.ReadDouble();
            s.Resistance = r.ReadDouble();
            s.PendingCents = r.ReadInt64();
            s.InspectNow = r.ReadBoolean();
            s.OvertopNoticed = r.ReadBoolean();
            s.SurchargeM3 = r.ReadDouble();
            s.HeadM = r.ReadDouble();
            s.OvertopM = r.ReadDouble();
            s.OvertopM3s = r.ReadDouble();
            s.OvertopSeconds = r.ReadDouble();
            s.OvertopHours = r.ReadDouble();
            s.MaxOvertopM = r.ReadDouble();
            s.PeakInM3s = r.ReadDouble();
            s.PeakOutM3s = r.ReadDouble();
            if (version >= 2)
            {
                s.SlideWaveM = r.ReadDouble();
                s.SlideDay = r.ReadInt64();
            }

            if (version >= 3)
            {
                s.Gated = r.ReadBoolean();
                byte mode = r.ReadByte();
                s.GateMode = mode == (byte)DamGateMode.AheadOfFlood ? DamGateMode.AheadOfFlood : DamGateMode.RuleCurve;
                s.AheadNoticed = r.ReadBoolean();
            }

            if (version >= 4)
            {
                s.ReleaseAlert = r.ReadBoolean();
                s.FailingAlert = r.ReadBoolean();
                s.ForecastDay = r.ReadInt64();
            }

            return s;
        }
    }

    /// <summary>One place down the valley a dam break's wave reaches (issue #401): a flood body there rises and falls as the wave passes.</summary>
    public sealed class DamBreakStation
    {
        /// <summary>World X/Z and the sample; the ground there, metres.</summary>
        public float X, Z, Ground;
        public int I, J;

        /// <summary>Along the valley from the dam, metres.</summary>
        public float DistanceM;

        /// <summary>Deepest water the wave brings here, metres above the ground.</summary>
        public float DepthM;

        /// <summary>Seconds after the break the wave arrives.</summary>
        public double ArrivalS;

        /// <summary>Half the side of the flood body's extent, samples.</summary>
        public int Radius;

        /// <summary>The flood body (<see cref="WaterBodyKind.Flood"/>) while the wave stands here, 0 before, -1 after.</summary>
        public int BodyId;

        /// <summary>The highest the water stands here, metres.</summary>
        public float PeakLevel => Ground + DepthM;
    }

    /// <summary>
    /// A dam break's flood (issue #401): the stored water let out through the
    /// breach over minutes (concrete) to hours (an embankment), a triangular
    /// outflow with the peak of Froehlich (1995), sent down the river below,
    /// and a wave down the valley drawn as <see cref="WaterBodyKind.Flood"/>
    /// bodies in the play-time water at stations along the lowest path: each
    /// rises as the wave arrives (at <see cref="DamBreakPlanner.WaveSpeedMs"/>),
    /// to a depth falling off with distance, then goes down. Not a fluid
    /// simulation (#344 may replace the stations); deterministic and saved.
    /// </summary>
    public sealed class DamBreakWave
    {
        public int DamId;
        public DamType Type;
        public DamFailureCause Cause;

        /// <summary>Calendar time of the break, ms.</summary>
        public long StartMs;

        /// <summary>Water let out, m³; the breach's peak outflow, m³/s; the outflow's whole length, seconds.</summary>
        public double VolumeM3, PeakM3s, DurationS;

        /// <summary>Seconds the water takes to rise at a station, and to go down again.</summary>
        public double RiseS, RecedeS;

        /// <summary>Where the wall stood (its bed), world X/Z.</summary>
        public float X, Z;

        /// <summary>The wall's samples: the flood bodies do not reach back into the emptied reservoir.</summary>
        public readonly List<(int i, int j)> Wall = new List<(int i, int j)>();

        /// <summary>The dam had sirens and an evacuation plan: the valley below was warned.</summary>
        public bool Warned;

        public readonly List<DamBreakStation> Stations = new List<DamBreakStation>();

        /// <summary>How far down the valley the wave floods, metres.</summary>
        public float LengthM => Stations.Count > 0 ? Stations[Stations.Count - 1].DistanceM : 0f;

        /// <summary>The outflow through the breach at a time, m³/s: rising to the peak over a quarter of its length, then falling.</summary>
        public double OutflowM3s(long nowMs)
        {
            double t = (nowMs - StartMs) / 1000d;
            if (t < 0 || t >= DurationS || DurationS <= 0) return 0;
            double peakAt = DurationS * 0.25;
            return t < peakAt ? PeakM3s * t / peakAt : PeakM3s * (DurationS - t) / (DurationS - peakAt);
        }

        /// <summary>The share of a station's depth standing there at a time (0 before the wave and after it has gone).</summary>
        public double ShareAt(DamBreakStation s, long nowMs)
        {
            double t = (nowMs - StartMs) / 1000d - s.ArrivalS;
            if (t <= 0) return 0;
            if (t < RiseS) return t / RiseS;
            t -= RiseS;
            return t < RecedeS ? 1 - t / RecedeS : 0;
        }

        /// <summary>Whether the wave has passed every station and the breach is dry.</summary>
        public bool Over(long nowMs)
        {
            double t = (nowMs - StartMs) / 1000d;
            if (t < DurationS) return false;
            foreach (DamBreakStation s in Stations)
            {
                if (s.BodyId >= 0) return false;
            }

            return true;
        }

        /// <summary>Moves the wave on: stations it reaches get their flood body, those it has left lose it.</summary>
        internal void Step(long nowMs, PlayWater water)
        {
            foreach (DamBreakStation s in Stations)
            {
                if (s.BodyId < 0) continue;
                double share = ShareAt(s, nowMs);
                double t = (nowMs - StartMs) / 1000d - s.ArrivalS;
                if (share <= 0)
                {
                    if (t > 0)
                    {
                        if (s.BodyId > 0) water.Remove(s.BodyId);
                        s.BodyId = -1;
                    }

                    continue;
                }

                float level = s.Ground + (float)(s.DepthM * share);
                if (s.BodyId == 0)
                {
                    WaterBody body = water.Add(WaterBodyKind.Flood, s.I, s.J, Math.Max(0, s.I - s.Radius), Math.Max(0, s.J - s.Radius),
                        Math.Min(water.SamplesX - 1, s.I + s.Radius), Math.Min(water.SamplesZ - 1, s.J + s.Radius), s.PeakLevel, level, Wall);
                    s.BodyId = body.Id;
                }
                else if (water.Get(s.BodyId) != null)
                {
                    water.SetLevel(s.BodyId, level);
                }
            }
        }

        /// <summary>Takes the wave's water away at once (a new game, or the wave cut short).</summary>
        internal void Clear(PlayWater water)
        {
            foreach (DamBreakStation s in Stations)
            {
                if (s.BodyId > 0) water?.Remove(s.BodyId);
                s.BodyId = -1;
            }
        }

        internal void Write(BinaryWriter w)
        {
            w.Write(DamId);
            w.Write((byte)Type);
            w.Write((byte)Cause);
            w.Write(StartMs);
            w.Write(VolumeM3);
            w.Write(PeakM3s);
            w.Write(DurationS);
            w.Write(RiseS);
            w.Write(RecedeS);
            w.Write(X);
            w.Write(Z);
            w.Write(Warned);
            w.Write(Wall.Count);
            foreach ((int i, int j) in Wall)
            {
                w.Write(i);
                w.Write(j);
            }

            w.Write(Stations.Count);
            foreach (DamBreakStation s in Stations)
            {
                w.Write(s.X);
                w.Write(s.Z);
                w.Write(s.Ground);
                w.Write(s.I);
                w.Write(s.J);
                w.Write(s.DistanceM);
                w.Write(s.DepthM);
                w.Write(s.ArrivalS);
                w.Write(s.Radius);
                w.Write(s.BodyId);
            }
        }

        internal static DamBreakWave Read(BinaryReader r)
        {
            var wave = new DamBreakWave
            {
                DamId = r.ReadInt32(), Type = (DamType)r.ReadByte(), Cause = (DamFailureCause)r.ReadByte(), StartMs = r.ReadInt64(),
                VolumeM3 = r.ReadDouble(), PeakM3s = r.ReadDouble(), DurationS = r.ReadDouble(), RiseS = r.ReadDouble(), RecedeS = r.ReadDouble(),
                X = r.ReadSingle(), Z = r.ReadSingle(), Warned = r.ReadBoolean(),
            };
            int cells = r.ReadInt32();
            for (int k = 0; k < cells; k++) wave.Wall.Add((r.ReadInt32(), r.ReadInt32()));
            int n = r.ReadInt32();
            for (int k = 0; k < n; k++)
            {
                wave.Stations.Add(new DamBreakStation
                {
                    X = r.ReadSingle(), Z = r.ReadSingle(), Ground = r.ReadSingle(), I = r.ReadInt32(), J = r.ReadInt32(), DistanceM = r.ReadSingle(),
                    DepthM = r.ReadSingle(), ArrivalS = r.ReadDouble(), Radius = r.ReadInt32(), BodyId = r.ReadInt32(),
                });
            }

            return wave;
        }
    }

    /// <summary>
    /// Works out a dam break's flood (issue #401) from the ground: the
    /// breach's peak outflow (Froehlich 1995: 0.607 V^0.295 H^1.24 for an
    /// embankment; a concrete wall goes at once, twice that), and the path
    /// the wave takes down the valley (the lowest neighbouring ground, step
    /// by step, away from the reservoir), with the depth at each station
    /// falling off with distance. Also the map of what a break would flood,
    /// before any break. Pure and deterministic.
    /// </summary>
    public static class DamBreakPlanner
    {
        /// <summary>The wave's front moves down the valley this fast, m/s (about 14 km/h).</summary>
        public const double WaveSpeedMs = 4;

        /// <summary>A station every this many metres along the path.</summary>
        public const float StationSpacingM = 250f;

        /// <summary>The wave is followed at most this far, metres.</summary>
        public const float MaxLengthM = 30_000f;

        /// <summary>The wave ends where it would be shallower than this, metres.</summary>
        public const float MinDepthM = 0.3f;

        /// <summary>
        /// The valley's path below a dam (issue #582: a real dam's irrigation canal follows it), the way a break's
        /// wave would go: from just below the wall along the lowest neighbouring ground, away from the reservoir,
        /// a point every <paramref name="spacingM"/> for <paramref name="lengthM"/> or to the map's edge. World X/Z.
        /// </summary>
        public static List<(float x, float z)> ValleyPath(Dam d, float lengthM, float spacingM, int samplesX, int samplesZ, float originX, float originZ,
            float cellSize, Func<int, int, float> ground)
        {
            var points = new List<(float x, float z)>();
            if (d == null || ground == null || samplesX < 2 || samplesZ < 2 || !(cellSize > 0)) return points;
            int Cell(float v, float origin, int n) => Math.Max(0, Math.Min(n - 1, (int)Math.Round((v - origin) / cellSize)));
            var wallSet = new HashSet<long>();
            foreach ((int i, int j) in d.Wall) wallSet.Add(((long)j << 32) | (uint)i);
            int ci = Cell(d.BedX - d.UpX * 2 * cellSize, originX, samplesX), cj = Cell(d.BedZ - d.UpZ * 2 * cellSize, originZ, samplesZ);
            var visited = new HashSet<long> { ((long)cj << 32) | (uint)ci };
            double along = 0, next = 0;
            for (int steps = 0; steps < 100_000 && along <= lengthM; steps++)
            {
                if (along >= next)
                {
                    points.Add((originX + ci * cellSize, originZ + cj * cellSize));
                    next = along + Math.Max(cellSize, spacingM);
                }

                int bi = -1, bj = -1;
                float best = float.MaxValue;
                for (int dj = -1; dj <= 1; dj++)
                {
                    for (int di = -1; di <= 1; di++)
                    {
                        if (di == 0 && dj == 0) continue;
                        int ni = ci + di, nj = cj + dj;
                        if (ni < 0 || nj < 0 || ni >= samplesX || nj >= samplesZ) continue;
                        long key = ((long)nj << 32) | (uint)ni;
                        if (visited.Contains(key) || wallSet.Contains(key)) continue;
                        float x = originX + ni * cellSize - d.BedX, z = originZ + nj * cellSize - d.BedZ;
                        if (x * d.UpX + z * d.UpZ > 0 && x * x + z * z < 1000f * 1000f) continue;   // not back into the reservoir
                        float g = ground(ni, nj);
                        if (g < best)
                        {
                            best = g;
                            bi = ni;
                            bj = nj;
                        }
                    }
                }

                if (bi < 0) break;
                along += (bi != ci && bj != cj ? Math.Sqrt(2) : 1) * cellSize;
                ci = bi;
                cj = bj;
                visited.Add(((long)cj << 32) | (uint)ci);
                if (ci == 0 || cj == 0 || ci == samplesX - 1 || cj == samplesZ - 1)
                {
                    points.Add((originX + ci * cellSize, originZ + cj * cellSize));
                    break;
                }
            }

            return points;
        }

        /// <summary>The breach's peak outflow, m³/s, for the water held and its height above the bed.</summary>
        public static double PeakOutflowM3s(DamType type, double volumeM3, double headM)
        {
            double q = 0.607 * Math.Pow(Math.Max(0, volumeM3), 0.295) * Math.Pow(Math.Max(0, headM), 1.24);
            return type == DamType.Gravity || type == DamType.Arch ? 2 * q : q;
        }

        /// <summary>
        /// The wave a break of dam <paramref name="d"/> holding <paramref name="volumeM3"/>
        /// with its water at <paramref name="level"/> would send down the
        /// valley, on a grid read with <paramref name="ground"/>; starting at
        /// <paramref name="nowMs"/>. No bodies are made until it is stepped.
        /// </summary>
        public static DamBreakWave Plan(Dam d, double volumeM3, float level, DamFailureCause cause, long nowMs,
            int samplesX, int samplesZ, float originX, float originZ, float cellSize, Func<int, int, float> ground)
        {
            double head = Math.Max(0.5, level - d.BedLevel);
            var wave = new DamBreakWave
            {
                DamId = d.Id, Type = d.Type, Cause = cause, StartMs = nowMs, VolumeM3 = Math.Max(0, volumeM3), X = d.BedX, Z = d.BedZ,
                Warned = d.Safety?.WarningPlan ?? false,
            };
            wave.Wall.AddRange(d.Wall);
            wave.PeakM3s = PeakOutflowM3s(d.Type, wave.VolumeM3, head);
            wave.DurationS = wave.PeakM3s > 1e-9 ? 2 * wave.VolumeM3 / wave.PeakM3s : 0;
            wave.RiseS = 600 + 0.25 * wave.DurationS;
            wave.RecedeS = Math.Max(3 * 3_600d, 2 * wave.DurationS);
            if (wave.VolumeM3 <= 0) return wave;

            double d0 = Math.Max(0.5, Math.Min(Math.Max(1, 0.7 * head), 0.35 * Math.Pow(wave.PeakM3s, 0.4)));
            double fade = 1500 + 1000 * Math.Pow(wave.VolumeM3 / 1e6, 1 / 3d);

            int Cell(float v, float origin, int n) => Math.Max(0, Math.Min(n - 1, (int)Math.Round((v - origin) / cellSize)));
            var wallSet = new HashSet<long>();
            foreach ((int i, int j) in d.Wall) wallSet.Add(((long)j << 32) | (uint)i);

            // Start just below the wall, then follow the lowest ground away from the reservoir.
            int ci = Cell(d.BedX - d.UpX * 2 * cellSize, originX, samplesX), cj = Cell(d.BedZ - d.UpZ * 2 * cellSize, originZ, samplesZ);
            var visited = new HashSet<long> { ((long)cj << 32) | (uint)ci };
            double along = 0, nextStation = 0;
            for (int steps = 0; steps < 100_000; steps++)
            {
                float depth = (float)(d0 * Math.Exp(-along / fade));
                if (depth < MinDepthM || along > MaxLengthM) break;
                if (along >= nextStation)
                {
                    int radius = Math.Max(2, (int)Math.Ceiling(Math.Max(150, Math.Min(600, depth * 40)) / cellSize));
                    wave.Stations.Add(new DamBreakStation
                    {
                        X = originX + ci * cellSize, Z = originZ + cj * cellSize, I = ci, J = cj, Ground = ground(ci, cj), DistanceM = (float)along,
                        DepthM = depth, ArrivalS = along / WaveSpeedMs, Radius = radius,
                    });
                    nextStation = along + StationSpacingM;
                }

                int bi = -1, bj = -1;
                float best = float.MaxValue;
                for (int dj = -1; dj <= 1; dj++)
                {
                    for (int di = -1; di <= 1; di++)
                    {
                        if (di == 0 && dj == 0) continue;
                        int ni = ci + di, nj = cj + dj;
                        if (ni < 0 || nj < 0 || ni >= samplesX || nj >= samplesZ) continue;
                        long key = ((long)nj << 32) | (uint)ni;
                        if (visited.Contains(key) || wallSet.Contains(key)) continue;
                        float x = originX + ni * cellSize - d.BedX, z = originZ + nj * cellSize - d.BedZ;
                        if (x * d.UpX + z * d.UpZ > 0 && x * x + z * z < 1000f * 1000f) continue;   // not back into the reservoir
                        float g = ground(ni, nj);
                        if (g < best)
                        {
                            best = g;
                            bi = ni;
                            bj = nj;
                        }
                    }
                }

                if (bi < 0) break;
                along += (bi != ci && bj != cj ? Math.Sqrt(2) : 1) * cellSize;
                ci = bi;
                cj = bj;
                visited.Add(((long)cj << 32) | (uint)ci);
                if (ci == 0 || cj == 0 || ci == samplesX - 1 || cj == samplesZ - 1)
                {
                    // The map's edge: one last station there.
                    float last = (float)(d0 * Math.Exp(-along / fade));
                    if (last >= MinDepthM && along - (nextStation - StationSpacingM) > cellSize)
                    {
                        wave.Stations.Add(new DamBreakStation
                        {
                            X = originX + ci * cellSize, Z = originZ + cj * cellSize, I = ci, J = cj, Ground = ground(ci, cj), DistanceM = (float)along,
                            DepthM = last, ArrivalS = along / WaveSpeedMs,
                            Radius = Math.Max(2, (int)Math.Ceiling(Math.Max(150, Math.Min(600, last * 40)) / cellSize)),
                        });
                    }

                    break;
                }
            }

            return wave;
        }
    }

    /// <summary>What happened to a dam's safety at a step (issue #401), for notices.</summary>
    public enum DamSafetyEventKind : byte
    {
        /// <summary>Water began to go over the crest.</summary>
        Overtopping = 1,

        /// <summary>The dam broke (<see cref="DamSafetyEvent.Wave"/>).</summary>
        Broke = 2,

        /// <summary>An inspection was made (<see cref="DamSafetyEvent.Cents"/>, repairs included).</summary>
        Inspected = 3,

        /// <summary>A landslide into the reservoir sent a wave over the crest, and the dam held (<see cref="DamSafetyEvent.WaveM"/>).</summary>
        SlideWave = 4,

        /// <summary>The gates opened ahead of a flood (<see cref="DamSafetyEvent.FlowM3s"/>: what they let down the river).</summary>
        GatesOpened = 5,
    }

    public struct DamSafetyEvent
    {
        public DamSafetyEventKind Kind;
        public int DamId;
        public DamType Type;
        public float X, Z;
        public long Cents;
        public DamBreakWave Wave;

        /// <summary>A landslide's wave: how high it went over the crest, metres (<see cref="DamSafetyEventKind.SlideWave"/>).</summary>
        public float WaveM;

        /// <summary>What the gates let down ahead of a flood, m³/s (<see cref="DamSafetyEventKind.GatesOpened"/>).</summary>
        public double FlowM3s;
    }

    /// <summary>
    /// The safety of a game's dams (issue #401): each dam's spillway sized
    /// for a design flood, floods routed through its reservoir (see
    /// <see cref="DamSafety.Route"/>), overtopping, the wall's condition as
    /// it ages and its inspections, the chance of a break rising with poor
    /// condition and overtopping (embankments wear away and break; concrete
    /// usually holds), and dam breaks: the dam and its reservoir go and the
    /// water goes down the valley as a <see cref="DamBreakWave"/>. Chance is
    /// a seeded hash of the dam and the time, so the same game runs the same
    /// way. Next to <see cref="DamWorks"/>, which it does not save; saved by
    /// <c>utilities.dam-safety</c> (<see cref="Write"/>).
    /// </summary>
    public sealed class DamSafetyWorks
    {
        const byte FormatVersion = 4;

        /// <summary>Dams do not fail by themselves (the game's choice, <c>GameSetup.DisasterKinds</c>). Not saved: set from the setup by the session.</summary>
        public bool NoFailures { get; set; }

        /// <summary>The save format (<see cref="Write"/>): 2 adds each dam's last landslide wave (issue #584); 3 its spillway gates and how they are worked; 4 the valley's release and failing alerts (<see cref="DamAlerts"/>). Older formats read as none and ungated.</summary>
        public const int SaveFormat = FormatVersion;

        /// <summary>A wall's condition falls this much a year, thousandths (three times as fast with inspections overdue).</summary>
        public static double AgeingPermillePerYear(DamType type) => type switch
        {
            DamType.Embankment => 6,
            DamType.Weir => 5,
            _ => 4,
        };

        /// <summary>Chance of a break each year in good condition, from failure statistics (ICOLD): embankments about twice concrete's.</summary>
        public static double BaseFailurePerYear(DamType type) => type == DamType.Embankment ? 2e-5 : 1e-5;

        /// <summary>Poor condition makes a break more likely: 1 when new, about 126 times at half, 1 000 at nothing.</summary>
        public static double ConditionFactor(double conditionPermille)
        {
            double worn = 1 - Math.Max(0, Math.Min(1000, conditionPermille)) / 1000d;
            return 1 + 1000 * worn * worn * worn;
        }

        /// <summary>An embankment overtopped <paramref name="depthM"/> deep washes away in this many seconds: about 3 hours at 30 cm in good condition, half an hour at a metre.</summary>
        public static double BreachSeconds(double depthM, double conditionPermille, double resistance) =>
            3 * 3_600d * Math.Pow(0.3 / Math.Max(0.01, depthM), 1.5) * (0.3 + 0.7 * conditionPermille / 1000d) * resistance;

        /// <summary>Chance an hour that a concrete wall overtopped <paramref name="depthM"/> deep fails (it usually holds): 0.8 % an hour at 2 m.</summary>
        public static double ConcreteOvertopPerHour(double depthM, double conditionPermille) =>
            0.002 * depthM * depthM / (0.3 + 0.7 * conditionPermille / 1000d);

        /// <summary>An inspection costs this share of what the dam cost, thousandths, but at least 20 000 EUR (cents).</summary>
        public const int InspectionPermilleOfCost = 2;
        public const long MinInspectionCents = 2_000_000;

        /// <summary>Repairs cost this share of the dam's cost for the whole of its condition, thousandths.</summary>
        public const int RepairPermilleOfCost = 250;

        /// <summary>Sirens and the evacuation plan cost this share of the dam's cost a year, thousandths.</summary>
        public const double WarningPermilleOfCostPerYear = 0.5;

        /// <summary>The seed of the game's chances (saved).</summary>
        public ulong Seed = 401;

        readonly SortedDictionary<int, DamSafety> m_ByDam = new SortedDictionary<int, DamSafety>();
        readonly List<DamBreakWave> m_Waves = new List<DamBreakWave>();
        readonly List<DamSafetyEvent> m_Events = new List<DamSafetyEvent>();

        public IEnumerable<DamSafety> All => m_ByDam.Values;

        public IReadOnlyList<DamBreakWave> Waves => m_Waves;

        /// <summary>What happened since <see cref="TakeEvents"/> was last called.</summary>
        public IReadOnlyList<DamSafetyEvent> Events => m_Events;

        /// <summary>Goes up when a dam breaks or a wave ends.</summary>
        public uint Revision { get; private set; }

        public DamSafety Of(int damId) => m_ByDam.TryGetValue(damId, out DamSafety s) ? s : null;

        public List<DamSafetyEvent> TakeEvents()
        {
            var list = new List<DamSafetyEvent>(m_Events);
            m_Events.Clear();
            return list;
        }

        /// <summary>
        /// Links each dam to its safety (<see cref="Dam.Safety"/>), making one
        /// with the spillway sized for the default rarity for a dam that has
        /// none (a new dam, or an older save); forgets dams that are gone.
        /// <paramref name="river"/> gives a dam's mean flow (m³/s) and
        /// catchment (m², 0 unknown). Call before <see cref="DamWorks.Step"/>.
        /// </summary>
        public void Attach(DamWorks works, Func<Dam, (double mean, double catchment)> river)
        {
            var alive = new HashSet<int>();
            foreach (Dam d in works.Dams)
            {
                alive.Add(d.Id);
                if (!m_ByDam.TryGetValue(d.Id, out DamSafety s))
                {
                    s = new DamSafety(d.Id) { Resistance = 0.6 + 0.8 * Chance(d.Id, 0, 1) };
                    (double mean, double catchment) = river != null ? river(d) : (d.StandInMeanM3s, 0d);
                    Size(s, d, DamFloodDesign.DefaultReturnYears(d.Type, d.Large), mean, catchment);
                    m_ByDam[d.Id] = s;
                }

                d.Safety = s;
            }

            if (alive.Count == m_ByDam.Count) return;
            var gone = new List<int>();
            foreach (int id in m_ByDam.Keys)
            {
                if (!alive.Contains(id)) gone.Add(id);
            }

            foreach (int id in gone) m_ByDam.Remove(id);
        }

        /// <summary>
        /// Sizes a new dam's spillway as its builder chose (issue #584): for the flood of <paramref name="years"/>
        /// (0, or not one of <see cref="DamFloodDesign.ReturnPeriods"/>: the type's default), with gates or not
        /// (a weir, which is overtopped by design, never has them), worked by <paramref name="mode"/>.
        /// </summary>
        public static void Configure(DamSafety s, Dam d, int years, bool gated, DamGateMode mode, double meanM3s, double catchmentM2)
        {
            if (s == null || d == null) return;
            Size(s, d, DamFloodDesign.IsReturnPeriod(years) ? years : DamFloodDesign.DefaultReturnYears(d.Type, d.Large), meanM3s, catchmentM2);
            s.Gated = gated && !s.Unlimited;
            s.GateMode = s.Gated ? mode : DamGateMode.RuleCurve;
        }

        /// <summary>Sizes (or re-sizes) a dam's spillway for the flood of <paramref name="years"/> at a river of this mean flow and catchment.</summary>
        public static void Size(DamSafety s, Dam d, int years, double meanM3s, double catchmentM2)
        {
            if (double.IsNaN(meanM3s) || meanM3s < 0) meanM3s = d.StandInMeanM3s;
            if (!(catchmentM2 > 0)) catchmentM2 = 0;
            s.ReturnYears = Math.Max(2, years);
            s.MeanM3s = meanM3s;
            s.CatchmentM2 = catchmentM2;
            s.DesignPeakM3s = DamFloodDesign.PeakM3s(meanM3s, catchmentM2, s.ReturnYears);
            s.SpillwayM3s = s.DesignPeakM3s;
            s.DesignHeadM = DamFloodDesign.DesignHeadM(d.CrestLevel - d.FullLevel);
            s.Unlimited = d.Type == DamType.Weir || d.CrestLevel - d.FullLevel <= 0.01f;
            s.OutletM3s = DamFloodDesign.OutletM3s(meanM3s, d.FullVolumeM3 > 0 ? d.FullVolumeM3 : 0);
            s.InspectionYears = d.Large ? 5 : 10;
        }

        /// <summary>
        /// Moves the dams' safety on after their water account
        /// (<see cref="DamWorks.Step"/>) to <paramref name="nowMs"/>: ageing,
        /// inspections when due, overtopping and the chance of a break; then
        /// the waves of dams that broke. <paramref name="ground"/> reads the
        /// grid of <paramref name="water"/>; <paramref name="released"/> hears
        /// of dams that broke (as <see cref="DamWorks.Remove"/>'s);
        /// <paramref name="surge"/> is told what each wave's breach lets into
        /// the river below (NaN once it is over).
        /// </summary>
        public void Step(DamWorks works, long nowMs, double seconds, PlayWater water, Func<int, int, float> ground,
            Action<Dam> released = null, Action<DamBreakWave, double> surge = null)
        {
            if (seconds < 0) seconds = 0;
            double years = seconds / (365.25 * 86_400d);
            long day = Calendar.GameCalendar.DayNumber(nowMs);
            List<(Dam dam, DamFailureCause cause)> breaks = null;
            foreach (Dam d in works.Dams)
            {
                DamSafety s = d.Safety;
                if (s == null || !d.Built || seconds <= 0) continue;
                if (s.BuiltDay == long.MinValue)
                {
                    s.BuiltDay = day;
                    s.InspectedDay = day;
                }

                s.OutletM3s = Math.Max(s.OutletM3s, DamFloodDesign.OutletM3s(s.MeanM3s, d.FullVolumeM3));   // once the reservoir's size is known

                // Ageing, faster with inspections overdue; the warning plan's upkeep.
                s.Condition -= AgeingPermillePerYear(d.Type) * (s.Overdue(day) ? 3 : 1) * years;
                if (s.WarningPlan) s.PendingCents += (long)Math.Round(d.CostCents * WarningPermilleOfCostPerYear / 1000d * years);
                if (s.Inspections && s.OvertopM <= 0 && s.InspectionDue(day)) Inspect(s, d, day);

                // The flood: peaks in and out, the spillway overloaded, overtopping.
                if (d.InflowM3s > s.PeakInM3s) s.PeakInM3s = d.InflowM3s;
                if (d.ReleaseM3s > s.PeakOutM3s) s.PeakOutM3s = d.ReleaseM3s;

                // The gates opened ahead of a flood (#584): said once a flood, so the valley below hears of the release.
                if (s.AheadM3s > 0 && !s.AheadNoticed)
                {
                    s.AheadNoticed = true;
                    m_Events.Add(new DamSafetyEvent { Kind = DamSafetyEventKind.GatesOpened, DamId = d.Id, Type = d.Type, X = d.BedX, Z = d.BedZ, FlowM3s = d.ReleaseM3s });
                }

                if (s.OvertopM > 0)
                {
                    if (!s.OvertopNoticed)
                    {
                        s.OvertopNoticed = true;
                        Post(DamSafetyEventKind.Overtopping, d, 0, null);
                    }

                    if (d.Type == DamType.Embankment)
                    {
                        s.ErosionPermille += 1000 * s.OvertopSeconds / BreachSeconds(s.OvertopM, s.Condition, s.Resistance);
                        if (s.ErosionPermille >= 1000) (breaks ??= new List<(Dam, DamFailureCause)>()).Add((d, DamFailureCause.Overtopping));
                    }
                    else if (!s.Unlimited)
                    {
                        double p = 1 - Math.Exp(-ConcreteOvertopPerHour(s.OvertopM, s.Condition) * s.OvertopSeconds / 3_600d);
                        if (Chance(d.Id, nowMs, 2) < p) (breaks ??= new List<(Dam, DamFailureCause)>()).Add((d, DamFailureCause.Overtopping));
                    }

                    continue;
                }

                if (s.OvertopNoticed)
                {
                    s.OvertopNoticed = false;
                    s.InspectNow = true;   // looked over once the water is down
                }

                // Old age and poor upkeep.
                double chance = BaseFailurePerYear(d.Type) * ConditionFactor(s.Condition) * years;
                if (Chance(d.Id, nowMs, 3) < chance) (breaks ??= new List<(Dam, DamFailureCause)>()).Add((d, DamFailureCause.Condition));
            }

            if (breaks != null)
            {
                foreach ((Dam d, DamFailureCause cause) in breaks) Break(works, d, cause, nowMs, water, ground, released);
            }

            for (int k = m_Waves.Count - 1; k >= 0; k--)
            {
                DamBreakWave wave = m_Waves[k];
                wave.Step(nowMs, water);
                if (wave.Over(nowMs))
                {
                    m_Waves.RemoveAt(k);
                    surge?.Invoke(wave, double.NaN);
                    Revision++;
                }
                else
                {
                    surge?.Invoke(wave, wave.OutflowM3s(nowMs));
                }
            }
        }

        void Inspect(DamSafety s, Dam d, long day)
        {
            long cents = Math.Max(MinInspectionCents, d.CostCents * InspectionPermilleOfCost / 1000);
            double ageYears = s.BuiltDay == long.MinValue ? 0 : (day - s.BuiltDay) / 365.25;
            double ceiling = Math.Max(600, 1000 - 2 * ageYears);   // a wall never quite comes back as new
            double repair = Math.Max(0, ceiling - s.Condition);
            cents += (long)Math.Round(d.CostCents * (RepairPermilleOfCost / 1000d) * repair / 1000d);
            s.Condition = Math.Max(s.Condition, ceiling);
            s.ErosionPermille = 0;
            s.InspectedDay = day;
            s.InspectNow = false;
            s.PendingCents += cents;
            Post(DamSafetyEventKind.Inspected, d, cents, null);
        }

        /// <summary>
        /// Breaks a dam now (god mode, a scenario, an earthquake, or the
        /// step's own chances): the dam and its reservoir go
        /// (<see cref="DamWorks.Break"/>) and the water held goes down the
        /// valley as a wave. Null when the dam is not built.
        /// </summary>
        public DamBreakWave Break(DamWorks works, Dam d, DamFailureCause cause, long nowMs, PlayWater water, Func<int, int, float> ground,
            Action<Dam> released = null)
        {
            if (d == null || !d.Built || works.Get(d.Id) != d) return null;
            // Dam breaks switched off in this game (#765): only one set off by hand or by a script happens.
            if (NoFailures && cause != DamFailureCause.Triggered) return null;
            WaterBody body = d.BodyId != 0 ? water.Get(d.BodyId) : null;
            DamSafety s = d.Safety ?? Of(d.Id);
            float level = (body?.Level ?? d.BedLevel) + (float)(s?.HeadM ?? 0);
            DamBreakWave wave = DamBreakPlanner.Plan(d, d.VolumeM3, level, cause, nowMs, water.SamplesX, water.SamplesZ, water.OriginX, water.OriginZ,
                water.CellSize, ground);
            works.Break(d.Id, water, released);
            m_ByDam.Remove(d.Id);
            d.Safety = null;
            m_Waves.Add(wave);
            Revision++;
            Post(DamSafetyEventKind.Broke, d, 0, wave);
            return wave;
        }

        /// <summary>What a break of a dam would flood now (the map of the area below), or null when it holds no water.</summary>
        public static DamBreakWave Preview(Dam d, PlayWater water, Func<int, int, float> ground)
        {
            if (d == null || !d.Built || d.VolumeM3 <= 0) return null;
            WaterBody body = d.BodyId != 0 ? water.Get(d.BodyId) : null;
            float level = body?.Level ?? d.FullLevel;
            return DamBreakPlanner.Plan(d, d.VolumeM3, level, DamFailureCause.None, 0, water.SamplesX, water.SamplesZ, water.OriginX, water.OriginZ,
                water.CellSize, ground);
        }

        /// <summary>
        /// The chance a dam breaks in an earthquake shaking it with a peak
        /// ground acceleration of <paramref name="pgaG"/> (in g; the hook for
        /// #346): none below what it was built for (0.05 g before 1930, 0.15 g
        /// until 1975, 0.3 g since; concrete half as much again, an arch twice),
        /// rising with the excess and with poor condition.
        /// </summary>
        public static double EarthquakeChance(Dam d, double pgaG, double conditionPermille)
        {
            int year = Calendar.GameCalendar.ToDate(d.StartMs).Year;
            double design = year < 1930 ? 0.05 : year < 1975 ? 0.15 : 0.3;
            design *= d.Type == DamType.Arch ? 2 : d.Type == DamType.Gravity ? 1.5 : 1;
            double excess = pgaG / design - 1;
            if (excess <= 0) return 0;
            return Math.Min(0.9, 0.3 * excess * (1.5 - 0.5 * Math.Max(0, Math.Min(1000, conditionPermille)) / 1000d));
        }

        /// <summary>Shakes every built dam (an earthquake, #346): <paramref name="pgaAt"/> gives the peak ground acceleration at each, g. The waves of those that broke.</summary>
        public List<DamBreakWave> Shake(DamWorks works, long nowMs, Func<Dam, double> pgaAt, PlayWater water, Func<int, int, float> ground,
            Action<Dam> released = null)
        {
            var broke = new List<DamBreakWave>();
            var hit = new List<Dam>();
            foreach (Dam d in works.Dams)
            {
                if (!d.Built) continue;
                double chance = EarthquakeChance(d, pgaAt(d), (d.Safety ?? Of(d.Id))?.Condition ?? 1000);
                if (Chance(d.Id, nowMs, 4) < chance) hit.Add(d);
            }

            foreach (Dam d in hit)
            {
                DamBreakWave w = Break(works, d, DamFailureCause.Earthquake, nowMs, water, ground, released);
                if (w != null) broke.Add(w);
            }

            return broke;
        }

        /// <summary>The highest impulse wave a landslide raises at a wall, metres (Vajont 1963: about 250 m above the lake).</summary>
        public const double MaxSlideWaveM = 250;

        /// <summary>How long a landslide's wave goes over the crest, seconds: a surge of a few minutes, not a flood.</summary>
        public const double SlideWaveSeconds = 600;

        /// <summary>
        /// The impulse wave a landslide of <paramref name="slideM3"/> into a reservoir of <paramref name="areaM2"/>
        /// raises at the wall, metres: twice the depth the earth would make if spread over the lake (the wave
        /// runs up the wall), <see cref="MaxSlideWaveM"/> at most. Vajont: 270 million m³ into a lake of about
        /// 2.5 km² gives some 220 m (the wave went about 250 m up); a thousand m³ into a lake of 1 km² is 2 mm.
        /// </summary>
        public static double SlideWaveM(double slideM3, double areaM2)
        {
            if (!(slideM3 > 0) || !(areaM2 > 0)) return 0;
            return Math.Min(MaxSlideWaveM, 2 * slideM3 / areaM2);
        }

        /// <summary>
        /// A landslide of <paramref name="slideM3"/> of earth into a dam's reservoir (issue #584,
        /// <see cref="DamFailureCause.Landslide"/>): its wave (<see cref="SlideWaveM"/>) above the water
        /// goes over the crest by what it exceeds the freeboard. An embankment overtopped by it washes
        /// away when its breach time (<see cref="BreachSeconds"/>) is shorter than the surge
        /// (<see cref="SlideWaveSeconds"/>), and wears by the share it is not; a concrete wall fails by
        /// the chance of <see cref="ConcreteOvertopPerHour"/> over the surge (Vajont's arch held).
        /// Returns the wave of the break, or null when the dam held (a <see cref="DamSafetyEventKind.SlideWave"/>
        /// event when the wave went over) or the earth missed the water. The earth's volume is not taken
        /// off the reservoir's room.
        /// </summary>
        public DamBreakWave Slide(DamWorks works, Dam d, double slideM3, long nowMs, PlayWater water, Func<int, int, float> ground,
            Action<Dam> released = null)
        {
            if (d == null || !d.Built || works.Get(d.Id) != d || !(slideM3 > 0)) return null;
            WaterBody body = d.BodyId != 0 ? water.Get(d.BodyId) : null;
            if (body == null || d.VolumeM3 <= 0) return null;
            double waveM = SlideWaveM(slideM3, body.Area);
            double overM = waveM - Math.Max(0, d.CrestLevel - body.Level);
            if (overM <= 0) return null;

            DamSafety s = d.Safety ?? Of(d.Id);
            double condition = s?.Condition ?? 1000;
            bool breaks;
            if (d.Type == DamType.Embankment)
            {
                double share = SlideWaveSeconds / BreachSeconds(overM, condition, s?.Resistance ?? 1);
                if (s != null && share < 1) s.ErosionPermille = Math.Min(999, s.ErosionPermille + 1000 * share);
                breaks = share >= 1 || (s != null && s.ErosionPermille >= 999);
            }
            else
            {
                double p = d.Type == DamType.Weir ? 0 : 1 - Math.Exp(-ConcreteOvertopPerHour(overM, condition) * SlideWaveSeconds / 3_600d);
                breaks = Chance(d.Id, nowMs, 5) < p;
            }

            if (breaks) return Break(works, d, DamFailureCause.Landslide, nowMs, water, ground, released);
            if (s != null)
            {
                s.InspectNow = true;   // looked over after the wave
                s.SlideWaveM = overM;
                s.SlideDay = Calendar.GameCalendar.DayNumber(nowMs);
            }

            m_Events.Add(new DamSafetyEvent { Kind = DamSafetyEventKind.SlideWave, DamId = d.Id, Type = d.Type, X = d.BedX, Z = d.BedZ, WaveM = (float)overM });
            return null;
        }

        /// <summary>The play-time flood surface a dam break's wave stands at on sample (i, j), NaN where none does.</summary>
        public static float WaveSurfaceAt(PlayWater water, int i, int j)
        {
            int id = water.BodyAt(i, j);
            if (id == 0) return float.NaN;
            WaterBody body = water.Get(id);
            return body != null && body.Kind == WaterBodyKind.Flood ? body.Level : float.NaN;
        }

        /// <summary>Takes in the inspections, repairs and warning plans owed since the last call, for the dams <paramref name="counts"/> says (null: all), cents; the others' are forgotten (the state pays them).</summary>
        public long TakeCosts(Func<int, bool> counts = null)
        {
            long sum = 0;
            foreach (DamSafety s in m_ByDam.Values)
            {
                if (counts == null || counts(s.DamId)) sum += s.PendingCents;
                s.PendingCents = 0;
            }

            return sum;
        }

        void Post(DamSafetyEventKind kind, Dam d, long cents, DamBreakWave wave) =>
            m_Events.Add(new DamSafetyEvent { Kind = kind, DamId = d.Id, Type = d.Type, X = d.BedX, Z = d.BedZ, Cents = cents, Wave = wave });

        /// <summary>A uniform number in [0, 1) from the seed, a dam, a time and a purpose: the same game draws the same.</summary>
        double Chance(int damId, long nowMs, int salt)
        {
            ulong x = Seed ^ ((ulong)(uint)damId * 0x9E3779B97F4A7C15UL) ^ ((ulong)nowMs * 0xBF58476D1CE4E5B9UL) ^ ((ulong)salt * 0x94D049BB133111EBUL);
            x ^= x >> 30;
            x *= 0xBF58476D1CE4E5B9UL;
            x ^= x >> 27;
            x *= 0x94D049BB133111EBUL;
            x ^= x >> 31;
            return (x >> 11) * (1.0 / (1UL << 53));
        }

        /// <summary>No dams, no waves (a new game); the waves' water is taken away.</summary>
        public void Clear(PlayWater water = null)
        {
            foreach (DamBreakWave w in m_Waves) w.Clear(water);
            m_ByDam.Clear();
            m_Waves.Clear();
            m_Events.Clear();
            m_ClosedRoads.Clear();
            Revision++;
        }

        // ------------------------------------------------------------------ roads closed ahead of a flood (#584)

        readonly List<(float x, float z)> m_ClosedRoads = new List<(float x, float z)>();

        /// <summary>
        /// The roads closed ahead of a dam's flood (issue #584, <see cref="DamAlerts.ClosingCircles"/>): each road
        /// segment's middle, sorted. The lane network leaves them out until they open again. Saved from format 4.
        /// </summary>
        public IReadOnlyList<(float x, float z)> ClosedRoads => m_ClosedRoads;

        /// <summary>Sets the roads closed (their middles, any order); returns whether that changed anything.</summary>
        public bool SetClosedRoads(List<(float x, float z)> middles)
        {
            middles ??= new List<(float x, float z)>();
            middles.Sort((a, b) => a.x != b.x ? a.x.CompareTo(b.x) : a.z.CompareTo(b.z));
            bool same = middles.Count == m_ClosedRoads.Count;
            for (int k = 0; same && k < middles.Count; k++) same = middles[k].Equals(m_ClosedRoads[k]);
            if (same) return false;
            m_ClosedRoads.Clear();
            m_ClosedRoads.AddRange(middles);
            return true;
        }

        // ------------------------------------------------------------------ saving

        public void Write(BinaryWriter w)
        {
            w.Write(FormatVersion);
            w.Write(Seed);
            w.Write(m_ByDam.Count);
            foreach (DamSafety s in m_ByDam.Values) s.Write(w);
            w.Write(m_Waves.Count);
            foreach (DamBreakWave wave in m_Waves) wave.Write(w);
            w.Write(m_ClosedRoads.Count);   // format 4 (issue #584)
            foreach ((float x, float z) in m_ClosedRoads)
            {
                w.Write(x);
                w.Write(z);
            }
        }

        /// <summary>Reads what <see cref="Write"/> wrote. The dams link up again at the next <see cref="Attach"/>.</summary>
        public void Read(BinaryReader r)
        {
            byte version = r.ReadByte();
            if (version > FormatVersion) throw new InvalidDataException("Dam safety format " + version + " is newer than this game reads");
            m_ByDam.Clear();
            m_Waves.Clear();
            m_Events.Clear();
            Seed = r.ReadUInt64();
            int n = r.ReadInt32();
            for (int k = 0; k < n; k++)
            {
                DamSafety s = DamSafety.Read(r, version);
                m_ByDam[s.DamId] = s;
            }

            int waves = r.ReadInt32();
            for (int k = 0; k < waves; k++) m_Waves.Add(DamBreakWave.Read(r));
            m_ClosedRoads.Clear();
            if (version >= 4)
            {
                int closed = r.ReadInt32();
                if (closed < 0 || closed > 1_000_000) throw new InvalidDataException("The roads closed ahead of a dam's flood are damaged.");
                for (int k = 0; k < closed; k++) m_ClosedRoads.Add((r.ReadSingle(), r.ReadSingle()));
            }

            Revision++;
        }
    }

    /// <summary>What a dam told the valley below (issue #584, <see cref="DamAlerts.Step"/>), for notices.</summary>
    public enum DamAlertKind : byte
    {
        /// <summary>A large release is coming down the river: an alert zone along its banks.</summary>
        Release = 1,

        /// <summary>The release is back to what the river carries: the alert is lifted.</summary>
        ReleaseOver = 2,

        /// <summary>The dam is failing: the valley a break's wave would take is evacuated.</summary>
        Failing = 3,

        /// <summary>The dam held and the water is back under the crest: the evacuation is lifted.</summary>
        FailingOver = 4,

        /// <summary>Tomorrow's rain makes a large release likely: the valley is told a day ahead.</summary>
        Forecast = 5,
    }

    public struct DamAlertEvent
    {
        public DamAlertKind Kind;
        public int DamId;
        public DamType Type;
        public float X, Z;

        /// <summary>The release expected below, m³/s, and how many times the river's mean flow it is.</summary>
        public double FlowM3s, TimesMean;

        /// <summary>How far down the valley the zone reaches, metres; its id in the evacuation (0: none ordered).</summary>
        public float LengthM;
        public int ZoneId;
    }

    /// <summary>
    /// The valley below a dam warned before the water comes (issue #584):
    /// <list type="bullet">
    /// <item><b>Release warnings.</b> When a dam is about to let a large flow
    /// down the river (<see cref="LargeReleaseTimesMean"/> times its mean or
    /// more, or a flood that big coming into a reservoir that is all but full,
    /// so it must pass it on), a notice and an alert zone along the banks below
    /// (<see cref="ReleaseZone"/>: the first <see cref="ReleaseZoneM"/> of the
    /// path the valley's lowest ground takes, as wide as the water over the
    /// banks), heard by the alerts' share; lifted once the release falls under
    /// <see cref="ReleaseClearTimesMean"/> times the mean.</item>
    /// <item><b>Dam-break evacuation.</b> When a dam is failing (an embankment
    /// overtopped and wearing away past <see cref="FailingErosionPermille"/>, a
    /// concrete wall with <see cref="FailingOvertopM"/> of water over its
    /// crest), the whole valley a break's wave would flood is evacuated
    /// (<see cref="FailingZone"/>): everyone hears it with the dam's sirens and
    /// warning plan, the alerts' share without. Lifted when the water is back
    /// under the crest and the dam held, or once a break's wave has passed.</item>
    /// </list>
    /// Zones go through the city's evacuation (<see cref="People.EvacuationLedger"/>,
    /// as a warning's, with ids of their own: <see cref="IsDamZone"/>). Pure and
    /// deterministic: dams in id order; what was said is kept with each dam's
    /// safety (<see cref="DamSafety.ReleaseAlert"/>, <see cref="DamSafety.FailingAlert"/>).
    /// </summary>
    public static class DamAlerts
    {
        /// <summary>A release this many times the river's mean flow is large: the banks below are warned.</summary>
        public const double LargeReleaseTimesMean = 3;

        /// <summary>The alert is lifted once the release falls under this many times the mean.</summary>
        public const double ReleaseClearTimesMean = 2;

        /// <summary>A reservoir at least this full (thousandths) must pass on a flood coming in: warned before it does.</summary>
        public const int ForecastFullPermille = 970;

        /// <summary>The river keeps to its banks up to about this many times its mean flow.</summary>
        public const double BankfullTimesMean = 2;

        /// <summary>An embankment worn away this far (thousandths) by water over it is failing.</summary>
        public const double FailingErosionPermille = 250;

        /// <summary>A concrete wall with this much water over its crest, metres, is failing.</summary>
        public const double FailingOvertopM = 1;

        /// <summary>A release's alert zone reaches this far down the valley, metres.</summary>
        public const float ReleaseZoneM = 10_000f;

        /// <summary>A release's zone is at least and at most this wide either side, metres.</summary>
        public const float MinReleaseRadiusM = 100f, MaxReleaseRadiusM = 400f;

        /// <summary>Evacuation source ids of the dams' zones lie at or below this (the river floods' plains are -1000 and down, warnings' own ids positive).</summary>
        public const int ZoneIdBase = -1_000_000_000;

        public static int FailingZoneId(int damId) => ZoneIdBase - 2 * damId;

        public static int ReleaseZoneId(int damId) => ZoneIdBase - 2 * damId - 1;

        /// <summary>Whether an evacuation's source id is one of a dam's zones.</summary>
        public static bool IsDamZone(int sourceId) => sourceId <= ZoneIdBase;

        /// <summary>The dam a zone's source id belongs to, and whether it is the release's (else the failing dam's).</summary>
        public static int DamOf(int sourceId, out bool release)
        {
            long k = (long)ZoneIdBase - sourceId;
            release = (k & 1) != 0;
            return (int)(k >> 1);
        }

        static double MeanOf(Dam d, DamSafety s) => s != null && s.MeanM3s > 0 ? s.MeanM3s : d.StandInMeanM3s;

        /// <summary>What a dam is about to let down the river, m³/s: what it lets out now, or a flood coming into a reservoir all but full.</summary>
        public static double ExpectedReleaseM3s(Dam d)
        {
            if (d == null) return 0;
            double q = Math.Max(0, d.ReleaseM3s);
            if (d.FullPermille >= ForecastFullPermille) q = Math.Max(q, d.InflowM3s);
            return q;
        }

        /// <summary>Whether a dam's release is large (with the alert <paramref name="standing"/>, until it falls under <see cref="ReleaseClearTimesMean"/>).</summary>
        public static bool LargeRelease(Dam d, DamSafety s, bool standing)
        {
            if (d == null || s == null || !d.Built || s.Unlimited) return false;   // a weir passes the river as it comes
            double mean = MeanOf(d, s);
            if (!(mean > 0)) return false;
            return ExpectedReleaseM3s(d) >= (standing ? ReleaseClearTimesMean : LargeReleaseTimesMean) * mean;
        }

        /// <summary>Whether a dam is failing: an embankment overtopped and wearing away, a concrete wall deeply overtopped.</summary>
        public static bool Failing(Dam d, DamSafety s)
        {
            if (d == null || s == null || !d.Built || s.Unlimited || !(s.OvertopM > 0)) return false;
            return d.Type == DamType.Embankment ? s.ErosionPermille >= FailingErosionPermille : s.OvertopM >= FailingOvertopM;
        }

        /// <summary>How deep a release stands over the river's banks, metres (as a break's wave at its foot: 0.35 Q^0.4 of what the banks do not hold).</summary>
        public static double OverBankDepthM(double releaseM3s, double meanM3s)
        {
            double over = releaseM3s - BankfullTimesMean * Math.Max(0, meanM3s);
            return over > 0 ? 0.35 * Math.Pow(over, 0.4) : 0;
        }

        /// <summary>A release's alert zone: circles along the first <see cref="ReleaseZoneM"/> of the valley's path below the dam (<paramref name="path"/>'s stations), as wide as the water over the banks. Null without a path.</summary>
        public static EvacuationZoneSpec ReleaseZone(DamBreakWave path, double releaseM3s, double meanM3s)
        {
            if (path == null || path.Stations.Count == 0) return null;
            float radius = (float)Math.Max(MinReleaseRadiusM, Math.Min(MaxReleaseRadiusM, 60 + 40 * OverBankDepthM(releaseM3s, meanM3s)));
            var zone = new EvacuationZoneSpec { Reason = Translations.Mark("Dam release"), BroadcastOnly = true };
            foreach (DamBreakStation st in path.Stations)
            {
                if (st.DistanceM > ReleaseZoneM) break;
                zone.Circles.Add((st.X, st.Z, radius));
                zone.LengthM = st.DistanceM;
            }

            return zone.Circles.Count > 0 ? zone : null;
        }

        /// <summary>A failing dam's evacuation: the whole valley its break's wave would flood (<paramref name="path"/>, planned now), each station as wide as its flood. Null without a path.</summary>
        public static EvacuationZoneSpec FailingZone(DamBreakWave path, float cellSize, bool warningPlan)
        {
            if (path == null || path.Stations.Count == 0) return null;
            var zone = new EvacuationZoneSpec { Reason = Translations.Mark("Dam failing"), BroadcastOnly = !warningPlan };
            foreach (DamBreakStation st in path.Stations)
            {
                zone.Circles.Add((st.X, st.Z, Math.Max(100f, st.Radius * cellSize)));
                zone.LengthM = st.DistanceM;
            }

            return zone;
        }

        /// <summary>
        /// One look at every dam (after the safety's step): orders the zones newly needed
        /// (<paramref name="order"/> gets the zone and its source id, returns the zone's id or -1; null with no
        /// evacuation), and returns what to say. <paramref name="path"/> plans the valley's path below a dam (the
        /// map of what a break would flood); <paramref name="cellSize"/> is its grid's. Zones no longer needed are
        /// for <see cref="StillNeeded"/>.
        /// </summary>
        public static List<DamAlertEvent> Step(DamWorks works, Func<Dam, DamBreakWave> path, float cellSize, Func<EvacuationZoneSpec, int, int> order)
        {
            var events = new List<DamAlertEvent>();
            if (works == null) return events;
            foreach (Dam d in works.Dams)
            {
                DamSafety s = d.Safety;
                if (s == null) continue;

                bool failing = Failing(d, s);
                if (failing && !s.FailingAlert)
                {
                    s.FailingAlert = true;
                    EvacuationZoneSpec zone = path != null ? FailingZone(path(d), cellSize, s.WarningPlan) : null;
                    int id = zone != null && order != null ? order(zone, FailingZoneId(d.Id)) : -1;
                    events.Add(new DamAlertEvent { Kind = DamAlertKind.Failing, DamId = d.Id, Type = d.Type, X = d.BedX, Z = d.BedZ, LengthM = zone?.LengthM ?? 0, ZoneId = Math.Max(0, id) });
                }
                else if (!failing && s.FailingAlert && !(s.OvertopM > 0))
                {
                    s.FailingAlert = false;   // it held: the water is back under the crest
                    events.Add(new DamAlertEvent { Kind = DamAlertKind.FailingOver, DamId = d.Id, Type = d.Type, X = d.BedX, Z = d.BedZ });
                }

                bool large = LargeRelease(d, s, s.ReleaseAlert);
                double q = ExpectedReleaseM3s(d), mean = MeanOf(d, s);
                if (large && !s.ReleaseAlert)
                {
                    s.ReleaseAlert = true;
                    EvacuationZoneSpec zone = path != null ? ReleaseZone(path(d), q, mean) : null;
                    int id = zone != null && order != null ? order(zone, ReleaseZoneId(d.Id)) : -1;
                    events.Add(new DamAlertEvent
                    {
                        Kind = DamAlertKind.Release, DamId = d.Id, Type = d.Type, X = d.BedX, Z = d.BedZ, FlowM3s = q, TimesMean = mean > 0 ? q / mean : 0,
                        LengthM = zone?.LengthM ?? 0, ZoneId = Math.Max(0, id),
                    });
                }
                else if (!large && s.ReleaseAlert)
                {
                    s.ReleaseAlert = false;
                    events.Add(new DamAlertEvent { Kind = DamAlertKind.ReleaseOver, DamId = d.Id, Type = d.Type, X = d.BedX, Z = d.BedZ, FlowM3s = q });
                }
            }

            return events;
        }

        // ---------------- a release forecast a day ahead

        /// <summary>The share of the rain that runs off to the river: on dry ground, and on soaked ground.</summary>
        public const double RunoffDry = 0.25, RunoffWet = 0.6;

        /// <summary>A catchment's runoff in a year when none is known, metres: its area is the mean flow over this.</summary>
        public const double StandInRunoffM = 0.3;

        /// <summary>
        /// The flood a day's rain of <paramref name="rainMm"/> would bring to a dam, m³/s at its peak: the river's
        /// mean, plus what runs off the catchment (a share from <see cref="RunoffDry"/> on dry ground to
        /// <see cref="RunoffWet"/> on soaked, <paramref name="wetness"/> 0 to 1) coming down as a flood over about a
        /// day, its peak twice the day's average (a triangle). Without the catchment's size, the area whose
        /// <see cref="StandInRunoffM"/> a year makes the mean flow.
        /// </summary>
        public static double ForecastPeakM3s(double meanM3s, double catchmentM2, double rainMm, double wetness)
        {
            if (!(meanM3s >= 0) || !(rainMm > 0)) return Math.Max(0, meanM3s);
            double area = catchmentM2 > 0 ? catchmentM2 : meanM3s * 365.25 * 86_400 / StandInRunoffM;
            double share = RunoffDry + (RunoffWet - RunoffDry) * Math.Max(0, Math.Min(1, wetness));
            return meanM3s + 2 * share * rainMm / 1000 * area / 86_400;
        }

        /// <summary>
        /// Whether a flood peaking at <paramref name="peakM3s"/> would make dam <paramref name="d"/> let
        /// <see cref="LargeReleaseTimesMean"/> times its mean or more down the river: its gates open ahead of such a
        /// flood, or the flood's water above the mean (about a day of it at half the peak's excess) is more than the
        /// room left in the reservoir, so it must pass it on.
        /// </summary>
        public static bool ReleaseLikely(Dam d, DamSafety s, double peakM3s)
        {
            if (d == null || s == null || !d.Built || s.Unlimited) return false;
            double mean = MeanOf(d, s);
            if (!(mean > 0) || peakM3s < LargeReleaseTimesMean * mean) return false;
            if (s.Gated && s.GateMode == DamGateMode.AheadOfFlood) return true;
            double floodM3 = (peakM3s - mean) * 86_400;   // a triangle two days long at its base: half the excess for two days
            double room = Math.Max(0, d.FullVolumeM3 - d.VolumeM3);
            return floodM3 > room;
        }

        /// <summary>
        /// Tomorrow's weather forecast (<paramref name="rainMm"/> of rain on game day <paramref name="day"/>, the
        /// ground's <paramref name="wetness"/>): each dam that would have to let a large release down the river
        /// tells the valley a day ahead, once for that day (<see cref="DamSafety.ForecastDay"/>). Not while its
        /// release alert already stands.
        /// </summary>
        public static List<DamAlertEvent> Forecast(DamWorks works, long day, double rainMm, double wetness)
        {
            var events = new List<DamAlertEvent>();
            if (works == null || !(rainMm > 0)) return events;
            foreach (Dam d in works.Dams)
            {
                DamSafety s = d.Safety;
                if (s == null || s.ReleaseAlert || s.ForecastDay >= day) continue;
                double mean = MeanOf(d, s);
                double peak = ForecastPeakM3s(mean, s.CatchmentM2, rainMm, wetness);
                if (!ReleaseLikely(d, s, peak)) continue;
                s.ForecastDay = day;
                events.Add(new DamAlertEvent
                {
                    Kind = DamAlertKind.Forecast, DamId = d.Id, Type = d.Type, X = d.BedX, Z = d.BedZ, FlowM3s = peak, TimesMean = mean > 0 ? peak / mean : 0,
                });
            }

            return events;
        }

        // ---------------- roads closed ahead of the water

        /// <summary>A road is closed this long before a break's wave reaches it, seconds (and on a failing dam, the stretch the wave would reach in that time).</summary>
        public const double CloseAheadS = 1_800;

        /// <summary>
        /// Where roads are closed now ahead of a dam's flood (issue #584): along a failing dam's valley, the
        /// stations a break's wave would reach within <see cref="CloseAheadS"/> (<paramref name="path"/>); along a
        /// wave going down the valley, each station from <see cref="CloseAheadS"/> before the wave arrives until
        /// its water has gone again. Circles (x, z, radius), in dam and station order.
        /// </summary>
        public static List<(float x, float z, float radiusM)> ClosingCircles(DamWorks works, IReadOnlyList<DamBreakWave> waves, Func<Dam, DamBreakWave> path,
            float cellSize, long nowMs)
        {
            var circles = new List<(float x, float z, float radiusM)>();
            if (works != null && path != null)
            {
                foreach (Dam d in works.Dams)
                {
                    if (d.Safety == null || !d.Safety.FailingAlert) continue;
                    DamBreakWave p = path(d);
                    if (p == null) continue;
                    foreach (DamBreakStation st in p.Stations)
                    {
                        if (st.ArrivalS > CloseAheadS) break;
                        circles.Add((st.X, st.Z, Math.Max(100f, st.Radius * cellSize)));
                    }
                }
            }

            if (waves != null)
            {
                foreach (DamBreakWave w in waves)
                {
                    double elapsed = (nowMs - w.StartMs) / 1000d;
                    foreach (DamBreakStation st in w.Stations)
                    {
                        if (st.ArrivalS - elapsed > CloseAheadS) continue;                 // not yet: further down
                        if (elapsed > st.ArrivalS && w.ShareAt(st, nowMs) <= 0) continue;  // the water has gone
                        circles.Add((st.X, st.Z, Math.Max(100f, st.Radius * cellSize)));
                    }
                }
            }

            return circles;
        }

        /// <summary>
        /// Whether a dam's zone (by its source id) is still needed: a release's while its alert stands; a failing
        /// dam's while its alert stands or, once it broke, while its wave is still going down the valley.
        /// </summary>
        public static bool StillNeeded(int sourceId, DamWorks works, IReadOnlyList<DamBreakWave> waves)
        {
            if (!IsDamZone(sourceId)) return true;
            int damId = DamOf(sourceId, out bool release);
            DamSafety s = works?.Get(damId)?.Safety;
            if (release) return s != null && s.ReleaseAlert;
            if (s != null && s.FailingAlert) return true;
            if (waves != null)
            {
                foreach (DamBreakWave w in waves)
                {
                    if (w.DamId == damId) return true;
                }
            }

            return false;
        }
    }

    /// <summary>An evacuation zone a dam asks for (issue #584): circles on the map, why, and whether only the alerts' share hears it (no sirens).</summary>
    public sealed class EvacuationZoneSpec
    {
        public string Reason = string.Empty;
        public readonly List<(float x, float z, float radiusM)> Circles = new List<(float, float, float)>();
        public bool BroadcastOnly;

        /// <summary>How far down the valley it reaches, metres.</summary>
        public float LengthM;
    }

    /// <summary>A dam's safety in words (issue #401), for the dam tool's hover and the console. Translated.</summary>
    public static class DamSafetyReadout
    {
        public static string CauseName(DamFailureCause cause) => cause switch
        {
            DamFailureCause.Overtopping => Translations.Mark("a flood went over the crest"),
            DamFailureCause.Condition => Translations.Mark("old age and poor upkeep"),
            DamFailureCause.Earthquake => Translations.Mark("an earthquake"),
            DamFailureCause.Landslide => Translations.Mark("a landslide into the reservoir"),
            _ => Translations.Mark("unknown causes"),
        };

        static string Flow(double m3s) => Setup.DisplayUnits.Number(m3s, "#,0.#");

        /// <summary>Lines: the spillway's design flood and capacity, the wall's condition and inspections, the flood now, and what a break would flood.</summary>
        public static string Describe(Dam d, DamSafety s, DamBreakWave preview)
        {
            if (d == null || s == null || !d.Built) return string.Empty;
            string text = s.Unlimited
                ? Translations.T("Water goes over the whole crest; the bottom outlet passes {0} m³/s.", Flow(s.OutletM3s))
                : Translations.T("Spillway sized for the 1 in {0} year flood: {1} m³/s; the bottom outlet passes {2} m³/s.",
                    Setup.DisplayUnits.Count(s.ReturnYears), Flow(s.SpillwayM3s), Flow(s.OutletM3s));
            if (s.Gated)
            {
                text += " " + (s.GateMode == DamGateMode.AheadOfFlood
                    ? Translations.T("Its gates open ahead of a flood to make room for it.")
                    : Translations.T("Its gates hold the full level and open as a flood comes."));
            }

            if (s.AheadM3s > 0) text += "\n" + Translations.T("The gates are letting {0} m³/s down the river ahead of a flood.", Flow(s.AheadM3s));
            string inspected = s.InspectedDay == long.MinValue ? Translations.T("not yet inspected")
                : Translations.T("last inspected in {0}", Calendar.GameCalendar.ToDate(s.InspectedDay * Calendar.GameCalendar.MsPerDay).Year.ToString(Translations.Culture));
            text += "\n" + Translations.T("Condition {0}; {1}, every {2} years.", Setup.DisplayUnits.Permille(s.ConditionPermille), inspected,
                Setup.DisplayUnits.Count(s.InspectionYears));
            if (!s.Inspections) text += " " + Translations.T("Inspections are stopped: the wall ages faster.");
            if (!s.WarningPlan) text += " " + Translations.T("No warning sirens or evacuation plan for the valley below.");
            if (s.HeadM > 0.005) text += "\n" + Translations.T("Flood: the water stands {0} above the full level.", Setup.DisplayUnits.Height(s.HeadM));
            if (s.OvertopM > 0) text += "\n" + Translations.T("Overtopping: water {0} deep goes over the crest.", Setup.DisplayUnits.Height(s.OvertopM));
            if (s.ErosionPermille > 0) text += "\n" + Translations.T("The embankment is wearing away: {0}.", Setup.DisplayUnits.Permille((int)Math.Round(s.ErosionPermille)));
            if (s.SlideDay != long.MinValue)
            {
                text += "\n" + Translations.T("A landslide into the reservoir sent a wave {0} over the crest in {1}.", Setup.DisplayUnits.Height(s.SlideWaveM),
                    Calendar.GameCalendar.ToDate(s.SlideDay * Calendar.GameCalendar.MsPerDay).Year.ToString(Translations.Culture));
            }

            if (s.InspectionWaiting) text += "\n" + Translations.T("An inspection is due: the wall is looked over at the next step.");
            if (s.PeakInM3s > 0 && s.PeakOutM3s > 0)
            {
                text += "\n" + Translations.T("The highest flood came in at {0} m³/s and went on at {1} m³/s.", Flow(s.PeakInM3s), Flow(s.PeakOutM3s));
            }

            if (preview != null && preview.Stations.Count > 0)
            {
                text += "\n" + Translations.T("A break would send a wave {0} deep down {1} of the valley.",
                    Setup.DisplayUnits.Height(preview.Stations[0].DepthM), Setup.DisplayUnits.Length(preview.LengthM));
            }

            return text;
        }
    }
}
