using System.Collections.Generic;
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
        }

        readonly EntityManager m_EntityManager;
        readonly Dictionary<int, Homes> m_Homes = new Dictionary<int, Homes>();

        /// <summary>Buildings with a vacant home, by bedrooms (index 1 to 4).</summary>
        readonly SortedSet<int>[] m_Vacant = { null, new SortedSet<int>(), new SortedSet<int>(), new SortedSet<int>(), new SortedSet<int>() };

        uint m_BuildingsVersion;
        bool m_Built;
        int m_Total;
        int m_VacantCount;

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

        public int VacantHomes => m_VacantCount + (m_Total == 0 ? Fallback.VacantHomes : 0);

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
            if (m_Built && !force && version == m_BuildingsVersion)
            {
                return;
            }

            m_Built = true;
            m_BuildingsVersion = version;
            Revision++;
            m_Homes.Clear();
            for (int b = 1; b <= 4; b++) m_Vacant[b].Clear();
            m_Total = 0;
            m_VacantCount = 0;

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
                    if (b.Homes <= 0 || homeId < 0)
                    {
                        continue;
                    }

                    int bedrooms = BedroomsFor(b);
                    m_Homes[homeId] = new Homes
                    {
                        Building = entities[i],
                        Count = b.Homes,
                        Offer = new HomeOffer
                        {
                            HomeId = homeId,
                            Building = entities[i],
                            Position = new float3(b.Footprint.Centre.x, b.GroundLevel, b.Footprint.Centre.y),
                            Bedrooms = bedrooms,
                            // Rents follow the stand-in's by size until the economy sets them.
                            RentCents = StubHousingMarket.RentFor(bedrooms),
                            Quality = 50,
                        },
                    };
                    m_Total += b.Homes;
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
                if (free > 0) m_Vacant[pair.Value.Offer.Bedrooms].Add(pair.Key);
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
            // The smallest home that fits and is affordable; nearest to work when the household says where that is.
            for (int bedrooms = math.clamp(search.MinBedrooms, 1, 4); bedrooms <= 4; bedrooms++)
            {
                SortedSet<int> vacant = m_Vacant[bedrooms];
                if (vacant.Count == 0 || StubHousingMarket.RentFor(bedrooms) > search.MaxRentCents)
                {
                    continue;
                }

                int best = vacant.Min;
                if (search.HasNearPosition)
                {
                    float bestDistance = float.MaxValue;
                    foreach (int id in vacant)
                    {
                        float d = math.distancesq(m_Homes[id].Offer.Position.xz, search.NearPosition.xz);
                        if (d < bestDistance)
                        {
                            bestDistance = d;
                            best = id;
                        }
                    }
                }

                Homes homes = m_Homes[best];
                homes.Occupied++;
                m_VacantCount--;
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
            m_Vacant[homes.Offer.Bedrooms].Add(homeId);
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
            if (homes.Occupied >= homes.Count) m_Vacant[homes.Offer.Bedrooms].Remove(homeId);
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
        protected override void OnUpdate()
        {
            Install(EntityManager).Refresh();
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
