using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>
    /// What the ground below the map says about groundwater, before anyone
    /// pumps or pollutes it. The geology layers answer this once they exist;
    /// until then <see cref="StandInGroundwater"/> does.
    /// </summary>
    public interface IGroundwaterGeology
    {
        /// <summary>Ground level, millimetres above sea level.</summary>
        long GroundMm(float x, float z);

        /// <summary>Natural water table, millimetres above sea level.</summary>
        long NaturalTableMm(float x, float z);

        /// <summary>What one borehole this deep pumps sustainably here at the natural water table, millilitres per second.</summary>
        long BoreholeYieldMlPerS(float x, float z, int depthM);

        /// <summary>Share of the rain on unsealed ground that reaches the water table, thousandths.</summary>
        int RechargePermille(float x, float z);
    }

    /// <summary>
    /// Groundwater until the geology layers arrive: one uniform sandy aquifer.
    /// The water table follows the ground, subdued: 2 m down plus 5 % of the
    /// height above the sea, never below sea level where the ground is above
    /// it. Every borehole yields 15 L/s; a quarter of the rain recharges.
    /// </summary>
    public sealed class StandInGroundwater : IGroundwaterGeology
    {
        readonly Func<float, float, float> m_Ground;

        public StandInGroundwater(Func<float, float, float> groundMetres)
        {
            m_Ground = groundMetres ?? ((_, __) => 0f);
        }

        public long GroundMm(float x, float z) => (long)Math.Round(m_Ground(x, z) * 1000.0);

        public long NaturalTableMm(float x, float z)
        {
            long ground = GroundMm(x, z);
            if (ground <= 0)
            {
                return ground;
            }

            long table = ground - 2000 - ground / 20;
            return Math.Max(0, table);
        }

        public long BoreholeYieldMlPerS(float x, float z, int depthM) => depthM >= 30 ? 15_000 : depthM * 500;

        public int RechargePermille(float x, float z) => 250;
    }

    /// <summary>How a well is doing.</summary>
    public enum WellState : byte
    {
        Ok,
        /// <summary>The water table has dropped: less water.</summary>
        LowWater,
        /// <summary>Polluted groundwater: extra treatment, less water.</summary>
        Polluted,
        /// <summary>The water table is below the pump.</summary>
        Dry,
        /// <summary>Too polluted to drink: shut.</summary>
        Closed,
    }

    /// <summary>Something happening at a point of the map: water pumped or leaking (mL/s), or ground sealed (m²).</summary>
    public readonly struct GroundwaterFlux
    {
        public readonly float X;
        public readonly float Z;
        public readonly long Amount;

        public GroundwaterFlux(float x, float z, long amount)
        {
            X = x;
            Z = z;
            Amount = amount;
        }
    }

    /// <summary>
    /// What the groundwater map layer shows in a cell (<see cref="GroundwaterField.LayerClass"/>):
    /// how far down the water table is, unless play has lowered or polluted it.
    /// </summary>
    public enum GroundwaterClass : byte
    {
        /// <summary>Under the sea: nothing drawn.</summary>
        None = 0,
        /// <summary>The table within 1 m of the ground: waterlogged.</summary>
        Waterlogged = 1,
        /// <summary>1 to 3 m down.</summary>
        Shallow = 2,
        /// <summary>3 to 10 m down.</summary>
        Medium = 3,
        /// <summary>10 to 30 m down.</summary>
        Deep = 4,
        /// <summary>More than 30 m down.</summary>
        VeryDeep = 5,
        /// <summary>Pumping has lowered the table more than 2 m.</summary>
        Lowered = 6,
        /// <summary>Sewage past half of what wells can treat.</summary>
        Polluted = 7,
        /// <summary>Past what wells can treat, or lowered more than 10 m.</summary>
        Unfit = 8,
        /// <summary>The ground has sunk 25 to 50 mm where the table was lowered over soft ground: slight damage (<see cref="GroundwaterWorks"/>).</summary>
        Sunk = 9,
        /// <summary>The ground has sunk 50 mm or more: buildings and streets badly damaged.</summary>
        Subsided = 10,
    }

    /// <summary>
    /// The groundwater under the map as a map layer: the water table and how
    /// much wastewater is in it, changing as wells pump, rain recharges and
    /// sewage leaks. Cells are <see cref="CellSizeM"/> wide (64 m in a game: the
    /// geology layer's cells, laid out the same way, so cell (i, j) is centred
    /// on <c>Min + (i, j) * CellSizeM</c>). The natural table comes from the
    /// geology; the field keeps only what play changes, sparsely, in tiles of
    /// <see cref="TileCells"/> cells that exist only where something happened,
    /// so a 200 km map costs nothing where nobody pumps or leaks.
    ///
    /// <list type="bullet">
    /// <item>Rain on unsealed ground recharges the aquifer (specific yield
    /// 15 %: 1 mm of water raises the table about 7 mm). Rain falls on the
    /// whole map alike, so its rise is kept once for the map (scaled by each
    /// cell's recharge); sealed ground subtracts what it keeps out, cell by
    /// cell, in the tiles the city covers.</item>
    /// <item>Wells lower the table in their cell; the difference from the
    /// natural table spreads to neighbouring cells over weeks and fades over
    /// months, as the aquifer refills from around and drains to rivers. The
    /// spreading is set per metre, not per cell, so a cone of depression is
    /// as wide at any cell size.</item>
    /// <item>Sewage that has nowhere to go (no sewer, or backing up) soaks into
    /// the ground. Pollution is kept as parts per billion of wastewater in the
    /// cell's water, spreads slowly and halves every two years.</item>
    /// </list>
    ///
    /// Integer only (the table in micrometres), so every machine agrees.
    /// </summary>
    public sealed class GroundwaterField
    {
        /// <summary>Cell size in a game on the default 8 m terrain grid: the geology layer's.</summary>
        public const int DefaultCellSizeM = 64;

        /// <summary>Cells along a side of a storage tile (2 km at 64 m).</summary>
        public const int TileCells = 32;
        const int TileArea = TileCells * TileCells;

        /// <summary>Share of the ground's volume that drains when the table falls, thousandths.</summary>
        public const int SpecificYieldPermille = 150;

        /// <summary>The aquifer pollution mixes into: 20 m saturated, 25 % porosity, litres per square metre.</summary>
        public const long WaterLitresPerM2 = 20 * 250;

        /// <summary>How long the table takes to recover most of a drawdown towards the natural level (time constant).</summary>
        public const long RecoverySeconds = 120L * 86_400;

        /// <summary>The lateral exchange time constants below are for cells this wide; they scale with the square of the cell size.</summary>
        public const int ReferenceCellSizeM = 500;

        /// <summary>Time constant of the exchange of drawdown or rise between neighbouring 500 m cells.</summary>
        public const long ReferenceLateralSeconds = 20L * 86_400;

        /// <summary>Time constant of pollution spreading between neighbouring 500 m cells.</summary>
        public const long ReferencePollutionLateralSeconds = 180L * 86_400;

        /// <summary>Pollution halves in two years (time constant = half-life / ln 2).</summary>
        public const long PollutionDecaySeconds = 91_000_000;

        /// <summary>Wastewater share above which wells need extra treatment and give less, parts per billion (0.2 %).</summary>
        public const long PollutionLimitPpb = 2_000_000;

        /// <summary>Wastewater share at which wells are shut, parts per billion (1 %).</summary>
        public const long PollutionClosePpb = 10_000_000;

        /// <summary>A borehole's pump sits this far above its bottom, millimetres.</summary>
        public const long PumpAboveBottomMm = 10_000;

        /// <summary>
        /// Below these a cell counts as untouched: a tile whose cells are all
        /// below them is dropped, and a change spreads into an untouched tile
        /// only once its edge passes them (1 mm of table, 1 ppm of wastewater).
        /// </summary>
        public const long ActiveUm = 1_000;
        public const long ActivePpb = 1_000;

        /// <summary>Most sub-steps one step is split into for the lateral exchange to stay stable.</summary>
        const int MaxSubsteps = 64;

        public readonly float MinX;
        public readonly float MinZ;
        public readonly float SizeX;
        public readonly float SizeZ;
        public readonly int CellSizeM;
        public readonly int Width;
        public readonly int Height;
        public readonly long CellAreaM2;

        /// <summary>Water held in a cell's aquifer that pollution mixes into, litres.</summary>
        public readonly long CellWaterLitres;

        /// <summary>Time constant of the exchange of drawdown or rise between neighbouring cells of this size.</summary>
        public readonly long LateralSeconds;

        /// <summary>Time constant of pollution spreading between neighbouring cells of this size.</summary>
        public readonly long PollutionLateralSeconds;

        readonly int m_TilesX;
        readonly int m_TilesZ;
        readonly Dictionary<int, Tile> m_Tiles = new Dictionary<int, Tile>();
        readonly List<Tile> m_Active = new List<Tile>();   // sorted by index, so every machine steps them alike
        IGroundwaterGeology m_Geology;

        /// <summary>The rise rain gave a cell that lets all of it through, micrometres (the same everywhere).</summary>
        long m_WetUm;

        sealed class Tile
        {
            public readonly int Index;
            public readonly long[] Ground = new long[TileArea];
            public readonly long[] Natural = new long[TileArea];
            public readonly int[] Recharge = new int[TileArea];
            public long[] Anomaly = new long[TileArea];
            public long[] Pollution = new long[TileArea];
            public long[] NextAnomaly = new long[TileArea];
            public long[] NextPollution = new long[TileArea];

            public Tile(int index) => Index = index;
        }

        public int Cells => Width * Height;

        /// <summary>Tiles holding a change from natural (a measure of the cost).</summary>
        public int ActiveTiles => m_Active.Count;

        /// <summary>Changes after every step, so views know to refresh.</summary>
        public uint Revision { get; private set; }

        GroundwaterField(float minX, float minZ, float sizeX, float sizeZ, int cellSizeM)
        {
            MinX = minX;
            MinZ = minZ;
            SizeX = Math.Max(1f, sizeX);
            SizeZ = Math.Max(1f, sizeZ);
            CellSizeM = Math.Max(1, cellSizeM);
            // Cells centred on Min + i * size, from one edge of the map to the other, as the map's layers.
            Width = (int)Math.Ceiling(SizeX / CellSizeM) + 1;
            Height = (int)Math.Ceiling(SizeZ / CellSizeM) + 1;
            m_TilesX = (Width + TileCells - 1) / TileCells;
            m_TilesZ = (Height + TileCells - 1) / TileCells;
            CellAreaM2 = (long)CellSizeM * CellSizeM;
            CellWaterLitres = CellAreaM2 * WaterLitresPerM2;
            long reference = (long)ReferenceCellSizeM * ReferenceCellSizeM;
            LateralSeconds = Math.Max(60, ReferenceLateralSeconds * CellAreaM2 / reference);
            PollutionLateralSeconds = Math.Max(60, ReferencePollutionLateralSeconds * CellAreaM2 / reference);
        }

        /// <summary>A field covering a rectangle of the map, at the natural water table and clean.</summary>
        public static GroundwaterField Create(float minX, float minZ, float sizeX, float sizeZ, IGroundwaterGeology geology, int cellSizeM = DefaultCellSizeM)
        {
            var field = new GroundwaterField(minX, minZ, sizeX, sizeZ, cellSizeM);
            field.Resample(geology, true);
            return field;
        }

        /// <summary>Reads the ground and the natural table again (the geology changed); with <paramref name="reset"/>, back to natural and clean.</summary>
        public void Resample(IGroundwaterGeology geology, bool reset = false)
        {
            m_Geology = geology;
            if (reset)
            {
                m_Tiles.Clear();
                m_Active.Clear();
                m_WetUm = 0;
            }
            else
            {
                foreach (Tile t in m_Active)
                {
                    Sample(t);
                }
            }

            Revision++;
        }

        // ------------------------------------------------------------------ cells

        public int CellOf(float x, float z)
        {
            int cx = Math.Clamp((int)Math.Round((x - MinX) / CellSizeM), 0, Width - 1);
            int cz = Math.Clamp((int)Math.Round((z - MinZ) / CellSizeM), 0, Height - 1);
            return cz * Width + cx;
        }

        /// <summary>The point a cell stands for: its centre, kept within the map at the edges.</summary>
        public (float x, float z) CentreOf(int cell) =>
            (Math.Min(MinX + cell % Width * (float)CellSizeM, MinX + SizeX),
             Math.Min(MinZ + cell / Width * (float)CellSizeM, MinZ + SizeZ));

        public long GroundMm(int cell)
        {
            Read(cell, out long ground, out _, out _, out _, out _);
            return ground;
        }

        public long NaturalTableMm(int cell)
        {
            Read(cell, out _, out long natural, out _, out _, out _);
            return natural;
        }

        public long TableMm(int cell) => TableUm(cell) / 1000;

        /// <summary>Depth from the ground down to the water table, millimetres (0 when the ground is waterlogged).</summary>
        public long DepthMm(int cell) => Math.Max(0, GroundMm(cell) - TableMm(cell));

        /// <summary>How far play has lowered (negative) or raised the table, millimetres.</summary>
        public long ChangeMm(int cell) => TableMm(cell) - NaturalTableMm(cell);

        public long PollutionPpb(int cell)
        {
            Read(cell, out _, out _, out _, out _, out long pollution);
            return pollution;
        }

        /// <summary>The cells play has changed (those in a stored tile), in order: for overlays and totals.</summary>
        public IEnumerable<int> ChangedCells
        {
            get
            {
                foreach (Tile t in m_Active.ToArray())
                {
                    int tx = t.Index % m_TilesX, tz = t.Index / m_TilesX;
                    for (int lz = 0; lz < TileCells; lz++)
                    {
                        int z = tz * TileCells + lz;
                        if (z >= Height) break;
                        for (int lx = 0; lx < TileCells; lx++)
                        {
                            int x = tx * TileCells + lx;
                            if (x >= Width) break;
                            yield return z * Width + x;
                        }
                    }
                }
            }
        }

        /// <summary>What the groundwater map layer shows in a cell.</summary>
        public GroundwaterClass LayerClass(int cell)
        {
            Read(cell, out long ground, out long natural, out _, out long tableUm, out long pollution);
            return Classify(ground, natural, tableUm / 1000, pollution);
        }

        /// <summary>
        /// What the layer shows where play has changed nothing: the natural
        /// table (without the passing rise from rain). Views draw untouched
        /// cells with this, which only changes with the geology.
        /// </summary>
        public GroundwaterClass NaturalClass(int cell)
        {
            (float x, float z) = CentreOf(Math.Clamp(cell, 0, Cells - 1));
            SampleAt(x, z, out long ground, out long natural, out _);
            return Classify(ground, natural, natural, 0);
        }

        /// <summary>True when play has changed the cell's tile (it is stored).</summary>
        public bool IsStored(int cell) => m_Tiles.ContainsKey(TileOf(Math.Clamp(cell, 0, Cells - 1), out _));

        /// <summary>The layer's class for a cell's ground, natural and present table (millimetres) and pollution.</summary>
        public static GroundwaterClass Classify(long ground, long natural, long table, long pollution)
        {
            if (ground < 0)
            {
                return GroundwaterClass.None;
            }

            long change = table - natural;
            if (pollution > PollutionLimitPpb || change < -10_000) return GroundwaterClass.Unfit;
            if (pollution > PollutionLimitPpb / 2) return GroundwaterClass.Polluted;
            if (change < -2_000) return GroundwaterClass.Lowered;
            long depth = ground - table;
            return depth < 1_000 ? GroundwaterClass.Waterlogged
                : depth < 3_000 ? GroundwaterClass.Shallow
                : depth < 10_000 ? GroundwaterClass.Medium
                : depth < 30_000 ? GroundwaterClass.Deep
                : GroundwaterClass.VeryDeep;
        }

        /// <summary>Everything about a cell; true when it is in a stored tile.</summary>
        bool Read(int cell, out long ground, out long natural, out int recharge, out long tableUm, out long pollution)
        {
            cell = Math.Clamp(cell, 0, Cells - 1);
            long anomaly;
            if (m_Tiles.TryGetValue(TileOf(cell, out int l), out Tile t))
            {
                ground = t.Ground[l];
                natural = t.Natural[l];
                recharge = t.Recharge[l];
                anomaly = t.Anomaly[l];
                pollution = t.Pollution[l];
            }
            else
            {
                (float x, float z) = CentreOf(cell);
                SampleAt(x, z, out ground, out natural, out recharge);
                anomaly = 0;
                pollution = 0;
            }

            tableUm = Math.Min(ground * 1000, natural * 1000 + m_WetUm * recharge / 1000 + anomaly);
            return t != null;
        }

        long TableUm(int cell)
        {
            Read(cell, out _, out _, out _, out long tableUm, out _);
            return tableUm;
        }

        int TileOf(int cell, out int local)
        {
            int x = cell % Width, z = cell / Width;
            local = (z % TileCells) * TileCells + x % TileCells;
            return (z / TileCells) * m_TilesX + x / TileCells;
        }

        void SampleAt(float x, float z, out long ground, out long natural, out int recharge)
        {
            ground = m_Geology.GroundMm(x, z);
            natural = Math.Min(m_Geology.NaturalTableMm(x, z), ground);
            recharge = Math.Clamp(m_Geology.RechargePermille(x, z), 0, 1000);
        }

        void Sample(Tile t)
        {
            int tx = t.Index % m_TilesX, tz = t.Index / m_TilesX;
            for (int lz = 0; lz < TileCells; lz++)
            {
                for (int lx = 0; lx < TileCells; lx++)
                {
                    int x = Math.Min(tx * TileCells + lx, Width - 1), z = Math.Min(tz * TileCells + lz, Height - 1);
                    (float cx, float cz) = CentreOf(z * Width + x);
                    int l = lz * TileCells + lx;
                    SampleAt(cx, cz, out t.Ground[l], out t.Natural[l], out t.Recharge[l]);
                }
            }
        }

        /// <summary>The tile, made (at natural, clean) if it was not stored.</summary>
        Tile Activate(int index)
        {
            if (m_Tiles.TryGetValue(index, out Tile t))
            {
                return t;
            }

            t = new Tile(index);
            Sample(t);
            m_Tiles[index] = t;
            int at = m_Active.Count;
            while (at > 0 && m_Active[at - 1].Index > index) at--;
            m_Active.Insert(at, t);
            return t;
        }

        bool Valid(int tileIndex, int local)
        {
            int x = tileIndex % m_TilesX * TileCells + local % TileCells;
            int z = tileIndex / m_TilesX * TileCells + local / TileCells;
            return x < Width && z < Height;
        }

        // ------------------------------------------------------------------ wells

        /// <summary>
        /// What a well here can give now, millilitres per second: its rating,
        /// or what the ground yields if less, scaled down as the table drops
        /// towards the pump and as pollution needs more treatment.
        /// </summary>
        public long WellCapacity(IGroundwaterGeology geology, float x, float z, int depthM, int boreholes, long rating, out WellState state)
        {
            Read(CellOf(x, z), out long ground, out long naturalTable, out _, out long tableUm, out long pollution);
            long yield = Math.Min(rating, geology.BoreholeYieldMlPerS(x, z, depthM) * Math.Max(1, boreholes));
            long pump = ground - depthM * 1000L + PumpAboveBottomMm;
            long natural = Math.Max(naturalTable, pump + 1);
            long table = tableUm / 1000;
            if (table <= pump || yield <= 0)
            {
                state = WellState.Dry;
                return 0;
            }

            long waterPermille = Math.Min(1000, (table - pump) * 1000 / (natural - pump));
            if (pollution >= PollutionClosePpb)
            {
                state = WellState.Closed;
                return 0;
            }

            long cleanPermille = pollution <= PollutionLimitPpb ? 1000
                : 1000 - (pollution - PollutionLimitPpb) * 1000 / (PollutionClosePpb - PollutionLimitPpb);

            state = cleanPermille < 1000 ? WellState.Polluted : waterPermille < 700 ? WellState.LowWater : WellState.Ok;
            return yield * waterPermille / 1000 * cleanPermille / 1000;
        }

        // ------------------------------------------------------------------ stepping

        /// <summary>
        /// Moves the groundwater on by <paramref name="seconds"/>: rain recharge
        /// on unsealed ground, pumping from wells (mL/s), sewage soaking in
        /// (mL/s), then the drawdown and pollution spreading and fading.
        /// </summary>
        public void Step(long seconds, int rainDeciMmPerHour, IReadOnlyList<GroundwaterFlux> pumping, IReadOnlyList<GroundwaterFlux> leaks, IReadOnlyList<GroundwaterFlux> sealedM2)
        {
            if (seconds <= 0)
            {
                return;
            }

            // Rain: millimetres fallen this step, as micrometres to keep light rain.
            long rainUm = Math.Max(0, rainDeciMmPerHour) * 100L * seconds / 3600;
            if (rainUm > 0)
            {
                // Water reaching the table on open ground, raised by 1 / specific yield; each cell takes its recharge share.
                m_WetUm += rainUm * 1000 / SpecificYieldPermille;
                if (sealedM2 != null && sealedM2.Count > 0)
                {
                    var sealedArea = new Dictionary<int, long>();
                    foreach (GroundwaterFlux f in sealedM2)
                    {
                        int cell = CellOf(f.X, f.Z);
                        sealedArea.TryGetValue(cell, out long area);
                        sealedArea[cell] = area + f.Amount;
                    }

                    foreach (KeyValuePair<int, long> kv in sealedArea)
                    {
                        long area = Math.Min(CellAreaM2, Math.Max(0, kv.Value));
                        if (area <= 0) continue;
                        Tile t = Activate(TileOf(kv.Key, out int l));
                        long kept = rainUm * area / CellAreaM2 * t.Recharge[l] / 1000;
                        t.Anomaly[l] -= kept * 1000 / SpecificYieldPermille;
                    }
                }
            }

            if (pumping != null)
            {
                foreach (GroundwaterFlux f in pumping)
                {
                    Tile t = Activate(TileOf(CellOf(f.X, f.Z), out int l));
                    long litres = f.Amount * seconds / 1000;
                    t.Anomaly[l] -= litres * 1_000_000 / (CellAreaM2 * SpecificYieldPermille);   // µm of water over the cell, raised by 1 / specific yield
                }
            }

            if (leaks != null)
            {
                foreach (GroundwaterFlux f in leaks)
                {
                    Tile t = Activate(TileOf(CellOf(f.X, f.Z), out int l));
                    long litres = f.Amount * seconds / 1000;
                    t.Pollution[l] += litres * 1_000_000_000 / CellWaterLitres;
                }
            }

            Spread(seconds);
            Revision++;
        }

        /// <summary>
        /// The recharge a drought keeps from the aquifer (issue #351): over
        /// <paramref name="seconds"/>, the rain of <paramref name="deciMmPerHour"/>
        /// that should have fallen and did not. It lowers the map-wide rise from
        /// rain, which may then go below zero: the table falls under its natural
        /// level (scaled by each cell's recharge) and comes back over months
        /// once the rain does.
        /// </summary>
        public void MissRecharge(long seconds, int deciMmPerHour)
        {
            if (seconds <= 0 || deciMmPerHour <= 0) return;
            long missedUm = deciMmPerHour * 100L * seconds / 3600;
            m_WetUm -= missedUm * 1000 / SpecificYieldPermille;
            Revision++;
        }

        void Spread(long seconds)
        {
            // The exchange is explicit: split long steps so no sub-step is longer than a fifth of the time constant.
            long cap = Math.Max(1, LateralSeconds / 5);
            int steps = (int)Math.Clamp((seconds + cap - 1) / cap, 1, MaxSubsteps);
            long lateral = Math.Min(seconds / steps, cap);
            long pollutionLateral = Math.Min(seconds / steps, Math.Max(1, PollutionLateralSeconds / 5));
            for (int s = 0; s < steps && m_Active.Count > 0; s++)
            {
                SpreadIntoNeighbours();
                Exchange(lateral, pollutionLateral);
            }

            long recovery = Math.Min(seconds, RecoverySeconds);
            long decay = Math.Min(seconds, PollutionDecaySeconds);
            m_WetUm -= m_WetUm * recovery / RecoverySeconds;
            for (int k = m_Active.Count - 1; k >= 0; k--)
            {
                Tile t = m_Active[k];
                bool keep = false;
                for (int l = 0; l < TileArea; l++)
                {
                    long a = t.Anomaly[l];
                    a -= a * recovery / RecoverySeconds;
                    t.Anomaly[l] = a;
                    long p = Math.Max(0, t.Pollution[l]);
                    p -= p * decay / PollutionDecaySeconds;
                    t.Pollution[l] = p;
                    keep |= Math.Abs(a) >= ActiveUm || p >= ActivePpb;
                }

                if (!keep)
                {
                    m_Tiles.Remove(t.Index);
                    m_Active.RemoveAt(k);
                }
            }
        }

        /// <summary>Makes the untouched tiles next to a change that reached their edge.</summary>
        void SpreadIntoNeighbours()
        {
            List<int> wanted = null;
            foreach (Tile t in m_Active)
            {
                int tx = t.Index % m_TilesX, tz = t.Index / m_TilesX;
                for (int side = 0; side < 4; side++)
                {
                    int nx = tx + (side == 0 ? -1 : side == 1 ? 1 : 0);
                    int nz = tz + (side == 2 ? -1 : side == 3 ? 1 : 0);
                    if (nx < 0 || nz < 0 || nx >= m_TilesX || nz >= m_TilesZ || m_Tiles.ContainsKey(nz * m_TilesX + nx))
                    {
                        continue;
                    }

                    for (int k = 0; k < TileCells; k++)
                    {
                        int l = side == 0 ? k * TileCells : side == 1 ? k * TileCells + TileCells - 1 : side == 2 ? k : (TileCells - 1) * TileCells + k;
                        if (Math.Abs(t.Anomaly[l]) >= ActiveUm || t.Pollution[l] >= ActivePpb)
                        {
                            (wanted ??= new List<int>()).Add(nz * m_TilesX + nx);
                            break;
                        }
                    }
                }
            }

            if (wanted != null)
            {
                foreach (int index in wanted)
                {
                    Activate(index);
                }
            }
        }

        void Exchange(long lateral, long pollutionLateral)
        {
            foreach (Tile t in m_Active)
            {
                Array.Copy(t.Anomaly, t.NextAnomaly, TileArea);
                Array.Copy(t.Pollution, t.NextPollution, TileArea);
            }

            foreach (Tile t in m_Active)
            {
                int tx = t.Index % m_TilesX, tz = t.Index / m_TilesX;
                m_Tiles.TryGetValue(tz * m_TilesX + tx + 1, out Tile east);
                if (tx + 1 >= m_TilesX) east = null;
                m_Tiles.TryGetValue((tz + 1) * m_TilesX + tx, out Tile south);
                for (int lz = 0; lz < TileCells; lz++)
                {
                    int z = tz * TileCells + lz;
                    if (z >= Height) break;
                    for (int lx = 0; lx < TileCells; lx++)
                    {
                        int x = tx * TileCells + lx;
                        if (x >= Width) break;
                        int l = lz * TileCells + lx;
                        if (x + 1 < Width)
                        {
                            if (lx + 1 < TileCells) Pair(t, l, t, l + 1, lateral, pollutionLateral);
                            else if (east != null) Pair(t, l, east, lz * TileCells, lateral, pollutionLateral);
                        }

                        if (z + 1 < Height)
                        {
                            if (lz + 1 < TileCells) Pair(t, l, t, l + TileCells, lateral, pollutionLateral);
                            else if (south != null) Pair(t, l, south, lx, lateral, pollutionLateral);
                        }
                    }
                }
            }

            foreach (Tile t in m_Active)
            {
                (t.Anomaly, t.NextAnomaly) = (t.NextAnomaly, t.Anomaly);
                (t.Pollution, t.NextPollution) = (t.NextPollution, t.Pollution);
            }
        }

        void Pair(Tile ta, int a, Tile tb, int b, long lateral, long pollutionLateral)
        {
            long flow = (tb.Anomaly[b] - ta.Anomaly[a]) * lateral / LateralSeconds;
            ta.NextAnomaly[a] += flow;
            tb.NextAnomaly[b] -= flow;
            long carried = (tb.Pollution[b] - ta.Pollution[a]) * pollutionLateral / PollutionLateralSeconds;
            ta.NextPollution[a] += carried;
            tb.NextPollution[b] -= carried;
        }

        // ------------------------------------------------------------------ saving

        /// <summary>
        /// Writes what play changed: the grid, the map-wide rain rise, then
        /// each stored tile's table change (micrometres) and pollution.
        /// </summary>
        public void Write(System.IO.BinaryWriter w)
        {
            w.Write(MinX);
            w.Write(MinZ);
            w.Write(CellSizeM);
            w.Write(Width);
            w.Write(Height);
            w.Write(m_WetUm);
            w.Write(m_Active.Count);
            foreach (Tile t in m_Active)
            {
                w.Write(t.Index);
                for (int l = 0; l < TileArea; l++)
                {
                    w.Write(t.Anomaly[l]);
                    w.Write(t.Pollution[l]);
                }
            }
        }

        /// <summary>
        /// Reads what <see cref="Write"/> wrote. False (and the field stays at
        /// natural and clean) if it was saved for another grid; the data is read
        /// to its end either way.
        /// </summary>
        public bool Read(System.IO.BinaryReader r)
        {
            float minX = r.ReadSingle();
            float minZ = r.ReadSingle();
            int cellSize = r.ReadInt32();
            int width = r.ReadInt32();
            int height = r.ReadInt32();
            long wet = r.ReadInt64();
            int tiles = r.ReadInt32();
            bool same = minX == MinX && minZ == MinZ && cellSize == CellSizeM && width == Width && height == Height;
            Resample(m_Geology, true);
            for (int k = 0; k < tiles; k++)
            {
                int index = r.ReadInt32();
                bool ok = same && index >= 0 && index < m_TilesX * m_TilesZ;
                Tile t = ok ? Activate(index) : null;
                for (int l = 0; l < TileArea; l++)
                {
                    long a = r.ReadInt64();
                    long p = r.ReadInt64();
                    if (t != null && Valid(index, l))
                    {
                        t.Anomaly[l] = a;
                        t.Pollution[l] = Math.Max(0, p);
                    }
                }
            }

            if (same)
            {
                m_WetUm = wet;
            }

            Revision++;
            return same;
        }

        /// <summary>
        /// Takes the state of an old coarse grid (saves before the groundwater
        /// was a 64 m layer: tables in micrometres and pollution per cell, cells
        /// covering [min + i * size, min + (i + 1) * size)). Each fine cell takes
        /// the coarse cell it lies in. Only drawdown and pollution come across:
        /// the rise from rain, which fades in months, is let go, so a whole map
        /// of old cells does not become stored tiles.
        /// </summary>
        public void ImportCoarse(float minX, float minZ, int cellSizeM, int width, int height, long[] tableUm, long[] pollutionPpb)
        {
            Resample(m_Geology, true);
            if (tableUm == null || pollutionPpb == null || cellSizeM <= 0 || tableUm.Length < width * height || pollutionPpb.Length < width * height)
            {
                return;
            }

            for (int cz = 0; cz < height; cz++)
            {
                for (int cx = 0; cx < width; cx++)
                {
                    int old = cz * width + cx;
                    float x0 = minX + cx * (float)cellSizeM, z0 = minZ + cz * (float)cellSizeM;
                    SampleAt(x0 + cellSizeM * 0.5f, z0 + cellSizeM * 0.5f, out _, out long natural, out _);
                    long drawdown = Math.Min(0, tableUm[old] - natural * 1000);
                    long pollution = Math.Max(0, pollutionPpb[old]);
                    if (drawdown > -ActiveUm && pollution < ActivePpb)
                    {
                        continue;
                    }

                    int i0 = Math.Max(0, (int)Math.Ceiling((x0 - MinX) / CellSizeM));
                    int i1 = Math.Min(Width - 1, (int)Math.Ceiling((x0 + cellSizeM - MinX) / CellSizeM) - 1);
                    int j0 = Math.Max(0, (int)Math.Ceiling((z0 - MinZ) / CellSizeM));
                    int j1 = Math.Min(Height - 1, (int)Math.Ceiling((z0 + cellSizeM - MinZ) / CellSizeM) - 1);
                    for (int j = j0; j <= j1; j++)
                    {
                        for (int i = i0; i <= i1; i++)
                        {
                            Tile t = Activate(TileOf(j * Width + i, out int l));
                            t.Anomaly[l] = drawdown;
                            t.Pollution[l] = pollution;
                        }
                    }
                }
            }

            Revision++;
        }
    }
}
