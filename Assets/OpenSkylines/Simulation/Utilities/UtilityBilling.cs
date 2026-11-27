using System.Collections.Generic;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Core.Zoning;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// Utility bills for the economy (<see cref="IUtilityBilling"/>), from what
    /// each building used at the last solve (<see cref="UtilityService.Meter"/>)
    /// at the ruleset's tariffs (<see cref="UtilityTariffs"/>).
    /// <list type="bullet">
    /// <item>Firms pay for their premises: the whole meter of a shop, office,
    /// factory or farm building with their site. Premises in a block of homes are
    /// on the homes' meters.</item>
    /// <item>Households do not live in buildings yet (the stand-in housing
    /// market), so each pays the typical home's bill: what all the homes on the
    /// map used, shared equally (<see cref="UtilityTariffs.TypicalHome"/>).</item>
    /// </list>
    /// Before the first solve nothing is metered and nobody is billed. Rebuilt
    /// after each solve, or when buildings come and go; nothing here is saved,
    /// since the next solve gives it again.
    /// </summary>
    public sealed class UtilityBilling : IUtilityBilling
    {
        readonly EntityManager m_EntityManager;
        readonly Dictionary<int, UtilityBill> m_BySite = new Dictionary<int, UtilityBill>();
        UtilityBill m_Home;
        bool m_HasHomes;
        uint m_Revision = uint.MaxValue;
        int m_Order = -1;

        public UtilityBilling(EntityManager entityManager) => m_EntityManager = entityManager;

        public bool TryBillHousehold(int householdId, out UtilityBill bill)
        {
            bill = default;
            if (UtilityStatus.SolvedAtMs == 0) return false;
            Refresh();
            bill = m_Home;
            return m_HasHomes;
        }

        public bool TryBillSite(int siteId, out UtilityBill bill)
        {
            bill = default;
            if (UtilityStatus.SolvedAtMs == 0) return false;
            Refresh();
            return m_BySite.TryGetValue(siteId, out bill);
        }

        void Refresh()
        {
            using EntityQuery query = m_EntityManager.CreateEntityQuery(ComponentType.ReadOnly<UtilityConsumer>(), ComponentType.ReadOnly<UtilityService>());
            int order = query.GetCombinedComponentOrderVersion(false);
            if (m_Revision == UtilityStatus.Revision && m_Order == order) return;
            m_Revision = UtilityStatus.Revision;
            m_Order = order;
            m_BySite.Clear();

            UtilityRules rules = UtilityRules.Current;
            RoadCostRules tariffs = RoadCostRules.Current;
            UtilityNetworks networks = default;
            using (EntityQuery q = m_EntityManager.CreateEntityQuery(typeof(UtilityNetworks)))
            {
                if (q.CalculateEntityCount() > 0) networks = q.GetSingleton<UtilityNetworks>();
            }

            UtilityOperator OperatorOf(UtilityLayer layer) => networks.Operator(layer, rules);

            var homes = new List<(UtilityMeter, int)>();
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<UtilityConsumer> consumers = query.ToComponentDataArray<UtilityConsumer>(Allocator.Temp);
            using NativeArray<UtilityService> services = query.ToComponentDataArray<UtilityService>(Allocator.Temp);
            for (int i = 0; i < entities.Length; i++)
            {
                if (consumers[i].Category == ConsumerCategory.Residential)
                {
                    homes.Add((services[i].Meter, consumers[i].Units));
                }
                else if (m_EntityManager.HasComponent<FirmSiteSlot>(entities[i]))
                {
                    int site = m_EntityManager.GetComponentData<FirmSiteSlot>(entities[i]).Id;
                    m_BySite[site] = UtilityTariffs.Bill(services[i].Meter, tariffs, rules, OperatorOf);
                }
            }

            UtilityMeter home = UtilityTariffs.TypicalHome(homes, out long count);
            m_HasHomes = count > 0;
            m_Home = m_HasHomes ? UtilityTariffs.Bill(home, tariffs, rules, OperatorOf) : default;
        }
    }

    /// <summary>
    /// Hands the economy the utility bills instead of its stand-in, once each
    /// time its services are created. A developer demo or a loaded save that
    /// puts its own stand-in there afterwards keeps it.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(SimTickBeginGroup))]
    public partial class UtilityBillingHookupSystem : SystemBase
    {
        EconomyServices m_HookedUp;

        protected override void OnUpdate()
        {
            EconomyServices services = EconomySession.Services;
            if (services == null || ReferenceEquals(services, m_HookedUp))
            {
                return;
            }

            if (services.Bills is NoUtilityBills || services.Bills == null)
            {
                services.Bills = new UtilityBilling(EntityManager);
            }

            m_HookedUp = services;
        }
    }
}
