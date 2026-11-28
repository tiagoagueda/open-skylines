using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.People;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Takes the finished residential building under a point into the
    /// municipality's social housing stock (issue #267). The municipality
    /// pays its share (<see cref="SocialHousingRules.MunicipalCostShareBp"/>)
    /// of the price of buying and refitting it; the whole price counts towards
    /// grants that require <c>social_housing</c>, and politics hears that
    /// social housing was built. Its tenants stay; homes that fall vacant are
    /// let only to eligible households, at rents from their income. Refused,
    /// with <see cref="Reason"/>, where the ruleset does not let the
    /// municipality run social housing, there is no finished building with
    /// homes, it already is social housing, or the city cannot afford it. Free
    /// in the scenario editor. Addressed by position so replays do not depend
    /// on entity ids.
    /// </summary>
    public sealed class TakeIntoSocialHousingCommand : ISimCommand
    {
        public readonly float2 Point;
        [Net.RulesOnly] public readonly bool Editor;

        /// <summary>Why it was refused (marked, not yet translated), or null.</summary>
        public string Reason { get; private set; }

        /// <summary>What the municipality paid, in cents.</summary>
        public long CostCents { get; private set; }

        /// <summary>The building's home number, once taken in.</summary>
        public int HomeId { get; private set; } = -1;

        public TakeIntoSocialHousingCommand(float2 point) : this(point, GameSession.IsScenarioEditor)
        {
        }

        public TakeIntoSocialHousingCommand(float2 point, bool editor)
        {
            Point = point;
            Editor = editor;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            SocialHousingRules rules = SocialHousingRules.Current;
            if (!Editor && !rules.PlayerRuns)
            {
                Reason = Translations.Mark("Social housing is not the municipality's to run under these rules.");
                return;
            }

            Entity building = SocialHousingOps.BuildingAt(entityManager, Point);
            Reason = SocialHousingOps.CheckBuilding(entityManager, building, out int homeId, out Building b);
            if (Reason != null)
            {
                return;
            }

            if (SocialHousingOps.Contains(entityManager, homeId))
            {
                Reason = Translations.Mark("The building is already social housing.");
                return;
            }

            long price = rules.PriceCents(b.HousingArea);
            long cost = Editor ? 0 : rules.MunicipalShare(price);
            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (budget != null && cost > 0 && !budget.CanAfford(cost))
            {
                Reason = Translations.Mark("The city cannot afford it.");
                return;
            }

            SocialHousingOps.Add(entityManager, homeId);
            HomeId = homeId;
            CostCents = cost;
            if (budget != null && !Editor)
            {
                budget.Pay(SocialHousingRules.PurchaseLine, cost);
                budget.ReportProject(price, ProjectTags.ForSocialHousing());
            }

            if (!Editor) PoliticsSession.Current?.ReportBuilt(ProjectTags.SocialHousing);
            if (CityMarkets.Housing is ZonedHousingMarket market && market.EntityManager.Equals(entityManager))
            {
                market.Refresh();
            }
        }
    }

    /// <summary>
    /// Takes the building under a point out of the social housing stock: its
    /// tenants stay, paying the market rent from the next month, and its
    /// vacant homes go on the open market. Nothing is paid back.
    /// </summary>
    public sealed class ReleaseSocialHousingCommand : ISimCommand
    {
        public readonly float2 Point;

        /// <summary>Why it was refused (marked, not yet translated), or null.</summary>
        public string Reason { get; private set; }

        public ReleaseSocialHousingCommand(float2 point) => Point = point;

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Entity building = SocialHousingOps.BuildingAt(entityManager, Point);
            if (building == Entity.Null || !entityManager.HasComponent<Core.Saving.PersistentId>(building))
            {
                Reason = Translations.Mark("There is no building there.");
                return;
            }

            int homeId = HomeIds.ForBuilding(entityManager.GetComponentData<Core.Saving.PersistentId>(building).Value);
            if (!SocialHousingOps.Remove(entityManager, homeId))
            {
                Reason = Translations.Mark("The building is not social housing.");
                return;
            }

            if (CityMarkets.Housing is ZonedHousingMarket market && market.EntityManager.Equals(entityManager))
            {
                market.Refresh();
            }
        }
    }
}
