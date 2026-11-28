using System;
using System.Collections.Generic;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>Sewage going into a river, lake or the sea at a point: a works' overflow, its treated effluent, a storm outfall.</summary>
    public readonly struct WaterSpill
    {
        public readonly float X, Z;

        /// <summary>Millilitres per second, as raw sewage (treated effluent and storm water count as a small share of their flow).</summary>
        public readonly long MlPerS;

        /// <summary>The flow of the river it goes into, m³/s (issue #393); 0 where not known: the model's <see cref="SurfaceWaterPollution.ReferenceFlowM3PerS"/>.</summary>
        public readonly float RiverM3PerS;

        public WaterSpill(float x, float z, long mlPerS, float riverM3PerS = 0f)
        {
            X = x;
            Z = z;
            MlPerS = mlPerS;
            RiverM3PerS = riverM3PerS;
        }
    }

    /// <summary>
    /// Sewage in the rivers, lakes and sea of the map (issue #114): a saved
    /// number layer (<see cref="LayerName"/>) of parts per million of raw
    /// sewage in the water, in cells of <see cref="CellMetres"/>. Spills go
    /// into the water cell nearest them; each step, flowing water (a cell
    /// whose neighbour's surface is lower) carries half of what it holds one
    /// cell downstream and spreads a little to the sides, still water (lakes,
    /// the sea, level reaches) spreads to its neighbours, cells on the map's
    /// edge let some out of the map, and everything fades (bacteria die,
    /// sunlight, mixing into water the cells do not hold). Land cells hold
    /// nothing. A river's outfall cell settles near the spill over
    /// <see cref="ReferenceFlowM3PerS"/>: 50 L/s of raw sewage is about 1 %.
    /// Effects: water intakes downstream need more treatment and give less
    /// (<see cref="ExtraTreatmentPermille"/>, <see cref="IntakeOutputPermille"/>),
    /// and homes along dirty water lose amenity (<see cref="ShoreNuisancePermille"/>).
    /// Deterministic: fixed iteration, cells visited in a fixed order, no time or random input.
    /// </summary>
    public sealed class SurfaceWaterPollution
    {
        public const string LayerName = "water-pollution";

        /// <summary>Size of a cell, metres: fine enough to find a 10 m stream between samples.</summary>
        public const float CellMetres = 32f;

        /// <summary>Most a cell can hold: undiluted sewage.</summary>
        public const float MaxPpm = 1_000_000f;

        /// <summary>A cell this clean counts as clean.</summary>
        public const float NegligiblePpm = 0.01f;

        /// <summary>Seconds of one transport iteration.</summary>
        public const long IterationSeconds = 300;

        /// <summary>Most iterations in one step (a long pause between solves).</summary>
        public const int MaxIterations = 24;

        /// <summary>A river's flow that dilutes a spill at the outfall where the river's own flow is not known, m³/s.</summary>
        public const float ReferenceFlowM3PerS = 5f;

        /// <summary>Least flow a spill is diluted by, m³/s: a dry stream bed still has some water to mix into.</summary>
        public const float MinDilutionM3PerS = 0.05f;

        /// <summary>The flow that dilutes a spill: its river's (issue #393) when known, else the reference flow.</summary>
        public static float DilutionFlow(in WaterSpill s) =>
            s.RiverM3PerS > 0f ? Math.Max(MinDilutionM3PerS, s.RiverM3PerS) : ReferenceFlowM3PerS;

        /// <summary>Share of a flowing cell's load carried one cell downstream per iteration.</summary>
        public const float MoveShare = 0.5f;

        /// <summary>Share of a flowing cell's load spread to each water neighbour per iteration (across the river, into a lake).</summary>
        public const float FlowingSpread = 0.04f;

        /// <summary>Share of a still cell's load spread to each water neighbour per iteration.</summary>
        public const float StillSpread = 0.2f;

        /// <summary>Share of a still cell on the map's edge let out of the map per iteration (the open sea, the river beyond).</summary>
        public const float EdgeLoss = 0.1f;

        /// <summary>What a flowing cell keeps per iteration (half-life about 5 hours).</summary>
        public const float FlowingKeep = 0.989f;

        /// <summary>What a still cell keeps per iteration (half-life about 3 hours: sunlight, mixing with deeper water).</summary>
        public const float StillKeep = 0.98f;

        /// <summary>A neighbour's surface must be this much lower for the water to flow to it, metres.</summary>
        public const float MinDropM = 0.02f;

        /// <summary>How far from a spill or an intake the water is looked for, metres.</summary>
        public const float ReachM = 96f;

        /// <summary>Above this, unfit for bathing and intakes need more treatment (about the EU's limit for poor bathing water).</summary>
        public const float BathingLimitPpm = 100f;

        /// <summary>Treatment costs twice as much energy and chemicals at this level.</summary>
        public const float HeavyTreatmentPpm = 2_000f;

        /// <summary>An intake shuts at this level: the works cannot make it drinkable.</summary>
        public const float IntakeClosePpm = 20_000f;

        /// <summary>Share of treated effluent that still counts as raw sewage, thousandths.</summary>
        public const int TreatedEffluentPermille = 5;

        /// <summary>Share of storm water that counts as raw sewage (street dirt, misconnections), thousandths.</summary>
        public const int StormWaterPermille = 1;

        /// <summary>How far homes feel dirty water (smell, no swimming, a spoiled view), metres.</summary>
        public const float ShoreReachM = 100f;

        /// <summary>
        /// A spill's ppm over the reference flow, times this, goes in each
        /// iteration: a flowing cell keeps r = keep x (1 - move - 4 x spread) of
        /// what it holds after the spill, so it settles at the spill's ppm when
        /// it takes (1 - r) / r of it each time.
        /// </summary>
        static readonly float InjectScale = (1f - FlowingKeep * (1f - MoveShare - 4f * FlowingSpread)) / (FlowingKeep * (1f - MoveShare - 4f * FlowingSpread));

        readonly Func<float, float, float> m_SurfaceAt;
        readonly Dictionary<int, float> m_Surface = new Dictionary<int, float>();
        readonly Dictionary<int, int> m_Down = new Dictionary<int, int>();

        /// <summary>The cells: parts per million of raw sewage. Saved with the game (<c>core.number-layers</c>).</summary>
        public NumberLayer Layer { get; }

        /// <summary>
        /// The model over <paramref name="layer"/>, reading the water surface
        /// with <paramref name="waterSurfaceAt"/> (x, z to height; NaN where dry).
        /// </summary>
        public SurfaceWaterPollution(NumberLayer layer, Func<float, float, float> waterSurfaceAt)
        {
            Layer = layer ?? throw new ArgumentNullException(nameof(layer));
            m_SurfaceAt = waterSurfaceAt ?? throw new ArgumentNullException(nameof(waterSurfaceAt));
        }

        /// <summary>The layer on a map's set, made if missing.</summary>
        public static NumberLayer LayerOf(NumberLayerSet set) =>
            set.GetOrCreateMetres(LayerName, NumberLayerKind.Saved, CellMetres, 0f, 0f, MaxPpm, NegligiblePpm);

        /// <summary>Forget where the water is (the water changed); read again as needed.</summary>
        public void ForgetWater()
        {
            m_Surface.Clear();
            m_Down.Clear();
        }

        // ---- Where the water is ---------------------------------------------

        int Index(int i, int j) => j * Layer.CellsX + i;

        /// <summary>The water surface over a cell, NaN for land: the mean of nine points across it that are wet.</summary>
        float Surface(int i, int j)
        {
            int key = Index(i, j);
            if (m_Surface.TryGetValue(key, out float s)) return s;
            float cx = Layer.CellX(i), cz = Layer.CellZ(j), step = Layer.CellSize / 3f;
            double sum = 0;
            int wet = 0;
            for (int dz = -1; dz <= 1; dz++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    float w = m_SurfaceAt(cx + dx * step, cz + dz * step);
                    if (float.IsNaN(w)) continue;
                    sum += w;
                    wet++;
                }
            }

            s = wet == 0 ? float.NaN : (float)(sum / wet);
            m_Surface[key] = s;
            return s;
        }

        /// <summary>Whether cell (i, j) is water.</summary>
        public bool IsWater(int i, int j) =>
            i >= 0 && j >= 0 && i < Layer.CellsX && j < Layer.CellsZ && !float.IsNaN(Surface(i, j));

        static readonly int[] s_Di = { 1, -1, 0, 0 };
        static readonly int[] s_Dj = { 0, 0, 1, -1 };

        /// <summary>The neighbour (as a cell index) a water cell flows to, -1 for still water: the lowest whose surface is <see cref="MinDropM"/> lower.</summary>
        int Downstream(int i, int j)
        {
            int key = Index(i, j);
            if (m_Down.TryGetValue(key, out int down)) return down;
            float here = Surface(i, j);
            down = -1;
            float best = here - MinDropM;
            for (int n = 0; n < 4; n++)
            {
                int ni = i + s_Di[n], nj = j + s_Dj[n];
                if (!IsWater(ni, nj)) continue;
                float there = Surface(ni, nj);
                if (there < best)
                {
                    best = there;
                    down = Index(ni, nj);
                }
            }

            m_Down[key] = down;
            return down;
        }

        /// <summary>
        /// The water cell nearest a point within <paramref name="reachM"/>
        /// (rings outwards, each in a fixed order), for a works or an intake
        /// standing on the bank.
        /// </summary>
        public bool TryWaterCell(float x, float z, float reachM, out int i, out int j)
        {
            Layer.CellOf(x, z, out int ci, out int cj);
            int rings = (int)Math.Ceiling(Math.Max(0f, reachM) / Layer.CellSize);
            for (int r = 0; r <= rings; r++)
            {
                int bestI = -1, bestJ = -1;
                float bestD = float.MaxValue;
                for (int dj = -r; dj <= r; dj++)
                {
                    for (int di = -r; di <= r; di++)
                    {
                        if (Math.Max(Math.Abs(di), Math.Abs(dj)) != r) continue;
                        int ni = ci + di, nj = cj + dj;
                        if (!IsWater(ni, nj)) continue;
                        float ex = Layer.CellX(ni) - x, ez = Layer.CellZ(nj) - z;
                        float d = ex * ex + ez * ez;
                        if (d < bestD)
                        {
                            bestD = d;
                            bestI = ni;
                            bestJ = nj;
                        }
                    }
                }

                if (bestI >= 0)
                {
                    i = bestI;
                    j = bestJ;
                    return true;
                }
            }

            i = j = -1;
            return false;
        }

        /// <summary>Raw sewage in the water nearest a point (an intake on the bank), parts per million; 0 when there is no water within reach.</summary>
        public float ConcentrationNear(float x, float z, float reachM = ReachM) =>
            TryWaterCell(x, z, reachM, out int i, out int j) ? Layer.Get(i, j) : 0f;

        // ---- Stepping ---------------------------------------------------------

        /// <summary>
        /// Moves the water on by <paramref name="seconds"/>: whole iterations
        /// of <see cref="IterationSeconds"/> (rounded, at least one), each
        /// taking in the spills, carrying, spreading and fading.
        /// </summary>
        public void Step(long seconds, IReadOnlyList<WaterSpill> spills)
        {
            if (seconds <= 0) return;
            int iterations = (int)Math.Min(MaxIterations, Math.Max(1, (seconds + IterationSeconds / 2) / IterationSeconds));

            // Each spill goes into its water cell, scaled so a river's outfall cell settles at the spill over the river's flow.
            var inject = new List<(int cell, float ppm)>();
            if (spills != null)
            {
                foreach (WaterSpill s in spills)
                {
                    if (s.MlPerS <= 0 || !TryWaterCell(s.X, s.Z, ReachM, out int i, out int j)) continue;
                    inject.Add((Index(i, j), s.MlPerS / DilutionFlow(s) * InjectScale));
                }
            }

            for (int n = 0; n < iterations; n++)
            {
                Iterate(inject);
            }

            Layer.Compact();
            Layer.Flush();
        }

        void Iterate(List<(int cell, float ppm)> inject)
        {
            int cellsX = Layer.CellsX, cellsZ = Layer.CellsZ;
            var order = new List<int>();
            var current = new Dictionary<int, float>();
            for (int tj = 0; tj < Layer.TilesZ; tj++)
            {
                for (int ti = 0; ti < Layer.TilesX; ti++)
                {
                    if (!Layer.HasTile(ti, tj)) continue;
                    int i0 = ti << NumberLayer.TileShift, j0 = tj << NumberLayer.TileShift;
                    int i1 = Math.Min(cellsX, i0 + NumberLayer.TileSize), j1 = Math.Min(cellsZ, j0 + NumberLayer.TileSize);
                    for (int j = j0; j < j1; j++)
                    {
                        for (int i = i0; i < i1; i++)
                        {
                            float v = Layer.Get(i, j);
                            if (v <= 0f) continue;
                            int key = Index(i, j);
                            order.Add(key);
                            current[key] = v;
                        }
                    }
                }
            }

            foreach ((int cell, float ppm) in inject)
            {
                if (current.TryGetValue(cell, out float v)) current[cell] = v + ppm;
                else
                {
                    order.Add(cell);
                    current[cell] = ppm;
                }
            }

            var next = new Dictionary<int, float>();
            var nextOrder = new List<int>();
            void Put(int cell, float amount)
            {
                if (next.TryGetValue(cell, out float had)) next[cell] = had + amount;
                else
                {
                    next[cell] = amount;
                    nextOrder.Add(cell);
                }
            }

            foreach (int key in order)
            {
                int i = key % cellsX, j = key / cellsX;
                if (!IsWater(i, j)) continue; // never on land
                int down = Downstream(i, j);
                bool edge = i == 0 || j == 0 || i == cellsX - 1 || j == cellsZ - 1;
                float v = current[key] * (down >= 0 ? FlowingKeep : StillKeep);
                float stay = v;
                if (down >= 0)
                {
                    float moved = v * MoveShare;
                    Put(down, moved);
                    stay -= moved;
                }
                else if (edge)
                {
                    stay -= v * EdgeLoss;
                }

                float spread = down >= 0 ? FlowingSpread : StillSpread;
                for (int n = 0; n < 4; n++)
                {
                    int ni = i + s_Di[n], nj = j + s_Dj[n];
                    if (!IsWater(ni, nj)) continue;
                    float d = v * spread;
                    Put(Index(ni, nj), d);
                    stay -= d;
                }

                Put(key, stay);
            }

            foreach (int key in order)
            {
                if (!next.ContainsKey(key)) Layer.Set(key % cellsX, key / cellsX, 0f);
            }

            foreach (int key in nextOrder)
            {
                float v = next[key];
                Layer.Set(key % cellsX, key / cellsX, v <= NegligiblePpm ? 0f : v);
            }
        }

        // ---- Reading ------------------------------------------------------------

        /// <summary>Water cells holding at least <paramref name="ppm"/>: centre and level, tiles by Z then X.</summary>
        public IEnumerable<(float x, float z, float ppm)> CellsAbove(float ppm)
        {
            for (int tj = 0; tj < Layer.TilesZ; tj++)
            {
                for (int ti = 0; ti < Layer.TilesX; ti++)
                {
                    if (!Layer.HasTile(ti, tj)) continue;
                    int i0 = ti << NumberLayer.TileShift, j0 = tj << NumberLayer.TileShift;
                    int i1 = Math.Min(Layer.CellsX, i0 + NumberLayer.TileSize), j1 = Math.Min(Layer.CellsZ, j0 + NumberLayer.TileSize);
                    for (int j = j0; j < j1; j++)
                    {
                        for (int i = i0; i < i1; i++)
                        {
                            float v = Layer.Get(i, j);
                            if (v >= ppm && v > 0f) yield return (Layer.CellX(i), Layer.CellZ(j), v);
                        }
                    }
                }
            }
        }

        // ---- Effects ------------------------------------------------------------

        /// <summary>Whether a facility draws its water from a river, lake or the sea (intakes, river works, desalination), so dirty water there reaches it.</summary>
        public static bool IsSurfaceIntake(FacilityType type) =>
            type != null && type.Kind == UtilityKind.Water && type.Role == FacilityRole.Producer && type.WellDepthM <= 0
            && type.Site != SiteRequirement.Anywhere;

        /// <summary>Extra treatment energy and chemicals for an intake drawing water this dirty, thousandths of the usual: 0 up to the bathing limit, 1000 (twice the usual) at <see cref="HeavyTreatmentPpm"/>, at most 2000.</summary>
        public static int ExtraTreatmentPermille(float ppm)
        {
            if (!(ppm > BathingLimitPpm)) return 0;
            double extra = (ppm - BathingLimitPpm) * 1000.0 / (HeavyTreatmentPpm - BathingLimitPpm);
            return (int)Math.Min(2000.0, extra);
        }

        /// <summary>What an intake drawing water this dirty can still give, thousandths: all of it up to <see cref="HeavyTreatmentPpm"/>, falling to nothing at <see cref="IntakeClosePpm"/>.</summary>
        public static int IntakeOutputPermille(float ppm)
        {
            if (!(ppm > HeavyTreatmentPpm)) return 1000;
            if (ppm >= IntakeClosePpm) return 0;
            return (int)(1000.0 - (ppm - HeavyTreatmentPpm) * 1000.0 / (IntakeClosePpm - HeavyTreatmentPpm));
        }

        /// <summary>How much dirty water spoils the shore around it, thousandths (the sanitation field's overflow nuisance): nothing below the bathing limit, 50 at it, all at twenty times it.</summary>
        public static int ShoreNuisancePermille(float ppm)
        {
            if (!(ppm >= BathingLimitPpm)) return 0;
            return (int)Math.Min(1000.0, ppm * 1000.0 / (BathingLimitPpm * 20f));
        }
    }
}
