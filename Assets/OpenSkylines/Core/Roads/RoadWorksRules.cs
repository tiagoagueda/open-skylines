using System;
using System.Collections.Generic;
using OpenSkylines.Core.Roads.Bridges;
using OpenSkylines.Core.Roads.Lanes;

namespace OpenSkylines.Core.Roads
{
    /// <summary>Why a road segment is closed for works. Saved as a byte: append only.</summary>
    public enum RoadWorksKind : byte
    {
        /// <summary>A new road being built: closed until it is done.</summary>
        Construction,

        /// <summary>A built road being rebuilt to a new cross-section (lanes, pavements, surfaces).</summary>
        Rebuild,

        /// <summary>Resurfacing and repairs of a worn road (#154).</summary>
        Repair,

        /// <summary>A principal inspection of a bridge or viaduct (#153).</summary>
        BridgeInspection,

        /// <summary>Structural repairs of a bridge or viaduct (#153).</summary>
        BridgeRepair,

        /// <summary>A tunnel's maintenance closure: cleaning, equipment tests, inspection (#235).</summary>
        TunnelMaintenance,

        /// <summary>Repairs of a tunnel's lining and equipment after a major fire (#235).</summary>
        TunnelFireRepair,

        /// <summary>Repairing or rebuilding a road a disaster damaged (#360, <c>DisasterDamage</c>).</summary>
        DamageRepair,

        /// <summary>A road blocked until it is cleared: trees a storm threw across it, lava setting on it (#580).</summary>
        DebrisClearance,
    }

    /// <summary>
    /// What building a stretch of road involves, for its build time
    /// (<see cref="RoadWorksRules.BuildDays"/>): its length and width, its kind,
    /// the earth moved for it and how hard the ground is to dig, and its
    /// viaducts and bridges (by length, or as designed: deck, piers, water). Plain data, so the times can be tested without the game.
    /// </summary>
    public struct RoadBuildQuantities
    {
        public RoadClass Class;

        /// <summary>Length along the centre line, metres (viaduct included).</summary>
        public double Length;

        /// <summary>Width of the whole cross-section, kerb to kerb and the pavements, metres.</summary>
        public double Width;

        /// <summary>Earth dug out and brought in, cubic metres.</summary>
        public double Cut, Fill;

        /// <summary>How hard the ground in the cuttings is to dig, basis points of ordinary ground (10 000; rock is more). 0 reads as ordinary.</summary>
        public int DigCostBp;

        /// <summary>Of <see cref="Length"/>, metres on viaduct.</summary>
        public double StructureLength;

        /// <summary>
        /// The designed bridges (#153): deck, piers, water foundations, spans.
        /// When there is no deck (a viaduct priced by length only) the viaduct
        /// is built at the plain rate by <see cref="StructureLength"/>.
        /// </summary>
        public BridgeQuantities Structures;
    }

    /// <summary>
    /// How long road works take, and which strips they close. A new road is
    /// built in a site set-up (by its kind), its earthworks (cuttings slower in
    /// hard ground), its paving (by area) and its bridges (by deck, piers and
    /// foundations in water, <see cref="StructureDays"/>), one after
    /// the other, and is closed until it is done. Works on a built road (a
    /// rebuild, repairs) may be phased: half the cross-section at a time, so the
    /// road stays partly open (<see cref="ClosedStrips"/>). Pure and
    /// deterministic; the simulation keeps the works on the segments
    /// (<c>Simulation.Roads.RoadWorksSystem</c>).
    /// </summary>
    public sealed class RoadWorksRules
    {
        /// <summary>Finished road (sub-base, base, surface, kerbs and drains) a site lays a day, square metres.</summary>
        public double PavedSquareMetresPerDay = 400.0;

        /// <summary>Earth a site moves a day in ordinary ground, cubic metres. Cut in harder ground goes slower by its dig cost.</summary>
        public double EarthCubicMetresPerDay = 2000.0;

        /// <summary>Viaduct built a day (piers, deck, parapets), metres of road, for viaducts known only by their length.</summary>
        public double ViaductMetresPerDay = 2.0;

        /// <summary>Set-up of a viaduct's site (piling rigs, falsework, a casting yard), days, when the road has one.</summary>
        public int ViaductSetupDays = 30;

        /// <summary>Set-up of a bridge site by the most demanding span type (<see cref="BridgeType"/>), days: casting yards, cranes, form travellers, pylon or tower cranes.</summary>
        public int[] StructureSetupDays = { 30, 45, 60, 90, 120 };

        /// <summary>Each pier's piling and footing, days.</summary>
        public double PierDays = 5.0;

        /// <summary>Pier built a day (jump forms), metres of height.</summary>
        public double PierMetresPerDay = 2.0;

        /// <summary>A pier in water also needs a cofferdam and a foundation in the bed, days.</summary>
        public double WaterPierDays = 25.0;

        /// <summary>Each abutment (two per bridge), days.</summary>
        public double AbutmentDays = 6.0;

        /// <summary>Deck of plain viaduct spans laid a day (precast beams, slab, parapets), square metres.</summary>
        public double DeckSquareMetresPerDay = 60.0;

        /// <summary>Deck of long spans (girders, arches, stays, suspended decks) built a day, square metres.</summary>
        public double LongSpanDeckSquareMetresPerDay = 25.0;

        /// <summary>The longest span is built out from its supports (cantilevering, erecting segments) at this many metres a day, on top of its deck.</summary>
        public double MainSpanMetresPerDay = 3.0;

        /// <summary>How much of the shorter of substructure (piers) and deck overlaps the longer, per cent: the deck follows the piers along the bridge.</summary>
        public int StructureOverlapPercent = 50;

        /// <summary>Least works on any road, days.</summary>
        public int MinDays = 2;

        /// <summary>Phased works take this much longer than closing the whole road, per cent (two set-ups, traffic management).</summary>
        public int PhasedExtraPercent = 25;

        /// <summary>The rules in force; the defaults unless a ruleset changes them.</summary>
        public static RoadWorksRules Current { get; set; } = new RoadWorksRules();

        /// <summary>Site set-up before work starts, days, by the road's kind: a footpath in a day or two, a motorway in three weeks.</summary>
        public static int SetupDays(RoadClass roadClass) => roadClass switch
        {
            RoadClass.Footway => 1,
            RoadClass.Local => 4,
            RoadClass.Collector => 6,
            RoadClass.Rural => 6,
            RoadClass.Arterial => 10,
            RoadClass.Trunk => 14,
            RoadClass.Motorway => 21,
            _ => 5,
        };

        /// <summary>Days to build a new road of these quantities, whole days, at least <see cref="MinDays"/>.</summary>
        public int BuildDays(in RoadBuildQuantities q)
        {
            double length = Math.Max(0.0, q.Length);
            double structure = Math.Min(length, Math.Max(0.0, q.StructureLength));
            double width = Math.Max(0.0, q.Width);
            double dig = q.DigCostBp > 0 ? q.DigCostBp / 10_000.0 : 1.0;

            double days = SetupDays(q.Class);
            days += (Math.Max(0.0, q.Cut) * dig + Math.Max(0.0, q.Fill)) / Math.Max(1.0, EarthCubicMetresPerDay);
            days += (length - structure) * width / Math.Max(1.0, PavedSquareMetresPerDay);
            if (q.Structures.DeckArea > 0.0)
            {
                days += StructureDays(q.Structures);
            }
            else if (structure > 0.0)
            {
                days += ViaductSetupDays + structure / Math.Max(0.01, ViaductMetresPerDay);
            }

            return Math.Max(MinDays, (int)Math.Ceiling(days - 1e-9));
        }

        /// <summary>
        /// Days to build designed bridges (#153): the site set up for the most
        /// demanding span type; the substructure (abutments, each pier's
        /// foundation and its height, cofferdams for piers in water); the deck
        /// (viaduct spans faster than long spans, and the longest span built
        /// out from its supports). The deck follows the piers, so part of the
        /// shorter of the two overlaps the longer (<see cref="StructureOverlapPercent"/>).
        /// </summary>
        public double StructureDays(in BridgeQuantities b)
        {
            if (b.DeckArea <= 0.0)
            {
                return 0.0;
            }

            int top = Math.Max(0, Math.Min(StructureSetupDays.Length - 1, (int)b.Top));
            double longSpans = Math.Min(b.DeckArea, Math.Max(0.0, b.LongSpanDeckArea));
            double piers = Math.Max(1, b.Count) * 2.0 * AbutmentDays
                + Math.Max(0, b.Piers) * PierDays
                + Math.Max(0.0, b.PierMetres) / Math.Max(0.01, PierMetresPerDay)
                + Math.Max(0, b.PiersInWater) * WaterPierDays;
            double deck = (b.DeckArea - longSpans) / Math.Max(1.0, DeckSquareMetresPerDay)
                + longSpans / Math.Max(1.0, LongSpanDeckSquareMetresPerDay)
                + Math.Max(0.0, b.MainSpan) / Math.Max(0.01, MainSpanMetresPerDay);
            double overlap = Math.Max(0, Math.Min(100, StructureOverlapPercent)) / 100.0;
            return StructureSetupDays[top] + Math.Max(piers, deck) + (1.0 - overlap) * Math.Min(piers, deck);
        }

        /// <summary>
        /// Days to rebuild <paramref name="reworkedWidth"/> metres of a road's
        /// cross-section along <paramref name="length"/> metres: half the set-up,
        /// then the paving; longer when <paramref name="phased"/>. 0 when nothing is reworked.
        /// </summary>
        public int RebuildDays(RoadClass roadClass, double length, double reworkedWidth, bool phased)
        {
            if (length <= 0.0 || reworkedWidth <= 0.0)
            {
                return 0;
            }

            double days = SetupDays(roadClass) * 0.5 + length * reworkedWidth / Math.Max(1.0, PavedSquareMetresPerDay);
            if (phased)
            {
                days *= 1.0 + PhasedExtraPercent / 100.0;
            }

            return Math.Max(MinDays, (int)Math.Ceiling(days - 1e-9));
        }

        /// <summary>Phased works do the first half of the cross-section first, then the second: the half being worked on at <paramref name="elapsedDays"/> of <paramref name="days"/>.</summary>
        public static int PhaseAt(int days, double elapsedDays) => days > 0 && elapsedDays * 2.0 >= days ? 1 : 0;

        /// <summary>
        /// The strips of a cross-section (left to right) closed in phase
        /// <paramref name="phase"/> (0 or 1) of phased works. A direction with two
        /// or more running lanes keeps half of them open in each phase (its
        /// left-hand ones are worked on first); everything else (a single lane
        /// each way, pavements, parking, cycle lanes, verges) is worked on by
        /// halves of the road, the left half first. So each phase keeps one
        /// pavement and at least one lane open.
        /// </summary>
        public static bool[] ClosedStrips(IReadOnlyList<LaneType> types, IReadOnlyList<LaneDirection> directions, int phase)
        {
            int n = types?.Count ?? 0;
            var closed = new bool[n];
            var handled = new bool[n];
            bool first = phase == 0;
            foreach (LaneDirection direction in new[] { LaneDirection.Forward, LaneDirection.Backward })
            {
                var lanes = new List<int>();
                for (int i = 0; i < n; i++)
                {
                    if (RunningLane(types[i]) && directions[i] == direction)
                    {
                        lanes.Add(i);
                    }
                }

                if (lanes.Count < 2)
                {
                    continue;
                }

                int firstHalf = (lanes.Count + 1) / 2;
                for (int j = 0; j < lanes.Count; j++)
                {
                    closed[lanes[j]] = (j < firstHalf) == first;
                    handled[lanes[j]] = true;
                }
            }

            int leftHalf = (n + 1) / 2;
            for (int i = 0; i < n; i++)
            {
                if (!handled[i])
                {
                    closed[i] = (i < leftHalf) == first;
                }
            }

            return closed;
        }

        /// <summary>A lane traffic drives along (cars, buses, trams), as opposed to cycle lanes, parking or pavements.</summary>
        static bool RunningLane(LaneType type) => type == LaneType.Driving || type == LaneType.Bus || type == LaneType.LightRail || type == LaneType.Rail;
    }
}
