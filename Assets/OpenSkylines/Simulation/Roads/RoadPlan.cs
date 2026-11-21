using System.Collections.Generic;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Terrain;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Roads
{
    /// <summary>
    /// What building a road would do, worked out without changing anything:
    /// whether it is allowed, its height profile, where it needs earthworks or
    /// a viaduct, which roads it joins or passes over, and the price. The road
    /// tool shows it as the preview; <see cref="RoadNetworkEditor.BuildRoad(Unity.Entities.EntityManager, Bezier3, Core.Roads.Lanes.CrossSection, RoadVerticalMode, TerraformContext, out TerraformResult, out RoadGrading.StructureResult)"/>
    /// refuses a road whose plan is not valid.
    /// </summary>
    public sealed class RoadPlan
    {
        public enum Problem
        {
            None,

            /// <summary>Shorter than <see cref="RoadSpec.MinSegmentLength"/>, or both ends on the same junction.</summary>
            TooShort,

            /// <summary>The cross-section does not validate.</summary>
            BadCrossSection,

            /// <summary>Leaves the map.</summary>
            OutsideMap,

            /// <summary>Runs through water off a viaduct, or ends in water.</summary>
            Water,

            /// <summary>The constant slope is steeper than the road class allows.</summary>
            TooSteep,

            /// <summary>Crosses a road too close above or below it to pass, and not level enough to join it.</summary>
            CrossingHeight,
        }

        public RoadVerticalMode Mode;
        public Problem Issue;
        public bool Valid => Issue == Problem.None;

        /// <summary>Heights of the road's two ends, in metres.</summary>
        public float StartHeight;
        public float EndHeight;

        /// <summary>Steepest grade along the road, and the most its class allows (fractions).</summary>
        public float Grade;
        public float MaxGrade;

        /// <summary>Estimated cut and fill, and its price.</summary>
        public TerraformResult Earthworks;

        /// <summary>Length and price of viaduct.</summary>
        public RoadGrading.StructureResult Structures;

        /// <summary>Existing roads it would join at a new junction, and pass over or under.</summary>
        public int Junctions;
        public int GradeSeparations;

        /// <summary>The centre line with heights, piece by piece between junctions, for the preview.</summary>
        public readonly List<float3> Profile = new List<float3>();

        /// <summary>For each <see cref="Profile"/> point: carried on a viaduct.</summary>
        public readonly List<bool> OnStructure = new List<bool>();

        /// <summary>Where each piece of <see cref="Profile"/> begins (pieces are not joined to each other).</summary>
        public readonly List<int> PieceStarts = new List<int>();

        /// <summary>Everything it costs in the context it was planned in.</summary>
        /// <summary>The road itself: paving, trees, pipes and cables, track, wires, chargers (preview only; nothing in the scenario editor).</summary>
        public RoadCostEstimate Construction = new RoadCostEstimate();

        /// <summary>What keeping the road would cost its owner a year, in cents.</summary>
        public long UpkeepPerYearCents;

        /// <summary>Roads of this kind are the state's: the municipality cannot build them, and the state pays.</summary>
        public bool StateRoad;

        public double TotalCost => Earthworks.Cost + Structures.Cost + Construction.Total / 100.0;
    }
}
