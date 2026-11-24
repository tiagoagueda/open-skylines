using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>The ways bad sanitation, flooding and utility outages reach the people living or working somewhere.</summary>
    public enum Nuisance : byte
    {
        /// <summary>Toilets and drains backing up, or sewers that lead nowhere.</summary>
        SewageBackup,

        /// <summary>Wastewater going into cesspits and the ground for want of a sewer: smell, flies, seepage.</summary>
        Cesspits,

        /// <summary>Untreated sewage spilled by a full or unpowered treatment works.</summary>
        Overflow,

        /// <summary>Water in the street and in homes.</summary>
        Flooding,

        /// <summary>Homes off the mains drinking from their own wells on polluted groundwater.</summary>
        DirtyWells,

        /// <summary>No electricity: a tripped line, a rota cut, or no grid at all.</summary>
        PowerCut,

        /// <summary>No water from the mains, or too little pressure to reach the upper floors (counts half).</summary>
        WaterCut,

        /// <summary>Cold homes: the gas or district heat a building relies on is cut while it is cold.</summary>
        HeatCut,

        /// <summary>Internet slower than people expect in the year (see <see cref="Telecom.ExpectedKbps"/>), or none: felt by homes and even more by firms (in land value).</summary>
        NoBroadband,

        /// <summary>No television: no transmitter in range and no line fast enough to carry it, once television is something everyone has.</summary>
        NoTelevision,
    }

    /// <summary>What living at a place costs a household, from the <see cref="SanitationField"/>.</summary>
    public struct HomeHazards
    {
        /// <summary>Points off the quality of life (0 to 100 scale).</summary>
        public int QualityPenalty;

        /// <summary>Points off the health people drift towards (0 to 100 scale).</summary>
        public int HealthPenalty;

        /// <summary>What the place is worth against the same place with clean, dry streets, thousandths.</summary>
        public int LandValuePermille;

        public static HomeHazards None => new HomeHazards { LandValuePermille = 1000 };
    }

    /// <summary>
    /// What happens around one cell of the map now, before smoothing: built up
    /// by the utility solve from every building, street and works, then given
    /// to <see cref="SanitationField.Step"/>.
    /// </summary>
    public sealed class SanitationSources
    {
        /// <summary>Wastewater soaking into one cell that makes it as bad as it gets, millilitres per second (about 35 unsewered homes).</summary>
        public const long WorstLeakMlPerS = 100_000;

        internal sealed class Cell
        {
            public long Units, BackedUpUnits, FloodedUnits, DirtyUnits, PowerCutUnits, WaterCutHalfUnits, HeatCutUnits, NoBroadbandUnits, NoTelevisionUnits;
            public long LeakMlPerS;
            public int StreetWater, Overflow;
        }

        internal readonly SortedDictionary<long, Cell> Cells = new SortedDictionary<long, Cell>();

        Cell At(float x, float z)
        {
            long key = SanitationField.KeyOf(x, z);
            if (!Cells.TryGetValue(key, out Cell c))
            {
                c = new Cell();
                Cells[key] = c;
            }

            return c;
        }

        /// <summary>
        /// A building with <paramref name="units"/> homes or jobs: whether its
        /// sewage backs up (or has nowhere to go), the wastewater it leaks into
        /// the ground, whether rain gets in, and, for buildings off the mains,
        /// how polluted the groundwater under it is against the limit for
        /// drinking (thousandths; 1000 at the limit).
        /// </summary>
        /// <param name="powerCut">Without electricity now.</param>
        /// <param name="waterCut">0 water as it should be, 1 too little pressure or a short supply, 2 none from the mains.</param>
        /// <param name="heatCut">Its gas or district heat is cut while it is cold.</param>
        /// <param name="noBroadband">Its internet is slower than people expect, or it has none.</param>
        /// <param name="noTelevision">It gets no television.</param>
        public void AddBuilding(float x, float z, int units, bool sewageBackedUp, long leakMlPerS, bool flooded, int wellPollutionPermille,
            bool powerCut = false, int waterCut = 0, bool heatCut = false, bool noBroadband = false, bool noTelevision = false)
        {
            Cell c = At(x, z);
            long u = Math.Max(1, units);
            c.Units += u;
            if (heatCut) c.HeatCutUnits += u;
            if (noBroadband) c.NoBroadbandUnits += u;
            if (noTelevision) c.NoTelevisionUnits += u;
            if (powerCut) c.PowerCutUnits += u;
            c.WaterCutHalfUnits += u * Math.Max(0, Math.Min(2, waterCut));
            if (sewageBackedUp) c.BackedUpUnits += u;
            if (flooded) c.FloodedUnits += u;
            if (wellPollutionPermille >= 1000) c.DirtyUnits += u;
            c.LeakMlPerS += Math.Max(0, leakMlPerS);
        }

        /// <summary>A street with this much water on it, millimetres.</summary>
        public void AddStreet(float x, float z, int depthMm)
        {
            Cell c = At(x, z);
            c.StreetWater = Math.Max(c.StreetWater, Level(depthMm, StreetFlooding.WadeLimitMm(Wader.Car)));
        }

        /// <summary>
        /// A treatment works or outfall spilling untreated sewage: how much of
        /// what reaches it goes out untreated (thousandths), felt to
        /// <paramref name="radiusM"/> metres away (smell, a dirty river).
        /// </summary>
        public void AddOverflow(float x, float z, int spilledPermille, float radiusM)
        {
            if (spilledPermille <= 0)
            {
                return;
            }

            int level = Math.Min(1000, spilledPermille);
            int reach = (int)Math.Ceiling(Math.Max(0f, radiusM) / SanitationField.CellSizeM);
            long centre = SanitationField.KeyOf(x, z);
            int cx = SanitationField.CellX(centre), cz = SanitationField.CellZ(centre);
            for (int dz = -reach; dz <= reach; dz++)
            {
                for (int dx = -reach; dx <= reach; dx++)
                {
                    if ((long)dx * dx + (long)dz * dz > (long)reach * reach)
                    {
                        continue;
                    }

                    long key = SanitationField.Key(cx + dx, cz + dz);
                    if (!Cells.TryGetValue(key, out Cell c))
                    {
                        c = new Cell();
                        Cells[key] = c;
                    }

                    c.Overflow = Math.Max(c.Overflow, level);
                }
            }
        }

        static int Level(long value, long worst) => worst <= 0 ? 0 : (int)Math.Min(1000, Math.Max(0, value) * 1000 / worst);

        /// <summary>The level of each nuisance in a cell now, thousandths.</summary>
        internal static void Levels(Cell c, int[] into)
        {
            long units = Math.Max(1, c.Units);
            into[(int)Nuisance.SewageBackup] = c.Units == 0 ? 0 : (int)(c.BackedUpUnits * 1000 / units);
            into[(int)Nuisance.Cesspits] = Level(c.LeakMlPerS, WorstLeakMlPerS);
            into[(int)Nuisance.Overflow] = c.Overflow;
            into[(int)Nuisance.Flooding] = Math.Max(c.StreetWater, c.Units == 0 ? 0 : (int)(c.FloodedUnits * 1000 / units));
            into[(int)Nuisance.DirtyWells] = c.Units == 0 ? 0 : (int)(c.DirtyUnits * 1000 / units);
            into[(int)Nuisance.PowerCut] = c.Units == 0 ? 0 : (int)(c.PowerCutUnits * 1000 / units);
            into[(int)Nuisance.WaterCut] = c.Units == 0 ? 0 : (int)(c.WaterCutHalfUnits * 500 / units);
            into[(int)Nuisance.HeatCut] = c.Units == 0 ? 0 : (int)(c.HeatCutUnits * 1000 / units);
            into[(int)Nuisance.NoBroadband] = c.Units == 0 ? 0 : (int)(c.NoBroadbandUnits * 1000 / units);
            into[(int)Nuisance.NoTelevision] = c.Units == 0 ? 0 : (int)(c.NoTelevisionUnits * 1000 / units);
        }
    }

    /// <summary>
    /// How sewage and flooding have been treating each part of the map lately,
    /// as levels from 0 to 1000 per <see cref="Nuisance"/> in cells of
    /// <see cref="CellSizeM"/> metres. Levels follow what happens with a delay:
    /// they rise within hours and fade over days or weeks (people remember a
    /// flood long after the water has gone). Households read it once a month
    /// (<see cref="HazardsAt"/>) for their happiness and health, and premises
    /// for what they are worth. Only cells that have seen something are kept.
    /// </summary>
    public sealed class SanitationField
    {
        public const int CellSizeM = 64;
        public const int NuisanceCount = 10;

        /// <summary>Seconds for a level to move most of the way up to what happens now, by nuisance.</summary>
        public static readonly long[] RiseSeconds = { 3_600, 7 * 86_400, 6 * 3_600, 3_600, 7 * 86_400, 3_600, 3_600, 2 * 3_600, 30 * 86_400, 7 * 86_400 };

        /// <summary>Seconds for a level to fade most of the way once the trouble stops, by nuisance.</summary>
        public static readonly long[] FadeSeconds = { 3 * 86_400, 30 * 86_400, 14 * 86_400, 30 * 86_400, 30 * 86_400, 2 * 86_400, 3 * 86_400, 3 * 86_400, 86_400, 86_400 };

        /// <summary>Quality of life points lost at level 1000, by nuisance.</summary>
        public static readonly int[] QualityAtWorst = { 30, 8, 12, 20, 10, 25, 25, 20, 4, 3 };

        /// <summary>Health points lost at level 1000, by nuisance (backed-up sewage, seepage and dirty wells spread disease; without water people cannot wash).</summary>
        public static readonly int[] HealthAtWorst = { 12, 4, 4, 3, 15, 3, 8, 6, 0, 0 };

        /// <summary>Land value lost at level 1000, thousandths, by nuisance.</summary>
        public static readonly int[] LandValueAtWorst = { 200, 80, 120, 250, 60, 150, 150, 100, 60, 10 };

        /// <summary>Land value never drops below this share, thousandths.</summary>
        public const int LandValueFloorPermille = 400;

        readonly SortedDictionary<long, int[]> m_Cells = new SortedDictionary<long, int[]>();

        /// <summary>Changes after every step and import, so views know to refresh.</summary>
        public uint Revision { get; private set; }

        public int CellCount => m_Cells.Count;

        // Cells are keyed by their (x, z) indices packed into one number; any map up to 200 km fits easily.
        const long Offset = 1L << 20;

        public static long Key(int cx, int cz) => (cx + Offset) << 22 | (cz + Offset);
        public static int CellX(long key) => (int)((key >> 22) - Offset);
        public static int CellZ(long key) => (int)((key & ((1L << 22) - 1)) - Offset);

        public static long KeyOf(float x, float z) =>
            Key((int)Math.Floor(x / CellSizeM), (int)Math.Floor(z / CellSizeM));

        /// <summary>Centre of a cell, metres.</summary>
        public static (float x, float z) CentreOf(long key) => ((CellX(key) + 0.5f) * CellSizeM, (CellZ(key) + 0.5f) * CellSizeM);

        /// <summary>The level of a nuisance at a point, thousandths.</summary>
        public int Level(float x, float z, Nuisance nuisance) =>
            m_Cells.TryGetValue(KeyOf(x, z), out int[] levels) ? levels[(int)nuisance] : 0;

        /// <summary>All cells with any level above zero, in key order.</summary>
        public IEnumerable<KeyValuePair<long, int[]>> Cells => m_Cells;

        /// <summary>
        /// Moves every level <paramref name="seconds"/> towards what
        /// <paramref name="now"/> says is happening (cells not in it are
        /// clean now and fade).
        /// </summary>
        public void Step(SanitationSources now, long seconds)
        {
            if (seconds <= 0)
            {
                return;
            }

            var keys = new SortedSet<long>(m_Cells.Keys);
            foreach (long key in now.Cells.Keys)
            {
                keys.Add(key);
            }

            var target = new int[NuisanceCount];
            foreach (long key in keys)
            {
                if (now.Cells.TryGetValue(key, out SanitationSources.Cell c))
                {
                    SanitationSources.Levels(c, target);
                }
                else
                {
                    Array.Clear(target, 0, target.Length);
                }

                m_Cells.TryGetValue(key, out int[] levels);
                bool any = false;
                for (int n = 0; n < NuisanceCount; n++)
                {
                    int from = levels?[n] ?? 0;
                    int next = Approach(from, target[n], seconds, target[n] > from ? RiseSeconds[n] : FadeSeconds[n]);
                    if (next != from && levels == null)
                    {
                        levels = new int[NuisanceCount];
                        m_Cells[key] = levels;
                    }

                    if (levels != null)
                    {
                        levels[n] = next;
                    }

                    any |= next > 0;
                }

                if (!any && levels != null)
                {
                    m_Cells.Remove(key);
                }
            }

            Revision++;
        }

        /// <summary>
        /// One step of a level towards its target: a share seconds/tau of the
        /// gap (all of it once seconds reach tau), at least one thousandth so
        /// it always gets there.
        /// </summary>
        public static int Approach(int from, int to, long seconds, long tauSeconds)
        {
            if (from == to)
            {
                return to;
            }

            long gap = to - from;
            long move = tauSeconds <= 0 || seconds >= tauSeconds ? gap : gap * seconds / tauSeconds;
            if (move == 0)
            {
                move = Math.Sign(gap);
            }

            return (int)(from + move);
        }

        /// <summary>What living or working at a point costs, from the levels there.</summary>
        public HomeHazards HazardsAt(float x, float z)
        {
            return m_Cells.TryGetValue(KeyOf(x, z), out int[] levels) ? HazardsOf(levels) : HomeHazards.None;
        }

        /// <summary>What a set of levels (thousandths, by nuisance) costs.</summary>
        public static HomeHazards HazardsOf(int[] levels)
        {
            int quality = 0, health = 0, value = 0;
            for (int n = 0; n < NuisanceCount; n++)
            {
                quality += QualityAtWorst[n] * levels[n];
                health += HealthAtWorst[n] * levels[n];
                value += LandValueAtWorst[n] * levels[n];
            }

            return new HomeHazards
            {
                QualityPenalty = (quality + 500) / 1000,
                HealthPenalty = (health + 500) / 1000,
                LandValuePermille = Math.Max(LandValueFloorPermille, 1000 - value / 1000),
            };
        }

        public void Clear()
        {
            m_Cells.Clear();
            Revision++;
        }

        /// <summary>The cells for a save: keys and their levels, in key order.</summary>
        public void Export(out long[] keys, out int[][] levels)
        {
            keys = new long[m_Cells.Count];
            levels = new int[m_Cells.Count][];
            int i = 0;
            foreach (KeyValuePair<long, int[]> kv in m_Cells)
            {
                keys[i] = kv.Key;
                levels[i] = (int[])kv.Value.Clone();
                i++;
            }
        }

        /// <summary>Replaces every cell with saved ones.</summary>
        public void Import(long[] keys, int[][] levels)
        {
            m_Cells.Clear();
            for (int i = 0; i < keys.Length; i++)
            {
                var l = new int[NuisanceCount];
                Array.Copy(levels[i], l, Math.Min(NuisanceCount, levels[i].Length));
                m_Cells[keys[i]] = l;
            }

            Revision++;
        }
    }
}
