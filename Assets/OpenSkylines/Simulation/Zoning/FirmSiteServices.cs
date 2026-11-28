using System.Collections.Generic;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Utilities;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Simulation.Zoning
{
    /// <summary>
    /// The utilities at each business premises, for the economy
    /// (<see cref="ISiteServices"/>), from what the last utility solve gave the
    /// building (<see cref="UtilityService"/>), judged as for homes: power
    /// must be on (no grid within reach is a cut too); water is cut only for
    /// a building on the mains that gets none, since one off the mains draws
    /// its own well; broadband is missing when slower than businesses expect
    /// this year; premises being repaired after a flood say how badly it
    /// damaged them (<see cref="FloodDamageSession"/>). Before the first solve nothing is known, and every site has
    /// everything. The map from site to services is rebuilt after each solve
    /// or when buildings come and go.
    /// </summary>
    public sealed class FirmSiteServices : ISiteServices
    {
        readonly EntityManager m_EntityManager;
        readonly Dictionary<int, SiteServices> m_BySite = new Dictionary<int, SiteServices>();
        uint m_Revision = uint.MaxValue;
        int m_Order = -1;

        public FirmSiteServices(EntityManager entityManager) => m_EntityManager = entityManager;

        public bool TryGetServices(int siteId, out SiteServices services)
        {
            services = SiteServices.All;
            if (UtilityStatus.SolvedAtMs == 0) return false;
            Refresh();
            return m_BySite.TryGetValue(siteId, out services);
        }

        /// <summary>A building's services as a firm sees them.</summary>
        public static SiteServices Of(in UtilityService s) => new SiteServices
        {
            Power = s.HasPower,
            Water = s.Water == WaterService.NotConnected || s.HasWater,
            Broadband = !s.BroadbandShort,
        };

        void Refresh()
        {
            using EntityQuery query = m_EntityManager.CreateEntityQuery(ComponentType.ReadOnly<FirmSiteSlot>(), ComponentType.ReadOnly<UtilityService>());
            int order = query.GetCombinedComponentOrderVersion(false);
            if (m_Revision == UtilityStatus.Revision && m_Order == order) return;
            m_Revision = UtilityStatus.Revision;
            m_Order = order;
            m_BySite.Clear();
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<FirmSiteSlot> slots = query.ToComponentDataArray<FirmSiteSlot>(Allocator.Temp);
            using NativeArray<UtilityService> services = query.ToComponentDataArray<UtilityService>(Allocator.Temp);
            for (int i = 0; i < slots.Length; i++)
            {
                SiteServices s = Of(services[i]);
                // Premises being repaired after a flood (issue #241).
                s.FloodDamagePermille = FloodDamageSession.RepairPermille(entities[i], UtilityStatus.SolvedAtMs);
                m_BySite[slots[i].Id] = s;
            }

            // An underground mall standing flooded is shut (issue #572): its shops make no sales until it is pumped dry.
            foreach ((Entity mall, Underground.UndergroundMall m) in Underground.UndergroundMallEditor.Malls(m_EntityManager))
            {
                Core.Underground.MallType type = Core.Underground.UndergroundMalls.Type(m.Type.ToString());
                if (type == null || !m_EntityManager.HasBuffer<Underground.MallUnit>(mall) || !Underground.UndergroundMallEditor.IsFlooded(type, m)) continue;
                foreach (Underground.MallUnit unit in m_EntityManager.GetBuffer<Underground.MallUnit>(mall, true))
                {
                    SiteServices flooded = SiteServices.All;
                    flooded.FloodDamagePermille = 1000;
                    m_BySite[unit.SiteId] = flooded;
                }
            }
        }
    }
}
