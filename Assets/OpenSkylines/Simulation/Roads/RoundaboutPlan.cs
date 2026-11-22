using System.Collections.Generic;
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
    }
}
