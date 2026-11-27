using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using Unity.Entities;

namespace OpenSkylines.Simulation.Underground
{
    /// <summary>
    /// Keeps the upkeep of the utility galleries on the budget: lighting,
    /// forced ventilation, drainage pumps and inspections, a share of what each
    /// cost to build (<see cref="Core.Underground.UtilityGalleries.UpkeepBpPerYear"/>),
    /// as the monthly recurring cost <c>utilities.galleries</c>. Recomputed when
    /// a gallery is built or removed, a game is loaded, or the economy is replaced.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(SimTickBeginGroup))]
    public sealed partial class GalleryUpkeepSystem : SystemBase
    {
        public const string UpkeepId = "utilities.galleries";

        uint m_Version = uint.MaxValue;
        MunicipalBudget m_Budget;

        protected override void OnCreate() => RequireForUpdate<SimClock>();

        protected override void OnUpdate()
        {
            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (budget == null || (budget == m_Budget && UtilityGalleryEditor.Version == m_Version))
            {
                return;
            }

            m_Budget = budget;
            m_Version = UtilityGalleryEditor.Version;
            budget.SetRecurring(UpkeepId, Translations.Mark("Utility galleries: upkeep"), UtilityGalleryEditor.UpkeepCentsPerYear(EntityManager) / 12);
        }
    }
}
