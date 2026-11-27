using System;
using System.Collections.Generic;
using OpenSkylines.Core.Accessibility;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Core.Services
{
    /// <summary>
    /// Optional for an <see cref="IServiceReach"/>: the discs that hold every
    /// place a building may reach, so the coverage overlay asks only there
    /// (<see cref="ServiceCoverageLayer"/>). Without it, the overlay asks within
    /// the type's range.
    /// </summary>
    public interface IServiceReachArea
    {
        void Area(ServiceType type, in ServicePoint building, List<(float x, float z, float radius)> discs);
    }

    /// <summary>
    /// Coverage by travel time over the networks (issue #280): a building
    /// reaches the places people can get to from it within its type's
    /// budget (<see cref="ServiceType.TravelBudgetSeconds"/>), walking along
    /// the footways or driving along the roads (<see cref="ServiceType.TravelMode"/>).
    /// The networks are the accessibility machinery's (issue #117,
    /// <see cref="TravelGraph"/> and <see cref="TravelSearch"/>).
    /// <list type="bullet">
    /// <item>From the building, people walk (<see cref="Access"/>) to the
    /// nearest network nodes within <see cref="SnapMetres"/>, travel (one
    /// bounded search per building, kept until the networks change), then walk
    /// from a node near the place. Walking straight there across the ground
    /// (with the streets' detour) also counts, so next-door homes are served.</item>
    /// <item>Strength: full up to half the budget, fading to half at its end;
    /// order: the time in whole milliseconds.</item>
    /// <item>Times run from the building out (a crew's or a vehicle's run;
    /// one-way streets can make the way back differ).</item>
    /// <item>Where there is no network for the type's mode at all (no roads yet,
    /// a test world), it falls back to <see cref="StraightLineReach"/>.</item>
    /// </list>
    /// Deterministic: the same graph gives the same times (the search adds
    /// floats in a fixed order), rounded to milliseconds. Not thread-safe.
    /// </summary>
    public sealed class TravelTimeReach : IServiceReach, IServiceReachArea
    {
        /// <summary>Average driving speed in town, junctions included, m/s: turns a range into a driving budget.</summary>
        public const double DriveReferenceSpeed = 8.0;

        /// <summary>How far people walk between a door and the network, metres.</summary>
        public const float SnapMetres = 100f;

        /// <summary>Getting on and off the network: on foot, up to four nodes within <see cref="SnapMetres"/>.</summary>
        public static readonly AccessRule Access = AccessRule.Walking(SnapMetres, 0f, maxNodes: 4);

        TravelGraph m_Walk;
        TravelGraph m_Drive;
        TravelSearch m_WalkSearch;
        TravelSearch m_DriveSearch;
        readonly Dictionary<int, Catchment> m_Cache = new Dictionary<int, Catchment>();
        readonly List<NodeDistance> m_Near = new List<NodeDistance>();

        sealed class Catchment
        {
            public TravelGraph Graph;
            public uint TypeKey;
            public float X, Z;
            public long BudgetMs;
            public Dictionary<int, long> Times;
        }

        public TravelTimeReach(TravelGraph walk = null, TravelGraph drive = null) => SetNetworks(walk, drive);

        public TravelGraph Walk => m_Walk;
        public TravelGraph Drive => m_Drive;

        /// <summary>Bumped whenever the networks change: views compare it with the one they drew.</summary>
        public int Revision { get; private set; }

        /// <summary>Catchments worked out and kept.</summary>
        public int CachedCount => m_Cache.Count;

        /// <summary>
        /// The budget for a range: the time to cover it along the streets
        /// (<see cref="TravelSearch.WalkDetour"/>) at walking speed or at
        /// <see cref="DriveReferenceSpeed"/>.
        /// </summary>
        public static int BudgetSecondsFor(int rangeMetres, ServiceTravel mode)
        {
            double speed = mode == ServiceTravel.Walk ? TravelSearch.WalkSpeed : DriveReferenceSpeed;
            return (int)Math.Max(1, Math.Round(Math.Max(1, rangeMetres) * (double)TravelSearch.WalkDetour / speed));
        }

        /// <summary>New networks (the roads changed): every catchment is worked out again.</summary>
        public void SetNetworks(TravelGraph walk, TravelGraph drive)
        {
            m_Walk = walk;
            m_Drive = drive;
            m_WalkSearch = Usable(walk) ? new TravelSearch(walk) : null;
            m_DriveSearch = Usable(drive) ? new TravelSearch(drive) : null;
            m_Cache.Clear();
            Revision++;
        }

        static bool Usable(TravelGraph g) => g != null && g.EdgeCount > 0;

        /// <summary>Drops the kept catchments (monthly, so removed buildings' go); the answers stay the same.</summary>
        public void Forget() => m_Cache.Clear();

        TravelSearch SearchFor(ServiceType type) => type.TravelMode == ServiceTravel.Walk ? m_WalkSearch : m_DriveSearch;

        static long Ms(double seconds) => (long)Math.Round(seconds * 1000.0);

        static long WalkMs(double metres) => Ms(metres * Access.SecondsPerMetre);

        public bool TryReach(ServiceType type, in ServicePoint building, float x, float z, out int strengthBp, out long order)
        {
            TravelSearch search = SearchFor(type);
            if (search == null)
            {
                return StraightLineReach.Instance.TryReach(type, building, x, z, out strengthBp, out order);
            }

            long budget = type.TravelBudgetSeconds * 1000L;
            long ms = TimeMs(type, building, search, budget, x, z);
            order = ms;
            if (ms > budget)
            {
                strengthBp = 0;
                return false;
            }

            strengthBp = StrengthBp(ms, budget);
            return true;
        }

        /// <summary>Full to half the budget, fading to half at its end.</summary>
        public static int StrengthBp(long ms, long budgetMs)
        {
            long half = budgetMs / 2;
            if (ms <= half) return EconomyMath.BasisPoints;
            return (int)(EconomyMath.BasisPoints - EconomyMath.MulDiv(EconomyMath.BasisPoints / 2, Math.Min(ms, budgetMs) - half, budgetMs - half));
        }

        /// <summary>
        /// Milliseconds from a building to a place by its type's mode; past the
        /// budget when it is not reached within it. Straight-line walking time
        /// where the mode has no network.
        /// </summary>
        public long TravelMs(ServiceType type, in ServicePoint building, float x, float z)
        {
            TravelSearch search = SearchFor(type);
            double dx = x - (double)building.X, dz = z - (double)building.Z;
            if (search == null) return WalkMs(Math.Sqrt(dx * dx + dz * dz));
            return TimeMs(type, building, search, type.TravelBudgetSeconds * 1000L, x, z);
        }

        long TimeMs(ServiceType type, in ServicePoint building, TravelSearch search, long budget, float x, float z)
        {
            double dx = x - (double)building.X, dz = z - (double)building.Z;
            long best = WalkMs(Math.Sqrt(dx * dx + dz * dz));
            Dictionary<int, long> times = CatchmentOf(building, search, budget).Times;
            if (times.Count == 0) return best;
            search.Graph.Nearest(x, z, Access.RadiusMetres, Access.MaxNodes, m_Near);
            foreach (NodeDistance n in m_Near)
            {
                if (times.TryGetValue(n.Node, out long t)) best = Math.Min(best, t + WalkMs(n.Metres));
            }

            return best;
        }

        Catchment CatchmentOf(in ServicePoint building, TravelSearch search, long budget)
        {
            TravelGraph graph = search.Graph;
            if (m_Cache.TryGetValue(building.Id, out Catchment c) && c.Graph == graph && c.TypeKey == building.TypeKey && c.X == building.X && c.Z == building.Z && c.BudgetMs == budget)
            {
                return c;
            }

            var times = new Dictionary<int, long>();
            if (search.From(building.X, building.Z, Access, budget / 1000f))
            {
                foreach (int node in search.Settled)
                {
                    long ms = Ms(search.SecondsTo(node));
                    if (ms <= budget) times[node] = ms;
                }
            }

            search.Clear();
            c = new Catchment { Graph = graph, TypeKey = building.TypeKey, X = building.X, Z = building.Z, BudgetMs = budget, Times = times };
            m_Cache[building.Id] = c;
            return c;
        }

        /// <summary>The building's walking disc and a disc round every node it reaches, as wide as the walk the budget leaves.</summary>
        public void Area(ServiceType type, in ServicePoint building, List<(float x, float z, float radius)> discs)
        {
            discs.Clear();
            TravelSearch search = SearchFor(type);
            if (search == null)
            {
                discs.Add((building.X, building.Z, type.RangeMetres));
                return;
            }

            long budget = type.TravelBudgetSeconds * 1000L;
            discs.Add((building.X, building.Z, (float)(budget / 1000.0 / Access.SecondsPerMetre)));
            Dictionary<int, long> times = CatchmentOf(building, search, budget).Times;
            var nodes = new List<int>(times.Keys);
            nodes.Sort();
            foreach (int n in nodes)
            {
                float walk = (float)Math.Min(SnapMetres, (budget - times[n]) / 1000.0 / Access.SecondsPerMetre);
                if (walk > 0f) discs.Add((search.Graph.X(n), search.Graph.Z(n), walk));
            }
        }
    }

    /// <summary>
    /// Paints a category's coverage into a number layer for the map mode:
    /// each cell the best, over the open buildings of the category, of how
    /// much of their effect reaches it (reach strength times staffing), 0 to
    /// 100. Every building's reach decides, as in the simulation, so the map
    /// shows what households get (before capacity: a full school's catchment
    /// still shows).
    /// </summary>
    public static class ServiceCoverageLayer
    {
        /// <summary>The number layer's name.</summary>
        public const string LayerName = "service-coverage";

        /// <summary>Clears the layer and paints the category's coverage, 0 to 100 per cell; returns the buildings painted.</summary>
        public static int Paint(NumberLayer layer, ServiceCoverageMap map, string categoryId)
        {
            if (layer == null) throw new ArgumentNullException(nameof(layer));
            layer.Clear();
            if (map == null) return 0;
            var discs = new List<(float x, float z, float radius)>();
            var cells = new HashSet<long>();
            var ordered = new List<long>();
            int painted = 0;
            foreach (ServicePoint p in map.Points)
            {
                ServiceType t = map.Registry.Find(p.TypeKey);
                if (!p.Open || t == null || t.CategoryId != categoryId) continue;
                long staffing = Math.Max(0, Math.Min(EconomyMath.BasisPoints, p.StaffingBp));
                if (staffing == 0) continue;
                painted++;
                if (map.Reach is IServiceReachArea area) area.Area(t, p, discs);
                else
                {
                    discs.Clear();
                    discs.Add((p.X, p.Z, t.RangeMetres));
                }

                cells.Clear();
                ordered.Clear();
                foreach ((float x, float z, float radius) in discs) CellsIn(layer, x, z, radius, cells, ordered);
                ordered.Sort();
                foreach (long key in ordered)
                {
                    int i = (int)(key >> 32), j = (int)(key & 0xffffffffL);
                    if (!map.Reach.TryReach(t, p, layer.CellX(i), layer.CellZ(j), out int strength, out _)) continue;
                    float value = (float)(strength * (double)staffing / EconomyMath.BasisPoints / 100.0);
                    if (value > 0f) layer.Combine(i, j, value, NumberCombine.Max);
                }
            }

            layer.Flush();
            return painted;
        }

        static void CellsIn(NumberLayer layer, float x, float z, float radius, HashSet<long> cells, List<long> ordered)
        {
            float reach = radius + layer.CellSize * 0.71f;
            layer.CellOf(x - reach, z - reach, out int i0, out int j0);
            layer.CellOf(x + reach, z + reach, out int i1, out int j1);
            for (int j = j0; j <= j1; j++)
            {
                for (int i = i0; i <= i1; i++)
                {
                    double dx = layer.CellX(i) - (double)x, dz = layer.CellZ(j) - (double)z;
                    if (dx * dx + dz * dz > (double)reach * reach) continue;
                    long key = ((long)i << 32) | (uint)j;
                    if (cells.Add(key)) ordered.Add(key);
                }
            }
        }

        /// <summary>Share of the households at the sites a category serves, 0 to 10 000 (for the legend's note).</summary>
        public static int ServedShareBp(ServiceCoverageMap map, IReadOnlyList<ServiceSite> sites, string categoryId)
        {
            if (map == null || sites == null || sites.Count == 0) return 0;
            long served = 0, all = 0;
            foreach (ServiceSite s in sites)
            {
                all += s.Households;
                if (map.ServedBy(s.X, s.Z, categoryId) != 0) served += s.Households;
            }

            return all == 0 ? 0 : (int)EconomyMath.MulDiv(EconomyMath.BasisPoints, served, all);
        }
    }
}
