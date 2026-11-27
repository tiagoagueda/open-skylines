using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Utilities;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// Books what the utility networks cost the municipality on its budget, as
    /// three monthly costs (<see cref="UtilityCosts"/>): upkeep of its lines and
    /// facilities, running its works (staff, energy, fuel), and the bulk
    /// electricity, water and gas it buys through outside connections. Recomputed
    /// after each utility solve, since what the works draw and give out
    /// changes with demand, and whenever the economy is replaced (a new game).
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(UtilitySystem))]
    public sealed partial class UtilityCostSystem : SystemBase
    {
        public const string UpkeepId = "utilities.upkeep";
        public const string RunningId = "utilities.running";
        public const string BoughtId = "utilities.bought";

        /// <summary>The month as booked at the last recompute, for panels and the console.</summary>
        public static UtilityMonthlyCosts Last { get; private set; }

        EntityQuery m_Lines;
        EntityQuery m_Facilities;
        MunicipalBudget m_Budget;
        uint m_Revision = uint.MaxValue;

        protected override void OnCreate()
        {
            m_Lines = GetEntityQuery(ComponentType.ReadOnly<UtilityLine>());
            m_Facilities = GetEntityQuery(ComponentType.ReadOnly<UtilityFacility>());
        }

        protected override void OnUpdate()
        {
            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (budget == null)
            {
                m_Budget = null;
                return;
            }

            if (budget == m_Budget && UtilityStatus.Revision == m_Revision)
            {
                return;
            }

            m_Budget = budget;
            m_Revision = UtilityStatus.Revision;
            Last = Compute(EntityManager, m_Lines, m_Facilities);
            budget.SetRecurring(UpkeepId, Translations.Mark("Utility networks: upkeep"), Last.UpkeepCents);
            budget.SetRecurring(RunningId, Translations.Mark("Utility works: staff, energy and fuel"), Last.RunningCents);
            budget.SetRecurring(BoughtId, Translations.Mark("Utilities bought in: electricity, water and gas"), Last.BoughtCents);
        }

        /// <summary>The month for what is drawn and placed now, with the facilities as they ran at the last solve.</summary>
        public static UtilityMonthlyCosts Compute(EntityManager em, EntityQuery linesQuery, EntityQuery facilitiesQuery)
        {
            var lines = new List<(LineType, double)>();
            using (NativeArray<UtilityLine> all = linesQuery.ToComponentDataArray<UtilityLine>(Allocator.Temp))
            {
                foreach (UtilityLine l in all)
                {
                    lines.Add((UtilityCatalog.Line(l.Type.ToString()), l.Length));
                }
            }

            var runs = new List<FacilityRun>();
            using (NativeArray<Entity> entities = facilitiesQuery.ToEntityArray(Allocator.Temp))
            using (NativeArray<UtilityFacility> all = facilitiesQuery.ToComponentDataArray<UtilityFacility>(Allocator.Temp))
            {
                for (int i = 0; i < all.Length; i++)
                {
                    UtilityStatus.Facilities.TryGetValue(entities[i], out FacilityStatus status);
                    runs.Add(new FacilityRun
                    {
                        Type = UtilityCatalog.Facility(all[i].Type.ToString()), PowerDrawW = status.PowerDraw, Output = status.Output,
                        // A drawn solar plant's upkeep follows its panels (issue #42).
                        BuiltCents = em.HasComponent<SolarSite>(entities[i]) ? em.GetComponentData<SolarSite>(entities[i]).BuiltCents : 0,
                    });
                }
            }

            UtilityNetworks networks = default;
            using (EntityQuery q = em.CreateEntityQuery(typeof(UtilityNetworks)))
            {
                if (q.CalculateEntityCount() > 0) networks = q.GetSingleton<UtilityNetworks>();
            }

            UtilityRules rules = UtilityRules.Current;
            return UtilityCosts.Month(lines, runs, rules, RoadCostRules.Current, layer => networks.Operator(layer, rules));
        }
    }
}
