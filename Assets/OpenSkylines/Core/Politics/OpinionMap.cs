using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Politics
{
    /// <summary>
    /// Households' opinions blended into a smooth map, for the opinion map
    /// mode: each household spreads its view (approval of the mayor, or its
    /// satisfaction on one topic) over the land around its home, weighted by
    /// its electors and fading with distance, and every place shows the
    /// weighted average of what reaches it. Places no household reaches have
    /// no value. Read-only: it never changes the opinions it is built from.
    /// </summary>
    public sealed class OpinionMap
    {
        /// <summary>The measure for approval of the mayor; 0 to 7 are the topics' satisfaction (<see cref="Topic"/>).</summary>
        public const int Approval = -1;

        /// <summary>At most this many grid points a side; larger towns get coarser cells.</summary>
        public const int MaxCells = 256;

        /// <summary>The smallest cell, in metres.</summary>
        public const double MinCellSize = 16;

        /// <summary>Electors' worth of weight a place needs to have a value.</summary>
        public const double MinWeight = 0.5;

        readonly double[] m_Sum;
        readonly double[] m_Weight;

        OpinionMap(int measure, double minX, double minZ, double cellSize, double radius, int width, int height)
        {
            Measure = measure;
            MinX = minX;
            MinZ = minZ;
            CellSize = cellSize;
            Radius = radius;
            Width = width;
            Height = height;
            m_Sum = new double[width * height];
            m_Weight = new double[width * height];
        }

        public int Measure { get; }

        /// <summary>World X and Z of grid point (0, 0); point (i, j) is <see cref="CellSize"/> times (i, j) further.</summary>
        public double MinX { get; }
        public double MinZ { get; }
        public double CellSize { get; }

        /// <summary>How far a household's view reaches, in metres.</summary>
        public double Radius { get; }

        public int Width { get; }
        public int Height { get; }

        /// <summary>Households that were blended in.</summary>
        public int Households { get; private set; }

        /// <summary>The electors' weighted average over the whole town, -1 to 1 (0 when there are none).</summary>
        public double Average { get; private set; }

        /// <summary>
        /// A household's view on a measure, -1 (strongly against, or very
        /// unhappy) to 1, 0 being the line between approving and not.
        /// </summary>
        public static double ValueOf(HouseholdOpinion o, int measure)
        {
            int bp = measure < 0 || measure >= Topics.Count ? o.ApprovalBp : o.Satisfaction[measure];
            return Math.Max(-1.0, Math.Min(1.0, (bp - 5_000) / 5_000.0));
        }

        /// <summary>The map of the running politics' households (an empty map when none).</summary>
        public static OpinionMap Build(Electorate electorate, int measure) =>
            Build(electorate?.Voters ?? Array.Empty<VoterHousehold>(), electorate?.Opinions ?? Array.Empty<HouseholdOpinion>(), measure);

        /// <summary>
        /// Blends <paramref name="opinions"/> (in the same order as
        /// <paramref name="voters"/>, as <see cref="Electorate"/> keeps them)
        /// over the land their homes cover.
        /// </summary>
        public static OpinionMap Build(IReadOnlyList<VoterHousehold> voters, IReadOnlyList<HouseholdOpinion> opinions, int measure)
        {
            int n = Math.Min(voters.Count, opinions.Count);
            double minX = double.MaxValue, minZ = double.MaxValue, maxX = double.MinValue, maxZ = double.MinValue;
            for (int k = 0; k < n; k++)
            {
                if (voters[k].Electors <= 0) continue;
                minX = Math.Min(minX, voters[k].Home.X);
                minZ = Math.Min(minZ, voters[k].Home.Z);
                maxX = Math.Max(maxX, voters[k].Home.X);
                maxZ = Math.Max(maxZ, voters[k].Home.Z);
            }

            if (minX > maxX)
            {
                return new OpinionMap(measure, 0, 0, MinCellSize, 0, 1, 1);
            }

            // Cells fit the town in the grid; a view reaches a few cells, and at least a couple of streets.
            double extent = Math.Max(maxX - minX, maxZ - minZ);
            double cell = MinCellSize;
            double radius = 0;
            for (int pass = 0; pass < 2; pass++)
            {
                radius = Math.Max(200, 4 * cell);
                cell = Math.Max(MinCellSize, (extent + 2 * radius) / (MaxCells - 1));
            }

            radius = Math.Max(200, 4 * cell);
            minX -= radius;
            minZ -= radius;
            int width = Math.Min(MaxCells, (int)Math.Ceiling((maxX + radius - minX) / cell) + 1);
            int height = Math.Min(MaxCells, (int)Math.Ceiling((maxZ + radius - minZ) / cell) + 1);
            var map = new OpinionMap(measure, minX, minZ, cell, radius, width, height);

            double total = 0, totalWeight = 0;
            int reach = (int)Math.Ceiling(radius / cell);
            double r2 = radius * radius;
            for (int k = 0; k < n; k++)
            {
                VoterHousehold v = voters[k];
                if (v.Electors <= 0 || opinions[k] == null) continue;
                double value = ValueOf(opinions[k], measure);
                map.Households++;
                total += value * v.Electors;
                totalWeight += v.Electors;

                double gx = (v.Home.X - minX) / cell, gz = (v.Home.Z - minZ) / cell;
                int ci = (int)Math.Round(gx), cj = (int)Math.Round(gz);
                for (int j = Math.Max(0, cj - reach); j <= Math.Min(height - 1, cj + reach); j++)
                {
                    double dz = (j - gz) * cell;
                    for (int i = Math.Max(0, ci - reach); i <= Math.Min(width - 1, ci + reach); i++)
                    {
                        double dx = (i - gx) * cell;
                        double d2 = dx * dx + dz * dz;
                        if (d2 >= r2) continue;
                        // A smooth bump: full at home, flat to nothing at the edge of its reach.
                        double f = 1 - d2 / r2;
                        double w = v.Electors * f * f;
                        map.m_Sum[j * width + i] += value * w;
                        map.m_Weight[j * width + i] += w;
                    }
                }
            }

            map.Average = totalWeight > 0 ? total / totalWeight : 0;
            return map;
        }

        /// <summary>
        /// The blended view at a world position, -1 to 1, read smoothly
        /// between grid points. False where too few households reach.
        /// </summary>
        public bool TrySample(double x, double z, out double value)
        {
            value = 0;
            double gx = (x - MinX) / CellSize, gz = (z - MinZ) / CellSize;
            if (Households == 0 || gx < 0 || gz < 0 || gx > Width - 1 || gz > Height - 1)
            {
                return false;
            }

            int i0 = Math.Min((int)gx, Math.Max(0, Width - 2)), j0 = Math.Min((int)gz, Math.Max(0, Height - 2));
            int i1 = Math.Min(i0 + 1, Width - 1), j1 = Math.Min(j0 + 1, Height - 1);
            double fx = gx - i0, fz = gz - j0;
            double Lerp(double[] a) =>
                (a[j0 * Width + i0] * (1 - fx) + a[j0 * Width + i1] * fx) * (1 - fz) +
                (a[j1 * Width + i0] * (1 - fx) + a[j1 * Width + i1] * fx) * fz;

            double weight = Lerp(m_Weight);
            if (weight < MinWeight)
            {
                return false;
            }

            value = Math.Max(-1.0, Math.Min(1.0, Lerp(m_Sum) / weight));
            return true;
        }

        /// <summary>A view as a map cell: 0 for no value, 1 (-1) to 255 (1).</summary>
        public static byte Encode(double value) =>
            (byte)(1 + (int)Math.Round((Math.Max(-1.0, Math.Min(1.0, value)) + 1) * 127));

        /// <summary>The view a map cell holds; null for no value.</summary>
        public static double? Decode(byte cell) => cell == 0 ? (double?)null : (cell - 1) / 127.0 - 1;

        /// <summary>
        /// The colour of a view, 0xRRGGBB: red against, pale in the middle,
        /// blue in favour (red and blue stay apart for colour-blind players).
        /// </summary>
        public static int Colour(double value)
        {
            value = Math.Max(-1.0, Math.Min(1.0, value));
            // Red (-1), pale straw (0), blue (+1).
            int[] against = { 0xC0, 0x2A, 0x24 };
            int[] middle = { 0xF2, 0xEC, 0xD2 };
            int[] favour = { 0x1F, 0x6F, 0xC4 };
            int[] end = value < 0 ? against : favour;
            double t = Math.Abs(value);
            int c(int k) => (int)Math.Round(middle[k] + (end[k] - middle[k]) * t);
            return (c(0) << 16) | (c(1) << 8) | c(2);
        }
    }
}
