using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Core.Disasters
{
    // Landslides (issue #350; docs/design/DISASTERS.md "Landslide"): slopes
    // give way when rain soaks them or an earthquake shakes them. The slopes
    // and their planes come from the landslide risk layer (#124,
    // LandslideRisk); this file holds the pure model: which slopes are close
    // to going (LandslideHazard, LandslideTriggers), what one slide moves and
    // where its debris runs (LandslidePlanner), and the disaster kind. The
    // ground, the damage and the notices are the simulation's
    // (Simulation/Disasters/LandslideSystem.cs) through ILandslideWorld.

    /// <summary>What set a landslide off. Saved: never reorder.</summary>
    public enum LandslideTrigger : byte
    {
        /// <summary>Rain soaked the slope.</summary>
        Rain = 0,

        /// <summary>An earthquake shook it.</summary>
        Earthquake = 1,

        /// <summary>Set off by hand (god mode) or by a scenario.</summary>
        ByHand = 2,
    }

    /// <summary>
    /// The slopes of a map that can slide at all: every cell of the risk
    /// layer with some risk, with its slip plane (<see cref="SlipSurface"/>),
    /// in key order (Z then X). Derived: rebuilt with the layer whenever the
    /// ground, the geology or the tree cover change.
    /// </summary>
    public sealed class LandslideHazard
    {
        public readonly float OriginX, OriginZ, CellSize;
        public readonly int CellsX, CellsZ;

        readonly List<int> m_Keys = new List<int>();
        readonly List<SlipSurface> m_Surfaces = new List<SlipSurface>();
        readonly Dictionary<int, int> m_Index = new Dictionary<int, int>();

        public LandslideHazard(float originX, float originZ, float cellSize, int cellsX, int cellsZ)
        {
            if (!(cellSize > 0f)) throw new ArgumentOutOfRangeException(nameof(cellSize));
            OriginX = originX;
            OriginZ = originZ;
            CellSize = cellSize;
            CellsX = Math.Max(1, cellsX);
            CellsZ = Math.Max(1, cellsZ);
        }

        /// <summary>An empty hazard on the cells of a layer.</summary>
        public static LandslideHazard On(NumberLayer layer) =>
            new LandslideHazard(layer.OriginX, layer.OriginZ, layer.CellSize, layer.CellsX, layer.CellsZ);

        /// <summary>Cells that can slide.</summary>
        public int Count => m_Keys.Count;

        public int Key(int i, int j) => j * CellsX + i;

        public int KeyAt(int n) => m_Keys[n];

        public SlipSurface SurfaceAt(int n) => m_Surfaces[n];

        public int IOf(int key) => key % CellsX;

        public int JOf(int key) => key / CellsX;

        public float CellX(int i) => OriginX + i * CellSize;

        public float CellZ(int j) => OriginZ + j * CellSize;

        /// <summary>The nearest cell to a point (clamped to the map).</summary>
        public void CellOf(float x, float z, out int i, out int j)
        {
            i = (int)Math.Floor((x - OriginX) / CellSize + 0.5f);
            j = (int)Math.Floor((z - OriginZ) / CellSize + 0.5f);
            i = i < 0 ? 0 : i >= CellsX ? CellsX - 1 : i;
            j = j < 0 ? 0 : j >= CellsZ ? CellsZ - 1 : j;
        }

        /// <summary>Adds a cell. Cells added out of key order are put in order.</summary>
        public void Add(int i, int j, in SlipSurface s)
        {
            if ((uint)i >= (uint)CellsX || (uint)j >= (uint)CellsZ) return;
            int key = Key(i, j);
            if (m_Index.TryGetValue(key, out int at))
            {
                m_Surfaces[at] = s;
                return;
            }

            if (m_Keys.Count == 0 || key > m_Keys[m_Keys.Count - 1])
            {
                m_Index[key] = m_Keys.Count;
                m_Keys.Add(key);
                m_Surfaces.Add(s);
                return;
            }

            int n = m_Keys.BinarySearch(key);
            n = ~n;
            m_Keys.Insert(n, key);
            m_Surfaces.Insert(n, s);
            m_Index.Clear();
            for (int k = 0; k < m_Keys.Count; k++) m_Index[m_Keys[k]] = k;
        }

        /// <summary>Takes a cell out (its slope can no longer slide). False when it was not in.</summary>
        public bool Remove(int i, int j)
        {
            if ((uint)i >= (uint)CellsX || (uint)j >= (uint)CellsZ) return false;
            int key = Key(i, j);
            if (!m_Index.TryGetValue(key, out int n)) return false;
            m_Keys.RemoveAt(n);
            m_Surfaces.RemoveAt(n);
            m_Index.Remove(key);
            for (int k = n; k < m_Keys.Count; k++) m_Index[m_Keys[k]] = k;
            return true;
        }

        public bool TryGet(int key, out SlipSurface s)
        {
            if (m_Index.TryGetValue(key, out int n))
            {
                s = m_Surfaces[n];
                return true;
            }

            s = default;
            return false;
        }

        public bool TryGet(int i, int j, out SlipSurface s)
        {
            if ((uint)i >= (uint)CellsX || (uint)j >= (uint)CellsZ)
            {
                s = default;
                return false;
            }

            return TryGet(Key(i, j), out s);
        }

        public void Clear()
        {
            m_Keys.Clear();
            m_Surfaces.Clear();
            m_Index.Clear();
        }
    }

    /// <summary>The cells one slide takes: where the ground went from and where its debris lies, metres of ground lost (negative) or gained.</summary>
    public readonly struct LandslideCell
    {
        public readonly int Key;
        public readonly float ChangeM;

        public LandslideCell(int key, float changeM)
        {
            Key = key;
            ChangeM = changeM;
        }
    }

    /// <summary>
    /// One slide, planned (<see cref="LandslidePlanner.Plan"/>): the ground
    /// that goes (<see cref="Source"/>, each cell lowered by its slip depth)
    /// and the debris (<see cref="Deposit"/>), on the risk layer's cells.
    /// </summary>
    public sealed class LandslidePlan
    {
        /// <summary>The cells the slope slid from, in key order, <see cref="LandslideCell.ChangeM"/> negative.</summary>
        public readonly List<LandslideCell> Source = new List<LandslideCell>();

        /// <summary>The cells the debris covers, in key order, <see cref="LandslideCell.ChangeM"/> positive.</summary>
        public readonly List<LandslideCell> Deposit = new List<LandslideCell>();

        /// <summary>Earth that slid, m³ (before it loosens).</summary>
        public float VolumeM3;

        /// <summary>Middle of the source, map metres; the crown (its highest cell); the toe of the debris (where it stopped).</summary>
        public float X, Z, CrownX, CrownZ, ToeX, ToeZ;

        /// <summary>From the crown to the toe: along the ground, metres, and down, metres.</summary>
        public float RunoutM, DropM;

        /// <summary>The debris ran into water (a river, a reservoir, the sea).</summary>
        public bool IntoWater;

        /// <summary>Cell size the plan is on, metres.</summary>
        public float CellSize;

        public bool IsEmpty => Source.Count == 0;

        /// <summary>The ground change of a cell (0 where the slide did not reach).</summary>
        public float ChangeAt(int key)
        {
            foreach (LandslideCell c in Source)
            {
                if (c.Key == key) return c.ChangeM;
            }

            foreach (LandslideCell c in Deposit)
            {
                if (c.Key == key) return c.ChangeM;
            }

            return 0f;
        }

        public void Write(BinaryWriter w)
        {
            w.Write((byte)1);
            w.Write(VolumeM3);
            w.Write(X);
            w.Write(Z);
            w.Write(CrownX);
            w.Write(CrownZ);
            w.Write(ToeX);
            w.Write(ToeZ);
            w.Write(RunoutM);
            w.Write(DropM);
            w.Write(IntoWater);
            w.Write(CellSize);
            WriteCells(w, Source);
            WriteCells(w, Deposit);
        }

        static void WriteCells(BinaryWriter w, List<LandslideCell> cells)
        {
            w.Write(cells.Count);
            foreach (LandslideCell c in cells)
            {
                w.Write(c.Key);
                w.Write(c.ChangeM);
            }
        }

        public static LandslidePlan Read(BinaryReader r)
        {
            byte version = r.ReadByte();
            if (version != 1) throw new InvalidDataException($"Unknown landslide plan format {version}.");
            var p = new LandslidePlan
            {
                VolumeM3 = r.ReadSingle(),
                X = r.ReadSingle(),
                Z = r.ReadSingle(),
                CrownX = r.ReadSingle(),
                CrownZ = r.ReadSingle(),
                ToeX = r.ReadSingle(),
                ToeZ = r.ReadSingle(),
                RunoutM = r.ReadSingle(),
                DropM = r.ReadSingle(),
                IntoWater = r.ReadBoolean(),
                CellSize = r.ReadSingle(),
            };
            ReadCells(r, p.Source);
            ReadCells(r, p.Deposit);
            return p;
        }

        static void ReadCells(BinaryReader r, List<LandslideCell> cells)
        {
            int n = r.ReadInt32();
            if (n < 0 || n > 100_000) throw new InvalidDataException("Bad landslide cell count.");
            for (int k = 0; k < n; k++) cells.Add(new LandslideCell(r.ReadInt32(), r.ReadSingle()));
        }
    }

    /// <summary>
    /// Which slopes go, and when (issue #350): the factor of safety of each
    /// cell of the hazard under the rain of the last days
    /// (<see cref="LandslideRisk.WaterRise"/>) and any shaking. Pure, in key order.
    /// </summary>
    public static class LandslideTriggers
    {
        /// <summary>Under this factor of safety a slope gives way.</summary>
        public const float SlideFs = 1f;

        /// <summary>Under this the slopes are close to going: the civil protection's landslide watch.</summary>
        public const float WatchFs = 1.04f;

        /// <summary>Cells next to a failing one that go with it when their factor of safety is under this.</summary>
        public const float SpreadFs = 1.1f;

        /// <summary>A slope that slid is left alone by rain for this long, days (what was loose has gone).</summary>
        public const int RestDays = 3653;

        /// <summary>Slides an earthquake can set off at most.</summary>
        public const int MaxQuakeSlides = 8;

        /// <summary>Seeds of separate slides are at least this many cells apart.</summary>
        public const int SeedSpacing = 5;

        /// <summary>
        /// The chance an hour that a slope under <see cref="SlideFs"/> goes:
        /// a fifth just under 1, certain at 0.8 (the ground creeps, cracks and
        /// then lets go).
        /// </summary>
        public static double ChancePerHour(float fs)
        {
            if (!(fs < SlideFs)) return 0d;
            double c = 0.2 + (SlideFs - fs) * 4.0;
            return c > 1 ? 1 : c;
        }

        /// <summary>
        /// The weakest cell under the conditions (lowest factor of safety;
        /// equal ones by key), skipping <paramref name="resting"/>; -1 when the
        /// hazard is empty. <paramref name="seismicK"/> by cell key, or null.
        /// </summary>
        public static int Weakest(LandslideHazard hazard, float waterRise, Func<int, float> seismicK, ICollection<int> resting, out float fs)
        {
            fs = LandslideRisk.MaxFs;
            int best = -1;
            if (hazard == null) return -1;
            for (int n = 0; n < hazard.Count; n++)
            {
                int key = hazard.KeyAt(n);
                if (resting != null && resting.Contains(key)) continue;
                float k = seismicK != null ? seismicK(key) : 0f;
                float f = LandslideRisk.FactorOfSafety(hazard.SurfaceAt(n), waterRise, k);
                if (best < 0 || f < fs)
                {
                    fs = f;
                    best = key;
                }
            }

            return best;
        }

        /// <summary>
        /// Seeds of separate slides under the conditions: cells under
        /// <see cref="SlideFs"/>, weakest first, each at least
        /// <see cref="SeedSpacing"/> cells from the ones before, at most
        /// <paramref name="max"/>.
        /// </summary>
        public static List<int> Seeds(LandslideHazard hazard, float waterRise, Func<int, float> seismicK, ICollection<int> resting, int max)
        {
            var failing = new List<(float fs, int key)>();
            if (hazard != null)
            {
                for (int n = 0; n < hazard.Count; n++)
                {
                    int key = hazard.KeyAt(n);
                    if (resting != null && resting.Contains(key)) continue;
                    float k = seismicK != null ? seismicK(key) : 0f;
                    float f = LandslideRisk.FactorOfSafety(hazard.SurfaceAt(n), waterRise, k);
                    if (f < SlideFs) failing.Add((f, key));
                }
            }

            failing.Sort((a, b) => a.fs != b.fs ? a.fs.CompareTo(b.fs) : a.key.CompareTo(b.key));
            var seeds = new List<int>();
            foreach ((float _, int key) in failing)
            {
                if (seeds.Count >= max) break;
                bool near = false;
                foreach (int s in seeds)
                {
                    if (Math.Abs(hazard.IOf(s) - hazard.IOf(key)) < SeedSpacing && Math.Abs(hazard.JOf(s) - hazard.JOf(key)) < SeedSpacing)
                    {
                        near = true;
                        break;
                    }
                }

                if (!near) seeds.Add(key);
            }

            return seeds;
        }

        /// <summary>How many cells may slide together for a severity: 4 (a small slip) to 24 (a hillside).</summary>
        public static int MaxCells(double severity) => 4 + (int)Math.Round(20 * DisasterKind.Clamp01(severity));

        /// <summary>The severity of a slide of so many cells (the inverse of <see cref="MaxCells"/>).</summary>
        public static double SeverityOf(int cells) => DisasterKind.Clamp01((cells - 4) / 20.0);
    }

    /// <summary>
    /// What one slide moves (issue #350). From a seed cell, the neighbours
    /// that are close to going too slide with it (up to the severity's
    /// <see cref="LandslideTriggers.MaxCells"/>), each losing the ground over
    /// its slip plane. The debris runs down the steepest way from the lowest
    /// of them until the line from the crown down to it is flatter than the
    /// reach angle of a slide that size (the Fahrböschung: big slides run
    /// farther), or it reaches water, and spreads, loosened by a quarter, over
    /// the cells it passes, as wide as the source.
    /// </summary>
    public static class LandslidePlanner
    {
        /// <summary>Earth loosens as it slides: debris takes this much more room.</summary>
        public const float Bulking = 1.25f;

        /// <summary>Deepest debris, metres (more spreads no thicker).</summary>
        public const float MaxDepositM = 5f;

        /// <summary>Longest run, metres.</summary>
        public const float MaxRunoutM = 1_200f;

        /// <summary>
        /// The reach angle's tangent (drop over run from crown to toe) of a
        /// slide of so many m³: about 0.5 for a small slip, 0.25 for a
        /// hundred thousand m³ and more (Corominas 1996, in steps).
        /// </summary>
        public static float ReachTangent(float volumeM3) =>
            volumeM3 <= 1_000f ? 0.5f : volumeM3 <= 10_000f ? 0.4f : volumeM3 <= 100_000f ? 0.32f : 0.25f;

        /// <summary>The eight ways round a cell, starting east and going round.</summary>
        static readonly int[] s_Di = { 1, 1, 0, -1, -1, -1, 0, 1 };
        static readonly int[] s_Dj = { 0, 1, 1, 1, 0, -1, -1, -1 };

        /// <summary>
        /// Plans a slide from <paramref name="seedKey"/> under the conditions
        /// (the seed goes whatever its factor of safety: the caller decided).
        /// <paramref name="heightAt"/> is the ground now, <paramref name="isWater"/>
        /// whether water stands at a point (null: never). An empty plan when the
        /// seed is not a hazard cell.
        /// </summary>
        public static LandslidePlan Plan(LandslideHazard hazard, int seedKey, int maxCells, float waterRise, Func<int, float> seismicK,
            Func<float, float, float> heightAt, Func<float, float, bool> isWater)
        {
            if (hazard == null) throw new ArgumentNullException(nameof(hazard));
            if (heightAt == null) throw new ArgumentNullException(nameof(heightAt));
            var plan = new LandslidePlan { CellSize = hazard.CellSize };
            if (!hazard.TryGet(seedKey, out SlipSurface seed)) return plan;
            maxCells = Math.Max(1, maxCells);

            // The source: the seed and its weak neighbours, breadth first in a fixed order.
            var source = new List<int> { seedKey };
            var depth = new Dictionary<int, float> { [seedKey] = seed.Depth };
            var queue = new Queue<int>();
            queue.Enqueue(seedKey);
            while (queue.Count > 0 && source.Count < maxCells)
            {
                int key = queue.Dequeue();
                int ci = hazard.IOf(key), cj = hazard.JOf(key);
                for (int d = 0; d < 8 && source.Count < maxCells; d++)
                {
                    int ni = ci + s_Di[d], nj = cj + s_Dj[d];
                    if ((uint)ni >= (uint)hazard.CellsX || (uint)nj >= (uint)hazard.CellsZ) continue;
                    int nk = hazard.Key(ni, nj);
                    if (depth.ContainsKey(nk) || !hazard.TryGet(nk, out SlipSurface s)) continue;
                    float k = seismicK != null ? seismicK(nk) : 0f;
                    if (!(LandslideRisk.FactorOfSafety(s, waterRise, k) < LandslideTriggers.SpreadFs)) continue;
                    depth[nk] = s.Depth;
                    source.Add(nk);
                    queue.Enqueue(nk);
                }
            }

            source.Sort();
            float area = hazard.CellSize * hazard.CellSize;
            float volume = 0f, sx = 0f, sz = 0f;
            float crownY = float.NegativeInfinity, lowY = float.PositiveInfinity;
            int crown = source[0], low = source[0];
            foreach (int key in source)
            {
                float x = hazard.CellX(hazard.IOf(key)), z = hazard.CellZ(hazard.JOf(key));
                float y = heightAt(x, z);
                volume += depth[key] * area;
                sx += x;
                sz += z;
                if (y > crownY || (y == crownY && key < crown))
                {
                    crownY = y;
                    crown = key;
                }

                if (y < lowY || (y == lowY && key < low))
                {
                    lowY = y;
                    low = key;
                }

                plan.Source.Add(new LandslideCell(key, -depth[key]));
            }

            plan.VolumeM3 = volume;
            plan.X = sx / source.Count;
            plan.Z = sz / source.Count;
            plan.CrownX = hazard.CellX(hazard.IOf(crown));
            plan.CrownZ = hazard.CellZ(hazard.JOf(crown));

            // The run: down the steepest way from the lowest source cell.
            float reach = ReachTangent(volume);
            float step = hazard.CellSize;
            float px = hazard.CellX(hazard.IOf(low)), pz = hazard.CellZ(hazard.JOf(low)), py = lowY;
            float run = Distance(plan.CrownX, plan.CrownZ, px, pz);
            float dirX = px - plan.CrownX, dirZ = pz - plan.CrownZ;
            Normalise(ref dirX, ref dirZ);
            var path = new List<(float x, float z)>();
            int steps = (int)(MaxRunoutM / step);
            for (int s = 0; s < steps; s++)
            {
                // The lowest of the ways ahead (not back up the run).
                float bestY = float.PositiveInfinity, bx = 0f, bz = 0f, bdx = 0f, bdz = 0f;
                for (int d = 0; d < 8; d++)
                {
                    float ux = s_Di[d], uz = s_Dj[d];
                    Normalise(ref ux, ref uz);
                    if (ux * dirX + uz * dirZ < -1e-3f && (dirX != 0f || dirZ != 0f)) continue;
                    float qx = px + ux * step, qz = pz + uz * step;
                    float qy = heightAt(qx, qz);
                    if (qy < bestY)
                    {
                        bestY = qy;
                        bx = qx;
                        bz = qz;
                        bdx = ux;
                        bdz = uz;
                    }
                }

                if (!(bestY < py) && (dirX != 0f || dirZ != 0f))
                {
                    // Level or rising ground ahead: the debris carries straight on as far as its reach.
                    bx = px + dirX * step;
                    bz = pz + dirZ * step;
                    bestY = heightAt(bx, bz);
                    bdx = dirX;
                    bdz = dirZ;
                }

                float nextRun = run + step;
                if (crownY - bestY < reach * nextRun) break;
                px = bx;
                pz = bz;
                py = bestY;
                run = nextRun;
                dirX = bdx;
                dirZ = bdz;
                path.Add((px, pz));
                if (isWater != null && isWater(px, pz))
                {
                    plan.IntoWater = true;
                    break;
                }
            }

            plan.ToeX = px;
            plan.ToeZ = pz;
            plan.RunoutM = run;
            plan.DropM = crownY - py;

            // The debris: over the cells of the run, as wide as the source; at the foot of the source when it did not run.
            int half = Math.Max(1, (int)Math.Sqrt(source.Count) / 2);
            var cover = new SortedSet<int>();
            if (path.Count == 0) path.Add((hazard.CellX(hazard.IOf(low)), hazard.CellZ(hazard.JOf(low))));
            foreach ((float x, float z) in path)
            {
                hazard.CellOf(x, z, out int ci, out int cj);
                for (int dj = -half; dj <= half; dj++)
                {
                    for (int di = -half; di <= half; di++)
                    {
                        int ni = ci + di, nj = cj + dj;
                        if ((uint)ni >= (uint)hazard.CellsX || (uint)nj >= (uint)hazard.CellsZ) continue;
                        int nk = hazard.Key(ni, nj);
                        if (!depth.ContainsKey(nk)) cover.Add(nk);
                    }
                }
            }

            if (cover.Count > 0)
            {
                float thick = volume * Bulking / (cover.Count * area);
                if (thick > MaxDepositM) thick = MaxDepositM;
                foreach (int key in cover) plan.Deposit.Add(new LandslideCell(key, thick));
            }

            return plan;
        }

        static float Distance(float ax, float az, float bx, float bz)
        {
            float dx = bx - ax, dz = bz - az;
            return (float)Math.Sqrt(dx * dx + dz * dz);
        }

        static void Normalise(ref float x, ref float z)
        {
            float l = (float)Math.Sqrt(x * x + z * z);
            if (l > 1e-6f)
            {
                x /= l;
                z /= l;
            }
            else
            {
                x = 0f;
                z = 0f;
            }
        }
    }

    /// <summary>What a slide did, the simulation's count (<see cref="ILandslideWorld.Apply"/>).</summary>
    public struct LandslideLosses
    {
        /// <summary>For the scheduler's toll: buildings damaged and destroyed, the repairs and the clearing of the debris (people hurt are the response's, #359).</summary>
        public DisasterToll Toll;

        /// <summary>Road segments and utility lines buried or undermined.</summary>
        public int Roads, Lines;

        /// <summary>Things (buildings, roads, lines) it put out of use or destroyed.</summary>
        public int OutOfUse;
    }

    /// <summary>
    /// What the landslide kind needs of the game (issue #350), set by the
    /// simulation (<c>LandslideSession</c>); tests give their own. Main thread.
    /// </summary>
    public interface ILandslideWorld
    {
        /// <summary>The map's slopes that can slide, up to date; null without a map.</summary>
        LandslideHazard Hazard { get; }

        /// <summary>How far the water table stands above its ordinary level now, from the rain of the last days, metres.</summary>
        float WaterRise { get; }

        /// <summary>The ground now, metres.</summary>
        float HeightAt(float x, float z);

        /// <summary>Whether water stands at a point.</summary>
        bool IsWater(float x, float z);

        /// <summary>Moves the ground, damages what the slide reaches and counts it. <paramref name="warned"/>: people were told to leave.</summary>
        LandslideLosses Apply(Disaster d, LandslidePlan plan, bool warned, long nowMs);
    }

    /// <summary>One landslide disaster's state (<see cref="Disaster.Data"/>), saved by <see cref="LandslideKind"/>.</summary>
    public sealed class LandslideRecord
    {
        public LandslideTrigger Trigger;

        /// <summary>The cell it starts from (a key of the hazard's cells).</summary>
        public int SeedKey = -1;

        /// <summary>The conditions it went under: the water table's rise, metres, and the shaking's push at the seed.</summary>
        public float WaterRise, SeismicK;

        /// <summary>The slide as it happened; null before it strikes, or when there was nothing to slide.</summary>
        public LandslidePlan Plan;

        public LandslideLosses Losses;

        public const byte FormatVersion = 1;

        public void Write(BinaryWriter w)
        {
            w.Write(FormatVersion);
            w.Write((byte)Trigger);
            w.Write(SeedKey);
            w.Write(WaterRise);
            w.Write(SeismicK);
            DisasterToll t = Losses.Toll;
            w.Write(t.Damaged);
            w.Write(t.Destroyed);
            w.Write(t.Deaths);
            w.Write(t.Injured);
            w.Write(t.Evacuated);
            w.Write(t.CostCents);
            w.Write(Losses.Roads);
            w.Write(Losses.Lines);
            w.Write(Losses.OutOfUse);
            w.Write(Plan != null);
            Plan?.Write(w);
        }

        public static LandslideRecord Read(BinaryReader r)
        {
            byte version = r.ReadByte();
            if (version != FormatVersion) throw new InvalidDataException($"Unknown landslide format {version}.");
            var rec = new LandslideRecord
            {
                Trigger = (LandslideTrigger)r.ReadByte(),
                SeedKey = r.ReadInt32(),
                WaterRise = r.ReadSingle(),
                SeismicK = r.ReadSingle(),
            };
            rec.Losses.Toll = new DisasterToll
            {
                Damaged = r.ReadInt32(),
                Destroyed = r.ReadInt32(),
                Deaths = r.ReadInt32(),
                Injured = r.ReadInt32(),
                Evacuated = r.ReadInt32(),
                CostCents = r.ReadInt64(),
            };
            rec.Losses.Roads = r.ReadInt32();
            rec.Losses.Lines = r.ReadInt32();
            rec.Losses.OutOfUse = r.ReadInt32();
            if (r.ReadBoolean()) rec.Plan = LandslidePlan.Read(r);
            return rec;
        }
    }

    /// <summary>
    /// The landslide disaster (issue #350). It never comes from the
    /// scheduler's hourly draws: rain and earthquakes set it off through the
    /// simulation's landslide session, which watches the slopes
    /// (<see cref="LandslideTriggers"/>) and starts one with a
    /// <see cref="LandslideRecord"/> handed in <see cref="Next"/>. A slide
    /// set off by rain creeps for an hour first (its warning phase: a
    /// landslide sensor in range warns, #357); one shaken loose by a quake,
    /// or set off by hand, goes at once. It strikes for ten minutes, then
    /// the debris is cleared for two weeks.
    /// </summary>
    public sealed class LandslideKind : DisasterKind
    {
        public override string Id => DisasterIds.Landslide;

        public override string Name => Translations.Mark("Landslide");

        public override DisasterHazard Hazards => DisasterHazard.Ground;

        /// <summary>Never drawn at random: the weather and the quakes decide.</summary>
        public override double YearlyRate => 0d;

        public override IReadOnlyList<string> Needs => s_Needs;

        static readonly string[] s_Needs = { DisasterFeatures.Slope };

        /// <summary>Several slopes can go in one storm or one quake.</summary>
        public override int MaxActive => 16;

        /// <summary>The game's side (the ground, the damage); null: a slide does nothing but its notice.</summary>
        public static ILandslideWorld World;

        /// <summary>The record for the next landslide started (the session sets it just before <c>Start</c>); taken by <see cref="OnScheduled"/>.</summary>
        public static LandslideRecord Next;

        /// <summary>A rain-soaked slope creeps for this long before it goes.</summary>
        public const long CreepMs = DisasterTime.Hour;

        public override long LeadTimeMs(double severity) => CreepMs;

        public override long ImpactMs(double severity) => 10 * DisasterTime.Minute;

        public override long AftermathMs(double severity) => 14 * DisasterTime.Day;

        /// <summary>The ground about to go and the slope under it: 100 to 400 m.</summary>
        public override float RadiusM(double severity) => (float)(100 + 300 * Clamp01(severity));

        public override void OnScheduled(Disaster d, DisasterContext ctx)
        {
            LandslideRecord rec = Next ?? new LandslideRecord { Trigger = d.Origin == DisasterOrigin.Natural ? LandslideTrigger.Rain : LandslideTrigger.ByHand };
            Next = null;
            if (d.Origin == DisasterOrigin.ByHand || d.Origin == DisasterOrigin.Scripted) rec.Trigger = LandslideTrigger.ByHand;
            if (rec.SeedKey < 0) rec.SeedKey = SeedNear(World?.Hazard, d.Place.X, d.Place.Z, d.RadiusM);
            d.Data = rec;

            // Only rain gives the slope time to creep; a quake's and a hand's slides go at once.
            if (rec.Trigger != LandslideTrigger.Rain)
            {
                d.ImpactMs = d.ScheduledMs;
                d.AftermathMs = d.ImpactMs + ImpactMs(d.Severity);
                d.OverMs = d.AftermathMs + AftermathMs(d.Severity);
            }
        }

        /// <summary>The riskiest hazard cell within <paramref name="radiusM"/> of a point (equal ones by key), -1 when none.</summary>
        public static int SeedNear(LandslideHazard hazard, float x, float z, float radiusM)
        {
            if (hazard == null || hazard.Count == 0) return -1;
            float r2 = radiusM * radiusM;
            int best = -1;
            float bestFs = float.MaxValue;
            for (int n = 0; n < hazard.Count; n++)
            {
                int key = hazard.KeyAt(n);
                float dx = hazard.CellX(hazard.IOf(key)) - x, dz = hazard.CellZ(hazard.JOf(key)) - z;
                if (dx * dx + dz * dz > r2) continue;
                float fs = LandslideRisk.FactorOfSafety(hazard.SurfaceAt(n), LandslideRisk.Soaked, 0f);
                if (fs < bestFs)
                {
                    bestFs = fs;
                    best = key;
                }
            }

            return best;
        }

        public override void OnImpact(Disaster d, DisasterContext ctx)
        {
            if (!(d.Data is LandslideRecord rec)) d.Data = rec = new LandslideRecord { Trigger = LandslideTrigger.ByHand };
            ILandslideWorld world = World;
            LandslideHazard hazard = world?.Hazard;
            if (hazard == null) return;
            if (rec.SeedKey < 0 || !hazard.TryGet(rec.SeedKey, out _)) rec.SeedKey = SeedNear(hazard, d.Place.X, d.Place.Z, d.RadiusM);
            if (rec.SeedKey < 0) return; // nothing here can slide

            // By hand the slope goes as if soaked; otherwise under the conditions it went under (the worse of then and now).
            float rise = rec.Trigger == LandslideTrigger.ByHand ? LandslideRisk.Soaked : Math.Max(rec.WaterRise, world.WaterRise);
            float k = rec.SeismicK;
            LandslidePlan plan = LandslidePlanner.Plan(hazard, rec.SeedKey, LandslideTriggers.MaxCells(d.Severity), rise, k > 0f ? (_ => k) : (Func<int, float>)null,
                world.HeightAt, world.IsWater);
            if (plan.IsEmpty) return;
            rec.Plan = plan;
            rec.Losses = world.Apply(d, plan, d.Warned, ctx.NowMs);
            if (!rec.Losses.Toll.IsZero) ctx.Scheduler?.Report(d, rec.Losses.Toll, ctx.NowMs);
        }

        /// <summary>
        /// How hard it hits a point: before it goes, the slope round its seed
        /// (for evacuation); while it strikes and after, the ground it took or
        /// buried, 1 from 2 m of change.
        /// </summary>
        public override float IntensityAt(Disaster d, float x, float z, long nowMs)
        {
            if (d == null || d.Phase == DisasterPhase.Over) return 0f;
            if (!(d.Data is LandslideRecord rec) || rec.Plan == null || World?.Hazard == null)
            {
                if (d.Phase != DisasterPhase.Warning) return 0f;
                float r = d.RadiusM;
                float dx = x - d.Place.X, dz = z - d.Place.Z;
                float dist = (float)Math.Sqrt(dx * dx + dz * dz);
                if (!(r > 0f) || dist >= r) return 0f;
                float fall = 1f - dist / r;
                return (float)Clamp01(0.5 + 0.5 * d.Severity) * fall * fall * (3f - 2f * fall);
            }

            LandslideHazard h = World.Hazard;
            h.CellOf(x, z, out int i, out int j);
            float change = Math.Abs(rec.Plan.ChangeAt(h.Key(i, j)));
            return change >= 2f ? 1f : change / 2f;
        }

        public override bool PostsOwnNotices => true;

        public override void WriteData(Disaster d, BinaryWriter w) => (d.Data as LandslideRecord ?? new LandslideRecord()).Write(w);

        public override void ReadData(Disaster d, BinaryReader r, int length)
        {
            if (length > 0) d.Data = LandslideRecord.Read(r);
        }
    }
}
