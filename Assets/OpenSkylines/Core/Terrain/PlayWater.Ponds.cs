using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Terrain
{
    /// <summary>
    /// Flood water left behind a flood wall or levee (issue #571): a
    /// <see cref="WaterBodyKind.Pond"/> body in the play-time water. While the
    /// flood it was cut off from still stands, that flood holds the pond's
    /// samples as its barrier (<see cref="FloodId"/>, <c>Cells</c>), so the
    /// pond keeps them; when the flood rises over the pond's sill again it
    /// takes them back. Rain fills a pond, the sun and the ground take a
    /// little, and storm pumps beside it drain it
    /// (<see cref="PlayWater.DrainPond"/>). Saved with the bodies by
    /// <c>core.play-water</c>.
    /// </summary>
    public sealed class FloodPond
    {
        /// <summary>Its body in the play-time water.</summary>
        public int BodyId { get; internal set; }

        /// <summary>The flood it was cut off from while that stands; 0 after.</summary>
        public int FloodId { get; internal set; }

        /// <summary>The samples that flood gave up to it (its barrier while it stands).</summary>
        internal readonly List<(int i, int j)> Cells = new List<(int i, int j)>();

        /// <summary>Water pumped out of it, and rain that fell on it, cubic metres since it was left.</summary>
        public double PumpedM3 { get; internal set; }
        public double RainM3 { get; internal set; }

        /// <summary>Storm water the drains let into it, cubic metres since it was left.</summary>
        public double DrainedInM3 { get; internal set; }
    }

    public sealed partial class PlayWater
    {
        /// <summary>A pond holding less than this goes (cubic metres).</summary>
        public const double MinPondM3 = 5d;

        /// <summary>What a pond loses to the sun and the ground, millimetres a day over its water.</summary>
        public const double PondLossMmPerDay = 8d;

        /// <summary>Water standing less than this over the ground is not a pond, metres.</summary>
        const float PondSlack = 0.01f;

        /// <summary>A flood taken away leaves as ponds only the basins whose sill stands this far above its bottom (not hollows in the river bed).</summary>
        const float RemovalSill = 0.25f;

        readonly List<FloodPond> m_Ponds = new List<FloodPond>();

        // Samples of flood walls and levees (not quays): ponds form only against them. Put back with the crests.
        readonly HashSet<long> m_Defences = new HashSet<long>();
        bool m_Pondering;

        sealed class PendingPond
        {
            public List<(int i, int j)> Cells;
            public int SeedI, SeedJ, MinI, MinJ, MaxI, MaxJ;
            public float Level, Full;
        }

        /// <summary>The ponds behind flood defences, by body id.</summary>
        public IReadOnlyList<FloodPond> Ponds => m_Ponds;

        /// <summary>The pond whose body this is; null for any other body.</summary>
        public FloodPond Pond(int bodyId)
        {
            foreach (FloodPond p in m_Ponds)
            {
                if (p.BodyId == bodyId) return p;
            }

            return null;
        }

        /// <summary>
        /// The samples of the flood walls and levees (issue #571): water a
        /// flood leaves against them stays as a pond. Set with the crests
        /// (<see cref="SetCrests"/>), before them; not saved (the waterworks put them back).
        /// </summary>
        public void SetDefences(IEnumerable<(int i, int j)> cells)
        {
            m_Defences.Clear();
            if (cells == null) return;
            foreach ((int i, int j) in cells)
            {
                if (i >= 0 && j >= 0 && i < SamplesX && j < SamplesZ) m_Defences.Add(CellKey(i, j));
            }
        }

        /// <summary>Whether a flood wall or levee stands on sample (i, j).</summary>
        public bool IsDefence(int i, int j) => m_Defences.Contains(CellKey(i, j));

        /// <summary>
        /// Moves every pond on by <paramref name="seconds"/>: rain at
        /// <paramref name="rainMmPerHour"/> on its basin (the land below its
        /// sill), less <see cref="PondLossMmPerDay"/> over its water. A pond
        /// left with less than <see cref="MinPondM3"/> goes; one full to its
        /// sill spills the rest.
        /// </summary>
        public void StepPonds(double seconds, double rainMmPerHour)
        {
            if (m_Ponds.Count == 0 || !(seconds > 0)) return;
            var ids = new List<int>(m_Ponds.Count);
            foreach (FloodPond p in m_Ponds) ids.Add(p.BodyId);
            ids.Sort();
            foreach (int id in ids)
            {
                WaterBody body = Get(id);
                FloodPond pond = Pond(id);
                if (body == null || pond == null) continue;
                double rain = Math.Max(0d, rainMmPerHour) / 1000d * seconds / 3600d * body.Table.AreaAt(body.FullLevel);
                double loss = PondLossMmPerDay / 1000d * seconds / 86400d * body.Area;
                pond.RainM3 += rain;
                ChangePond(body, rain - loss);
            }
        }

        /// <summary>Takes up to <paramref name="m3"/> cubic metres out of a pond (pumped); returns what it held of that.</summary>
        public double DrainPond(int bodyId, double m3)
        {
            WaterBody body = Get(bodyId);
            FloodPond pond = Pond(bodyId);
            if (body == null || pond == null || !(m3 > 0)) return 0d;
            double taken = Math.Min(m3, body.Volume);
            pond.PumpedM3 += taken;
            ChangePond(body, -taken);
            return taken;
        }

        /// <summary>The pond (lowest body id) wet within <paramref name="reachM"/> of a point; 0 where none is.</summary>
        public int PondNear(float x, float z, float reachM)
        {
            if (m_Ponds.Count == 0) return 0;
            int r = (int)Math.Ceiling(Math.Max(0f, reachM) / CellSize);
            int ci = CellX(x), cj = CellZ(z), best = 0;
            for (int j = Math.Max(0, cj - r); j <= Math.Min(SamplesZ - 1, cj + r); j++)
            {
                for (int i = Math.Max(0, ci - r); i <= Math.Min(SamplesX - 1, ci + r); i++)
                {
                    int id = BodyAt(i, j);
                    if (id == 0 || (best != 0 && id >= best)) continue;
                    if (Get(id)?.Kind == WaterBodyKind.Pond) best = id;
                }
            }

            return best;
        }

        /// <summary>
        /// The pond (lowest body id) whose basin (the land below its sill, wet
        /// now or not) lies within <paramref name="reachM"/> of a point: where a
        /// storm drain ending there lets its water in. 0 where none does.
        /// </summary>
        public int PondBasinNear(float x, float z, float reachM)
        {
            if (m_Ponds.Count == 0) return 0;
            int r = (int)Math.Ceiling(Math.Max(0f, reachM) / CellSize);
            int ci = CellX(x), cj = CellZ(z), best = 0;
            for (int j = Math.Max(0, cj - r); j <= Math.Min(SamplesZ - 1, cj + r); j++)
            {
                for (int i = Math.Max(0, ci - r); i <= Math.Min(SamplesX - 1, ci + r); i++)
                {
                    FillLevelAt(i, j, out int id);
                    if (id == 0 || (best != 0 && id >= best)) continue;
                    if (Get(id)?.Kind == WaterBodyKind.Pond) best = id;
                }
            }

            return best;
        }

        /// <summary>Lets <paramref name="m3"/> cubic metres into a pond (storm water from the drains, #571); what its sill cannot hold spills. Returns what it took.</summary>
        public double FillPond(int bodyId, double m3)
        {
            WaterBody body = Get(bodyId);
            FloodPond pond = Pond(bodyId);
            if (body == null || pond == null || !(m3 > 0)) return 0d;
            double before = body.Volume;
            pond.DrainedInM3 += m3;
            ChangePond(body, m3);
            return Get(bodyId) != null ? body.Volume - before : 0d;
        }

        void ChangePond(WaterBody body, double m3)
        {
            double volume = body.Volume + m3;
            if (volume < MinPondM3) Remove(body.Id);
            else SetVolume(body.Id, volume);
        }

        // ------------------------------------------------------------------ ponds made and taken back

        float GroundOrCrest(int i, int j)
        {
            float g = m_Ground(i, j);
            if (m_Crests.Count > 0 && m_Crests.TryGetValue(CellKey(i, j), out float crest) && crest > g) g = crest;
            return g;
        }

        bool DefenceWithin(WaterBody b)
        {
            if (m_Defences.Count == 0) return false;
            foreach (long key in m_Defences)
            {
                int i = (int)(uint)key, j = (int)(key >> 32);
                if (i >= b.MinI - 1 && i <= b.MaxI + 1 && j >= b.MinJ - 1 && j <= b.MaxJ + 1) return true;
            }

            return false;
        }

        bool DefenceNear(int i, int j)
        {
            for (int dj = -1; dj <= 1; dj++)
            {
                for (int di = -1; di <= 1; di++)
                {
                    if (m_Defences.Contains(CellKey(i + di, j + dj))) return true;
                }
            }

            return false;
        }

        /// <summary>
        /// A flood going down to <paramref name="newLevel"/>: the basins it
        /// leaves (samples wet now, dry then, below their sill) against a
        /// flood defence keep their water up to the sill. Returns whether any did.
        /// </summary>
        bool CutOffFalling(WaterBody flood, float newLevel)
        {
            if (m_Pondering || flood.Kind != WaterBodyKind.Flood || !DefenceWithin(flood)) return false;
            float old = flood.Level;
            var cut = new Dictionary<long, float>();
            foreach ((int i, int j, float fill) in CellsOf(flood.Id))
            {
                if (!(fill < old) || fill < newLevel) continue;
                if (!(GroundOrCrest(i, j) < fill - PondSlack)) continue;
                cut[CellKey(i, j)] = fill;
            }

            List<PendingPond> ponds = Gather(cut, sill => (sill, sill));
            if (ponds == null) return false;
            m_Pondering = true;
            try
            {
                Hold(flood, ponds);
                AddPonds(ponds, flood.Id);
            }
            finally
            {
                m_Pondering = false;
            }

            return true;
        }

        /// <summary>A flood taken away: the basins against a flood defence that held its water above its bottom, still to be made (after it has gone).</summary>
        List<PendingPond> CutOffAtRemoval(WaterBody flood)
        {
            if (m_Pondering || flood.Kind != WaterBodyKind.Flood || !DefenceWithin(flood)) return null;
            float old = flood.Level, floor = flood.Table.Bottom + RemovalSill;
            var cut = new Dictionary<long, float>();
            foreach ((int i, int j, float fill) in CellsOf(flood.Id))
            {
                if (!(fill < old) || !(fill > floor)) continue;
                if (!(GroundOrCrest(i, j) < fill - PondSlack)) continue;
                cut[CellKey(i, j)] = fill;
            }

            return Gather(cut, sill => (sill, sill));
        }

        /// <summary>The wet samples of every flood meeting samples i0..i1, j0..j1, with their fill levels, before the crests change.</summary>
        List<(WaterBody flood, Dictionary<long, float> wet)> WetFloodsMeeting(int i0, int j0, int i1, int j1)
        {
            if (m_Pondering || m_Defences.Count == 0) return null;
            List<(WaterBody, Dictionary<long, float>)> result = null;
            foreach (WaterBody b in m_Bodies)
            {
                if (b.Kind != WaterBodyKind.Flood || b.MinI > i1 || b.MaxI < i0 || b.MinJ > j1 || b.MaxJ < j0) continue;
                var wet = new Dictionary<long, float>();
                foreach ((int i, int j, float fill) in CellsOf(b.Id))
                {
                    if (fill < b.Level) wet[CellKey(i, j)] = fill;
                }

                if (wet.Count == 0) continue;
                result ??= new List<(WaterBody, Dictionary<long, float>)>();
                result.Add((b, wet));
            }

            return result;
        }

        /// <summary>After the crests changed: what a flood had wet and now cannot reach (a gate shut, a breach mended) stays at the flood's level.</summary>
        void CutOffByCrests(List<(WaterBody flood, Dictionary<long, float> wet)> before)
        {
            if (before == null) return;
            foreach ((WaterBody flood, Dictionary<long, float> wet) in before)
            {
                if (Get(flood.Id) == null) continue;
                float level = flood.Level;
                var cut = new Dictionary<long, float>();
                foreach (long key in wet.Keys)
                {
                    int i = (int)(uint)key, j = (int)(key >> 32);
                    float fill = FillLevelAt(i, j, out int owner);
                    if (owner == flood.Id && fill < level) continue;   // still the flood's
                    if (owner != flood.Id && owner != 0) continue;     // another body's now
                    if (!(GroundOrCrest(i, j) < level - PondSlack)) continue;
                    cut[key] = owner == flood.Id ? fill : float.PositiveInfinity;
                }

                List<PendingPond> ponds = Gather(cut, sill => (level, float.IsPositiveInfinity(sill) ? level : Math.Max(level, sill)));
                if (ponds == null) continue;
                m_Pondering = true;
                try
                {
                    Hold(flood, ponds);
                    AddPonds(ponds, flood.Id);
                }
                finally
                {
                    m_Pondering = false;
                }
            }
        }

        /// <summary>
        /// The samples cut off, in pieces (four neighbours), each with its
        /// level and sill from the least value of its samples; only pieces
        /// against a flood defence holding at least <see cref="MinPondM3"/>.
        /// In a fixed order (by sample). Null when none.
        /// </summary>
        List<PendingPond> Gather(Dictionary<long, float> cut, Func<float, (float level, float full)> levels)
        {
            if (cut.Count == 0) return null;
            var keys = new List<long>(cut.Keys);
            keys.Sort();
            var seen = new HashSet<long>();
            var piece = new List<long>();
            List<PendingPond> result = null;
            double cellArea = (double)CellSize * CellSize;

            void Next(int ni, int nj)
            {
                if (ni < 0 || nj < 0 || ni >= SamplesX || nj >= SamplesZ) return;
                long k = CellKey(ni, nj);
                if (cut.ContainsKey(k) && seen.Add(k)) piece.Add(k);
            }

            foreach (long start in keys)
            {
                if (!seen.Add(start)) continue;
                piece.Clear();
                piece.Add(start);
                float least = float.PositiveInfinity;
                for (int q = 0; q < piece.Count; q++)
                {
                    long key = piece[q];
                    least = Math.Min(least, cut[key]);
                    int i = (int)(uint)key, j = (int)(key >> 32);
                    Next(i + 1, j);
                    Next(i - 1, j);
                    Next(i, j + 1);
                    Next(i, j - 1);
                }

                (float level, float full) = levels(least);
                bool defended = false;
                double volume = 0d;
                float lowest = float.PositiveInfinity;
                long seedKey = long.MaxValue;
                var p = new PendingPond { Cells = new List<(int i, int j)>(piece.Count), MinI = int.MaxValue, MinJ = int.MaxValue, MaxI = int.MinValue, MaxJ = int.MinValue };
                foreach (long key in piece)
                {
                    int i = (int)(uint)key, j = (int)(key >> 32);
                    p.Cells.Add((i, j));
                    float g = GroundOrCrest(i, j);
                    if (g < level) volume += (level - g) * cellArea;
                    if (g < lowest || (g == lowest && key < seedKey))
                    {
                        lowest = g;
                        seedKey = key;
                        p.SeedI = i;
                        p.SeedJ = j;
                    }

                    p.MinI = Math.Min(p.MinI, i);
                    p.MinJ = Math.Min(p.MinJ, j);
                    p.MaxI = Math.Max(p.MaxI, i);
                    p.MaxJ = Math.Max(p.MaxJ, j);
                    if (!defended) defended = DefenceNear(i, j);
                }

                if (!defended || volume < MinPondM3 || !(lowest < level)) continue;
                p.Cells.Sort();
                p.Level = level;
                p.Full = Math.Max(level, full);
                result ??= new List<PendingPond>();
                result.Add(p);
            }

            return result;
        }

        /// <summary>The flood gives the ponds' samples up: they become its barrier while the ponds stand.</summary>
        void Hold(WaterBody flood, List<PendingPond> ponds)
        {
            foreach (PendingPond p in ponds) flood.BarrierCells.AddRange(p.Cells);
            flood.BarrierCells.Sort();
            for (int m = flood.BarrierCells.Count - 1; m > 0; m--)
            {
                if (flood.BarrierCells[m] == flood.BarrierCells[m - 1]) flood.BarrierCells.RemoveAt(m);
            }

            Reshape(flood);
        }

        void AddPonds(List<PendingPond> ponds, int floodId)
        {
            if (ponds == null) return;
            bool was = m_Pondering;
            m_Pondering = true;
            try
            {
                foreach (PendingPond p in ponds)
                {
                    WaterBody body = Add(WaterBodyKind.Pond, p.SeedI, p.SeedJ, p.MinI - 1, p.MinJ - 1, p.MaxI + 1, p.MaxJ + 1, p.Full, p.Level);
                    if (body.FullCells == 0)
                    {
                        Remove(body.Id);
                        if (floodId > 0) Release(floodId, p.Cells);
                        continue;
                    }

                    var pond = new FloodPond { BodyId = body.Id, FloodId = floodId };
                    if (floodId > 0) pond.Cells.AddRange(p.Cells);
                    m_Ponds.Add(pond);
                }
            }
            finally
            {
                m_Pondering = was;
            }
        }

        /// <summary>A flood risen over a pond's sill takes it back: the one it was cut off from, or any whose water stands beside it.</summary>
        void TakeBackPonds(WaterBody flood)
        {
            if (m_Pondering || flood.Kind != WaterBodyKind.Flood || m_Ponds.Count == 0) return;
            var back = new List<int>();
            foreach (FloodPond p in m_Ponds)
            {
                WaterBody pond = Get(p.BodyId);
                if (pond == null || !(flood.Level > pond.FullLevel + PondSlack) || !Meets(flood, pond)) continue;
                if (p.FloodId == flood.Id || WetBeside(flood.Id, pond)) back.Add(p.BodyId);
            }

            if (back.Count == 0) return;
            m_Pondering = true;
            try
            {
                foreach (int id in back) Remove(id);
            }
            finally
            {
                m_Pondering = false;
            }
        }

        bool WetBeside(int floodId, WaterBody pond)
        {
            foreach ((int i, int j, float _) in CellsOf(pond.Id))
            {
                if (BodyAt(i + 1, j) == floodId || BodyAt(i - 1, j) == floodId || BodyAt(i, j + 1) == floodId || BodyAt(i, j - 1) == floodId) return true;
            }

            return false;
        }

        /// <summary>A body has gone: a pond's flood takes its samples back; ponds cut off from a flood that went keep theirs.</summary>
        void BodyGone(int id)
        {
            for (int k = m_Ponds.Count - 1; k >= 0; k--)
            {
                FloodPond p = m_Ponds[k];
                if (p.BodyId == id)
                {
                    m_Ponds.RemoveAt(k);
                    if (p.FloodId > 0) Release(p.FloodId, p.Cells);
                }
                else if (p.FloodId == id)
                {
                    p.FloodId = 0;
                    p.Cells.Clear();
                }
            }
        }

        void Release(int floodId, List<(int i, int j)> cells)
        {
            WaterBody flood = Get(floodId);
            if (flood == null || cells.Count == 0) return;
            var drop = new HashSet<(int i, int j)>(cells);
            if (flood.BarrierCells.RemoveAll(c => drop.Contains(c)) > 0) Reshape(flood);
        }

        // ------------------------------------------------------------------ saving

        void WritePonds(BinaryWriter writer)
        {
            writer.Write(m_Ponds.Count);
            foreach (FloodPond p in m_Ponds)
            {
                writer.Write(p.BodyId);
                writer.Write(p.FloodId);
                writer.Write(p.PumpedM3);
                writer.Write(p.RainM3);
                writer.Write(p.DrainedInM3);
                writer.Write(p.Cells.Count);
                foreach ((int i, int j) in p.Cells)
                {
                    writer.Write(i);
                    writer.Write(j);
                }
            }
        }

        void ReadPonds(BinaryReader reader)
        {
            int count = global::OpenSkylines.Core.Saving.BoundedRead.Count(reader, 36, what: "the ponds behind flood defences");
            for (int k = 0; k < count; k++)
            {
                var p = new FloodPond { BodyId = reader.ReadInt32(), FloodId = reader.ReadInt32(), PumpedM3 = reader.ReadDouble(), RainM3 = reader.ReadDouble(), DrainedInM3 = reader.ReadDouble() };
                int cells = global::OpenSkylines.Core.Saving.BoundedRead.Count(reader, 8, what: "a pond's samples");
                for (int m = 0; m < cells; m++) p.Cells.Add((reader.ReadInt32(), reader.ReadInt32()));
                m_Ponds.Add(p);
            }

            m_Ponds.Sort((a, b) => a.BodyId.CompareTo(b.BodyId));
        }
    }
}
