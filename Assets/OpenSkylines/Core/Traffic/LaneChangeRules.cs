using System;

namespace OpenSkylines.Core.Traffic
{
    /// <summary>
    /// How drivers decide to change lanes (see docs/design/TRAFFIC.md, "Lane changes").
    /// Gaps are judged with the Intelligent Driver Model the traffic already drives by,
    /// following MOBIL (Kesting, Treiber and Helbing, "General lane-changing model MOBIL
    /// for car-following models", 2007; no code was ported):
    /// <list type="bullet">
    /// <item><b>Safety.</b> A gap on the other lane is taken only when there is room
    /// beside the vehicle and neither it nor the vehicle that would then be behind it has
    /// to brake harder than a safe deceleration. The safe deceleration grows as a vehicle
    /// that must change runs out of road (<see cref="Urgency"/>), so a driver near the
    /// line takes a tighter gap.</item>
    /// <item><b>Incentive.</b> A change a driver may choose (overtaking) is made only
    /// when it gains more acceleration than <see cref="Threshold"/>, counting what the
    /// vehicles behind lose, times <see cref="Politeness"/>. Drivers keep to the near
    /// side (the right where traffic keeps right) unless the far lane is better by
    /// <see cref="KeepNearSideBias"/>.</item>
    /// </list>
    /// Pure arithmetic, the same on every machine.
    /// </summary>
    public static class LaneChangeRules
    {
        /// <summary>Hardest a driver will make anyone brake for a change it chooses, m/s².</summary>
        public const float ComfortDecel = 2f;

        /// <summary>Hardest braking accepted for a change it must make, at the line, m/s².</summary>
        public const float UrgentDecel = 6f;

        /// <summary>Weight of the vehicles behind in a chosen change (MOBIL's p).</summary>
        public const float Politeness = 0.3f;

        /// <summary>Gain in acceleration a chosen change must bring, m/s².</summary>
        public const float Threshold = 0.2f;

        /// <summary>Extra gain needed to move away from the near side, and given up to move back to it, m/s².</summary>
        public const float KeepNearSideBias = 0.3f;

        /// <summary>
        /// Extra gain needed for a chosen change that takes a driver further from the lane its
        /// route needs at the end of the street, m/s².
        /// </summary>
        public const float RouteBias = 0.5f;

        /// <summary>
        /// Gain given up for a chosen change that brings a driver nearer the lane its route
        /// needs, m/s²: more than the far side's bias, so drivers get into the lane of their
        /// turn early, where the gaps are, rather than at the line.
        /// </summary>
        public const float TowardsRouteBias = 0.8f;

        /// <summary>Metres before the end of a lane over which a change the route needs becomes urgent.</summary>
        public const float MandatoryLookahead = 150f;

        /// <summary>A driver chooses no change within this many metres of the end of the lane.</summary>
        public const float NoChoiceWithin = 40f;

        /// <summary>Seconds between two changes a driver chooses.</summary>
        public const float CooldownSeconds = 4f;

        /// <summary>Seconds a change takes to draw: the vehicle slides across over this long.</summary>
        public const float BlendSeconds = 1.5f;

        /// <summary>Seconds a vehicle waits at the line for a gap it must take before it looks for another way.</summary>
        public const float PatienceSeconds = 20f;

        /// <summary>
        /// Intelligent Driver Model acceleration, m/s²: from speed <paramref name="v"/> towards
        /// <paramref name="v0"/>, <paramref name="gap"/> metres behind a vehicle doing
        /// <paramref name="leaderSpeed"/> (positive infinity: nobody ahead). Never below -9.
        /// </summary>
        public static float Idm(float v, float v0, float gap, float leaderSpeed, float accel, float decel, float minGap, float headway)
        {
            v0 = Math.Max(v0, 0.1f);
            float ratio = v / v0;
            float free = 1f - ratio * ratio * ratio * ratio;
            if (float.IsPositiveInfinity(gap))
            {
                return accel * free;
            }

            float s = Math.Max(gap, 0.01f);
            float desired = minGap + Math.Max(0f, v * headway + v * (v - leaderSpeed) / (2f * MathF.Sqrt(Math.Max(accel * decel, 1e-4f))));
            float interaction = desired / s;
            return Math.Max(accel * (free - interaction * interaction), -9f);
        }

        /// <summary>0 far from the line, rising to 1 at it, for a change the route needs.</summary>
        public static float Urgency(float metresLeft) => Clamp01(1f - metresLeft / MandatoryLookahead);

        /// <summary>The hardest braking a change may cause, from comfortable to urgent.</summary>
        public static float SafeDecel(float urgency) => ComfortDecel + (UrgentDecel - ComfortDecel) * Clamp01(urgency);

        /// <summary>
        /// The least bumper gap taken on either side: the driver's usual stopped gap when
        /// there is no hurry, down to half a metre at the line.
        /// </summary>
        public static float MinSideGap(float minGap, float urgency) => minGap + (0.5f - minGap) * Clamp01(urgency);

        /// <summary>
        /// Gap acceptance: room ahead and behind on the other lane (bumper gaps, metres,
        /// against their least), and neither the changer (<paramref name="ownAccelAfter"/>)
        /// nor its new follower (<paramref name="followerAccelAfter"/>) braking harder
        /// than <paramref name="safeDecel"/>.
        /// </summary>
        public static bool Accepts(float leadGap, float minLead, float followGap, float minFollow,
            float ownAccelAfter, float followerAccelAfter, float safeDecel) =>
            leadGap >= minLead && followGap >= minFollow && ownAccelAfter >= -safeDecel && followerAccelAfter >= -safeDecel;

        /// <summary>
        /// MOBIL's incentive for a chosen change, m/s²: what the driver gains, plus
        /// <see cref="Politeness"/> times what the new and the old follower gain (usually
        /// a loss). Each pair is the acceleration after the change and now.
        /// </summary>
        public static float Incentive(float ownAfter, float ownNow, float newFollowerAfter, float newFollowerNow,
            float oldFollowerAfter, float oldFollowerNow) =>
            ownAfter - ownNow + Politeness * (newFollowerAfter - newFollowerNow + oldFollowerAfter - oldFollowerNow);

        /// <summary>
        /// The gain a chosen change must beat: <see cref="Threshold"/>, plus
        /// <see cref="KeepNearSideBias"/> towards the far side, less it towards the near side.
        /// </summary>
        public static float Needed(bool towardsNearSide) => Threshold + (towardsNearSide ? -KeepNearSideBias : KeepNearSideBias);

        static float Clamp01(float x) => x < 0f ? 0f : x > 1f ? 1f : x;
    }
}
