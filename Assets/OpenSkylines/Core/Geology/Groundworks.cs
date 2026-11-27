using System;
using OpenSkylines.Core.Zoning;

namespace OpenSkylines.Core.Geology
{
    /// <summary>What the ground under a building adds to its construction (<see cref="Groundworks"/>).</summary>
    public readonly struct BuildingGroundworks
    {
        /// <summary>The foundation it stands on (<see cref="Excavation.Foundation"/>).</summary>
        public readonly FoundationDesign Foundation;

        /// <summary>Cost of digging and supporting its basement against ordinary dry ground, basis points (<see cref="Excavation.GroundFactorBp"/>); 10 000 with no basement.</summary>
        public readonly int BasementFactorBp;

        /// <summary>Cost of cutting the top few metres for its pad, basis points of ordinary ground (<see cref="Excavation.DigCostBp"/>).</summary>
        public readonly int PadDigCostBp;

        /// <summary>Days the ground adds to (or, in easy digging, takes off) the ordinary build time.</summary>
        public readonly int ExtraDays;

        /// <summary>Price of the whole building against the same building on ordinary ground, basis points.</summary>
        public readonly int CostFactorBp;

        public BuildingGroundworks(FoundationDesign foundation, int basementFactorBp, int padDigCostBp, int extraDays, int costFactorBp)
        {
            Foundation = foundation;
            BasementFactorBp = basementFactorBp;
            PadDigCostBp = padDigCostBp;
            ExtraDays = extraDays;
            CostFactorBp = costFactorBp;
        }
    }

    /// <summary>
    /// Foundations and basements by geology (issue #232, docs/design/GEOLOGY.md
    /// "Foundations"): the ground a building is dug into prices and times the
    /// works below its ground floor. Piles on marsh and a basement blasted out
    /// of granite take longer and cost more than footings on firm clay, and a
    /// developer facing dearer ground is less likely to go ahead. Pure
    /// arithmetic in basis points, so every machine agrees.
    /// </summary>
    public static class Groundworks
    {
        /// <summary>Days of the ordinary build (part of the ruleset's base days) spent on shallow footings; other foundations scale it by their cost.</summary>
        public const float FoundationDays = 20f;

        /// <summary>Share of a building's price that is ordinary shallow footings, basis points.</summary>
        public const int FoundationShareBp = 800;

        /// <summary>Share of a building's price that each basement level is, basis points.</summary>
        public const int BasementShareBpPerLevel = 600;

        /// <summary>Building price per square metre of floor, the same money as <see cref="SlopedSite.EarthworksCost"/>.</summary>
        public const double PricePerSquareMetre = 1_200.0;

        /// <summary>How hard a developer's decision leans on the price: each 1 % dearer is this many times 1 % less likely to go ahead.</summary>
        public const int Sensitivity = 3;

        /// <summary>Least chance a developer still goes ahead on the dearest ground, basis points.</summary>
        public const int MinGoAheadBp = 1_500;

        /// <summary>
        /// The ground's part in a building's construction.
        /// </summary>
        /// <param name="column">The ground under the footprint, before its pad is graded.</param>
        /// <param name="buildingHeight">Ground to the top of the roof, metres.</param>
        /// <param name="basementLevels">Levels below ground.</param>
        /// <param name="basementDepth">Depth of the bottom of the lowest basement, metres.</param>
        /// <param name="floorArea">Floor area above ground and below, m², for the pad's share of the price.</param>
        /// <param name="padVolume">Earth moved for its pad, cubic metres (cut plus fill), or 0.</param>
        /// <param name="daysPerBasementLevel">The ruleset's days to dig and build each basement level in ordinary ground.</param>
        public static BuildingGroundworks For(GroundColumn column, float buildingHeight, int basementLevels, float basementDepth,
            float floorArea, double padVolume, float daysPerBasementLevel)
        {
            if (column == null) throw new ArgumentNullException(nameof(column));
            basementLevels = Math.Max(0, basementLevels);
            FoundationDesign foundation = Excavation.Foundation(column, buildingHeight, basementLevels);
            int basement = basementLevels > 0 && basementDepth > 0f ? Excavation.GroundFactorBp(column, 0f, basementDepth) : 10_000;
            int padDig = Excavation.DigCostBp(column, 0f, SlopedSite.MaxCut);

            double days = FoundationDays * (foundation.CostFactorBp - 10_000) / 10_000.0
                + daysPerBasementLevel * basementLevels * (basement - 10_000) / 10_000.0;

            // The pad: half cut, half fill (the volume does not tell them apart); only what the ground adds counts.
            double padExtra = 0.0;
            if (padVolume > 0.0 && floorArea > 0f)
            {
                double half = padVolume * 0.5;
                padExtra = (SlopedSite.EarthworksCost(half, half, padDig) - SlopedSite.EarthworksCost(half, half)) / (PricePerSquareMetre * floorArea);
            }

            long cost = 10_000
                + (long)FoundationShareBp * (foundation.CostFactorBp - 10_000) / 10_000
                + (long)BasementShareBpPerLevel * basementLevels * (basement - 10_000) / 10_000
                + (long)Math.Round(padExtra * 10_000.0);
            return new BuildingGroundworks(foundation, basement, padDig, (int)Math.Round(days), (int)Math.Max(5_000L, Math.Min(100_000L, cost)));
        }

        /// <summary>
        /// Chance a developer goes ahead with a building whose ground makes it
        /// <paramref name="costFactorBp"/> of the ordinary price, basis points:
        /// certain on ordinary or easier ground, <see cref="Sensitivity"/> times
        /// less likely for each 1 % dearer, never below <see cref="MinGoAheadBp"/>.
        /// </summary>
        public static int GoAheadBp(int costFactorBp) =>
            costFactorBp <= 10_000 ? 10_000 : (int)Math.Max(MinGoAheadBp, 10_000L - (long)(costFactorBp - 10_000) * Sensitivity);
    }
}
