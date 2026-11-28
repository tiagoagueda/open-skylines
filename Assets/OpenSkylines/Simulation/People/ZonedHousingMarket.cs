using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.People
{
    /// <summary>
    /// The housing market over zoned buildings (issue #257): the homes of every
    /// finished building (<see cref="Building.Homes"/>) are where households
    /// live. All homes of a building share its home number
    /// (<see cref="HomeIds.ForBuilding"/>, from its persistent id), its
    /// position (the footprint centre at ground level), its size and its rent.
    ///
    /// <para>Who lives where is the households' (<see cref="Household.HomeId"/>
    /// and <see cref="Household.HomeBuilding"/>, saved with them); the market
    /// only counts, so nothing of it is saved. It is rebuilt from the buildings
    /// and the households whenever the buildings change
    /// (<see cref="BuildingRegistry.Version"/>), and then households whose
    /// building is being demolished or has gone lose their home
    /// (<see cref="HouseholdOps.LoseHome"/>): they are evicted, with notice,
    /// and look for another home here at once (issue #266).</para>
    ///
    /// <para>The stand-in flats (<see cref="StubHousingMarket"/>) stay as a
    /// fallback: households already in one keep it, and while the city has no
    /// zoned homes at all, newcomers are offered them (tests, developer demos).</para>
    ///
    /// <para>Deterministic: buildings are kept by home number and a search takes
    /// the smallest home that fits, then the nearest to where the household
    /// works if it says, then the lowest number.</para>
    ///
    /// <para>Social housing (issue #267): the homes of buildings in the
    /// municipality's stock (<see cref="SocialHousingOps"/>) are let only to
    /// households the rules find eligible (<see cref="SocialHousingRules.Eligible"/>),
    /// who are offered them before any other home, at a rent from their income
    /// (<see cref="RentOf"/>). Newcomers from outside are not let them, and
    /// they are not counted in <see cref="VacantHomes"/>.</para>
    ///
    /// <para>Rents and prices (issue #273): a building's homes are let at the
    /// stand-in's rent for their size, scaled by the plot's land value, the
    /// building's condition and the housing index of <see cref="RentMarketSession"/>,
    /// which follows the vacancy month by month (<see cref="AskingRent"/>,
    /// <see cref="AskingPrice"/>). Tenants pay the asking rent of the month.</para>
    /// </summary>
    public sealed class ZonedHousingMarket : IHousingMarket, IStubHousingFallback
    {
        /// <summary>The homes of one building.</summary>
        sealed class Homes
        {
            public Entity Building;
            public HomeOffer Offer;
            public int Count;
            public int Occupied;

            /// <summary>In the social housing stock.</summary>
            public bool Social;

            /// <summary>How much the building's state draws people, thousandths (<see cref="BuildingAgeing.AttractionPermille"/>, issue #269).</summary>
            public int Attraction = 1000;
        }

        readonly EntityManager m_EntityManager;
        readonly Dictionary<int, Homes> m_Homes = new Dictionary<int, Homes>();

        /// <summary>Buildings with a vacant home, by bedrooms (index 1 to 4).</summary>
        readonly SortedSet<int>[] m_Vacant = { null, new SortedSet<int>(), new SortedSet<int>(), new SortedSet<int>(), new SortedSet<int>() };

        /// <summary>Social housing buildings with a vacant home, by bedrooms (index 1 to 4).</summary>
        readonly SortedSet<int>[] m_SocialVacant = { null, new SortedSet<int>(), new SortedSet<int>(), new SortedSet<int>(), new SortedSet<int>() };

        uint m_BuildingsVersion;
        uint m_SocialRevision;
        uint m_AgeingRevision;
        uint m_LandValueRevision;
        uint m_RentRevision;
        bool m_Built;
        int m_Total;
        int m_VacantCount;
        int m_SocialTotal;
        int m_SocialVacantCount;

        /// <summary>Buildings with homes that are worn or derelict (less attractive), as last counted.</summary>
        int m_Worn;

        public ZonedHousingMarket(EntityManager entityManager, StubHousingMarket fallback)
        {
            m_EntityManager = entityManager;
            Fallback = fallback ?? new StubHousingMarket();
        }

        public EntityManager EntityManager => m_EntityManager;

        /// <summary>The stand-in flats: used only while the city has no zoned homes, and kept for whoever lives in one.</summary>
        public StubHousingMarket Fallback { get; }

        /// <summary>Homes in finished zoned buildings.</summary>
        public int ZonedHomes => m_Total;

        /// <summary>Of those, the ones nobody lives in.</summary>
        public int ZonedVacant => m_VacantCount;

        /// <summary>Changes whenever someone moves in or out or the homes are recounted, for caches of who lives where.</summary>
        public uint Revision { get; private set; }

        /// <summary>Homes in the social housing stock (issue #267), and of those the ones nobody lives in.</summary>
        public int SocialHomes => m_SocialTotal;
        public int SocialVacant => m_SocialVacantCount;

        /// <summary>Homes anyone may move into: social homes are let only to eligible households already in the city.</summary>
        public int VacantHomes => m_VacantCount - m_SocialVacantCount + (m_Total == 0 ? Fallback.VacantHomes : 0);

        /// <summary>Whether a home number is a building of the social housing stock (as last counted).</summary>
        public bool IsSocial(int homeId) => m_Homes.TryGetValue(homeId, out Homes homes) && homes.Social;

        /// <summary>
        /// The rent a household with this income pays for a home: the market
        /// rent, or for a social home its share of the income (at most the
        /// market rent).
        /// </summary>
        public int RentOf(int homeId, int incomeCents)
        {
            HomeOffer offer = Get(homeId);
            return IsSocial(homeId) ? SocialHousingRules.Current.Rent(incomeCents, offer.RentCents) : offer.RentCents;
        }

        /// <summary>The market (asking) rent of a home, cents a month, whoever lives there: land value, condition and demand (issue #273).</summary>
        public int AskingRent(int homeId) => Get(homeId).RentCents;

        /// <summary>The asking price of one home of this number for a sale, cents (<see cref="Core.Economy.RentMarket.Price"/>, issue #273).</summary>
        public long AskingPrice(int homeId) => Core.Economy.RentMarket.Price(Core.Economy.RentMarket.Housing, AskingRent(homeId));

        /// <summary>The month's rent of a home in whatever market the city has (see <see cref="RentOf"/>); <paramref name="social"/> when the municipality collects it.</summary>
        public static int MonthlyRent(IHousingMarket market, int homeId, int incomeCents, out bool social)
        {
            social = false;
            if (market == null || homeId < 0) return 0;
            if (market is ZonedHousingMarket zoned)
            {
                social = zoned.IsSocial(homeId);
                return zoned.RentOf(homeId, incomeCents);
            }

            return market.Get(homeId).RentCents;
        }

        /// <summary>The minimum wage the social housing income ceiling is measured in: the economy's, or the rules' fallback.</summary>
        public static long MinimumWageCents()
        {
            long wage = Core.Economy.EconomySession.Current?.Budget?.Rules?.MinimumWageMonthCents ?? 0;
            return wage > 0 ? wage : SocialHousingRules.FallbackMinimumWageCents;
        }

        /// <summary>Bedrooms of each home in a building: from the housing floor area per home, about 40 m² a bedroom, 1 to 4.</summary>
        public static int BedroomsFor(in Building b)
        {
            if (b.Homes <= 0) return 0;
            float perHome = b.HousingArea / b.Homes;
            return math.clamp((int)((perHome + 20f) / 40f), 1, 4);
        }

        /// <summary>
        /// Rebuilds the homes and recounts who lives in them if the buildings
        /// changed since the last time (or <paramref name="force"/>), then
        /// takes the homes away from households whose building is gone. Main
        /// thread, outside any loop over households.
        /// </summary>
        public void Refresh(bool force = false)
        {
            uint version = BuildingPlacement.Version(m_EntityManager);
            uint social = SocialHousingOps.Revision;
            uint ageing = BuildingAgeingSystem.Revision;
            // Rents follow the land value (issue #109), worked out again when the city changes and each month.
            Core.Terrain.Layers.NumberLayer landValue = LandValueSession.Layer(m_EntityManager);
            uint land = LandValueSession.Revision;
            // And the housing rent index, which follows vacancy month by month (issue #273).
            Core.Economy.RentMarket rents = RentMarketSession.Of(m_EntityManager);
            uint rentRevision = rents.Revision;
            if (m_Built && !force && version == m_BuildingsVersion && social == m_SocialRevision && ageing == m_AgeingRevision && land == m_LandValueRevision
                && rentRevision == m_RentRevision)
            {
                return;
            }

            m_Built = true;
            m_BuildingsVersion = version;
            m_SocialRevision = social;
            m_AgeingRevision = ageing;
            m_LandValueRevision = land;
            m_RentRevision = rentRevision;
            Revision++;
            m_Homes.Clear();
            for (int b = 1; b <= 4; b++)
            {
                m_Vacant[b].Clear();
                m_SocialVacant[b].Clear();
            }

            m_Total = 0;
            m_VacantCount = 0;
            m_SocialTotal = 0;
            m_SocialVacantCount = 0;
            m_Worn = 0;
            var stock = new List<int>();
            SocialHousingOps.HomeNumbers(m_EntityManager, stock);
            Core.Terrain.Layers.NumberLayer contamination = Core.Terrain.MapSession.HasMap
                ? Core.Terrain.Layers.GroundContamination.Existing(Core.Terrain.MapSession.Current.NumberLayers)
                : null;
            if (contamination != null && contamination.IsEmpty) contamination = null;

            using (EntityQuery query = m_EntityManager.CreateEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<PersistentId>() },
                None = new[] { ComponentType.ReadOnly<UnderConstruction>(), ComponentType.ReadOnly<UnderDemolition>() },
            }))
            using (NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp))
            using (NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp))
            using (NativeArray<PersistentId> ids = query.ToComponentDataArray<PersistentId>(Allocator.Temp))
            {
                for (int i = 0; i < entities.Length; i++)
                {
                    Building b = buildings[i];
                    int homeId = HomeIds.ForBuilding(ids[i].Value);
                    // An abandoned building (issue #269) offers no homes: whoever lived there is evicted below.
                    bool kept = m_EntityManager.HasComponent<BuildingCondition>(entities[i]);
                    BuildingCondition condition = kept ? m_EntityManager.GetComponentData<BuildingCondition>(entities[i]) : default;
                    if (b.Homes <= 0 || homeId < 0 || condition.Abandoned)
                    {
                        continue;
                    }

                    int conditionPermille = kept ? condition.ConditionPermille : BuildingAgeing.Full;
                    int bedrooms = BedroomsFor(b);
                    int attraction = BuildingAgeing.AttractionPermille(conditionPermille, false);
                    // Homes on contaminated ground (issue #113) draw fewer households.
                    if (contamination != null)
                    {
                        float2 at = b.Footprint.Centre;
                        attraction = attraction * Core.Terrain.Layers.GroundContamination.HomeAttractionPermille(contamination.Sample(at.x, at.y)) / 1000;
                    }

                    if (attraction < 1000) m_Worn++;
                    m_Homes[homeId] = new Homes
                    {
                        Building = entities[i],
                        Count = b.Homes,
                        Attraction = attraction,
                        Offer = new HomeOffer
                        {
                            HomeId = homeId,
                            Building = entities[i],
                            Position = new float3(b.Footprint.Centre.x, b.GroundLevel, b.Footprint.Centre.y),
                            Bedrooms = bedrooms,
                            // The stand-in's rent by size for an ordinary plot, scaled by what the plot is worth (issue #109),
                            // the building's state (issue #269) and the housing index from demand (issue #273).
                            RentCents = (int)rents.Rent(Core.Economy.RentMarket.Housing, StubHousingMarket.RentFor(bedrooms),
                                LandValueSession.PlotPermille(landValue, b.Footprint),
                                Core.Economy.RentMarket.QualityPermille(BuildingAgeing.HomeQuality(conditionPermille))),
                            Quality = BuildingAgeing.HomeQuality(conditionPermille),
                        },
                        Social = stock.BinarySearch(homeId) >= 0,
                    };
                    m_Total += b.Homes;
                    if (m_Homes[homeId].Social) m_SocialTotal += b.Homes;
                }
            }

            // Who lives where, from the households; those whose building is gone lose their home.
            var homeless = new List<Entity>();
            using (NativeArray<Entity> households = HouseholdOps.SortedHouseholds(m_EntityManager, Allocator.Temp))
            {
                foreach (Entity e in households)
                {
                    Household h = m_EntityManager.GetComponentData<Household>(e);
                    if (!HomeIds.IsZoned(h.HomeId))
                    {
                        continue;
                    }

                    if (m_Homes.TryGetValue(h.HomeId, out Homes homes) && homes.Occupied < homes.Count)
                    {
                        homes.Occupied++;
                        if (h.HomeBuilding != homes.Building || !h.HomePosition.Equals(homes.Offer.Position))
                        {
                            // A save that lost the building reference, or a building that settled on the ground.
                            h.HomeBuilding = homes.Building;
                            h.HomePosition = homes.Offer.Position;
                            m_EntityManager.SetComponentData(e, h);
                        }
                    }
                    else
                    {
                        homeless.Add(e);
                    }
                }
            }

            foreach (KeyValuePair<int, Homes> pair in m_Homes)
            {
                int free = pair.Value.Count - pair.Value.Occupied;
                m_VacantCount += free;
                if (pair.Value.Social) m_SocialVacantCount += free;
                if (free > 0) VacantSet(pair.Value)[pair.Value.Offer.Bedrooms].Add(pair.Key);
            }

            foreach (Entity e in homeless)
            {
                // Evicted in household id order, each looking for another home in this market.
                HouseholdOps.LoseHome(m_EntityManager, e, this);
            }
        }

        public bool TryMoveIn(in HomeSearch search, out HomeOffer home)
        {
            if (m_Total == 0)
            {
                return Fallback.TryMoveIn(search, out home);
            }

            home = default;
            // Eligible households already in the city are offered a social home first (issue #267), at a rent from their income.
            if (m_SocialVacantCount > 0 && SocialHousingRules.Current.Eligible(search.IncomeCents, search.Members, MinimumWageCents())
                && TryTake(m_SocialVacant, search, false, out home))
            {
                home.RentCents = SocialHousingRules.Current.Rent(search.IncomeCents, home.RentCents);
                return true;
            }

            return TryTake(m_Vacant, search, true, out home);
        }

        SortedSet<int>[] VacantSet(Homes homes) => homes.Social ? m_SocialVacant : m_Vacant;

        /// <summary>Takes the smallest vacant home of these that fits (and is affordable, if <paramref name="checkRent"/>), nearest to work when the household says where that is.</summary>
        bool TryTake(SortedSet<int>[] vacantByBedrooms, in HomeSearch search, bool checkRent, out HomeOffer home)
        {
            home = default;
            // Rents differ by building with the land value (issue #109): homes the household cannot afford are passed over.
            int maxRent = checkRent ? search.MaxRentCents : int.MaxValue;
            for (int bedrooms = math.clamp(search.MinBedrooms, 1, 4); bedrooms <= 4; bedrooms++)
            {
                SortedSet<int> vacant = vacantByBedrooms[bedrooms];
                if (vacant.Count == 0)
                {
                    continue;
                }

                int best = -1;
                foreach (int id in vacant)
                {
                    if (m_Homes[id].Offer.RentCents > maxRent) continue;
                    best = id;
                    break;
                }

                if (best < 0)
                {
                    continue;
                }

                if (search.HasNearPosition)
                {
                    float bestDistance = float.MaxValue;
                    foreach (int id in vacant)
                    {
                        if (m_Homes[id].Offer.RentCents > maxRent) continue;
                        // Worn and derelict buildings (issue #269) draw people as if they were further away.
                        float attraction = m_Homes[id].Attraction / 1000f;
                        float d = math.distancesq(m_Homes[id].Offer.Position.xz, search.NearPosition.xz) / math.max(0.01f, attraction * attraction);
                        if (d < bestDistance)
                        {
                            bestDistance = d;
                            best = id;
                        }
                    }
                }
                else if (m_Worn > 0)
                {
                    // The best kept building, lowest number first among equals (issue #269).
                    int bestAttraction = m_Homes[best].Attraction;
                    foreach (int id in vacant)
                    {
                        if (bestAttraction >= 1000) break;
                        if (m_Homes[id].Offer.RentCents > maxRent) continue;
                        if (m_Homes[id].Attraction > bestAttraction)
                        {
                            bestAttraction = m_Homes[id].Attraction;
                            best = id;
                        }
                    }
                }

                Homes homes = m_Homes[best];
                homes.Occupied++;
                m_VacantCount--;
                if (homes.Social) m_SocialVacantCount--;
                if (homes.Occupied >= homes.Count) vacant.Remove(best);
                Revision++;
                home = homes.Offer;
                return true;
            }

            return false;
        }

        public void MoveOut(int homeId, uint householdId)
        {
            if (!HomeIds.IsZoned(homeId))
            {
                Fallback.MoveOut(homeId, householdId);
                return;
            }

            if (!m_Homes.TryGetValue(homeId, out Homes homes) || homes.Occupied <= 0)
            {
                return;
            }

            homes.Occupied--;
            m_VacantCount++;
            if (homes.Social) m_SocialVacantCount++;
            VacantSet(homes)[homes.Offer.Bedrooms].Add(homeId);
            Revision++;
        }

        public HomeOffer Get(int homeId)
        {
            if (!HomeIds.IsZoned(homeId)) return Fallback.Get(homeId);
            return m_Homes.TryGetValue(homeId, out Homes homes) ? homes.Offer : default;
        }

        /// <summary>Homes in a building and how many are taken; false if the market does not count it (not finished, no homes).</summary>
        public bool TryGetBuilding(int homeId, out int homes, out int occupied)
        {
            homes = occupied = 0;
            if (!m_Homes.TryGetValue(homeId, out Homes h)) return false;
            homes = h.Count;
            occupied = h.Occupied;
            return true;
        }

        /// <summary>The home numbers of every building with homes, lowest first (a starting population, issue #265).</summary>
        public void HomeNumbers(List<int> into)
        {
            into.Clear();
            into.AddRange(m_Homes.Keys);
            into.Sort();
        }

        /// <summary>Moves a household into a home of this building if one is vacant, whatever it costs (residents already living there).</summary>
        public bool TryMoveInto(int homeId, out HomeOffer home)
        {
            home = default;
            if (!m_Homes.TryGetValue(homeId, out Homes homes) || homes.Occupied >= homes.Count)
            {
                return false;
            }

            homes.Occupied++;
            m_VacantCount--;
            if (homes.Social) m_SocialVacantCount--;
            if (homes.Occupied >= homes.Count) VacantSet(homes)[homes.Offer.Bedrooms].Remove(homeId);
            Revision++;
            home = homes.Offer;
            return true;
        }
    }

    /// <summary>
    /// Makes the zoned buildings the housing market: wraps whatever stand-in
    /// <see cref="CityMarkets.Housing"/> holds (a new game's empty one, or the
    /// flats a save or <c>people stub</c> brought) in a
    /// <see cref="ZonedHousingMarket"/> for this world, and refreshes it when
    /// the buildings change, before households look for homes.
    /// </summary>
    [UpdateInGroup(typeof(PeopleSystemGroup))]
    [UpdateBefore(typeof(HouseholdMonthSystem))]
    public partial class HousingMarketSystem : SystemBase
    {
        /// <summary>The budget's line for the social housing stock's upkeep (issue #267).</summary>
        public const string SocialUpkeepId = "social_housing";

        Core.Economy.MunicipalBudget m_UpkeepBudget;
        long m_Upkeep = -1;

        protected override void OnUpdate()
        {
            ZonedHousingMarket market = Install(EntityManager);
            market.Refresh();

            // The social homes' upkeep, the municipality's share of it, every month while the stock lasts.
            Core.Economy.MunicipalBudget budget = Core.Economy.EconomySession.Current?.Budget;
            long upkeep = SocialHousingRules.Current.MonthlyUpkeepCents(market.SocialHomes);
            if (budget != null && (budget != m_UpkeepBudget || upkeep != m_Upkeep))
            {
                budget.SetRecurring(SocialUpkeepId, Translations.Mark("Social housing: upkeep"), upkeep);
                m_UpkeepBudget = budget;
                m_Upkeep = upkeep;
            }
        }

        /// <summary>The zoned market for this world, putting it in <see cref="CityMarkets.Housing"/> if another is there.</summary>
        public static ZonedHousingMarket Install(EntityManager em)
        {
            if (CityMarkets.Housing is ZonedHousingMarket zoned && zoned.EntityManager.Equals(em))
            {
                return zoned;
            }

            zoned = new ZonedHousingMarket(em, CityMarkets.StubHousing);
            CityMarkets.Housing = zoned;
            return zoned;
        }
    }
}
