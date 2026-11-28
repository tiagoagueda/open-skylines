using System.Collections.Generic;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.People;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.People
{
    /// <summary>
    /// Switches the people model between running household money and jobs
    /// itself (no economy: stub wages, flat living costs) and leaving them to
    /// the economy (it pays wages, charges shopping, taxes and fees, and hires
    /// through <see cref="IHouseholdDirectory"/>).
    /// </summary>
    public static class PeopleEconomy
    {
        /// <summary>True while the economy owns wages, shopping and hiring.</summary>
        public static bool External { get; private set; }

        static HouseholdDirectory s_Directory;

        /// <summary>
        /// Hands households to the economy: returns the directory to set as
        /// <c>EconomySession.Services.Households</c>, and replaces the job
        /// market so people stop hiring themselves.
        /// </summary>
        public static HouseholdDirectory Connect(World world)
        {
            s_Directory = new HouseholdDirectory(world);

            // Leavers recorded before this (loaded from a save, or by an earlier directory) still reach the economy.
            if (CityMarkets.Jobs is EconomyJobs waiting)
            {
                var leavers = new List<(long personId, int firmId)>();
                waiting.TakeLeavers(leavers);
                foreach ((long personId, int firmId) in leavers)
                {
                    s_Directory.Jobs.Release(firmId, (ulong)personId);
                }
            }

            CityMarkets.Jobs = s_Directory.Jobs;
            External = true;
            return s_Directory;
        }

        public static void Disconnect()
        {
            s_Directory = null;
            External = false;
            CityMarkets.Jobs = new StubJobMarket();
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Directory = null;
            External = false;
        }
    }

    /// <summary>
    /// The economy's view of households (see <c>Core/Economy/Seams.cs</c>).
    /// Main thread only. Household and person lookups use indexes rebuilt
    /// when an id is not where the index says and households came or went
    /// since it was built (issue #552).
    /// </summary>
    public sealed class HouseholdDirectory : IHouseholdDirectory, IWorkShifts, IShoppingTrips, ISkillTraining, IGoodsBoughtElsewhere
    {
        /// <summary>Cars, their fuel and repairs come from each household's car bill (issue #575, <see cref="HouseholdCarBills"/>), not the daily shopping.</summary>
        public bool BuysElsewhere(GoodDef good) => good != null && OpenSkylines.Core.Transport.CarCosts.IsBilledGood(good.Id);

        readonly World m_World;
        readonly Dictionary<uint, Entity> m_Households = new Dictionary<uint, Entity>();
        readonly Dictionary<ulong, Entity> m_People = new Dictionary<ulong, Entity>();
        readonly List<Person> m_Scratch = new List<Person>();

        /// <summary>Jobs as the people model sees them while the economy hires: none to take, and leavers reported back.</summary>
        public EconomyJobs Jobs { get; } = new EconomyJobs();

        public HouseholdDirectory(World world)
        {
            m_World = world;
        }

        EntityManager Em => m_World.EntityManager;

        public int Population
        {
            get
            {
                using EntityQuery q = Em.CreateEntityQuery(typeof(PeopleSingleton));
                return q.TryGetSingletonEntity<PeopleSingleton>(out Entity e) ? Em.GetComponentData<PopulationStats>(e).Residents : 0;
            }
        }

        public static MapPoint ToMapPoint(float3 p) => new MapPoint((int)math.round(p.x), (int)math.round(p.z));

        public void GetHouseholds(List<HouseholdView> into)
        {
            into.Clear();
            using NativeArray<Entity> households = HouseholdOps.SortedHouseholds(Em, Allocator.Temp);
            foreach (Entity e in households)
            {
                Household h = Em.GetComponentData<Household>(e);
                into.Add(new HouseholdView
                {
                    Id = (int)h.Id,
                    Home = ToMapPoint(h.HomePosition),
                    Persons = Em.GetBuffer<Person>(e, true).Length,
                    Pupils = CountPupils(Em.GetBuffer<Person>(e, true)),
                    CashCents = h.CashCents,
                    MonthlyIncomeCents = h.MonthlyIncomeCents,
                    // Homes are rented (zoned buildings or stand-in flats); the landlord pays property tax.
                    HomeAssessedValueCents = 0,
                });
            }
        }

        /// <summary>
        /// The day's planned shopping trips of the city's households (issue
        /// #303), from the saved schedule in departure order: the shop each
        /// goes to, so the economy sells there (<c>TripDestinations</c> sent
        /// it to a firm's shop; a trip to the stand-in shops the economy
        /// passes over). Visitors from outside are left out.
        /// </summary>
        public void GetShoppingTrips(List<ShoppingTrip> into)
        {
            using EntityQuery q = Em.CreateEntityQuery(typeof(PeopleSingleton));
            if (!q.TryGetSingletonEntity<PeopleSingleton>(out Entity e) || !Em.HasBuffer<ScheduledTrip>(e)) return;
            DynamicBuffer<ScheduledTrip> schedule = Em.GetBuffer<ScheduledTrip>(e, true);
            for (int i = 0; i < schedule.Length; i++)
            {
                TripRequest t = schedule[i].Trip;
                if (t.Purpose != TripPurpose.Shopping || t.To.Kind != PlaceKind.Shops || OutsideVisitors.IsOutsideTrip(t.HouseholdId, t.PersonId)) continue;
                into.Add(new ShoppingTrip { HouseholdId = (int)t.HouseholdId, FirmId = t.To.Id, Shop = ToMapPoint(t.To.Position) });
            }
        }

        /// <summary>Members at primary or secondary school: a private school's clients (issue #298).</summary>
        static int CountPupils(DynamicBuffer<Person> members)
        {
            int n = 0;
            for (int i = 0; i < members.Length; i++)
            {
                if (members[i].Activity == Activity.Pupil) n++;
            }

            return n;
        }

        public void GetJobSeekers(List<JobSeeker> into)
        {
            into.Clear();
            using NativeArray<Entity> households = HouseholdOps.SortedHouseholds(Em, Allocator.Temp);
            foreach (Entity e in households)
            {
                Household h = Em.GetComponentData<Household>(e);
                DynamicBuffer<Person> members = Em.GetBuffer<Person>(e, true);
                for (int i = 0; i < members.Length; i++)
                {
                    if (members[i].Activity == Activity.JobSeeking)
                    {
                        into.Add(new JobSeeker { PersonId = (long)members[i].Id, HouseholdId = (int)h.Id, Skill = members[i].Skill, Home = ToMapPoint(h.HomePosition) });
                    }
                }
            }

            into.Sort((a, b) => a.PersonId.CompareTo(b.PersonId));
        }

        public void Credit(int householdId, long cents, MoneyReason reason)
        {
            if (cents <= 0 || !TryFindHousehold((uint)householdId, out Entity e))
            {
                return;
            }

            Household h = Em.GetComponentData<Household>(e);
            h.CashCents += cents;
            if (reason == MoneyReason.Wage || reason == MoneyReason.Transfer)
            {
                h.IncomeThisMonthCents = (int)math.min((long)h.IncomeThisMonthCents + cents, int.MaxValue);
            }

            Em.SetComponentData(e, h);
        }

        public bool TryDebit(int householdId, long cents, MoneyReason reason)
        {
            if (cents < 0 || !TryFindHousehold((uint)householdId, out Entity e))
            {
                return false;
            }

            Household h = Em.GetComponentData<Household>(e);
            if (h.CashCents < cents)
            {
                return false;
            }

            h.CashCents -= cents;
            Em.SetComponentData(e, h);
            return true;
        }

        readonly List<(long personId, int firmId)> m_Leavers = new List<(long, int)>();

        /// <summary>People who left their firm since the last call (died, retired, moved away, lost the job here).</summary>
        public void TakeLeavers(List<JobLeaver> into)
        {
            m_Leavers.Clear();
            Jobs.TakeLeavers(m_Leavers);
            foreach ((long personId, int firmId) in m_Leavers)
            {
                into.Add(new JobLeaver { PersonId = personId, FirmId = firmId });
            }
        }

        public void SetEmployment(long personId, int firmId, MapPoint workplace, long monthlyWageCents)
        {
            if (!TryFindPerson((ulong)personId, out Entity e, out int index))
            {
                return;
            }

            DynamicBuffer<Person> members = Em.GetBuffer<Person>(e);
            Person p = members[index];
            if (firmId < 0)
            {
                p.JobId = -1;
                p.MonthlyWageCents = 0;
                p.Work = PlaceRef.None;
                if (p.Activity == Activity.Working) p.Activity = Activity.JobSeeking;
            }
            else
            {
                p.Activity = Activity.Working;
                p.JobId = firmId;
                p.MonthlyWageCents = (int)math.min(monthlyWageCents, int.MaxValue);
                // A job in the regions (issue #302): the workplace is the road or railway they leave the map by.
                PlaceKind kind = OutsideJobs.IsJob(firmId) ? PlaceKind.Outside : PlaceKind.Work;
                p.Work = new PlaceRef(kind, firmId, new float3(workplace.X, 0f, workplace.Z));
                // Shifts start between 7:30 and 9:30, spread by person, until the economy
                // sets them from the firm's opening hours (SetShiftStart, issue #272).
                p.ShiftStartMinute = (short)(7 * 60 + 30 + (int)(p.Id % 9) * 15);
                p.MonthsSeeking = 0;
            }

            members[index] = p;
        }

        public void SetShiftStart(long personId, int minuteOfDay)
        {
            if (minuteOfDay < 0 || minuteOfDay >= 24 * 60 || !TryFindPerson((ulong)personId, out Entity e, out int index))
            {
                return;
            }

            DynamicBuffer<Person> members = Em.GetBuffer<Person>(e);
            Person p = members[index];
            p.ShiftStartMinute = (short)minuteOfDay;
            members[index] = p;
        }

        /// <summary>
        /// A municipal training course (issue #312): an unskilled job seeker
        /// gets a vocational qualification (secondary level) and the course
        /// counts as three years' experience, so they are skilled from now on
        /// (<see cref="Demography.SkillFor"/>, which the month recomputes from both).
        /// </summary>
        public bool Train(long personId)
        {
            if (!TryFindPerson((ulong)personId, out Entity e, out int index)) return false;
            DynamicBuffer<Person> members = Em.GetBuffer<Person>(e);
            Person p = members[index];
            if (p.Activity != Activity.JobSeeking || p.Skill >= SkillLevel.Skilled) return false;
            p.Education = TrainedEducation(p.Education);
            p.DaysWorked = math.max(p.DaysWorked, TrainingExperienceDays);
            p.Skill = Demography.SkillFor(p.Education, p.DaysWorked);
            members[index] = p;
            return true;
        }

        /// <summary>The experience a training course counts as, days: enough for a secondary qualification to make someone skilled.</summary>
        public const int TrainingExperienceDays = 3 * 365;

        static Education TrainedEducation(Education e) => e == Education.Tertiary ? e : Education.Secondary;

        bool TryFindHousehold(uint id, out Entity e)
        {
            if (m_Households.TryGetValue(id, out e) && Em.Exists(e) && Em.HasComponent<Household>(e) && Em.GetComponentData<Household>(e).Id == id)
            {
                return true;
            }

            // An index built since households last came or went knows them all: one not in it has left (issue #552).
            if (!IndexIsStale())
            {
                e = Entity.Null;
                return false;
            }

            Reindex();
            return m_Households.TryGetValue(id, out e);
        }

        bool TryFindPerson(ulong id, out Entity e, out int index)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (m_People.TryGetValue(id, out e) && Em.Exists(e) && Em.HasBuffer<Person>(e))
                {
                    DynamicBuffer<Person> members = Em.GetBuffer<Person>(e, true);
                    for (index = 0; index < members.Length; index++)
                    {
                        if (members[index].Id == id) return true;
                    }
                }

                // Someone who died or moved away. People also move between households' members
                // without households coming or going, so only an index of this very update knows them all.
                if (attempt > 0 || !IndexIsStale() && Em.GlobalSystemVersion == m_IndexedSystemVersion) break;
                Reindex();
            }

            e = Entity.Null;
            index = -1;
            return false;
        }

        /// <summary>
        /// When the index was built (issue #552): households that moved away
        /// keep shopping and being paid for the rest of the day, and each miss
        /// used to rebuild the whole index. Now a miss rebuilds it only when
        /// households were created or removed since (the household component's
        /// order version: a household id comes only with a new entity), and for
        /// people, also when this is a later system update.
        /// </summary>
        int m_IndexedOrder = -1;
        uint m_IndexedSystemVersion;

        bool IndexIsStale() => m_IndexedOrder < 0 || Em.GetComponentOrderVersion<Household>() != m_IndexedOrder;

        /// <summary>Times the index was rebuilt (for tests and profiling).</summary>
        public int Reindexes { get; private set; }

        void Reindex()
        {
            Reindexes++;
            m_IndexedOrder = Em.GetComponentOrderVersion<Household>();
            m_IndexedSystemVersion = Em.GlobalSystemVersion;
            m_Households.Clear();
            m_People.Clear();
            using EntityQuery query = Em.CreateEntityQuery(typeof(Household), typeof(Person));
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            foreach (Entity e in entities)
            {
                m_Households[Em.GetComponentData<Household>(e).Id] = e;
                DynamicBuffer<Person> members = Em.GetBuffer<Person>(e, true);
                for (int i = 0; i < members.Length; i++)
                {
                    m_People[members[i].Id] = e;
                }
            }
        }
    }

    /// <summary>
    /// The job market while the economy hires: the people model takes no
    /// jobs itself (job seekers wait for <see cref="IHouseholdDirectory.SetEmployment"/>)
    /// and records who left a job, so the economy can free the place.
    /// </summary>
    public sealed class EconomyJobs : IJobMarket
    {
        readonly List<(long personId, int firmId)> m_Leavers = new List<(long, int)>();

        public int OpenJobs(SkillLevel skill) => 0;

        public bool TryHire(SkillLevel skill, float3 home, out JobOffer job)
        {
            job = default;
            return false;
        }

        public void Release(int jobId, ulong personId) => m_Leavers.Add(((long)personId, jobId));

        /// <summary>People who left their firm (retired, died, moved away, quit) since the last call, oldest first.</summary>
        public void TakeLeavers(List<(long personId, int firmId)> into)
        {
            into.AddRange(m_Leavers);
            m_Leavers.Clear();
        }

        /// <summary>The same as <see cref="TakeLeavers"/> without taking them, for saved games.</summary>
        public void PeekLeavers(List<(long personId, int firmId)> into) => into.AddRange(m_Leavers);
    }
}
