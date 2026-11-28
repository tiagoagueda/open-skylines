using System;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Politics;

namespace OpenSkylines.Core.Zoning
{
    /// <summary>
    /// Expropriating a private building (issue #324; docs/design/ECONOMY.md,
    /// "Land", and docs/design/LAND.md, "Expropriation and heritage
    /// demolition"): the municipality takes it for a public purpose, through
    /// politics (decision kind <c>expropriation</c>), and pays its owner a
    /// just compensation, the market value of the building and its plot
    /// (<see cref="CompensationCents"/>) and the procedure's costs. The
    /// building then is the municipality's property
    /// (<see cref="MunicipalPropertyId"/>): its tenants pay their rents to the
    /// budget, the budget pays its upkeep, and owner-occupiers are bought
    /// out and rent from then on. Pure.
    /// </summary>
    public static class Expropriation
    {
        /// <summary>Buildings at value, cents per m² of floor (the same price a reservoir buys them at, #399).</summary>
        public const long BuildingCentsPerFloorM2 = Terrain.DamLossRules.BuildingCentsPerFloorM2;

        /// <summary>Building land in town, cents per m² of plot (100 EUR/m²).</summary>
        public const long PlotCentsPerM2 = 10_000;

        /// <summary>The procedure: valuation, the declaration of public utility, notary and registry, cents (5 000 EUR).</summary>
        public const long ProcedureCents = 500_000;

        /// <summary>The budget's line for compensations paid.</summary>
        public const string Line = "property:expropriation";

        /// <summary>The budget's line for the upkeep of the municipality's buildings outside the social housing stock.</summary>
        public const string UpkeepLine = "property:upkeep";

        /// <summary>
        /// The <c>BuildingOwner</c> owner id (Simulation.Zoning) for a
        /// building the municipality owns outside its social housing stock
        /// (expropriated); its social stock has 0. Part of the save format.
        /// </summary>
        public const int MunicipalPropertyId = 1;

        /// <summary>The compensation for a building of <paramref name="floorAreaM2"/> on a plot of <paramref name="plotAreaM2"/>, cents: the building and land at value and the procedure.</summary>
        public static long CompensationCents(float floorAreaM2, float plotAreaM2)
        {
            double cents = Math.Max(0f, floorAreaM2) * (double)BuildingCentsPerFloorM2 + Math.Max(0f, plotAreaM2) * (double)PlotCentsPerM2;
            return (long)Math.Round(cents) + ProcedureCents;
        }

        /// <summary>Whether a building with this owner is the municipality's property outside its social housing stock.</summary>
        public static bool IsMunicipalProperty(OwnerKind kind, int ownerId) => kind == OwnerKind.Municipality && ownerId == MunicipalPropertyId;

        /// <summary>Why a building with this owner cannot be expropriated (English, marked), or null: only private owners' can.</summary>
        public static string Refusal(OwnerKind kind)
        {
            switch (kind)
            {
                case OwnerKind.Municipality: return Translations.Mark("The building is already the municipality's.");
                case OwnerKind.State: return Translations.Mark("The building is the state's: the municipality cannot expropriate it.");
                default: return null;
            }
        }

        /// <summary>
        /// The proposal (kind <c>expropriation</c>; courts can hear a
        /// challenge) to expropriate a building with <paramref name="homes"/>
        /// homes, <paramref name="households"/> households living there and
        /// <paramref name="jobs"/> jobs at <paramref name="at"/>, for
        /// <paramref name="compensationCents"/>; with <paramref name="demolish"/>
        /// to pull it down afterwards (its residents rehoused). The ruleset's
        /// tiers by amount apply to the compensation. Contested when people
        /// live there. <paramref name="payload"/> is the command to carry out
        /// once enacted.
        /// </summary>
        public static ProposalRequest Request(int sponsor, int homes, int households, int jobs, long compensationCents, MapPoint at, bool demolish, object payload)
        {
            var city = new int[Topics.Count];
            var local = new int[Topics.Count];
            city[(int)Topic.Taxes] = -Math.Min(2_000, (int)Math.Min(2_000L, Math.Max(0, compensationCents) / 100_000_000L * 20));   // every 1 M EUR, 0.2 %
            if (demolish)
            {
                city[(int)Topic.Housing] = -Math.Min(1_500, households * 20);
                local[(int)Topic.Housing] = households > 0 ? -Math.Min(8_000, 2_000 + households * 300) : 0;
                local[(int)Topic.Noise] = -300;   // the demolition
                local[(int)Topic.Jobs] = jobs > 0 ? -Math.Min(3_000, jobs * 20) : 0;
            }
            else
            {
                // Tenants get a public landlord; owner-occupiers lose their homes' deeds.
                local[(int)Topic.Housing] = households > 0 ? -Math.Min(3_000, 500 + households * 100) : 0;
            }

            return new ProposalRequest
            {
                Kind = Decisions.Expropriation,
                Title = demolish
                    ? "Expropriate and pull down a building with {0} homes and {1} jobs, for {2}"
                    : "Expropriate a building with {0} homes and {1} jobs, for {2}",
                TitleArgs = new object[] { Math.Max(0, homes), Math.Max(0, jobs), MunicipalBudget.Money(compensationCents) },
                CostCents = Math.Max(0, compensationCents),
                HasLocation = true,
                Location = at,
                RadiusM = 300,
                SponsorParty = sponsor,
                Stance = new Ideology(-40, 0, demolish ? 20 : 0, households > 0 ? -10 : 0),
                CityImpactBp = city,
                LocalImpactBp = local,
                Contested = households > 0,
                Payload = payload,
            };
        }
    }

    /// <summary>
    /// Pulling down a protected historic building (issue #324, heritage
    /// protection #277; docs/design/LAND.md, "Heritage"): a protected
    /// building (listed, or standing in a protected heritage area;
    /// <see cref="HeritageListing.IsProtected"/>) comes down in a game only
    /// once politics approves (decision kind
    /// <c>heritage_demolition</c>), and it costs a lot: the survey, recording
    /// and salvage of what is of value (<see cref="CostCents"/>), on top of
    /// the demolition. The scenario editor is free. Pure.
    /// </summary>
    public static class HeritageDemolition
    {
        /// <summary>Survey, recording and salvage, cents per m² of floor (300 EUR/m²).</summary>
        public const long CentsPerFloorM2 = 30_000;

        /// <summary>At least this, cents (50 000 EUR).</summary>
        public const long MinimumCents = 5_000_000;

        /// <summary>The budget's line it is paid from.</summary>
        public const string Line = "property:heritage_demolition";

        /// <summary>What pulling down a protected building of <paramref name="floorAreaM2"/> costs besides the demolition, cents.</summary>
        public static long CostCents(float floorAreaM2) =>
            Math.Max(MinimumCents, (long)Math.Round(Math.Max(0f, floorAreaM2) * (double)CentsPerFloorM2));

        /// <summary>
        /// The proposal (kind <c>heritage_demolition</c>; courts can hear a
        /// challenge) to pull down the protected building at
        /// <paramref name="at"/>, built in <paramref name="builtYear"/> (0 when
        /// unknown), with <paramref name="households"/> households living in
        /// it, for <paramref name="costCents"/>. Always contested: the town
        /// loses part of its history. <paramref name="payload"/> is the
        /// command to carry out once enacted.
        /// </summary>
        public static ProposalRequest Request(int sponsor, int builtYear, int households, long costCents, MapPoint at, object payload)
        {
            var city = new int[Topics.Count];
            var local = new int[Topics.Count];
            city[(int)Topic.Taxes] = -Math.Min(1_000, (int)Math.Min(1_000L, Math.Max(0, costCents) / 100_000_000L * 20));
            city[(int)Topic.Pollution] = -300;   // the townscape: heritage is what residents care for in their surroundings
            local[(int)Topic.Pollution] = -2_000;
            local[(int)Topic.Noise] = -400;
            local[(int)Topic.Housing] = households > 0 ? -Math.Min(6_000, 1_500 + households * 300) : 0;
            return new ProposalRequest
            {
                Kind = Decisions.HeritageDemolition,
                Title = builtYear > 0 ? "Pull down a protected building of {0}" : "Pull down a protected historic building",
                TitleArgs = builtYear > 0 ? new object[] { builtYear.ToString(System.Globalization.CultureInfo.InvariantCulture) } : Array.Empty<object>(),
                CostCents = Math.Max(0, costCents),
                HasLocation = true,
                Location = at,
                RadiusM = 500,
                SponsorParty = sponsor,
                Stance = new Ideology(0, -20, 40, 0),
                CityImpactBp = city,
                LocalImpactBp = local,
                Contested = true,
                Payload = payload,
            };
        }
    }
}
