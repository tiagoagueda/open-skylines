using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Disasters
{
    /// <summary>
    /// Eruptions by their size on the Volcanic Explosivity Index (issue #354):
    /// VEI 0 is a gentle Hawaiian lava fountain, VEI 4 a Plinian blast like
    /// Eyjafjallajökull 2010 (VEI 4, with the airspace of Europe shut) or
    /// Cumbre Vieja on La Palma 2021 (VEI 3, three months of lava). What
    /// each size does here: how long the unrest warns of it, how long it
    /// erupts, how much lava it pours, how high its ash column goes, how far
    /// and how thick its ash falls, and how far out the evacuation zone
    /// reaches. Figures from the Smithsonian's Global Volcanism Program (the
    /// shares of eruptions by VEI), the USGS volcano alert levels and the
    /// lava rates of recent basaltic eruptions, rounded and shortened for
    /// play (a real eruption can go on for months).
    /// </summary>
    public static class VolcanoScale
    {
        /// <summary>The largest size the game makes, VEI 4 (bigger ones are once in centuries anywhere).</summary>
        public const int MaxVei = 4;

        // The share of eruptions of each VEI (GVP, Holocene eruptions with a known VEI, the top folded into 4).
        static readonly double[] s_Share = { 0.12, 0.30, 0.43, 0.11, 0.04 };

        // Days of unrest (swarms of small quakes, the ground rising, gas) before it erupts: the warning a monitored volcano gives.
        static readonly double[] s_UnrestDays = { 2, 4, 7, 12, 20 };

        // Days it erupts for (shortened for play).
        static readonly double[] s_EruptionDays = { 4, 6, 9, 14, 10 };

        // Mean lava out of the vent while it erupts, m³/s (basaltic eruptions: Kīlauea, Holuhraun, Cumbre Vieja; explosive ones pour less).
        static readonly double[] s_LavaM3s = { 4, 6, 9, 12, 5 };

        // Height of the ash column above the vent, km.
        static readonly double[] s_ColumnKm = { 0.3, 1, 3, 8, 15 };

        // Ash falling right by the vent at the height of the eruption, mm an hour.
        static readonly double[] s_AshPeakMmH = { 0.02, 0.3, 1.5, 5, 12 };

        // How far downwind the ash falls thick enough to count, km.
        static readonly double[] s_AshReachKm = { 1, 4, 10, 25, 50 };

        // Radius of the evacuation zone around the vent, km (civil protection plans: Etna, La Palma, the Azores).
        static readonly double[] s_EvacuationKm = { 1.5, 2, 3.5, 6, 10 };

        public static int Clamp(int vei) => vei < 0 ? 0 : vei > MaxVei ? MaxVei : vei;

        /// <summary>The share of eruptions of a size.</summary>
        public static double Share(int vei) => s_Share[Clamp(vei)];

        public static double UnrestDays(int vei) => s_UnrestDays[Clamp(vei)];

        public static double EruptionDays(int vei) => s_EruptionDays[Clamp(vei)];

        public static double LavaM3s(int vei) => s_LavaM3s[Clamp(vei)];

        public static double ColumnKm(int vei) => s_ColumnKm[Clamp(vei)];

        public static double AshPeakMmH(int vei) => s_AshPeakMmH[Clamp(vei)];

        public static double AshReachKm(int vei) => s_AshReachKm[Clamp(vei)];

        public static double EvacuationKm(int vei) => s_EvacuationKm[Clamp(vei)];

        /// <summary>VEI 3 and up throw ash high enough to shut the region's airspace while they erupt (as in 2010).</summary>
        public static bool ClosesAirspace(int vei) => Clamp(vei) >= 3;

        /// <summary>
        /// The size a severity (0 to 1, <see cref="DisasterKind.DrawSeverity"/>)
        /// stands for: the severity is read as a place in the shares, small
        /// ones first, so a uniform severity gives sizes at their real shares.
        /// </summary>
        public static int VeiOf(double severity)
        {
            if (!(severity > 0)) return 0;
            double u = 0;
            for (int v = 0; v < MaxVei; v++)
            {
                u += s_Share[v];
                if (severity < u) return v;
            }

            return MaxVei;
        }

        /// <summary>The middle of a size's span of severities (god mode asks for a size, the scheduler for a severity).</summary>
        public static double SeverityOf(int vei)
        {
            vei = Clamp(vei);
            double lo = 0;
            for (int v = 0; v < vei; v++) lo += s_Share[v];
            return lo + s_Share[vei] * 0.5;
        }
    }

    /// <summary>The volcano alert levels (the USGS and Civil Protection colours), raised as the unrest grows.</summary>
    public enum VolcanoAlert : byte
    {
        /// <summary>Green: at rest.</summary>
        Normal = 0,

        /// <summary>Yellow: unrest above its background (quakes, the ground swelling).</summary>
        Advisory = 1,

        /// <summary>Orange: the unrest is growing, an eruption is likely; get ready to leave.</summary>
        Watch = 2,

        /// <summary>Red: erupting or about to: leave the zone.</summary>
        Warning = 3,
    }

    /// <summary>Where an eruption is in its life.</summary>
    public enum VolcanoStage : byte
    {
        /// <summary>Unrest: quakes and swelling, no eruption yet.</summary>
        Unrest = 0,

        /// <summary>Erupting at full strength.</summary>
        Erupting = 1,

        /// <summary>The last part of the eruption: lava and ash slow down.</summary>
        Waning = 2,

        /// <summary>The eruption has stopped: the lava cools and the ash is cleared.</summary>
        Ended = 3,
    }

    /// <summary>What happened in an eruption's step, for the notices.</summary>
    public enum VolcanoEventKind : byte
    {
        /// <summary>The alert level went up (<see cref="VolcanoEvent.Alert"/>).</summary>
        AlertRaised,

        /// <summary>It began to erupt.</summary>
        EruptionBegan,

        /// <summary>The eruption is slowing down.</summary>
        Waning,

        /// <summary>It stopped erupting.</summary>
        EruptionEnded,
    }

    public struct VolcanoEvent
    {
        public VolcanoEventKind Kind;
        public VolcanoAlert Alert;
        public long AtMs;
    }

    /// <summary>
    /// The lava of one eruption (issue #354): a square grid of
    /// <see cref="CellM"/> cells centred on the vent, each with the ground it
    /// started on, the molten lava on it and the lava that has set. A simple
    /// cellular automaton of the kind volcanologists use for lava hazard maps
    /// (MAGFLOW, Del Negro and others 2008; SCIARA): lava is poured into the
    /// vent's cell; a cell whose molten lava is thicker than the
    /// <see cref="YieldM"/> a basaltic flow holds by itself passes some of
    /// the rest to its four neighbours in proportion to how much lower their
    /// surface is; molten lava sets over days (thin lava fast). The set and
    /// molten lava together raise the ground (the session writes it into the
    /// terrain). Deterministic: cells in index order, only +, -, x and / on floats.
    /// </summary>
    public sealed class LavaField
    {
        /// <summary>Cell side, metres.</summary>
        public const float CellM = 25f;

        /// <summary>Cells a side (4.8 km): lava that would leave the grid stops at its edge.</summary>
        public const int Size = 192;

        /// <summary>Molten lava a cell holds without flowing on, metres (a basaltic flow front is a metre or two thick).</summary>
        public const float YieldM = 1.0f;

        /// <summary>Lava this thick or more (set and molten) buries what stands on the cell, metres.</summary>
        public const float BuriesM = 0.75f;

        /// <summary>Seconds for a cell to pass on its spare molten lava (sets how fast a front moves: about 25 m in 5 minutes on a slope).</summary>
        public const float FlowSeconds = 300f;

        /// <summary>Longest sub-step, seconds.</summary>
        public const float MaxStepSeconds = 120f;

        /// <summary>Seconds for molten lava thicker than <see cref="YieldM"/> to set (a crust grows over days).</summary>
        public const float SetSeconds = 4f * 86_400f;

        /// <summary>Seconds for a thin skin of molten lava (below <see cref="YieldM"/>) to set.</summary>
        public const float ThinSetSeconds = 6f * 3_600f;

        /// <summary>The corner of the grid (its cell (0, 0)'s low corner), metres.</summary>
        public readonly float OriginX, OriginZ;

        readonly float[] m_Ground = new float[Size * Size];
        readonly float[] m_Molten = new float[Size * Size];
        readonly float[] m_Solid = new float[Size * Size];
        readonly float[] m_Applied = new float[Size * Size];
        readonly float[] m_Flow = new float[Size * Size];
        readonly bool[] m_Buried = new bool[Size * Size];
        readonly List<int> m_NewlyBuried = new List<int>();
        int m_MinI = Size, m_MinJ = Size, m_MaxI = -1, m_MaxJ = -1;

        /// <summary>The vent's cell.</summary>
        public readonly int VentI, VentJ;

        /// <summary>Lava poured so far, m³.</summary>
        public double PouredM3;

        /// <summary>A field around a vent; the ground of each cell from <paramref name="ground"/> (x, z of its centre).</summary>
        public LavaField(float ventX, float ventZ, Func<float, float, float> ground)
        {
            OriginX = ventX - Size * 0.5f * CellM;
            OriginZ = ventZ - Size * 0.5f * CellM;
            VentI = VentJ = Size / 2;
            if (ground == null) return;
            for (int j = 0; j < Size; j++)
            {
                for (int i = 0; i < Size; i++)
                {
                    float g = ground(CentreX(i), CentreZ(j));
                    m_Ground[j * Size + i] = float.IsNaN(g) ? 0f : g;
                }
            }
        }

        LavaField(float originX, float originZ)
        {
            OriginX = originX;
            OriginZ = originZ;
            VentI = VentJ = Size / 2;
        }

        public float CentreX(int i) => OriginX + (i + 0.5f) * CellM;

        public float CentreZ(int j) => OriginZ + (j + 0.5f) * CellM;

        public float VentX => CentreX(VentI);

        public float VentZ => CentreZ(VentJ);

        /// <summary>The cell holding a point, or false off the grid.</summary>
        public bool CellOf(float x, float z, out int i, out int j)
        {
            float fi = (x - OriginX) / CellM, fj = (z - OriginZ) / CellM;
            i = (int)Math.Floor(fi);
            j = (int)Math.Floor(fj);
            return fi >= 0 && fj >= 0 && i < Size && j < Size;
        }

        public float GroundOf(int i, int j) => In(i, j) ? m_Ground[j * Size + i] : float.NaN;

        public float MoltenOf(int i, int j) => In(i, j) ? m_Molten[j * Size + i] : 0f;

        public float SolidOf(int i, int j) => In(i, j) ? m_Solid[j * Size + i] : 0f;

        /// <summary>Lava (set and molten) on a cell, metres.</summary>
        public float ThicknessOf(int i, int j) => In(i, j) ? m_Solid[j * Size + i] + m_Molten[j * Size + i] : 0f;

        /// <summary>Lava (set and molten) at a point, metres; 0 off the grid.</summary>
        public float ThicknessAt(float x, float z) => CellOf(x, z, out int i, out int j) ? ThicknessOf(i, j) : 0f;

        /// <summary>Molten lava at a point, metres.</summary>
        public float MoltenAt(float x, float z) => CellOf(x, z, out int i, out int j) ? MoltenOf(i, j) : 0f;

        /// <summary>Whether lava has buried a point (<see cref="BuriesM"/>).</summary>
        public bool BuriedAt(float x, float z) => CellOf(x, z, out int i, out int j) && m_Buried[j * Size + i];

        /// <summary>What of a cell's lava has been written into the terrain so far, metres (the session keeps it).</summary>
        public float AppliedOf(int i, int j) => In(i, j) ? m_Applied[j * Size + i] : 0f;

        public void SetApplied(int i, int j, float metres)
        {
            if (In(i, j)) m_Applied[j * Size + i] = metres;
        }

        /// <summary>Cells lava reached, the box holding them (empty when MaxI &lt; MinI).</summary>
        public int MinI => m_MinI;
        public int MinJ => m_MinJ;
        public int MaxI => m_MaxI;
        public int MaxJ => m_MaxJ;

        /// <summary>Cells lava buried since <see cref="TakeNewlyBuried"/> was last called, as j × Size + i, in order.</summary>
        public List<int> TakeNewlyBuried()
        {
            var taken = new List<int>(m_NewlyBuried);
            m_NewlyBuried.Clear();
            return taken;
        }

        /// <summary>Cells with lava on them.</summary>
        public int CoveredCells
        {
            get
            {
                int n = 0;
                for (int j = Math.Max(0, m_MinJ); j <= m_MaxJ; j++)
                {
                    for (int i = Math.Max(0, m_MinI); i <= m_MaxI; i++)
                    {
                        if (m_Solid[j * Size + i] + m_Molten[j * Size + i] > 0.01f) n++;
                    }
                }

                return n;
            }
        }

        /// <summary>The area lava covers, m².</summary>
        public double CoveredM2 => CoveredCells * (double)CellM * CellM;

        /// <summary>Molten lava on the whole field, m³.</summary>
        public double MoltenM3
        {
            get
            {
                double sum = 0;
                for (int j = Math.Max(0, m_MinJ); j <= m_MaxJ; j++)
                {
                    for (int i = Math.Max(0, m_MinI); i <= m_MaxI; i++) sum += m_Molten[j * Size + i];
                }

                return sum * CellM * CellM;
            }
        }

        static bool In(int i, int j) => (uint)i < Size && (uint)j < Size;

        /// <summary>
        /// Runs <paramref name="seconds"/> of the lava: <paramref name="ventM3s"/>
        /// poured into the vent (0 once it stops), flowing and setting, in
        /// sub-steps of at most <see cref="MaxStepSeconds"/>.
        /// </summary>
        public void Step(double seconds, double ventM3s)
        {
            if (!(seconds > 0)) return;
            int steps = (int)Math.Ceiling(seconds / MaxStepSeconds);
            float dt = (float)(seconds / steps);
            float pour = ventM3s > 0 ? (float)(ventM3s * dt / (CellM * CellM)) : 0f;
            for (int s = 0; s < steps; s++)
            {
                if (pour > 0)
                {
                    m_Molten[VentJ * Size + VentI] += pour;
                    PouredM3 += pour * (double)CellM * CellM;
                    Grow(VentI, VentJ);
                }

                Flow(dt);
                Set(dt);
            }
        }

        void Grow(int i, int j)
        {
            if (i < m_MinI) m_MinI = i;
            if (j < m_MinJ) m_MinJ = j;
            if (i > m_MaxI) m_MaxI = i;
            if (j > m_MaxJ) m_MaxJ = j;
        }

        float Surface(int k) => m_Ground[k] + m_Solid[k] + m_Molten[k];

        void Flow(float dt)
        {
            if (m_MaxI < m_MinI) return;
            float share = Math.Min(0.5f, dt / FlowSeconds);
            int i0 = Math.Max(0, m_MinI - 1), j0 = Math.Max(0, m_MinJ - 1);
            int i1 = Math.Min(Size - 1, m_MaxI + 1), j1 = Math.Min(Size - 1, m_MaxJ + 1);
            for (int j = j0; j <= j1; j++)
            {
                for (int i = i0; i <= i1; i++) m_Flow[j * Size + i] = 0f;
            }

            for (int j = Math.Max(0, m_MinJ); j <= m_MaxJ; j++)
            {
                for (int i = Math.Max(0, m_MinI); i <= m_MaxI; i++)
                {
                    int k = j * Size + i;
                    float spare = m_Molten[k] - YieldM;
                    if (!(spare > 0f)) continue;
                    float s = Surface(k);
                    float dW = i > 0 ? s - Surface(k - 1) : 0f;
                    float dE = i < Size - 1 ? s - Surface(k + 1) : 0f;
                    float dS = j > 0 ? s - Surface(k - Size) : 0f;
                    float dN = j < Size - 1 ? s - Surface(k + Size) : 0f;
                    float sum = 0f, most = 0f;
                    if (dW > 0f) { sum += dW; most = Math.Max(most, dW); }
                    if (dE > 0f) { sum += dE; most = Math.Max(most, dE); }
                    if (dS > 0f) { sum += dS; most = Math.Max(most, dS); }
                    if (dN > 0f) { sum += dN; most = Math.Max(most, dN); }
                    if (!(sum > 0f)) continue;

                    // Never more than levels the surfaces out: half the steepest drop.
                    float moved = Math.Min(spare * share, most * 0.5f);
                    if (!(moved > 0f)) continue;
                    m_Flow[k] -= moved;
                    if (dW > 0f) m_Flow[k - 1] += moved * dW / sum;
                    if (dE > 0f) m_Flow[k + 1] += moved * dE / sum;
                    if (dS > 0f) m_Flow[k - Size] += moved * dS / sum;
                    if (dN > 0f) m_Flow[k + Size] += moved * dN / sum;
                }
            }

            for (int j = j0; j <= j1; j++)
            {
                for (int i = i0; i <= i1; i++)
                {
                    int k = j * Size + i;
                    float f = m_Flow[k];
                    if (f == 0f) continue;
                    float m = m_Molten[k] + f;
                    m_Molten[k] = m > 0f ? m : 0f;
                    if (m > 0f) Grow(i, j);
                }
            }
        }

        void Set(float dt)
        {
            if (m_MaxI < m_MinI) return;
            float thick = Math.Min(1f, dt / SetSeconds), thin = Math.Min(1f, dt / ThinSetSeconds);
            for (int j = Math.Max(0, m_MinJ); j <= m_MaxJ; j++)
            {
                for (int i = Math.Max(0, m_MinI); i <= m_MaxI; i++)
                {
                    int k = j * Size + i;
                    float m = m_Molten[k];
                    if (m > 0f)
                    {
                        float set = m > YieldM ? m * thick : m * thin;
                        if (m < 0.001f) set = m;
                        m_Molten[k] = m - set;
                        m_Solid[k] += set;
                    }

                    if (!m_Buried[k] && m_Solid[k] + m_Molten[k] >= BuriesM)
                    {
                        m_Buried[k] = true;
                        m_NewlyBuried.Add(k);
                    }
                }
            }
        }

        // ------------------------------------------------------------------ saving

        public void Write(BinaryWriter w)
        {
            w.Write(OriginX);
            w.Write(OriginZ);
            w.Write(PouredM3);
            w.Write(m_MinI);
            w.Write(m_MinJ);
            w.Write(m_MaxI);
            w.Write(m_MaxJ);
            for (int k = 0; k < m_Ground.Length; k++) w.Write(m_Ground[k]);
            // Lava is only inside the box.
            for (int j = Math.Max(0, m_MinJ); j <= m_MaxJ; j++)
            {
                for (int i = Math.Max(0, m_MinI); i <= m_MaxI; i++)
                {
                    int k = j * Size + i;
                    w.Write(m_Molten[k]);
                    w.Write(m_Solid[k]);
                    w.Write(m_Applied[k]);
                    w.Write(m_Buried[k]);
                }
            }

            w.Write(m_NewlyBuried.Count);
            foreach (int k in m_NewlyBuried) w.Write(k);
        }

        public static LavaField Read(BinaryReader r)
        {
            var f = new LavaField(r.ReadSingle(), r.ReadSingle());
            f.PouredM3 = r.ReadDouble();
            f.m_MinI = r.ReadInt32();
            f.m_MinJ = r.ReadInt32();
            f.m_MaxI = r.ReadInt32();
            f.m_MaxJ = r.ReadInt32();
            for (int k = 0; k < f.m_Ground.Length; k++) f.m_Ground[k] = r.ReadSingle();
            for (int j = Math.Max(0, f.m_MinJ); j <= f.m_MaxJ; j++)
            {
                for (int i = Math.Max(0, f.m_MinI); i <= f.m_MaxI; i++)
                {
                    int k = j * Size + i;
                    f.m_Molten[k] = r.ReadSingle();
                    f.m_Solid[k] = r.ReadSingle();
                    f.m_Applied[k] = r.ReadSingle();
                    f.m_Buried[k] = r.ReadBoolean();
                }
            }

            int n = r.ReadInt32();
            for (int q = 0; q < n; q++) f.m_NewlyBuried.Add(r.ReadInt32());
            return f;
        }
    }

    /// <summary>
    /// Where an eruption's ash falls and how thick (issue #354): a simple
    /// tephra-fall footprint (after the advection-diffusion models of
    /// Suzuki 1983 and Tephra2, much reduced) of a near-vent fall all round
    /// and a plume stretched downwind that widens and thins with distance,
    /// longer in a stronger wind. Ash in the air near the ground is fine
    /// particles too, so it is added to the air pollution field; ash in the
    /// air at an airport shuts it. Deterministic: only +, -, x and /.
    /// </summary>
    public static class VolcanicAsh
    {
        /// <summary>The ash deposit layer's name: millimetres of ash on the ground, 0 and up. Saved with the number layers.</summary>
        public const string LayerName = "volcanic-ash";

        /// <summary>Cell size asked for, metres.</summary>
        public const float CellMetres = 64f;

        /// <summary>The deepest ash the layer holds, mm.</summary>
        public const float MaxMm = 2_000f;

        /// <summary>Less than this much ash an hour is none, mm.</summary>
        public const float NegligibleMmH = 0.001f;

        /// <summary>µg/m³ of fine particles near the ground for each mm an hour of ash falling (heavy ash fall is thousands).</summary>
        public const float AirPerMmH = 400f;

        /// <summary>Ash falling at an airport from this rate up shuts it (ash in the air ruins jet engines), mm an hour.</summary>
        public const float AirportClosesMmH = 0.005f;

        /// <summary>Ash this deep on the runways shuts an airport until it is swept, mm.</summary>
        public const float AirportClosesMm = 1f;

        /// <summary>Ash this deep damages roofs (wet ash weighs 1 000 to 2 000 kg/m³: 100 mm is 100 to 200 kg/m²), mm.</summary>
        public const float RoofDamageMm = 100f;

        /// <summary>Ash this deep brings ordinary roofs down, mm (Pinatubo 1991, Rabaul 1994).</summary>
        public const float RoofCollapseMm = 300f;

        /// <summary>
        /// How hard ash past <see cref="RoofDamageMm"/> hits a building, thousandths
        /// (the damage model then scales it by a building's vulnerability to ash).
        /// </summary>
        public const int RoofDamagePermille = 250;

        /// <summary>
        /// Ash on the ground kept from one hour to the next: half washed,
        /// blown and swept away in about two weeks.
        /// </summary>
        public const float KeepPerHour = 0.99794f;

        /// <summary>The same in an hour of rain (ash turns to mud and runs off): half in about two days.</summary>
        public const float KeepPerRainyHour = 0.98566f;

        /// <summary>The deposit layer, made empty when there is none. Ask with these settings every time.</summary>
        public static Terrain.Layers.NumberLayer Layer(Terrain.Layers.NumberLayerSet layers) => layers?.GetOrCreateMetres(
            LayerName, Terrain.Layers.NumberLayerKind.Saved, CellMetres, baseline: 0f, min: 0f, max: MaxMm, negligible: 0.01f);

        /// <summary>
        /// Ash falling at an offset (<paramref name="dx"/>, <paramref name="dz"/>)
        /// from the vent, mm an hour, from an eruption of size <paramref name="vei"/>
        /// at <paramref name="strength"/> (1 at its height, falling to 0 as it
        /// wanes) in a wind of <paramref name="windSpeed"/> m/s blowing
        /// towards (<paramref name="downwindX"/>, <paramref name="downwindZ"/>), a unit vector.
        /// </summary>
        public static float FallMmH(int vei, float strength, float dx, float dz, float downwindX, float downwindZ, float windSpeed)
        {
            if (!(strength > 0f)) return 0f;
            float peak = (float)VolcanoScale.AshPeakMmH(vei) * Math.Min(1f, strength);
            float near = 200f + 250f * VolcanoScale.Clamp(vei);
            float r2 = dx * dx + dz * dz;
            // All round the vent, falling to nothing at four times the near distance.
            float all = Math.Max(0f, 1f / (1f + r2 / (near * near)) - 1f / 17f) * (17f / 16f);

            float plume = 0f;
            float along = dx * downwindX + dz * downwindZ;
            if (along > 0f)
            {
                float wind = float.IsNaN(windSpeed) ? 0f : Math.Max(0f, windSpeed);
                float reach = (float)VolcanoScale.AshReachKm(vei) * 1000f * (0.5f + Math.Min(wind, 30f) / 20f);
                if (along < reach * 1.5f)
                {
                    float cross = -dx * downwindZ + dz * downwindX;
                    float width = near + along * 0.15f;
                    float sideways = 1f / (1f + cross * cross / (width * width));
                    float outward = 1f / (1f + 4f * along / reach);
                    // Fading to nothing at 1.5 times the reach.
                    float edge = 1f - along / (reach * 1.5f);
                    plume = sideways * outward * edge;
                }
            }

            float mm = peak * Math.Max(all, plume);
            return mm >= NegligibleMmH ? mm : 0f;
        }

        /// <summary>How far from the vent any ash can fall, metres (the box to work in).</summary>
        public static float ReachM(int vei, float windSpeed)
        {
            float wind = float.IsNaN(windSpeed) ? 0f : Math.Max(0f, windSpeed);
            float reach = (float)VolcanoScale.AshReachKm(vei) * 1000f * (0.5f + Math.Min(wind, 30f) / 20f) * 1.5f;
            return Math.Max(reach, 4_000f);
        }

        /// <summary>
        /// One hour of ash: what falls is added to the deposit layer (mm) and
        /// raises the air pollution field (µg/m³, <see cref="AirPerMmH"/>) to
        /// at least what it brings, cells in index order. Either layer may be
        /// null. The rain-or-not keep is the caller's (<see cref="KeepPerHour"/>).
        /// Returns the ash fallen on the map this hour, m³.
        /// </summary>
        public static double Fall(Terrain.Layers.NumberLayer deposit, Terrain.Layers.NumberLayer air, float ventX, float ventZ,
            int vei, float strength, float windFromDegrees, float windSpeed)
        {
            if (!(strength > 0f)) return 0;
            Air.AirPollution.Downwind(windFromDegrees, out float wx, out float wz);
            float reach = ReachM(vei, windSpeed);
            double m3 = 0;
            if (deposit != null)
            {
                Box(deposit, ventX, ventZ, reach, out int i0, out int j0, out int i1, out int j1);
                double cellArea = (double)deposit.CellSize * deposit.CellSize;
                for (int j = j0; j <= j1; j++)
                {
                    float dz = deposit.CellZ(j) - ventZ;
                    for (int i = i0; i <= i1; i++)
                    {
                        float mm = FallMmH(vei, strength, deposit.CellX(i) - ventX, dz, wx, wz, windSpeed);
                        if (mm <= 0f) continue;
                        deposit.Add(i, j, mm);
                        m3 += mm * 0.001 * cellArea;
                    }
                }

                deposit.Flush();
            }

            if (air != null)
            {
                Box(air, ventX, ventZ, reach, out int i0, out int j0, out int i1, out int j1);
                for (int j = j0; j <= j1; j++)
                {
                    float dz = air.CellZ(j) - ventZ;
                    for (int i = i0; i <= i1; i++)
                    {
                        float mm = FallMmH(vei, strength, air.CellX(i) - ventX, dz, wx, wz, windSpeed);
                        if (mm <= 0f) continue;
                        air.Combine(i, j, mm * AirPerMmH, Terrain.Layers.NumberCombine.Max);
                    }
                }

                air.Flush();
            }

            return m3;
        }

        static void Box(Terrain.Layers.NumberLayer layer, float x, float z, float reach, out int i0, out int j0, out int i1, out int j1)
        {
            i0 = Math.Max(0, (int)Math.Floor((x - reach - layer.OriginX) / layer.CellSize));
            j0 = Math.Max(0, (int)Math.Floor((z - reach - layer.OriginZ) / layer.CellSize));
            i1 = Math.Min(layer.CellsX - 1, (int)Math.Ceiling((x + reach - layer.OriginX) / layer.CellSize));
            j1 = Math.Min(layer.CellsZ - 1, (int)Math.Ceiling((z + reach - layer.OriginZ) / layer.CellSize));
        }

        /// <summary>
        /// Whether an airport is shut by ash: falling there now, lying on its
        /// runways, or the whole airspace shut by a big eruption while it erupts.
        /// </summary>
        public static bool AirportShut(float fallingMmH, float depositMm, bool airspaceShut) =>
            airspaceShut || fallingMmH >= AirportClosesMmH || depositMm >= AirportClosesMm;

        /// <summary>How hard ash of a depth hits a roof, thousandths: 0, <see cref="RoofDamagePermille"/>, or 1000 (it falls in).</summary>
        public static int RoofDamage(float depositMm) =>
            depositMm >= RoofCollapseMm ? 1000 : depositMm >= RoofDamageMm ? RoofDamagePermille : 0;

        // ------------------------------------------------------------------ what ash on the ground does (issue #580)

        /// <summary>Ash this deep on a road slows its traffic (it lies like dust, visibility falls, wheels slip), mm.</summary>
        public const float RoadSlowsFromMm = 0.5f;

        /// <summary>
        /// The speed ash of this depth on a road takes from its users,
        /// thousandths (as snow does, the larger of the two counting): a tenth
        /// from half a millimetre, half at 10 mm (skidding, the road marks
        /// hidden: Blake et al. 2017), seven tenths from 50 mm (wading through
        /// it, four-wheel drive only).
        /// </summary>
        public static int RoadSpeedLossPermille(float depositMm)
        {
            if (!(depositMm >= RoadSlowsFromMm)) return 0;
            if (depositMm >= 50f) return 700;
            if (depositMm >= 10f) return 500 + (int)Math.Round((depositMm - 10f) * 5f);
            return 100 + (int)Math.Round((depositMm - RoadSlowsFromMm) * 400f / (10f - RoadSlowsFromMm));
        }

        /// <summary>Ash this deep on a field starts to harm its crop (it coats the leaves), mm.</summary>
        public const float CropHarmFromMm = 1f;

        /// <summary>
        /// The crop's condition ash of this depth lying on a field takes in an
        /// hour, thousandths: nothing under a millimetre, then 1.5 an hour a
        /// millimetre more (a few millimetres for two weeks spoil a quarter of
        /// a crop; 10 mm ruin it in three days), a field buried under 100 mm
        /// lost at once (after Wilson et al. 2011).
        /// </summary>
        public static int CropLossPermillePerHour(float depositMm)
        {
            if (!(depositMm > CropHarmFromMm)) return 0;
            if (depositMm >= 100f) return 1000;
            return Math.Min(1000, (int)Math.Round((depositMm - CropHarmFromMm) * 1.5f));
        }

        /// <summary>Ash this deep round a surface water intake clogs its screens and turns the water, mm.</summary>
        public const float IntakeHarmFromMm = 0.5f;

        /// <summary>
        /// The share of its water a surface intake (a river, a lake, a
        /// reservoir) can still make drinkable with ash of this depth lying
        /// round it, thousandths: all under half a millimetre, then less as
        /// the turbidity and acidity rise, none from 20 mm (the plant is shut
        /// to be cleaned). Wells draw from below and are not touched.
        /// </summary>
        public static int IntakeOutputPermille(float depositMm)
        {
            if (!(depositMm > IntakeHarmFromMm)) return 1000;
            if (depositMm >= 20f) return 0;
            return Math.Max(0, 1000 - (int)Math.Round((depositMm - IntakeHarmFromMm) * 1000f / (20f - IntakeHarmFromMm)));
        }

        /// <summary>
        /// Days a road buried under lava stays closed (<c>RoadBlocks</c>), from
        /// when it is buried: until the flow has set and cooled enough to be
        /// built over (Hawaii's roads over the 2018 flows: weeks to months).
        /// The damage model's rebuilding of the road comes within it.
        /// </summary>
        public const int LavaRoadClosedDays = 60;
    }

    /// <summary>
    /// One eruption of a volcano (issue #354), the state a volcano disaster
    /// holds (<see cref="Disaster.Data"/>): its size, the vent, the timings
    /// of its unrest, eruption and waning, the alert level raised as the
    /// unrest grows, its lava, the wind carrying its ash and what it destroyed.
    /// <see cref="Step"/> moves it on in calendar time; the session reads it
    /// to write the lava into the terrain, ash onto the map and into the
    /// air, shut airports and damage buildings. Plain C#, deterministic.
    /// </summary>
    public sealed class VolcanoEruption
    {
        public const int FormatVersion = 1;

        /// <summary>Waning is the last part of an eruption, this share of it.</summary>
        public const double WaningShare = 0.3;

        /// <summary>The alert goes to <see cref="VolcanoAlert.Watch"/> when this share of the unrest has passed.</summary>
        public const double WatchShare = 0.5;

        /// <summary>The alert goes to <see cref="VolcanoAlert.Warning"/> this long before it erupts (or at once, for shorter unrest), ms.</summary>
        public const long WarningLeadMs = DisasterTime.Day;

        public int Vei;
        public float VentX, VentZ;

        /// <summary>Calendar ms: the unrest began, it erupts, it ends.</summary>
        public long UnrestMs, EruptsMs, EndsMs;

        public VolcanoStage Stage;
        public VolcanoAlert Alert = VolcanoAlert.Normal;

        /// <summary>The lava; made when it erupts.</summary>
        public LavaField Lava;

        /// <summary>Buildings lava buried, buildings ash brought down, roofs ash damaged.</summary>
        public int BuildingsBuried, RoofsCollapsed, RoofsDamaged;

        /// <summary>Ash fallen on the map, m³.</summary>
        public double AshM3;

        /// <summary>Whether it shut the map's airports at the last step (for the notice when they open again).</summary>
        public bool AirportsShut;

        /// <summary>The wind of the last hour stepped: where from (degrees from north) and how strong (m/s). It carries the ash.</summary>
        public float WindFrom = 270f, WindSpeed = 3f;

        /// <summary>Buildings buried and roofs hit since the last damage notice, and when that was (calendar ms): one notice a day at most.</summary>
        public int UnreportedBuried, UnreportedRoofs;
        public long LastDamageNoticeMs = long.MinValue;

        readonly List<VolcanoEvent> m_Events = new List<VolcanoEvent>();

        /// <summary>Buildings already hit by ash, by persistent id, with the damage done (thousandths), so a roof is hit once per level.</summary>
        public readonly SortedDictionary<ulong, int> AshHits = new SortedDictionary<ulong, int>();

        /// <summary>The evacuation zone's radius, metres.</summary>
        public float EvacuationRadiusM => (float)(VolcanoScale.EvacuationKm(Vei) * 1000);

        /// <summary>When it starts to wane, calendar ms.</summary>
        public long WaningMs => EruptsMs + (long)((EndsMs - EruptsMs) * (1 - WaningShare));

        /// <summary>When the alert goes to Watch and to Warning, calendar ms.</summary>
        public long WatchMs => UnrestMs + (long)((EruptsMs - UnrestMs) * WatchShare);

        public long WarningMs => Math.Max(WatchMs, EruptsMs - WarningLeadMs);

        public bool Erupting => Stage == VolcanoStage.Erupting || Stage == VolcanoStage.Waning;

        /// <summary>A new eruption of a size at a vent: unrest from <paramref name="unrestMs"/>, erupting from <paramref name="eruptsMs"/> to <paramref name="endsMs"/>.</summary>
        public static VolcanoEruption Plan(int vei, float ventX, float ventZ, long unrestMs, long eruptsMs, long endsMs)
        {
            var e = new VolcanoEruption
            {
                Vei = VolcanoScale.Clamp(vei), VentX = ventX, VentZ = ventZ,
                UnrestMs = unrestMs, EruptsMs = Math.Max(unrestMs, eruptsMs),
            };
            e.EndsMs = Math.Max(e.EruptsMs + DisasterTime.Hour, endsMs);
            return e;
        }

        /// <summary>Follows the disaster's times when they change (ended early by the console or a scenario).</summary>
        public void Retime(long eruptsMs, long endsMs)
        {
            if (Stage == VolcanoStage.Unrest && eruptsMs < EruptsMs) EruptsMs = Math.Max(UnrestMs, eruptsMs);
            if (endsMs < EndsMs) EndsMs = Math.Max(EruptsMs, endsMs);
        }

        /// <summary>
        /// How strongly it erupts at a time: 0 before and after, 1 at its
        /// height, falling straight down to 0 through the waning.
        /// </summary>
        public float StrengthAt(long nowMs)
        {
            if (nowMs < EruptsMs || nowMs >= EndsMs) return 0f;
            long waning = WaningMs;
            if (nowMs < waning) return 1f;
            return (float)((EndsMs - nowMs) / (double)Math.Max(1, EndsMs - waning));
        }

        /// <summary>Lava out of the vent at a time, m³/s.</summary>
        public double LavaM3sAt(long nowMs) => VolcanoScale.LavaM3s(Vei) * StrengthAt(nowMs);

        /// <summary>
        /// Moves it on to <paramref name="nowMs"/> (from <paramref name="elapsedMs"/>
        /// before): raises the alert, starts and ends the eruption, runs the
        /// lava. The ground under the lava is asked once, when it erupts
        /// (<paramref name="ground"/>, x and z of a point).
        /// </summary>
        public void Step(long nowMs, long elapsedMs, Func<float, float, float> ground)
        {
            if (Stage == VolcanoStage.Unrest)
            {
                VolcanoAlert want = nowMs >= WarningMs ? VolcanoAlert.Warning : nowMs >= WatchMs ? VolcanoAlert.Watch : VolcanoAlert.Advisory;
                if (want > Alert)
                {
                    Alert = want;
                    m_Events.Add(new VolcanoEvent { Kind = VolcanoEventKind.AlertRaised, Alert = want, AtMs = nowMs });
                }

                if (nowMs >= EruptsMs)
                {
                    Stage = VolcanoStage.Erupting;
                    Alert = VolcanoAlert.Warning;
                    Lava ??= new LavaField(VentX, VentZ, ground);
                    m_Events.Add(new VolcanoEvent { Kind = VolcanoEventKind.EruptionBegan, Alert = Alert, AtMs = nowMs });
                    elapsedMs = nowMs - EruptsMs;
                }
            }

            if (Stage == VolcanoStage.Erupting && nowMs >= WaningMs)
            {
                Stage = VolcanoStage.Waning;
                m_Events.Add(new VolcanoEvent { Kind = VolcanoEventKind.Waning, Alert = Alert, AtMs = nowMs });
            }

            if (Stage != VolcanoStage.Unrest && Lava != null && elapsedMs > 0)
            {
                // The vent's rate in the middle of the step (it changes slowly).
                Lava.Step(elapsedMs / 1000.0, LavaM3sAt(nowMs - elapsedMs / 2));
            }

            if (Erupting && nowMs >= EndsMs)
            {
                Stage = VolcanoStage.Ended;
                Alert = VolcanoAlert.Watch;
                m_Events.Add(new VolcanoEvent { Kind = VolcanoEventKind.EruptionEnded, Alert = Alert, AtMs = nowMs });
            }
        }

        /// <summary>The step's events, in order; cleared.</summary>
        public List<VolcanoEvent> TakeEvents()
        {
            var taken = new List<VolcanoEvent>(m_Events);
            m_Events.Clear();
            return taken;
        }

        /// <summary>Whether a point is in the evacuation zone.</summary>
        public bool InZone(float x, float z)
        {
            float dx = x - VentX, dz = z - VentZ, r = EvacuationRadiusM;
            return dx * dx + dz * dz <= r * r || (Lava != null && Lava.ThicknessAt(x, z) > 0.01f);
        }

        /// <summary>
        /// How hard it hits at a point now, 0 to 1 (<see cref="DisasterKind.IntensityAt"/>):
        /// 1 on lava; while it erupts, the ash falling there against what
        /// brings roofs down in a day, and inside the evacuation zone at
        /// least a quarter of its strength (the zone stays dangerous: bombs,
        /// gas, new vents); before it erupts, nothing (the zone is the radius).
        /// </summary>
        public float IntensityAt(float x, float z, long nowMs, float downwindX, float downwindZ, float windSpeed)
        {
            if (Lava != null && Lava.ThicknessAt(x, z) > 0.01f) return 1f;
            float strength = StrengthAt(nowMs);
            if (!(strength > 0f)) return 0f;
            float dx = x - VentX, dz = z - VentZ;
            float ash = VolcanicAsh.FallMmH(Vei, strength, dx, dz, downwindX, downwindZ, windSpeed) * 24f / VolcanicAsh.RoofCollapseMm;
            float r = EvacuationRadiusM;
            float zone = dx * dx + dz * dz <= r * r ? 0.25f * strength : 0f;
            return Math.Min(1f, Math.Max(ash, zone));
        }

        /// <summary><see cref="IntensityAt(float, float, long, float, float, float)"/> in the wind of the last hour stepped.</summary>
        public float IntensityAt(float x, float z, long nowMs)
        {
            Air.AirPollution.Downwind(WindFrom, out float wx, out float wz);
            return IntensityAt(x, z, nowMs, wx, wz, WindSpeed);
        }

        /// <summary>Ash falling at a point now, mm an hour, in the wind of the last hour stepped.</summary>
        public float AshFallingAt(float x, float z, long nowMs)
        {
            Air.AirPollution.Downwind(WindFrom, out float wx, out float wz);
            return VolcanicAsh.FallMmH(Vei, StrengthAt(nowMs), x - VentX, z - VentZ, wx, wz, WindSpeed);
        }

        // ------------------------------------------------------------------ saving

        public void Write(BinaryWriter w)
        {
            w.Write(FormatVersion);
            w.Write(Vei);
            w.Write(VentX);
            w.Write(VentZ);
            w.Write(UnrestMs);
            w.Write(EruptsMs);
            w.Write(EndsMs);
            w.Write((byte)Stage);
            w.Write((byte)Alert);
            w.Write(BuildingsBuried);
            w.Write(RoofsCollapsed);
            w.Write(RoofsDamaged);
            w.Write(AshM3);
            w.Write(AirportsShut);
            w.Write(WindFrom);
            w.Write(WindSpeed);
            w.Write(UnreportedBuried);
            w.Write(UnreportedRoofs);
            w.Write(LastDamageNoticeMs);
            w.Write(AshHits.Count);
            foreach (KeyValuePair<ulong, int> hit in AshHits)
            {
                w.Write(hit.Key);
                w.Write(hit.Value);
            }

            w.Write(Lava != null);
            Lava?.Write(w);
            w.Write(m_Events.Count);
            foreach (VolcanoEvent e in m_Events)
            {
                w.Write((byte)e.Kind);
                w.Write((byte)e.Alert);
                w.Write(e.AtMs);
            }
        }

        public static VolcanoEruption Read(BinaryReader r)
        {
            int version = r.ReadInt32();
            if (version < 1 || version > FormatVersion) throw new InvalidDataException($"Unknown eruption format {version}.");
            var e = new VolcanoEruption
            {
                Vei = r.ReadInt32(), VentX = r.ReadSingle(), VentZ = r.ReadSingle(),
                UnrestMs = r.ReadInt64(), EruptsMs = r.ReadInt64(), EndsMs = r.ReadInt64(),
                Stage = (VolcanoStage)r.ReadByte(), Alert = (VolcanoAlert)r.ReadByte(),
                BuildingsBuried = r.ReadInt32(), RoofsCollapsed = r.ReadInt32(), RoofsDamaged = r.ReadInt32(),
                AshM3 = r.ReadDouble(), AirportsShut = r.ReadBoolean(), WindFrom = r.ReadSingle(), WindSpeed = r.ReadSingle(),
                UnreportedBuried = r.ReadInt32(), UnreportedRoofs = r.ReadInt32(), LastDamageNoticeMs = r.ReadInt64(),
            };
            int hits = r.ReadInt32();
            for (int q = 0; q < hits; q++) e.AshHits[r.ReadUInt64()] = r.ReadInt32();
            if (r.ReadBoolean()) e.Lava = LavaField.Read(r);
            int n = r.ReadInt32();
            for (int q = 0; q < n; q++)
            {
                e.m_Events.Add(new VolcanoEvent { Kind = (VolcanoEventKind)r.ReadByte(), Alert = (VolcanoAlert)r.ReadByte(), AtMs = r.ReadInt64() });
            }

            return e;
        }
    }

    /// <summary>
    /// Where a map's volcanoes are (issue #354): the summits of its volcanic
    /// ground (<c>GeologyUnit.Volcanic</c>), found on a coarse grid: each
    /// volcanic grid point higher than the volcanic points of the 5 × 5
    /// around it is a vent, weighted by how high it stands above the lowest
    /// volcanic ground around it. The disaster site's <c>volcano</c> feature.
    /// </summary>
    public static class VolcanoVents
    {
        /// <summary>Grid spacing searched, metres.</summary>
        public const float StepM = 250f;

        /// <summary>A summit must stand this much above the volcanic ground around it to count, metres.</summary>
        public const float MinReliefM = 20f;

        /// <summary>
        /// The vents in a box: (x, z, weight), in grid order.
        /// <paramref name="volcanic"/> says whether a point's ground is
        /// volcanic, <paramref name="height"/> its height.
        /// </summary>
        public static List<DisasterSpot> Find(float minX, float minZ, float maxX, float maxZ,
            Func<float, float, bool> volcanic, Func<float, float, float> height, float step = StepM)
        {
            var spots = new List<DisasterSpot>();
            if (volcanic == null || height == null || !(maxX > minX) || !(maxZ > minZ) || !(step > 0)) return spots;
            int nx = Math.Min(2048, (int)((maxX - minX) / step) + 1), nz = Math.Min(2048, (int)((maxZ - minZ) / step) + 1);
            var h = new float[nx * nz];
            for (int j = 0; j < nz; j++)
            {
                for (int i = 0; i < nx; i++)
                {
                    float x = minX + i * step, z = minZ + j * step;
                    h[j * nx + i] = volcanic(x, z) ? height(x, z) : float.NaN;
                }
            }

            for (int j = 0; j < nz; j++)
            {
                for (int i = 0; i < nx; i++)
                {
                    float c = h[j * nx + i];
                    if (float.IsNaN(c)) continue;
                    bool top = true;
                    float low = c;
                    for (int dj = -2; dj <= 2 && top; dj++)
                    {
                        for (int di = -2; di <= 2; di++)
                        {
                            if (di == 0 && dj == 0) continue;
                            int a = i + di, b = j + dj;
                            if (a < 0 || b < 0 || a >= nx || b >= nz) continue;
                            float o = h[b * nx + a];
                            if (float.IsNaN(o)) continue;
                            // Ties go to the first in grid order.
                            if (o > c || (o == c && b * nx + a < j * nx + i))
                            {
                                top = false;
                                break;
                            }

                            if (o < low) low = o;
                        }
                    }

                    if (top && c - low >= MinReliefM) spots.Add(new DisasterSpot(minX + i * step, minZ + j * step, c - low));
                }
            }

            return spots;
        }
    }

    /// <summary>
    /// The volcanic eruption as a disaster (issue #354, docs/design/DISASTERS.md
    /// "Volcanic eruption"): only where the map has a volcano
    /// (<see cref="DisasterFeatures.Volcano"/>, from its volcanic geology).
    /// The warning phase is the unrest (days, by size); it strikes while it
    /// erupts and its aftermath is the lava cooling and the ash being
    /// cleared. Its state is a <see cref="VolcanoEruption"/> in
    /// <see cref="Disaster.Data"/>; the simulation's volcano session steps
    /// it every game hour (the alert levels, the lava into the terrain, the
    /// ash on the ground and in the air, the airports, the damage) and posts
    /// its notices.
    /// </summary>
    public sealed class VolcanoKind : DisasterKind
    {
        static readonly string[] s_Needs = { DisasterFeatures.Volcano };

        public override string Id => DisasterIds.Volcano;

        public override string Name => Localization.Translations.Mark("Volcanic eruption");

        public override DisasterHazard Hazards => DisasterHazard.Ground | DisasterHazard.Ash | DisasterHazard.Fire;

        /// <summary>
        /// Eruptions a year near a volcano that may erupt: about one in 25
        /// years (an active volcano like those of the Azores or the Canaries
        /// erupts every few decades; Etna is far busier, most are quieter).
        /// </summary>
        public override double YearlyRate => 1d / 25;

        public override IReadOnlyList<string> Needs => s_Needs;

        public override bool PostsOwnNotices => true;

        /// <summary>Uniform, so the sizes come at their real shares (<see cref="VolcanoScale.VeiOf"/>).</summary>
        public override double DrawSeverity(ref DisasterRandom random) => random.NextDouble();

        public override long LeadTimeMs(double severity) => Days(VolcanoScale.UnrestDays(VolcanoScale.VeiOf(severity)));

        public override long ImpactMs(double severity) => Days(VolcanoScale.EruptionDays(VolcanoScale.VeiOf(severity)));

        /// <summary>The lava cooling and the ash being cleared: two weeks.</summary>
        public override long AftermathMs(double severity) => 14 * DisasterTime.Day;

        /// <summary>The evacuation zone.</summary>
        public override float RadiusM(double severity) => (float)(VolcanoScale.EvacuationKm(VolcanoScale.VeiOf(severity)) * 1000);

        public override float IntensityAt(Disaster d, float x, float z, long nowMs) =>
            d?.Data is VolcanoEruption e ? e.IntensityAt(x, z, nowMs) : base.IntensityAt(d, x, z, nowMs);

        public override void OnScheduled(Disaster d, DisasterContext ctx)
        {
            if (d == null || d.Data is VolcanoEruption) return;
            d.Data = VolcanoEruption.Plan(VolcanoScale.VeiOf(d.Severity), d.Place.X, d.Place.Z, d.ScheduledMs, d.ImpactMs, d.AftermathMs);
        }

        public override void WriteData(Disaster d, BinaryWriter w)
        {
            if (d?.Data is VolcanoEruption e) e.Write(w);
        }

        public override void ReadData(Disaster d, BinaryReader r, int length)
        {
            if (d == null || length <= 0) return;
            d.Data = VolcanoEruption.Read(r);
        }

        /// <summary>The eruption of a disaster, or null when it is not a volcano's.</summary>
        public static VolcanoEruption EruptionOf(Disaster d) => d?.Data as VolcanoEruption;

        static long Days(double days) => (long)(days * DisasterTime.Day);
    }
}
