using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace OpenSkylines.Core.People
{
    /// <summary>An age band of a census: people aged <see cref="From"/> to <see cref="To"/> (inclusive; -1 for open, "and over").</summary>
    public struct CensusAgeBand
    {
        public int From;
        public int To;

        /// <summary>Share of residents in the band (any scale: shares are read relative to their sum).</summary>
        public double Share;
    }

    /// <summary>
    /// What a census says about one place (a municipality, a commune or a
    /// country): residents, private households, how big the households are and
    /// the age structure, and the share of homes lived in as a usual
    /// residence. Read from a small table (<see cref="Parse"/>, a map folder's
    /// <see cref="FileName"/>) or taken from the shipped figures
    /// (<see cref="CensusCatalog"/>). Pure data: no Unity.
    /// </summary>
    public sealed class CensusProfile
    {
        /// <summary>The table a map folder may hold for its place (see docs/MAPS.md, "Census").</summary>
        public const string FileName = "census.csv";

        /// <summary>Household sizes kept: 1, 2, 3, 4 and 5 or more people.</summary>
        public const int SizeClasses = 5;

        public string Area = string.Empty;

        /// <summary>ISO 3166-1 alpha-2 code, when known.</summary>
        public string Country = string.Empty;

        /// <summary>Where the figures come from, and their licence (shown in the map's credits and the docs).</summary>
        public string Source = string.Empty;
        public string Licence = string.Empty;
        public int Year;

        /// <summary>Residents; 0 when not given.</summary>
        public long Population;

        /// <summary>Private households; 0 when not given (then the population over the average size, if both are known).</summary>
        public long Households;

        /// <summary>Shares of households of 1, 2, 3, 4 and 5+ people (any scale).</summary>
        public readonly double[] HouseholdSizes = new double[SizeClasses];

        public readonly List<CensusAgeBand> Ages = new List<CensusAgeBand>();

        /// <summary>Share of dwellings that are someone's usual residence (the rest are second homes or vacant), 0 to 1.</summary>
        public double OccupiedShare;

        /// <summary>Households, given or derived from the population and the average size; 0 when unknown.</summary>
        public long HouseholdCount
        {
            get
            {
                if (Households > 0) return Households;
                double size = AverageHouseholdSize;
                return Population > 0 && size > 0 ? (long)Math.Round(Population / size) : 0;
            }
        }

        /// <summary>People per household from the size shares (a 5+ household counts as 5.3).</summary>
        public double AverageHouseholdSize
        {
            get
            {
                double total = 0, people = 0;
                for (int i = 0; i < SizeClasses; i++)
                {
                    total += HouseholdSizes[i];
                    people += HouseholdSizes[i] * (i == SizeClasses - 1 ? 5.3 : i + 1);
                }

                return total > 0 ? people / total : 0;
            }
        }

        public bool HasSizes
        {
            get
            {
                foreach (double s in HouseholdSizes)
                {
                    if (s > 0) return true;
                }

                return false;
            }
        }

        /// <summary>Usable for a starting population: household sizes, ages and an occupancy.</summary>
        public bool IsComplete => HasSizes && Ages.Count > 0 && OccupiedShare > 0;

        public CensusProfile Clone()
        {
            var copy = new CensusProfile
            {
                Area = Area, Country = Country, Source = Source, Licence = Licence, Year = Year,
                Population = Population, Households = Households, OccupiedShare = OccupiedShare,
            };
            Array.Copy(HouseholdSizes, copy.HouseholdSizes, SizeClasses);
            copy.Ages.AddRange(Ages);
            return copy;
        }

        /// <summary>
        /// Fills what this profile lacks (sizes, ages, occupancy, country) from
        /// <paramref name="fallback"/>; when only the average household size
        /// is known (<paramref name="averageSize"/> &gt; 0), the fallback's
        /// sizes are tilted to that average.
        /// </summary>
        public void FillFrom(CensusProfile fallback, double averageSize = 0)
        {
            if (fallback == null) return;
            if (!HasSizes)
            {
                Array.Copy(fallback.HouseholdSizes, HouseholdSizes, SizeClasses);
                if (averageSize > 0) TiltSizes(averageSize);
            }

            if (Ages.Count == 0) Ages.AddRange(fallback.Ages);
            if (OccupiedShare <= 0) OccupiedShare = fallback.OccupiedShare;
            if (string.IsNullOrEmpty(Country)) Country = fallback.Country;
        }

        /// <summary>
        /// Reshapes the size shares (multiplying the share of size k by t^k)
        /// until their average is <paramref name="average"/>, keeping the
        /// national shape. Bisection on t, a fixed number of steps.
        /// </summary>
        public void TiltSizes(double average)
        {
            var baseShares = (double[])HouseholdSizes.Clone();
            double lo = 0.2, hi = 5.0;
            for (int step = 0; step < 60; step++)
            {
                double t = (lo + hi) / 2;
                Tilt(baseShares, t);
                if (AverageHouseholdSize < average) lo = t;
                else hi = t;
            }

            Tilt(baseShares, (lo + hi) / 2);
        }

        void Tilt(double[] baseShares, double t)
        {
            double f = 1, total = 0;
            for (int i = 0; i < SizeClasses; i++)
            {
                HouseholdSizes[i] = baseShares[i] * f;
                total += HouseholdSizes[i];
                f *= t;
            }

            for (int i = 0; i < SizeClasses; i++) HouseholdSizes[i] = total > 0 ? HouseholdSizes[i] / total : 0;
        }

        /// <summary>
        /// Reads a census table: one line per fact, comma separated, <c>#</c>
        /// starts a comment, numbers with a dot. Keys:
        /// <c>area</c>, <c>country</c>, <c>source</c>, <c>licence</c>,
        /// <c>year</c>, <c>population</c>, <c>households</c>,
        /// <c>household_size,&lt;1..5&gt;,&lt;share&gt;</c> (5 means five or more),
        /// <c>average_household_size,&lt;people&gt;</c>,
        /// <c>age,&lt;from&gt;,&lt;to or empty&gt;,&lt;share&gt;</c> and
        /// <c>occupied_share,&lt;0..1&gt;</c>. Unknown keys are skipped (so
        /// newer tables load); bad lines are reported in <paramref name="errors"/>.
        /// A table without sizes, ages or occupancy is completed from
        /// <paramref name="fallback"/> (the country's, when shipped).
        /// </summary>
        public static CensusProfile Parse(TextReader reader, List<string> errors, CensusProfile fallback = null)
        {
            var p = new CensusProfile();
            double averageSize = 0;
            string line;
            int number = 0;
            while ((line = reader.ReadLine()) != null)
            {
                number++;
                int hash = line.IndexOf('#');
                if (hash >= 0) line = line.Substring(0, hash);
                line = line.Trim();
                if (line.Length == 0) continue;
                string[] f = line.Split(',');
                for (int i = 0; i < f.Length; i++) f[i] = f[i].Trim();
                string key = f[0].ToLowerInvariant();
                int comma = line.IndexOf(',');
                string text = comma < 0 ? string.Empty : line.Substring(comma + 1).Trim();
                try
                {
                    switch (key)
                    {
                        case "area": p.Area = text; break;
                        case "country": p.Country = text.ToUpperInvariant(); break;
                        case "source": p.Source = text; break;
                        case "licence":
                        case "license": p.Licence = text; break;
                        case "year": p.Year = int.Parse(f[1], CultureInfo.InvariantCulture); break;
                        case "population": p.Population = long.Parse(f[1], CultureInfo.InvariantCulture); break;
                        case "households": p.Households = long.Parse(f[1], CultureInfo.InvariantCulture); break;
                        case "average_household_size": averageSize = Number(f[1]); break;
                        case "occupied_share": p.OccupiedShare = Number(f[1]); break;
                        case "household_size":
                        {
                            int size = int.Parse(f[1], CultureInfo.InvariantCulture);
                            if (size < 1 || size > SizeClasses) throw new FormatException("size 1 to 5");
                            p.HouseholdSizes[size - 1] = Number(f[2]);
                            break;
                        }
                        case "age":
                        {
                            var band = new CensusAgeBand
                            {
                                From = int.Parse(f[1], CultureInfo.InvariantCulture),
                                To = f[2].Length == 0 ? -1 : int.Parse(f[2], CultureInfo.InvariantCulture),
                                Share = Number(f[3]),
                            };
                            if (band.From < 0 || (band.To >= 0 && band.To < band.From)) throw new FormatException("age band");
                            p.Ages.Add(band);
                            break;
                        }
                    }
                }
                catch (Exception e) when (e is FormatException || e is OverflowException || e is IndexOutOfRangeException)
                {
                    errors?.Add(string.Format(CultureInfo.InvariantCulture, "line {0}: {1}", number, line));
                }
            }

            p.FillFrom(fallback, averageSize);
            if (averageSize > 0 && p.Households <= 0 && p.Population > 0) p.Households = (long)Math.Round(p.Population / averageSize);
            return p;
        }

        /// <summary>A map folder's census table, or null when it has none or it cannot be read.</summary>
        public static CensusProfile Load(string folder, List<string> errors, CensusProfile fallback = null)
        {
            if (string.IsNullOrEmpty(folder)) return null;
            string path = Path.Combine(folder, FileName);
            if (!File.Exists(path)) return null;
            using var reader = new StreamReader(path, Encoding.UTF8);
            return Parse(reader, errors, fallback);
        }

        static double Number(string s) => double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The census figures shipped with the game: Portugal as a whole and some
    /// of its larger municipalities, from Statistics Portugal (INE), Censos
    /// 2021, rounded. A municipality has its population and, where it differs
    /// clearly from the country's, its average household size; household
    /// sizes, ages and occupancy are the country's. A map folder's own
    /// <see cref="CensusProfile.FileName"/> wins over these.
    /// </summary>
    public static class CensusCatalog
    {
        public const string IneSource = "INE (Statistics Portugal), Censos 2021, rounded";
        public const string IneLicence = "INE terms of use: free reuse with attribution";

        /// <summary>
        /// Portugal, Censos 2021 (definitive results): 10 343 066 residents in
        /// 4 149 096 private households (2.5 people each); households of 1 to
        /// 5+ people; residents aged 0-14, 15-24, 25-64 and 65+; 69.4 % of
        /// conventional dwellings are usual residences (18.5 % seasonal, 12.1 %
        /// vacant). Checked against INE's indicators 0011609 (residents by
        /// age), 0011529 (private households by size), 0011509 and 0011510
        /// (dwellings) on 28 November 2026 (issue #588).
        /// </summary>
        public static CensusProfile Portugal
        {
            get
            {
                var p = new CensusProfile
                {
                    Area = "Portugal", Country = "PT", Source = IneSource, Licence = IneLicence, Year = 2021,
                    Population = 10_343_000, Households = 4_149_000, OccupiedShare = 0.69,
                };
                double[] sizes = { 24.8, 33.3, 21.6, 14.7, 5.6 };
                Array.Copy(sizes, p.HouseholdSizes, sizes.Length);
                p.Ages.Add(new CensusAgeBand { From = 0, To = 14, Share = 12.9 });
                p.Ages.Add(new CensusAgeBand { From = 15, To = 24, Share = 10.5 });
                p.Ages.Add(new CensusAgeBand { From = 25, To = 64, Share = 53.2 });
                p.Ages.Add(new CensusAgeBand { From = 65, To = -1, Share = 23.4 });
                return p;
            }
        }

        /// <summary>
        /// Name, residents (Censos 2021 definitive results, INE indicator 0011609, to the hundred; checked
        /// 28 November 2026, issue #588), average household size (0: the country's; Lisboa and Porto from
        /// residents over private households, indicator 0011529).
        /// </summary>
        static readonly (string Name, long Population, double AverageSize)[] s_Municipalities =
        {
            ("Lisboa", 545_800, 2.25),
            ("Sintra", 385_600, 0),
            ("Vila Nova de Gaia", 303_800, 0),
            ("Porto", 231_800, 2.27),
            ("Cascais", 214_100, 0),
            ("Loures", 201_600, 0),
            ("Braga", 193_300, 0),
            ("Almada", 177_200, 0),
            ("Matosinhos", 172_600, 0),
            ("Oeiras", 171_700, 0),
            ("Amadora", 171_500, 0),
            ("Seixal", 166_500, 0),
            ("Gondomar", 164_300, 0),
            ("Guimarães", 156_800, 0),
            ("Odivelas", 148_000, 0),
            ("Coimbra", 140_800, 0),
            ("Setúbal", 123_500, 0),
            ("Funchal", 105_800, 0),
            ("Aveiro", 81_000, 0),
            ("Faro", 67_600, 0),
            ("Évora", 53_600, 0),
        };

        /// <summary>The shipped municipalities' names.</summary>
        public static IEnumerable<string> MunicipalityNames
        {
            get
            {
                foreach (var m in s_Municipalities) yield return m.Name;
            }
        }

        /// <summary>
        /// The profile for a real place: the named municipality's when shipped,
        /// else the country's when it is Portugal (by its code, or failing that
        /// by where the map's centre is); null when there are no figures for it.
        /// </summary>
        public static CensusProfile ForPlace(string country, string municipality, double latitude, double longitude)
        {
            bool portugal = string.IsNullOrEmpty(country)
                ? InPortugal(latitude, longitude)
                : string.Equals(country, "PT", StringComparison.OrdinalIgnoreCase);
            if (!portugal) return null;

            CensusProfile national = Portugal;
            string key = Normalise(municipality);
            if (key.Length > 0)
            {
                foreach (var m in s_Municipalities)
                {
                    if (Normalise(m.Name) != key) continue;
                    var p = new CensusProfile { Area = m.Name, Country = "PT", Source = IneSource, Licence = IneLicence, Year = 2021, Population = m.Population };
                    p.FillFrom(national, m.AverageSize);
                    double size = m.AverageSize > 0 ? m.AverageSize : national.AverageHouseholdSize;
                    p.Households = (long)Math.Round(m.Population / size);
                    return p;
                }
            }

            return national;
        }

        /// <summary>Mainland Portugal, Madeira and the Azores, by rough boxes.</summary>
        public static bool InPortugal(double latitude, double longitude)
        {
            if (double.IsNaN(latitude) || double.IsNaN(longitude)) return false;
            return (latitude >= 36.9 && latitude <= 42.2 && longitude >= -9.6 && longitude <= -6.15)
                   || (latitude >= 32.3 && latitude <= 33.2 && longitude >= -17.4 && longitude <= -16.2)
                   || (latitude >= 36.8 && latitude <= 39.8 && longitude >= -31.4 && longitude <= -24.9);
        }

        /// <summary>Lower case, accents off, spaces collapsed: "Guimarães" and "guimaraes" match.</summary>
        public static string Normalise(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return string.Empty;
            string d = name.Trim().Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(d.Length);
            bool space = false;
            foreach (char c in d)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
                if (char.IsWhiteSpace(c) || c == '-')
                {
                    space = sb.Length > 0;
                    continue;
                }

                if (space) sb.Append(' ');
                space = false;
                sb.Append(char.ToLowerInvariant(c));
            }

            return sb.ToString();
        }
    }

    /// <summary>A census household member's place in it (the people model's <c>HouseholdRole</c>, kept apart so this file needs no Unity).</summary>
    public enum CensusRole : byte
    {
        Head,
        Partner,
        Child,
        Other,
    }

    /// <summary>A member of a household drawn from a census: role in the household and age.</summary>
    public struct CensusMember
    {
        public CensusRole Role;
        public int Age;
    }

    /// <summary>A small deterministic random stream (SplitMix64) for census draws, the same on every machine.</summary>
    public struct CensusRandom
    {
        ulong m_State;

        public CensusRandom(ulong seed) => m_State = seed;

        public static CensusRandom ForKey(uint worldSeed, ulong key)
        {
            var r = new CensusRandom(((ulong)worldSeed << 32) ^ key ^ 0x43454E53_55530000UL);
            r.NextULong();
            return r;
        }

        public ulong NextULong()
        {
            ulong z = m_State += 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }

        /// <summary>From <paramref name="min"/> to <paramref name="max"/>, max excluded.</summary>
        public int Next(int min, int max) => max <= min ? min : min + (int)(NextULong() % (ulong)(max - min));

        /// <summary>0 (included) to 1 (excluded).</summary>
        public double NextDouble() => (NextULong() >> 11) * (1.0 / (1UL << 53));
    }

    /// <summary>
    /// Households for a starting population that follow a census: how many
    /// live in each building (<see cref="Plan"/>) and who each one is
    /// (<see cref="Draw"/>): its size from the census's household sizes and
    /// its adults' ages from the census's age structure. Pure and
    /// deterministic: the people model turns the members into people
    /// (<c>HouseholdGenerator.FromCensus</c>).
    /// </summary>
    public static class CensusHouseholds
    {
        /// <summary>Adults from this age (the people model's <c>Demography.AdultAge</c>).</summary>
        public const int AdultAge = 18;

        /// <summary>Oldest age drawn in an open band ("65 and over").</summary>
        public const int OldestAge = 94;

        /// <summary>
        /// Households in each building, in the order given: the homes times the
        /// census's occupied share, at most the census's households
        /// (<paramref name="cap"/>, 0 for none), spread over the buildings in
        /// proportion to their homes (rounded so the total is exact and no
        /// building gets more households than homes).
        /// </summary>
        public static int[] Plan(IReadOnlyList<int> homes, double occupiedShare, long cap)
        {
            var result = new int[homes.Count];
            long total = 0;
            foreach (int h in homes) total += Math.Max(0, h);
            if (total == 0) return result;

            long target = (long)Math.Round(total * Math.Max(0, Math.Min(1, occupiedShare)));
            if (cap > 0) target = Math.Min(target, cap);
            long cumulative = 0, given = 0;
            for (int i = 0; i < homes.Count; i++)
            {
                cumulative += Math.Max(0, homes[i]);
                long upTo = (target * cumulative + total / 2) / total;
                result[i] = (int)(upTo - given);
                given = upTo;
            }

            return result;
        }

        /// <summary>
        /// Draws one household: its size from the census's household sizes,
        /// the head's age from the adults of the age structure, then a
        /// partner, children (some grown up, as in Portugal) or other adults
        /// to make up the size. Fills <paramref name="members"/>, head first.
        /// </summary>
        public static void Draw(CensusProfile census, ref CensusRandom random, List<CensusMember> members)
        {
            members.Clear();
            int size = DrawSize(census, ref random);
            int head = DrawAdultAge(census, ref random);
            members.Add(new CensusMember { Role = CensusRole.Head, Age = head });
            if (size == 1) return;

            // Families: a couple (most of them) or a lone parent, with children
            // for the rest of the household. Older heads live with a partner
            // and, in bigger households, grown-up children or relatives;
            // young heads in big households share a flat.
            bool young = head < 25;
            bool parentAge = head >= 22 && head <= 64;
            bool loneParent = parentAge && random.NextDouble() < (size == 2 ? 0.30 : 0.10);
            if (!loneParent && !(young && size >= 3))
            {
                int partner = Math.Max(CensusHouseholds.AdultAge, Math.Min(OldestAge, head + random.Next(-5, 6)));
                members.Add(new CensusMember { Role = CensusRole.Partner, Age = partner });
            }

            while (members.Count < size)
            {
                if (parentAge && !(young && size >= 3))
                {
                    // Children born when the head was 20 to 42; at home up to about 34.
                    int oldest = Math.Min(34, head - 20);
                    int youngest = Math.Max(0, head - 42);
                    members.Add(new CensusMember { Role = CensusRole.Child, Age = youngest > oldest ? oldest : random.Next(youngest, oldest + 1) });
                }
                else
                {
                    int age = head >= 65 ? head - random.Next(25, 35) : young ? random.Next(AdultAge, 31) : DrawAdultAge(census, ref random);
                    members.Add(new CensusMember { Role = CensusRole.Other, Age = Math.Max(CensusHouseholds.AdultAge, age) });
                }
            }
        }

        /// <summary>A household size, 1 to 6 (a "5 or more" household is 5, or 6 one time in four).</summary>
        public static int DrawSize(CensusProfile census, ref CensusRandom random)
        {
            double total = 0;
            foreach (double s in census.HouseholdSizes) total += Math.Max(0, s);
            if (total <= 0) return 2;
            double r = random.NextDouble() * total;
            for (int i = 0; i < CensusProfile.SizeClasses; i++)
            {
                double s = Math.Max(0, census.HouseholdSizes[i]);
                if (r < s || i == CensusProfile.SizeClasses - 1)
                {
                    return i < CensusProfile.SizeClasses - 1 ? i + 1 : random.Next(0, 4) == 0 ? 6 : 5;
                }

                r -= s;
            }

            return 2;
        }

        /// <summary>
        /// A household head's age: from the census's age bands, adults only.
        /// Heads are weighted by the share of people in the band who head a
        /// household (few under 25, most from 35), so the people of all the
        /// households together come out close to the census's ages.
        /// </summary>
        public static int DrawAdultAge(CensusProfile census, ref CensusRandom random)
        {
            double total = 0;
            for (int age = CensusHouseholds.AdultAge; age <= OldestAge; age++) total += HeadWeight(census, age);
            if (total <= 0) return 45;
            double r = random.NextDouble() * total;
            for (int age = CensusHouseholds.AdultAge; age <= OldestAge; age++)
            {
                double w = HeadWeight(census, age);
                if (r < w) return age;
                r -= w;
            }

            return OldestAge;
        }

        /// <summary>People of one age (from the bands, spread evenly; open bands thin out to <see cref="OldestAge"/>) times how often they head a household.</summary>
        static double HeadWeight(CensusProfile census, int age) => PeopleAged(census, age) * HeadshipRate(age);

        /// <summary>Share of residents of exactly this age, from the bands.</summary>
        public static double PeopleAged(CensusProfile census, int age)
        {
            foreach (CensusAgeBand band in census.Ages)
            {
                if (age < band.From) continue;
                if (band.To >= 0)
                {
                    if (age <= band.To) return band.Share / (band.To - band.From + 1);
                    continue;
                }

                // Open band: falling linearly to nothing at the oldest age.
                int span = OldestAge - band.From + 1;
                if (age > OldestAge || span <= 0) return 0;
                double sum = span * (span + 1) / 2.0;
                return band.Share * (OldestAge - age + 1) / sum;
            }

            return 0;
        }

        /// <summary>How likely a person of this age heads a household (rough European headship rates).</summary>
        public static double HeadshipRate(int age) =>
            age < 20 ? 0.02 : age < 25 ? 0.12 : age < 30 ? 0.33 : age < 35 ? 0.45 : age < 65 ? 0.52 : age < 80 ? 0.60 : 0.62;
    }
}
