using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Underground
{
    /// <summary>
    /// Where a road laid in tunnel mode bends to dive under water. A road runs
    /// at one even grade between its ends; where that line would go through
    /// open water (neither deep enough under the bed for a tunnel nor high
    /// enough over the surface for a bridge), it instead drops from its start
    /// at a set grade to tunnel depth under the deepest of the water, runs
    /// level, and climbs to its end. The bends become nodes of the road, so
    /// each piece keeps an even grade, and the tunnel is its own stretch
    /// between the portals on the ramps. Pure: heights are given per sample.
    /// </summary>
    public static class TunnelDive
    {
        /// <summary>One point along the road.</summary>
        public struct Sample
        {
            /// <summary>Distance from the start along the road, metres (plan).</summary>
            public float S;

            /// <summary>The road's height there as drawn, at its even grade.</summary>
            public float Road;

            /// <summary>The ground, or under water the bed.</summary>
            public float Ground;

            /// <summary>Open water over the ground here.</summary>
            public bool Wet;

            /// <summary>The water's surface (meaningful when <see cref="Wet"/>).</summary>
            public float Surface;
        }

        /// <summary>
        /// Whether the road at height <paramref name="road"/> would run through the
        /// water at this sample: wet, shallower than <paramref name="from"/> under
        /// the bed and lower than <paramref name="overWater"/> over the surface.
        /// </summary>
        public static bool InWater(in Sample sample, float road, float from, float overWater) =>
            sample.Wet && sample.Ground - road < from - 1e-3f && road < sample.Surface + overWater;

        /// <summary>
        /// The bends (distance along, height) that take the road under the water,
        /// added to <paramref name="into"/>. Returns false, adding nothing, when
        /// the road keeps out of the water as drawn or when no dive at
        /// <paramref name="grade"/> fits (the water reaches too close to an end).
        /// </summary>
        /// <param name="from">Depth of the road under the ground where a tunnel begins.</param>
        /// <param name="overWater">Height over the surface that a bridge needs.</param>
        /// <param name="grade">Grade of the ramps (a fraction).</param>
        /// <param name="margin">Extra depth under the deepest of the bed.</param>
        /// <param name="minPiece">Shortest piece of road between bends; a ramp shorter than this merges with the level part.</param>
        public static bool Bends(IReadOnlyList<Sample> samples, float startHeight, float endHeight, float from, float overWater,
            float grade, float margin, float minPiece, List<(float s, float height)> into)
        {
            if (samples == null || samples.Count < 2 || grade <= 0f)
            {
                return false;
            }

            bool stuck = false;
            float deepest = float.PositiveInfinity;
            foreach (Sample p in samples)
            {
                if (!p.Wet)
                {
                    continue;
                }

                stuck |= InWater(p, p.Road, from, overWater);
                deepest = Math.Min(deepest, p.Ground - from - margin);
            }

            if (!stuck)
            {
                return false;
            }

            float length = samples[samples.Count - 1].S;
            float level = Math.Min(deepest, Math.Min(startHeight, endHeight));
            float down = (startHeight - level) / grade;
            float up = length - (endHeight - level) / grade;
            var bends = new List<(float s, float height)>();
            if (down >= up)
            {
                // The ramps meet before reaching the level: one bend at the bottom of a V.
                float s = (startHeight - endHeight + grade * length) / (2f * grade);
                if (s >= minPiece && length - s >= minPiece)
                {
                    bends.Add((s, startHeight - grade * s));
                }
            }
            else
            {
                if (down >= minPiece) bends.Add((down, level));
                if (length - up >= minPiece && up - (bends.Count > 0 ? down : 0f) >= minPiece) bends.Add((up, level));
            }

            if (bends.Count == 0)
            {
                return false;
            }

            foreach (Sample p in samples)
            {
                if (InWater(p, HeightAt(bends, p.S, startHeight, endHeight, length), from, overWater))
                {
                    return false;
                }
            }

            into.AddRange(bends);
            return true;
        }

        /// <summary>The height at <paramref name="s"/> of the road broken at the bends (in order along it).</summary>
        public static float HeightAt(IReadOnlyList<(float s, float height)> bends, float s, float startHeight, float endHeight, float length)
        {
            float s0 = 0f, h0 = startHeight;
            for (int i = 0; i <= bends.Count; i++)
            {
                float s1 = i < bends.Count ? bends[i].s : length;
                float h1 = i < bends.Count ? bends[i].height : endHeight;
                if (s <= s1 || i == bends.Count)
                {
                    return s1 - s0 > 1e-6f ? h0 + (h1 - h0) * Math.Max(0f, Math.Min(1f, (s - s0) / (s1 - s0))) : h1;
                }

                s0 = s1;
                h0 = h1;
            }

            return endHeight;
        }
    }
}
