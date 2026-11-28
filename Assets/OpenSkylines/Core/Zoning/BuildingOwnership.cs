using System;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Zoning
{
    /// <summary>Who owns a building (issue #274; docs/design/ECONOMY.md, "Housing"). Part of the save format: never renumber.</summary>
    public enum OwnerKind : byte
    {
        /// <summary>Not decided yet (a building just finished, or from an older save).</summary>
        None = 0,

        /// <summary>A private landlord or property firm that lets the homes and premises.</summary>
        Landlord = 1,

        /// <summary>The firm that uses its premises (a factory, a farm).</summary>
        Firm = 2,

        /// <summary>The households living in it, each owning its home (a house, or a block of owner-occupied flats).</summary>
        OwnerOccupiers = 3,

        /// <summary>The municipality: its social housing stock (issue #267).</summary>
        Municipality = 4,

        /// <summary>The state: social housing the ruleset gives the state to run.</summary>
        State = 5,
    }

    /// <summary>What decides a building's first owner: what it is, never who happens to be in it, so the choice is the same whenever it is made.</summary>
    public struct OwnershipFacts
    {
        /// <summary>Homes in it.</summary>
        public int Homes;

        /// <summary>Floor area of its homes, m².</summary>
        public float HousingArea;

        /// <summary>Floor area for firms (shops, offices, industry, farming), m².</summary>
        public float BusinessArea;

        /// <summary>Its main use is industry or farming.</summary>
        public bool Industrial;

        /// <summary>Its homes are in the social housing stock.</summary>
        public bool Social;

        /// <summary>Social housing under the ruleset is the state's, not the municipality's.</summary>
        public bool StateSocial;
    }

    /// <summary>
    /// The rules for building owners (issue #274): how often houses, flats and
    /// works are owner-occupied, what keeping a building up costs and what a
    /// renovation costs. Pure numbers; the ruleset may replace
    /// <see cref="Current"/>.
    /// </summary>
    public sealed class OwnershipRules
    {
        static OwnershipRules s_Current;

        /// <summary>The rules of the game in progress; <see cref="Default"/> until a ruleset sets them.</summary>
        public static OwnershipRules Current
        {
            get => s_Current ??= Default();
            set => s_Current = value;
        }

        public static OwnershipRules Default() => new OwnershipRules();

        /// <summary>Share of buildings with one or two homes owned by the households living in them, thousandths (Portugal: about 3 in 4 homes).</summary>
        public int OwnerOccupiedHousesPermille = 750;

        /// <summary>Share of blocks of flats owned by their households (each its flat), thousandths; the rest belong to landlords.</summary>
        public int OwnerOccupiedFlatsPermille = 450;

        /// <summary>Share of industrial and farm premises owned by the firm that uses them, thousandths.</summary>
        public int FirmOwnedWorksPermille = 500;

        /// <summary>How many landlords own the city's let buildings: each let building names one of them, 1 to this.</summary>
        public int Landlords = 40;

        /// <summary>Repairs, insurance and management of one home a month, cents.</summary>
        public long UpkeepPerHomeMonthCents = 40_00;

        /// <summary>The same for a square metre of shops, offices, industry or farming a month, cents.</summary>
        public long UpkeepPerM2MonthCents = 20;

        /// <summary>
        /// What an owner-occupier household pays a month for its home besides
        /// the upkeep (the mortgage and its interest, which leave the city),
        /// thousandths of the home's market rent.
        /// </summary>
        public int OwnerCostPermille = 400;

        /// <summary>A renovation, per square metre of floor area, cents.</summary>
        public long RenovationPerM2Cents = 250_00;

        /// <summary>The budget's line for the premises rents firms pay the municipality in its buildings.</summary>
        public const string MunicipalRentLine = "property:rents";

        /// <summary>The budget's line for renovating municipal buildings.</summary>
        public const string MunicipalRenovationLine = "social_housing:renovation";
    }

    /// <summary>
    /// Building owners, pure arithmetic (issue #274; docs/design/ECONOMY.md,
    /// "Housing", and docs/design/LAND.md, "Owners"). Every finished building
    /// gets an owner from what it is (<see cref="Choose"/>), deterministically
    /// from the world seed and its persistent id. Owners collect the rents of
    /// their tenants and pay the upkeep (<see cref="UpkeepCents"/>) and
    /// renovations (<see cref="RenovationCostCents"/>); how ready they are to
    /// renovate depends on who they are and what they have
    /// (<see cref="RenovationPermille"/>). Owner-occupiers pay no rent: their
    /// home costs them its upkeep and a mortgage (<see cref="OwnerOccupierCostCents"/>).
    /// </summary>
    public static class BuildingOwnership
    {
        /// <summary>
        /// The first owner of a building: social housing is the municipality's
        /// (or the state's); otherwise houses and blocks of flats are
        /// owner-occupied or let by a landlord, and works are the firm's or a
        /// landlord's, by the rules' shares, from a hash of the seed and the
        /// building's persistent id. <paramref name="ownerId"/> is the landlord's
        /// number (1 to <see cref="OwnershipRules.Landlords"/>), -1 for a firm
        /// not known yet, 0 otherwise.
        /// </summary>
        public static OwnerKind Choose(OwnershipRules rules, in OwnershipFacts facts, uint seed, ulong persistentId, out int ownerId)
        {
            rules ??= OwnershipRules.Current;
            ownerId = 0;
            if (facts.Social && facts.Homes > 0) return facts.StateSocial ? OwnerKind.State : OwnerKind.Municipality;

            uint hash = Hash(seed, persistentId);
            int roll = (int)(hash % 1000u);
            OwnerKind kind;
            if (facts.Homes > 0 && facts.HousingArea >= facts.BusinessArea)
            {
                int share = facts.Homes <= 2 ? rules.OwnerOccupiedHousesPermille : rules.OwnerOccupiedFlatsPermille;
                kind = roll < share ? OwnerKind.OwnerOccupiers : OwnerKind.Landlord;
            }
            else if (facts.Industrial && facts.Homes <= 0)
            {
                kind = roll < rules.FirmOwnedWorksPermille ? OwnerKind.Firm : OwnerKind.Landlord;
            }
            else
            {
                kind = OwnerKind.Landlord;
            }

            if (kind == OwnerKind.Landlord) ownerId = LandlordNumber(rules, hash);
            else if (kind == OwnerKind.Firm) ownerId = -1;
            return kind;
        }

        /// <summary>A landlord's number from a hash, 1 to <see cref="OwnershipRules.Landlords"/>.</summary>
        public static int LandlordNumber(OwnershipRules rules, uint hash)
        {
            int landlords = Math.Max(1, (rules ?? OwnershipRules.Current).Landlords);
            return 1 + (int)((hash / 1000u) % (uint)landlords);
        }

        /// <summary>
        /// What becomes of an owner when the building's situation changes: a
        /// building taken into social housing becomes public; one given back
        /// goes to a landlord (but a building the municipality expropriated,
        /// <see cref="Expropriation.MunicipalPropertyId"/>, stays its own);
        /// works whose firm left are sold to a landlord.
        /// Returns the same kind (and id) when nothing changes.
        /// </summary>
        public static OwnerKind Follow(OwnershipRules rules, OwnerKind kind, int ownerId, in OwnershipFacts facts, int firmInIt,
            uint seed, ulong persistentId, out int newOwnerId)
        {
            newOwnerId = ownerId;
            bool social = facts.Social && facts.Homes > 0;
            if (social)
            {
                OwnerKind publicOwner = facts.StateSocial ? OwnerKind.State : OwnerKind.Municipality;
                // Municipal property taken into the stock joins it (issue #324): given back, it is sold like the rest.
                if (kind != publicOwner || ownerId != 0) newOwnerId = 0;
                return publicOwner;
            }

            if (kind == OwnerKind.None)
            {
                return Choose(rules, facts, seed, persistentId, out newOwnerId);
            }

            // Expropriated (issue #324): the municipality's own property, not its social stock, stays its own.
            if (Expropriation.IsMunicipalProperty(kind, ownerId)) return kind;

            if (kind == OwnerKind.Municipality || kind == OwnerKind.State)
            {
                // Given back from the stock: sold to a landlord, its tenants staying.
                newOwnerId = LandlordNumber(rules, Hash(seed, persistentId));
                return OwnerKind.Landlord;
            }

            if (kind == OwnerKind.Firm)
            {
                if (ownerId < 0)
                {
                    // The first firm to use the premises is the one that owns them.
                    if (firmInIt >= 0) newOwnerId = firmInIt;
                    return OwnerKind.Firm;
                }

                if (firmInIt != ownerId)
                {
                    // The owning firm left (closed, moved or was replaced): the premises go to a landlord.
                    newOwnerId = LandlordNumber(rules, Hash(seed, persistentId));
                    return OwnerKind.Landlord;
                }
            }

            return kind;
        }

        /// <summary>Whether an owner keeps the rents in its own account (private owners): the municipality's go to its budget, the state's leave the city.</summary>
        public static bool KeepsAccount(OwnerKind kind) => kind == OwnerKind.Landlord || kind == OwnerKind.Firm || kind == OwnerKind.OwnerOccupiers;

        /// <summary>A building's upkeep a month, cents: per home and per square metre of business floor area.</summary>
        public static long UpkeepCents(OwnershipRules rules, int homes, float businessAreaM2)
        {
            rules ??= OwnershipRules.Current;
            return Math.Max(0, homes) * rules.UpkeepPerHomeMonthCents + (long)Math.Round(Math.Max(0f, businessAreaM2) * (double)rules.UpkeepPerM2MonthCents);
        }

        /// <summary>The upkeep of one home a month: the part of an owner-occupier's costs that goes to the building.</summary>
        public static int HomeUpkeepCents(OwnershipRules rules) => (int)Math.Min(int.MaxValue, (rules ?? OwnershipRules.Current).UpkeepPerHomeMonthCents);

        /// <summary>What an owner-occupier household pays a month instead of rent: its home's upkeep and a mortgage, a share of the market rent.</summary>
        public static int OwnerOccupierCostCents(OwnershipRules rules, int marketRentCents)
        {
            rules ??= OwnershipRules.Current;
            long cost = HomeUpkeepCents(rules) + (long)Math.Max(0, marketRentCents) * rules.OwnerCostPermille / 1000;
            return (int)Math.Min(int.MaxValue, cost);
        }

        /// <summary>A renovation of this much floor area, cents.</summary>
        public static long RenovationCostCents(OwnershipRules rules, float floorAreaM2) =>
            (long)Math.Round(Math.Max(0f, floorAreaM2) * (double)(rules ?? OwnershipRules.Current).RenovationPerM2Cents);

        /// <summary>
        /// How ready an owner is to renovate when it pays, thousandths of the
        /// usual chance: a landlord or firm with the money in its account fully,
        /// one that has to borrow half as much; owner-occupiers (who must all
        /// agree) 800; the municipality only when its budget can pay its share;
        /// the state always. 1000 when nobody owns it yet.
        /// </summary>
        public static int RenovationPermille(OwnerKind kind, long balanceCents, long costCents, bool publicCanPay)
        {
            switch (kind)
            {
                case OwnerKind.Landlord:
                case OwnerKind.Firm:
                    return balanceCents >= costCents ? 1000 : 500;
                case OwnerKind.OwnerOccupiers:
                    return 800;
                case OwnerKind.Municipality:
                    return publicCanPay ? 1000 : 0;
                default:
                    return 1000;
            }
        }

        /// <summary>Short words for an owner, for the inspector's "Owner: {0}" (marked for translation, lower case).</summary>
        public static string Describe(OwnerKind kind)
        {
            switch (kind)
            {
                case OwnerKind.Landlord: return Translations.Mark("a landlord");
                case OwnerKind.Firm: return Translations.Mark("the firm using it");
                case OwnerKind.OwnerOccupiers: return Translations.Mark("the households living in it");
                case OwnerKind.Municipality: return Translations.Mark("the municipality");
                case OwnerKind.State: return Translations.Mark("the state");
                default: return Translations.Mark("not decided yet");
            }
        }

        /// <summary>A well-mixed hash of the seed and a persistent id (no Unity, the same everywhere).</summary>
        public static uint Hash(uint seed, ulong id)
        {
            ulong x = id ^ ((ulong)seed << 32) ^ 0x9E3779B97F4A7C15UL;
            x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
            x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
            x ^= x >> 31;
            return (uint)(x ^ (x >> 32));
        }
    }

    /// <summary>
    /// The property transfer tax on a home sale (issue #275): every tax of the
    /// ruleset on <see cref="TaxBase.PropertyTransfer"/> (Portugal's IMT with
    /// its own-home brackets, France's droits de mutation, the default
    /// ruleset's property transfer tax), paid by the buyer; the municipal share
    /// reaches the budget's "tax:&lt;id&gt;" line, the rest goes to the state.
    /// </summary>
    public static class PropertyTransferTax
    {
        /// <summary>What a buyer owes on a sale at this price, cents; 0 with no budget.</summary>
        public static long Due(MunicipalBudget budget, long priceCents, bool ownHome)
        {
            if (budget?.Rules == null || priceCents <= 0) return 0;
            long due = 0;
            foreach (TaxRate t in budget.TaxesOn(TaxBase.PropertyTransfer)) due += Of(budget, t, priceCents, ownHome);
            return due;
        }

        /// <summary>Charges the tax on a sale: the municipal share of each to the budget. Returns what the buyer paid in all.</summary>
        public static long Pay(MunicipalBudget budget, long priceCents, bool ownHome)
        {
            if (budget?.Rules == null || priceCents <= 0) return 0;
            long paid = 0;
            foreach (TaxRate t in budget.TaxesOn(TaxBase.PropertyTransfer))
            {
                long due = Of(budget, t, priceCents, ownHome);
                if (due <= 0) continue;
                paid += due;
                long share = EconomyMath.ApplyBp(due, t.MunicipalShareBp);
                if (share > 0) budget.Receive("tax:" + t.Id, share);
            }

            return paid;
        }

        static long Of(MunicipalBudget budget, in TaxRate t, long priceCents, bool ownHome) =>
            Math.Max(0, budget.Rules is IPropertyTransferRules transfer
                ? transfer.TransferTaxDue(t.Id, priceCents, t.RateBp, ownHome)
                : budget.Rules.TaxDue(t.Id, priceCents, t.RateBp));
    }

    /// <summary>
    /// Whether a household owns the home it lives in or rents it (issue #275):
    /// its own deed, so one flat of an owner-occupied block can be sold. Part
    /// of the save format: never renumber.
    /// </summary>
    public enum HomeTenure : byte
    {
        /// <summary>Not recorded (a saved game from before issue #275): it owns its home when the building is owner-occupied, as before.</summary>
        Unknown = 0,

        /// <summary>It rents its home (from a landlord, the municipality, or the owner of a flat in an owner-occupied block).</summary>
        Tenant = 1,

        /// <summary>It owns its home: bought at <c>HomePriceCents</c>, with what is left of its mortgage.</summary>
        Owner = 2,
    }

    /// <summary>The rules for buying homes (issue #275): deposits, mortgages and how much of its income a household may put into one.</summary>
    public sealed class HomeSaleRules
    {
        static HomeSaleRules s_Current;

        /// <summary>The rules of the game in progress; <see cref="Default"/> until a ruleset sets them.</summary>
        public static HomeSaleRules Current
        {
            get => s_Current ??= Default();
            set => s_Current = value;
        }

        public static HomeSaleRules Default() => new HomeSaleRules();

        /// <summary>The least deposit, thousandths of the price (banks lend at most 90 % of an own home's value, Banco de Portugal and HCSF practice).</summary>
        public int DepositPermille = 100;

        /// <summary>The mortgage's interest, basis points a year.</summary>
        public int MortgageRateBp = 350;

        /// <summary>How long a new mortgage runs, months.</summary>
        public int MortgageMonths = 360;

        /// <summary>The most a mortgage instalment may take of the household's monthly income, thousandths (France's HCSF: 35 %).</summary>
        public int MaxDebtServicePermille = 350;

        /// <summary>Months of income a buyer keeps back from its savings rather than putting them into the deposit.</summary>
        public int ReserveMonths = 1;

        /// <summary>For the population a game starts with, who bought their homes before it began: the share of the price still owed, thousandths.</summary>
        public int InheritedMortgagePermille = 500;

        /// <summary>And the months that mortgage still runs.</summary>
        public int InheritedMortgageMonths = 180;
    }

    /// <summary>How a household would buy a home, from <see cref="HomeSales.Plan"/>.</summary>
    public struct PurchasePlan
    {
        /// <summary>Whether it can: enough savings for the deposit and the tax, and an instalment its income can carry.</summary>
        public bool Buys;

        public long PriceCents;

        /// <summary>What it pays from its savings towards the price.</summary>
        public long DepositCents;

        /// <summary>What it borrows: the price less the deposit.</summary>
        public long MortgageCents;

        /// <summary>The property transfer tax it pays besides (IMT, droits de mutation).</summary>
        public long TaxCents;

        /// <summary>The mortgage's monthly instalment, cents.</summary>
        public int PaymentCents;
    }

    /// <summary>
    /// Buying and selling homes, pure arithmetic (issue #275; docs/design/LAND.md,
    /// "Owners"). A household moving into a home that is for sale buys it when
    /// its savings cover the deposit and the property transfer tax and its
    /// income carries the mortgage (<see cref="Plan"/>); it pays the mortgage
    /// month by month (<see cref="Instalment"/>) and, when it moves again,
    /// sells at the market's asking price, keeping the price less what it still
    /// owes (<see cref="Equity"/>). Integer and decimal arithmetic only, so it
    /// is the same everywhere.
    /// </summary>
    public static class HomeSales
    {
        /// <summary>The monthly instalment of a loan repaid in equal payments (an annuity), cents; 0 for nothing borrowed.</summary>
        public static int MonthlyPayment(long principalCents, int rateBp, int months)
        {
            if (principalCents <= 0) return 0;
            months = Math.Max(1, months);
            if (rateBp <= 0) return (int)Math.Min(int.MaxValue, (principalCents + months - 1) / months);
            decimal r = rateBp / 120_000m;
            decimal growth = 1m;
            for (int i = 0; i < months; i++) growth *= 1m + r;
            decimal payment = principalCents * r * growth / (growth - 1m);
            return (int)Math.Min(int.MaxValue, decimal.Ceiling(payment));
        }

        /// <summary>
        /// Whether and how a household with these savings and this monthly
        /// income buys a home at <paramref name="priceCents"/>, paying
        /// <paramref name="taxCents"/> of transfer tax: it keeps
        /// <see cref="HomeSaleRules.ReserveMonths"/> of income back, puts the
        /// rest of its savings into the deposit (at least
        /// <see cref="HomeSaleRules.DepositPermille"/> of the price, at most all
        /// of it) and borrows the remainder, if the instalment is within
        /// <see cref="HomeSaleRules.MaxDebtServicePermille"/> of its income.
        /// </summary>
        public static PurchasePlan Plan(HomeSaleRules rules, long priceCents, long cashCents, int incomeCents, long taxCents)
        {
            rules ??= HomeSaleRules.Current;
            var plan = new PurchasePlan { PriceCents = priceCents, TaxCents = Math.Max(0, taxCents) };
            if (priceCents <= 0) return plan;
            long available = cashCents - plan.TaxCents - (long)Math.Max(0, rules.ReserveMonths) * Math.Max(0, incomeCents);
            long minDeposit = priceCents * Math.Max(0, rules.DepositPermille) / 1000;
            if (available < minDeposit || available <= 0) return plan;
            plan.DepositCents = Math.Min(priceCents, available);
            plan.MortgageCents = priceCents - plan.DepositCents;
            plan.PaymentCents = MonthlyPayment(plan.MortgageCents, rules.MortgageRateBp, rules.MortgageMonths);
            if (plan.MortgageCents > 0 && (long)plan.PaymentCents * 1000 > (long)Math.Max(0, incomeCents) * rules.MaxDebtServicePermille) return plan;
            plan.Buys = true;
            return plan;
        }

        /// <summary>
        /// One month of a mortgage: the interest on what is owed and the rest
        /// of the instalment off it; the last instalment is only what is left.
        /// Returns what the household pays this month (0 once it is paid off).
        /// </summary>
        public static long Instalment(ref long mortgageCents, ref int paymentCents, int rateBp)
        {
            if (mortgageCents <= 0)
            {
                mortgageCents = 0;
                paymentCents = 0;
                return 0;
            }

            long interest = mortgageCents * Math.Max(0, rateBp) / 120_000;
            long payment = Math.Max(paymentCents, interest + 1);
            if (payment >= mortgageCents + interest)
            {
                payment = mortgageCents + interest;
                mortgageCents = 0;
                paymentCents = 0;
                return payment;
            }

            mortgageCents -= payment - interest;
            return payment;
        }

        /// <summary>What a seller keeps of a sale: the price less what it still owes the bank (negative when it owes more).</summary>
        public static long Equity(long priceCents, long mortgageCents) => Math.Max(0, priceCents) - Math.Max(0, mortgageCents);
    }
}
