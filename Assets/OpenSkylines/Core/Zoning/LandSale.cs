using System;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Politics;

namespace OpenSkylines.Core.Zoning
{
    /// <summary>
    /// Selling municipal property (issue #579, the ruleset's <c>sell_land</c>
    /// approvals): a building the municipality owns outside its social housing
    /// stock, with its plot, goes to a private landlord at its value, the
    /// building's floor and its plot at what expropriation pays for them, less
    /// the procedure's cost. Pure.
    /// </summary>
    public static class LandSale
    {
        /// <summary>The budget's line for what sales bring in.</summary>
        public const string Line = "sale:property";

        /// <summary>What the building and its plot fetch, cents.</summary>
        public static long PriceCents(float floorAreaM2, float plotAreaM2) =>
            Math.Max(0, Expropriation.CompensationCents(floorAreaM2, plotAreaM2) - Expropriation.ProcedureCents);

        /// <summary>The decision of kind <c>sell_land</c> for selling it at <paramref name="priceCents"/>; its cost picks the ruleset's tier.</summary>
        public static ProposalRequest Request(int sponsor, int homes, long priceCents, MapPoint at, object payload)
        {
            var city = new int[Topics.Count];
            city[(int)Topic.Taxes] = (int)Math.Min(1_000L, Math.Max(0, priceCents) / 100_000_000L * 10);   // money in: every 1 M EUR, 0.1 %
            var local = new int[Topics.Count];
            local[(int)Topic.Housing] = homes > 0 ? -Math.Min(2_000, 300 + homes * 50) : 0;   // a private landlord instead of the town hall
            return new ProposalRequest
            {
                Kind = Decisions.SellLand,
                Title = "Sell a municipal building with {0} homes for {1}",
                TitleArgs = new object[] { Math.Max(0, homes), MunicipalBudget.Money(priceCents) },
                CostCents = Math.Max(0, priceCents),
                HasLocation = true,
                Location = at,
                RadiusM = 300,
                SponsorParty = sponsor,
                Stance = new Ideology(40, 0, 10, 0),
                CityImpactBp = city,
                LocalImpactBp = local,
                Payload = payload,
            };
        }
    }
}
