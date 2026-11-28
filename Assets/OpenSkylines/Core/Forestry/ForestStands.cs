using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Sky;

namespace OpenSkylines.Core.Forestry
{
    /// <summary>The trees a stand is mostly of (issue #311).</summary>
    public enum TreeKind : byte
    {
        /// <summary>Pines, spruces, firs: fast, felled at 45 years.</summary>
        Conifer = 0,

        /// <summary>Oaks, beeches, chestnuts: slow, felled at 80 years.</summary>
        Broadleaf = 1,
    }

    /// <summary>What a stand is for, from the land-use plan under it.</summary>
    public enum StandUse : byte
    {
        None = 0,

        /// <summary>Natural land (woods and heath): forestry may fell it once mature, and replants it.</summary>
        Managed = 1,

        /// <summary>Protected land (a reserve): it grows and is never felled.</summary>
        Reserve = 2,
    }

    /// <summary>A stand as read (<see cref="ForestStands.TryGet"/>).</summary>
    public readonly struct Stand
    {
        public readonly StandUse Use;
        public readonly TreeKind Kind;

        /// <summary>Years since it was planted or began to regrow.</summary>
        public readonly float AgeYears;

        /// <summary>Standing timber, cubic metres a hectare.</summary>
        public readonly float VolumePerHa;

        /// <summary>How well trees grow on its soil, 0.35 to 1 (1 on prime soil, <see cref="ForestStands.SiteFactor"/>).</summary>
        public readonly float Site;

        public Stand(StandUse use, TreeKind kind, float age, float volume, float site)
        {
            Use = use;
            Kind = kind;
            AgeYears = age;
            VolumePerHa = volume;
            Site = site;
        }
    }

    /// <summary>
    /// Growth of the two kinds of trees (issue #311): standing volume a
    /// hectare follows a smooth S curve of age (<see cref="Curve"/>, only + and
    /// x, so the same bits everywhere) up to the kind's most, reached at
    /// <see cref="GrowthYears"/>, times the stand's site factor. The rotation
    /// is felled near where the mean yearly growth peaks.
    /// </summary>
    public static class TreeKinds
    {
        /// <summary>Most standing volume on prime soil, m³/ha (European yield tables: pine and spruce 450 to 650, oak and beech 400 to 550).</summary>
        public static float MaxVolume(TreeKind k) => k == TreeKind.Broadleaf ? 450f : 550f;

        /// <summary>Age at which the curve reaches its top, years.</summary>
        public static float GrowthYears(TreeKind k) => k == TreeKind.Broadleaf ? 110f : 60f;

        /// <summary>Age from which forestry fells a managed stand, years.</summary>
        public static float RotationYears(TreeKind k) => k == TreeKind.Broadleaf ? 80f : 45f;

        /// <summary>Age at which the canopy closes, years.</summary>
        public static float CanopyCloseYears(TreeKind k) => k == TreeKind.Broadleaf ? 20f : 15f;

        /// <summary>Oldest age a stand on the map at the start may have, years (uneven-aged woods).</summary>
        public static int MaxStartAge(TreeKind k) => k == TreeKind.Broadleaf ? 140 : 90;

        /// <summary>The S curve, 0 to 1: 3x² - 2x³ of age over <see cref="GrowthYears"/>, 1 beyond.</summary>
        public static double Curve(TreeKind k, double age)
        {
            if (!(age > 0)) return 0;
            double x = age / GrowthYears(k);
            if (x >= 1) return 1;
            return x * x * (3 - 2 * x);
        }

        /// <summary>Standing volume of an untouched stand at an age, m³/ha.</summary>
        public static double VolumeAt(TreeKind k, float site, double age) => MaxVolume(k) * site * Curve(k, age);
    }

    /// <summary>
    /// The map's forest stands (issue #311, docs/design/FORESTRY.md): a grid of
    /// 64 m stands over the natural and protected land of the land-use plan,
    /// each with its kind of trees, age and standing timber. Trees grow every
    /// 30 days (<see cref="StepDay"/>); land newly left to nature regrows from
    /// bare ground; forestry fells mature managed stands, oldest first, and
    /// replants them (<see cref="Fell"/>); the tree cover follows
    /// (<see cref="CanopyAt"/>). Plain C#, deterministic (stands in index
    /// order, ages at the start from a hash of the index), saved by
    /// <see cref="Write"/>.
    /// </summary>
    public sealed class ForestStands
    {
        public const float CellMetres = 64f;

        /// <summary>A stand's area, hectares.</summary>
        public const double StandHectares = CellMetres * CellMetres / 10_000.0;

        /// <summary>Tonnes of logs (green, merchantable) a cubic metre of standing timber gives.</summary>
        public const double TonnesPerCubicMetre = 0.7;

        /// <summary>How far beyond its yard a forestry firm works, metres.</summary>
        public const float ReachMetres = 2_500f;

        /// <summary>Mature timber in reach for a forestry firm to open, tonnes.</summary>
        public const double MinimumMatureTonnes = 1_000;

        /// <summary>Days between growth steps.</summary>
        public const int GrowthIntervalDays = 30;

        /// <summary>The industry resource forests are (core.economy's goods.lua).</summary>
        public const string Resource = "forest";

        // Land-use plan classes (OpenSkylines.Core.Terrain.Layers.LandUse, part of the save format, so stable).
        public const byte LandNatural = 6, LandProtected = 7;

        const byte Format = 1;

        public readonly float OriginX, OriginZ;
        public readonly int CellsX, CellsZ;

        readonly StandUse[] m_Use;
        readonly TreeKind[] m_Kind;
        readonly float[] m_Age;
        readonly float[] m_Volume;
        readonly float[] m_Site;

        /// <summary>The last day trees grew (<see cref="long.MinValue"/> before the first).</summary>
        public long LastGrowthDay = long.MinValue;

        /// <summary>Whether the stands were laid out once: after that, new ones regrow from bare ground.</summary>
        public bool Seeded { get; private set; }

        /// <summary>Logs felled all game, tonnes.</summary>
        public double FelledTonnes { get; private set; }

        /// <summary>Stands clear-felled and replanted all game.</summary>
        public long Fellings { get; private set; }

        /// <summary>Changes when the canopy may look different (growth, a new layout); not saved.</summary>
        public uint Revision { get; private set; } = 1;

        public ForestStands(float originX, float originZ, float width, float length)
        {
            OriginX = originX;
            OriginZ = originZ;
            CellsX = Math.Max(1, (int)Math.Ceiling(Math.Max(0f, width) / CellMetres));
            CellsZ = Math.Max(1, (int)Math.Ceiling(Math.Max(0f, length) / CellMetres));
            int n = CellsX * CellsZ;
            m_Use = new StandUse[n];
            m_Kind = new TreeKind[n];
            m_Age = new float[n];
            m_Volume = new float[n];
            m_Site = new float[n];
        }

        ForestStands(float originX, float originZ, int cellsX, int cellsZ)
            : this(originX, originZ, cellsX * CellMetres, cellsZ * CellMetres)
        {
        }

        /// <summary>Whether these stands cover a map of that extent.</summary>
        public bool Covers(float originX, float originZ, float width, float length) =>
            OriginX == originX && OriginZ == originZ &&
            CellsX == Math.Max(1, (int)Math.Ceiling(Math.Max(0f, width) / CellMetres)) &&
            CellsZ == Math.Max(1, (int)Math.Ceiling(Math.Max(0f, length) / CellMetres));

        /// <summary>Stands there are.</summary>
        public int Count
        {
            get
            {
                int c = 0;
                for (int k = 0; k < m_Use.Length; k++)
                {
                    if (m_Use[k] != StandUse.None) c++;
                }

                return c;
            }
        }

        public float CentreX(int i) => OriginX + (i + 0.5f) * CellMetres;

        public float CentreZ(int j) => OriginZ + (j + 0.5f) * CellMetres;

        /// <summary>The stand at a cell; false when there is none.</summary>
        public bool TryGet(int i, int j, out Stand stand)
        {
            stand = default;
            if (i < 0 || j < 0 || i >= CellsX || j >= CellsZ) return false;
            int k = j * CellsX + i;
            if (m_Use[k] == StandUse.None) return false;
            stand = new Stand(m_Use[k], m_Kind[k], m_Age[k], m_Volume[k], m_Site[k]);
            return true;
        }

        /// <summary>The stand under a point; false when there is none.</summary>
        public bool TryGetAt(float x, float z, out Stand stand)
        {
            stand = default;
            if (!CellOf(x, z, out int i, out int j)) return false;
            return TryGet(i, j, out stand);
        }

        bool CellOf(float x, float z, out int i, out int j)
        {
            i = (int)Math.Floor((x - OriginX) / CellMetres);
            j = (int)Math.Floor((z - OriginZ) / CellMetres);
            return i >= 0 && j >= 0 && i < CellsX && j < CellsZ;
        }

        /// <summary>How well trees grow on soil this fertile (0 to 1, the soil layer): 0.35 on bare ground, 1 from prime soil (0.75) up. Trees take poor soil better than crops.</summary>
        public static float SiteFactor(float fertility)
        {
            if (!(fertility > 0f)) return 0.35f;
            return (float)(0.35 + 0.65 * Math.Min(1.0, fertility / 0.75));
        }

        /// <summary>
        /// Thousandths of stands that are broadleaf in a climate: 600 in mild,
        /// wet climates (annual mean 6 °C or more, 700 mm or more), 300 in dry
        /// ones (under 600 mm: pines with holm and cork oak), 250 in cold ones.
        /// </summary>
        public static int BroadleafPermille(Climate climate)
        {
            if (climate == null) return 500;
            float t = climate.AnnualMeanTemperature, p = climate.AnnualPrecipitation;
            if (p < 600f) return 300;
            if (t >= 6f && p >= 700f) return 600;
            return 250;
        }

        static uint Hash(int k)
        {
            uint h = (uint)k * 2654435761u ^ 0x9E3779B9u;
            h ^= h >> 15;
            h *= 0x85EBCA6Bu;
            h ^= h >> 13;
            h *= 0xC2B2AE35u;
            h ^= h >> 16;
            return h;
        }

        /// <summary>
        /// Brings the stands in line with the land-use plan
        /// (<paramref name="landUseAt"/>, sampled at each stand's centre):
        /// natural land holds managed stands, protected land reserves, other
        /// land none (a stand built over or ploughed up goes). The first time,
        /// the woods already there come uneven-aged (ages from a hash of the
        /// stand, standing timber by the curve); afterwards a new stand is land
        /// left to nature, regrowing from bare ground. Each stand's site factor
        /// follows the soil (<paramref name="fertilityAt"/>, mean fertility of a
        /// stand by its centre; null: prime). Returns whether anything changed.
        /// </summary>
        public bool Sync(Func<float, float, byte> landUseAt, Func<float, float, float> fertilityAt, Climate climate)
        {
            if (landUseAt == null) throw new ArgumentNullException(nameof(landUseAt));
            int broadleaf = BroadleafPermille(climate);
            bool changed = false;
            for (int j = 0; j < CellsZ; j++)
            {
                float z = CentreZ(j);
                for (int i = 0; i < CellsX; i++)
                {
                    float x = CentreX(i);
                    int k = j * CellsX + i;
                    byte lu = landUseAt(x, z);
                    StandUse use = lu == LandNatural ? StandUse.Managed : lu == LandProtected ? StandUse.Reserve : StandUse.None;
                    if (use == StandUse.None)
                    {
                        if (m_Use[k] != StandUse.None)
                        {
                            m_Use[k] = StandUse.None;
                            m_Age[k] = 0f;
                            m_Volume[k] = 0f;
                            m_Site[k] = 0f;
                            changed = true;
                        }

                        continue;
                    }

                    float site = SiteFactor(fertilityAt != null ? fertilityAt(x, z) : 0.75f);
                    if (m_Use[k] == StandUse.None)
                    {
                        uint h = Hash(k);
                        TreeKind kind = (h >> 16) % 1000 < broadleaf ? TreeKind.Broadleaf : TreeKind.Conifer;
                        m_Kind[k] = kind;
                        if (Seeded)
                        {
                            m_Age[k] = 0f;
                            m_Volume[k] = 0f;
                        }
                        else
                        {
                            int age = 1 + (int)(h % (uint)TreeKinds.MaxStartAge(kind));
                            m_Age[k] = age;
                            m_Volume[k] = (float)TreeKinds.VolumeAt(kind, site, age);
                        }

                        m_Use[k] = use;
                        m_Site[k] = site;
                        changed = true;
                        continue;
                    }

                    if (m_Use[k] != use || m_Site[k] != site)
                    {
                        m_Use[k] = use;
                        m_Site[k] = site;
                        changed = true;
                    }
                }
            }

            Seeded = true;
            if (changed) Revision++;
            return changed;
        }

        /// <summary>
        /// A day: every <see cref="GrowthIntervalDays"/> the trees grow by the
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

        /// <summary>Whether <see cref="StepDay"/> would grow the trees today (bring the layout in line with the soil first).</summary>
        public bool GrowthDue(long today) =>
            LastGrowthDay != long.MinValue && today >= LastGrowthDay && today - LastGrowthDay >= GrowthIntervalDays;

        /// <summary>
        /// Every stand ages by <paramref name="years"/> and puts on what the
        /// curve gives over them at its site, up to the most its site holds (a
        /// stand partly felled puts on the same: it grows back towards the curve
        /// only by its own age).
        /// </summary>
        public void Grow(double years)
        {
            if (!(years > 0)) return;
            for (int k = 0; k < m_Use.Length; k++)
            {
                if (m_Use[k] == StandUse.None) continue;
                TreeKind kind = m_Kind[k];
                double a0 = m_Age[k], a1 = a0 + years;
                double top = TreeKinds.MaxVolume(kind) * m_Site[k];
                double v = m_Volume[k] + top * (TreeKinds.Curve(kind, a1) - TreeKinds.Curve(kind, a0));
                m_Volume[k] = (float)Math.Min(top, Math.Max(0, v));
                m_Age[k] = (float)a1;
            }

            Revision++;
        }

        /// <summary>Whether a stand may be felled now: managed, of rotation age, with timber.</summary>
        public static bool IsMature(in Stand s) => s.Use == StandUse.Managed && s.AgeYears >= TreeKinds.RotationYears(s.Kind) && s.VolumePerHa > 0f;

        /// <summary>How far a forestry firm with that much floor area works: its yard (a disc of that area) and <see cref="ReachMetres"/> beyond.</summary>
        public static float Reach(int floorAreaM2) => ReachMetres + (float)Math.Sqrt(Math.Max(0, floorAreaM2) / Math.PI);

        /// <summary>The mature stands whose centres lie within a radius, by index, or (<paramref name="oldestFirst"/>) oldest first, then by index.</summary>
        List<int> MatureWithin(float x, float z, float radius, bool oldestFirst)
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
                    if (m_Use[k] != StandUse.Managed || m_Volume[k] <= 0f || m_Age[k] < TreeKinds.RotationYears(m_Kind[k])) continue;
                    list.Add(k);
                }
            }

            if (oldestFirst) list.Sort((a, b) =>
            {
                int c = m_Age[b].CompareTo(m_Age[a]);
                return c != 0 ? c : a.CompareTo(b);
            });
            return list;
        }

        double TonnesOf(int k) => m_Volume[k] * StandHectares * TonnesPerCubicMetre;

        /// <summary>Logs the mature managed stands within a radius would give, tonnes.</summary>
        public double MatureTonnes(float x, float z, float radius)
        {
            double sum = 0;
            foreach (int k in MatureWithin(x, z, radius, false)) sum += TonnesOf(k);
            return sum;
        }

        /// <summary>
        /// Fells up to <paramref name="tonnes"/> of logs from the mature managed
        /// stands within a radius, oldest first (ties by index): a stand felled
        /// to the last tree is replanted at once (age 0, same kind); one only
        /// begun keeps the rest for another day. Returns the tonnes felled.
        /// </summary>
        public double Fell(float x, float z, float radius, double tonnes)
        {
            if (!(tonnes > 0)) return 0;
            double got = 0;
            foreach (int k in MatureWithin(x, z, radius, true))
            {
                double need = tonnes - got;
                if (need <= 1e-9) break;
                double have = TonnesOf(k);
                if (have <= need)
                {
                    got += have;
                    m_Volume[k] = 0f;
                    m_Age[k] = 0f;
                    Fellings++;
                }
                else
                {
                    got += need;
                    m_Volume[k] = (float)((have - need) / (StandHectares * TonnesPerCubicMetre));
                }
            }

            FelledTonnes += got;
            return got;
        }

        /// <summary>
        /// A storm blows down trees (issue #348): for every stand on the map,
        /// <paramref name="share"/> gives the share of its timber thrown (0 to
        /// 1) from its kind (a storm is as wide as the map). The timber is lost, not felled
        /// (it is not counted in <see cref="FelledTonnes"/>); a stand thrown to
        /// the last tree regrows from age 0. Returns the cubic metres thrown.
        /// </summary>
        public double Windthrow(Func<TreeKind, double> share)
        {
            if (share == null) return 0;
            double thrown = 0;
            for (int k = 0; k < m_Use.Length; k++)
            {
                if (m_Use[k] == StandUse.None || m_Volume[k] <= 0f) continue;
                double s = share(m_Kind[k]);
                if (!(s > 0)) continue;
                if (s > 1) s = 1;
                double lost = m_Volume[k] * s;
                thrown += lost * StandHectares;
                m_Volume[k] = (float)(m_Volume[k] - lost);
                if (s >= 1 || m_Volume[k] < 1f)
                {
                    thrown += m_Volume[k] * StandHectares;
                    m_Volume[k] = 0f;
                    m_Age[k] = 0f;
                }
            }

            if (thrown > 0) Revision++;
            return thrown;
        }

        /// <summary>
        /// A wildfire burns part of the stand under a point (issue #347):
        /// <paramref name="share"/> of its timber (0 to 1: the share of the stand
        /// a burnt cell covers, times how much of it burnt) is lost, not felled;
        /// a stand burnt to the last tree regrows from age 0. The canopy
        /// changes only once <see cref="CanopyChanged"/> is called (a fire burns
        /// many cells a minute: call it once for the lot). Returns the cubic metres burnt.
        /// </summary>
        public double BurnAt(float x, float z, double share)
        {
            if (!(share > 0) || !CellOf(x, z, out int i, out int j)) return 0;
            int k = j * CellsX + i;
            if (m_Use[k] == StandUse.None || m_Volume[k] <= 0f) return 0;
            if (share > 1) share = 1;
            double lost = m_Volume[k] * share;
            m_Volume[k] = (float)(m_Volume[k] - lost);
            if (m_Volume[k] < 1f)
            {
                lost += m_Volume[k];
                m_Volume[k] = 0f;
                m_Age[k] = 0f;
            }

            return lost * StandHectares;
        }

        /// <summary>Marks the canopy changed (after <see cref="BurnAt"/>), so the tree cover is worked out again.</summary>
        public void CanopyChanged() => Revision++;

        /// <summary>
        /// A stand's share of ground under canopy: the most for its use
        /// (managed woods and heath 0.5, reserves 0.6, like the land cover's
        /// defaults), rising with age until the canopy closes, and thinned in
        /// proportion to timber felled below what its age would hold.
        /// </summary>
        public static float CanopyOf(in Stand s)
        {
            if (s.Use == StandUse.None) return 0f;
            double most = s.Use == StandUse.Reserve ? 0.6 : 0.5;
            double closing = Math.Min(1.0, s.AgeYears / TreeKinds.CanopyCloseYears(s.Kind));
            double expected = TreeKinds.VolumeAt(s.Kind, s.Site, s.AgeYears);
            double stocked = expected > 1e-6 ? Math.Min(1.0, s.VolumePerHa / expected) : 1.0;
            return (float)(most * closing * stocked);
        }

        /// <summary>The canopy share of the stand under a point, or -1 where there is none (the land cover's default applies).</summary>
        public float CanopyAt(float x, float z) => TryGetAt(x, z, out Stand s) ? CanopyOf(s) : -1f;

        /// <summary>Totals over every stand: hectares, standing timber m³, and the mature part of it.</summary>
        public void Totals(out double hectares, out double cubicMetres, out double matureCubicMetres)
        {
            hectares = cubicMetres = matureCubicMetres = 0;
            for (int k = 0; k < m_Use.Length; k++)
            {
                if (m_Use[k] == StandUse.None) continue;
                hectares += StandHectares;
                double v = m_Volume[k] * StandHectares;
                cubicMetres += v;
                if (m_Use[k] == StandUse.Managed && m_Age[k] >= TreeKinds.RotationYears(m_Kind[k])) matureCubicMetres += v;
            }
        }

        /// <summary>Writes the stands: format, extent, last growth day, whether seeded, totals, then each stand by index.</summary>
        public void Write(BinaryWriter w)
        {
            w.Write(Format);
            w.Write(OriginX);
            w.Write(OriginZ);
            w.Write(CellsX);
            w.Write(CellsZ);
            w.Write(LastGrowthDay);
            w.Write(Seeded);
            w.Write(FelledTonnes);
            w.Write(Fellings);
            w.Write(Count);
            for (int k = 0; k < m_Use.Length; k++)
            {
                if (m_Use[k] == StandUse.None) continue;
                w.Write(k);
                w.Write((byte)m_Use[k]);
                w.Write((byte)m_Kind[k]);
                w.Write(m_Age[k]);
                w.Write(m_Volume[k]);
                w.Write(m_Site[k]);
            }
        }

        public static ForestStands Read(BinaryReader r)
        {
            byte format = r.ReadByte();
            if (format < 1 || format > Format) throw new InvalidDataException($"Unknown forest stands format {format}.");
            float ox = r.ReadSingle(), oz = r.ReadSingle();
            int cx = r.ReadInt32(), cz = r.ReadInt32();
            if (cx < 1 || cz < 1 || (long)cx * cz > 64_000_000) throw new InvalidDataException("Bad forest stand grid.");
            var s = new ForestStands(ox, oz, cx, cz)
            {
                LastGrowthDay = r.ReadInt64(),
            };
            s.Seeded = r.ReadBoolean();
            s.FelledTonnes = r.ReadDouble();
            s.Fellings = r.ReadInt64();
            int count = r.ReadInt32();
            if (count < 0 || count > s.m_Use.Length) throw new InvalidDataException("Bad forest stand count.");
            for (int n = 0; n < count; n++)
            {
                int k = r.ReadInt32();
                if (k < 0 || k >= s.m_Use.Length) throw new InvalidDataException("Bad forest stand index.");
                s.m_Use[k] = (StandUse)r.ReadByte();
                s.m_Kind[k] = (TreeKind)r.ReadByte();
                s.m_Age[k] = r.ReadSingle();
                s.m_Volume[k] = r.ReadSingle();
                s.m_Site[k] = r.ReadSingle();
            }

            return s;
        }
    }

    /// <summary>
    /// The economy's natural resources with the forests in (issue #311,
    /// <see cref="INaturalResources"/>): a forestry firm (resource
    /// <see cref="ForestStands.Resource"/>) opens where its yard reaches at
    /// least <see cref="ForestStands.MinimumMatureTonnes"/> of mature timber
    /// (<see cref="ForestStands.Reach"/>), and its logs are felled from those
    /// stands, which are replanted. Every other resource goes to
    /// <c>others</c> (the map's deposits).
    /// </summary>
    public sealed class ForestResources : INaturalResources
    {
        readonly Func<ForestStands> m_Stands;
        readonly INaturalResources m_Others;

        /// <param name="stands">The map's stands now; null, or returning null, with no map.</param>
        /// <param name="others">Every other resource; null: none reaches them and they never run out.</param>
        public ForestResources(Func<ForestStands> stands, INaturalResources others)
        {
            m_Stands = stands;
            m_Others = others;
        }

        /// <summary>The resources other than forests.</summary>
        public INaturalResources Others => m_Others;

        static bool IsForest(string resource) => resource == ForestStands.Resource;

        public bool Reaches(string resource, MapPoint at, int floorAreaM2)
        {
            if (!IsForest(resource)) return m_Others != null && m_Others.Reaches(resource, at, floorAreaM2);
            ForestStands s = m_Stands?.Invoke();
            return s != null && s.MatureTonnes(at.X, at.Z, ForestStands.Reach(floorAreaM2)) >= ForestStands.MinimumMatureTonnes;
        }

        public double RemainingTonnes(string resource, string good, MapPoint at, int floorAreaM2)
        {
            if (!IsForest(resource)) return m_Others?.RemainingTonnes(resource, good, at, floorAreaM2) ?? double.PositiveInfinity;
            ForestStands s = m_Stands?.Invoke();
            return s == null ? 0 : s.MatureTonnes(at.X, at.Z, ForestStands.Reach(floorAreaM2));
        }

        public double Extract(string resource, string good, MapPoint at, int floorAreaM2, double tonnes)
        {
            if (!IsForest(resource)) return m_Others?.Extract(resource, good, at, floorAreaM2, tonnes) ?? tonnes;
            ForestStands s = m_Stands?.Invoke();
            return s == null ? 0 : s.Fell(at.X, at.Z, ForestStands.Reach(floorAreaM2), tonnes);
        }
    }
}
