using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Transit
{
    /// <summary>What a helicopter line does where no corridor takes it round the dense town (issue #425): a ruleset's choice. Part of the rules' format: append only.</summary>
    public enum HeliOverflight : byte
    {
        /// <summary>"refuse": the line may not open (London's rule: helicopters keep to the river's routes).</summary>
        Refuse,

        /// <summary>"fly_high": it flies straight over at the minimum height over the tallest building, climbing longer at a cost (the EU's SERA.5005).</summary>
        FlyHigh,
    }

    /// <summary>
    /// The rules of helicopter flight paths (issue #425), from the ruleset's
    /// <c>transit.helicopters</c> table (docs/RULESETS.md): what is a dense
    /// built-up area, the least height over one, and what a line does where
    /// no corridor along a river or a main road goes round it.
    /// </summary>
    public sealed class HelicopterRules
    {
        /// <summary>A cell is dense built-up when its buildings' floor area is at least this share of its ground (1.0: a town centre of five-storey blocks on a fifth of the land).</summary>
        public float DenseFloorAreaRatio = 1.0f;

        /// <summary>The least height over the tallest building of a dense area, metres (1 000 ft, SERA.5005(f)).</summary>
        public float MinClearanceM = 300f;

        /// <summary>Where no corridor goes round the dense town.</summary>
        public HeliOverflight NoCorridor = HeliOverflight.FlyHigh;

        /// <summary>The longest a corridor's way may be, as a share of the straight line; beyond, there is no corridor.</summary>
        public float MaxDetour = 1.6f;

        /// <summary>How fast a craft climbs to a higher cruise, m/s.</summary>
        public float ClimbRateMs = 5f;

        public HelicopterRules Clone() => (HelicopterRules)MemberwiseClone();
    }

    /// <summary>
    /// The town as helicopters see it (issue #425): cells of
    /// <see cref="CellMetres"/> over the map, each dense built-up or not (its
    /// buildings' floor area against its ground, and its tallest), and the
    /// corridors helicopters may follow over it: water (rivers, estuaries,
    /// the sea) and main roads (arterials, trunk roads, motorways). Built by
    /// the simulation from the buildings, the water and the roads; pure and
    /// deterministic (whole square metres, order-free sums), never saved.
    /// </summary>
    public sealed class HeliAirspace
    {
        public const float CellMetres = 200f;

        /// <summary>Most cells (a map 200 km a side).</summary>
        public const int MaxCells = 1 << 20;

        public readonly float MinX, MinZ;
        public readonly int Width, Height;

        readonly long[] m_FloorM2;
        readonly float[] m_Tallest;
        readonly bool[] m_Corridor;
        readonly bool[] m_Dense;

        public HeliAirspace(float minX, float minZ, float maxX, float maxZ)
        {
            MinX = minX;
            MinZ = minZ;
            int w = Math.Max(1, (int)Math.Ceiling(Math.Max(0f, maxX - minX) / CellMetres));
            int h = Math.Max(1, (int)Math.Ceiling(Math.Max(0f, maxZ - minZ) / CellMetres));
            if ((long)w * h > MaxCells)
            {
                // A huge map: a coarser grid is not kept, the far parts are left out.
                h = Math.Max(1, MaxCells / w);
                w = Math.Min(w, MaxCells);
            }

            Width = w;
            Height = h;
            m_FloorM2 = new long[w * h];
            m_Tallest = new float[w * h];
            m_Corridor = new bool[w * h];
            m_Dense = new bool[w * h];
        }

        public bool Cell(float x, float z, out int cx, out int cz)
        {
            cx = (int)Math.Floor((x - MinX) / CellMetres);
            cz = (int)Math.Floor((z - MinZ) / CellMetres);
            return cx >= 0 && cz >= 0 && cx < Width && cz < Height;
        }

        public (float x, float z) Centre(int cx, int cz) => (MinX + (cx + 0.5f) * CellMetres, MinZ + (cz + 0.5f) * CellMetres);

        /// <summary>A building at (x, z): its floor area above ground and its height.</summary>
        public void AddBuilding(float x, float z, float floorAreaM2, float heightM)
        {
            if (!Cell(x, z, out int cx, out int cz)) return;
            int i = cz * Width + cx;
            m_FloorM2[i] += (long)Math.Round(Math.Max(0f, floorAreaM2));
            m_Tallest[i] = Math.Max(m_Tallest[i], Math.Max(0f, heightM));
        }

        /// <summary>A corridor runs over (x, z) (water, a main road).</summary>
        public void AddCorridor(float x, float z)
        {
            if (Cell(x, z, out int cx, out int cz)) m_Corridor[cz * Width + cx] = true;
        }

        /// <summary>A corridor along a straight piece of main road, every cell it crosses.</summary>
        public void AddCorridorLine(float x0, float z0, float x1, float z1)
        {
            double length = Math.Sqrt((x1 - x0) * (double)(x1 - x0) + (z1 - z0) * (double)(z1 - z0));
            int steps = Math.Max(1, (int)Math.Ceiling(length / (CellMetres / 4f)));
            for (int s = 0; s <= steps; s++)
            {
                float t = s / (float)steps;
                AddCorridor(x0 + (x1 - x0) * t, z0 + (z1 - z0) * t);
            }
        }

        /// <summary>Marks the dense cells: floor area at least <paramref name="denseFloorAreaRatio"/> of the cell's ground.</summary>
        public void Finish(float denseFloorAreaRatio)
        {
            double needed = Math.Max(0.01, denseFloorAreaRatio) * CellMetres * CellMetres;
            for (int i = 0; i < m_Dense.Length; i++) m_Dense[i] = m_FloorM2[i] >= needed;
        }

        public bool Dense(int cx, int cz) => cx >= 0 && cz >= 0 && cx < Width && cz < Height && m_Dense[cz * Width + cx];
        public bool Corridor(int cx, int cz) => cx >= 0 && cz >= 0 && cx < Width && cz < Height && m_Corridor[cz * Width + cx];
        public float Tallest(int cx, int cz) => cx >= 0 && cz >= 0 && cx < Width && cz < Height ? m_Tallest[cz * Width + cx] : 0f;

        public int DenseCells
        {
            get
            {
                int n = 0;
                foreach (bool d in m_Dense) if (d) n++;
                return n;
            }
        }
    }

    /// <summary>
    /// Flight corridors the player draws (issue #425): lines over the town
    /// helicopters may follow over the dense cells as they follow rivers and
    /// main roads (<see cref="HeliAirspace.AddCorridorLine"/>), by number.
    /// Drawn with the corridor tool (<c>AddHeliCorridorCommand</c>), saved
    /// with the lines (<see cref="HeliLineSet.Write"/>). Pure and deterministic.
    /// </summary>
    public sealed class HeliCorridorSet
    {
        /// <summary>Most corridors, and points one has.</summary>
        public const int MaxCorridors = 64;
        public const int MaxPoints = 64;

        /// <summary>Shortest a corridor is, metres.</summary>
        public const float MinLengthM = 200f;

        readonly SortedDictionary<int, List<(float x, float z)>> m_Lines = new SortedDictionary<int, List<(float, float)>>();
        int m_Next = 1;

        public int Count => m_Lines.Count;

        /// <summary>The corridors by number, each its points in order.</summary>
        public IEnumerable<KeyValuePair<int, List<(float x, float z)>>> All => m_Lines;

        public IReadOnlyList<(float x, float z)> Line(int number) => m_Lines.TryGetValue(number, out List<(float, float)> l) ? l : null;

        /// <summary>Adds a corridor along the points; its number, or 0 with why not (marked for translation).</summary>
        public int Add(IReadOnlyList<(float x, float z)> points, out string reason)
        {
            reason = null;
            if (m_Lines.Count >= MaxCorridors) reason = Translations.Mark("There are as many flight corridors as a city may draw.");
            else if (points == null || points.Count < 2 || points.Count > MaxPoints) reason = Translations.Mark("A flight corridor needs from two to 64 points.");
            else if (Length(points) < MinLengthM) reason = Translations.T("A flight corridor is at least {0} long.", Setup.DisplayUnits.Length(MinLengthM));
            if (reason != null) return 0;
            int n = m_Next++;
            m_Lines[n] = new List<(float, float)>(points);
            return n;
        }

        public bool Remove(int number) => m_Lines.Remove(number);

        /// <summary>The corridor passing nearest (x, z) within <paramref name="withinMetres"/>, or 0.</summary>
        public int Nearest(float x, float z, float withinMetres)
        {
            int best = 0;
            double bestD = withinMetres;
            foreach (KeyValuePair<int, List<(float x, float z)>> c in m_Lines)
            {
                for (int i = 1; i < c.Value.Count; i++)
                {
                    double d = SegmentDistance(c.Value[i - 1], c.Value[i], x, z);
                    if (d < bestD)
                    {
                        bestD = d;
                        best = c.Key;
                    }
                }
            }

            return best;
        }

        static double SegmentDistance((float x, float z) a, (float x, float z) b, float x, float z)
        {
            double dx = b.x - a.x, dz = b.z - a.z, l2 = dx * dx + dz * dz;
            double t = l2 <= 0 ? 0 : Math.Max(0, Math.Min(1, ((x - a.x) * dx + (z - a.z) * dz) / l2));
            double px = a.x + t * dx - x, pz = a.z + t * dz - z;
            return Math.Sqrt(px * px + pz * pz);
        }

        static double Length(IReadOnlyList<(float x, float z)> p)
        {
            double m = 0;
            for (int i = 1; i < p.Count; i++)
            {
                double dx = p[i].x - p[i - 1].x, dz = p[i].z - p[i - 1].z;
                m += Math.Sqrt(dx * dx + dz * dz);
            }

            return m;
        }

        /// <summary>Marks every corridor's cells in the airspace.</summary>
        public void AddTo(HeliAirspace space)
        {
            if (space == null) return;
            foreach (List<(float x, float z)> l in m_Lines.Values)
            {
                for (int i = 1; i < l.Count; i++) space.AddCorridorLine(l[i - 1].x, l[i - 1].z, l[i].x, l[i].z);
            }
        }

        public void Clear()
        {
            m_Lines.Clear();
            m_Next = 1;
        }

        public void Write(BinaryWriter w)
        {
            w.Write(m_Next);
            w.Write(m_Lines.Count);
            foreach (KeyValuePair<int, List<(float x, float z)>> c in m_Lines)
            {
                w.Write(c.Key);
                w.Write(c.Value.Count);
                foreach ((float x, float z) in c.Value)
                {
                    w.Write(x);
                    w.Write(z);
                }
            }
        }

        public void Read(BinaryReader r)
        {
            Clear();
            m_Next = r.ReadInt32();
            int n = r.ReadInt32();
            if (n < 0 || n > MaxCorridors) throw new InvalidDataException($"Flight corridors: {n} is not a count a save holds.");
            for (int i = 0; i < n; i++)
            {
                int id = r.ReadInt32();
                int points = r.ReadInt32();
                if (points < 0 || points > MaxPoints) throw new InvalidDataException($"Flight corridor: {points} points is not a count a save holds.");
                var l = new List<(float, float)>(points);
                for (int k = 0; k < points; k++) l.Add((r.ReadSingle(), r.ReadSingle()));
                m_Lines[id] = l;
            }
        }
    }

    /// <summary>
    /// The way a helicopter line flies between its pads (issue #425,
    /// <see cref="HeliCorridors.Plan"/>): its turning points from pad to pad,
    /// its length, the height it cruises at over the ground, and whether it
    /// keeps to a corridor or flies high over the dense town. Saved with the
    /// line (<see cref="HeliLineSet"/>).
    /// </summary>
    public sealed class HeliRoute
    {
        /// <summary>Most turning points a route keeps.</summary>
        public const int MaxPoints = 64;

        public bool Ok;

        /// <summary>Why not, marked for translation, when not <see cref="Ok"/>.</summary>
        public string Refusal;

        public List<(float x, float z)> Points = new List<(float, float)>();

        public double Km;

        /// <summary>Height over the ground it cruises at, metres: <see cref="HeliFlights.CruiseHeightM"/>, or higher over the dense town.</summary>
        public float CruiseM = HeliFlights.CruiseHeightM;

        /// <summary>It goes round the dense town along a corridor (a river, a main road), not straight.</summary>
        public bool ViaCorridor;

        /// <summary>It flies straight over the dense town, higher (<see cref="HeliOverflight.FlyHigh"/>), for <see cref="DenseKm"/> of the way.</summary>
        public bool High;
        public double DenseKm;

        /// <summary>Minutes a flight takes longer climbing to the higher cruise and coming down from it.</summary>
        public float ExtraMinutes;

        /// <summary>A straight route, for pads with no airspace to fly over.</summary>
        public static HeliRoute Straight(in HeliPad a, in HeliPad b) => new HeliRoute
        {
            Ok = true, Points = new List<(float, float)> { (a.X, a.Z), (b.X, b.Z) }, Km = HeliShuttles.Km(a, b),
        };

        /// <summary>Where along the route a share of its length is, and its heading (radians, clockwise from +Z).</summary>
        public (float x, float z, float heading) At(double share)
        {
            if (Points.Count == 0) return (0f, 0f, 0f);
            if (Points.Count == 1) return (Points[0].x, Points[0].z, 0f);
            double total = 0;
            for (int i = 1; i < Points.Count; i++) total += Leg(i);
            double want = Math.Max(0, Math.Min(1, share)) * total;
            for (int i = 1; i < Points.Count; i++)
            {
                double leg = Leg(i);
                (float ax, float az) = Points[i - 1];
                (float bx, float bz) = Points[i];
                if (want <= leg || i == Points.Count - 1)
                {
                    float t = leg <= 0 ? 0f : (float)Math.Min(1, want / leg);
                    return (ax + (bx - ax) * t, az + (bz - az) * t, (float)Math.Atan2(bx - ax, bz - az));
                }

                want -= leg;
            }

            return (Points[Points.Count - 1].x, Points[Points.Count - 1].z, 0f);
        }

        double Leg(int i)
        {
            double dx = Points[i].x - Points[i - 1].x, dz = Points[i].z - Points[i - 1].z;
            return Math.Sqrt(dx * dx + dz * dz);
        }

        public void Write(BinaryWriter w)
        {
            w.Write(Ok);
            w.Write(Refusal ?? string.Empty);
            w.Write(Km);
            w.Write(CruiseM);
            w.Write(ViaCorridor);
            w.Write(High);
            w.Write(DenseKm);
            w.Write(ExtraMinutes);
            w.Write(Points.Count);
            foreach ((float x, float z) in Points)
            {
                w.Write(x);
                w.Write(z);
            }
        }

        public static HeliRoute Read(BinaryReader r)
        {
            var route = new HeliRoute { Ok = r.ReadBoolean() };
            string why = r.ReadString();
            route.Refusal = why.Length == 0 ? null : why;
            route.Km = r.ReadDouble();
            route.CruiseM = r.ReadSingle();
            route.ViaCorridor = r.ReadBoolean();
            route.High = r.ReadBoolean();
            route.DenseKm = r.ReadDouble();
            route.ExtraMinutes = r.ReadSingle();
            int n = r.ReadInt32();
            if (n < 0 || n > MaxPoints) throw new InvalidDataException($"Helicopter route: {n} points is not a count a save holds.");
            for (int i = 0; i < n; i++) route.Points.Add((r.ReadSingle(), r.ReadSingle()));
            return route;
        }
    }

    /// <summary>
    /// Flight corridors over the dense town (issue #425; docs/TRANSIT.md
    /// "Passenger helicopters"): a helicopter line may not cross dense
    /// built-up cells below the least height over their tallest building
    /// (<see cref="HelicopterRules.MinClearanceM"/>); at its cruise of
    /// <see cref="HeliFlights.CruiseHeightM"/> it goes round them, along the
    /// corridors (water, main roads) where it must, the shortest way within
    /// <see cref="HelicopterRules.MaxDetour"/> of the straight line. Where none
    /// does, the ruleset says: the line is refused, or flies straight over at
    /// the higher height, climbing longer. The cells round each pad are free
    /// (the approach and departure surface, kept clear by the height limits).
    /// Pure and deterministic (an A* over the cells, ties by index).
    /// </summary>
    public static class HeliCorridors
    {
        /// <summary>Cells round a pad (either way) a craft may cross climbing out or coming in.</summary>
        public const int PadCells = 1;

        /// <summary>Most cells the search looks at before giving up.</summary>
        public const int MaxSearch = 250_000;

        /// <summary>The way a line flies from <paramref name="from"/> to <paramref name="to"/> over <paramref name="space"/> (null: straight).</summary>
        public static HeliRoute Plan(HeliAirspace space, in HeliPad from, in HeliPad to, HelicopterRules rules)
        {
            rules ??= new HelicopterRules();
            HeliRoute straight = HeliRoute.Straight(from, to);
            if (space == null) return straight;
            space.Cell(from.X, from.Z, out int fx, out int fz);
            space.Cell(to.X, to.Z, out int tx, out int tz);
            bool Blocked(int cx, int cz) =>
                space.Dense(cx, cz) && !space.Corridor(cx, cz)
                && Math.Max(Math.Abs(cx - fx), Math.Abs(cz - fz)) > PadCells && Math.Max(Math.Abs(cx - tx), Math.Abs(cz - tz)) > PadCells;

            if (Clear(space, from.X, from.Z, to.X, to.Z, Blocked)) return straight;

            List<(float x, float z)> way = Search(space, fx, fz, tx, tz, Blocked);
            if (way != null)
            {
                way[0] = (from.X, from.Z);
                way[way.Count - 1] = (to.X, to.Z);
                List<(float x, float z)> pulled = Pull(space, way, Blocked);
                double km = Length(pulled) / 1000.0;
                if (km <= straight.Km * Math.Max(1f, rules.MaxDetour) && pulled.Count <= HeliRoute.MaxPoints)
                {
                    return new HeliRoute { Ok = true, Points = pulled, Km = km, ViaCorridor = true };
                }
            }

            if (rules.NoCorridor == HeliOverflight.Refuse)
            {
                return new HeliRoute
                {
                    Ok = false, Points = straight.Points, Km = straight.Km,
                    Refusal = Translations.Mark("No flight corridor goes round the dense town between these pads, and the rules forbid flying low over it."),
                };
            }

            // Straight over, high enough over the tallest dense building under the way.
            float tallest = 0f;
            double denseM = 0;
            Walk(space, from.X, from.Z, to.X, to.Z, (cx, cz, metres) =>
            {
                if (!Blocked(cx, cz)) return true;
                tallest = Math.Max(tallest, space.Tallest(cx, cz));
                denseM += metres;
                return true;
            });
            float cruise = Math.Max(HeliFlights.CruiseHeightM, tallest + rules.MinClearanceM);
            straight.High = true;
            straight.CruiseM = cruise;
            straight.DenseKm = denseM / 1000.0;
            straight.ExtraMinutes = (float)(2.0 * (cruise - HeliFlights.CruiseHeightM) / Math.Max(0.5f, rules.ClimbRateMs) / 60.0);
            return straight;
        }

        /// <summary>Walks the straight line from (x0, z0) to (x1, z1) in quarter cells, the cell and the metres in it each step; stops when <paramref name="step"/> says false.</summary>
        static void Walk(HeliAirspace space, float x0, float z0, float x1, float z1, Func<int, int, double, bool> step)
        {
            double length = Math.Sqrt((x1 - x0) * (double)(x1 - x0) + (z1 - z0) * (double)(z1 - z0));
            int steps = Math.Max(1, (int)Math.Ceiling(length / (HeliAirspace.CellMetres / 4f)));
            double each = length / steps;
            for (int s = 0; s <= steps; s++)
            {
                float t = s / (float)steps;
                space.Cell(x0 + (x1 - x0) * t, z0 + (z1 - z0) * t, out int cx, out int cz);
                if (!step(cx, cz, s == 0 || s == steps ? each / 2 : each)) return;
            }
        }

        static bool Clear(HeliAirspace space, float x0, float z0, float x1, float z1, Func<int, int, bool> blocked)
        {
            bool clear = true;
            Walk(space, x0, z0, x1, z1, (cx, cz, _) =>
            {
                if (blocked(cx, cz)) clear = false;
                return clear;
            });
            return clear;
        }

        static readonly int[] s_Dx = { 1, -1, 0, 0, 1, 1, -1, -1 };
        static readonly int[] s_Dz = { 0, 0, 1, -1, 1, -1, 1, -1 };

        /// <summary>The shortest way over the cells not blocked, eight ways, cell middles from start to end; null when none.</summary>
        static List<(float x, float z)> Search(HeliAirspace space, int fx, int fz, int tx, int tz, Func<int, int, bool> blocked)
        {
            int w = space.Width, h = space.Height;
            // Pads off the grid (an airport beyond the map's edge): searched from the nearest cell on it.
            fx = Math.Max(0, Math.Min(w - 1, fx));
            fz = Math.Max(0, Math.Min(h - 1, fz));
            tx = Math.Max(0, Math.Min(w - 1, tx));
            tz = Math.Max(0, Math.Min(h - 1, tz));
            int start = fz * w + fx, goal = tz * w + tx;
            var g = new Dictionary<int, double> { [start] = 0 };
            var came = new Dictionary<int, int>();
            var open = new SortedSet<(double f, int i)>();
            var closed = new HashSet<int>();
            double H(int i) => Math.Sqrt(Sq(i % w - tx) + Sq(i / w - tz));
            open.Add((H(start), start));
            while (open.Count > 0 && closed.Count < MaxSearch)
            {
                (double f, int i) best = open.Min;
                open.Remove(best);
                int i = best.i;
                if (!closed.Add(i)) continue;
                if (i == goal)
                {
                    var way = new List<(float, float)>();
                    for (int c = goal; ; c = came[c])
                    {
                        way.Add(space.Centre(c % w, c / w));
                        if (c == start) break;
                    }

                    way.Reverse();
                    return way;
                }

                int cx = i % w, cz = i / w;
                for (int k = 0; k < 8; k++)
                {
                    int nx = cx + s_Dx[k], nz = cz + s_Dz[k];
                    if (nx < 0 || nz < 0 || nx >= w || nz >= h || blocked(nx, nz)) continue;
                    // No cutting a corner between two blocked cells.
                    if (k >= 4 && (blocked(cx + s_Dx[k], cz) || blocked(cx, cz + s_Dz[k]))) continue;
                    int n = nz * w + nx;
                    if (closed.Contains(n)) continue;
                    double cost = g[i] + (k < 4 ? 1.0 : Math.Sqrt(2.0));
                    if (g.TryGetValue(n, out double had) && had <= cost) continue;
                    if (g.ContainsKey(n)) open.Remove((had + H(n), n));
                    g[n] = cost;
                    came[n] = i;
                    open.Add((cost + H(n), n));
                }
            }

            return null;
        }

        static double Sq(double v) => v * v;

        /// <summary>The way with its corners cut wherever a straight line stays clear: from each point, on to the furthest one it sees.</summary>
        static List<(float x, float z)> Pull(HeliAirspace space, List<(float x, float z)> way, Func<int, int, bool> blocked)
        {
            var pulled = new List<(float, float)> { way[0] };
            int at = 0;
            while (at < way.Count - 1)
            {
                int next = at + 1;
                for (int j = way.Count - 1; j > at + 1; j--)
                {
                    if (Clear(space, way[at].x, way[at].z, way[j].x, way[j].z, blocked))
                    {
                        next = j;
                        break;
                    }
                }

                pulled.Add(way[next]);
                at = next;
            }

            return pulled;
        }

        static double Length(List<(float x, float z)> points)
        {
            double m = 0;
            for (int i = 1; i < points.Count; i++)
            {
                double dx = points[i].x - points[i - 1].x, dz = points[i].z - points[i - 1].z;
                m += Math.Sqrt(dx * dx + dz * dz);
            }

            return m;
        }

        /// <summary>
        /// The noise of a line's flights along its way (issue #425), for the noise layer:
        /// each leg a line source at the cruise height over the ground, giving off the craft's
        /// sound power (its <paramref name="noiseDbAt150"/> at 150 m, over a sphere) as it
        /// passes at <paramref name="speedMs"/>, <paramref name="flightsPerDay"/> times a day,
        /// as the day's mean per metre. <paramref name="groundAt"/> gives the ground's height.
        /// </summary>
        public static List<Traffic.NoiseLine> PathNoise(HeliRoute route, int flightsPerDay, float noiseDbAt150, float speedMs, Func<float, float, float> groundAt)
        {
            var lines = new List<Traffic.NoiseLine>();
            if (route == null || !route.Ok || flightsPerDay <= 0 || route.Points.Count < 2) return lines;
            double power = noiseDbAt150 + 10.0 * Math.Log10(4.0 * Math.PI * 150.0 * 150.0);
            // A source moving at v leaves 1/v seconds of its power on each metre at each pass.
            float perMetre = (float)(power + 10.0 * Math.Log10(flightsPerDay / (Math.Max(1f, speedMs) * 86_400.0)));
            for (int i = 1; i < route.Points.Count; i++)
            {
                (float ax, float az) = route.Points[i - 1];
                (float bx, float bz) = route.Points[i];
                float ya = (groundAt?.Invoke(ax, az) ?? 0f) + route.CruiseM, yb = (groundAt?.Invoke(bx, bz) ?? 0f) + route.CruiseM;
                lines.Add(new Traffic.NoiseLine(ax, ya, az, bx, yb, bz, perMetre));
            }

            return lines;
        }
    }
}
