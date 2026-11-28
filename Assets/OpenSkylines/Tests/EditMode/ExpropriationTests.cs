using NUnit.Framework;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Zoning;

namespace OpenSkylines.Tests
{
    /// <summary>Expropriation and heritage demolition (Core.Zoning.Expropriation and HeritageDemolition, issue #324), Unity-free.</summary>
    public class ExpropriationTests
    {
        static readonly MapPoint At = new MapPoint(120, -40);

        [Test]
        public void CompensationIsTheBuildingAndLandAtValueAndTheProcedure()
        {
            long cents = Expropriation.CompensationCents(500f, 300f);
            Assert.That(cents, Is.EqualTo(500 * Expropriation.BuildingCentsPerFloorM2 + 300 * Expropriation.PlotCentsPerM2 + Expropriation.ProcedureCents));
            Assert.That(Expropriation.CompensationCents(1000f, 300f), Is.GreaterThan(cents), "a bigger building is worth more");
            Assert.That(Expropriation.CompensationCents(-5f, -5f), Is.EqualTo(Expropriation.ProcedureCents), "never below the procedure's costs");
            // A 500 m² block on 300 m² of land: 400 000 EUR for the building, 30 000 for the land.
            Assert.That(cents, Is.EqualTo(43_500_000));
        }

        [Test]
        public void OnlyPrivateBuildingsCanBeExpropriated()
        {
            Assert.That(Expropriation.Refusal(OwnerKind.Landlord), Is.Null);
            Assert.That(Expropriation.Refusal(OwnerKind.Firm), Is.Null);
            Assert.That(Expropriation.Refusal(OwnerKind.OwnerOccupiers), Is.Null);
            Assert.That(Expropriation.Refusal(OwnerKind.None), Is.Null, "a building whose private owner is not chosen yet");
            Assert.That(Expropriation.Refusal(OwnerKind.Municipality), Is.Not.Null);
            Assert.That(Expropriation.Refusal(OwnerKind.State), Is.Not.Null);
        }

        [Test]
        public void TheRequestIsAnExpropriationContestedWhenPeopleLiveThere()
        {
            var payload = new object();
            ProposalRequest empty = Expropriation.Request(3, 0, 0, 20, 1_000_000_00, At, demolish: false, payload);
            Assert.That(empty.Kind, Is.EqualTo(Decisions.Expropriation));
            Assert.That(empty.CostCents, Is.EqualTo(1_000_000_00), "the ruleset's tiers go by the compensation");
            Assert.That(empty.SponsorParty, Is.EqualTo(3));
            Assert.That(empty.HasLocation, Is.True);
            Assert.That(empty.Location, Is.EqualTo(At));
            Assert.That(empty.Payload, Is.SameAs(payload));
            Assert.That(empty.Contested, Is.False);
            Assert.That(empty.Stance.Economy, Is.LessThan(0), "taking private property is the state's hand in the market");
            Assert.That(Decisions.Challengeable(empty.Kind), Is.True, "owners may go to court");

            ProposalRequest homes = Expropriation.Request(3, 12, 10, 0, 1_000_000_00, At, demolish: true, payload);
            Assert.That(homes.Contested, Is.True);
            Assert.That(homes.LocalImpactBp[(int)Topic.Housing], Is.LessThan(0), "neighbours lose homes");
            Assert.That(homes.LocalImpactBp[(int)Topic.Housing], Is.LessThan(Expropriation.Request(3, 12, 10, 0, 1_000_000_00, At, demolish: false, payload).LocalImpactBp[(int)Topic.Housing]),
                "pulling it down is worse for the residents than a new landlord");
            Assert.That(homes.Title, Does.Contain("pull down"));
            Assert.That(homes.TitleArgs.Length, Is.EqualTo(3));
        }

        [Test]
        public void PullingDownAProtectedBuildingCostsALotAndIsAlwaysContested()
        {
            Assert.That(HeritageDemolition.CostCents(10f), Is.EqualTo(HeritageDemolition.MinimumCents));
            Assert.That(HeritageDemolition.CostCents(1000f), Is.EqualTo(1000 * HeritageDemolition.CentsPerFloorM2));

            var payload = new object();
            ProposalRequest r = HeritageDemolition.Request(-1, 1890, 4, HeritageDemolition.CostCents(1000f), At, payload);
            Assert.That(r.Kind, Is.EqualTo(Decisions.HeritageDemolition));
            Assert.That(r.Contested, Is.True);
            Assert.That(r.CostCents, Is.EqualTo(HeritageDemolition.CostCents(1000f)));
            Assert.That(r.Payload, Is.SameAs(payload));
            Assert.That(r.TitleArgs, Is.EqualTo(new object[] { "1890" }), "the year, without a thousands separator");
            Assert.That(r.LocalImpactBp[(int)Topic.Housing], Is.LessThan(0));
            Assert.That(r.Stance.Growth, Is.GreaterThan(0));
            Assert.That(Decisions.Challengeable(r.Kind), Is.True);

            ProposalRequest unknown = HeritageDemolition.Request(-1, 0, 0, HeritageDemolition.MinimumCents, At, payload);
            Assert.That(unknown.TitleArgs, Is.Empty);
            Assert.That(unknown.LocalImpactBp[(int)Topic.Housing], Is.EqualTo(0), "nobody lives there");
        }

        [Test]
        public void AnExpropriatedBuildingStaysTheMunicipalitysUntilItJoinsTheStock()
        {
            var rules = OwnershipRules.Default();
            var flats = new OwnershipFacts { Homes = 24, HousingArea = 2000f };
            Assert.That(Expropriation.IsMunicipalProperty(OwnerKind.Municipality, Expropriation.MunicipalPropertyId), Is.True);
            Assert.That(Expropriation.IsMunicipalProperty(OwnerKind.Municipality, 0), Is.False, "the social housing stock");
            Assert.That(Expropriation.IsMunicipalProperty(OwnerKind.Landlord, Expropriation.MunicipalPropertyId), Is.False, "landlord number 1");

            // Not in the stock: an expropriated building is kept, social housing given back is sold.
            Assert.That(BuildingOwnership.Follow(rules, OwnerKind.Municipality, Expropriation.MunicipalPropertyId, flats, -1, 9u, 42, out int kept), Is.EqualTo(OwnerKind.Municipality));
            Assert.That(kept, Is.EqualTo(Expropriation.MunicipalPropertyId));
            Assert.That(BuildingOwnership.Follow(rules, OwnerKind.Municipality, 0, flats, -1, 9u, 42, out _), Is.EqualTo(OwnerKind.Landlord));

            // Works the municipality expropriated stay its own whichever firm rents them.
            var works = new OwnershipFacts { BusinessArea = 3000f, Industrial = true };
            Assert.That(BuildingOwnership.Follow(rules, OwnerKind.Municipality, Expropriation.MunicipalPropertyId, works, 17, 9u, 43, out _), Is.EqualTo(OwnerKind.Municipality));

            // Taken into social housing it joins the stock (id 0), so given back later it is sold like the rest.
            flats.Social = true;
            Assert.That(BuildingOwnership.Follow(rules, OwnerKind.Municipality, Expropriation.MunicipalPropertyId, flats, -1, 9u, 42, out int joined), Is.EqualTo(OwnerKind.Municipality));
            Assert.That(joined, Is.EqualTo(0));
        }
    }
}
