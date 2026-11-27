using System.Collections.Generic;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Utilities;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Core.People
{
    /// <summary>
    /// Home numbers (<see cref="Household.HomeId"/>). Stand-in flats count from
    /// 0; the homes of a zoned building all share one number, from the
    /// building's persistent id above <see cref="ZonedBase"/>, so a number
    /// names the same building across saves and replays.
    /// </summary>
    public static class HomeIds
    {
        /// <summary>First number of a zoned building's homes; stand-in flats stay below it.</summary>
        public const int ZonedBase = 1 << 30;

        public static bool IsZoned(int homeId) => homeId >= ZonedBase;

        /// <summary>The number of the homes in a building with this persistent id, or -1 if it does not fit.</summary>
        public static int ForBuilding(ulong persistentId) =>
            persistentId == 0 || persistentId >= (ulong)(int.MaxValue - ZonedBase) ? -1 : ZonedBase + (int)persistentId;
    }

    /// <summary>A housing market that keeps the stand-in flats as a fallback (see <see cref="CityMarkets.StubHousing"/>).</summary>
    public interface IStubHousingFallback
    {
        StubHousingMarket Fallback { get; }
    }

    /// <summary>A home a household could move into.</summary>
    public struct HomeOffer
    {
        public int HomeId;
        public float3 Position;

        /// <summary>The zoned building the home is in, or <see cref="Entity.Null"/> for a stand-in flat.</summary>
        public Entity Building;

        /// <summary>Monthly rent, in cents.</summary>
        public int RentCents;

        /// <summary>Bedrooms; a household wants about one per couple and one per two children.</summary>
        public int Bedrooms;

        /// <summary>0 to 100: the building and the neighbourhood.</summary>
        public int Quality;
    }

    /// <summary>What a household is looking for.</summary>
    public struct HomeSearch
    {
        public uint HouseholdId;

        /// <summary>Most it can pay each month, in cents.</summary>
        public int MaxRentCents;

        public int MinBedrooms;

        /// <summary>Where its people work, if anywhere, to prefer homes nearby.</summary>
        public float3 NearPosition;
        public bool HasNearPosition;

        /// <summary>
        /// For social housing (issue #267): the household's monthly income, in
        /// cents, and how many it is. Members 0 (newcomers from outside) is
        /// never let a social home.
        /// </summary>
        public int IncomeCents;
        public int Members;
    }

    /// <summary>A job someone was hired for.</summary>
    public struct JobOffer
    {
        public int JobId;
        public SkillLevel Skill;

        /// <summary>Gross monthly wage, in cents.</summary>
        public int WageCents;

        public float3 Position;

        /// <summary>Minute of the day work starts.</summary>
        public int ShiftStartMinute;

        /// <summary>True for jobs outside the map: the person commutes off the map edge.</summary>
        public bool Outside;
    }

    /// <summary>
    /// Homes, from the zoning and building systems. The people simulation only
    /// asks for and gives back homes; who builds them, who owns them and how
    /// rents move belong to zoning and the economy (see design/ECONOMY.md).
    /// Called on the main thread, in a fixed order, so implementations must be
    /// deterministic.
    /// </summary>
    public interface IHousingMarket
    {
        /// <summary>Homes nobody lives in.</summary>
        int VacantHomes { get; }

        /// <summary>Finds a vacant home for the search and reserves it for the household, or returns false.</summary>
        bool TryMoveIn(in HomeSearch search, out HomeOffer home);

        /// <summary>The household left the home; it is vacant again.</summary>
        void MoveOut(int homeId, uint householdId);

        /// <summary>Current rent and quality of an occupied home.</summary>
        HomeOffer Get(int homeId);
    }

    /// <summary>
    /// Jobs, from the zoning and economy systems. Firms decide how many jobs of
    /// each skill they have and what they pay; the people simulation fills
    /// them and gives them back.
    /// </summary>
    public interface IJobMarket
    {
        /// <summary>Unfilled jobs needing exactly this skill.</summary>
        int OpenJobs(SkillLevel skill);

        /// <summary>Hires a person of this skill (or for a job needing less) near the given home, or returns false.</summary>
        bool TryHire(SkillLevel skill, float3 home, out JobOffer job);

        /// <summary>The person left the job (lost it, retired, died, moved away).</summary>
        void Release(int jobId, ulong personId);
    }

    /// <summary>
    /// Schools, shops, leisure and quality of life, from the services and
    /// environment systems. Everything is read only.
    /// </summary>
    public interface ICityLife
    {
        /// <summary>0 to 100 at a home: services, pollution, noise, safety, parks. 50 is an ordinary town.</summary>
        int QualityOfLife(float3 home);

        /// <summary>0 to 100: how good and how close healthcare is. Moves health over the years.</summary>
        int HealthcareAccess(float3 home);

        /// <summary>The school for a pupil (or the university for a student), or <see cref="PlaceRef.None"/>.</summary>
        PlaceRef School(float3 home, bool university);

        /// <summary>Where the household does its shopping.</summary>
        PlaceRef Shops(float3 home);

        /// <summary>Where the household goes out (parks, cafés, sport).</summary>
        PlaceRef Leisure(float3 home);

        /// <summary>True if there is a place of worship within reach. Religious people are happier with one.</summary>
        bool ReligiousServiceNear(float3 home);
    }

    /// <summary>
    /// School places by level (issue #292), for a city life that has real
    /// schools: day care for infants, a primary or secondary school for pupils
    /// by age, a university for students. Where <see cref="CityMarkets.Life"/>
    /// does not implement it, everyone in education gets
    /// <see cref="ICityLife.School"/> at the stand-in's quality.
    /// </summary>
    public interface ISchoolPlaces
    {
        /// <summary>
        /// The place for someone of <paramref name="level"/> living at
        /// <paramref name="home"/>, and its quality, 0 to 100
        /// (<see cref="OpenSkylines.Core.Services.Schooling.PlaceQuality"/>;
        /// <see cref="OpenSkylines.Core.Services.Schooling.StandInQuality"/> for a place elsewhere).
        /// </summary>
        PlaceRef SchoolFor(float3 home, OpenSkylines.Core.Services.SchoolLevel level, out int quality);
    }

    /// <summary>
    /// What a place does to the people living there beyond what
    /// <see cref="ICityLife"/> says: sewage backing up, cesspits, spills and
    /// floods (see <see cref="SanitationField"/>). Read only, once a month.
    /// </summary>
    public interface IHomeHazards
    {
        HomeHazards At(float3 home);
    }

    /// <summary>A clean, dry town: no hazards anywhere.</summary>
    public sealed class NoHomeHazards : IHomeHazards
    {
        public HomeHazards At(float3 home) => HomeHazards.None;
    }

    /// <summary>
    /// Shelter beds for homeless households (issue #268): how many people the
    /// city's shelters can sleep this month. <c>HouseholdMonthSystem</c> hands
    /// them out in household id order (<see cref="Homelessness.TryShelter"/>).
    /// </summary>
    public interface IShelters
    {
        int Beds { get; }
    }

    /// <summary>
    /// Stand-in shelters until services build real ones: a city-wide count of
    /// beds, none to begin with, added with <c>people stub</c>. Saved with the
    /// households.
    /// </summary>
    public sealed class StubShelters : IShelters
    {
        public int Beds { get; private set; }

        public StubShelters(int beds = 0) => Beds = math.max(0, beds);

        public void AddBeds(int beds) => Beds = (int)System.Math.Min(int.MaxValue, System.Math.Max(0L, (long)Beds + beds));
    }

    /// <summary>
    /// Where the people simulation finds homes, jobs and services. Zoning and
    /// services set these when a city starts; until they exist the stubs are
    /// used, which have no homes and no jobs until a developer adds some with
    /// the <c>people stub</c> console command. Homes are the zoned buildings'
    /// (<c>Simulation.People.ZonedHousingMarket</c>, installed each tick by
    /// <c>HousingMarketSystem</c>), with the stand-in flats kept only as a
    /// fallback for a city without any.
    /// </summary>
    public static class CityMarkets
    {
        public static IHousingMarket Housing = new StubHousingMarket();

        /// <summary>The stand-in flats: the housing market itself, or its fallback; null if there are none.</summary>
        public static StubHousingMarket StubHousing => Housing as StubHousingMarket ?? (Housing as IStubHousingFallback)?.Fallback;
        public static IJobMarket Jobs = new StubJobMarket();
        public static ICityLife Life = new StubCityLife();

        /// <summary>Set by the utilities while they run; nothing until then.</summary>
        public static IHomeHazards Hazards = new NoHomeHazards();

        /// <summary>Shelter beds for the homeless (issue #268); the stand-in until services provide them.</summary>
        public static IShelters Shelters = new StubShelters();

        /// <summary>The neighbouring municipalities migrants compare with (issue #271); set by their simulation (#334), none until then.</summary>
        public static INeighbourOutlooks Neighbours = new NoNeighbours();

        /// <summary>Back to fresh stubs, when a game starts or ends.</summary>
        public static void Reset()
        {
            Housing = new StubHousingMarket();
            Jobs = new StubJobMarket();
            Life = new StubCityLife();
            Hazards = new NoHomeHazards();
            Shelters = new StubShelters();
            Neighbours = new NoNeighbours();
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Reset();
    }

    /// <summary>
    /// Stand-in housing for tests and developer demos (<c>people stub</c>), and
    /// the fallback while a city has no zoned homes: a list of flats laid out on
    /// a grid around the map centre, with rents that grow with size. Deterministic.
    /// </summary>
    public sealed class StubHousingMarket : IHousingMarket
    {
        readonly List<HomeOffer> m_Homes = new List<HomeOffer>();
        readonly List<uint> m_Occupant = new List<uint>();

        /// <summary>Vacant homes by bedrooms (index 1 to 4).</summary>
        readonly SortedSet<int>[] m_Vacant = { null, new SortedSet<int>(), new SortedSet<int>(), new SortedSet<int>(), new SortedSet<int>() };

        public int Count => m_Homes.Count;
        public int VacantHomes => m_Vacant[1].Count + m_Vacant[2].Count + m_Vacant[3].Count + m_Vacant[4].Count;

        /// <summary>Adds flats: a mix of one to four bedrooms, 40 m apart on a grid.</summary>
        public void AddHomes(int count)
        {
            for (int i = 0; i < count; i++)
            {
                int id = m_Homes.Count;
                int bedrooms = 1 + id % 4;
                const int side = 40;
                const int perRow = 50;
                var position = new float3((id % perRow - perRow / 2) * side, 0f, (id / perRow - 10) * side);
                m_Homes.Add(new HomeOffer { HomeId = id, Position = position, RentCents = RentFor(bedrooms), Bedrooms = bedrooms, Quality = 50 });
                m_Occupant.Add(0);
                m_Vacant[bedrooms].Add(id);
            }
        }

        /// <summary>Monthly rent of a stub flat, in cents.</summary>
        public static int RentFor(int bedrooms) => (350 + bedrooms * 200) * 100;

        public bool TryMoveIn(in HomeSearch search, out HomeOffer home)
        {
            home = default;
            // The smallest flat that fits and is affordable.
            for (int bedrooms = math.clamp(search.MinBedrooms, 1, 4); bedrooms <= 4; bedrooms++)
            {
                if (m_Vacant[bedrooms].Count == 0 || RentFor(bedrooms) > search.MaxRentCents)
                {
                    continue;
                }

                int id = m_Vacant[bedrooms].Min;
                m_Vacant[bedrooms].Remove(id);
                m_Occupant[id] = search.HouseholdId;
                home = m_Homes[id];
                return true;
            }

            return false;
        }

        public void MoveOut(int homeId, uint householdId)
        {
            if (homeId < 0 || homeId >= m_Homes.Count || m_Occupant[homeId] != householdId)
            {
                return;
            }

            m_Occupant[homeId] = 0;
            m_Vacant[m_Homes[homeId].Bedrooms].Add(homeId);
        }

        public HomeOffer Get(int homeId) => homeId >= 0 && homeId < m_Homes.Count ? m_Homes[homeId] : default;

        /// <summary>The household living in a home, or 0 when it is vacant. For saved games.</summary>
        public uint OccupantOf(int homeId) => homeId >= 0 && homeId < m_Occupant.Count ? m_Occupant[homeId] : 0;

        /// <summary>Puts a household in a home, as a saved game had it (0 leaves the home vacant).</summary>
        public void Occupy(int homeId, uint householdId)
        {
            if (homeId < 0 || homeId >= m_Homes.Count || householdId == 0)
            {
                return;
            }

            m_Vacant[m_Homes[homeId].Bedrooms].Remove(homeId);
            m_Occupant[homeId] = householdId;
        }
    }

    /// <summary>
    /// Stand-in jobs until zoning and firms exist: a pool of jobs per skill
    /// level at a business district east of the centre, paid near Portuguese
    /// 2025 wages.
    /// </summary>
    public sealed class StubJobMarket : IJobMarket
    {
        /// <summary>Gross monthly wages per skill level, in cents.</summary>
        public static readonly int[] Wages = { 870_00, 1100_00, 1600_00, 2600_00 };

        readonly List<SkillLevel> m_JobSkill = new List<SkillLevel>();
        readonly SortedSet<int>[] m_Open = { new SortedSet<int>(), new SortedSet<int>(), new SortedSet<int>(), new SortedSet<int>() };

        public int Count => m_JobSkill.Count;

        /// <summary>Adds jobs, split roughly as the Portuguese workforce: 20% unskilled, 35% basic, 30% skilled, 15% expert.</summary>
        public void AddJobs(int count)
        {
            for (int i = 0; i < count; i++)
            {
                int r = m_JobSkill.Count % 20;
                SkillLevel skill = r < 4 ? SkillLevel.Basic : r < 11 ? SkillLevel.Skilled : r < 17 ? SkillLevel.Professional : SkillLevel.Expert;
                m_Open[(int)skill].Add(m_JobSkill.Count);
                m_JobSkill.Add(skill);
            }
        }

        public int OpenJobs(SkillLevel skill) => m_Open[(int)skill].Count;

        public bool TryHire(SkillLevel skill, float3 home, out JobOffer job)
        {
            job = default;
            // The best job the person qualifies for.
            for (int s = (int)skill; s >= 0; s--)
            {
                if (m_Open[s].Count == 0)
                {
                    continue;
                }

                int id = m_Open[s].Min;
                m_Open[s].Remove(id);
                job = new JobOffer
                {
                    JobId = id,
                    Skill = (SkillLevel)s,
                    WageCents = Wages[s],
                    Position = new float3(800f + id % 10 * 30f, 0f, id / 10 % 10 * 30f),
                    ShiftStartMinute = 8 * 60 + (id % 5) * 15,
                };
                return true;
            }

            return false;
        }

        public void Release(int jobId, ulong personId)
        {
            if (jobId >= 0 && jobId < m_JobSkill.Count)
            {
                m_Open[(int)m_JobSkill[jobId]].Add(jobId);
            }
        }

        /// <summary>True if nobody holds the job. For saved games.</summary>
        public bool IsOpen(int jobId) => jobId >= 0 && jobId < m_JobSkill.Count && m_Open[(int)m_JobSkill[jobId]].Contains(jobId);

        /// <summary>Marks a job as held, as a saved game had it.</summary>
        public void Fill(int jobId)
        {
            if (jobId >= 0 && jobId < m_JobSkill.Count)
            {
                m_Open[(int)m_JobSkill[jobId]].Remove(jobId);
            }
        }
    }

    /// <summary>Stand-in services: an ordinary town with a school, shops and a park near the centre.</summary>
    public sealed class StubCityLife : ICityLife
    {
        public int QualityOfLife(float3 home) => 50;
        public int HealthcareAccess(float3 home) => 60;
        public PlaceRef School(float3 home, bool university) =>
            new PlaceRef(PlaceKind.School, university ? 1 : 0, university ? new float3(-900f, 0f, 600f) : new float3(-200f, 0f, -300f));
        public PlaceRef Shops(float3 home) => new PlaceRef(PlaceKind.Shops, 0, new float3(100f, 0f, 150f));
        public PlaceRef Leisure(float3 home) => new PlaceRef(PlaceKind.Leisure, 0, new float3(-400f, 0f, 250f));
        public bool ReligiousServiceNear(float3 home) => true;
    }
}
