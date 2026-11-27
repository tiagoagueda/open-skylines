using System;

namespace OpenSkylines.Core.Roads.Bridges
{
    /// <summary>
    /// Junctions and slip ramps on viaducts (issue #164), the rules the road
    /// editor and the bridge drawing share:
    /// <list type="bullet">
    /// <item>A road meeting a viaduct at its height (within the join tolerance)
    /// where it is itself carried on structures joins it at a junction in the
    /// air, which stands on a pier.</item>
    /// <item>A road with an end on a road in the air is a ramp: it comes down at
    /// an even grade on structures where high and on an embankment lower down,
    /// whatever slope mode it was drawn with, never as earth piled under the deck.</item>
    /// <item>A ramp is at least its rise over the grade limit long.</item>
    /// </list>
    /// Unity-free.
    /// </summary>
    public static class ViaductRamps
    {
        /// <summary>A point of road at <paramref name="height"/> stands in the air over <paramref name="ground"/>: high enough to be on a viaduct.</summary>
        public static bool Aloft(float height, float ground, BridgeRules rules) => height - ground >= rules.ViaductFrom;

        /// <summary>
        /// Whether a road drawn to keep to the ground (following it, or graded
        /// to a constant slope) must be carried on structures where high instead,
        /// because one of its ends joins a road in the air.
        /// </summary>
        public static bool MustElevate(bool elevates, bool startAloft, bool endAloft) => !elevates && (startAloft || endAloft);

        /// <summary>
        /// Whether a crossing with a road on a viaduct is a junction at height:
        /// the new road is carried on structures too and runs within
        /// <paramref name="tolerance"/> metres of the viaduct's height there
        /// (<paramref name="over"/>, positive when above it).
        /// </summary>
        public static bool JoinsAtHeight(bool elevates, float over, float tolerance) => elevates && Math.Abs(over) <= tolerance;

        /// <summary>
        /// The shortest ramp, in metres along the ground, that climbs
        /// <paramref name="rise"/> metres within <paramref name="maxGrade"/> (a
        /// fraction); infinite with no grade allowed.
        /// </summary>
        public static float LeastLength(float rise, float maxGrade) =>
            maxGrade > 0f ? Math.Abs(rise) / maxGrade : float.PositiveInfinity;
    }
}
