using System;
using System.Collections.Generic;
using OpenSquare.Core.Advisors;
using OpenSquare.Core.Localization;

namespace OpenSquare.UI
{
    /// <summary>A kind of trouble the top problems list ranks (issue #665). The order breaks ties.</summary>
    public enum CityProblemKind : byte
    {
        Electricity,
        Water,
        Sewage,
        Heating,
        FloodDamage,
        Homeless,
        OutOfWork,
        Crime,
        Gridlock,
        RoadAccess,
        Noise,
        Pollution,
        MissingService,
        Abandoned,
    }

    /// <summary>One line of the top problems list.</summary>
    public sealed class CityProblem
    {
        public CityProblemKind Kind;

        /// <summary>Residents and workers touched (people looking for work, vehicles taken off the road, for those kinds).</summary>
        public int People;

        /// <summary>How many places (buildings, homes, junctions) it was found at.</summary>
        public int Places;

        /// <summary>The commonest reason, by people, in English marked for translation; null when the title says it all.</summary>
        public string Reason;

        /// <summary>The map mode (<see cref="HudOverlay"/> id) that explains it.</summary>
        public string LensId;

        /// <summary>Where Go to takes the camera: the place with the most people.</summary>
        public bool HasPlace;
        public float X, Y, Z;
    }

    /// <summary>
    /// Counts the city's troubles and ranks the worst by people affected
    /// (issue #665). Unity-free so it is tested in .NET
    /// (<c>CityProblemsTests</c>); <c>CityProblemsPanel</c> feeds it from the
    /// world. What is wrong with a building is <see cref="ProblemFacts"/>'
    /// rules, the same as the icons over the city (<see cref="AddBuilding"/>).
    /// </summary>
    public sealed class CityProblemTally
    {
        /// <summary>How many problems the list shows.</summary>
        public const int Shown = 5;

        /// <summary>Homes and workplaces with noise at or over this, dB(A), are counted: the level the EU's noise maps call a health risk to those living with it.</summary>
        public const float NoisyDb = 65f;

        /// <summary>Homes and workplaces with fine particles at or over this, µg/m³, are counted: "poor" on the European air quality index.</summary>
        public const float PollutedUgm3 = 25f;

        sealed class Reason
        {
            public long People;
            public int Places;
            public string LensId;
        }

        sealed class Sum
        {
            public long People;
            public int Places;
            public int MostAtOnePlace = -1;
            public float X, Y, Z;
            public bool HasPlace;
            public readonly SortedDictionary<string, Reason> Reasons = new SortedDictionary<string, Reason>(StringComparer.Ordinal);
        }

        readonly SortedDictionary<CityProblemKind, Sum> m_Sums = new SortedDictionary<CityProblemKind, Sum>();

        /// <summary>
        /// Counts one place in trouble. <paramref name="reason"/> is why (English
        /// marked for translation, or null) and <paramref name="lensId"/> the map
        /// mode that explains that reason, when it is not the kind's usual one.
        /// </summary>
        public void Add(CityProblemKind kind, int people, string reason = null, string lensId = null)
        {
            Add(kind, people, false, 0f, 0f, 0f, reason, lensId);
        }

        /// <summary>As <see cref="Add(CityProblemKind,int,string,string)"/>, at a point Go to can show.</summary>
        public void AddAt(CityProblemKind kind, int people, float x, float y, float z, string reason = null, string lensId = null)
        {
            Add(kind, people, true, x, y, z, reason, lensId);
        }

        /// <summary>
        /// Counts a finished building's problems of the kinds the list has
        /// (utilities, crime, road access, abandonment), as <see cref="ProblemFacts.Detect"/> finds them.
        /// </summary>
        public void AddBuilding(in ProblemInput building, int people, float x, float y, float z)
        {
            BuildingProblem found = ProblemFacts.Detect(building);
            foreach (BuildingProblem problem in ProblemFacts.ByUrgency)
            {
                if ((found & problem) == 0) continue;
                switch (problem)
                {
                    case BuildingProblem.NoPower:
                    case BuildingProblem.NoWater:
                    case BuildingProblem.NoSewage:
                        CityProblemKind utility = problem == BuildingProblem.NoPower ? CityProblemKind.Electricity
                            : problem == BuildingProblem.NoWater ? CityProblemKind.Water : CityProblemKind.Sewage;
                        AddFact(utility, ProblemFacts.Describe(problem, building), people, x, y, z, ProblemFacts.NeverConnected(problem, building));
                        break;
                    case BuildingProblem.Crime:
                        AddAt(CityProblemKind.Crime, people, x, y, z);
                        break;
                    case BuildingProblem.NoRoadAccess:
                        AddAt(CityProblemKind.RoadAccess, people, x, y, z);   // #828
                        break;
                    case BuildingProblem.Abandoned:
                        AddAt(CityProblemKind.Abandoned, people, x, y, z);
                        break;
                }
            }
        }

        /// <summary>Counts a place where people live or work in noise (<see cref="NoisyDb"/> and over); false when it is quieter.</summary>
        public bool AddNoise(float db, int people, float x, float y, float z)
        {
            if (people <= 0 || !(db >= NoisyDb)) return false;
            AddAt(CityProblemKind.Noise, people, x, y, z, Translations.Mark("Traffic noise over 65 dB(A)"));
            return true;
        }

        /// <summary>Counts a place where people live or work in polluted air (<see cref="PollutedUgm3"/> and over); false when it is cleaner.</summary>
        public bool AddPollution(float ugm3, int people, float x, float y, float z)
        {
            if (people <= 0 || !(ugm3 >= PollutedUgm3)) return false;
            AddAt(CityProblemKind.Pollution, people, x, y, z, Translations.Mark("Fine particles over 25 µg/m³"));
            return true;
        }

        /// <summary>Counts the residents of a home site that a service built somewhere in the city does not reach; the reason is the service's name.</summary>
        public void AddUnserved(string serviceName, int residents, float x, float y, float z)
        {
            if (residents <= 0) return;
            AddAt(CityProblemKind.MissingService, residents, x, y, z, serviceName, "services");
        }

        /// <summary>
        /// Counts a place when its card's <paramref name="fact"/> says something
        /// is wrong; false when the fact is fine.
        /// </summary>
        public bool AddFact(CityProblemKind kind, in Fact fact, int people, float x, float y, float z, bool neverConnected = false)
        {
            if (fact.Tone != FactTone.Warning && fact.Tone != FactTone.Bad) return false;
            Add(kind, people, true, x, y, z, fact.English, neverConnected ? "unconnected" : null);
            return true;
        }

        void Add(CityProblemKind kind, int people, bool hasPlace, float x, float y, float z, string reason, string lensId)
        {
            people = Math.Max(0, people);
            if (!m_Sums.TryGetValue(kind, out Sum sum)) m_Sums[kind] = sum = new Sum();
            sum.People += people;
            sum.Places++;
            if (hasPlace && people > sum.MostAtOnePlace)
            {
                sum.MostAtOnePlace = people;
                sum.HasPlace = true;
                sum.X = x;
                sum.Y = y;
                sum.Z = z;
            }

            string key = reason ?? string.Empty;
            if (!sum.Reasons.TryGetValue(key, out Reason r)) sum.Reasons[key] = r = new Reason { LensId = lensId };
            r.People += people;
            r.Places++;
        }

        /// <summary>
        /// The worst <paramref name="count"/> problems: most people affected
        /// first, then most places, then the kinds' order.
        /// </summary>
        public List<CityProblem> Worst(int count = Shown)
        {
            var all = new List<CityProblem>(m_Sums.Count);
            foreach (KeyValuePair<CityProblemKind, Sum> pair in m_Sums)
            {
                Sum sum = pair.Value;
                string reason = null;
                Reason best = null;
                foreach (KeyValuePair<string, Reason> r in sum.Reasons)
                {
                    if (best != null && (r.Value.People < best.People || (r.Value.People == best.People && r.Value.Places <= best.Places))) continue;
                    best = r.Value;
                    reason = r.Key.Length == 0 ? null : r.Key;
                }

                all.Add(new CityProblem
                {
                    Kind = pair.Key,
                    People = (int)Math.Min(int.MaxValue, sum.People),
                    Places = sum.Places,
                    Reason = reason,
                    LensId = best?.LensId ?? LensFor(pair.Key),
                    HasPlace = sum.HasPlace,
                    X = sum.X,
                    Y = sum.Y,
                    Z = sum.Z,
                });
            }

            all.Sort((a, b) =>
            {
                int c = b.People.CompareTo(a.People);
                if (c == 0) c = b.Places.CompareTo(a.Places);
                return c != 0 ? c : a.Kind.CompareTo(b.Kind);
            });
            if (all.Count > count) all.RemoveRange(count, all.Count - count);
            return all;
        }

        /// <summary>
        /// Whether so many residents look for work that it is a problem: the
        /// planning advisor's thresholds (<see cref="UnemploymentCheck"/>).
        /// </summary>
        public static bool UnemploymentIsHigh(int workers, int jobSeekers)
        {
            long labour = (long)workers + jobSeekers;
            return labour >= UnemploymentCheck.MinimumLabourForce && jobSeekers * 10_000L / labour >= UnemploymentCheck.HighBp;
        }

        /// <summary>The map mode that explains a kind of problem.</summary>
        public static string LensFor(CityProblemKind kind) => kind switch
        {
            CityProblemKind.Electricity => "power",
            CityProblemKind.Water => "water",
            CityProblemKind.Sewage => "sewage",
            CityProblemKind.Heating => "heating",
            CityProblemKind.FloodDamage => "flood-depth",
            CityProblemKind.Homeless => "zoning",
            CityProblemKind.OutOfWork => "accessibility",
            CityProblemKind.Crime => "crime",
            CityProblemKind.Gridlock => "traffic",
            CityProblemKind.RoadAccess => "zoning",
            CityProblemKind.Noise => "noise",
            CityProblemKind.Pollution => "pollution",
            CityProblemKind.MissingService => "services",
            _ => "landvalue",
        };

        /// <summary>A problem's name, English marked for translation.</summary>
        public static string Title(CityProblemKind kind) => kind switch
        {
            CityProblemKind.Electricity => Translations.Mark("Electricity problems"),
            CityProblemKind.Water => Translations.Mark("Water problems"),
            CityProblemKind.Sewage => Translations.Mark("Sewage problems"),
            CityProblemKind.Heating => Translations.Mark("Heating cut off"),
            CityProblemKind.FloodDamage => Translations.Mark("Flood damage"),
            CityProblemKind.Homeless => Translations.Mark("Households without a home"),
            CityProblemKind.OutOfWork => Translations.Mark("Out of work"),
            CityProblemKind.Crime => Translations.Mark("High crime"),
            CityProblemKind.Gridlock => Translations.Mark("Traffic gridlock"),
            CityProblemKind.RoadAccess => Translations.Mark("No road access"),
            CityProblemKind.Noise => Translations.Mark("Noise"),
            CityProblemKind.Pollution => Translations.Mark("Air pollution"),
            CityProblemKind.MissingService => Translations.Mark("Public services missing"),
            _ => Translations.Mark("Abandoned buildings"),
        };
    }
}
