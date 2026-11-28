using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.Roads;
using Unity.Entities;

namespace OpenSkylines.Simulation.Disasters
{
    /// <summary>
    /// Roads a disaster blocks until they are cleared (issue #580): trees a
    /// storm throws across a road, lava setting on one. The block is road
    /// works of <see cref="RoadWorksKind.DebrisClearance"/>
    /// (<see cref="RoadWorksSystem.Start"/>: saved with the roads, the lanes
    /// closed while it lasts, the later end kept when works are already under
    /// way there). A road being built, in a tunnel or on a bridge is left
    /// alone (nothing falls on a tunnel's road; a deck's own damage is the
    /// damage model's).
    /// </summary>
    public static class RoadBlocks
    {
        /// <summary>Whether a segment can be blocked: a finished road on the ground.</summary>
        public static bool CanBlock(EntityManager em, Entity segment)
        {
            if (!em.Exists(segment) || !em.HasComponent<RoadSegment>(segment)) return false;
            if (em.HasComponent<RoadWorks>(segment) && em.GetComponentData<RoadWorks>(segment).Kind == RoadWorksKind.Construction) return false;
            RoadSegment s = em.GetComponentData<RoadSegment>(segment);
            if (s.Vertical.Tunnels()) return false;
            return !(em.HasBuffer<RoadBridgeSpan>(segment) && em.GetBuffer<RoadBridgeSpan>(segment, true).Length > 0);
        }

        /// <summary>Closes a segment for <paramref name="days"/> (whole, not half at a time). Whether it is closed now.</summary>
        public static bool Block(EntityManager em, Entity segment, int days)
        {
            if (days <= 0 || !CanBlock(em, segment)) return false;
            if (!RoadWorksSystem.Start(em, segment, RoadWorksKind.DebrisClearance, days, phased: false, TerraformContext.Game)) return false;
            RoadNetworkEditor.Touch(em, em.GetComponentData<RoadSegment>(segment).Start);
            return true;
        }
    }
}
