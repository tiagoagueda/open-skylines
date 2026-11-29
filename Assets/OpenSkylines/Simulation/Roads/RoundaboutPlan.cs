using System.Collections.Generic;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Roads
{
    /// <summary>
    /// What placing a roundabout would do, worked out without changing anything:
    /// where its centre lands (on a junction, on a road or on open ground), the
    /// roads it takes in, and why it would be refused. The road tool shows it as
    /// the preview; <see cref="RoadNetworkEditor.BuildRoundabout"/> refuses a
    /// roundabout whose plan is not valid.
    /// </summary>
    public sealed class RoundaboutPlan
    {
        public enum Problem
        {
            None,

            /// <summary>Part of the ring would be off the map.</summary>
            OutsideMap,

            /// <summary>Part of the ring would be in water.</summary>
            Water,

            /// <summary>A road on a bridge or in a tunnel passes through the place.</summary>
            OnStructure,

            /// <summary>A road passes so close to the ring that they would overlap without meeting.</summary>
            RoadTooClose,

            /// <summary>Two roads would join the ring too close together.</summary>
            ArmsTooClose,

            /// <summary>A junction just outside the ring would leave a stub of road too short to keep.</summary>
            JunctionTooClose,

            /// <summary>A road with tram track reaches the ring, which has none to carry it on.</summary>
            TramTrack,
        }

        public Problem Issue;
        public bool Valid => Issue == Problem.None;

        public RoundaboutSize Size;
        public RoundaboutSpec Spec;
        public float3 Centre;

        /// <summary>The junction the roundabout replaces, or Entity.Null.</summary>
        public Entity Junction;

        /// <summary>The road it was placed on (when not on a junction), or Entity.Null.</summary>
        public Entity Road;

        /// <summary>Angles (from +X towards +Z, radians) where roads join the ring.</summary>
        public readonly List<float> ArmAngles = new List<float>();

        /// <summary>Segments the roundabout cuts or removes.</summary>
        public int RoadsTaken;

        /// <summary>The ring's cross-section; null when the plan is not valid.</summary>
        public CrossSection Ring;

        /// <summary>What the ring itself costs, earthworks apart (the scenario editor charges nothing).</summary>
        public RoadCostEstimate Construction = new RoadCostEstimate();

        /// <summary>What keeping the ring would cost its owner a year, in cents.</summary>
        public long UpkeepPerYearCents;

        /// <summary>A state road is taken in, or the ring would be one: only the state may build it.</summary>
        public bool StateRoad;

        /// <summary>
        /// Why the municipality may not build it (translatable): it would destroy
        /// another level's line under a road it takes in, one the ring does not
        /// carry on (issue #818). Null when none would go.
        /// </summary>
        public string StateLineRefusal;

        /// <summary>The ring's segments once built (<see cref="RoadNetworkEditor.BuildRoundabout"/>), so the build can note what was paid for each (issue #543).</summary>
        public readonly List<Entity> RingSegments = new List<Entity>();
    }
}
