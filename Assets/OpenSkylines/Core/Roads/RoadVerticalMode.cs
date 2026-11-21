namespace OpenSkylines.Core.Roads
{
    /// <summary>
    /// How a road meets the height of the ground. Chosen in the road tool and
    /// kept on each segment. Part of the save format.
    /// </summary>
    public enum RoadVerticalMode : byte
    {
        /// <summary>The profile follows smoothed ground within the grade limit; the ground is graded to it.</summary>
        FollowTerrain,

        /// <summary>One even grade from end to end; the ground is cut and filled to it through layer 1.</summary>
        ConstantSlopeGraded,

        /// <summary>
        /// One even grade from end to end; where the road runs high above the
        /// ground it is carried on a viaduct with piers, and where it runs below
        /// it goes through a cutting.
        /// </summary>
        ConstantSlopeElevated,
    }
}
