using System;
using OpenSkylines.Core.Roads.Lanes;

namespace OpenSkylines.Core.Roads
{
    /// <summary>
    /// Engineering limits of roads: steepest grade and clear height under
    /// structures per road class (from the ruleset in force), and the
    /// dimensions and prices of elevated sections. Read on the main thread
    /// by the road editor and the road tool.
    /// </summary>
    public static class RoadEngineering
    {
        /// <summary>Steepest grade when no ruleset says otherwise (10 %).</summary>
        public const float DefaultMaxGrade = 0.10f;

        /// <summary>Clear height under a structure when no ruleset says otherwise, in metres.</summary>
        public const float DefaultClearance = 4.5f;

        /// <summary>Depth of a viaduct deck, from the road surface to its underside, in metres.</summary>
        public const float DeckDepth = 1.5f;

        /// <summary>
        /// A road at least this high above the ground goes on a viaduct; below it
        /// an embankment is cheaper, so the ground is filled as usual.
        /// </summary>
        public const float ViaductFrom = 6f;

        /// <summary>Distance between piers along a viaduct, in metres.</summary>
        public const float PierSpacing = 30f;

        /// <summary>Thickness of a pier along the road, in metres.</summary>
        public const float PierThickness = 1.6f;

        /// <summary>
        /// Price of a square metre of viaduct deck in a game, before height.
        /// Real concrete viaducts cost a few thousand euros per square metre.
        /// </summary>
        public const double ViaductCostPerSquareMetre = 2_500.0;

        /// <summary>Added to <see cref="ViaductCostPerSquareMetre"/> for each metre of pier height.</summary>
        public const double ViaductCostPerSquareMetrePerMetreHigh = 60.0;

        /// <summary>Thickness of a road tunnel's roof, metres.</summary>
        public const float TunnelRoof = 1.0f;

        /// <summary>Thickness of a road tunnel's floor slab under the road surface, metres.</summary>
        public const float TunnelFloor = 0.5f;

        /// <summary>Thickness of a road tunnel's side walls, metres.</summary>
        public const float TunnelWall = 0.5f;

        /// <summary>Least ground over a road tunnel's roof, metres; shallower is an open cutting.</summary>
        public const float TunnelMinCover = 2.0f;

        /// <summary>Two road heights this close at a crossing meet at a junction.</summary>
        public const float JoinTolerance = 1.5f;

        static readonly float[] s_MaxGrade = new float[8];
        static readonly float[] s_Clearance = new float[8];
        static bool s_Set;

        /// <summary>
        /// Sets the limits from the ruleset in force: <paramref name="limits"/>
        /// gives the grade (fraction) and clearance (metres) for a class, or null
        /// when the ruleset does not cover it. Uncovered collectors and footways
        /// take the local street's limits; anything else the defaults.
        /// </summary>
        public static void Set(Func<RoadClass, (float grade, float clearance)?> limits)
        {
            if (limits == null)
            {
                Reset();
                return;
            }

            (float, float)? local = limits(RoadClass.Local);
            for (int i = 0; i < s_MaxGrade.Length; i++)
            {
                var c = (RoadClass)i;
                (float grade, float clearance)? l = limits(c);
                if (l == null && (c == RoadClass.Collector || c == RoadClass.Footway))
                {
                    l = local;
                }

                s_MaxGrade[i] = l?.grade ?? DefaultMaxGrade;
                s_Clearance[i] = l?.clearance ?? DefaultClearance;
            }

            s_Set = true;
        }

        public static void Reset() => s_Set = false;

        /// <summary>Steepest grade a road of this class may have, as a fraction (0.08 = 8 %).</summary>
        public static float MaxGrade(RoadClass roadClass) =>
            s_Set && (int)roadClass < s_MaxGrade.Length ? s_MaxGrade[(int)roadClass] : DefaultMaxGrade;

        /// <summary>Clear height a road of this class needs under a structure over it, in metres.</summary>
        public static float MinClearance(RoadClass roadClass) =>
            s_Set && (int)roadClass < s_Clearance.Length ? s_Clearance[(int)roadClass] : DefaultClearance;

        /// <summary>
        /// How far below the ground a tunnelled road must run to be in a tunnel:
        /// its clear height, the roof and the least cover over it. Shallower, it
        /// runs in a cutting.
        /// </summary>
        public static float TunnelFrom(RoadClass roadClass) => MinClearance(roadClass) + TunnelRoof + TunnelMinCover;

        /// <summary>Price of a stretch of viaduct in a game: deck area, dearer the higher the piers.</summary>
        public static double ViaductCost(double length, float width, float meanHeight) =>
            length * width * (ViaductCostPerSquareMetre + ViaductCostPerSquareMetrePerMetreHigh * Math.Max(0f, meanHeight));

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Reset();
    }
}
