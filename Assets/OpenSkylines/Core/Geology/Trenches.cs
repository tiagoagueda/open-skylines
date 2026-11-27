using System;
using System.Collections.Generic;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Core.Geology
{
    /// <summary>
    /// Trenches for buried lines and road cuttings priced by the ground along
    /// them (issue #233, docs/GEOLOGY.md "Where it is used"). The ground is
    /// sampled along the whole line, never at one point, so a main that runs
    /// from sand into granite pays for the granite it crosses. Pure
    /// arithmetic in basis points over the map's geology, so every machine
    /// agrees and nothing needs saving.
    /// </summary>
    public static class Trenches
    {
        /// <summary>Distance between ground samples along a line, metres.</summary>
        public const float SampleSpacing = 20f;

        /// <summary>Most ground columns read for one line or road; longer ones are sampled more sparsely.</summary>
        public const int MaxSamples = 64;

        /// <summary>Bedding under a pipe or cable, metres.</summary>
        public const float Bedding = 0.15f;

        /// <summary>
        /// Usual cover over a buried line, metres from the surface to its top:
        /// the same figures as <c>Networks.UndergroundModuleDefaults.Depth</c>
        /// (telecom ducts shallow, cables and pressure pipes about a metre down,
        /// gravity sewers deep so house drains fall into them). Rising mains
        /// lie as shallow as water mains; cables of 60 kV and up at 1.2 m.
        /// </summary>
        public static float Cover(LineType type)
        {
            switch (type.Kind)
            {
                case UtilityKind.Power: return type.Rating >= 600 ? 1.2f : 0.8f;
                case UtilityKind.Fibre:
                case UtilityKind.Copper:
                case UtilityKind.Coax: return 0.6f;
                case UtilityKind.Gas: return 0.8f;
                case UtilityKind.Sewage: return type.RisingMain ? 1.0f : 2.5f;
                case UtilityKind.Storm: return 1.6f;
                default: return 1.0f;   // water, heating
            }
        }

        /// <summary>
        /// Depth of the bottom of the trench a buried line is laid in, metres
        /// below the surface: <paramref name="cover"/> (or the usual
        /// <see cref="Cover"/>) plus the pipe and its bedding. 0 for overhead lines.
        /// </summary>
        public static float Depth(LineType type, float cover = -1f)
        {
            if (type == null || type.Overhead)
            {
                return 0f;
            }

            float pipe = type.Kind == UtilityKind.Power || UtilityCatalog.IsTelecom(type.Kind) ? 0.1f : type.Rating / 1000f;
            return (cover >= 0f ? cover : Cover(type)) + pipe + Bedding;
        }

        /// <summary>
        /// Share of a buried line's price that is the trench (digging, support,
        /// reinstating the surface) rather than the pipe or cable, basis points:
        /// most of a duct for fibre, half of a sewer, less for costly cables.
        /// </summary>
        public static int TrenchShareBp(LineType type)
        {
            if (type == null || type.Overhead)
            {
                return 0;
            }

            switch (type.Kind)
            {
                case UtilityKind.Fibre:
                case UtilityKind.Copper:
                case UtilityKind.Coax:
                    return 6_000;
                case UtilityKind.Sewage:
                case UtilityKind.Storm:
                    return type.RisingMain ? 4_000 : 5_000;
                case UtilityKind.Power:
                    return 3_000;
                default:
                    return 4_000;
            }
        }

        /// <summary>
        /// Points every <see cref="SampleSpacing"/> metres along a path (the
        /// middle of equal pieces), at most <see cref="MaxSamples"/>; one point
        /// for a path of no length.
        /// </summary>
        public static List<(float x, float z)> Samples(IReadOnlyList<(float x, float z)> path)
        {
            var result = new List<(float x, float z)>();
            if (path == null || path.Count == 0)
            {
                return result;
            }

            double length = 0.0;
            for (int i = 1; i < path.Count; i++)
            {
                length += Distance(path[i - 1], path[i]);
            }

            if (length <= 1e-6)
            {
                result.Add(path[0]);
                return result;
            }

            int n = (int)Math.Max(1, Math.Min(MaxSamples, Math.Ceiling(length / SampleSpacing)));
            int piece = 1;
            double before = 0.0;   // path length up to the start of piece
            for (int k = 0; k < n; k++)
            {
                double s = (k + 0.5) * length / n;
                while (piece < path.Count - 1 && before + Distance(path[piece - 1], path[piece]) < s)
                {
                    before += Distance(path[piece - 1], path[piece]);
                    piece++;
                }

                double d = Distance(path[piece - 1], path[piece]);
                double t = d <= 1e-9 ? 0.0 : Math.Max(0.0, Math.Min(1.0, (s - before) / d));
                (float x, float z) a = path[piece - 1], b = path[piece];
                result.Add(((float)(a.x + (b.x - a.x) * t), (float)(a.z + (b.z - a.z) * t)));
            }

            return result;
        }

        /// <summary>
        /// Average cost of digging a trench <paramref name="depth"/> metres deep
        /// along a path, basis points of dry firm clay or sand
        /// (<see cref="Excavation.DigCostBp"/>, wet premium included), from the
        /// ground at <see cref="Samples"/>. 10 000 with no geology or no depth.
        /// </summary>
        public static int AlongDigCostBp(Func<float, float, GroundColumn> columnAt, IReadOnlyList<(float x, float z)> path, float depth)
        {
            if (columnAt == null || depth <= 0f)
            {
                return 10_000;
            }

            List<(float x, float z)> samples = Samples(path);
            if (samples.Count == 0)
            {
                return 10_000;
            }

            long total = 0;
            foreach ((float x, float z) in samples)
            {
                total += Excavation.DigCostBp(columnAt(x, z), 0f, depth);
            }

            return (int)(total / samples.Count);
        }

        /// <summary>
        /// A buried line's price against the same line in ordinary ground,
        /// basis points: only its trench share scales with the dig cost. Never
        /// below half the ordinary price.
        /// </summary>
        public static int LineFactorBp(LineType type, int digCostBp) =>
            (int)Math.Max(5_000L, 10_000L + (long)TrenchShareBp(type) * (digCostBp - 10_000) / 10_000);

        /// <summary>
        /// What a buried line along <paramref name="path"/> costs to build,
        /// cents, from its ordinary price <paramref name="baseCents"/>: the
        /// trench priced by the ground along it. Overhead lines, and any line
        /// with no geology (<paramref name="columnAt"/> null), cost the ordinary price.
        /// </summary>
        public static long LineCostCents(Func<float, float, GroundColumn> columnAt, LineType type, IReadOnlyList<(float x, float z)> path, long baseCents)
        {
            float depth = Depth(type);
            if (columnAt == null || depth <= 0f || baseCents <= 0)
            {
                return baseCents;
            }

            return Scale(baseCents, LineFactorBp(type, AlongDigCostBp(columnAt, path, depth)));
        }

        /// <summary>
        /// The pipes and cables under a road along <paramref name="path"/>
        /// (each line with the depth of its trench bottom, metres) against the
        /// same in ordinary ground, basis points: each line's
        /// <see cref="LineFactorBp"/> from the ground along the road, weighted
        /// by its price per km. 10 000 with no geology or no buried lines.
        /// </summary>
        public static int ModulesFactorBp(Func<float, float, GroundColumn> columnAt, IReadOnlyList<(LineType type, float depth)> lines,
            IReadOnlyList<(float x, float z)> path)
        {
            if (columnAt == null || lines == null || lines.Count == 0)
            {
                return 10_000;
            }

            List<(float x, float z)> samples = Samples(path);
            if (samples.Count == 0)
            {
                return 10_000;
            }

            var columns = new GroundColumn[samples.Count];
            for (int i = 0; i < samples.Count; i++)
            {
                columns[i] = columnAt(samples[i].x, samples[i].z);
            }

            double weighted = 0.0, weight = 0.0;
            foreach ((LineType type, float depth) in lines)
            {
                if (type == null || type.Overhead || depth <= 0f)
                {
                    continue;
                }

                long dig = 0;
                foreach (GroundColumn c in columns)
                {
                    dig += Excavation.DigCostBp(c, 0f, depth);
                }

                double w = Math.Max(1L, type.CostCentsPerKm);
                weighted += LineFactorBp(type, (int)(dig / columns.Length)) * w;
                weight += w;
            }

            return weight <= 0.0 ? 10_000 : (int)Math.Round(weighted / weight);
        }

        /// <summary><paramref name="cents"/> at <paramref name="factorBp"/> of the ordinary price, rounded.</summary>
        public static long Scale(long cents, int factorBp) => (long)Math.Round(cents * (double)factorBp / 10_000.0, MidpointRounding.AwayFromZero);

        /// <summary>
        /// Average dig cost of the cuttings along a road, basis points: at each
        /// point (<paramref name="cuts"/>: position and how deep the road bed
        /// lies below the ground there, metres) the ground from the surface
        /// down to the bed, weighted by that depth, so deep cuttings count most.
        /// At most <see cref="MaxSamples"/> points are read, evenly spread.
        /// 10 000 with no geology or no cutting.
        /// </summary>
        public static int CuttingDigCostBp(Func<float, float, GroundColumn> columnAt, IReadOnlyList<(float x, float z, float cut)> cuts)
        {
            if (columnAt == null || cuts == null || cuts.Count == 0)
            {
                return 10_000;
            }

            int stride = (cuts.Count + MaxSamples - 1) / MaxSamples;
            double weighted = 0.0, depth = 0.0;
            for (int k = 0; k < cuts.Count; k += stride)
            {
                (float x, float z, float cut) = cuts[k];
                if (cut <= 0f)
                {
                    continue;
                }

                weighted += (double)Excavation.DigCostBp(columnAt(x, z), 0f, cut) * cut;
                depth += cut;
            }

            return depth <= 0.0 ? 10_000 : (int)Math.Round(weighted / depth);
        }

        /// <summary>
        /// Earthworks priced at <paramref name="ordinaryCost"/> for
        /// <paramref name="cut"/> + <paramref name="fill"/> cubic metres moved
        /// at one rate, repriced with the cut at <paramref name="digCostBp"/>
        /// of that rate and the fill unchanged (as <c>Zoning.SlopedSite.EarthworksCost</c>).
        /// </summary>
        public static double EarthworksCost(double ordinaryCost, double cut, double fill, int digCostBp)
        {
            double volume = cut + fill;
            if (volume <= 0.0 || ordinaryCost <= 0.0)
            {
                return ordinaryCost;
            }

            return ordinaryCost * (cut * digCostBp / 10_000.0 + fill) / volume;
        }

        static double Distance((float x, float z) a, (float x, float z) b)
        {
            double dx = b.x - a.x, dz = b.z - a.z;
            return Math.Sqrt(dx * dx + dz * dz);
        }
    }
}
