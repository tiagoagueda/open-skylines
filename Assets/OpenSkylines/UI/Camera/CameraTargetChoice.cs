using System;
using System.Collections.Generic;

namespace OpenSkylines.UI
{
    /// <summary>
    /// How the city's camera target sources (<c>CityCameraTargets</c>)
    /// answer "a citizen (vehicle, building) near here": one of the few nearest
    /// to the view, the seed choosing which, so pressing C again moves to
    /// another person close by rather than to the far side of the city.
    /// Unity-free (CameraTargetChoiceTests).
    /// </summary>
    public static class CameraTargetChoice
    {
        /// <summary>How many of the nearest the seed chooses among.</summary>
        public const int Nearby = 8;

        /// <summary>
        /// Index of the chosen candidate, from their squared distances to the
        /// view, or -1 when there is none. The same distances and seed always
        /// give the same answer (ties go to the lower index).
        /// </summary>
        public static int Pick(IReadOnlyList<float> distancesSq, uint seed, int nearby = Nearby)
        {
            int n = distancesSq?.Count ?? 0;
            if (n == 0)
            {
                return -1;
            }

            var order = new int[n];
            for (int i = 0; i < n; i++) order[i] = i;
            Array.Sort(order, (a, b) =>
            {
                int c = distancesSq[a].CompareTo(distancesSq[b]);
                return c != 0 ? c : a.CompareTo(b);
            });

            int k = Math.Min(Math.Max(1, nearby), n);
            return order[(int)(seed % (uint)k)];
        }
    }
}
