using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Scripting
{
    /// <summary>
    /// Gives rulesets and scenarios the building statistics: <c>buildings</c>,
    /// <c>homes</c> and <c>jobs</c>, counting finished buildings only (a
    /// building site has no homes or jobs yet).
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    public partial class ZoningStatsSystem : SystemBase
    {
        EntityQuery m_Finished;

        protected override void OnCreate()
        {
            m_Finished = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Building>() },
                None = new[] { ComponentType.ReadOnly<UnderConstruction>(), ComponentType.ReadOnly<UnderDemolition>() },
            });
            RuleStats.Register("buildings", () => m_Finished.CalculateEntityCount());
            RuleStats.Register("homes", () => Sum(true));
            RuleStats.Register("jobs", () => Sum(false));
            Enabled = false;
        }

        long Sum(bool homes)
        {
            using NativeArray<Building> all = m_Finished.ToComponentDataArray<Building>(Allocator.Temp);
            long total = 0;
            foreach (Building b in all) total += homes ? b.Homes : b.Jobs;
            return total;
        }

        protected override void OnDestroy()
        {
            RuleStats.Unregister("buildings");
            RuleStats.Unregister("homes");
            RuleStats.Unregister("jobs");
        }

        protected override void OnUpdate()
        {
        }
    }
}
