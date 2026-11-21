using System;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Underground;

namespace OpenSkylines.Core.Geology
{
    public enum FoundationKind : byte
    {
        /// <summary>Pads or strips under walls and columns, just below the lowest floor.</summary>
        Shallow = 0,
        /// <summary>One slab under the whole building, spreading the load over weak ground.</summary>
        Raft = 1,
        /// <summary>Piles down to firm ground.</summary>
        Piles = 2,
    }

    /// <summary>What a building needs to stand on the ground at its site.</summary>
    public readonly struct FoundationDesign
    {
        public readonly FoundationKind Kind;

        /// <summary>How deep the foundation goes below the surface, metres (pile toes for piles).</summary>
        public readonly float Depth;

        /// <summary>Cost of the foundation relative to ordinary shallow footings, basis points.</summary>
        public readonly int CostFactorBp;

        public FoundationDesign(FoundationKind kind, float depth, int costFactorBp)
        {
            Kind = kind;
            Depth = depth;
            CostFactorBp = costFactorBp;
        }
    }

    /// <summary>
    /// Costs and choices of digging into the ground of a <see cref="GroundColumn"/>.
    /// Integer basis points (10 000 = the ordinary price) so rulesets and saves stay exact.
    /// </summary>
    public static class Excavation
    {
        /// <summary>English name, marked for translation.</summary>
        public static string Label(FoundationKind kind) => kind switch
        {
            FoundationKind.Raft => Translations.Mark("raft"),
            FoundationKind.Piles => Translations.Mark("piled"),
            _ => Translations.Mark("shallow"),
        };

        /// <summary>Share of the price of an underground structure that is digging and ground support, rather than the structure itself.</summary>
        public const int GroundShareBp = 4_000;

        /// <summary>Bearing pressure a building puts on the ground per storey, kPa (typical for concrete frames).</summary>
        public const int KPaPerStorey = 12;

        /// <summary>Floor-to-floor height used to turn a height into storeys, metres.</summary>
        public const float StoreyHeight = 3.2f;

        /// <summary>
        /// Average cost of excavating between two depths below the surface,
        /// basis points of dry firm clay or sand, weighted by the thickness of
        /// each layer, with the premium for digging below the water table.
        /// </summary>
        public static int DigCostBp(GroundColumn column, float topDepth, float bottomDepth)
        {
            if (bottomDepth <= topDepth)
            {
                return 10_000;
            }

            float top = column.SurfaceY - topDepth;
            float bottom = column.SurfaceY - bottomDepth;
            double total = 0;
            foreach (Stratum s in column.Strata)
            {
                float a = Math.Min(s.TopY, top);
                float b = Math.Max(s.BottomY, bottom);
                if (a <= b)
                {
                    continue;
                }

                // Dry part and wet part of this layer.
                float wetTop = Math.Min(a, column.WaterTableY);
                float wet = Math.Max(0f, wetTop - b);
                float dry = (a - b) - wet;
                MaterialProps p = s.Props;
                total += dry * p.ExcavationCostBp + wet * (p.ExcavationCostBp + GroundMaterials.WetPremiumBp(s.Material));
            }

            return (int)Math.Round(total / (top - bottom));
        }

        /// <summary>Share of a depth range below the water table, basis points.</summary>
        public static int WetShareBp(GroundColumn column, float topDepth, float bottomDepth)
        {
            if (bottomDepth <= topDepth)
            {
                return 0;
            }

            float top = column.SurfaceY - topDepth;
            float bottom = column.SurfaceY - bottomDepth;
            float wet = Math.Max(0f, Math.Min(top, column.WaterTableY) - bottom);
            return (int)Math.Round(10_000f * wet / (top - bottom));
        }

        /// <summary>
        /// Cost of an underground structure (a car park, a station box, a
        /// basement) between two depths, relative to the same structure in
        /// ordinary dry ground, basis points. Only the digging and ground
        /// support part (<see cref="GroundShareBp"/>) scales with the ground;
        /// below the water table the whole box also needs sealing and pumping.
        /// A box entirely in wet sand costs about 30 % more; in granite, about 2.4 times.
        /// </summary>
        public static int GroundFactorBp(GroundColumn column, float topDepth, float bottomDepth)
        {
            long dig = DigCostBp(column, topDepth, bottomDepth);
            long digDry = DryDigCostBp(column, topDepth, bottomDepth);
            long wetPremium = dig - digDry;
            long factor = 10_000 + (digDry - 10_000) * GroundShareBp / 10_000 + wetPremium / 2;
            return (int)Math.Max(5_000, factor);
        }

        static int DryDigCostBp(GroundColumn column, float topDepth, float bottomDepth)
        {
            float top = column.SurfaceY - topDepth;
            float bottom = column.SurfaceY - bottomDepth;
            if (top <= bottom)
            {
                return 10_000;
            }

            double total = 0;
            foreach (Stratum s in column.Strata)
            {
                float a = Math.Min(s.TopY, top);
                float b = Math.Max(s.BottomY, bottom);
                if (a > b)
                {
                    total += (a - b) * (double)s.Props.ExcavationCostBp;
                }
            }

            return (int)Math.Round(total / (top - bottom));
        }

        /// <summary>Share of a depth range in each hardness class, basis points (soil, soft rock, hard rock).</summary>
        public static (int soil, int softRock, int hardRock) HardnessShareBp(GroundColumn column, float topDepth, float bottomDepth)
        {
            float top = column.SurfaceY - topDepth;
            float bottom = column.SurfaceY - bottomDepth;
            if (top <= bottom)
            {
                DigClass h = column.HardnessAtDepth(topDepth);
                return h == DigClass.Soil ? (10_000, 0, 0) : h == DigClass.SoftRock ? (0, 10_000, 0) : (0, 0, 10_000);
            }

            float soil = 0f, soft = 0f, hard = 0f;
            foreach (Stratum s in column.Strata)
            {
                float a = Math.Min(s.TopY, top);
                float b = Math.Max(s.BottomY, bottom);
                if (a <= b)
                {
                    continue;
                }

                switch (s.Props.Hardness)
                {
                    case DigClass.Soil: soil += a - b; break;
                    case DigClass.SoftRock: soft += a - b; break;
                    default: hard += a - b; break;
                }
            }

            float sum = top - bottom;
            int softBp = (int)Math.Round(10_000f * soft / sum);
            int hardBp = (int)Math.Round(10_000f * hard / sum);
            return (10_000 - softBp - hardBp, softBp, hardBp);
        }

        /// <summary>
        /// The foundation a building of a given height with some basement
        /// levels needs here. Shallow footings where the ground at the
        /// basement floor can carry the load; a raft where it nearly can;
        /// otherwise piles down to the first layer that can, socketed 3 m into it.
        /// </summary>
        public static FoundationDesign Foundation(GroundColumn column, float buildingHeight, int basementLevels)
        {
            int storeys = Math.Max(1, (int)Math.Ceiling(buildingHeight / StoreyHeight));
            int load = storeys * KPaPerStorey;
            float baseDepth = Math.Max(1f, basementLevels * 3f + 1f);
            Stratum? at = column.StratumAt(column.SurfaceY - baseDepth);
            int bearing = at?.Props.BearingKPa ?? 0;

            // Saturated loose ground carries less.
            if (column.IsSaturated(column.SurfaceY - baseDepth) && at.HasValue && at.Value.Props.Hardness == DigClass.Soil)
            {
                bearing /= 2;
            }

            if (bearing >= load)
            {
                return new FoundationDesign(FoundationKind.Shallow, baseDepth, 10_000);
            }

            // A raft spreads the load over the whole footprint: roughly 1.5 times the bearing.
            if (bearing * 3 / 2 >= load)
            {
                return new FoundationDesign(FoundationKind.Raft, baseDepth + 0.5f, 14_000);
            }

            foreach (Stratum s in column.Strata)
            {
                float depth = column.SurfaceY - s.TopY;
                if (depth >= baseDepth && s.Props.BearingKPa >= load)
                {
                    float toe = depth + 3f;
                    // Piles cost more the deeper they go: +1 % of the ordinary price per metre.
                    return new FoundationDesign(FoundationKind.Piles, toe, 16_000 + (int)Math.Round(toe * 100f));
                }
            }

            return new FoundationDesign(FoundationKind.Piles, 60f, 22_000);
        }
    }
}
