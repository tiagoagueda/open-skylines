using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Transport;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Simulation.Roads
{
    /// <summary>
    /// Keeps the yearly upkeep of the roads on the budget: when the network or
    /// the rules change, prices every segment (<see cref="RoadCosts.UpkeepPerYear"/>)
    /// and sets the municipality's share as the monthly recurring cost
    /// <c>upkeep:roads</c>. State roads are counted in <see cref="RoadCosts.Totals"/>
    /// but not paid by the city.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(SimTickBeginGroup))]
    public partial class RoadUpkeepSystem : SystemBase
    {
        public const string UpkeepId = "roads";

        EntityQuery m_Segments;
        uint m_Version = uint.MaxValue;
        RoadCostRules m_Rules;
        MunicipalBudget m_Budget;
        int m_Assets = -1;

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            m_Segments = GetEntityQuery(ComponentType.ReadOnly<RoadSegment>());
        }

        protected override void OnUpdate()
        {
            uint version = SystemAPI.TryGetSingleton(out RoadNetwork network) ? network.Version : 0;
            MunicipalBudget budget = EconomySession.Current?.Budget;
            RoadCostRules rules = RoadCostRules.Current;
            // God mode buying or selling a road class or rail kind changes who pays (issue #330).
            int assets = Core.Politics.NationalAssets.Stamp;
            if (version == m_Version && rules == m_Rules && budget == m_Budget && assets == m_Assets)
            {
                return;
            }

            m_Assets = assets;
            m_Version = version;
            m_Rules = rules;
            m_Budget = budget;

            RoadTotals totals = Measure(EntityManager, m_Segments);
            RoadCosts.Totals = totals;
            budget?.SetRecurring(UpkeepId, Translations.Mark("Roads and streets"), totals.MunicipalUpkeepPerYearCents / 12);
        }

        /// <summary>Length and yearly upkeep of every road, by owner.</summary>
        public static RoadTotals Measure(EntityManager em, EntityQuery segments)
        {
            var totals = new RoadTotals();
            using NativeArray<Entity> entities = segments.ToEntityArray(Allocator.Temp);
            using NativeArray<RoadSegment> data = segments.ToComponentDataArray<RoadSegment>(Allocator.Temp);
            for (int i = 0; i < entities.Length; i++)
            {
                CrossSection section = SegmentCrossSection.Read(em, entities[i]);
                long upkeep = RoadCosts.UpkeepPerYear(section, data[i].Length).Total;
                if (em.HasComponent<OpenSkylines.Simulation.Underground.RoadTunnel>(entities[i]))
                {
                    // A tunnel still being built costs its works, already paid, not its upkeep.
                    OpenSkylines.Simulation.Underground.RoadTunnel tunnel = em.GetComponentData<OpenSkylines.Simulation.Underground.RoadTunnel>(entities[i]);
                    upkeep += tunnel.UnderConstruction ? 0 : tunnel.UpkeepPerYearCents;
                }

                if (RoadCosts.OwnerOf(section) == TransportOwner.Municipal)
                {
                    totals.MunicipalMetres += data[i].Length;
                    totals.MunicipalUpkeepPerYearCents += upkeep;
                }
                else
                {
                    totals.OtherMetres += data[i].Length;
                    totals.OtherUpkeepPerYearCents += upkeep;
                }
            }

            return totals;
        }
    }
}
