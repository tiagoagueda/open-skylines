using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>
    /// How broadband shapes where businesses grow and settle. A place's
    /// broadband quality is how its speed (as felt: <see cref="Telecom.Felt"/>)
    /// compares with what people expect that year (<see cref="Telecom.ExpectedKbps"/>):
    /// nothing is 0, just enough is 1000, ten times enough (fibre when 100
    /// Mbit/s is expected) is the most, <see cref="BestQualityPermille"/>. Each
    /// use of floor area weighs it differently (<see cref="SensitivityPermille"/>):
    /// offices strongly, shops less, industry a little, homes barely, farms not
    /// at all. The resulting factor multiplies a developer's daily chance on a
    /// plot and divides a firm's distance to a site. Integer arithmetic only:
    /// the same on every machine.
    /// </summary>
    public static class BroadbandDemand
    {
        /// <summary>Quality of a link exactly as fast as expected, thousandths.</summary>
        public const int EnoughPermille = 1000;

        /// <summary>The best quality, reached at ten times what is expected, thousandths.</summary>
        public const int BestQualityPermille = 1250;

        /// <summary>
        /// How much each use of floor area cares about broadband, thousandths, in
        /// the order of <c>BuildingUse</c>: housing, shops, offices, industry, farming.
        /// </summary>
        public static readonly int[] SensitivityPermille = { 100, 400, 800, 200, 0 };

        /// <summary>A factor never falls below this, thousandths, so a weighed distance stays finite.</summary>
        public const int MinFactorPermille = 50;

        /// <summary>
        /// Quality of a link this fast when this much is expected, thousandths:
        /// in a straight line from nothing to enough, then up to
        /// <see cref="BestQualityPermille"/> at ten times enough. When nothing is
        /// expected yet (before the web) every place is enough.
        /// </summary>
        public static int QualityPermille(long feltKbps, long expectedKbps)
        {
            if (expectedKbps <= 0) return EnoughPermille;
            if (feltKbps <= 0) return 0;
            if (feltKbps < expectedKbps) return (int)(feltKbps * EnoughPermille / expectedKbps);
            long bonus = (BestQualityPermille - EnoughPermille) * (feltKbps - expectedKbps) / (9 * expectedKbps);
            return EnoughPermille + (int)Math.Min(BestQualityPermille - EnoughPermille, bonus);
        }

        /// <summary>
        /// How much a mix of uses cares, thousandths: each use's sensitivity
        /// weighed by its share (floor area, or a zone's allowed share). No
        /// weight at all cares not at all.
        /// </summary>
        public static int MixSensitivityPermille(IReadOnlyList<long> weightByUse)
        {
            long sum = 0, total = 0;
            for (int u = 0; u < weightByUse.Count && u < SensitivityPermille.Length; u++)
            {
                long w = Math.Max(0, weightByUse[u]);
                sum += w * SensitivityPermille[u];
                total += w;
            }

            return total == 0 ? 0 : (int)(sum / total);
        }

        /// <summary>
        /// What broadband of this quality does to something with this
        /// sensitivity, thousandths: 1000 at enough, down to 1000 less the
        /// sensitivity with nothing, a little above with the best.
        /// </summary>
        public static int FactorPermille(int sensitivityPermille, int qualityPermille)
        {
            int s = Math.Max(0, Math.Min(1000, sensitivityPermille));
            int q = Math.Max(0, Math.Min(BestQualityPermille, qualityPermille));
            return Math.Max(MinFactorPermille, 1000 + s * (q - EnoughPermille) / 1000);
        }

        /// <summary>A distance as a firm weighs it: further where the broadband factor is low, nearer where it is high.</summary>
        public static long WeighedDistance(long distance, int factorPermille) =>
            (Math.Max(0, distance) + SettleSlackM) * 1000 / Math.Max(MinFactorPermille, factorPermille);

        /// <summary>
        /// Metres added to every distance before weighing it, so that even the
        /// site next door is passed over for one with much better broadband a
        /// little further away.
        /// </summary>
        public const long SettleSlackM = 500;
    }

    /// <summary>
    /// Broadband by area: the average felt speed of the buildings in squares
    /// of ground (<see cref="CellM"/>), read over the square around a point
    /// and its eight neighbours. Where no building around has been served yet
    /// nothing is known. Deterministic: integer sums, whatever the order.
    /// </summary>
    public sealed class BroadbandMap
    {
        /// <summary>Side of a square, metres.</summary>
        public const int CellM = 200;

        readonly Dictionary<(long, long), (long sum, long count)> m_Cells = new Dictionary<(long, long), (long, long)>();

        public int Count { get; private set; }

        static (long, long) Cell(float x, float z) => ((long)Math.Floor(x / CellM), (long)Math.Floor(z / CellM));

        /// <summary>Adds a building's link (its technology and busy-hour speed).</summary>
        public void Add(float x, float z, TelecomTechnology data, long kbps)
        {
            (long, long) c = Cell(x, z);
            m_Cells.TryGetValue(c, out (long sum, long count) v);
            m_Cells[c] = (v.sum + Telecom.Felt(data, Math.Max(0, kbps)), v.count + 1);
            Count++;
        }

        /// <summary>The average felt speed around a point, kbit/s, or false when no building around is known.</summary>
        public bool TryFeltKbps(float x, float z, out long kbps)
        {
            (long cx, long cz) = Cell(x, z);
            long sum = 0, count = 0;
            for (long dx = -1; dx <= 1; dx++)
            {
                for (long dz = -1; dz <= 1; dz++)
                {
                    if (m_Cells.TryGetValue((cx + dx, cz + dz), out (long sum, long count) v))
                    {
                        sum += v.sum;
                        count += v.count;
                    }
                }
            }

            kbps = count == 0 ? 0 : sum / count;
            return count > 0;
        }

        /// <summary>The factor for something with this sensitivity at a point, thousandths: 1000 where nothing is known.</summary>
        public int FactorPermille(float x, float z, int sensitivityPermille, long expectedKbps) =>
            TryFeltKbps(x, z, out long kbps)
                ? BroadbandDemand.FactorPermille(sensitivityPermille, BroadbandDemand.QualityPermille(kbps, expectedKbps))
                : 1000;
    }
}
