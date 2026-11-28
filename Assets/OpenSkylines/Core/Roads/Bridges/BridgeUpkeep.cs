using System;

namespace OpenSkylines.Core.Roads.Bridges
{
    /// <summary>
    /// What building some bridges involves, for their build time
    /// (<see cref="RoadWorksRules.BuildDays"/>, #153): how many bridges (two
    /// abutments each), their deck, how much of it is long spans, their piers
    /// (how many, how tall in all, how many stand in water) and the longest
    /// span. Adds up over the pieces of a road. Plain data.
    /// </summary>
    public struct BridgeQuantities
    {
        /// <summary>Bridges (each between two abutments).</summary>
        public int Count;

        /// <summary>Length on bridges, metres.</summary>
        public double Length;

        /// <summary>Deck, square metres.</summary>
        public double DeckArea;

        /// <summary>Of <see cref="DeckArea"/>, spans longer than a plain viaduct's (girder, arch, cable-stayed, suspension).</summary>
        public double LongSpanDeckArea;

        /// <summary>Piers between the abutments.</summary>
        public int Piers;

        /// <summary>Height of all the piers together, metres.</summary>
        public double PierMetres;

        /// <summary>Of <see cref="Piers"/>, those standing in water (a cofferdam and a foundation in the bed each).</summary>
        public int PiersInWater;

        /// <summary>The longest span that is not a plain viaduct's, metres (0 when all are viaduct spans).</summary>
        public double MainSpan;

        /// <summary>The most demanding type among the spans (the site is set up for it).</summary>
        public BridgeType Top;

        public static BridgeQuantities operator +(BridgeQuantities a, BridgeQuantities b) => new BridgeQuantities
        {
            Count = a.Count + b.Count,
            Length = a.Length + b.Length,
            DeckArea = a.DeckArea + b.DeckArea,
            LongSpanDeckArea = a.LongSpanDeckArea + b.LongSpanDeckArea,
            Piers = a.Piers + b.Piers,
            PierMetres = a.PierMetres + b.PierMetres,
            PiersInWater = a.PiersInWater + b.PiersInWater,
            MainSpan = Math.Max(a.MainSpan, b.MainSpan),
            Top = a.Top > b.Top ? a.Top : b.Top,
        };

        /// <summary>The quantities of one designed bridge.</summary>
        public static BridgeQuantities Of(BridgeStructure s)
        {
            var q = new BridgeQuantities
            {
                Count = 1,
                Length = s.Length,
                DeckArea = s.DeckArea,
                LongSpanDeckArea = s.LongSpanDeckArea,
                Piers = Math.Max(0, s.Spans.Count - 1),
                PierMetres = s.PierMetres,
                PiersInWater = s.PiersInWater,
            };
            foreach (BridgeSpan span in s.Spans)
            {
                if (span.Type > q.Top) q.Top = span.Type;
                if (span.Type != BridgeType.Viaduct) q.MainSpan = Math.Max(q.MainSpan, span.Length);
            }

            return q;
        }
    }

    /// <summary>Works the roads department has under way on a bridge. Saved as a byte: append only.</summary>
    public enum BridgeWorksKind : byte
    {
        None,

        /// <summary>A principal inspection: under-bridge units and lane closures for a day or a few.</summary>
        Inspection,

        /// <summary>Structural repairs: bearings, joints, concrete, corrosion protection.</summary>
        Repair,
    }

    /// <summary>The state of one segment's bridges. Part of the save.</summary>
    public struct BridgeCell
    {
        /// <summary>Calendar day it was built (or first counted: bridges in a save from before #153 count from when it was loaded).</summary>
        public long BuiltDay;

        /// <summary>Calendar day of the last principal inspection (the day it was built until the first).</summary>
        public long InspectedDay;

        /// <summary>Structural decay: 0 sound, 1 at the end of its life (<see cref="BridgeUpkeep.Condition"/> is 1 minus this).</summary>
        public float Decay;

        /// <summary>The last inspection found it in need of repair.</summary>
        public bool RepairFound;

        /// <summary>Works under way on it (the road works, #152, close its lanes).</summary>
        public BridgeWorksKind Works;
    }

    /// <summary>
    /// Keeping bridges and viaducts up (#153). Every bridge costs a yearly
    /// upkeep by its deck area and type, more as it ages
    /// (<see cref="UpkeepPerYearCents"/>), paid monthly by the roads
    /// department. It decays with age, faster while the department has
    /// maintenance put off; every <see cref="InspectionYears"/> years it is
    /// inspected (a short phased closure, <see cref="InspectionDays"/>, paid
    /// by deck area), and an inspection that finds it below
    /// <see cref="RepairBelow"/> leads to structural repairs: phased works
    /// for <see cref="RepairDays"/>, costing a share of building the deck
    /// anew, after which it is sound again (its age stays).
    ///
    /// Deterministic plain arithmetic; the simulation keeps a cell per
    /// segment (<c>Simulation.Roads.BridgeUpkeepSystem</c>).
    /// </summary>
    public sealed class BridgeUpkeep
    {
        /// <summary>Yearly upkeep of a new bridge, cents per square metre of deck, by <see cref="BridgeType"/> (about 0.8 % of building it).</summary>
        public long[] UpkeepPerSquareMetreYearCents = { 2_000, 3_000, 4_500, 6_000, 8_000, 12_000, 10_000, 12_000 }; // movable spans: their machinery too (#39)

        /// <summary>Upkeep grows with age, to this many times the new bridge's at <see cref="AgeingYears"/> and after.</summary>
        public double OldUpkeepFactor = 2.0;

        /// <summary>Years over which the upkeep grows to <see cref="OldUpkeepFactor"/>.</summary>
        public double AgeingYears = 50.0;

        /// <summary>Years from new to the end of its life with no repairs (decay 1).</summary>
        public double LifeYears = 60.0;

        /// <summary>Years between principal inspections.</summary>
        public int InspectionYears = 6;

        /// <summary>An inspection that finds the condition below this calls for repairs.</summary>
        public float RepairBelow = 0.6f;

        /// <summary>Inspection, cents per square metre of deck.</summary>
        public long InspectionPerSquareMetreCents = 300;

        /// <summary>Deck inspected a day, square metres (at least one day).</summary>
        public double InspectedSquareMetresPerDay = 5_000.0;

        /// <summary>Structural repairs cost this share of building the deck anew (its type's price per square metre), per cent.</summary>
        public int RepairSharePercent = 12;

        /// <summary>Repairs: site set-up, days.</summary>
        public int RepairSetupDays = 14;

        /// <summary>Deck repaired a day, square metres; long spans (cables, hangers, bearings of big spans) take twice as long.</summary>
        public double RepairedSquareMetresPerDay = 60.0;

        /// <summary>The rules in force.</summary>
        public static BridgeUpkeep Current { get; set; } = new BridgeUpkeep();

        public const double DaysPerYear = 365.0;

        /// <summary>Condition, 1 sound, 0 at the end of its life.</summary>
        public static float Condition(in BridgeCell c) => 1f - c.Decay;

        /// <summary>Yearly upkeep of <paramref name="deckArea"/> m² of a type of bridge <paramref name="ageYears"/> old, cents.</summary>
        public long UpkeepPerYearCents(BridgeType type, double deckArea, double ageYears)
        {
            int t = Math.Max(0, Math.Min(UpkeepPerSquareMetreYearCents.Length - 1, (int)type));
            double age = Math.Max(0.0, Math.Min(AgeingYears, ageYears)) / Math.Max(1.0, AgeingYears);
            double factor = 1.0 + (OldUpkeepFactor - 1.0) * age;
            return (long)Math.Round(Math.Max(0.0, deckArea) * UpkeepPerSquareMetreYearCents[t] * factor);
        }

        /// <summary>Ages a bridge by <paramref name="days"/>, faster by <paramref name="backlog"/> (1 normal) with maintenance put off. Not while it is being repaired.</summary>
        public void Age(ref BridgeCell c, int days, float backlog)
        {
            if (days <= 0 || c.Works == BridgeWorksKind.Repair)
            {
                return;
            }

            double rate = days / (Math.Max(1.0, LifeYears) * DaysPerYear) * Math.Max(1f, backlog);
            c.Decay = (float)Math.Min(1.0, c.Decay + rate);
        }

        /// <summary>Whether a principal inspection is due on <paramref name="day"/> (none while works are under way or repairs are already called for).</summary>
        public bool InspectionDue(in BridgeCell c, long day) =>
            c.Works == BridgeWorksKind.None && !c.RepairFound && day - c.InspectedDay >= InspectionYears * (long)DaysPerYear;

        /// <summary>What an inspection on <paramref name="day"/> finds: records it, and calls for repairs when the condition is below <see cref="RepairBelow"/>.</summary>
        public void Inspect(ref BridgeCell c, long day)
        {
            c.InspectedDay = day;
            c.RepairFound |= Condition(c) < RepairBelow;
        }

        /// <summary>Repairs done: sound again, inspected, its age kept.</summary>
        public static void Repaired(ref BridgeCell c, long day)
        {
            c.Decay = 0f;
            c.RepairFound = false;
            c.InspectedDay = day;
            c.Works = BridgeWorksKind.None;
        }

        public long InspectionCostCents(double deckArea) => (long)Math.Round(Math.Max(0.0, deckArea) * InspectionPerSquareMetreCents);

        public int InspectionDays(double deckArea) => Math.Max(1, (int)Math.Ceiling(Math.Max(0.0, deckArea) / Math.Max(1.0, InspectedSquareMetresPerDay) - 1e-9));

        /// <summary>Structural repairs of <paramref name="deckArea"/> m² of a type, cents: a share of its price per square metre.</summary>
        public long RepairCostCents(BridgeType type, double deckArea, BridgeRules rules)
        {
            rules ??= BridgeRules.Current;
            return (long)Math.Round(Math.Max(0.0, deckArea) * rules.CostOf(type) * 100.0 * RepairSharePercent / 100.0);
        }

        /// <summary>Days of structural repairs: set-up, then the deck, long spans at half the rate.</summary>
        public int RepairDays(double deckArea, double longSpanDeckArea)
        {
            double area = Math.Max(0.0, deckArea), longSpans = Math.Min(area, Math.Max(0.0, longSpanDeckArea));
            double days = RepairSetupDays + (area + longSpans) / Math.Max(1.0, RepairedSquareMetresPerDay);
            return Math.Max(1, (int)Math.Ceiling(days - 1e-9));
        }

        /// <summary>Repair crews: one bridge at a time, one more per 20 bridged segments.</summary>
        public static int MaxConcurrentRepairs(int bridges) => 1 + Math.Max(0, bridges) / 20;
    }
}
