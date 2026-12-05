using System;
using System.Collections.Generic;

namespace OpenSquare.Core.Setup
{
    /// <summary>
    /// Where a new generated map's road to the outside world runs (issue #637),
    /// and where the grid and water connections stand beside it. The route is
    /// searched on a coarse grid from the dry ground nearest the middle of the
    /// map to the cheapest edge, around water and gently over the hills. It is
    /// worked out from the ground's heights alone, so the same map gets the
    /// same road. Positions are metres from the map's centre (x east, z north).
    /// See docs/MAPS.md "The road to the outside".
    /// </summary>
    public sealed class OutsideRoadPlan
    {
        /// <summary>How far inside the edge the road ends: within the 40 m that make a road end a link to the outside world.</summary>
        public const double EdgeInset = 8.0;

        /// <summary>The longest piece of road, so streets and cables can be added a stretch at a time.</summary>
        public const double MaxPiece = 250.0;

        /// <summary>Ground at least this far above the sea counts as dry.</summary>
        public const double DryHeight = 1.5;

        /// <summary>
        /// Where the transformer and the water connection stand from a corner
        /// of the road: this far along it and to a side, under the 20 m within
        /// which a facility joins the cables and mains under the roads at that
        /// junction, and clear of a street drawn straight on or square to it.
        /// </summary>
        public const double JunctionAlong = 11.0, JunctionSide = 13.0;

        /// <summary>How far to the side the grid connection stands: beyond the junction, with a 15 kV line to the transformer.</summary>
        public const double GridSide = 42.0;

        /// <summary>
        /// The longest crossing of water a bridge is planned for, metres: within
        /// what a cable-stayed span carries (<c>BridgeRules.MaxSpan</c>). A
        /// longer crossing would be a ferry, which the plan does not make.
        /// </summary>
        public const double MaxBridge = 500.0;

        // A metre over water costs this many metres of dry road in the search.
        const double WetCost = 25.0;

        // Water gaps shorter than this between two crossings join into one bridge.
        const double JoinGap = 40.0;

        const double MinStep = 100.0;
        const int MaxCells = 256;
        const double GentleSlope = 0.06;

        /// <summary>The road's corners, from the town's end to the map's edge; each pair is one straight piece.</summary>
        public readonly List<(double X, double Z)> Points = new List<(double X, double Z)>();

        /// <summary>
        /// Parallel to <see cref="Points"/>: true where the piece that ends at
        /// that point crosses water on a bridge (first entry always false). Only
        /// a map with no dry route out has any (<see cref="IsBridged"/>).
        /// </summary>
        public readonly List<bool> Bridged = new List<bool>();

        /// <summary>Whether the piece that ends at <c>Points[i]</c> is a bridge over water.</summary>
        public bool IsBridged(int i) => i > 0 && i < Bridged.Count && Bridged[i];

        /// <summary>Where the grid connection stands, or null when no dry spot was found by the road.</summary>
        public (double X, double Z)? PowerAt { get; private set; }

        /// <summary>Where the transformer that feeds the streets' cables stands, at a junction of the road; set with <see cref="PowerAt"/>.</summary>
        public (double X, double Z)? TransformerAt { get; private set; }

        /// <summary>Where the water connection stands, at a junction of the road, or null when no dry spot was found.</summary>
        public (double X, double Z)? WaterAt { get; private set; }

        /// <summary>
        /// The plan for a map of this size, or null when no route leads from
        /// near the middle to an edge: dry, or from an island of at least
        /// <see cref="MinIslandArea"/> over water no wider than <see cref="MaxBridge"/>. <paramref name="aboveSea"/> gives the
        /// ground's height over the sea at a position.
        /// </summary>
        public static OutsideRoadPlan Find(double width, double length, Func<double, double, double> aboveSea)
        {
            double spanX = width - 2.0 * EdgeInset, spanZ = length - 2.0 * EdgeInset;
            double step = Math.Max(MinStep, Math.Max(spanX, spanZ) / MaxCells);
            int nx = (int)(spanX / step) + 1, nz = (int)(spanZ / step) + 1;
            if (nx < 3 || nz < 3) return null;
            var grid = new Grid(nx, nz, spanX / (nx - 1), spanZ / (nz - 1), -spanX * 0.5, -spanZ * 0.5, aboveSea);

            // Starts, nearest the middle first, no farther out than a third of the shorter side.
            double reach = Math.Max(Math.Min(width, length) / 3.0, step * 2.0);
            var starts = new List<(double d, int node)>();
            for (int node = 0; node < nx * nz; node++)
            {
                (double x, double z) = grid.At(node);
                double d = x * x + z * z;
                if (d <= reach * reach && !grid.IsEdge(node)) starts.Add((d, node));
            }

            starts.Sort((a, b) => a.d != b.d ? a.d.CompareTo(b.d) : a.node.CompareTo(b.node));
            var dead = new bool[nx * nz];
            double cellArea = spanX / (nx - 1) * (spanZ / (nz - 1));
            foreach ((double _, int start) in starts)
            {
                if (dead[start] || grid.Height(start) < DryHeight) continue;
                int deadBefore = Count(dead);
                List<int> route = grid.RouteToEdge(start, dead);
                if (route == null)
                {
                    // An island: everything it reaches is marked dead. An islet is passed over for land farther
                    // out; an island the town can stand on is its land, and the road bridges out from it.
                    if ((Count(dead) - deadBefore) * cellArea < MinIslandArea) continue;
                    return FindBridged(width, length, aboveSea, grid, new List<(double d, int node)> { (0.0, start) }, step);
                }

                var corners = new List<(double X, double Z)>(route.Count);
                foreach (int node in route) corners.Add(grid.At(node));
                var plan = new OutsideRoadPlan();
                plan.AppendDry(corners, step, aboveSea);
                plan.PlaceConnections(width, length, aboveSea);
                return plan;
            }

            return FindBridged(width, length, aboveSea, grid, starts, step);
        }

        /// <summary>Square metres an island needs for the town to stand on it, and the road to bridge out from it; a smaller islet is passed over.</summary>
        public const double MinIslandArea = 1_000_000.0;

        static int Count(bool[] flags)
        {
            int n = 0;
            foreach (bool f in flags) if (f) n++;
            return n;
        }

        // An island: no dry route leads out. The cheapest route that may cross
        // water, a metre of it costing WetCost of dry road, from the first dry
        // start; each wet stretch becomes one bridge piece from the last dry
        // ground to the next. Null when a crossing would pass MaxBridge.
        static OutsideRoadPlan FindBridged(double width, double length, Func<double, double, double> aboveSea, Grid grid,
            List<(double d, int node)> starts, double step)
        {
            foreach ((double _, int start) in starts)
            {
                if (grid.Height(start) < DryHeight) continue;
                List<int> route = grid.RouteToEdge(start, new bool[grid.Count], true);
                if (route == null) continue;
                var corners = new List<(double X, double Z)>(route.Count);
                foreach (int node in route) corners.Add(grid.At(node));
                OutsideRoadPlan plan = BuildBridged(corners, step, aboveSea);
                if (plan == null) continue;
                plan.PlaceConnections(width, length, aboveSea);
                return plan;
            }

            return null;
        }

        // Splits a route that crosses water into dry roads and bridges.
        static OutsideRoadPlan BuildBridged(List<(double X, double Z)> corners, double step, Func<double, double, double> aboveSea)
        {
            const double Every = 6.0;
            var samples = new List<(double X, double Z)>();
            var edgeOf = new List<int>(); // the corner each sample follows
            for (int i = 1; i < corners.Count; i++)
            {
                (double X, double Z) a = corners[i - 1], b = corners[i];
                int n = Math.Max(1, (int)Math.Ceiling(Distance(a, b) / Every));
                for (int k = 0; k < n; k++)
                {
                    double t = k / (double)n;
                    samples.Add((a.X + (b.X - a.X) * t, a.Z + (b.Z - a.Z) * t));
                    edgeOf.Add(i - 1);
                }
            }

            samples.Add(corners[corners.Count - 1]);
            edgeOf.Add(corners.Count - 1);

            // Wet runs, close ones joined: (first wet sample, last wet sample).
            var runs = new List<(int From, int To)>();
            for (int k = 0; k < samples.Count; k++)
            {
                if (aboveSea(samples[k].X, samples[k].Z) >= DryHeight) continue;
                if (runs.Count > 0 && Distance(samples[runs[runs.Count - 1].To], samples[k]) < JoinGap)
                {
                    runs[runs.Count - 1] = (runs[runs.Count - 1].From, k);
                }
                else
                {
                    runs.Add((k, k));
                }
            }

            if (runs.Count == 0 || runs[0].From == 0 || runs[runs.Count - 1].To >= samples.Count - 1) return null;
            var plan = new OutsideRoadPlan();
            int at = 0; // the sample the next dry stretch starts from
            foreach ((int from, int to) in runs)
            {
                int entry = from - 1, exit = to + 1;
                if (Distance(samples[entry], samples[exit]) > MaxBridge) return null;
                plan.AppendDry(DrySection(corners, samples, edgeOf, at, entry), step, aboveSea);
                plan.Points.Add(samples[exit]);
                plan.Bridged.Add(true);
                at = exit;
            }

            plan.AppendDry(DrySection(corners, samples, edgeOf, at, samples.Count - 1), step, aboveSea);
            return plan;
        }

        // The route's corners between two samples, the samples as the ends.
        static List<(double X, double Z)> DrySection(List<(double X, double Z)> corners, List<(double X, double Z)> samples,
            List<int> edgeOf, int from, int to)
        {
            var section = new List<(double X, double Z)> { samples[from] };
            for (int c = edgeOf[from] + 1; c <= edgeOf[to] && c < corners.Count; c++)
            {
                if (c > edgeOf[from] && Distance(section[section.Count - 1], corners[c]) > 1.0 && Distance(samples[to], corners[c]) > 1.0)
                {
                    section.Add(corners[c]);
                }
            }

            if (Distance(section[section.Count - 1], samples[to]) > 0.01) section.Add(samples[to]);
            return section;
        }

        // Adds a dry stretch of road: straightened where the straight line stays
        // dry, cut into pieces of at most MaxPiece. Its first corner is where
        // the road so far ends (or starts the road).
        void AppendDry(List<(double X, double Z)> corners, double step, Func<double, double, double> aboveSea)
        {
            if (Points.Count == 0)
            {
                Points.Add(corners[0]);
                Bridged.Add(false);
            }

            if (corners.Count < 2) return;
            var kept = new bool[corners.Count];
            kept[0] = kept[corners.Count - 1] = true;
            Simplify(corners, kept, 0, corners.Count - 1, step * 0.8, aboveSea);
            for (int i = 1; i < corners.Count; i++)
            {
                if (!kept[i]) continue;
                (double X, double Z) a = Points[Points.Count - 1], b = corners[i];
                int pieces = Math.Max(1, (int)Math.Ceiling(Distance(a, b) / MaxPiece));
                for (int k = 1; k <= pieces; k++)
                {
                    double t = k / (double)pieces;
                    Points.Add(k == pieces ? b : (a.X + (b.X - a.X) * t, a.Z + (b.Z - a.Z) * t));
                    Bridged.Add(false);
                }
            }
        }

        /// <summary>What a patch of the starter area is planned for.</summary>
        public enum StarterUse : byte
        {
            Homes,
            Shops,
            LightIndustry,
        }

        /// <summary>One use's land in the starter area: circles of one radius.</summary>
        public sealed class StarterPatch
        {
            public StarterUse Use;
            public double Radius;
            public readonly List<(double X, double Z)> Centres = new List<(double X, double Z)>();
        }

        // Use, side of the road (+1 to the left going out, -1 to the right), distance
        // from the road, radius and the distances along it, all in metres.
        static readonly (StarterUse Use, int Side, double Off, double Radius, double[] Along)[] s_Starter =
        {
            (StarterUse.Homes, 1, 130.0, 100.0, new[] { 100.0, 200.0, 300.0 }),
            (StarterUse.Shops, -1, 90.0, 70.0, new[] { 100.0, 180.0 }),
            (StarterUse.LightIndustry, -1, 110.0, 80.0, new[] { 420.0, 520.0 }),
        };

        /// <summary>
        /// The quick start's planned starter area (issue #636), by the road's
        /// town end: homes on one side, shops near the end on the other and
        /// light industry farther out. Only the land-use plan: the player lays
        /// the streets and zones. A circle whose centre is wet or off the map
        /// is left out; a use with none left moves farther out along the road,
        /// then to its other side, and is left out only if that fails too.
        /// </summary>
        public List<StarterPatch> StarterArea(double width, double length, Func<double, double, double> aboveSea)
        {
            var patches = new List<StarterPatch>();
            foreach ((StarterUse use, int side, double off, double radius, double[] distances) in s_Starter)
            {
                var patch = new StarterPatch { Use = use, Radius = radius };
                // Its usual place first; where that is all wet or off the map, farther out, then across the road.
                for (int attempt = 0; attempt < 2 * StarterShifts && patch.Centres.Count == 0; attempt++)
                {
                    int at = attempt < StarterShifts ? side : -side;
                    double shift = attempt % StarterShifts * StarterShift;
                    foreach (double distance in distances)
                    {
                        ((double X, double Z) on, double ux, double uz) = Along(distance + shift);
                        var centre = (X: on.X - uz * off * at, Z: on.Z + ux * off * at);
                        if (Math.Abs(centre.X) < width * 0.5 && Math.Abs(centre.Z) < length * 0.5 && aboveSea(centre.X, centre.Z) >= DryHeight
                            && !Overlaps(patches, centre, radius))
                        {
                            patch.Centres.Add(centre);
                        }
                    }
                }

                if (patch.Centres.Count > 0) patches.Add(patch);
            }

            return patches;
        }

        const int StarterShifts = 4;
        const double StarterShift = 200.0;

        // Whether a circle's centre falls well inside another use's circles.
        static bool Overlaps(List<StarterPatch> patches, (double X, double Z) centre, double radius)
        {
            foreach (StarterPatch other in patches)
            {
                foreach ((double X, double Z) c in other.Centres)
                {
                    if (Distance(c, centre) < Math.Max(radius, other.Radius)) return true;
                }
            }

            return false;
        }

        // The point this far along the road from its town end (its far end when
        // the road is shorter), and the way the road runs there.
        ((double X, double Z) At, double Ux, double Uz) Along(double distance)
        {
            for (int i = 1; ; i++)
            {
                (double X, double Z) a = Points[i - 1], b = Points[i];
                double piece = Distance(a, b);
                if (distance <= piece || i == Points.Count - 1)
                {
                    double ux = (b.X - a.X) / piece, uz = (b.Z - a.Z) / piece;
                    double along = Math.Min(distance, piece);
                    return ((a.X + ux * along, a.Z + uz * along), ux, uz);
                }

                distance -= piece;
            }
        }

        /// <summary>Whether the straight line between two positions stays on dry ground.</summary>
        public static bool IsDry((double X, double Z) a, (double X, double Z) b, Func<double, double, double> aboveSea, double every = 16.0)
        {
            int samples = Math.Max(1, (int)Math.Ceiling(Distance(a, b) / every));
            for (int k = 0; k <= samples; k++)
            {
                double t = k / (double)samples;
                if (aboveSea(a.X + (b.X - a.X) * t, a.Z + (b.Z - a.Z) * t) < DryHeight) return false;
            }

            return true;
        }

        static double Distance((double X, double Z) a, (double X, double Z) b) =>
            Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Z - a.Z) * (b.Z - a.Z));

        // Douglas-Peucker that never takes a straight line through water.
        static void Simplify(List<(double X, double Z)> route, bool[] kept, int from, int to, double tolerance, Func<double, double, double> aboveSea)
        {
            if (to - from < 2) return;
            (double X, double Z) a = route[from], b = route[to];
            double length = Distance(a, b);
            int worst = (from + to) / 2;
            double most = 0.0;
            for (int i = from + 1; i < to; i++)
            {
                double off = length < 1e-6 ? Distance(a, route[i])
                    : Math.Abs((b.X - a.X) * (a.Z - route[i].Z) - (a.X - route[i].X) * (b.Z - a.Z)) / length;
                if (off > most + 1e-9)
                {
                    most = off;
                    worst = i;
                }
            }

            if (most <= tolerance && IsDry(a, b, aboveSea)) return;
            kept[worst] = true;
            Simplify(route, kept, from, worst, tolerance, aboveSea);
            Simplify(route, kept, worst, to, tolerance, aboveSea);
        }

        // The connections at the road's town end, power on one side and water on
        // the other; where the ground there is wet, at the next corners along.
        // Corners are junctions of the built road.
        void PlaceConnections(double width, double length, Func<double, double, double> aboveSea)
        {
            bool Dry((double X, double Z) spot) =>
                Math.Abs(spot.X) < width * 0.5 - 20.0 && Math.Abs(spot.Z) < length * 0.5 - 20.0 &&
                aboveSea(spot.X, spot.Z) >= DryHeight && aboveSea(spot.X - 8.0, spot.Z - 8.0) >= DryHeight &&
                aboveSea(spot.X + 8.0, spot.Z + 8.0) >= DryHeight && ClearOfRoad(spot);

            for (int i = 0; i < Math.Min(Points.Count - 1, 6) && (PowerAt == null || WaterAt == null); i++)
            {
                (double X, double Z) at = Points[i], next = Points[i + 1];
                double piece = Distance(at, next);
                double ux = (next.X - at.X) / piece, uz = (next.Z - at.Z) / piece;
                (double X, double Z) Spot(double along, double side) =>
                    (at.X + ux * along - uz * side, at.Z + uz * along + ux * side);

                // Behind the road's dead end first, then just past the corner.
                foreach (double along in new[] { -JunctionAlong, JunctionAlong })
                {
                    foreach (double side in new[] { 1.0, -1.0 })
                    {
                        (double X, double Z) kiosk = Spot(along, JunctionSide * side), grid = Spot(along, GridSide * side);
                        if (PowerAt == null && Dry(kiosk) && Dry(grid) && (WaterAt == null || Distance(WaterAt.Value, kiosk) > 15.0 && Distance(WaterAt.Value, grid) > 15.0))
                        {
                            TransformerAt = kiosk;
                            PowerAt = grid;
                        }
                    }

                    foreach (double side in new[] { -1.0, 1.0 })
                    {
                        (double X, double Z) water = Spot(along, JunctionSide * side);
                        if (WaterAt == null && Dry(water) &&
                            (PowerAt == null || Distance(PowerAt.Value, water) > 15.0 && Distance(TransformerAt.Value, water) > 15.0))
                        {
                            WaterAt = water;
                        }
                    }
                }
            }
        }

        // No other stretch of the road (round a bend) runs through the spot.
        bool ClearOfRoad((double X, double Z) spot)
        {
            for (int i = 1; i < Points.Count; i++)
            {
                (double X, double Z) a = Points[i - 1], b = Points[i];
                double dx = b.X - a.X, dz = b.Z - a.Z;
                double t = Math.Max(0.0, Math.Min(1.0, ((spot.X - a.X) * dx + (spot.Z - a.Z) * dz) / (dx * dx + dz * dz)));
                if (Distance(spot, (a.X + dx * t, a.Z + dz * t)) < JunctionSide - 2.0) return false;
            }

            return true;
        }

        sealed class Grid
        {
            readonly int m_Nx, m_Nz;
            readonly double m_StepX, m_StepZ, m_MinX, m_MinZ;
            readonly Func<double, double, double> m_AboveSea;
            readonly double[] m_Heights;

            public Grid(int nx, int nz, double stepX, double stepZ, double minX, double minZ, Func<double, double, double> aboveSea)
            {
                m_Nx = nx;
                m_Nz = nz;
                m_StepX = stepX;
                m_StepZ = stepZ;
                m_MinX = minX;
                m_MinZ = minZ;
                m_AboveSea = aboveSea;
                m_Heights = new double[nx * nz];
                for (int i = 0; i < m_Heights.Length; i++) m_Heights[i] = double.NaN;
            }

            public int Count => m_Nx * m_Nz;

            public (double X, double Z) At(int node) => (m_MinX + node % m_Nx * m_StepX, m_MinZ + node / m_Nx * m_StepZ);

            public bool IsEdge(int node)
            {
                int i = node % m_Nx, j = node / m_Nx;
                return i == 0 || j == 0 || i == m_Nx - 1 || j == m_Nz - 1;
            }

            public double Height(int node)
            {
                if (double.IsNaN(m_Heights[node]))
                {
                    (double x, double z) = At(node);
                    m_Heights[node] = m_AboveSea(x, z);
                }

                return m_Heights[node];
            }

            // Dijkstra over dry ground, stopping at the first edge node. Ties go to the lower node number.
            public List<int> RouteToEdge(int start, bool[] dead, bool wet = false)
            {
                var cost = new Dictionary<int, double> { { start, 0.0 } };
                var parent = new Dictionary<int, int>();
                var done = new HashSet<int>();
                var open = new SortedSet<(double cost, int node)> { (0.0, start) };
                while (open.Count > 0)
                {
                    (double reached, int node) = open.Min;
                    open.Remove(open.Min);
                    done.Add(node);
                    if (IsEdge(node) && wet && Height(node) < DryHeight) continue; // a bridge ends on dry ground
                    if (IsEdge(node))
                    {
                        var route = new List<int> { node };
                        while (parent.TryGetValue(route[route.Count - 1], out int from)) route.Add(from);
                        route.Reverse();
                        return route;
                    }

                    int i = node % m_Nx, j = node / m_Nx;
                    for (int dj = -1; dj <= 1; dj++)
                    {
                        for (int di = -1; di <= 1; di++)
                        {
                            if (di == 0 && dj == 0) continue;
                            int next = (j + dj) * m_Nx + i + di; // an inner node: every neighbour is on the grid
                            if (done.Contains(next) || (!wet && Height(next) < DryHeight)) continue;
                            (double X, double Z) a = At(node), b = At(next);
                            double run = Distance(a, b);
                            bool over = wet && (Height(next) < DryHeight || Height(node) < DryHeight || !IsDry(a, b, m_AboveSea, 33.0));
                            double slope = over ? 0.0 : Math.Abs(Height(next) - Height(node)) / run;
                            double total = reached + run * (over ? WetCost : 1.0 + 10.0 * slope + 200.0 * Math.Max(0.0, slope - GentleSlope));
                            bool known = cost.TryGetValue(next, out double best);
                            if ((known && best <= total) || (!wet && !IsDry(a, b, m_AboveSea, 33.0))) continue;
                            if (known) open.Remove((best, next));
                            cost[next] = total;
                            parent[next] = node;
                            open.Add((total, next));
                        }
                    }
                }

                foreach (int node in done) dead[node] = true;
                return null;
            }
        }
    }
}
