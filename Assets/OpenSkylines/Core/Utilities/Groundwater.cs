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
    /// The groundwater under the map on a coarse grid (<see cref="CellSizeM"/>):
    /// the water table and how much wastewater is in it, changing as wells
    /// pump, rain recharges and sewage leaks. The natural table comes from the
    /// geology; this field only keeps what play changes.
    ///
    /// <list type="bullet">
    /// <item>Rain on unsealed ground recharges the aquifer (specific yield
    /// 15 %: 1 mm of water raises the table about 7 mm).</item>
    /// <item>Wells lower the table in their cell; the difference from the
    /// natural table spreads to neighbouring cells over weeks and fades over
    /// months, as the aquifer refills from around and drains to rivers.</item>
    /// <item>Sewage that has nowhere to go (no sewer, or backing up) soaks into
    /// the ground. Pollution is kept as parts per billion of wastewater in the
    /// cell's water, spreads slowly and halves every two years.</item>
    /// </list>
    ///
    /// Integer only (the table in micrometres), so every machine agrees.
    /// </summary>
    public sealed class GroundwaterField
    {
        public const int CellSizeM = 500;
        public const long CellAreaM2 = (long)CellSizeM * CellSizeM;

        /// <summary>Share of the ground's volume that drains when the table falls, thousandths.</summary>
        public const int SpecificYieldPermille = 150;

        /// <summary>Water held in a cell's aquifer that pollution mixes into, litres (20 m saturated, 25 % porosity).</summary>
        public const long CellWaterLitres = CellAreaM2 * 20 * 250;

        /// <summary>How long the table takes to recover most of a drawdown towards the natural level (time constant).</summary>
        public const long RecoverySeconds = 120L * 86_400;

        /// <summary>Time constant of the exchange of drawdown or rise between neighbouring cells.</summary>
        public const long LateralSeconds = 20L * 86_400;

        /// <summary>Time constant of pollution spreading between neighbouring cells.</summary>
        public const long PollutionLateralSeconds = 180L * 86_400;

        /// <summary>Pollution halves in two years (time constant = half-life / ln 2).</summary>
        public const long PollutionDecaySeconds = 91_000_000;

        /// <summary>Wastewater share above which wells need extra treatment and give less, parts per billion (0.2 %).</summary>
        public const long PollutionLimitPpb = 2_000_000;

        /// <summary>Wastewater share at which wells are shut, parts per billion (1 %).</summary>
        public const long PollutionClosePpb = 10_000_000;

        /// <summary>A borehole's pump sits this far above its bottom, millimetres.</summary>
        public const long PumpAboveBottomMm = 10_000;

        public readonly float MinX;
        public readonly float MinZ;
        public readonly int Width;
        public readonly int Height;

        readonly long[] m_GroundMm;
        readonly long[] m_NaturalMm;
        readonly int[] m_RechargePermille;
        readonly long[] m_TableUm;
        readonly long[] m_PollutionPpb;

        public int Cells => Width * Height;

        /// <summary>Changes after every step, so views know to refresh.</summary>
        public uint Revision { get; private set; }

        GroundwaterField(float minX, float minZ, int width, int height)
        {
            MinX = minX;
            MinZ = minZ;
            Width = Math.Max(1, width);
            Height = Math.Max(1, height);
            int n = Width * Height;
            m_GroundMm = new long[n];
            m_NaturalMm = new long[n];
            m_RechargePermille = new int[n];
            m_TableUm = new long[n];
            m_PollutionPpb = new long[n];
        }

        /// <summary>A field covering a rectangle of the map, at the natural water table and clean.</summary>
        public static GroundwaterField Create(float minX, float minZ, float sizeX, float sizeZ, IGroundwaterGeology geology)
        {
            int w = (int)Math.Ceiling(Math.Max(1f, sizeX) / CellSizeM);
            int h = (int)Math.Ceiling(Math.Max(1f, sizeZ) / CellSizeM);
            var field = new GroundwaterField(minX, minZ, w, h);
            field.Resample(geology, true);
            return field;
        }

        /// <summary>Reads the ground and the natural table again (the geology changed); with <paramref name="reset"/>, back to natural and clean.</summary>
        public void Resample(IGroundwaterGeology geology, bool reset = false)
        {
            for (int i = 0; i < Cells; i++)
            {
                (float x, float z) = CentreOf(i);
                long natural = geology.NaturalTableMm(x, z);
                long anomaly = reset ? 0 : m_TableUm[i] - m_NaturalMm[i] * 1000;
                m_GroundMm[i] = geology.GroundMm(x, z);
                m_NaturalMm[i] = Math.Min(natural, m_GroundMm[i]);
                m_RechargePermille[i] = Math.Clamp(geology.RechargePermille(x, z), 0, 1000);
                m_TableUm[i] = Math.Min(m_GroundMm[i] * 1000, m_NaturalMm[i] * 1000 + anomaly);
                if (reset)
                {
                    m_PollutionPpb[i] = 0;
                }
            }

            Revision++;
        }

        public int CellOf(float x, float z)
        {
            int cx = Math.Clamp((int)Math.Floor((x - MinX) / CellSizeM), 0, Width - 1);
            int cz = Math.Clamp((int)Math.Floor((z - MinZ) / CellSizeM), 0, Height - 1);
            return cz * Width + cx;
        }

        public (float x, float z) CentreOf(int cell) =>
            (MinX + (cell % Width + 0.5f) * CellSizeM, MinZ + (cell / Width + 0.5f) * CellSizeM);

        public long GroundMm(int cell) => m_GroundMm[cell];
        public long NaturalTableMm(int cell) => m_NaturalMm[cell];
        public long TableMm(int cell) => m_TableUm[cell] / 1000;

        /// <summary>Depth from the ground down to the water table, millimetres (0 when the ground is waterlogged).</summary>
        public long DepthMm(int cell) => Math.Max(0, m_GroundMm[cell] - TableMm(cell));

        /// <summary>How far play has lowered (negative) or raised the table, millimetres.</summary>
        public long ChangeMm(int cell) => TableMm(cell) - m_NaturalMm[cell];

        public long PollutionPpb(int cell) => m_PollutionPpb[cell];

        /// <summary>
        /// What a well here can give now, millilitres per second: its rating,
        /// or what the ground yields if less, scaled down as the table drops
        /// towards the pump and as pollution needs more treatment.
        /// </summary>
        public long WellCapacity(IGroundwaterGeology geology, float x, float z, int depthM, int boreholes, long rating, out WellState state)
        {
            int cell = CellOf(x, z);
            long yield = Math.Min(rating, geology.BoreholeYieldMlPerS(x, z, depthM) * Math.Max(1, boreholes));
            long pump = m_GroundMm[cell] - depthM * 1000L + PumpAboveBottomMm;
            long natural = Math.Max(m_NaturalMm[cell], pump + 1);
            long table = TableMm(cell);
            if (table <= pump || yield <= 0)
            {
                state = WellState.Dry;
                return 0;
            }

            long waterPermille = Math.Min(1000, (table - pump) * 1000 / (natural - pump));
            long pollution = m_PollutionPpb[cell];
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

            int n = Cells;
            var sealedArea = new long[n];
            if (sealedM2 != null)
            {
                foreach (GroundwaterFlux f in sealedM2)
                {
                    sealedArea[CellOf(f.X, f.Z)] += f.Amount;
                }
            }

            // Rain: millimetres fallen this step, as micrometres to keep light rain.
            long rainUm = Math.Max(0, rainDeciMmPerHour) * 100L * seconds / 3600;
            if (rainUm > 0)
            {
                for (int i = 0; i < n; i++)
                {
                    long open = Math.Max(0, CellAreaM2 - sealedArea[i]);
                    // Water reaching the table, as micrometres over the whole cell, then raised by 1 / specific yield.
                    long recharged = rainUm * open / CellAreaM2 * m_RechargePermille[i] / 1000;
                    m_TableUm[i] += recharged * 1000 / SpecificYieldPermille;
                }
            }

            if (pumping != null)
            {
                foreach (GroundwaterFlux f in pumping)
                {
                    int i = CellOf(f.X, f.Z);
                    long litres = f.Amount * seconds / 1000;
                    m_TableUm[i] -= litres * 1_000_000 / (CellAreaM2 * SpecificYieldPermille);   // µm of water over the cell, raised by 1 / specific yield
                }
            }

            if (leaks != null)
            {
                foreach (GroundwaterFlux f in leaks)
                {
                    int i = CellOf(f.X, f.Z);
                    long litres = f.Amount * seconds / 1000;
                    m_PollutionPpb[i] += litres * 1_000_000_000 / CellWaterLitres;
                }
            }

            Spread(seconds);
            Revision++;
        }

        void Spread(long seconds)
        {
            int n = Cells;
            var anomaly = new long[n];
            for (int i = 0; i < n; i++)
            {
                anomaly[i] = m_TableUm[i] - m_NaturalMm[i] * 1000;
            }

            var nextAnomaly = (long[])anomaly.Clone();
            var nextPollution = (long[])m_PollutionPpb.Clone();
            long lateral = Math.Min(seconds, LateralSeconds / 5);
            long pollutionLateral = Math.Min(seconds, PollutionLateralSeconds / 5);
            for (int z = 0; z < Height; z++)
            {
                for (int x = 0; x < Width; x++)
                {
                    int i = z * Width + x;
                    if (x + 1 < Width)
                    {
                        Exchange(anomaly, nextAnomaly, i, i + 1, lateral, LateralSeconds);
                        Exchange(m_PollutionPpb, nextPollution, i, i + 1, pollutionLateral, PollutionLateralSeconds);
                    }

                    if (z + 1 < Height)
                    {
                        Exchange(anomaly, nextAnomaly, i, i + Width, lateral, LateralSeconds);
                        Exchange(m_PollutionPpb, nextPollution, i, i + Width, pollutionLateral, PollutionLateralSeconds);
                    }
                }
            }

            long recovery = Math.Min(seconds, RecoverySeconds);
            long decay = Math.Min(seconds, PollutionDecaySeconds);
            for (int i = 0; i < n; i++)
            {
                long a = nextAnomaly[i];
                a -= a * recovery / RecoverySeconds;
                m_TableUm[i] = Math.Min(m_GroundMm[i] * 1000, m_NaturalMm[i] * 1000 + a);

                long p = Math.Max(0, nextPollution[i]);
                m_PollutionPpb[i] = p - p * decay / PollutionDecaySeconds;
            }
        }

        static void Exchange(long[] from, long[] to, int a, int b, long seconds, long timeConstant)
        {
            long flow = (from[b] - from[a]) * seconds / timeConstant;
            to[a] += flow;
            to[b] -= flow;
        }

        // ------------------------------------------------------------------ saving

        /// <summary>The state play changed: the table (micrometres) and pollution of every cell.</summary>
        public void Export(out long[] tableUm, out long[] pollutionPpb)
        {
            tableUm = (long[])m_TableUm.Clone();
            pollutionPpb = (long[])m_PollutionPpb.Clone();
        }

        /// <summary>Puts back a saved state; false (and nothing changes) if it was saved for another grid.</summary>
        public bool Import(long[] tableUm, long[] pollutionPpb)
        {
            if (tableUm == null || pollutionPpb == null || tableUm.Length != Cells || pollutionPpb.Length != Cells)
            {
                return false;
            }

            for (int i = 0; i < Cells; i++)
            {
                m_TableUm[i] = Math.Min(m_GroundMm[i] * 1000, tableUm[i]);
                m_PollutionPpb[i] = Math.Max(0, pollutionPpb[i]);
            }

            Revision++;
            return true;
        }
    }
}
