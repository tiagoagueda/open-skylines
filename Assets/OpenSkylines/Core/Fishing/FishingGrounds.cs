using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Economy;

namespace OpenSkylines.Core.Fishing
{
    /// <summary>What kind of water a fishing ground is (issue #218).</summary>
    public enum GroundKind : byte
    {
        None = 0,

        /// <summary>The sea over the shelf, under <see cref="FishingGrounds.ShelfDepthMetres"/> deep: the richest grounds.</summary>
        Coastal = 1,

        /// <summary>The sea beyond the shelf.</summary>
        Offshore = 2,

        /// <summary>Rivers, lakes and reservoirs (water with its own level, not the sea).</summary>
        Inland = 3,
    }

    /// <summary>The water at a point, as the fishing grounds read the map (<see cref="FishingGrounds.Sync"/>).</summary>
    public readonly struct WaterSample
    {
        /// <summary>Depth of water over the ground, metres; 0 where dry.</summary>
        public readonly float DepthMetres;

        /// <summary>Whether it is the open sea (moving with the tide), not a river or lake.</summary>
        public readonly bool Sea;

        /// <summary>Whether it lies in a nature reserve (a marine reserve on water): nobody fishes there.</summary>
        public readonly bool Reserve;

        public WaterSample(float depthMetres, bool sea, bool reserve)
        {
            DepthMetres = depthMetres;
            Sea = sea;
            Reserve = reserve;
        }
    }

    /// <summary>A fishing ground as read (<see cref="FishingGrounds.TryGet"/>).</summary>
    public readonly struct Ground
    {
        public readonly GroundKind Kind;
        public readonly bool Reserve;

        /// <summary>Share of the cell under water, 0.25 to 1.</summary>
        public readonly float WaterShare;

        /// <summary>Mean depth of its water, metres.</summary>
        public readonly float DepthMetres;

        /// <summary>The most fish its water holds, tonnes (the carrying capacity).</summary>
        public readonly float CapacityTonnes;

        /// <summary>Fish in it now, tonnes.</summary>
        public readonly float StockTonnes;

        public Ground(GroundKind kind, bool reserve, float share, float depth, float capacity, float stock)
        {
            Kind = kind;
            Reserve = reserve;
            WaterShare = share;
            DepthMetres = depth;
            CapacityTonnes = capacity;
            StockTonnes = stock;
        }
    }

    /// <summary>
    /// Where a fishing fleet can moor and land its catch (issue #218): the
    /// ports and piers (issue #213) plug in here. Null: fleets land at the
    /// shore by their premises, where the water is deep enough.
    /// </summary>
    public interface IFishingHarbours
    {
        /// <summary>The nearest berth fishing boats may use within a radius of a point; false when there is none.</summary>
        bool TryNearestBerth(float x, float z, float radius, out float berthX, out float berthZ);
    }

    /// <summary>
    /// The map's fish (issue #218, docs/design/FISHING.md): a grid of 128 m
    /// cells over its water, each with a kind (coastal shelf, offshore,
    /// inland), the most fish its water holds and the fish in it now. Stocks
    /// grow back every 7 days by the logistic curve (<see cref="StepDay"/>);
    /// fishing fleets take their catch from the grounds within a day's
    /// steaming of where they land it, the fullest first (<see cref="Catch"/>),
    /// and stop fishing a ground below a fifth of what it holds, so a stock
    /// fished too hard falls and the catch with it. Nature reserves on the
    /// water are never fished. Plain C#, deterministic (grounds in index
    /// order, only + and x), saved by <see cref="Write"/>.
    /// </summary>
    public sealed class FishingGrounds
    {
        public const float CellMetres = 128f;

        /// <summary>A cell's area, km².</summary>
        public const double CellSquareKm = CellMetres * CellMetres / 1_000_000.0;

        /// <summary>The industry resource fish are (core.economy's goods.lua).</summary>
        public const string Resource = "fish";

        /// <summary>The sea is coastal (on the shelf) above this depth, metres.</summary>
        public const float ShelfDepthMetres = 50f;

        /// <summary>Water shallower than this is not a ground (wet sand, puddles), metres.</summary>
        public const float MinimumDepthMetres = 0.5f;

        /// <summary>Water a fishing boat needs at its berth, metres (a 22 m trawler draws about 3).</summary>
        public const float DraughtMetres = 3f;

        /// <summary>How far from its premises' edge a fleet finds water to moor in, metres.</summary>
        public const float LandingMetres = 300f;

        /// <summary>How far from its premises a fleet uses a port's berth, metres (a fish market by the port).</summary>
        public const float HarbourMetres = 2_000f;

        /// <summary>How far from where they land the catch day boats fish, metres (about an hour's steaming each way).</summary>
        public const float ReachMetres = 15_000f;

        /// <summary>Catchable fish in reach for a fleet to open, tonnes.</summary>
        public const double MinimumCatchableTonnes = 50;

        /// <summary>Below this share of what it holds a ground is not fished (it is left to recover).</summary>
        public const double ClosedShare = 0.2;

        /// <summary>The share of what it holds a ground has when the grounds are first laid out (fished, but healthy).</summary>
        public const double StartShare = 0.7;

        /// <summary>The share new water starts with (a reservoir filling, a basin dug out).</summary>
        public const double NewWaterShare = 0.1;

        /// <summary>Days between growth steps.</summary>
        public const int GrowthIntervalDays = 7;

        const byte Format = 1;

        /// <summary>The most fish a km² of water holds, tonnes, by kind (shelf seas 30 to 60 t/km² of fish, the open sea less, fresh water less again).</summary>
        public static double CapacityPerSquareKm(GroundKind k) => k switch
        {
            GroundKind.Coastal => 40,
            GroundKind.Offshore => 25,
            GroundKind.Inland => 8,
            _ => 0,
        };

        /// <summary>How fast a stock grows back when few, a year (the logistic r: 0.4 for sea fish, 0.5 in fresh water).</summary>
        public static double GrowthPerYear(GroundKind k) => k == GroundKind.Inland ? 0.5 : 0.4;

        public readonly float OriginX, OriginZ;
        public readonly int CellsX, CellsZ;

        readonly GroundKind[] m_Kind;
        readonly bool[] m_Reserve;
        readonly float[] m_Share;
        readonly float[] m_Depth;
        readonly float[] m_Capacity;
        readonly float[] m_Stock;

        // The grounds' indices, ascending; rebuilt when the layout changes.
        int[] m_Grounds = Array.Empty<int>();

        /// <summary>The last day stocks grew (<see cref="long.MinValue"/> before the first).</summary>
        public long LastGrowthDay = long.MinValue;

        /// <summary>Whether the grounds were laid out once: after that, new water starts nearly empty.</summary>
        public bool Seeded { get; private set; }

        /// <summary>Fish landed all game, tonnes.</summary>
        public double LandedTonnes { get; private set; }

        /// <summary>Changes when stocks or the layout change; not saved.</summary>
        public uint Revision { get; private set; } = 1;

        public FishingGrounds(float originX, float originZ, float width, float length)
        {
            OriginX = originX;
            OriginZ = originZ;
            CellsX = Math.Max(1, (int)Math.Ceiling(Math.Max(0f, width) / CellMetres));
            CellsZ = Math.Max(1, (int)Math.Ceiling(Math.Max(0f, length) / CellMetres));
            int n = CellsX * CellsZ;
            m_Kind = new GroundKind[n];
            m_Reserve = new bool[n];
            m_Share = new float[n];
            m_Depth = new float[n];
            m_Capacity = new float[n];
            m_Stock = new float[n];
        }

        FishingGrounds(float originX, float originZ, int cellsX, int cellsZ)
            : this(originX, originZ, cellsX * CellMetres, cellsZ * CellMetres)
        {
        }

        /// <summary>Whether these grounds cover a map of that extent.</summary>
        public bool Covers(float originX, float originZ, float width, float length) =>
            OriginX == originX && OriginZ == originZ &&
            CellsX == Math.Max(1, (int)Math.Ceiling(Math.Max(0f, width) / CellMetres)) &&
            CellsZ == Math.Max(1, (int)Math.Ceiling(Math.Max(0f, length) / CellMetres));

        /// <summary>Grounds there are.</summary>
        public int Count => m_Grounds.Length;

        public float CentreX(int i) => OriginX + (i + 0.5f) * CellMetres;

        public float CentreZ(int j) => OriginZ + (j + 0.5f) * CellMetres;

        /// <summary>The ground at a cell; false when there is none.</summary>
        public bool TryGet(int i, int j, out Ground ground)
        {
            ground = default;
            if (i < 0 || j < 0 || i >= CellsX || j >= CellsZ) return false;
            int k = j * CellsX + i;
            if (m_Kind[k] == GroundKind.None) return false;
            ground = new Ground(m_Kind[k], m_Reserve[k], m_Share[k], m_Depth[k], m_Capacity[k], m_Stock[k]);
            return true;
        }

        /// <summary>The ground under a point; false when there is none.</summary>
        public bool TryGetAt(float x, float z, out Ground ground)
        {
            ground = default;
            int i = (int)Math.Floor((x - OriginX) / CellMetres);
            int j = (int)Math.Floor((z - OriginZ) / CellMetres);
            return TryGet(i, j, out ground);
        }

        // Where in a cell the water is sampled: the centres of its four quarters.
        static readonly float[] SampleOffsets = { 0.25f, 0.75f };

        /// <summary>
        /// Brings the grounds in line with the water (<paramref name="waterAt"/>,
        /// sampled at the centres of each cell's four quarters): a cell with at
        /// least one wet quarter is a ground, of the sea (coastal over the shelf,
        /// offshore beyond) when most of its water is the sea, inland otherwise;
        /// in a reserve when any of its water is; holding fish in proportion to
        /// its water. The first time, the map's waters come stocked at
        /// <see cref="StartShare"/> of what they hold; afterwards new water starts
        /// at <see cref="NewWaterShare"/>. Water gone takes its fish with it.
        /// Returns whether anything changed.
        /// </summary>
        public bool Sync(Func<float, float, WaterSample> waterAt)
        {
            if (waterAt == null) throw new ArgumentNullException(nameof(waterAt));
            bool changed = false;
            for (int j = 0; j < CellsZ; j++)
            {
                for (int i = 0; i < CellsX; i++)
                {
                    int k = j * CellsX + i;
                    int wet = 0, sea = 0;
                    bool reserve = false;
                    double depth = 0;
                    foreach (float oz in SampleOffsets)
                    {
                        foreach (float ox in SampleOffsets)
                        {
                            WaterSample w = waterAt(OriginX + (i + ox) * CellMetres, OriginZ + (j + oz) * CellMetres);
                            if (!(w.DepthMetres >= MinimumDepthMetres)) continue;
                            wet++;
                            depth += w.DepthMetres;
                            if (w.Sea) sea++;
                            if (w.Reserve) reserve = true;
                        }
                    }

                    if (wet == 0)
                    {
                        if (m_Kind[k] != GroundKind.None)
                        {
                            m_Kind[k] = GroundKind.None;
                            m_Reserve[k] = false;
                            m_Share[k] = m_Depth[k] = m_Capacity[k] = m_Stock[k] = 0f;
                            changed = true;
                        }

                        continue;
                    }

                    float meanDepth = (float)(depth / wet);
                    GroundKind kind = sea * 2 >= wet ? (meanDepth < ShelfDepthMetres ? GroundKind.Coastal : GroundKind.Offshore) : GroundKind.Inland;
                    float share = wet / 4f;
                    float capacity = (float)(CapacityPerSquareKm(kind) * CellSquareKm * share);
                    if (m_Kind[k] == GroundKind.None)
                    {
                        m_Stock[k] = (float)(capacity * (Seeded ? NewWaterShare : StartShare));
                        changed = true;
                    }
                    else if (m_Kind[k] != kind || m_Reserve[k] != reserve || m_Share[k] != share || m_Depth[k] != meanDepth || m_Capacity[k] != capacity)
                    {
                        // Less water holds fewer fish; more water fills by growth.
                        m_Stock[k] = Math.Min(m_Stock[k], capacity);
                        changed = true;
                    }

                    m_Kind[k] = kind;
                    m_Reserve[k] = reserve;
                    m_Share[k] = share;
                    m_Depth[k] = meanDepth;
                    m_Capacity[k] = capacity;
                }
            }

            Seeded = true;
            if (changed)
            {
                RebuildIndex();
                Revision++;
            }

            return changed;
        }

        void RebuildIndex()
        {
            var list = new List<int>();
            for (int k = 0; k < m_Kind.Length; k++)
            {
                if (m_Kind[k] != GroundKind.None) list.Add(k);
            }

            m_Grounds = list.ToArray();
        }

        /// <summary>
        /// A day: every <see cref="GrowthIntervalDays"/> the stocks grow by the
        /// days since they last did (<see cref="Grow"/>). The first day only
        /// starts the count. Returns whether they grew.
        /// </summary>
        public bool StepDay(long today)
        {
            if (!GrowthDue(today))
            {
                if (LastGrowthDay == long.MinValue || today < LastGrowthDay) LastGrowthDay = today;
                return false;
            }

            Grow((today - LastGrowthDay) / 365.0);
            LastGrowthDay = today;
            return true;
        }

        /// <summary>Whether <see cref="StepDay"/> would grow the stocks today.</summary>
        public bool GrowthDue(long today) =>
            LastGrowthDay != long.MinValue && today >= LastGrowthDay && today - LastGrowthDay >= GrowthIntervalDays;

        /// <summary>
        /// Every stock grows over <paramref name="years"/> by the logistic curve:
        /// B + r B (1 - B / K) t, up to what its water holds. A stock fished
        /// down to half of that grows back fastest (the most it can give a year,
        /// r K / 4).
        /// </summary>
        public void Grow(double years)
        {
            if (!(years > 0)) return;
            foreach (int k in m_Grounds)
            {
                double cap = m_Capacity[k];
                if (!(cap > 0)) continue;
                double b = m_Stock[k];
                double next = b + GrowthPerYear(m_Kind[k]) * b * (1 - b / cap) * years;
                m_Stock[k] = (float)Math.Min(cap, Math.Max(0, next));
            }

            Revision++;
        }

        /// <summary>What a ground could give today: its fish above <see cref="ClosedShare"/> of what it holds (under a kilogram is none), none in a reserve.</summary>
        double CatchableOf(int k)
        {
            if (m_Reserve[k]) return 0;
            double c = m_Stock[k] - ClosedShare * m_Capacity[k];
            return c >= 0.001 ? c : 0;
        }

        /// <summary>Grounds with fish to catch whose centres lie within a radius, by index or (<paramref name="fullestFirst"/>) most catchable first, then by index.</summary>
        List<int> FishableWithin(float x, float z, float radius, bool fullestFirst)
        {
            var list = new List<int>();
            int i0 = Math.Max(0, (int)Math.Floor((x - radius - OriginX) / CellMetres));
            int j0 = Math.Max(0, (int)Math.Floor((z - radius - OriginZ) / CellMetres));
            int i1 = Math.Min(CellsX - 1, (int)Math.Floor((x + radius - OriginX) / CellMetres));
            int j1 = Math.Min(CellsZ - 1, (int)Math.Floor((z + radius - OriginZ) / CellMetres));
            float r2 = radius * radius;
            for (int j = j0; j <= j1; j++)
            {
                float dz = CentreZ(j) - z;
                for (int i = i0; i <= i1; i++)
                {
                    float dx = CentreX(i) - x;
                    if (dx * dx + dz * dz > r2) continue;
                    int k = j * CellsX + i;
                    if (m_Kind[k] == GroundKind.None || CatchableOf(k) <= 0) continue;
                    list.Add(k);
                }
            }

            if (fullestFirst) list.Sort((a, b) =>
            {
                int c = CatchableOf(b).CompareTo(CatchableOf(a));
                return c != 0 ? c : a.CompareTo(b);
            });
            return list;
        }

        /// <summary>Fish the grounds within a radius could give, tonnes (above the closed share, reserves left out).</summary>
        public double CatchableTonnes(float x, float z, float radius)
        {
            double sum = 0;
            foreach (int k in FishableWithin(x, z, radius, false)) sum += CatchableOf(k);
            return sum;
        }

        /// <summary>
        /// Catches up to <paramref name="tonnes"/> from the grounds within a
        /// radius, the most catchable first (ties by index), none below its
        /// closed share. Returns the tonnes landed.
        /// </summary>
        public double Catch(float x, float z, float radius, double tonnes)
        {
            if (!(tonnes > 0)) return 0;
            double got = 0;
            foreach (int k in FishableWithin(x, z, radius, true))
            {
                double need = tonnes - got;
                if (need <= 1e-9) break;
                double take = Math.Min(need, CatchableOf(k));
                m_Stock[k] = (float)Math.Max(0, m_Stock[k] - take);
                got += take;
            }

            if (got > 0)
            {
                LandedTonnes += got;
                Revision++;
            }

            return got;
        }

        /// <summary>
        /// Where the <paramref name="boat"/>-th boat of a fleet landing at a
        /// point fishes today: the centre of the boat-th most catchable ground in
        /// reach (wrapping round when there are fewer grounds than boats).
        /// False when there is none.
        /// </summary>
        public bool TryFishingSpot(float x, float z, float radius, int boat, out float spotX, out float spotZ)
        {
            spotX = spotZ = 0f;
            List<int> list = FishableWithin(x, z, radius, true);
            if (list.Count == 0) return false;
            int k = list[((boat % list.Count) + list.Count) % list.Count];
            spotX = CentreX(k % CellsX);
            spotZ = CentreZ(k / CellsX);
            return true;
        }

        /// <summary>The nearest cell centre within a radius whose water is deep enough to moor a fishing boat (<see cref="DraughtMetres"/>), ties by index; false when there is none.</summary>
        public bool TryFindMooring(float x, float z, float radius, out float mooringX, out float mooringZ)
        {
            mooringX = mooringZ = 0f;
            int i0 = Math.Max(0, (int)Math.Floor((x - radius - OriginX) / CellMetres));
            int j0 = Math.Max(0, (int)Math.Floor((z - radius - OriginZ) / CellMetres));
            int i1 = Math.Min(CellsX - 1, (int)Math.Floor((x + radius - OriginX) / CellMetres));
            int j1 = Math.Min(CellsZ - 1, (int)Math.Floor((z + radius - OriginZ) / CellMetres));
            float r2 = radius * radius, best = 0f;
            int bestK = -1;
            for (int j = j0; j <= j1; j++)
            {
                float dz = CentreZ(j) - z;
                for (int i = i0; i <= i1; i++)
                {
                    int k = j * CellsX + i;
                    if (m_Kind[k] == GroundKind.None || m_Depth[k] < DraughtMetres) continue;
                    float dx = CentreX(i) - x;
                    float d = dx * dx + dz * dz;
                    // Cells come in index order, so a tie keeps the lower index.
                    if (d <= r2 && (bestK < 0 || d < best))
                    {
                        best = d;
                        bestK = k;
                    }
                }
            }

            if (bestK < 0) return false;
            mooringX = CentreX(bestK % CellsX);
            mooringZ = CentreZ(bestK / CellsX);
            return true;
        }

        /// <summary>
        /// Where a fleet with premises at a point lands its catch: a port's
        /// berth within <see cref="HarbourMetres"/> when there are ports
        /// (<paramref name="harbours"/>), else water deep enough to moor in
        /// within <see cref="LandingMetres"/> of the premises' edge (a disc of
        /// their floor area). False when it has nowhere: it cannot fish.
        /// </summary>
        public bool TryLanding(IFishingHarbours harbours, float x, float z, int floorAreaM2, out float landX, out float landZ)
        {
            float radius = (float)Math.Sqrt(Math.Max(0, floorAreaM2) / Math.PI);
            if (harbours != null && harbours.TryNearestBerth(x, z, HarbourMetres + radius, out landX, out landZ)) return true;
            return TryFindMooring(x, z, LandingMetres + radius, out landX, out landZ);
        }

        /// <summary>Totals over every ground: km² of water, the fish they hold at most, the fish in them now (tonnes).</summary>
        public void Totals(out double squareKm, out double capacityTonnes, out double stockTonnes)
        {
            squareKm = capacityTonnes = stockTonnes = 0;
            foreach (int k in m_Grounds)
            {
                squareKm += CellSquareKm * m_Share[k];
                capacityTonnes += m_Capacity[k];
                stockTonnes += m_Stock[k];
            }
        }

        /// <summary>Writes the grounds: format, extent, last growth day, whether seeded, fish landed, then each ground by index.</summary>
        public void Write(BinaryWriter w)
        {
            w.Write(Format);
            w.Write(OriginX);
            w.Write(OriginZ);
            w.Write(CellsX);
            w.Write(CellsZ);
            w.Write(LastGrowthDay);
            w.Write(Seeded);
            w.Write(LandedTonnes);
            w.Write(m_Grounds.Length);
            foreach (int k in m_Grounds)
            {
                w.Write(k);
                w.Write((byte)m_Kind[k]);
                w.Write(m_Reserve[k]);
                w.Write(m_Share[k]);
                w.Write(m_Depth[k]);
                w.Write(m_Capacity[k]);
                w.Write(m_Stock[k]);
            }
        }

        public static FishingGrounds Read(BinaryReader r)
        {
            byte format = r.ReadByte();
            if (format < 1 || format > Format) throw new InvalidDataException($"Unknown fishing grounds format {format}.");
            float ox = r.ReadSingle(), oz = r.ReadSingle();
            int cx = r.ReadInt32(), cz = r.ReadInt32();
            if (cx < 1 || cz < 1 || (long)cx * cz > 16_000_000) throw new InvalidDataException("Bad fishing ground grid.");
            var g = new FishingGrounds(ox, oz, cx, cz)
            {
                LastGrowthDay = r.ReadInt64(),
            };
            g.Seeded = r.ReadBoolean();
            g.LandedTonnes = r.ReadDouble();
            int count = r.ReadInt32();
            if (count < 0 || count > g.m_Kind.Length) throw new InvalidDataException("Bad fishing ground count.");
            for (int n = 0; n < count; n++)
            {
                int k = r.ReadInt32();
                if (k < 0 || k >= g.m_Kind.Length) throw new InvalidDataException("Bad fishing ground index.");
                byte kind = r.ReadByte();
                if (kind < 1 || kind > (byte)GroundKind.Inland) throw new InvalidDataException("Bad fishing ground kind.");
                g.m_Kind[k] = (GroundKind)kind;
                g.m_Reserve[k] = r.ReadBoolean();
                g.m_Share[k] = r.ReadSingle();
                g.m_Depth[k] = r.ReadSingle();
                g.m_Capacity[k] = r.ReadSingle();
                g.m_Stock[k] = r.ReadSingle();
            }

            g.RebuildIndex();
            return g;
        }
    }

    /// <summary>
    /// The economy's natural resources with the fish in (issue #218,
    /// <see cref="INaturalResources"/>): a fishery (resource
    /// <see cref="FishingGrounds.Resource"/>) opens where its premises have
    /// somewhere to land the catch (<see cref="FishingGrounds.TryLanding"/>)
    /// and the grounds within <see cref="FishingGrounds.ReachMetres"/> of it
    /// hold at least <see cref="FishingGrounds.MinimumCatchableTonnes"/> to
    /// catch; its catch comes out of those grounds. Every other resource goes
    /// to <c>others</c> (the forests, then the map's deposits).
    /// </summary>
    public sealed class FishingResources : INaturalResources
    {
        readonly Func<FishingGrounds> m_Grounds;
        readonly INaturalResources m_Others;
        readonly Func<IFishingHarbours> m_Harbours;

        /// <param name="grounds">The map's grounds now; null, or returning null, with no map.</param>
        /// <param name="others">Every other resource; null: none reaches them and they never run out.</param>
        /// <param name="harbours">The ports' berths now (issue #213); null, or returning null: fleets land at the shore.</param>
        public FishingResources(Func<FishingGrounds> grounds, INaturalResources others, Func<IFishingHarbours> harbours = null)
        {
            m_Grounds = grounds;
            m_Others = others;
            m_Harbours = harbours;
        }

        /// <summary>The resources other than fish.</summary>
        public INaturalResources Others => m_Others;

        static bool IsFish(string resource) => resource == FishingGrounds.Resource;

        bool Landing(MapPoint at, int floorAreaM2, out FishingGrounds grounds, out float x, out float z)
        {
            x = z = 0f;
            grounds = m_Grounds?.Invoke();
            return grounds != null && grounds.TryLanding(m_Harbours?.Invoke(), at.X, at.Z, floorAreaM2, out x, out z);
        }

        public bool Reaches(string resource, MapPoint at, int floorAreaM2)
        {
            if (!IsFish(resource)) return m_Others != null && m_Others.Reaches(resource, at, floorAreaM2);
            return Landing(at, floorAreaM2, out FishingGrounds g, out float x, out float z) &&
                   g.CatchableTonnes(x, z, FishingGrounds.ReachMetres) >= FishingGrounds.MinimumCatchableTonnes;
        }

        public double RemainingTonnes(string resource, string good, MapPoint at, int floorAreaM2)
        {
            if (!IsFish(resource)) return m_Others?.RemainingTonnes(resource, good, at, floorAreaM2) ?? double.PositiveInfinity;
            return Landing(at, floorAreaM2, out FishingGrounds g, out float x, out float z) ? g.CatchableTonnes(x, z, FishingGrounds.ReachMetres) : 0;
        }

        public double Extract(string resource, string good, MapPoint at, int floorAreaM2, double tonnes)
        {
            if (!IsFish(resource)) return m_Others?.Extract(resource, good, at, floorAreaM2, tonnes) ?? tonnes;
            return Landing(at, floorAreaM2, out FishingGrounds g, out float x, out float z) ? g.Catch(x, z, FishingGrounds.ReachMetres, tonnes) : 0;
        }
    }
}
