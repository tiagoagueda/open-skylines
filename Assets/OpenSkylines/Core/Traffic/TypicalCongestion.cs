using System;

namespace OpenSkylines.Core.Traffic
{
    /// <summary>
    /// The congestion commuters expect (issue #179): for every lane, a slow
    /// mean of the share of free speed its vehicles kept, weighted by how many
    /// were on it. It is a second <see cref="LaneCongestion"/> (so it saves,
    /// loads and follows road edits like the live one), folded from the live
    /// measure every <see cref="FoldEveryMeasures"/> measures. A lane counts
    /// only while it has vehicles, so the busy hours weigh most and an empty
    /// road at night does not wash out the morning's queue; the economy, which
    /// hires at midnight, still sees the jams of the day.
    ///
    /// Folding only every few minutes keeps it steady, so the commute times
    /// cached from it last; it is simulation state (fed only from the traffic
    /// simulation at fixed ticks, saved with the traffic from version 8).
    /// </summary>
    public static class TypicalCongestion
    {
        /// <summary>Live measures between folds: every five minutes of the movement clock.</summary>
        public const int FoldEveryMeasures = 30;

        /// <summary>Movement-clock ticks between folds.</summary>
        public const int FoldTicks = LaneCongestion.IntervalTicks * FoldEveryMeasures;

        /// <summary>Weight of one fold for each vehicle on the lane...</summary>
        public const float WeightPerVehicle = 0.02f;

        /// <summary>...up to this (a busy lane follows a lasting change in about an hour).</summary>
        public const float MaxWeight = 0.2f;

        /// <summary>Whether a fold is due at <paramref name="tick"/> (a live measure is due then too).</summary>
        public static bool IsDue(ulong tick) => tick % (ulong)FoldTicks == 0;

        /// <summary>Folds in a day of the movement clock (24 hours at 5 minutes).</summary>
        public const int FoldsADay = 24 * 60 / 5;

        /// <summary>
        /// Whether the day's copy of the expected congestion is due at <paramref name="tick"/>
        /// (once a day of the movement clock, after that tick's fold; issue #550): commute times
        /// route on the copy, so their cache lasts a day instead of emptying at every fold.
        /// </summary>
        public static bool IsDailyDue(ulong tick) => tick % ((ulong)FoldTicks * FoldsADay) == 0;

        /// <summary>
        /// Moves each lane of <paramref name="typical"/> that had vehicles in the
        /// live measure just ended towards the live share, by
        /// <see cref="WeightPerVehicle"/> a vehicle (at most <see cref="MaxWeight"/>).
        /// Lanes without vehicles keep their share. Returns the lanes changed;
        /// <see cref="LaneCongestion.Revision"/> moves only when one did.
        /// </summary>
        public static int Fold(LaneCongestion typical, LaneCongestion live)
        {
            if (typical == null || live == null)
            {
                return 0;
            }

            int changed = 0;
            int lanes = Math.Min(typical.Lanes, live.Lanes);
            for (int l = 0; l < lanes; l++)
            {
                int vehicles = live.MeasuredVehicles(l);
                if (vehicles <= 0)
                {
                    continue;
                }

                float before = typical.ShareOf(l);
                float weight = Math.Min(MaxWeight, vehicles * WeightPerVehicle);
                float next = before + (live.ShareOf(l) - before) * weight;

                // Within a hair of free counts as free, so lanes do not stay "slowed" for ever.
                if (next > 0.999f)
                {
                    next = 1f;
                }

                if (next != before)
                {
                    typical.SetShare(l, next);
                    changed++;
                }
            }

            return changed;
        }
    }
}
