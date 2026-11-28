using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Economy;

namespace OpenSkylines.Core.Services
{
    /// <summary>
    /// A place where people live, as coverage sees it: every household at the
    /// same home position together (a residential building), with how many of
    /// each kind of client it has.
    /// </summary>
    public struct ServiceSite
    {
        /// <summary><see cref="KeyOf"/> of the position.</summary>
        public long Key;
        public float X;
        public float Z;
        public int Residents;
        public int Households;
        public int Pupils;
        public int Students;

        /// <summary>Of <see cref="Pupils"/>, those in basic education (6 to 14); the rest are in upper secondary (issue #292).</summary>
        public int PrimaryPupils;

        /// <summary>Of <see cref="Pupils"/>, those in upper secondary (15 to 17).</summary>
        public int SecondaryPupils;

        /// <summary>Infants who go to day care.</summary>
        public int Infants;

        /// <summary>The position to the decimetre, packed: homes at the same spot are one site.</summary>
        public static long KeyOf(float x, float z)
        {
            long xi = (long)Math.Round(x * 10.0, MidpointRounding.AwayFromZero);
            long zi = (long)Math.Round(z * 10.0, MidpointRounding.AwayFromZero);
            return (xi << 32) ^ (zi & 0xffffffffL);
        }

        public readonly int DemandFor(ServiceDemand demand)
        {
            switch (demand)
            {
                case ServiceDemand.Households: return Households;
                case ServiceDemand.Pupils: return Pupils;
                case ServiceDemand.Students: return Students;
                case ServiceDemand.PrimaryPupils: return PrimaryPupils;
                case ServiceDemand.SecondaryPupils: return SecondaryPupils;
                case ServiceDemand.Infants: return Infants;
                case ServiceDemand.Cases:
                case ServiceDemand.Inmates: return 0; // city-wide justice (issue #286): no home is a client
                case ServiceDemand.Graves:
                case ServiceDemand.Cremations: return 0; // city-wide deathcare (issue #291): hearses, not homes
                case ServiceDemand.Mail: return 0; // city-wide sorting (issue #296)
                case ServiceDemand.Waste: return 0; // city-wide waste facilities (issue #284)
                case ServiceDemand.Evacuees: return 0; // emergency shelters (issue #358): the evacuation fills them, not homes
                default: return Residents;
            }
        }
    }

    /// <summary>A service building as coverage sees it: a snapshot of the ECS entity (<c>Simulation.Services.ServiceBuilding</c>).</summary>
    public struct ServicePoint
    {
        /// <summary>The building's service id, never reused.</summary>
        public int Id;

        /// <summary><see cref="ServiceType.Key"/>.</summary>
        public uint TypeKey;
        public float X;
        public float Z;

        /// <summary>Share of its staff at work, 0 to 10 000: scales its capacity and its effects.</summary>
        public int StaffingBp;

        /// <summary>Closed buildings serve nobody and cost nothing.</summary>
        public bool Open;
    }

    /// <summary>
    /// How far a service building reaches. The framework's one seam for
    /// distance: <see cref="TravelTimeReach"/> (travel time over the networks,
    /// issue #280) in the game, <see cref="StraightLineReach"/> without networks.
    /// </summary>
    public interface IServiceReach
    {
        /// <summary>
        /// Whether <paramref name="building"/> reaches the place at (x, z).
        /// <paramref name="strengthBp"/> is how much of its effect arrives there
        /// (0 to 10 000); <paramref name="order"/> ranks the buildings a place
        /// can reach, lower first (nearer, quicker).
        /// </summary>
        bool TryReach(ServiceType type, in ServicePoint building, float x, float z, out int strengthBp, out long order);
    }

    /// <summary>
    /// Straight-line distance: a building reaches places within its type's
    /// range, at full strength up to half the range and fading to half
    /// strength at its edge. Orders by distance in centimetres.
    /// </summary>
    public sealed class StraightLineReach : IServiceReach
    {
        public static readonly StraightLineReach Instance = new StraightLineReach();

        public bool TryReach(ServiceType type, in ServicePoint building, float x, float z, out int strengthBp, out long order)
        {
            double dx = x - (double)building.X, dz = z - (double)building.Z;
            double d = Math.Sqrt(dx * dx + dz * dz);
            double range = type.RangeMetres;
            order = (long)Math.Round(d * 100.0);
            if (d > range)
            {
                strengthBp = 0;
                return false;
            }

            double half = range / 2;
            strengthBp = d <= half ? EconomyMath.BasisPoints : (int)Math.Round(EconomyMath.BasisPoints * (1.0 - 0.5 * (d - half) / half));
            return true;
        }
    }

    /// <summary>
    /// Who is served by what, worked out once a month (<see cref="Assign"/>):
    /// for each home site and each <see cref="ServiceCategory"/>, the building
    /// that serves it (or none), and each building's load. Effects at a home
    /// (<see cref="Score"/>) follow from the building serving it, its staffing
    /// and its reach. Places that were not homes at the last assignment (a
    /// building finished this month, a query from the inspector) get an
    /// estimate from the nearest building in reach, without capacity.
    /// Deterministic: sites and buildings are taken in a fixed order.
    /// </summary>
    public sealed class ServiceCoverageMap
    {
        readonly ServiceRegistry m_Registry;
        readonly IServiceReach m_Reach;
        readonly string[] m_CategoryIds;
        readonly Dictionary<long, int[]> m_Served;
        readonly Dictionary<int, int> m_Load;
        readonly List<ServicePoint> m_Points = new List<ServicePoint>();
        readonly Dictionary<int, int> m_PointIndex = new Dictionary<int, int>();

        ServiceCoverageMap(ServiceRegistry registry, IServiceReach reach, string[] categoryIds, Dictionary<long, int[]> served, Dictionary<int, int> load, IReadOnlyList<ServicePoint> points)
        {
            m_Registry = registry ?? ServiceRegistry.Current;
            m_Reach = reach ?? StraightLineReach.Instance;
            m_CategoryIds = categoryIds;
            m_Served = served;
            m_Load = load;
            SetPoints(points);
        }

        public ServiceRegistry Registry => m_Registry;
        public IServiceReach Reach => m_Reach;

        /// <summary>The buildings, by id.</summary>
        public IReadOnlyList<ServicePoint> Points => m_Points;

        /// <summary>Home sites the last assignment looked at.</summary>
        public int SiteCount => m_Served.Count;

        /// <summary>No assignment yet: every place gets the estimate.</summary>
        public static ServiceCoverageMap Empty(ServiceRegistry registry = null, IReadOnlyList<ServicePoint> points = null, IServiceReach reach = null)
        {
            registry ??= ServiceRegistry.Current;
            return new ServiceCoverageMap(registry, reach, CategoryIdsOf(registry), new Dictionary<long, int[]>(), new Dictionary<int, int>(), points);
        }

        static string[] CategoryIdsOf(ServiceRegistry registry)
        {
            var ids = new string[registry.Categories.Count];
            for (int i = 0; i < ids.Length; i++) ids[i] = registry.Categories[i].Id;
            return ids;
        }

        void SetPoints(IReadOnlyList<ServicePoint> points)
        {
            m_Points.Clear();
            m_PointIndex.Clear();
            if (points == null) return;
            m_Points.AddRange(points);
            m_Points.Sort((a, b) => a.Id.CompareTo(b.Id));
            for (int i = 0; i < m_Points.Count; i++) m_PointIndex[m_Points[i].Id] = i;
        }

        /// <summary>
        /// The same assignment over a new snapshot of the buildings (one was
        /// built, closed or removed during the month): homes keep the building
        /// that serves them until the next assignment; a removed building
        /// serves nobody.
        /// </summary>
        public ServiceCoverageMap WithPoints(IReadOnlyList<ServicePoint> points) =>
            new ServiceCoverageMap(m_Registry, m_Reach, m_CategoryIds, m_Served, m_Load, points);

        /// <summary>
        /// Shares the buildings' capacity out between the home sites, category
        /// by category: each site goes to the nearest building in reach with
        /// room for all its clients, nearest sites first (ties by key).
        /// A building's room is its capacity times its staffing.
        /// </summary>
        public static ServiceCoverageMap Assign(ServiceRegistry registry, IReadOnlyList<ServiceSite> sites, IReadOnlyList<ServicePoint> points, IServiceReach reach = null)
        {
            registry ??= ServiceRegistry.Current;
            reach ??= StraightLineReach.Instance;
            string[] categoryIds = CategoryIdsOf(registry);
            var served = new Dictionary<long, int[]>();
            var load = new Dictionary<int, int>();
            var orderedSites = new List<ServiceSite>(sites ?? Array.Empty<ServiceSite>());
            orderedSites.Sort((a, b) => a.Key.CompareTo(b.Key));
            foreach (ServiceSite s in orderedSites)
            {
                if (!served.ContainsKey(s.Key)) served[s.Key] = new int[categoryIds.Length];
            }

            var map = new ServiceCoverageMap(registry, reach, categoryIds, served, load, points);
            for (int c = 0; c < categoryIds.Length; c++)
            {
                map.AssignCategory(c, orderedSites);
            }

            return map;
        }

        struct Candidate
        {
            public long Order;
            public int Point;
        }

        void AssignCategory(int c, List<ServiceSite> sites)
        {
            // The open buildings of the category, by id, and the room each has.
            var buildings = new List<int>();
            var room = new Dictionary<int, long>();
            for (int i = 0; i < m_Points.Count; i++)
            {
                ServicePoint p = m_Points[i];
                ServiceType t = m_Registry.Find(p.TypeKey);
                if (!p.Open || t == null || t.CategoryId != m_CategoryIds[c]) continue;
                buildings.Add(i);
                room[i] = EconomyMath.MulDiv(t.Capacity, Math.Max(0, Math.Min(EconomyMath.BasisPoints, p.StaffingBp)), EconomyMath.BasisPoints);
            }

            if (buildings.Count == 0) return;

            // Each site's buildings in reach, nearest first.
            var waiting = new List<(long best, int site, List<Candidate> candidates)>();
            for (int s = 0; s < sites.Count; s++)
            {
                List<Candidate> candidates = null;
                foreach (int i in buildings)
                {
                    ServicePoint p = m_Points[i];
                    ServiceType t = m_Registry.Find(p.TypeKey);
                    if (sites[s].DemandFor(t.Demand) <= 0) continue;
                    if (!m_Reach.TryReach(t, p, sites[s].X, sites[s].Z, out _, out long order)) continue;
                    candidates ??= new List<Candidate>();
                    candidates.Add(new Candidate { Order = order, Point = i });
                }

                if (candidates == null) continue;
                candidates.Sort((a, b) => a.Order != b.Order ? a.Order.CompareTo(b.Order) : m_Points[a.Point].Id.CompareTo(m_Points[b.Point].Id));
                waiting.Add((candidates[0].Order, s, candidates));
            }

            waiting.Sort((a, b) => a.best != b.best ? a.best.CompareTo(b.best) : sites[a.site].Key.CompareTo(sites[b.site].Key));
            foreach ((long _, int s, List<Candidate> candidates) in waiting)
            {
                foreach (Candidate k in candidates)
                {
                    ServicePoint p = m_Points[k.Point];
                    int demand = sites[s].DemandFor(m_Registry.Find(p.TypeKey).Demand);
                    if (room[k.Point] < demand) continue;
                    room[k.Point] -= demand;
                    m_Load.TryGetValue(p.Id, out int l);
                    m_Load[p.Id] = l + demand;
                    m_Served[sites[s].Key][c] = p.Id;
                    break;
                }
            }
        }

        /// <summary>Clients a building took at the last assignment, counted as its type's demand says.</summary>
        public int Load(int buildingId) => m_Load.TryGetValue(buildingId, out int l) ? l : 0;

        bool TryPoint(int id, out ServicePoint point, out ServiceType type)
        {
            type = null;
            point = default;
            if (id == 0 || !m_PointIndex.TryGetValue(id, out int i)) return false;
            point = m_Points[i];
            type = m_Registry.Find(point.TypeKey);
            return type != null && point.Open;
        }

        /// <summary>
        /// The building of a category that serves the place, 0 for none: the
        /// assigned one for a home site, else the nearest open one in reach.
        /// </summary>
        public int ServedBy(float x, float z, string categoryId)
        {
            int c = Array.IndexOf(m_CategoryIds, categoryId);
            if (m_Served.TryGetValue(ServiceSite.KeyOf(x, z), out int[] assigned))
            {
                return c >= 0 && TryPoint(assigned[c], out _, out _) ? assigned[c] : 0;
            }

            return Nearest(x, z, categoryId, null);
        }

        int Nearest(float x, float z, string categoryId, string effect)
        {
            int best = 0;
            long bestOrder = long.MaxValue;
            foreach (ServicePoint p in m_Points)
            {
                ServiceType t = m_Registry.Find(p.TypeKey);
                if (!p.Open || t == null) continue;
                if (categoryId != null && t.CategoryId != categoryId) continue;
                if (effect != null && !t.Has(effect)) continue;
                if (!m_Reach.TryReach(t, p, x, z, out _, out long order) || order >= bestOrder) continue;
                best = p.Id;
                bestOrder = order;
            }

            return best;
        }

        IEnumerable<int> ServingBuildings(float x, float z)
        {
            if (m_Served.TryGetValue(ServiceSite.KeyOf(x, z), out int[] assigned))
            {
                foreach (int id in assigned)
                {
                    if (id != 0) yield return id;
                }

                yield break;
            }

            foreach (string category in m_CategoryIds)
            {
                int id = Nearest(x, z, category, null);
                if (id != 0) yield return id;
            }
        }

        /// <summary>
        /// An effect at a place, 0 to 100: the sum over the buildings that
        /// serve it (one per category) of the effect's points, times how much
        /// of it reaches the place and the building's staffing.
        /// </summary>
        public int Score(float x, float z, string effect)
        {
            long sum = 0;
            foreach (int id in ServingBuildings(x, z))
            {
                if (!TryPoint(id, out ServicePoint p, out ServiceType t)) continue;
                int points = t.PointsOf(effect);
                if (points == 0 || !m_Reach.TryReach(t, p, x, z, out int strength, out _)) continue;
                long staffing = Math.Max(0, Math.Min(EconomyMath.BasisPoints, p.StaffingBp));
                sum += EconomyMath.MulDiv(EconomyMath.MulDiv(points, strength, EconomyMath.BasisPoints), staffing, EconomyMath.BasisPoints);
            }

            return (int)Math.Min(100, sum);
        }

        /// <summary>The building with an effect that serves the place (a pupil's school), if any.</summary>
        public bool TryServing(float x, float z, string effect, out ServicePoint building)
        {
            foreach (int id in ServingBuildings(x, z))
            {
                if (TryPoint(id, out building, out ServiceType t) && t.Has(effect)) return true;
            }

            building = default;
            return false;
        }

        /// <summary>Whether any open building has the effect: until one does, the stand-in answers for it.</summary>
        public bool AnyWith(string effect)
        {
            foreach (ServicePoint p in m_Points)
            {
                ServiceType t = m_Registry.Find(p.TypeKey);
                if (p.Open && t != null && t.Has(effect)) return true;
            }

            return false;
        }

        // ---------- Saves (part of the services.buildings section) ----------

        /// <summary>The assignment and loads, in key and id order. The buildings are the ECS entities' and are not written.</summary>
        public void Write(BinaryWriter w)
        {
            w.Write(m_CategoryIds.Length);
            foreach (string id in m_CategoryIds) w.Write(id);
            var keys = new List<long>(m_Served.Keys);
            keys.Sort();
            w.Write(keys.Count);
            foreach (long key in keys)
            {
                w.Write(key);
                foreach (int id in m_Served[key]) w.Write(id);
            }

            var ids = new List<int>(m_Load.Keys);
            ids.Sort();
            w.Write(ids.Count);
            foreach (int id in ids)
            {
                w.Write(id);
                w.Write(m_Load[id]);
            }
        }

        /// <summary>Reads <see cref="Write"/>. Categories the registry no longer has are dropped; new ones serve nobody until the next assignment.</summary>
        public static ServiceCoverageMap Read(BinaryReader r, ServiceRegistry registry, IReadOnlyList<ServicePoint> points, IServiceReach reach = null)
        {
            registry ??= ServiceRegistry.Current;
            string[] current = CategoryIdsOf(registry);
            int savedCount = global::OpenSkylines.Core.Saving.BoundedRead.Count(r, 1, 65536, "the service categories");
            var map = new int[savedCount];
            for (int i = 0; i < savedCount; i++) map[i] = Array.IndexOf(current, r.ReadString());
            var served = new Dictionary<long, int[]>();
            int sites = r.ReadInt32();
            for (int s = 0; s < sites; s++)
            {
                long key = r.ReadInt64();
                var row = new int[current.Length];
                for (int i = 0; i < savedCount; i++)
                {
                    int id = r.ReadInt32();
                    if (map[i] >= 0) row[map[i]] = id;
                }

                served[key] = row;
            }

            var load = new Dictionary<int, int>();
            int loads = r.ReadInt32();
            for (int i = 0; i < loads; i++) load[r.ReadInt32()] = r.ReadInt32();
            return new ServiceCoverageMap(registry, reach, current, served, load, points);
        }
    }

    /// <summary>Staff and upkeep of service buildings, for the budget.</summary>
    public static class ServiceUpkeep
    {
        /// <summary>Workers at a building running at <paramref name="staffingBp"/> of its staff.</summary>
        public static int Staffed(ServiceType type, int staffingBp) =>
            type == null ? 0 : (int)EconomyMath.MulDiv(type.Staff, Math.Max(0, Math.Min(EconomyMath.BasisPoints, staffingBp)), EconomyMath.BasisPoints);

        /// <summary>
        /// Each category's monthly upkeep, in cents, in registry order, zeros
        /// included (so the budget's cost goes when the last building does):
        /// the full upkeep of every open building, times its category's
        /// service level when <paramref name="levels"/> is given. Closed ones cost nothing.
        /// With <paramref name="cityShareOnly"/>, only what the city pays
        /// (<see cref="ServiceOwnership.CityCost"/>): nothing for a state-run
        /// or private service, the municipal share of a shared one.
        /// With <paramref name="staffWages"/> (issue #299: staff hired from the
        /// labour market), a building costs its running costs apart from wages
        /// (<see cref="ServiceStaffing.RunningCostCents"/>, at the service level)
        /// plus the wages of the people it employs, a month, by building id.
        /// </summary>
        public static List<(ServiceCategory category, long cents)> MonthlyByCategory(ServiceRegistry registry, IEnumerable<ServicePoint> points, ServiceLevels levels = null, bool cityShareOnly = false,
            Func<int, long> staffWages = null)
        {
            registry ??= ServiceRegistry.Current;
            var sums = new long[registry.Categories.Count];
            var wages = new long[registry.Categories.Count];
            foreach (ServicePoint p in points)
            {
                ServiceType t = registry.Find(p.TypeKey);
                if (t == null || !p.Open) continue;
                int c = registry.CategoryIndex(t.CategoryId);
                if (c < 0) continue;
                if (staffWages == null)
                {
                    sums[c] += t.UpkeepCentsPerMonth;
                }
                else
                {
                    sums[c] += ServiceStaffing.RunningCostCents(t);
                    wages[c] += Math.Max(0, staffWages(p.Id));
                }
            }

            var list = new List<(ServiceCategory, long)>(sums.Length);
            for (int c = 0; c < sums.Length; c++)
            {
                ServiceCategory category = registry.Categories[c];
                long cents = (levels == null ? sums[c] : levels.Upkeep(category.Id, sums[c])) + wages[c];
                list.Add((category, cityShareOnly ? ServiceOwnership.CityCost(category.Id, cents) : cents));
            }

            return list;
        }
    }
}
