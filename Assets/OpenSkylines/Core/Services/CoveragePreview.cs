using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Services
{
    /// <summary>
    /// Who a service building would reach where it is about to be put up, and
    /// who of them no building reaches yet (issue #677): what the placement
    /// tool shows before the click. Reach only, as the simulation measures it
    /// (<see cref="IServiceReach"/>); who gets one of the places is decided at
    /// the month's assignment. A home is <em>new</em> when no open building of
    /// the category that takes the same clients reaches it. It only reads, and
    /// keeps what it found out about each home until the coverage, the
    /// networks (<c>revision</c>) or the kind of client changes. The caller
    /// calls <see cref="Forget"/> when it takes new sites.
    /// </summary>
    public sealed class CoveragePreview
    {
        /// <summary>The homes in reach that no building of the category reaches yet.</summary>
        public readonly List<ServiceSite> Newly = new List<ServiceSite>();

        readonly Dictionary<long, bool> m_Covered = new Dictionary<long, bool>();
        readonly List<(ServiceType type, ServicePoint point)> m_Others = new List<(ServiceType, ServicePoint)>();
        ServiceCoverageMap m_Map;
        IServiceReach m_Reach;
        int m_Revision;
        string m_Category;
        ServiceDemand m_Demand;

        /// <summary>
        /// True when the type's clients are not homes (courts, cemeteries, waste
        /// sites...): it serves the whole city, wherever it stands.
        /// </summary>
        public bool CityWide { get; private set; }

        /// <summary>Households in reach, of those that have the type's clients.</summary>
        public int Households { get; private set; }

        /// <summary>Of <see cref="Households"/>, those no building of the category reaches yet.</summary>
        public int NewHouseholds { get; private set; }

        /// <summary>Clients in reach, counted as the type's demand says (residents, pupils, households...).</summary>
        public long Clients { get; private set; }

        /// <summary>Of <see cref="Clients"/>, those no building of the category reaches yet.</summary>
        public long NewClients { get; private set; }

        /// <summary>Households in reach that another building reaches too but that got no place at the last assignment.</summary>
        public int WaitingHouseholds { get; private set; }

        /// <summary>Whether homes can be this demand's clients at all.</summary>
        public static bool ComesFromHomes(ServiceDemand demand)
        {
            var every = new ServiceSite
            {
                Residents = 1, Households = 1, Pupils = 1, Students = 1, PrimaryPupils = 1, SecondaryPupils = 1, Infants = 1,
            };
            return every.DemandFor(demand) > 0;
        }

        /// <summary>Whether a building taking <paramref name="existing"/> already looks after those a new one taking <paramref name="wanted"/> would.</summary>
        public static bool SameClients(ServiceDemand existing, ServiceDemand wanted)
        {
            if (existing == wanted) return true;
            bool Level(ServiceDemand d) => d == ServiceDemand.PrimaryPupils || d == ServiceDemand.SecondaryPupils;
            return existing == ServiceDemand.Pupils && Level(wanted) || wanted == ServiceDemand.Pupils && Level(existing);
        }

        /// <summary>Drops what was found out about the homes.</summary>
        public void Forget() => m_Covered.Clear();

        /// <summary>Counts the homes <paramref name="building"/> (the one about to be built) would reach.</summary>
        public void Count(ServiceType type, in ServicePoint building, ServiceCoverageMap map, IReadOnlyList<ServiceSite> sites,
            IServiceReach reach = null, int revision = 0)
        {
            Newly.Clear();
            Households = NewHouseholds = WaitingHouseholds = 0;
            Clients = NewClients = 0;
            CityWide = false;
            if (type == null || map == null || sites == null) return;
            if (!ComesFromHomes(type.Demand))
            {
                CityWide = true;
                return;
            }

            reach ??= map.Reach;
            if (m_Map != map || m_Reach != reach || m_Revision != revision || m_Category != type.CategoryId || m_Demand != type.Demand)
            {
                m_Map = map;
                m_Reach = reach;
                m_Revision = revision;
                m_Category = type.CategoryId;
                m_Demand = type.Demand;
                m_Covered.Clear();
                m_Others.Clear();
                foreach (ServicePoint p in map.Points)
                {
                    ServiceType t = map.Registry.Find(p.TypeKey);
                    if (p.Open && t != null && t.CategoryId == type.CategoryId && SameClients(t.Demand, type.Demand)) m_Others.Add((t, p));
                }
            }

            foreach (ServiceSite site in sites)
            {
                int clients = site.DemandFor(type.Demand);
                if (clients <= 0 || !reach.TryReach(type, building, site.X, site.Z, out _, out _)) continue;
                Households += site.Households;
                Clients += clients;
                if (!m_Covered.TryGetValue(site.Key, out bool covered))
                {
                    foreach ((ServiceType t, ServicePoint p) in m_Others)
                    {
                        if (!reach.TryReach(t, p, site.X, site.Z, out _, out _)) continue;
                        covered = true;
                        break;
                    }

                    m_Covered[site.Key] = covered;
                }

                if (!covered)
                {
                    NewHouseholds += site.Households;
                    NewClients += clients;
                    Newly.Add(site);
                }
                else if (map.ServedBy(site.X, site.Z, type.CategoryId) == 0)
                {
                    WaitingHouseholds += site.Households;
                }
            }
        }
    }
}
