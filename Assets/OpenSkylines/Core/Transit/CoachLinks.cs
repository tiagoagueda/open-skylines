using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Transit
{
    /// <summary>
    /// Coach lines that leave the map (issue #185). A coach line may end at an
    /// external connection, a road that runs off the edge of the map: its
    /// coaches run from the coach terminal through their stops in town to the
    /// map edge, carry on to a town <see cref="DistanceKm"/> away and back
    /// (off the map, as time and kilometres, not as traffic), and come in
    /// again by the same road for the return through the stops. The edge is the
    /// line's far terminus, a stop of its round with a key of its own
    /// (<see cref="EdgeKey"/>) that riders in town do not walk to.
    /// See docs/TRANSIT.md, "Coaches and the coach terminal".
    /// </summary>
    public static class CoachLinks
    {
        /// <summary>How far from the point the player gave the road leaving the map may be, metres.</summary>
        public const float SnapMetres = 150f;

        /// <summary>The town at the other end, km beyond the map edge: by default, and the range the player may set.</summary>
        public const int DefaultDistanceKm = 60;
        public const int MinDistanceKm = 5;
        public const int MaxDistanceKm = 800;

        /// <summary>A coach's average speed beyond the map, on main roads and motorways, km/h.</summary>
        public const int OutsideKmh = 75;

        /// <summary>The rest at the far town between arriving and leaving again, seconds.</summary>
        public const int FarLayoverSeconds = 20 * 60;

        /// <summary>Stop keys of map edges lie below this; facility keys (persistent ids) are never negative.</summary>
        const long EdgeKeyBase = -(1L << 40);

        /// <summary>The stop key of a line's way out of the map: one per line, so it stays the same over saves and road edits.</summary>
        public static long EdgeKey(int lineNumber) => EdgeKeyBase - Math.Max(0, lineNumber);

        /// <summary>Whether a stop key is a map edge rather than a stop or station.</summary>
        public static bool IsEdgeKey(long key) => key <= EdgeKeyBase;

        /// <summary>The distance as the player may set it.</summary>
        public static int ClampKm(int km) => Math.Max(MinDistanceKm, Math.Min(MaxDistanceKm, km));

        /// <summary>Metres a coach runs beyond the map on one trip out and back.</summary>
        public static float OutsideMetres(int distanceKm) => 2f * ClampKm(distanceKm) * 1000f;

        /// <summary>Seconds a coach is away beyond the map: out, the rest at the far town, and back.</summary>
        public static int OutsideSeconds(int distanceKm) => (2 * ClampKm(distanceKm) * 3600 + OutsideKmh - 1) / OutsideKmh + FarLayoverSeconds;

        /// <summary>
        /// The road end leaving the map nearest a point, within <see cref="SnapMetres"/>:
        /// an index into <paramref name="ends"/>, or -1. Ties go to the lower id, so
        /// every machine picks the same.
        /// </summary>
        public static int Nearest(IReadOnlyList<(long id, float x, float z)> ends, float x, float z, float within = SnapMetres)
        {
            int best = -1;
            float bestSq = 0f;
            for (int i = 0; i < ends.Count; i++)
            {
                float dx = ends[i].x - x, dz = ends[i].z - z;
                float d = dx * dx + dz * dz;
                if (d > within * within)
                {
                    continue;
                }

                if (best < 0 || d < bestSq || (d == bestSq && ends[i].id < ends[best].id))
                {
                    best = i;
                    bestSq = d;
                }
            }

            return best;
        }

        /// <summary>
        /// A line definition's outbound stops with the map edge as its far
        /// terminus: the stops in town, then the edge. Lines that leave the map
        /// run there and back, whatever shape they were given.
        /// </summary>
        public static void LeaveFrom(TransitLine line, long edgeKey)
        {
            line.Shape = LineShape.TwoWay;
            line.Return.Clear();
            if (line.Outbound.Count == 0 || line.Outbound[line.Outbound.Count - 1] != edgeKey)
            {
                line.Outbound.Add(edgeKey);
            }
        }
    }
}
