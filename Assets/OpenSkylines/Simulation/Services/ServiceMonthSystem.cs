using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Services;
using OpenSkylines.Simulation.People;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Simulation.Services
{
    /// <summary>
    /// Runs the city's public services (docs/design/SERVICES.md):
    /// <list type="bullet">
    /// <item>every tick, makes <see cref="CityMarkets.Life"/> this world's <see cref="ServiceCityLife"/>;</item>
    /// <item>when the buildings, the registry or the economy change, books each
    /// category's upkeep on the budget (<c>services.&lt;category&gt;</c>, paid by
    /// the services department);</item>
    /// <item>at the start of each month, before households take stock
    /// (<see cref="HouseholdMonthSystem"/>), staffs the buildings from the
    /// services department's service level times each category's
    /// (<see cref="ServiceLevels"/>), as far as the economy's labour market
    /// filled their posts (<see cref="PostStaff"/>, issue #299), and shares their capacity out
    /// between the homes (<see cref="ServiceCoverageMap.Assign"/>).</item>
    /// </list>
    /// </summary>
    [UpdateInGroup(typeof(PeopleSystemGroup))]
    [UpdateAfter(typeof(HousingMarketSystem))]
    [UpdateBefore(typeof(HouseholdMonthSystem))]
    public partial class ServiceMonthSystem : SystemBase
    {
        uint m_UpkeepVersion = uint.MaxValue;
        int m_UpkeepRegistry = -1;
        int m_UpkeepStaff = -1;
        int m_UpkeepAssets = -1;
        MunicipalBudget m_Budget;
        EconomyWorld m_PostsEconomy;
        uint m_PostsVersion = uint.MaxValue;
        int m_PostsRegistry = -1;
        int m_PostsLevelBp = -1;
        long m_PostsTransport = long.MinValue;
        readonly HashSet<string> m_Booked = new HashSet<string>();

        protected override void OnCreate() => RequireForUpdate<SimClock>();

        protected override void OnUpdate()
        {
            Install(EntityManager);
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            if (clock.StartedNewMonth)
            {
                CompleteDependency();
                RunMonth(EntityManager);
            }

            BookUpkeep();
        }

        /// <summary>This world's <see cref="ServiceCityLife"/>, put in <see cref="CityMarkets.Life"/> if another is there.</summary>
        public static ServiceCityLife Install(EntityManager em)
        {
            ICityLife current = CityMarkets.Life;
            if (current is ServiceCityLife mine && mine.EntityManager.Equals(em)) return mine;
            ICityLife fallback = current is ServiceCityLife other ? other.Fallback : current;
            var life = new ServiceCityLife(em, fallback);
            CityMarkets.Life = life;
            return life;
        }

        void BookUpkeep()
        {
            EconomyWorld economy = EconomySession.Current;
            MunicipalBudget budget = economy?.Budget;
            uint version = ServiceBuildings.Version(EntityManager);
            int registry = ServiceRegistry.Current.Version;
            if (economy != null)
            {
                // The posts follow the buildings, the registry and the services department's level (issue #299).
                int levelBp = budget.ServiceLevelBp(Departments.Services);
                long transport = TransportPostsStamp(EntityManager); // airports and ports employ people too (#570)
                if (economy != m_PostsEconomy || version != m_PostsVersion || registry != m_PostsRegistry || levelBp != m_PostsLevelBp || transport != m_PostsTransport)
                {
                    PostStaff(EntityManager, economy);
                    m_PostsEconomy = economy;
                    m_PostsVersion = version;
                    m_PostsRegistry = registry;
                    m_PostsLevelBp = levelBp;
                    m_PostsTransport = transport;
                }
            }

            int staff = economy?.PublicStaff.Version ?? 0;
            int assets = Core.Politics.NationalAssets.Stamp; // god mode sold or bought a service: the city's share changes (issue #330)
            if (budget == null || (budget == m_Budget && version == m_UpkeepVersion && registry == m_UpkeepRegistry && staff == m_UpkeepStaff && assets == m_UpkeepAssets)) return;
            if (budget != m_Budget) m_Booked.Clear();
            m_UpkeepAssets = assets;
            m_Budget = budget;
            m_UpkeepVersion = version;
            m_UpkeepRegistry = registry;
            m_UpkeepStaff = staff;
            Book(budget, ServiceBuildings.Points(EntityManager), m_Booked, ServiceLevelStore.Of(EntityManager), economy.PublicStaff);
        }

        /// <summary>
        /// Hands every service building's posts to the economy's labour market
        /// (issue #299): its type's staff at its service level, by skill; none
        /// when it is closed. Buildings that went lay their staff off.
        /// </summary>
        public static void PostStaff(EntityManager em, EconomyWorld economy)
        {
            if (economy == null) return;
            int levelBp = economy.Budget.ServiceLevelBp(Departments.Services);
            ServiceLevels levels = ServiceLevelStore.Of(em);
            var posts = new List<PublicPost>();
            foreach (ServiceBuilding b in ServiceBuildings.All(em))
            {
                ServiceType type = ServiceRegistry.Current.Find(b.TypeKey);
                posts.Add(ServiceStaffing.Post(b.Id, b.Position.x, b.Position.y, type, b.Open, levels.StaffingBp(type?.CategoryId, levelBp)));
            }

            // The open airports' and the ports' staff (#570): public employers too, their wages on the transport budget.
            Core.Air.AirportCharges.AddPosts(Transport.AirportSystem.Of(em.World)?.Book, posts);
            Core.Transport.PortBudget.AddPosts(Transport.PortSession.Current, posts);
            economy.SetPublicPosts(posts);
        }

        /// <summary>Changes when the open airports or the port facilities change, so their posts are set again.</summary>
        static long TransportPostsStamp(EntityManager em)
        {
            uint airports = Transport.AirportSystem.Of(em.World)?.Book.Revision ?? 0;
            uint ports = Transport.PortSession.Current?.FacilitiesRevision ?? 0;
            return ((long)airports << 32) | ports;
        }

        /// <summary>
        /// Staffs a building at a service level: with a running economy, by the
        /// people it actually employs (at most the level; issue #299), else as
        /// if fully hired at the level. Closed buildings have nobody.
        /// </summary>
        public static void Staff(ref ServiceBuilding b, ServiceType type, int levelBp, EconomyWorld economy)
        {
            int level = b.Open ? levelBp : 0;
            if (economy != null && b.Open && type != null && type.Staff > 0)
            {
                int workers = economy.PublicStaff.Workers(b.Id);
                b.StaffingBp = ServiceStaffing.StaffingBp(type, level, workers);
                b.Staffed = workers;
            }
            else
            {
                b.StaffingBp = level;
                b.Staffed = ServiceUpkeep.Staffed(type, level);
            }
        }

        /// <summary>
        /// Sets each category's monthly upkeep on the budget, and clears the
        /// costs of categories booked before that are no longer in the registry.
        /// Each category's upkeep is at its service level (<paramref name="levels"/>, issue #282).
        /// With <paramref name="staff"/> (issue #299), the wage share of the
        /// upkeep is replaced by the wages of the staff actually employed.
        /// </summary>
        public static void Book(MunicipalBudget budget, IReadOnlyList<ServicePoint> points, HashSet<string> booked, ServiceLevels levels = null, PublicStaff staff = null)
        {
            var now = new HashSet<string>();
            Func<int, long> wages = staff == null ? null : (Func<int, long>)staff.MonthlyWagesCents;
            foreach ((ServiceCategory category, long cents) in ServiceUpkeep.MonthlyByCategory(ServiceRegistry.Current, points, levels, cityShareOnly: true, staffWages: wages))
            {
                budget.SetRecurring(category.CostId, category.Name, cents);
                if (cents > 0) now.Add(category.CostId);
            }

            foreach (string id in booked)
            {
                if (!now.Contains(id)) budget.SetRecurring(id, null, 0);
            }

            booked.Clear();
            booked.UnionWith(now);
        }

        /// <summary>One month of services: staffing, then who is served by what. Public so tests and commands can run it.</summary>
        public static ServiceCoverageMap RunMonth(EntityManager em)
        {
            EconomyWorld economy = EconomySession.Current;
            int levelBp = economy?.Budget.ServiceLevelBp(Departments.Services) ?? EconomyMath.BasisPoints;
            ServiceLevels levels = ServiceLevelStore.Of(em);
            PostStaff(em, economy);
            using (EntityQuery q = em.CreateEntityQuery(typeof(ServiceBuilding)))
            using (NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity e in entities)
                {
                    ServiceBuilding b = em.GetComponentData<ServiceBuilding>(e);
                    ServiceType type = ServiceRegistry.Current.Find(b.TypeKey);
                    Staff(ref b, type, levels.StaffingBp(type?.CategoryId, levelBp), economy);
                    em.SetComponentData(e, b);
                }
            }

            ServiceCoverageMap map = ServiceCoverageMap.Assign(ServiceRegistry.Current, Sites(em), ServiceBuildings.Points(em), ServiceBuildings.Reach);
            using (EntityQuery q = em.CreateEntityQuery(typeof(ServiceBuilding)))
            using (NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity e in entities)
                {
                    ServiceBuilding b = em.GetComponentData<ServiceBuilding>(e);
                    b.Load = map.Load(b.Id);
                    em.SetComponentData(e, b);
                }
            }

            ServiceBuildings.SetCoverage(em, map);
            return map;
        }

        /// <summary>
        /// Every home with people in it, households at the same spot together,
        /// with their clients by kind: pupils by level (6 to 14 basic, 15 to
        /// 17 upper secondary) and the infants who go to day care
        /// (<see cref="DayPlanner.InDayCare"/>), for schools by level (issue #292).
        /// Without a clock every pupil counts as basic and no infant as in day care.
        /// </summary>
        public static List<ServiceSite> Sites(EntityManager em)
        {
            bool dated;
            SimClock clock;
            using (EntityQuery cq = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>()))
            {
                dated = cq.TryGetSingleton(out clock);
            }

            int today = dated ? (int)clock.DayNumber : 0;
            var sites = new Dictionary<long, ServiceSite>();
            using (NativeArray<Entity> households = HouseholdOps.SortedHouseholds(em, Allocator.Temp))
            {
                foreach (Entity e in households)
                {
                    Household h = em.GetComponentData<Household>(e);
                    if (h.IsHomeless) continue;
                    DynamicBuffer<Person> members = em.GetBuffer<Person>(e);
                    long key = ServiceSite.KeyOf(h.HomePosition.x, h.HomePosition.z);
                    if (!sites.TryGetValue(key, out ServiceSite s))
                    {
                        s = new ServiceSite { Key = key, X = h.HomePosition.x, Z = h.HomePosition.z };
                    }

                    s.Households++;
                    s.Residents += members.Length;
                    bool carerAtHome = false;
                    for (int i = 0; i < members.Length && dated; i++)
                    {
                        Person m = members[i];
                        carerAtHome |= Demography.AgeOn(m.BirthDay, today) >= Demography.AdultAge
                            && (m.Activity == Activity.Retired || m.Activity == Activity.JobSeeking);
                    }

                    for (int i = 0; i < members.Length; i++)
                    {
                        Person m = members[i];
                        if (m.Activity == Activity.Pupil)
                        {
                            s.Pupils++;
                            if (dated && Demography.AgeOn(m.BirthDay, today) >= Schooling.SecondaryAge) s.SecondaryPupils++;
                            else s.PrimaryPupils++;
                        }
                        else if (m.Activity == Activity.Student)
                        {
                            s.Students++;
                        }
                        else if (m.Activity == Activity.Infant && dated
                                 && DayPlanner.InDayCare(m, Demography.AgeOn(m.BirthDay, today), carerAtHome, clock.WorldSeed))
                        {
                            s.Infants++;
                        }
                    }

                    sites[key] = s;
                }
            }

            var list = new List<ServiceSite>(sites.Values);
            list.Sort((a, b) => a.Key.CompareTo(b.Key));
            return list;
        }
    }
}
