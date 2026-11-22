using OpenSkylines.Core.Roads.Lanes;
using Unity.Entities;

namespace OpenSkylines.Core.Roads
{
    /// <summary>
    /// What the player set at a road node: who goes first, signal timings, a toll.
    /// Absent (or <see cref="JunctionSettings.Auto"/>) means the game chooses.
    /// Saved by the core.junctions section.
    /// </summary>
    public struct RoadJunctionSettings : IComponentData
    {
        public JunctionSettings Settings;
    }

    /// <summary>What the player set for one road where it meets this node: its priority and crossing.</summary>
    [InternalBufferCapacity(4)]
    public struct JunctionArmSetting : IBufferElementData
    {
        /// <summary>The road segment the setting is for; ignored once that segment is gone (a split or a bulldozer).</summary>
        public Entity Segment;

        public ArmSettings Arm;
    }
}
