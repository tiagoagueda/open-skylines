using System;
using System.Collections.Generic;
using OpenSkylines.Core.Roads.Lanes;

namespace OpenSkylines.Core.Transit
{
    /// <summary>
    /// Tram stops on islands in the street, and how a tram turns at the end of
    /// its line (#193). An island stop stands on a raised platform in the
    /// carriageway beside the track: on the median between the two tracks when
    /// the street has one (a central platform both tracks serve), otherwise
    /// beside the track on the side the player points at, between the track and
    /// the traffic lane. At a terminus a double-ended tram changes ends at a
    /// crossover and goes back on the other track; a single-ended one (or a
    /// double-ended one for which it is quicker) drives on to the turning loop
    /// at the end of the track.
    /// </summary>
    public static class TramStops
    {
        /// <summary>Width of a side island's platform, metres: the stop stands at its middle.</summary>
        public const float IslandWidthMetres = 2.5f;

        /// <summary>Narrowest median between the tracks that takes a central platform, metres.</summary>
        public const float MinCentralIslandMetres = 2f;

        /// <summary>The driver walking to the other cab before the tram goes back, seconds: what a crossover costs over the loop.</summary>
        public const float ChangeEndsSeconds = 60f;

        /// <summary>
        /// Where an island stop goes across a street, for a cursor
        /// <paramref name="cursorOffset"/> metres from the centre line (positive
        /// to the right, as <c>CrossSection.LaneOffset</c>): the island's middle
        /// (<paramref name="offset"/>) and which way the stop faces its track
        /// (<paramref name="facing"/>, +1 to the right, -1 to the left).
        /// False when the street has no tram track, or the cursor is not over the
        /// track or a platform's width beside it (the stop then goes on the pavement).
        /// </summary>
        public static bool Island(IReadOnlyList<LaneType> types, IReadOnlyList<float> widths, float cursorOffset, out float offset, out float facing)
        {
            offset = 0f;
            facing = -1f;
            int n = Math.Min(types.Count, widths.Count);
            float total = 0f;
            for (int i = 0; i < n; i++) total += widths[i];

            // Edges of every strip, and the outermost tracks.
            var left = new float[n];
            float x = -total * 0.5f;
            int first = -1, last = -1;
            for (int i = 0; i < n; i++)
            {
                left[i] = x;
                x += widths[i];
                if (types[i] == LaneType.LightRail)
                {
                    if (first < 0) first = i;
                    last = i;
                }
            }

            if (first < 0)
            {
                return false;
            }

            float trackLeft = left[first], trackRight = left[last] + widths[last];
            if (cursorOffset < trackLeft - IslandWidthMetres || cursorOffset > trackRight + IslandWidthMetres)
            {
                return false;
            }

            // A median between the tracks: a central platform that serves both.
            for (int i = first + 1; i < last; i++)
            {
                if (IsRaised(types[i]) && widths[i] >= MinCentralIslandMetres)
                {
                    offset = left[i] + widths[i] * 0.5f;
                    facing = cursorOffset >= offset ? -1f : 1f;
                    return true;
                }
            }

            // Otherwise beside the outer track on the cursor's side.
            if (cursorOffset >= (trackLeft + trackRight) * 0.5f)
            {
                offset = trackRight + IslandWidthMetres * 0.5f;
                facing = -1f;
            }
            else
            {
                offset = trackLeft - IslandWidthMetres * 0.5f;
                facing = 1f;
            }

            return true;
        }

        /// <summary>Whether a stop <paramref name="stopOffset"/> metres from the centre line of a street <paramref name="halfWidth"/> metres wide stands in the street (on an island), not on its pavement.</summary>
        public static bool InTheStreet(float stopOffset, float halfWidth) => Math.Abs(stopOffset) < halfWidth;

        /// <summary>
        /// Whether a double-ended tram at a terminus changes ends at the
        /// crossover rather than going on to the loop: when only going back
        /// reaches the next stop, or going back (with the driver changing ends)
        /// is quicker. Seconds below 0: that way does not reach it.
        /// </summary>
        public static bool ChangesEnds(float forwardSeconds, float backSeconds) =>
            backSeconds >= 0f && (forwardSeconds < 0f || backSeconds + ChangeEndsSeconds < forwardSeconds);

        static bool IsRaised(LaneType type) => type == LaneType.Median || type == LaneType.Planting || type == LaneType.Buffer;
    }
}
