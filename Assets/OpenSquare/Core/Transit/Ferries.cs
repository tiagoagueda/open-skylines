using System;
using System.Collections.Generic;
using OpenSquare.Core.Localization;

namespace OpenSquare.Core.Transit
{
    /// <summary>
    /// A kind of ferry (issue #215): the vessels a ferry line runs, how many
    /// people and cars they carry, how fast they cross, how deep they float
    /// and how high they stand, and what they cost. Figures from European
    /// urban and estuary ferries (Lisbon's Transtejo and Soflusa catamarans,
    /// the Tagus and Sado ro-pax ferries, Hamburg's HADAG, the Helsingør
    /// sound ferries).
    /// </summary>
    public sealed class FerryType
    {
        public string Id;

        /// <summary>English, translated when shown.</summary>
        public string Name;

        /// <summary>The first year it can be built, or 0 for any (the HUD greys the tool before it; see <see cref="Transport.TransportEra"/>).</summary>
        public int FirstYear;

        /// <summary>The group its tool is listed in (issue #610); left out, its kind's.</summary>
        public Transport.TransportGroup Group;

        /// <summary>The model, as &lt;package id&gt;/&lt;asset id&gt;.</summary>
        public string AssetId;

        /// <summary>People a vessel carries, and comfortably (every seat taken).</summary>
        public int Passengers;
        public int Seats;

        /// <summary>Cars on its vehicle deck (a lorry takes about four); 0 for foot passengers only.</summary>
        public int Cars;

        /// <summary>Speed in open water, metres a second.</summary>
        public float CruiseSpeed;

        /// <summary>Seconds lost at each pier slowing down to come alongside and getting away again.</summary>
        public float ManoeuvreSeconds;

        /// <summary>Seconds at each pier with the ramps or gangways down: people (and cars) off and on.</summary>
        public float BerthSeconds;

        /// <summary>Seconds before departure cars must be at the pier to be loaded.</summary>
        public float CarCheckInSeconds;

        /// <summary>How deep it floats, metres; it needs this much water and a margin under the keel.</summary>
        public float DraughtMetres;

        /// <summary>Height above the water of its highest fixed point, metres: what a bridge must clear.</summary>
        public float AirDraughtMetres;

        /// <summary>Length over all, metres (the model's).</summary>
        public float LengthMetres;

        /// <summary>Beam, metres (the model's width); 0 for a quarter of its length.</summary>
        public float BeamMetres;

        /// <summary>The beam, or a quarter of the length when none is given.</summary>
        public float Beam => BeamMetres > 0f ? BeamMetres : LengthMetres * 0.25f;

        /// <summary>A vessel's price, cents.</summary>
        public long PurchaseCents;

        /// <summary>Running cost per kilometre in service (fuel and maintenance), cents.</summary>
        public long CostPerKmCents;

        /// <summary>Running cost per hour in service (the crew with their overheads), cents.</summary>
        public long CostPerHourCents;

        /// <summary>Fixed cost per vessel a year, run or not: the price over its life, the yearly survey and dry-docking, insurance. Cents.</summary>
        public long CostPerYearCents;

        /// <summary>A pier for it (pontoon and gangway, or for cars a linkspan and marshalling lanes), cents, and its upkeep a year.</summary>
        public long PierCents;
        public long PierUpkeepYearCents;

        /// <summary>Staff at each pier (tickets, mooring, marshalling the cars).</summary>
        public int JobsPerPier;

        /// <summary>What a car pays to cross, driver included, cents; 0 when it carries no cars.</summary>
        public long CarFareCents;

        /// <summary>Whether it carries cars.</summary>
        public bool CarriesCars => Cars > 0;
    }

    /// <summary>The ferries of the base game. Package data (issue #79): see <see cref="Types"/>.</summary>
    public static class FerryCatalog
    {
        public const string Passenger = "ferry.passenger";
        public const string RoPax = "ferry.ropax";

        /// <summary>Metres of water a ferry keeps under its keel.</summary>
        public const float KeelMarginMetres = 0.5f;

        /// <summary>The types in play, in catalogue order: package data (issue #79, <see cref="OpenSquare.Core.Transport.TransportContent"/>), the base game's in <c>core.transport/transport/ferries.toml</c>.</summary>
        public static IReadOnlyList<FerryType> Types => OpenSquare.Core.Transport.TransportContent.Current.Ferries.All;

        public static FerryType Type(string id)
        {
            foreach (FerryType t in Types)
            {
                if (t.Id == id)
                {
                    return t;
                }
            }

            return null;
        }
    }

    /// <summary>
    /// A bridge deck over the water (from the shipping lanes' crossings,
    /// issue #214): the line it stands on and the headroom under it, the most
    /// it opens to for a movable bridge.
    /// </summary>
    public struct FerryBridge
    {
        public float AX, AZ, BX, BZ;

        /// <summary>Headroom above the water under it, metres (open, for a movable bridge).</summary>
        public float Clearance;

        public FerryBridge(float ax, float az, float bx, float bz, float clearance)
        {
            AX = ax;
            AZ = az;
            BX = bx;
            BZ = bz;
            Clearance = clearance;
        }

        /// <summary>Headroom kept over a ferry under a bridge, metres (as the shipping lanes keep).</summary>
        public const float AirMarginMetres = 1f;

        /// <summary>Whether a ferry of this type cannot pass under it.</summary>
        public readonly bool Blocks(FerryType type) => Clearance < type.AirDraughtMetres + AirMarginMetres;
    }

    /// <summary>
    /// The way a ferry line takes over the water from pier to pier (issue
    /// #215): a shortest path over water deep enough for its draught (and,
    /// where the caller says how high a bridge is, clear of bridges too low
    /// for it, and never through a bridge deck too low for it, <see cref="FerryBridge"/>),
    /// on a grid of <see cref="CellMetres"/>, then pulled straight
    /// wherever the water lets it. Piers stand at the water's edge: land and
    /// water deep enough both within <see cref="PierReachMetres"/>.
    /// Deterministic: the same piers on the same water give the same route.
    /// </summary>
    public sealed class FerryRoute
    {
        /// <summary>Side of the grid's cells, metres (larger for very long sections, to keep the grid small).</summary>
        public const float CellMetres = 20f;

        /// <summary>Most cells a section's grid may have.</summary>
        public const int MaxCells = 400_000;

        /// <summary>How far from a pier's point the shore and the deep water may be, metres.</summary>
        public const float PierReachMetres = 80f;

        /// <summary>Piers of a line stand at least this far apart, metres.</summary>
        public const float MinPierSpacing = 200f;

        /// <summary>Longest straight distance between two piers, metres.</summary>
        public const float MaxSectionMetres = 25_000f;

        /// <summary>Piers a line may have, both ends included.</summary>
        public const int MaxPiers = 6;

        /// <summary>The way, pier to pier, as points over the water: the piers are among them.</summary>
        public readonly List<(float x, float z)> Points = new List<(float, float)>();

        /// <summary>Where each pier is in <see cref="Points"/>.</summary>
        public readonly List<int> PierPoints = new List<int>();

        /// <summary>Metres from each pier to the next, over the water.</summary>
        public readonly List<float> SectionMetres = new List<float>();

        /// <summary>Why it cannot run (English, marked for translation), or null.</summary>
        public string Problem;

        /// <summary>The pier (or the section from it to the next) the problem is at, or -1.</summary>
        public int ProblemAt = -1;

        public bool Ok => Problem == null;

        public int Piers => PierPoints.Count;

        /// <summary>Metres of the whole way, one direction.</summary>
        public float Metres
        {
            get
            {
                float m = 0f;
                foreach (float s in SectionMetres) m += s;
                return m;
            }
        }

        /// <summary>The route as built: its points and where the piers are among them (the first and the last are piers).</summary>
        public static FerryRoute Of(IReadOnlyList<(float x, float z)> points, IReadOnlyList<bool> pier)
        {
            var r = new FerryRoute();
            float run = 0f;
            for (int i = 0; i < points.Count; i++)
            {
                if (i > 0)
                {
                    run += Distance(points[i - 1], points[i]);
                }

                r.Points.Add(points[i]);
                if (pier[i])
                {
                    if (r.PierPoints.Count > 0)
                    {
                        r.SectionMetres.Add(run);
                    }

                    r.PierPoints.Add(i);
                    run = 0f;
                }
            }

            return r;
        }

        /// <summary>Whether a vessel of this type floats at (x, z): water at least its draught and the keel margin deep, and room under any bridge.</summary>
        public static bool Navigable(FerryType type, float x, float z, Func<float, float, float> depth, Func<float, float, float> headroom)
        {
            if (depth(x, z) < type.DraughtMetres + FerryCatalog.KeelMarginMetres)
            {
                return false;
            }

            return headroom == null || headroom(x, z) >= type.AirDraughtMetres;
        }

        /// <summary>
        /// Plans a line through piers (x, z), in order. <paramref name="depth"/>
        /// is the water's depth at x, z (0 or less on dry land);
        /// <paramref name="headroom"/>, when given, the height free above the
        /// water there (under a bridge; +infinity in the open). Always returns
        /// a route; check <see cref="Problem"/>. <paramref name="bridges"/> are
        /// the bridge decks over the water: the way does not pass under one too
        /// low for the ferry.
        /// </summary>
        public static FerryRoute Plan(FerryType type, IReadOnlyList<(float x, float z)> piers, Func<float, float, float> depth, Func<float, float, float> headroom = null,
            IReadOnlyList<FerryBridge> bridges = null)
        {
            var r = new FerryRoute();
            if (type == null)
            {
                r.Problem = Translations.Mark("Unknown ferry type.");
                return r;
            }

            if (piers.Count < 2)
            {
                r.Problem = Translations.Mark("A ferry line needs at least two piers.");
                return r;
            }

            if (piers.Count > MaxPiers)
            {
                r.Problem = Translations.Mark("A ferry line has at most six piers.");
                return r;
            }

            // Each pier at the water's edge, its berth the nearest water deep enough.
            var berths = new List<(int i, int j, float x, float z)>();
            for (int p = 0; p < piers.Count; p++)
            {
                if (p > 0)
                {
                    float d = Distance(piers[p - 1], piers[p]);
                    if (d < MinPierSpacing)
                    {
                        r.Problem = Translations.T("Piers of a line must be at least {0} apart.", Setup.DisplayUnits.Length(MinPierSpacing));
                        r.ProblemAt = p;
                        return r;
                    }

                    if (d > MaxSectionMetres)
                    {
                        r.Problem = Translations.T("Piers of a line may be at most {0} apart.", Setup.DisplayUnits.Length(MaxSectionMetres));
                        r.ProblemAt = p - 1;
                        return r;
                    }
                }

                for (int q = 0; q < p; q++)
                {
                    if (Distance(piers[q], piers[p]) < MinPierSpacing)
                    {
                        r.Problem = Translations.Mark("A ferry line calls at each pier once.");
                        r.ProblemAt = p;
                        return r;
                    }
                }

                string edge = PierProblem(type, piers[p], depth, headroom);
                if (edge != null)
                {
                    r.Problem = edge;
                    r.ProblemAt = p;
                    return r;
                }
            }

            // Only the bridges too low for this ferry matter.
            var low = new List<FerryBridge>();
            if (bridges != null)
            {
                foreach (FerryBridge b in bridges)
                {
                    if (b.Blocks(type)) low.Add(b);
                }
            }

            r.Points.Add(piers[0]);
            r.PierPoints.Add(0);
            for (int p = 0; p + 1 < piers.Count; p++)
            {
                List<(float x, float z)> way = Section(type, piers[p], piers[p + 1], depth, headroom, low);
                if (way == null)
                {
                    r.Problem = Translations.Mark("No way over water deep enough for this ferry between these piers.");
                    r.ProblemAt = p;
                    r.Points.Clear();
                    r.PierPoints.Clear();
                    r.SectionMetres.Clear();
                    return r;
                }

                float metres = 0f;
                for (int k = 1; k < way.Count; k++)
                {
                    metres += Distance(way[k - 1], way[k]);
                    r.Points.Add(way[k]);
                }

                r.PierPoints.Add(r.Points.Count - 1);
                r.SectionMetres.Add(metres);
            }

            return r;
        }

        /// <summary>Why a pier cannot stand at (x, z) for this ferry (English, marked for translation), or null.</summary>
        public static string PierProblem(FerryType type, (float x, float z) at, Func<float, float, float> depth, Func<float, float, float> headroom)
        {
            bool land = false, deep = false;
            int steps = (int)Math.Ceiling(PierReachMetres / (CellMetres * 0.5f));
            float step = PierReachMetres / steps;
            for (int i = -steps; i <= steps && !(land && deep); i++)
            {
                for (int j = -steps; j <= steps; j++)
                {
                    float dx = i * step, dz = j * step;
                    if (dx * dx + dz * dz > PierReachMetres * PierReachMetres)
                    {
                        continue;
                    }

                    float x = at.x + dx, z = at.z + dz;
                    if (depth(x, z) <= 0f) land = true;
                    else if (Navigable(type, x, z, depth, headroom)) deep = true;
                }
            }

            if (!land)
            {
                return Translations.Mark("A pier must stand at the water's edge, not out in the water.");
            }

            return deep ? null : Translations.Mark("The water by this pier is too shallow for this ferry.");
        }

        // One section: A* over the grid from the berth nearest one pier to the berth nearest the next, then pulled straight.
        static List<(float x, float z)> Section(FerryType type, (float x, float z) from, (float x, float z) to, Func<float, float, float> depth, Func<float, float, float> headroom,
            List<FerryBridge> low)
        {
            // The search looks round the two piers first, then wider (round a headland, up a winding river) before giving up.
            float pad = Math.Max(600f, Distance(from, to) * 0.6f);
            for (int round = 0; round < SearchRounds; round++, pad *= 3f)
            {
                List<(float x, float z)> way = Section(type, from, to, depth, headroom, low, pad);
                if (way != null)
                {
                    return way;
                }
            }

            return null;
        }

        /// <summary>Times the search widens round two piers before there is no way.</summary>
        const int SearchRounds = 3;

        static List<(float x, float z)> Section(FerryType type, (float x, float z) from, (float x, float z) to, Func<float, float, float> depth, Func<float, float, float> headroom,
            List<FerryBridge> low, float pad)
        {
            float minX = Math.Min(from.x, to.x) - pad, minZ = Math.Min(from.z, to.z) - pad;
            float maxX = Math.Max(from.x, to.x) + pad, maxZ = Math.Max(from.z, to.z) + pad;
            float cell = CellMetres;
            int nx, nz;
            while (true)
            {
                nx = (int)Math.Ceiling((maxX - minX) / cell) + 1;
                nz = (int)Math.Ceiling((maxZ - minZ) / cell) + 1;
                if ((long)nx * nz <= MaxCells) break;
                cell *= 2f;
            }

            var grid = new Grid(type, minX, minZ, cell, nx, nz, depth, headroom, low);
            int start = grid.Berth(from), goal = grid.Berth(to);
            if (start < 0 || goal < 0)
            {
                return null;
            }

            List<int> cells = grid.Search(start, goal);
            if (cells == null)
            {
                return null;
            }

            // Pier, the cells, pier; then keep only the turns the water needs.
            var raw = new List<(float x, float z)> { from };
            foreach (int c in cells) raw.Add(grid.Centre(c));
            raw.Add(to);
            var way = new List<(float x, float z)> { from };
            int at = 1;
            way.Add(raw[at]);
            while (at < raw.Count - 2)
            {
                int next = at + 1;
                for (int k = raw.Count - 2; k > at + 1; k--)
                {
                    if (grid.Clear(raw[at], raw[k]))
                    {
                        next = k;
                        break;
                    }
                }

                way.Add(raw[next]);
                at = next;
            }

            way.Add(to);
            return way;
        }

        static float Distance((float x, float z) a, (float x, float z) b)
        {
            float dx = a.x - b.x, dz = a.z - b.z;
            return (float)Math.Sqrt(dx * dx + dz * dz);
        }

        sealed class Grid
        {
            readonly float m_MinX, m_MinZ, m_Cell;
            readonly int m_Nx, m_Nz;
            readonly bool[] m_Water;
            readonly FerryType m_Type;
            readonly Func<float, float, float> m_Depth, m_Headroom;
            readonly List<FerryBridge> m_Low;

            public Grid(FerryType type, float minX, float minZ, float cell, int nx, int nz, Func<float, float, float> depth, Func<float, float, float> headroom, List<FerryBridge> low)
            {
                m_Low = low;
                m_Type = type;
                m_MinX = minX;
                m_MinZ = minZ;
                m_Cell = cell;
                m_Nx = nx;
                m_Nz = nz;
                m_Depth = depth;
                m_Headroom = headroom;
                m_Water = new bool[nx * nz];
                for (int j = 0; j < nz; j++)
                {
                    for (int i = 0; i < nx; i++)
                    {
                        m_Water[j * nx + i] = Navigable(type, minX + i * cell, minZ + j * cell, depth, headroom);
                    }
                }

                // A bridge too low closes the cells under its deck, wide enough that no diagonal step slips between them.
                foreach (FerryBridge b in low)
                {
                    int i0 = Math.Max(0, (int)Math.Floor((Math.Min(b.AX, b.BX) - minX) / cell) - 1), i1 = Math.Min(nx - 1, (int)Math.Ceiling((Math.Max(b.AX, b.BX) - minX) / cell) + 1);
                    int j0 = Math.Max(0, (int)Math.Floor((Math.Min(b.AZ, b.BZ) - minZ) / cell) - 1), j1 = Math.Min(nz - 1, (int)Math.Ceiling((Math.Max(b.AZ, b.BZ) - minZ) / cell) + 1);
                    for (int j = j0; j <= j1; j++)
                    {
                        for (int i = i0; i <= i1; i++)
                        {
                            if (DistanceToSegment(minX + i * cell, minZ + j * cell, b) <= cell * 0.75f)
                            {
                                m_Water[j * nx + i] = false;
                            }
                        }
                    }
                }
            }

            static float DistanceToSegment(float px, float pz, in FerryBridge b)
            {
                float dx = b.BX - b.AX, dz = b.BZ - b.AZ;
                float len = dx * dx + dz * dz;
                float t = len <= 1e-6f ? 0f : Math.Max(0f, Math.Min(1f, ((px - b.AX) * dx + (pz - b.AZ) * dz) / len));
                float ex = b.AX + dx * t - px, ez = b.AZ + dz * t - pz;
                return (float)Math.Sqrt(ex * ex + ez * ez);
            }

            // Whether segments p-q and a-b cross.
            static bool Crosses((float x, float z) p, (float x, float z) q, in FerryBridge b)
            {
                float d1 = Side(b.AX, b.AZ, b.BX, b.BZ, p.x, p.z), d2 = Side(b.AX, b.AZ, b.BX, b.BZ, q.x, q.z);
                float d3 = Side(p.x, p.z, q.x, q.z, b.AX, b.AZ), d4 = Side(p.x, p.z, q.x, q.z, b.BX, b.BZ);
                return ((d1 > 0f && d2 < 0f) || (d1 < 0f && d2 > 0f)) && ((d3 > 0f && d4 < 0f) || (d3 < 0f && d4 > 0f));
            }

            static float Side(float ax, float az, float bx, float bz, float px, float pz) => (bx - ax) * (pz - az) - (bz - az) * (px - ax);

            public (float x, float z) Centre(int c) => (m_MinX + (c % m_Nx) * m_Cell, m_MinZ + (c / m_Nx) * m_Cell);

            // The navigable cell nearest a pier within its reach (the lowest index among equals), or -1.
            public int Berth((float x, float z) p)
            {
                int ci = (int)Math.Round((p.x - m_MinX) / m_Cell), cj = (int)Math.Round((p.z - m_MinZ) / m_Cell);
                int r = (int)Math.Ceiling(PierReachMetres / m_Cell) + 1;
                int best = -1;
                float bestD = float.PositiveInfinity;
                for (int j = Math.Max(0, cj - r); j <= Math.Min(m_Nz - 1, cj + r); j++)
                {
                    for (int i = Math.Max(0, ci - r); i <= Math.Min(m_Nx - 1, ci + r); i++)
                    {
                        int c = j * m_Nx + i;
                        if (!m_Water[c]) continue;
                        (float x, float z) at = Centre(c);
                        float d = Distance(at, p);
                        if (d <= PierReachMetres + m_Cell && d < bestD)
                        {
                            bestD = d;
                            best = c;
                        }
                    }
                }

                return best;
            }

            // A* with eight neighbours (no cutting a corner of land); ties broken by cell index, so the path is always the same.
            public List<int> Search(int start, int goal)
            {
                int n = m_Nx * m_Nz;
                var g = new float[n];
                var from = new int[n];
                var closed = new bool[n];
                for (int k = 0; k < n; k++)
                {
                    g[k] = float.PositiveInfinity;
                    from[k] = -1;
                }

                var open = new SortedSet<(float f, int c)>();
                g[start] = 0f;
                open.Add((H(start, goal), start));
                const float diagonal = 1.41421356f;
                while (open.Count > 0)
                {
                    (float f, int c) top = open.Min;
                    open.Remove(top);
                    int c = top.c;
                    if (closed[c]) continue;
                    if (c == goal) break;
                    closed[c] = true;
                    int ci = c % m_Nx, cj = c / m_Nx;
                    for (int dj = -1; dj <= 1; dj++)
                    {
                        for (int di = -1; di <= 1; di++)
                        {
                            if (di == 0 && dj == 0) continue;
                            int i = ci + di, j = cj + dj;
                            if (i < 0 || j < 0 || i >= m_Nx || j >= m_Nz) continue;
                            int nb = j * m_Nx + i;
                            if (!m_Water[nb] || closed[nb]) continue;
                            if (di != 0 && dj != 0 && (!m_Water[cj * m_Nx + i] || !m_Water[j * m_Nx + ci])) continue;
                            float cost = g[c] + (di != 0 && dj != 0 ? diagonal : 1f) * m_Cell;
                            if (cost < g[nb])
                            {
                                if (!float.IsPositiveInfinity(g[nb])) open.Remove((g[nb] + H(nb, goal), nb));
                                g[nb] = cost;
                                from[nb] = c;
                                open.Add((cost + H(nb, goal), nb));
                            }
                        }
                    }
                }

                if (float.IsPositiveInfinity(g[goal]))
                {
                    return null;
                }

                var path = new List<int>();
                for (int c = goal; c >= 0; c = from[c])
                {
                    path.Add(c);
                    if (c == start) break;
                }

                path.Reverse();
                return path;
            }

            // Octile distance to the goal, metres.
            float H(int c, int goal)
            {
                int dx = Math.Abs(c % m_Nx - goal % m_Nx), dz = Math.Abs(c / m_Nx - goal / m_Nx);
                int lo = Math.Min(dx, dz), hi = Math.Max(dx, dz);
                return (hi - lo + lo * 1.41421356f) * m_Cell;
            }

            // Whether the straight way from a to b stays over water deep enough (sampled every quarter cell).
            public bool Clear((float x, float z) a, (float x, float z) b)
            {
                foreach (FerryBridge low in m_Low)
                {
                    if (Crosses(a, b, low))
                    {
                        return false;
                    }
                }

                float d = Distance(a, b);
                int steps = Math.Max(1, (int)Math.Ceiling(d / (m_Cell * 0.25f)));
                for (int s = 0; s <= steps; s++)
                {
                    float t = s / (float)steps;
                    if (!Navigable(m_Type, a.x + (b.x - a.x) * t, a.z + (b.z - a.z) * t, m_Depth, m_Headroom))
                    {
                        return false;
                    }
                }

                return true;
            }
        }
    }

    /// <summary>
    /// A car crossing a ferry line offers (issue #215): drive to one pier,
    /// wait and be loaded, cross, drive on from another.
    /// </summary>
    public struct FerryCarCrossing
    {
        /// <summary>The ferry line's number.</summary>
        public int Line;

        public float FromX, FromZ, ToX, ToZ;

        /// <summary>Seconds from leaving the first pier to driving off at the other (the berth at the far end included).</summary>
        public float CrossingSeconds;

        /// <summary>Seconds between departures now; 0 when the line does not run.</summary>
        public int HeadwaySeconds;

        /// <summary>Seconds before departure cars must be there.</summary>
        public float CheckInSeconds;

        public long FareCents;

        /// <summary>The port berths (issue #213, <c>PortBerth.Key</c>) the two piers are at; 0 for a pier of the line's own.</summary>
        public long FromBerth, ToBerth;

        /// <summary>Seconds from arriving at the pier to driving off at the other: check-in, half the headway, the crossing.</summary>
        public float Seconds => CheckInSeconds + HeadwaySeconds * 0.5f + CrossingSeconds;
    }

    /// <summary>The best way by car with a ferry crossing: which crossing, the whole trip's seconds and what it costs.</summary>
    public struct FerryCarQuote
    {
        public bool Ok;

        /// <summary>Index into the crossings given.</summary>
        public int Crossing;

        public int Line;

        /// <summary>Door to door: the drive to the pier, the crossing, the drive on.</summary>
        public float Seconds;

        public long FareCents;

        /// <summary>Seconds with the fare at the value of time.</summary>
        public float GeneralisedSeconds;

        /// <summary>The port berths the crossing leaves from and arrives at (0: the line's own piers).</summary>
        public long FromBerth, ToBerth;
    }

    /// <summary>
    /// Ferry lines in service (issue #215): the line as passengers see it, the
    /// fleet its timetable needs, what it costs, the car crossings it offers
    /// and where its vessels are. Everything follows from the line as built,
    /// its timetable and the clock.
    /// </summary>
    public static class FerryService
    {
        /// <summary>Days of each kind in a year: weekdays (less public holidays), Saturdays, Sundays and holidays.</summary>
        public const int WeekdaysPerYear = 251, SaturdaysPerYear = 52, SundaysPerYear = 62;

        /// <summary>Seconds from a pier to the next over <paramref name="metres"/> of water: the run at cruise speed, coming alongside and getting away, and the berth at the next pier.</summary>
        public static float SectionSeconds(FerryType type, float metres) =>
            type == null || type.CruiseSpeed <= 0f ? 0f : metres / type.CruiseSpeed + type.ManoeuvreSeconds + type.BerthSeconds;

        /// <summary>The line's definition in the transit model: two-way through its piers, mode <see cref="TransitMode.Ferry"/>.</summary>
        public static TransitLine Definition(int lineId, FerryType type, IReadOnlyList<long> pierKeys, Timetable timetable)
        {
            var def = new TransitLine { Id = lineId, Mode = TransitMode.Ferry, Shape = LineShape.TwoWay, VehicleType = type?.Id };
            def.Outbound.AddRange(pierKeys);
            if (timetable != null)
            {
                def.Timetable = timetable;
            }

            return def;
        }

        /// <summary>Seconds and metres of each leg of a two-way round: out pier to pier, then back.</summary>
        public static void Legs(FerryType type, IReadOnlyList<float> sectionMetres, List<float> seconds, List<float> metres)
        {
            seconds.Clear();
            metres.Clear();
            int n = sectionMetres.Count;
            for (int i = 0; i < n; i++) metres.Add(sectionMetres[i]);
            for (int i = n - 1; i >= 0; i--) metres.Add(sectionMetres[i]);
            foreach (float m in metres) seconds.Add(SectionSeconds(type, m));
        }

        /// <summary>The line in the journey planner's network (<see cref="IPeopleMover"/>): there and back through its piers.</summary>
        public static TransitGraph.Line GraphLine(int lineId, FerryType type, IReadOnlyList<long> pierKeys, IReadOnlyList<float> sectionMetres, int headwaySeconds)
        {
            TransitLine def = Definition(lineId, type, pierKeys, null);
            var seconds = new List<float>();
            var metres = new List<float>();
            Legs(type, sectionMetres, seconds, metres);
            return TransitGraph.Line.Of(def, seconds, metres, headwaySeconds);
        }

        /// <summary>The round as the transit model plans it: running both ways, the berths, the rest at each end (at least ten minutes for a ferry).</summary>
        public static ServicePlan Plan(FerryType type, IReadOnlyList<float> sectionMetres)
        {
            var seconds = new List<float>();
            var metres = new List<float>();
            Legs(type, sectionMetres, seconds, metres);
            float total = 0f;
            foreach (float s in seconds) total += s;
            return new ServicePlan(TransitMode.Ferry, total, 2);
        }

        /// <summary>Vessels the line needs to keep its timetable at its busiest (none when it never runs).</summary>
        public static int Vessels(FerryType type, IReadOnlyList<float> sectionMetres, Timetable timetable)
        {
            int peak = timetable?.PeakHeadwaySeconds ?? 0;
            return peak <= 0 ? 0 : Math.Max(1, Plan(type, sectionMetres).VehiclesFor(peak));
        }

        /// <summary>Most people the line carries an hour each way at a headway.</summary>
        public static int PassengersPerHour(FerryType type, int headwaySeconds) =>
            type == null || headwaySeconds <= 0 ? 0 : type.Passengers * 3600 / headwaySeconds;

        /// <summary>Most cars the line carries an hour, both ways together, at a headway.</summary>
        public static int CarsPerHour(FerryType type, int headwaySeconds) =>
            type == null || headwaySeconds <= 0 ? 0 : 2 * type.Cars * 3600 / headwaySeconds;

        /// <summary>
        /// A timetable a new line starts with. Passenger ferries: from 6 to
        /// midnight, every 15 minutes in the weekday peaks (7-10, 17-20), 30
        /// otherwise, every 30 to 60 at weekends. Car ferries: from 6 to 23,
        /// every 30 minutes in the peaks, hourly otherwise.
        /// </summary>
        public static Timetable DefaultTimetable(FerryType type)
        {
            bool cars = type != null && type.CarriesCars;
            int peak = (cars ? 30 : 15) * 60, off = (cars ? 60 : 30) * 60, weekend = (cars ? 60 : 30) * 60;
            int end = (cars ? 23 : 24) * 60;
            var t = new Timetable();
            t.SetPeriods(ServiceDay.Weekday, new[]
            {
                new ServicePeriod(6 * 60, 7 * 60, off),
                new ServicePeriod(7 * 60, 10 * 60, peak),
                new ServicePeriod(10 * 60, 17 * 60, off),
                new ServicePeriod(17 * 60, 20 * 60, peak),
                new ServicePeriod(20 * 60, end, off),
            });
            t.SetPeriods(ServiceDay.Saturday, new[] { new ServicePeriod(7 * 60, end, weekend) });
            t.SetPeriods(ServiceDay.Sunday, new[] { new ServicePeriod(7 * 60, end, cars ? weekend : 60 * 60) });
            return t;
        }

        /// <summary>What it costs to build: the piers, cents (the vessels are paid for over their lives, in the running costs).</summary>
        public static long BuildCents(FerryType type, int piers) => type == null ? 0 : type.PierCents * Math.Max(0, piers);

        /// <summary>
        /// What the line costs to run a year, cents: every vessel's fixed costs,
        /// the piers' upkeep, and each round of the timetable (kilometres and
        /// crew hours of a whole round, rests included) over a year of days.
        /// </summary>
        public static long YearCents(FerryType type, IReadOnlyList<float> sectionMetres, Timetable timetable)
        {
            if (type == null)
            {
                return 0;
            }

            int piers = sectionMetres.Count + 1;
            long fixedCents = type.PierUpkeepYearCents * piers + (long)Vessels(type, sectionMetres, timetable) * type.CostPerYearCents;
            if (timetable == null)
            {
                return fixedCents;
            }

            ServicePlan plan = Plan(type, sectionMetres);
            double roundKm = 0;
            foreach (float m in sectionMetres) roundKm += 2.0 * m / 1000.0;
            double roundCents = roundKm * type.CostPerKmCents + plan.CycleSeconds / 3600.0 * type.CostPerHourCents;
            double rounds = timetable.DepartureMinutes(ServiceDay.Weekday).Count * (double)WeekdaysPerYear
                + timetable.DepartureMinutes(ServiceDay.Saturday).Count * (double)SaturdaysPerYear
                + timetable.DepartureMinutes(ServiceDay.Sunday).Count * (double)SundaysPerYear;
            return fixedCents + (long)Math.Round(rounds * roundCents);
        }

        /// <summary>
        /// The car crossings of a line (none unless its ferries carry cars):
        /// from every pier to every other, both ways, each with the seconds
        /// from pier to pier (sections, the berths between, the one at the end).
        /// <paramref name="berths"/>, when given, the port berth each pier is at (0: none).
        /// </summary>
        public static void CarCrossings(int line, FerryType type, IReadOnlyList<(float x, float z)> piers, IReadOnlyList<float> sectionMetres, int headwaySeconds, List<FerryCarCrossing> into,
            IReadOnlyList<long> berths = null)
        {
            if (type == null || !type.CarriesCars || piers.Count < 2 || sectionMetres.Count < piers.Count - 1)
            {
                return;
            }

            for (int a = 0; a < piers.Count; a++)
            {
                for (int b = 0; b < piers.Count; b++)
                {
                    if (a == b) continue;
                    float seconds = 0f;
                    int lo = Math.Min(a, b), hi = Math.Max(a, b);
                    for (int s = lo; s < hi; s++) seconds += SectionSeconds(type, sectionMetres[s]);
                    into.Add(new FerryCarCrossing
                    {
                        Line = line,
                        FromX = piers[a].x, FromZ = piers[a].z, ToX = piers[b].x, ToZ = piers[b].z,
                        CrossingSeconds = seconds, HeadwaySeconds = headwaySeconds, CheckInSeconds = type.CarCheckInSeconds, FareCents = type.CarFareCents,
                        FromBerth = berths != null && a < berths.Count ? berths[a] : 0, ToBerth = berths != null && b < berths.Count ? berths[b] : 0,
                    });
                }
            }
        }

        /// <summary>
        /// The best car trip by ferry from (fromX, fromZ) to (toX, toZ):
        /// <paramref name="driveSeconds"/> gives the seconds of a drive
        /// between two points (negative where there is no way by road). The
        /// crossing with the fewest generalised seconds (the fare at
        /// <paramref name="valueOfTimeCentsPerHour"/>), the first among equals;
        /// lines not running now are left out.
        /// </summary>
        public static FerryCarQuote BestCarTrip(IReadOnlyList<FerryCarCrossing> crossings, float fromX, float fromZ, float toX, float toZ,
            Func<float, float, float, float, float> driveSeconds, long valueOfTimeCentsPerHour)
        {
            var best = new FerryCarQuote { Crossing = -1, GeneralisedSeconds = float.PositiveInfinity };
            if (crossings == null || driveSeconds == null)
            {
                return best;
            }

            double centsPerSecond = Math.Max(1, valueOfTimeCentsPerHour) / 3600.0;
            for (int i = 0; i < crossings.Count; i++)
            {
                FerryCarCrossing c = crossings[i];
                if (c.HeadwaySeconds <= 0) continue;
                float there = driveSeconds(fromX, fromZ, c.FromX, c.FromZ);
                if (there < 0f) continue;
                float on = driveSeconds(c.ToX, c.ToZ, toX, toZ);
                if (on < 0f) continue;
                float seconds = there + c.Seconds + on;
                float generalised = seconds + (float)(c.FareCents / centsPerSecond);
                if (generalised < best.GeneralisedSeconds)
                {
                    best = new FerryCarQuote
                    {
                        Ok = true, Crossing = i, Line = c.Line, Seconds = seconds, FareCents = c.FareCents, GeneralisedSeconds = generalised, FromBerth = c.FromBerth, ToBerth = c.ToBerth,
                    };
                }
            }

            return best;
        }

        /// <summary>
        /// Whether a car trip should take the ferry rather than the road:
        /// when there is no way by road (<paramref name="roadSeconds"/> 0 or
        /// less), or the ferry's generalised seconds are fewer than the road's
        /// (<paramref name="roadCents"/>, its tolls and fuel, at the value of time).
        /// </summary>
        public static bool BeatsRoad(in FerryCarQuote ferry, float roadSeconds, long roadCents, long valueOfTimeCentsPerHour)
        {
            if (!ferry.Ok)
            {
                return false;
            }

            if (roadSeconds <= 0f)
            {
                return true;
            }

            double centsPerSecond = Math.Max(1, valueOfTimeCentsPerHour) / 3600.0;
            return ferry.GeneralisedSeconds < roadSeconds + roadCents / centsPerSecond;
        }

        /// <summary>
        /// Where vessel <paramref name="vessel"/> of <paramref name="vessels"/>
        /// is after <paramref name="seconds"/> of service on a route (its
        /// points, pier to pier), spread evenly round the cycle: out through the
        /// piers, a rest at the far end, back, a rest at the first. Its heading
        /// is radians about the vertical, 0 along +Z. False without a route.
        /// </summary>
        public static bool VesselAt(FerryType type, FerryRoute route, int vessel, int vessels, double seconds, out float x, out float z, out float yaw) =>
            VesselAt(type, route, null, vessel, vessels, seconds, out x, out z, out yaw);

        /// <summary>Metres between a berthed vessel's side (or stern) and its pier's berthing face: the fenders' give.</summary>
        public const float BerthGapMetres = 0.5f;

        /// <summary>
        /// Where vessel <paramref name="vessel"/> is, as <see cref="VesselAt(FerryType, FerryRoute, int, int, double, out float, out float, out float)"/>,
        /// berthing at the piers' berthing faces: <paramref name="faces"/>
        /// gives, for each pier in order, the middle of its face as the view
        /// draws the pier (null, or a pier beyond the list: the pier's own
        /// point). Berthed, a vessel lies at its pier's berth
        /// (<see cref="BerthPose"/>); it comes alongside and goes away over
        /// half its manoeuvre time at each end of a crossing, easing from the
        /// way over the water to the berth and back.
        /// </summary>
        public static bool VesselAt(FerryType type, FerryRoute route, IReadOnlyList<(float x, float z)> faces, int vessel, int vessels, double seconds, out float x, out float z, out float yaw)
        {
            x = z = yaw = 0f;
            if (type == null || route == null || route.Piers < 2 || vessels <= 0)
            {
                return false;
            }

            ServicePlan plan = Plan(type, route.SectionMetres);
            double cycle = plan.CycleSeconds;
            if (cycle <= 0)
            {
                return false;
            }

            double t = (seconds + cycle * vessel / vessels) % cycle;
            if (t < 0) t += cycle;
            int sections = route.SectionMetres.Count;
            double layover = plan.LayoverSeconds;

            // Outbound sections, the rest at the far end, return sections, the rest at the first.
            for (int pass = 0; pass < 2; pass++)
            {
                for (int k = 0; k < sections; k++)
                {
                    int s = pass == 0 ? k : sections - 1 - k;
                    double span = SectionSeconds(type, route.SectionMetres[s]);
                    if (t < span)
                    {
                        // The berth at the next pier comes at the end of the span; the manoeuvres are spread over the run.
                        double moving = span - type.BerthSeconds;
                        double run = moving <= 0 ? 1 : Math.Min(1.0, t / moving);
                        double share = pass == 1 ? 1 - run : run;
                        PointAlong(route, s, (float)share, out x, out z, out yaw);
                        if (pass == 1) yaw += (float)Math.PI;

                        // Leaving the berth and coming alongside: half the manoeuvre time at each end.
                        int leaving = pass == 0 ? s : s + 1, arriving = pass == 0 ? s + 1 : s;
                        double ease = moving <= 0 ? 0 : Math.Min(0.5, 0.5 * type.ManoeuvreSeconds / moving);
                        if (run >= 1 || (ease > 0 && run > 1 - ease))
                        {
                            Ease(type, route, faces, arriving, run >= 1 ? 1 : Smooth((run - (1 - ease)) / ease), ref x, ref z, ref yaw);
                        }
                        else if (ease > 0 && run < ease)
                        {
                            Ease(type, route, faces, leaving, 1 - Smooth(run / ease), ref x, ref z, ref yaw);
                        }

                        return true;
                    }

                    t -= span;
                }

                if (t < layover)
                {
                    BerthPose(type, route, pass == 0 ? route.Piers - 1 : 0, FaceOf(route, faces, pass == 0 ? route.Piers - 1 : 0), out x, out z, out yaw);
                    return true;
                }

                t -= layover;
            }

            BerthPose(type, route, 0, FaceOf(route, faces, 0), out x, out z, out yaw);
            return true;
        }

        /// <summary>
        /// Where a vessel lies berthed at pier <paramref name="pier"/> whose
        /// berthing face has its middle at <paramref name="face"/> and faces the
        /// way out (from the pier's point to the next point of the route, as
        /// the view turns the pier). A car ferry lies stern-to, its stern door
        /// on the linkspan and its bow out; any other alongside the face,
        /// <see cref="BerthGapMetres"/> off it, heading the way it came in
        /// from (the side the route leaves towards), so it turns a quarter to
        /// come alongside.
        /// </summary>
        public static void BerthPose(FerryType type, FerryRoute route, int pier, (float x, float z) face, out float x, out float z, out float yaw)
        {
            int at = route.PierPoints[pier];
            int step = at + 1 < route.Points.Count ? 1 : -1;
            (float x, float z) p = route.Points[at], n = route.Points[at + step];
            float fx = n.x - p.x, fz = n.z - p.z;
            float len = (float)Math.Sqrt(fx * fx + fz * fz);
            if (len < 1e-4f) { fx = 0f; fz = 1f; }
            else { fx /= len; fz /= len; }

            if (type.CarriesCars)
            {
                float out_ = type.LengthMetres * 0.5f + BerthGapMetres;
                x = face.x + fx * out_;
                z = face.z + fz * out_;
                yaw = (float)Math.Atan2(fx, fz);
                return;
            }

            // Alongside: heading along the face, the way the route comes in from beyond its first leg.
            float rx = fz, rz = -fx;
            int beyond = at + 2 * step;
            float lateral = beyond >= 0 && beyond < route.Points.Count ? rx * (route.Points[beyond].x - p.x) + rz * (route.Points[beyond].z - p.z) : 0f;
            float hx = lateral >= 0f ? -rx : rx, hz = lateral >= 0f ? -rz : rz;
            float off = type.Beam * 0.5f + BerthGapMetres;
            x = face.x + fx * off;
            z = face.z + fz * off;
            yaw = (float)Math.Atan2(hx, hz);
        }

        static (float x, float z) FaceOf(FerryRoute route, IReadOnlyList<(float x, float z)> faces, int pier) =>
            faces != null && pier < faces.Count ? faces[pier] : route.Points[route.PierPoints[pier]];

        // Eases a place on the way towards pier's berth: share 0 the way, 1 the berth; the heading by the shorter turn.
        static void Ease(FerryType type, FerryRoute route, IReadOnlyList<(float x, float z)> faces, int pier, double share, ref float x, ref float z, ref float yaw)
        {
            BerthPose(type, route, pier, FaceOf(route, faces, pier), out float bx, out float bz, out float byaw);
            float w = (float)Math.Max(0.0, Math.Min(1.0, share));
            x += (bx - x) * w;
            z += (bz - z) * w;
            double turn = Math.IEEERemainder(byaw - yaw, 2 * Math.PI);
            yaw = (float)(yaw + turn * w);
        }

        static double Smooth(double u)
        {
            u = Math.Max(0.0, Math.Min(1.0, u));
            return u * u * (3 - 2 * u);
        }

        // A point a share of the way along section s (pier s to pier s + 1) of a route, and the heading there.
        static void PointAlong(FerryRoute route, int s, float share, out float x, out float z, out float yaw)
        {
            int a = route.PierPoints[s], b = route.PierPoints[s + 1];
            float total = route.SectionMetres[s], target = Math.Max(0f, Math.Min(1f, share)) * total, run = 0f;
            for (int i = a; i < b; i++)
            {
                (float x, float z) p = route.Points[i], q = route.Points[i + 1];
                float dx = q.x - p.x, dz = q.z - p.z;
                float len = (float)Math.Sqrt(dx * dx + dz * dz);
                if (run + len >= target || i == b - 1)
                {
                    float f = len <= 1e-4f ? 0f : Math.Max(0f, Math.Min(1f, (target - run) / len));
                    x = p.x + dx * f;
                    z = p.z + dz * f;
                    yaw = (float)Math.Atan2(dx, dz);
                    return;
                }

                run += len;
            }

            (x, z) = route.Points[a];
            yaw = 0f;
        }
    }
}
