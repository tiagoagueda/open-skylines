using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.People;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Simulation.Zoning
{
    /// <summary>
    /// A building's owner and its account (issue #274; <see cref="BuildingOwnership"/>).
    /// Added to every finished building by <see cref="BuildingOwnershipSystem"/>,
    /// saved with it (<see cref="BuildingSaveSection"/>, version 7). Built to be
    /// sold (issue #275): who owns it, since when and for what price.
    /// </summary>
    public struct BuildingOwner : IComponentData
    {
        public OwnerKind Kind;

        /// <summary>The landlord's number (1 and up), the owning firm's id (-1 until a firm moves in), else 0.</summary>
        public int OwnerId;

        /// <summary>The game day (<see cref="SimClock.DayNumber"/>) it came to this owner.</summary>
        public int SinceDay;

        /// <summary>What this owner paid for it, cents; 0 when it went up for them or the price is unknown.</summary>
        public long PriceCents;

        /// <summary>
        /// The private owner's account for this building, cents: rents and
        /// residents' contributions in, upkeep and renovations out (negative
        /// when it borrowed). Public owners keep theirs in the budget: 0.
        /// </summary>
        public long BalanceCents;

        /// <summary>What its residents paid last month, cents: tenants' rents, or owner-occupiers' upkeep share.</summary>
        public long RentCents;

        /// <summary>What firms in its premises paid last month, cents (none when the firm owns it).</summary>
        public long PremisesRentCents;

        /// <summary>Its upkeep last month, cents.</summary>
        public long CostsCents;
    }

    /// <summary>Reading and changing building owners (issue #274).</summary>
    public static class BuildingOwners
    {
        /// <summary>Whether the households living in a building own their homes.</summary>
        public static bool IsOwnerOccupied(EntityManager em, Entity building) =>
            building != Entity.Null && em.Exists(building) && em.HasComponent<BuildingOwner>(building)
            && em.GetComponentData<BuildingOwner>(building).Kind == OwnerKind.OwnerOccupiers;

        /// <summary>
        /// What a household living in a building pays for its home this month
        /// (from the market rent, or its social rent), noting what reaches the
        /// owner in <paramref name="toOwners"/>: a tenant's whole rent, an
        /// owner-occupier's upkeep share (it pays its own costs instead of rent,
        /// <see cref="BuildingOwnership.OwnerOccupierCostCents"/>).
        /// </summary>
        public static int ResidentPays(EntityManager em, Entity building, int rentCents, bool social, Dictionary<Entity, long> toOwners)
        {
            if (building == Entity.Null || !em.Exists(building) || !em.HasComponent<BuildingOwner>(building)) return rentCents;
            bool owns = !social && em.GetComponentData<BuildingOwner>(building).Kind == OwnerKind.OwnerOccupiers;
            int pays = owns ? BuildingOwnership.OwnerOccupierCostCents(OwnershipRules.Current, rentCents) : rentCents;
            long toOwner = owns ? System.Math.Min(pays, BuildingOwnership.HomeUpkeepCents(OwnershipRules.Current)) : pays;
            if (toOwners != null)
            {
                toOwners.TryGetValue(building, out long sum);
                toOwners[building] = sum + toOwner;
            }

            return pays;
        }

        /// <summary>
        /// What a household pays for its home this month, by its own deed
        /// (issue #275): an owner its home's upkeep (to the building) and its
        /// mortgage instalment (to the bank, paying the loan down); a tenant
        /// the whole rent (to the building's owner, also for a flat let in an
        /// owner-occupied block). A household from an older save
        /// (<see cref="HomeTenure.Unknown"/>) pays as <see cref="ResidentPays(EntityManager, Entity, int, bool, Dictionary{Entity, long})"/>.
        /// An owner whose building is no longer owner-occupied (taken into the
        /// social housing stock) has been bought out: it gets the price less
        /// its mortgage and rents from then on.
        /// </summary>
        public static int ResidentPays(EntityManager em, ref Household h, int rentCents, bool social, Dictionary<Entity, long> toOwners)
        {
            if (h.Tenure == HomeTenure.Unknown) return ResidentPays(em, h.HomeBuilding, rentCents, social, toOwners);
            if (h.Tenure == HomeTenure.Owner && (social || !HomeSalesOps.OwnerOccupiedOrWillBe(em, h.HomeBuilding)))
            {
                h.CashCents += HomeSales.Equity(h.HomePriceCents, h.MortgageCents);
                HomeSalesOps.EndDeed(ref h, HomeTenure.Tenant);
            }

            long pays = rentCents;
            long toOwner = rentCents;
            if (h.Tenure == HomeTenure.Owner)
            {
                int upkeep = BuildingOwnership.HomeUpkeepCents(OwnershipRules.Current);
                long instalment = HomeSales.Instalment(ref h.MortgageCents, ref h.MortgagePaymentCents, HomeSaleRules.Current.MortgageRateBp);
                pays = upkeep + instalment;
                toOwner = upkeep;
            }

            if (toOwners != null && h.HomeBuilding != Entity.Null && em.Exists(h.HomeBuilding) && em.HasComponent<BuildingOwner>(h.HomeBuilding))
            {
                toOwners.TryGetValue(h.HomeBuilding, out long sum);
                toOwners[h.HomeBuilding] = sum + toOwner;
            }

            return (int)System.Math.Min(int.MaxValue, pays);
        }

        /// <summary>Books what residents paid this month to every building's owner; buildings nobody paid for show none.</summary>
        public static void BookResidentPayments(EntityManager em, Dictionary<Entity, long> paid)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadWrite<BuildingOwner>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            long municipal = 0;
            foreach (Entity e in entities)
            {
                long cents = 0;
                paid?.TryGetValue(e, out cents);
                BuildingOwner owner = em.GetComponentData<BuildingOwner>(e);
                if (owner.RentCents == 0 && cents == 0) continue;
                owner.RentCents = cents;
                // Social rents went to the budget already; the state's leave the city.
                if (BuildingOwnership.KeepsAccount(owner.Kind)) owner.BalanceCents += cents;
                // Tenants of a building the municipality expropriated pay it their rents (issue #324).
                else if (Expropriation.IsMunicipalProperty(owner.Kind, owner.OwnerId)) municipal += cents;
                em.SetComponentData(e, owner);
            }

            if (municipal != 0) EconomySession.Current?.Budget?.Receive(OwnershipRules.MunicipalRentLine, municipal);
        }

        /// <summary>How ready the building's owner is to renovate it, thousandths of the usual chance (<see cref="BuildingOwnership.RenovationPermille"/>).</summary>
        public static int RenovationPermille(EntityManager em, Entity e, in Building b)
        {
            if (!em.HasComponent<BuildingOwner>(e)) return 1000;
            BuildingOwner owner = em.GetComponentData<BuildingOwner>(e);
            long cost = BuildingOwnership.RenovationCostCents(OwnershipRules.Current, b.FloorArea);
            bool publicCanPay = true;
            if (owner.Kind == OwnerKind.Municipality)
            {
                MunicipalBudget budget = EconomySession.Current?.Budget;
                publicCanPay = budget == null || budget.CanAfford(SocialHousingRules.Current.MunicipalShare(cost));
            }

            return BuildingOwnership.RenovationPermille(owner.Kind, owner.BalanceCents, cost, publicCanPay);
        }

        /// <summary>
        /// How much readier a private owner (landlord, firm, owner-occupiers) is
        /// to renovate with the municipality's renovation grant, thousandths
        /// (<see cref="IncentiveProgrammes.RenovationChancePermille"/>); 1000 for
        /// public owners, buildings without one, and no grant (issue #312).
        /// </summary>
        public static int RenovationGrantPermille(EntityManager em, Entity e)
        {
            if (!em.HasComponent<BuildingOwner>(e) || !BuildingOwnership.KeepsAccount(em.GetComponentData<BuildingOwner>(e).Kind)) return 1000;
            MunicipalBudget budget = EconomySession.Current?.Budget;
            return budget == null ? 1000 : budget.Programmes.RenovationChancePermille(budget);
        }

        /// <summary>The owner pays for a renovation: from its account (borrowing if short, less the municipality's grant), or the municipality's share from the budget.</summary>
        public static void PayRenovation(EntityManager em, Entity e, in Building b)
        {
            if (!em.HasComponent<BuildingOwner>(e)) return;
            BuildingOwner owner = em.GetComponentData<BuildingOwner>(e);
            long cost = BuildingOwnership.RenovationCostCents(OwnershipRules.Current, b.FloorArea);
            if (BuildingOwnership.KeepsAccount(owner.Kind))
            {
                // The municipality's renovation grant pays its share (issue #312).
                MunicipalBudget budget = EconomySession.Current?.Budget;
                long grant = budget?.Programmes.PayRenovationGrant(budget, cost) ?? 0;
                owner.BalanceCents -= cost - grant;
                em.SetComponentData(e, owner);
            }
            else if (owner.Kind == OwnerKind.Municipality)
            {
                EconomySession.Current?.Budget?.Pay(OwnershipRules.MunicipalRenovationLine, SocialHousingRules.Current.MunicipalShare(cost));
            }
        }

        /// <summary>The facts that decide a building's owner.</summary>
        public static OwnershipFacts Facts(in Building b, bool social) => new OwnershipFacts
        {
            Homes = b.Homes,
            HousingArea = b.HousingArea,
            BusinessArea = FirmSites.BusinessArea(b),
            Industrial = b.MainUse == BuildingUse.Industry || b.MainUse == BuildingUse.Farming,
            Social = social,
            StateSocial = SocialHousingRules.Current.Owner == SocialHousingOwner.State,
        };
    }

    /// <summary>
    /// Households buying and selling their homes (issue #275; docs/design/LAND.md,
    /// "Owners"; <see cref="HomeSales"/>). The homes of owner-occupied buildings
    /// (not in the social stock) are for sale, flat by flat: a household
    /// moving into one buys it when it can (<see cref="HomeSales.Plan"/>),
    /// paying the deposit and the property transfer tax (<see cref="PropertyTransferTax"/>,
    /// to the budget) from its savings, and otherwise rents it from its owner.
    /// When it moves within the city it sells at the market's asking price and
    /// keeps the price less its mortgage. Households that leave the city or
    /// die out sell outside the game; one whose building is pulled down loses
    /// the deed with it, its value and mortgage settled outside the city. The
    /// population a game starts with bought before it began
    /// (<see cref="Inherit"/>). Called on the main thread in household id order,
    /// so it is deterministic; the deed is saved with the household.
    /// </summary>
    public static class HomeSalesOps
    {
        /// <summary>Sales this session, for tests and the console: how many, their value and the transfer tax paid, cents.</summary>
        public static int Sales;
        public static long SalesValueCents;
        public static long SalesTaxCents;

        /// <summary>Whether the home a household lives in can be bought: a zoned home in an owner-occupied building, not a social one.</summary>
        public static bool ForSale(IHousingMarket market, in Household h, out ZonedHousingMarket zoned)
        {
            zoned = market as ZonedHousingMarket;
            return zoned != null && h.HomeId >= 0 && !zoned.IsSocial(h.HomeId) && OwnerOccupiedOrWillBe(zoned.EntityManager, h.HomeBuilding);
        }

        /// <summary>
        /// Whether a building is owner-occupied, or (one finished so lately it
        /// has no owner yet) will be when <see cref="BuildingOwnershipSystem.Sync"/>
        /// gives it one: the same choice, from the world seed and its persistent id.
        /// </summary>
        public static bool OwnerOccupiedOrWillBe(EntityManager em, Entity building)
        {
            if (building == Entity.Null || !em.Exists(building)) return false;
            if (em.HasComponent<BuildingOwner>(building))
            {
                OwnerKind kind = em.GetComponentData<BuildingOwner>(building).Kind;
                if (kind != OwnerKind.None) return kind == OwnerKind.OwnerOccupiers;
            }

            if (!em.HasComponent<Building>(building) || !em.HasComponent<PersistentId>(building)
                || em.HasComponent<UnderConstruction>(building) || em.HasComponent<UnderDemolition>(building)) return false;
            using EntityQuery clocks = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            if (clocks.CalculateEntityCount() != 1) return false;
            uint seed = clocks.GetSingleton<SimClock>().WorldSeed;
            // Social homes are never for sale (the caller checks), so the facts are a private building's.
            OwnershipFacts facts = BuildingOwners.Facts(em.GetComponentData<Building>(building), false);
            return BuildingOwnership.Choose(OwnershipRules.Current, facts, seed, em.GetComponentData<PersistentId>(building).Value, out _) == OwnerKind.OwnerOccupiers;
        }

        /// <summary>Whether the household owns its home: by its deed, or (older saves) by its building being owner-occupied.</summary>
        public static bool OwnsHome(EntityManager em, in Household h) =>
            h.Tenure == HomeTenure.Owner || (h.Tenure == HomeTenure.Unknown && !h.IsHomeless && OwnerOccupiedOrWillBe(em, h.HomeBuilding));

        /// <summary>
        /// The household has just moved into its home (<see cref="Household.HomeId"/>
        /// set): it buys it if it is for sale and it can, paying the deposit
        /// and the transfer tax; otherwise it rents. Sets its month's housing cost.
        /// </summary>
        public static bool Buy(IHousingMarket market, ref Household h)
        {
            EndDeed(ref h, HomeTenure.Tenant);
            if (!ForSale(market, h, out ZonedHousingMarket zoned)) return false;
            long price = zoned.AskingPrice(h.HomeId);
            MunicipalBudget budget = EconomySession.Current?.Budget;
            long tax = PropertyTransferTax.Due(budget, price, true);
            PurchasePlan plan = HomeSales.Plan(HomeSaleRules.Current, price, h.CashCents, h.MonthlyIncomeCents, tax);
            if (!plan.Buys) return false;
            long paid = PropertyTransferTax.Pay(budget, price, true);
            h.CashCents -= plan.DepositCents + paid;
            h.Tenure = HomeTenure.Owner;
            h.HomePriceCents = price;
            h.MortgageCents = plan.MortgageCents;
            h.MortgagePaymentCents = plan.PaymentCents;
            h.MonthlyRentCents = (int)System.Math.Min(int.MaxValue, (long)BuildingOwnership.HomeUpkeepCents(OwnershipRules.Current) + plan.PaymentCents);
            Sales++;
            SalesValueCents += price;
            SalesTaxCents += paid;
            return true;
        }

        /// <summary>
        /// For a household of the population a game starts with: it owns its
        /// home if the home is for sale, bought before the game began (no tax
        /// now), with <see cref="HomeSaleRules.InheritedMortgagePermille"/> of
        /// the price still owed; otherwise it rents.
        /// </summary>
        public static void Inherit(IHousingMarket market, ref Household h)
        {
            EndDeed(ref h, HomeTenure.Tenant);
            if (!ForSale(market, h, out ZonedHousingMarket zoned)) return;
            HomeSaleRules rules = HomeSaleRules.Current;
            long price = zoned.AskingPrice(h.HomeId);
            h.Tenure = HomeTenure.Owner;
            h.HomePriceCents = price;
            h.MortgageCents = price * System.Math.Max(0, rules.InheritedMortgagePermille) / 1000;
            h.MortgagePaymentCents = HomeSales.MonthlyPayment(h.MortgageCents, rules.MortgageRateBp, rules.InheritedMortgageMonths);
            h.MonthlyRentCents = (int)System.Math.Min(int.MaxValue, (long)BuildingOwnership.HomeUpkeepCents(OwnershipRules.Current) + h.MortgagePaymentCents);
        }

        /// <summary>Runs <see cref="Buy"/> (newcomers and people moving out) or <see cref="Inherit"/> (a starting population) on a household entity just settled.</summary>
        public static void Settled(EntityManager em, Entity e, IHousingMarket market, bool buys)
        {
            if (e == Entity.Null || !em.Exists(e) || !em.HasComponent<Household>(e)) return;
            Household h = em.GetComponentData<Household>(e);
            if (buys) Buy(market, ref h);
            else Inherit(market, ref h);
            em.SetComponentData(e, h);
        }

        /// <summary>
        /// The household is about to leave the home it owns for another in the
        /// city: it sells at the asking price (no tax for the seller; the buyer
        /// pays it) and keeps the price less what it owes. Returns that, 0 when
        /// it rented. With <paramref name="credit"/> its savings get it.
        /// </summary>
        public static long Sell(IHousingMarket market, ref Household h, bool credit)
        {
            if (!(market is ZonedHousingMarket zoned) || h.IsHomeless || !OwnsHome(zoned.EntityManager, h))
            {
                EndDeed(ref h, HomeTenure.Tenant);
                return 0;
            }

            long price = zoned.AskingPrice(h.HomeId);
            if (price <= 0) price = h.HomePriceCents;
            long equity = HomeSales.Equity(price, h.MortgageCents);
            if (credit) h.CashCents += equity;
            EndDeed(ref h, HomeTenure.Tenant);
            return equity;
        }

        /// <summary>Clears the deed: no price, no mortgage, the given tenure.</summary>
        public static void EndDeed(ref Household h, HomeTenure tenure)
        {
            h.Tenure = tenure;
            h.HomePriceCents = 0;
            h.MortgageCents = 0;
            h.MortgagePaymentCents = 0;
        }
    }

    /// <summary>
    /// Gives every finished building an owner and keeps the owners' accounts
    /// (issue #274; docs/design/LAND.md, "Owners"). Whenever the buildings or
    /// the social housing stock change, buildings without an owner get one
    /// (<see cref="BuildingOwnership.Choose"/>) and those taken into or given
    /// back from social housing change hands. Once a calendar month, firms that
    /// own works are named, works whose firm left go to a landlord, firms
    /// renting premises pay their owner, and every owner pays the upkeep.
    /// Residents' rents are booked by the households' month
    /// (<see cref="BuildingOwners.BookResidentPayments"/>). Deterministic: in
    /// persistent-id order, from the world seed; saved with the buildings.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(BuildingAgeingSystem))]
    public partial class BuildingOwnershipSystem : SystemBase
    {
        /// <summary>Lets tests stop it.</summary>
        public static bool Enabled = true;

        uint m_BuildingsVersion;
        uint m_SocialRevision;
        bool m_Synced;

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            if (!Enabled) return;
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            uint version = BuildingPlacement.Version(EntityManager);
            uint social = People.SocialHousingOps.Revision;
            bool month = clock.StartedNewMonth;
            if (!month && m_Synced && version == m_BuildingsVersion && social == m_SocialRevision) return;
            CompleteDependency();
            m_Synced = true;
            m_BuildingsVersion = version;
            m_SocialRevision = social;
            Sync(EntityManager, clock, month);
            if (month) RunMonth(EntityManager);
        }

        /// <summary>Counts of what a sync did, for tests.</summary>
        public struct SyncResult
        {
            public int Assigned;
            public int Changed;
        }

        /// <summary>
        /// Gives owners to finished buildings without one and follows changes
        /// (social housing in or out; with <paramref name="monthly"/>, firms
        /// coming to or leaving works they own, which is looked at only then).
        /// </summary>
        public static SyncResult Sync(EntityManager em, in SimClock clock, bool monthly)
        {
            var result = new SyncResult();
            var finished = new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<PersistentId>() },
                None = new[] { ComponentType.ReadOnly<UnderConstruction>(), ComponentType.ReadOnly<UnderDemolition>() },
            };
            using EntityQuery query = em.CreateEntityQuery(finished);
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp);
            using NativeArray<PersistentId> ids = query.ToComponentDataArray<PersistentId>(Allocator.Temp);
            if (entities.Length == 0) return result;

            var order = new List<int>(entities.Length);
            for (int i = 0; i < entities.Length; i++) order.Add(i);
            order.Sort((a, b) => ids[a].Value.CompareTo(ids[b].Value));

            var stock = new List<int>();
            People.SocialHousingOps.HomeNumbers(em, stock);
            int today = (int)clock.DayNumber;
            OwnershipRules rules = OwnershipRules.Current;
            foreach (int i in order)
            {
                Entity e = entities[i];
                Building b = buildings[i];
                ulong id = ids[i].Value;
                int homeId = HomeIds.ForBuilding(id);
                bool social = homeId >= 0 && stock.BinarySearch(homeId) >= 0;
                OwnershipFacts facts = BuildingOwners.Facts(b, social);
                bool has = em.HasComponent<BuildingOwner>(e);
                BuildingOwner owner = has ? em.GetComponentData<BuildingOwner>(e) : default;
                if (has && owner.Kind == OwnerKind.Firm && !monthly) continue;

                int firmInIt = em.HasComponent<FirmSiteSlot>(e) ? em.GetComponentData<FirmSiteSlot>(e).FirmId : -1;
                OwnerKind kind = BuildingOwnership.Follow(rules, owner.Kind, owner.OwnerId, facts, firmInIt, clock.WorldSeed, id, out int ownerId);
                if (has && kind == owner.Kind && ownerId == owner.OwnerId) continue;

                bool sold = has && kind != owner.Kind;
                if (!has) result.Assigned++;
                else result.Changed++;
                owner.OwnerId = ownerId;
                if (!has || sold)
                {
                    // A new owner: from today, with a fresh account (the old owner keeps what it had).
                    owner.SinceDay = today;
                    owner.BalanceCents = 0;
                    owner.PriceCents = kind == OwnerKind.Municipality || kind == OwnerKind.State
                        ? SocialHousingRules.Current.PriceCents(b.HousingArea)
                        : 0;
                }

                owner.Kind = kind;
                if (has) em.SetComponentData(e, owner);
                else em.AddComponentData(e, owner);
            }

            return result;
        }

        /// <summary>
        /// One month of the owners' accounts: firms renting premises pay the
        /// owner (the municipality's go to its budget), and owners pay the
        /// upkeep (the social homes' is the budget's own line already).
        /// </summary>
        public static void RunMonth(EntityManager em)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<Building>(), ComponentType.ReadWrite<BuildingOwner>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            if (entities.Length == 0) return;
            var sites = new FirmSites(em);
            OwnershipRules rules = OwnershipRules.Current;
            MunicipalBudget budget = EconomySession.Current?.Budget;
            long municipalRents = 0, municipalUpkeep = 0;
            foreach (Entity e in entities)
            {
                Building b = em.GetComponentData<Building>(e);
                BuildingOwner owner = em.GetComponentData<BuildingOwner>(e);
                bool empty = BuildingCondition.IsAbandoned(em, e) || em.HasComponent<UnderDemolition>(e);
                long premises = 0;
                if (!empty && owner.Kind != OwnerKind.Firm && em.HasComponent<FirmSiteSlot>(e) && em.GetComponentData<FirmSiteSlot>(e).FirmId >= 0
                    && sites.SiteOf(e, out FirmSite site))
                {
                    premises = site.MonthlyRentCents;
                }

                long costs = empty ? 0 : BuildingOwnership.UpkeepCents(rules, b.Homes, FirmSites.BusinessArea(b));
                owner.PremisesRentCents = premises;
                owner.CostsCents = costs;
                if (BuildingOwnership.KeepsAccount(owner.Kind)) owner.BalanceCents += premises - costs;
                else if (owner.Kind == OwnerKind.Municipality)
                {
                    municipalRents += premises;
                    // The social homes' upkeep is the budget's own line; expropriated buildings' is paid here (issue #324).
                    if (Expropriation.IsMunicipalProperty(owner.Kind, owner.OwnerId)) municipalUpkeep += costs;
                }

                em.SetComponentData(e, owner);
            }

            budget?.Receive(OwnershipRules.MunicipalRentLine, municipalRents);
            budget?.Pay(Expropriation.UpkeepLine, municipalUpkeep);
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Enabled = true;
            OwnershipRules.Current = null;
            HomeSaleRules.Current = null;
            HomeSalesOps.Sales = 0;
            HomeSalesOps.SalesValueCents = 0;
            HomeSalesOps.SalesTaxCents = 0;
        }
    }
}
