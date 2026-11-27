namespace OpenSkylines.Core.People
{
    /// <summary>Who runs social housing under the ruleset (its <c>services.social_housing</c> owner).</summary>
    public enum SocialHousingOwner : byte
    {
        /// <summary>The municipality, alone.</summary>
        Municipal = 0,

        /// <summary>The municipality with the state's funding (Portugal: IHRU; France: the HLM bodies).</summary>
        Shared = 1,

        /// <summary>An association of municipalities: the player cannot take buildings into it.</summary>
        Intermunicipal = 2,

        /// <summary>The state: only in god mode.</summary>
        State = 3,

        /// <summary>Not a public service at all.</summary>
        Private = 4,
    }

    /// <summary>
    /// Social housing (issue #267): the rules for municipal homes. The
    /// municipality takes finished residential buildings into its housing
    /// stock (buying and refitting them at <see cref="PricePerM2Cents"/>),
    /// pays their upkeep (<see cref="UpkeepPerHomeMonthCents"/>) and lets their
    /// vacant homes only to households whose income is under a ceiling
    /// (<see cref="IncomeCeilingCents"/>), at a rent that is a share of the
    /// tenant's income (<see cref="Rent"/>, like Portugal's <i>renda
    /// apoiada</i>), never more than the market rent. Tenants who later earn
    /// more keep their tenancy and pay up to the market rent. Pure rules: the
    /// simulation (<c>ZonedHousingMarket</c>, <c>SocialHousingOps</c>) applies them.
    /// </summary>
    public sealed class SocialHousingRules
    {
        static SocialHousingRules s_Current;

        /// <summary>The rules of the game in progress; <see cref="Default"/> until a ruleset sets them.</summary>
        public static SocialHousingRules Current
        {
            get => s_Current ??= Default();
            set => s_Current = value;
        }

        /// <summary>The player acts as the central government too (the god-mode cheat), set with the ruleset's.</summary>
        public static bool GodMode;

        /// <summary>Who runs it, from the ruleset's <c>services</c> table.</summary>
        public SocialHousingOwner Owner = SocialHousingOwner.Municipal;

        /// <summary>Share of the price and the upkeep the municipal budget pays, in basis points; the rest is the state's funding.</summary>
        public int MunicipalCostShareBp = 10_000;

        /// <summary>Income ceiling of a one-person household, in per mille of the minimum wage.</summary>
        public int IncomeCeilingPermille = 1500;

        /// <summary>What each further member adds to the ceiling, in per mille of the minimum wage.</summary>
        public int ExtraMemberPermille = 500;

        /// <summary>Share of the tenant's income the rent takes, in percent (Portugal's renda apoiada: up to 23 %).</summary>
        public int RentSharePercent = 20;

        /// <summary>The least rent a tenant pays, in cents, whatever its income.</summary>
        public int MinimumRentCents = 10_00;

        /// <summary>Buying and refitting a building for social housing, per square metre of its homes, in cents.</summary>
        public long PricePerM2Cents = 1_500_00;

        /// <summary>Repairs, insurance and management of one home a month, in cents.</summary>
        public long UpkeepPerHomeMonthCents = 60_00;

        /// <summary>The budget's income line for the tenants' rents, and its expense line for taking buildings in.</summary>
        public const string RentLine = "social_housing:rents";
        public const string PurchaseLine = "construction:social_housing";

        /// <summary>The minimum wage when the economy gives none, in cents a month.</summary>
        public const long FallbackMinimumWageCents = 870_00;

        public static SocialHousingRules Default() => new SocialHousingRules();

        /// <summary>True when the player may take buildings into social housing (state-run only in god mode).</summary>
        public bool PlayerRuns =>
            Owner == SocialHousingOwner.Municipal || Owner == SocialHousingOwner.Shared || (GodMode && Owner == SocialHousingOwner.State);

        /// <summary>Most a household of <paramref name="members"/> may earn a month to be let a social home, in cents.</summary>
        public long IncomeCeilingCents(int members, long minimumWageCents)
        {
            if (members <= 0) return 0;
            long wage = minimumWageCents > 0 ? minimumWageCents : FallbackMinimumWageCents;
            long permille = IncomeCeilingPermille + (long)ExtraMemberPermille * (members - 1);
            return wage * permille / 1000;
        }

        /// <summary>
        /// Whether a household may be let a social home: it says how many it is
        /// (newcomers from outside the city do not, and are not let one) and
        /// earns no more than the ceiling.
        /// </summary>
        public bool Eligible(int incomeCents, int members, long minimumWageCents) =>
            members > 0 && incomeCents <= IncomeCeilingCents(members, minimumWageCents);

        /// <summary>
        /// The rent of a social home for a tenant with this income: its share
        /// of the income, at least <see cref="MinimumRentCents"/>, at most the
        /// market rent of the home.
        /// </summary>
        public int Rent(int incomeCents, int marketRentCents)
        {
            long share = (long)System.Math.Max(0, incomeCents) * RentSharePercent / 100;
            long rent = System.Math.Max(share, MinimumRentCents);
            return (int)System.Math.Max(0L, System.Math.Min(rent, marketRentCents));
        }

        /// <summary>The whole price of taking a building with this much housing floor area into social housing, in cents.</summary>
        public long PriceCents(float housingAreaM2) => (long)System.Math.Round(System.Math.Max(0f, housingAreaM2) * (double)PricePerM2Cents);

        /// <summary>The municipal budget's part of a cost; the state pays the rest.</summary>
        public long MunicipalShare(long cents) => cents * MunicipalCostShareBp / 10_000;

        /// <summary>What the municipality pays a month for this many social homes.</summary>
        public long MonthlyUpkeepCents(int homes) => MunicipalShare(System.Math.Max(0, homes) * UpkeepPerHomeMonthCents);
    }
}
