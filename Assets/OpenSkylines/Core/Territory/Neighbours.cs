using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.People;

namespace OpenSkylines.Core.Territory
{
    /// <summary>Where a neighbour's starting population came from.</summary>
    public enum NeighbourSeed : byte
    {
        /// <summary>Drawn from the world seed: an invented map, or a real place with no census figures.</summary>
        Estimated = 0,

        /// <summary>The shipped census figures for a municipality of that name (<see cref="CensusCatalog"/>).</summary>
        Census = 1,
    }

    /// <summary>
    /// A neighbouring municipality as the game simulates it: summed, with no
    /// buildings, households or firms of its own. Its residents, jobs,
    /// unemployment and quality of life move a little every month
    /// (<see cref="NeighbourSet.AdvanceMonth"/>); its attractiveness is on the
    /// same 0 to 100 scale as the governed city's (the people model's
    /// <c>HouseholdMonthSystem.Attraction</c>), so the two can be compared.
    /// Whole numbers only, so it is the same on every machine.
    /// </summary>
    public sealed class NeighbourMunicipality
    {
        /// <summary>Months of populations kept, for the growth over a year.</summary>
        public const int HistoryMonths = 12;

        /// <summary>Its number on the territory layer (2 to 254; see <see cref="TerritorySet"/>).</summary>
        public byte Number;

        /// <summary>Its name as the territory gives it (not translated); empty for invented maps.</summary>
        public string Name = string.Empty;

        /// <summary>The OpenStreetMap relation it came from, 0 when invented.</summary>
        public long OsmId;

        public NeighbourSeed Seed;

        /// <summary>Residents.</summary>
        public int Population;

        /// <summary>Jobs in the municipality (filled by its residents or by commuters).</summary>
        public int Jobs;

        /// <summary>Jobs it tends to have per thousand residents (its economy's size; set when seeded).</summary>
        public int JobsPerThousand;

        /// <summary>Unemployment among those in the labour market, in tenths of a percent.</summary>
        public int UnemploymentPermille;

        /// <summary>Quality of life, 0 to 100 (50 is the country's ordinary).</summary>
        public int QualityOfLife;

        /// <summary>How attractive it is to people choosing where to live, 0 to 100.</summary>
        public int Attractiveness;

        /// <summary>The yearly rate it is growing at now, in thousandths (natural change plus migration).</summary>
        public int GrowthPermillePerYear;

        /// <summary>People moved here (positive) or away (negative) by other systems this month (<see cref="NeighbourSet.RecordMigration"/>).</summary>
        public int MigrationThisMonth;

        /// <summary>
        /// Whether a player or AI mayor governs it (issue #305): its land is
        /// then simulated in full like the governed municipality's (agents on
        /// its roads, its buildings' households and firms), and this record
        /// stands still, keeping its figures from the day it was taken over,
        /// until it is summed again (<see cref="NeighbourSet.Release"/>).
        /// </summary>
        public bool Governed;

        /// <summary>The part of a person carried from month to month, in 1/12 000ths of a person, so small towns still change.</summary>
        internal long Remainder;

        /// <summary>Its population at the start of each of the last months, oldest first.</summary>
        internal readonly List<int> History = new List<int>();

        /// <summary>The growth over the last twelve months in thousandths, or the current rate while there is less history.</summary>
        public int GrowthOverLastYearPermille
        {
            get
            {
                if (History.Count < HistoryMonths || History[0] <= 0) return GrowthPermillePerYear;
                return (int)((Population - (long)History[0]) * 1000 / History[0]);
            }
        }

        /// <summary>People in the labour market (working or looking): about 48 % of residents.</summary>
        public int LabourForce => (int)((long)Population * NeighbourSet.LabourForcePerThousand / 1000);

        public override string ToString() => string.IsNullOrEmpty(Name) ? "#" + Number : Name;
    }

    /// <summary>
    /// The municipalities around the governed one (issue #334), simulated
    /// coarsely: one record each for residents, jobs, unemployment, quality of
    /// life and attractiveness, advanced once a calendar month. Seeded from the
    /// map's territory (<see cref="TerritorySet"/>): a neighbour with shipped
    /// census figures (<see cref="CensusCatalog"/>) starts with its real
    /// population, any other with one drawn from the world seed. Read by the
    /// systems that compare the city with its surroundings (migration, #271;
    /// traffic summed outside the governed municipality, #158) and saved in
    /// <c>territory.neighbours</c>. A neighbour a player or AI mayor comes to
    /// govern (<see cref="Govern"/>, issue #305) leaves the summed model: it
    /// is left out of <see cref="Summed"/>, the totals and averages and what
    /// migrants compare with, and stops advancing, while its land is
    /// simulated in full (<see cref="IsGoverned"/>). Pure: no Unity.
    /// </summary>
    public sealed class NeighbourSet : INeighbourOutlooks
    {
        /// <summary>Layout of <see cref="Write"/>: 2 adds which neighbours are governed (issue #305).</summary>
        public const int SaveVersion = 2;

        /// <summary>People in the labour market per thousand residents.</summary>
        public const int LabourForcePerThousand = 480;

        /// <summary>The reference the attractiveness is measured from: the people model's "outside" defaults.</summary>
        public const int ReferenceUnemploymentPermille = 65;
        public const int ReferenceQualityOfLife = 50;

        /// <summary>Natural change (births less deaths) a year, in thousandths: slightly negative, as in Portugal.</summary>
        public const int NaturalGrowthPermillePerYear = -2;

        /// <summary>Yearly migration, in thousandths, per point of attractiveness above the region's average.</summary>
        public const int MigrationPermillePerPoint = 1;

        /// <summary>Most a neighbour grows or shrinks a year by migration, in thousandths.</summary>
        public const int MaxMigrationPermillePerYear = 30;

        /// <summary>Estimated neighbours start with this many residents or more...</summary>
        public const int EstimatedMinPopulation = 8_000;

        /// <summary>...and fewer than this.</summary>
        public const int EstimatedMaxPopulation = 60_000;

        const ulong StreamKey = 0x4E454947_48000000UL; // "NEIGH"

        readonly SortedDictionary<byte, NeighbourMunicipality> m_ByNumber = new SortedDictionary<byte, NeighbourMunicipality>();

        /// <summary>Months advanced since seeding.</summary>
        public int Months { get; private set; }

        /// <summary>
        /// Goes up whenever a neighbour is taken over or summed again
        /// (<see cref="Govern"/>, <see cref="Release"/>), so the systems that
        /// read the territory see the change. Not saved: a loaded game's set is
        /// a new object, which they notice anyway.
        /// </summary>
        public int GovernanceRevision { get; private set; }

        /// <summary>Every neighbour, summed or governed.</summary>
        public int Count => m_ByNumber.Count;

        /// <summary>Every neighbour, summed or governed, by number.</summary>
        public IEnumerable<NeighbourMunicipality> All => m_ByNumber.Values;

        /// <summary>The neighbours simulated coarsely (not governed), by number.</summary>
        public IReadOnlyList<NeighbourMunicipality> Summed => m_Summed;

        public NeighbourMunicipality Find(byte number) => m_ByNumber.TryGetValue(number, out NeighbourMunicipality n) ? n : null;

        readonly List<NeighbourMunicipality> m_Ordered = new List<NeighbourMunicipality>();
        readonly List<NeighbourMunicipality> m_Summed = new List<NeighbourMunicipality>();

        /// <summary>The neighbour at a place in number order (0 to <see cref="Count"/> - 1), summed or governed.</summary>
        public NeighbourMunicipality At(int index) => m_Ordered[index];

        /// <summary>Summed neighbours: what migrants compare with (issue #271). A governed one's people are the city's own.</summary>
        int INeighbourOutlooks.Count => m_Summed.Count;

        /// <summary>What migrants see of the summed neighbour at <paramref name="index"/> (issue #271), in number order (0 to <see cref="Summed"/>.Count - 1).</summary>
        public NeighbourOutlook Get(int index)
        {
            NeighbourMunicipality n = m_Summed[index];
            return new NeighbourOutlook { Population = n.Population, UnemploymentPermille = n.UnemploymentPermille, QualityOfLife = n.QualityOfLife };
        }

        void Put(NeighbourMunicipality n)
        {
            m_ByNumber[n.Number] = n;
            Reorder();
        }

        void Reorder()
        {
            m_Ordered.Clear();
            m_Ordered.AddRange(m_ByNumber.Values);
            m_Summed.Clear();
            foreach (NeighbourMunicipality n in m_Ordered)
            {
                if (!n.Governed) m_Summed.Add(n);
            }
        }

        /// <summary>
        /// Whether a territory layer value is governed land, simulated in full:
        /// the governed municipality's (<see cref="TerritorySet.Governed"/>) or
        /// a neighbour's that a player or AI mayor governs (issue #305).
        /// </summary>
        public bool IsGoverned(byte territory) =>
            territory == TerritorySet.Governed || (m_ByNumber.TryGetValue(territory, out NeighbourMunicipality n) && n.Governed);

        /// <summary>Whether any neighbour is governed.</summary>
        public bool AnyGoverned => m_Summed.Count != m_Ordered.Count;

        /// <summary>
        /// A player or AI mayor takes over a neighbour (issue #305): its land is
        /// simulated in full from now on (its roads carry agents, it can be
        /// planned and zoned, its trade region is retired), and its record stops
        /// advancing, keeping its residents and jobs as they were today. False
        /// for an unknown neighbour or one already governed.
        /// </summary>
        public bool Govern(byte number)
        {
            NeighbourMunicipality n = Find(number);
            if (n == null || n.Governed) return false;
            n.Governed = true;
            n.MigrationThisMonth = 0;
            Reorder();
            GovernanceRevision++;
            return true;
        }

        /// <summary>
        /// Sums a governed neighbour again (it goes back to a mayor the game
        /// does not simulate). Its residents and jobs become
        /// <paramref name="population"/> and <paramref name="jobs"/> when given
        /// (what the full simulation counted on its land), else stay as they
        /// were when it was taken over; its unemployment and attractiveness
        /// follow. False for an unknown neighbour or one not governed.
        /// </summary>
        public bool Release(byte number, int population = -1, int jobs = -1)
        {
            NeighbourMunicipality n = Find(number);
            if (n == null || !n.Governed) return false;
            n.Governed = false;
            if (population >= 0) n.Population = population;
            if (jobs >= 0) n.Jobs = jobs;
            n.Remainder = 0;
            n.MigrationThisMonth = 0;
            n.UnemploymentPermille = TargetUnemployment(n);
            n.Attractiveness = Attraction(n.UnemploymentPermille, n.QualityOfLife, 0, 0);
            Reorder();
            GovernanceRevision++;
            return true;
        }

        /// <summary>
        /// A neighbour gives up part of its land to the governed municipality
        /// (annexation, issue #337): <paramref name="cededCells"/> of the
        /// <paramref name="cellsBefore"/> territory cells it had. Its residents
        /// and jobs (and the populations of its last months, so its growth is
        /// not read as an exodus) shrink in proportion, as if they were spread
        /// evenly over its land; those living on the annexed land are now the
        /// full simulation's to count. Returns the residents it lost, or -1 for
        /// an unknown neighbour or nothing ceded.
        /// </summary>
        public int Cede(byte number, long cededCells, long cellsBefore)
        {
            NeighbourMunicipality n = Find(number);
            if (n == null || cededCells <= 0) return -1;
            int residents = ShareOf(n.Population, cededCells, cellsBefore);
            n.Population -= residents;
            n.Jobs -= ShareOf(n.Jobs, cededCells, cellsBefore);
            for (int k = 0; k < n.History.Count; k++) n.History[k] -= ShareOf(n.History[k], cededCells, cellsBefore);
            n.Remainder = 0;
            n.UnemploymentPermille = TargetUnemployment(n);
            GovernanceRevision++;
            return residents;
        }

        /// <summary>
        /// The governed municipality cedes land to a neighbour (issue #576):
        /// the residents and jobs that lived and worked on it join its record
        /// (its months' populations too, so it does not read as a boom).
        /// False for an unknown neighbour or nothing gained.
        /// </summary>
        public bool Gain(byte number, int residents, int jobs)
        {
            NeighbourMunicipality n = Find(number);
            if (n == null || (residents <= 0 && jobs <= 0)) return false;
            int people = Math.Max(0, residents);
            n.Population += people;
            n.Jobs += Math.Max(0, jobs);
            for (int k = 0; k < n.History.Count; k++) n.History[k] += people;
            n.Remainder = 0;
            n.UnemploymentPermille = TargetUnemployment(n);
            GovernanceRevision++;
            return true;
        }

        /// <summary>The part of <paramref name="value"/> that goes with <paramref name="part"/> of <paramref name="whole"/> (all of it when the whole is unknown or smaller).</summary>
        public static int ShareOf(int value, long part, long whole)
        {
            if (value <= 0 || part <= 0) return 0;
            if (whole <= part) return value;
            return (int)((long)value * part / whole);
        }

        /// <summary>
        /// A neighbour merges into the governed municipality (issue #337): its
        /// land is the governed municipality's from now on (the caller redraws
        /// the territory layer), so it leaves the set, the save and every
        /// total. Returns its record as it was, or null for an unknown neighbour.
        /// </summary>
        public NeighbourMunicipality Merge(byte number)
        {
            NeighbourMunicipality n = Find(number);
            if (n == null) return null;
            m_ByNumber.Remove(number);
            Reorder();
            GovernanceRevision++;
            return n;
        }

        /// <summary>Residents of every summed neighbour together.</summary>
        public long TotalPopulation
        {
            get
            {
                long total = 0;
                foreach (NeighbourMunicipality n in m_Summed) total += n.Population;
                return total;
            }
        }

        /// <summary>Jobs in every summed neighbour together.</summary>
        public long TotalJobs
        {
            get
            {
                long total = 0;
                foreach (NeighbourMunicipality n in m_Summed) total += n.Jobs;
                return total;
            }
        }

        /// <summary>The neighbours' attractiveness weighted by their residents (0 to 100), or the reference 40 with none.</summary>
        public int AverageAttractiveness => Weighted(n => n.Attractiveness, Attraction(ReferenceUnemploymentPermille, ReferenceQualityOfLife, 0, 0));

        /// <summary>The neighbours' quality of life weighted by their residents, or <see cref="ReferenceQualityOfLife"/> with none.</summary>
        public int AverageQualityOfLife => Weighted(n => n.QualityOfLife, ReferenceQualityOfLife);

        /// <summary>The neighbours' unemployment weighted by their labour force, or <see cref="ReferenceUnemploymentPermille"/> with none.</summary>
        public int AverageUnemploymentPermille => Weighted(n => n.UnemploymentPermille, ReferenceUnemploymentPermille);

        int Weighted(Func<NeighbourMunicipality, int> value, int fallback)
        {
            long sum = 0, weight = 0;
            foreach (NeighbourMunicipality n in m_Summed)
            {
                sum += (long)value(n) * n.Population;
                weight += n.Population;
            }

            return weight > 0 ? (int)(sum / weight) : fallback;
        }

        /// <summary>
        /// 0 to 100: how attractive a place is to people deciding where to
        /// live, measured like the governed city's (40, plus a quarter point
        /// per tenth of a percent of unemployment below the reference, plus a
        /// point per point of quality of life above it, plus 30 when jobs go
        /// begging).
        /// </summary>
        public static int Attraction(int unemploymentPermille, int qualityOfLife, int openJobs, int jobSeekers)
        {
            int attraction = 40
                + (ReferenceUnemploymentPermille - unemploymentPermille) / 4
                + (qualityOfLife - ReferenceQualityOfLife)
                + (openJobs > jobSeekers ? 30 : 0);
            return Math.Max(0, Math.Min(100, attraction));
        }

        /// <summary>
        /// The neighbours of a territory with their starting figures: one per
        /// municipality other than the governed one. The same territory and
        /// seed always give the same neighbours.
        /// </summary>
        public static NeighbourSet Seed(TerritorySet territory, uint worldSeed)
        {
            var set = new NeighbourSet();
            if (territory == null) return set;
            bool portugal = string.IsNullOrEmpty(territory.Country) || string.Equals(territory.Country, "PT", StringComparison.OrdinalIgnoreCase);
            // A neighbour the map has no name for (an invented map's) gets a generated one, in the style of the
            // map's country or else the ruleset's (issue #626): none twice, and none the city's own first name.
            Naming.CityNameCatalog names = Naming.CityNameCatalog.Current;
            string country = string.IsNullOrEmpty(territory.Country) ? Naming.CityNameCatalog.RulesetCountry : territory.Country;
            var used = new HashSet<string>(StringComparer.Ordinal) { names.Generate(country, worldSeed) };
            foreach (Municipality m in territory.All)
            {
                if (!string.IsNullOrEmpty(m.Name)) used.Add(m.Name);
            }

            foreach (Municipality m in territory.All)
            {
                if (!TerritorySet.IsNeighbour(m.Number)) continue;
                CensusRandom random = CensusRandom.ForKey(worldSeed, StreamKey ^ m.Number);
                var n = new NeighbourMunicipality { Number = m.Number, Name = m.Name ?? string.Empty, OsmId = m.OsmId };

                long census = portugal ? CensusPopulation(n.Name) : 0;
                if (census > 0)
                {
                    n.Seed = NeighbourSeed.Census;
                    n.Population = (int)Math.Min(census, int.MaxValue);
                }
                else
                {
                    n.Seed = NeighbourSeed.Estimated;
                    n.Population = random.Next(EstimatedMinPopulation, EstimatedMaxPopulation);
                }

                n.JobsPerThousand = random.Next(360, 461);
                n.Jobs = (int)((long)n.Population * n.JobsPerThousand / 1000);
                n.QualityOfLife = random.Next(ReferenceQualityOfLife - 8, ReferenceQualityOfLife + 9);
                n.UnemploymentPermille = TargetUnemployment(n);
                n.Attractiveness = Attraction(n.UnemploymentPermille, n.QualityOfLife, 0, 0);
                n.GrowthPermillePerYear = NaturalGrowthPermillePerYear;
                if (n.Name.Length == 0)
                {
                    n.Name = names.Generate(country, worldSeed, m.Number - 1, used);
                    if (n.Name.Length > 0) used.Add(n.Name);
                }

                set.Put(n);
            }

            return set;
        }

        /// <summary>The shipped census population of a municipality of that name, 0 when none is shipped.</summary>
        public static long CensusPopulation(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return 0;
            string key = CensusCatalog.Normalise(name);
            foreach (string shipped in CensusCatalog.MunicipalityNames)
            {
                if (CensusCatalog.Normalise(shipped) != key) continue;
                CensusProfile p = CensusCatalog.ForPlace("PT", shipped, 0, 0);
                return p != null ? p.Population : 0;
            }

            return 0;
        }

        /// <summary>
        /// Records people moving between the governed city and a neighbour
        /// (positive: they settled in the neighbour; negative: they left it),
        /// for the migration model (#271). Unknown numbers are ignored.
        /// </summary>
        public void RecordMigration(byte number, int people)
        {
            NeighbourMunicipality n = Find(number);
            if (n == null || people == 0) return;
            int moved = Math.Max(-n.Population, people);
            n.Population += moved;
            n.MigrationThisMonth += moved;
        }

        /// <summary>
        /// One calendar month: each neighbour's unemployment eases towards
        /// what its jobs and labour force give, its quality of life drifts a
        /// little (back towards the ordinary), its attractiveness follows, it
        /// grows by natural change plus migration towards the more attractive
        /// places of the region (the governed city counting, when
        /// <paramref name="governedPopulation"/> is above 0, with
        /// <paramref name="governedAttractiveness"/>), and its jobs follow its
        /// residents. <paramref name="month"/> keys the random draws.
        /// </summary>
        public void AdvanceMonth(uint worldSeed, long month, int governedAttractiveness = -1, int governedPopulation = 0)
        {
            // The region's average attractiveness, as it stood before this month (governed neighbours are the city's own).
            long sum = 0, weight = 0;
            foreach (NeighbourMunicipality n in m_Summed)
            {
                sum += (long)n.Attractiveness * n.Population;
                weight += n.Population;
            }

            if (governedPopulation > 0 && governedAttractiveness >= 0)
            {
                sum += (long)Math.Min(100, governedAttractiveness) * governedPopulation;
                weight += governedPopulation;
            }

            int regional = weight > 0 ? (int)(sum / weight) : 40;

            // Governed neighbours stand still: the full simulation runs their land.
            foreach (NeighbourMunicipality n in m_Summed)
            {
                CensusRandom random = CensusRandom.ForKey(worldSeed, StreamKey ^ ((ulong)month << 8) ^ n.Number ^ 0x8000_0000UL);

                n.History.Add(n.Population);
                if (n.History.Count > NeighbourMunicipality.HistoryMonths) n.History.RemoveAt(0);
                n.MigrationThisMonth = 0;

                // Quality of life: a step in four months, leaning back towards the ordinary.
                int roll = random.Next(0, 8);
                if (roll == 0) n.QualityOfLife += n.QualityOfLife < ReferenceQualityOfLife + 15 ? 1 : 0;
                else if (roll == 1) n.QualityOfLife -= n.QualityOfLife > ReferenceQualityOfLife - 15 ? 1 : 0;
                else if (roll == 2 && n.QualityOfLife != ReferenceQualityOfLife) n.QualityOfLife += n.QualityOfLife < ReferenceQualityOfLife ? 1 : -1;

                // Unemployment: a sixth of the way to what the jobs give.
                int target = TargetUnemployment(n);
                n.UnemploymentPermille += (target - n.UnemploymentPermille) / 6;

                int labour = n.LabourForce;
                int openJobs = Math.Max(0, n.Jobs - labour * (1000 - n.UnemploymentPermille) / 1000);
                int seekers = labour * n.UnemploymentPermille / 1000;
                n.Attractiveness = Attraction(n.UnemploymentPermille, n.QualityOfLife, openJobs, seekers);

                // Residents: natural change plus migration, carried in 1/12 000ths of a person.
                int migration = Math.Max(-MaxMigrationPermillePerYear, Math.Min(MaxMigrationPermillePerYear, (n.Attractiveness - regional) * MigrationPermillePerPoint));
                n.GrowthPermillePerYear = NaturalGrowthPermillePerYear + migration;
                n.Remainder += (long)n.Population * n.GrowthPermillePerYear;
                long change = n.Remainder / 12_000;
                n.Remainder -= change * 12_000;
                n.Population = (int)Math.Max(0, Math.Min(int.MaxValue, n.Population + change));

                // Jobs: a twenty-fourth of the way to what its residents carry, give or take a small shock.
                long wanted = (long)n.Population * n.JobsPerThousand / 1000;
                long jobs = n.Jobs + (wanted - n.Jobs) / 24;
                jobs += jobs * random.Next(-2, 3) / 1000;
                n.Jobs = (int)Math.Max(0, Math.Min(int.MaxValue, jobs));
            }

            Months++;
        }

        /// <summary>Unemployment the jobs give: the reference when there is a job for each worker, more with fewer, less with more.</summary>
        static int TargetUnemployment(NeighbourMunicipality n)
        {
            int labour = n.LabourForce;
            if (labour <= 0) return ReferenceUnemploymentPermille;
            // Jobs per worker in thousandths: residents fill most of them, commuters the rest.
            long ratio = (long)n.Jobs * 1000 / labour;
            long target = ReferenceUnemploymentPermille + (850 - ratio) / 3;
            return (int)Math.Max(20, Math.Min(300, target));
        }

        public void Write(BinaryWriter w)
        {
            w.Write(Months);
            w.Write(m_ByNumber.Count);
            foreach (NeighbourMunicipality n in m_ByNumber.Values)
            {
                w.Write(n.Number);
                w.Write(n.Name ?? string.Empty);
                w.Write(n.OsmId);
                w.Write((byte)n.Seed);
                w.Write(n.Population);
                w.Write(n.Jobs);
                w.Write(n.JobsPerThousand);
                w.Write(n.UnemploymentPermille);
                w.Write(n.QualityOfLife);
                w.Write(n.Attractiveness);
                w.Write(n.GrowthPermillePerYear);
                w.Write(n.MigrationThisMonth);
                w.Write(n.Remainder);
                w.Write(n.History.Count);
                foreach (int p in n.History) w.Write(p);
                w.Write(n.Governed);
            }
        }

        /// <summary>Reads what <see cref="Write"/> wrote (layout <paramref name="version"/>), replacing every neighbour.</summary>
        public static NeighbourSet Read(BinaryReader r, int version = SaveVersion)
        {
            if (version > SaveVersion) throw new InvalidDataException("Neighbours saved by a newer game (layout " + version + ").");
            var set = new NeighbourSet { Months = r.ReadInt32() };
            int count = r.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                var n = new NeighbourMunicipality
                {
                    Number = r.ReadByte(),
                    Name = r.ReadString(),
                    OsmId = r.ReadInt64(),
                    Seed = (NeighbourSeed)r.ReadByte(),
                    Population = r.ReadInt32(),
                    Jobs = r.ReadInt32(),
                    JobsPerThousand = r.ReadInt32(),
                    UnemploymentPermille = r.ReadInt32(),
                    QualityOfLife = r.ReadInt32(),
                    Attractiveness = r.ReadInt32(),
                    GrowthPermillePerYear = r.ReadInt32(),
                    MigrationThisMonth = r.ReadInt32(),
                    Remainder = r.ReadInt64(),
                };
                int history = r.ReadInt32();
                for (int k = 0; k < history; k++) n.History.Add(r.ReadInt32());
                n.Governed = version >= 2 && r.ReadBoolean();
                set.Put(n);
            }

            return set;
        }
    }

    /// <summary>
    /// The neighbours of the game being played. <see cref="For"/> seeds them
    /// from the open map's territory the first time they are asked for, so a
    /// new game needs no setup; a loaded game reads them from its save.
    /// </summary>
    public static class NeighbourSession
    {
        static object s_Owner;

        /// <summary>The current game's neighbours, or null before they are first asked for.</summary>
        public static NeighbourSet Current { get; private set; }

        /// <summary>
        /// The neighbours belonging to <paramref name="owner"/> (the open map),
        /// seeded from <paramref name="territory"/> when the current ones
        /// belong to another map or there are none yet.
        /// </summary>
        public static NeighbourSet For(object owner, TerritorySet territory, uint worldSeed)
        {
            if (Current == null || !ReferenceEquals(s_Owner, owner))
            {
                Set(owner, NeighbourSet.Seed(territory, worldSeed));
            }

            return Current;
        }

        /// <summary>The neighbours if they belong to <paramref name="owner"/> (the open map), else null; never seeds.</summary>
        public static NeighbourSet Of(object owner) => Current != null && ReferenceEquals(s_Owner, owner) ? Current : null;

        /// <summary>
        /// Whether a territory layer value of <paramref name="owner"/>'s map is
        /// governed land (<see cref="NeighbourSet.IsGoverned"/>): the governed
        /// municipality, or a neighbour a player or AI mayor governs (issue #305).
        /// </summary>
        public static bool IsGoverned(object owner, byte territory)
        {
            if (territory == TerritorySet.Governed) return true;
            NeighbourSet set = Of(owner);
            return set != null && set.IsGoverned(territory);
        }

        /// <summary>Puts a game's neighbours in place (loading a save).</summary>
        public static void Set(object owner, NeighbourSet neighbours)
        {
            s_Owner = owner;
            Current = neighbours;
        }

        public static void Clear()
        {
            s_Owner = null;
            Current = null;
        }
    }
}
