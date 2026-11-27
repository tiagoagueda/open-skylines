using OpenSkylines.Core.Calendar;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Core.People
{
    /// <summary>Why someone travels.</summary>
    public enum TripPurpose : byte
    {
        Work,
        School,
        Shopping,
        Leisure,

        /// <summary>Back home from any of the others.</summary>
        Home,
    }

    /// <summary>How a trip was made, as traffic reports it.</summary>
    public enum TravelMode : byte
    {
        None,
        Walk,
        Bike,
        Car,
        PublicTransport,
    }

    /// <summary>
    /// A trip the people simulation asks traffic to make. One per person and
    /// leg: a commuter makes a Work trip in the morning and a Home trip in the
    /// evening. Appended to the <see cref="TripRequest"/> buffer of the people
    /// singleton at the calendar minute the person leaves.
    /// </summary>
    public struct TripRequest : IBufferElementData
    {
        /// <summary>Unique: the day in the high 32 bits, the trip's place in that day's schedule in the low.</summary>
        public ulong TripId;

        public Entity Household;
        public uint HouseholdId;
        public ulong PersonId;

        /// <summary>Calendar time the person leaves (see <see cref="SimClock.CalendarMs"/>).</summary>
        public long DepartCalendarMs;

        public PlaceRef From;
        public PlaceRef To;
        public TripPurpose Purpose;

        /// <summary>1 if the household has a car the person may take.</summary>
        public byte CarAvailable;

        /// <summary>
        /// How the trip is made, once mode choice has decided (see
        /// TransitDemandSystem); None leaves it to traffic or the stand-in.
        /// </summary>
        public TravelMode Mode;

        /// <summary>
        /// How many real trips this one stands for. 1 at the default pace;
        /// at faster paces only a sample is driven (see the roadmap Decisions)
        /// and each counts for several in statistics (<see cref="TripSampling"/>).
        /// </summary>
        public ushort Weight;
    }

    /// <summary>What traffic reports back when a trip ends (or is given up).</summary>
    public struct TripOutcome : IBufferElementData
    {
        public ulong TripId;
        public Entity Household;
        public uint HouseholdId;
        public ulong PersonId;
        public TripPurpose Purpose;
        public TravelMode Mode;

        /// <summary>Door to door, in seconds of the movement clock.</summary>
        public int TravelSeconds;

        /// <summary>0 if the person never got there (no route, gridlock, gave up).</summary>
        public byte Arrived;

        /// <summary>
        /// The request's <see cref="TripRequest.Weight"/>: how many real trips
        /// this outcome counts for in statistics. 0 (not set, or an outcome from
        /// an older save) counts as the day's sampling rate.
        /// </summary>
        public ushort Weight;
    }

    /// <summary>Today's planned trips, sorted by departure time. Private to the people systems.</summary>
    public struct ScheduledTrip : IBufferElementData
    {
        public TripRequest Trip;
    }

    /// <summary>
    /// The trip exchange between people and traffic, a singleton on the people
    /// entity. The game's traffic (HouseholdTrafficSystem) takes the walking,
    /// cycling and car trips it can carry from the <see cref="TripRequest"/>
    /// buffer every tick and appends to the <see cref="TripOutcome"/> buffer
    /// when each ends; a stand-in completes the rest at once with a travel
    /// time from distance.
    /// </summary>
    public struct TripExchange : IComponentData
    {
        /// <summary>
        /// 1 when some other consumer (a mod, a test) reads and clears the
        /// requests itself: the game's traffic and the stand-in both stand aside.
        /// 0 (the default) lets them do it.
        /// </summary>
        public byte ExternalTraffic;

        /// <summary>Next scheduled trip to hand out.</summary>
        public int Cursor;

        /// <summary>1 in this many trips is driven (1, 7 or 30 by pace).</summary>
        public int SampleEvery;

        /// <summary>Trips people make today, counted in full (not only the sampled ones).</summary>
        public int PlannedToday;

        /// <summary>Sampled trips handed to traffic today (not weighted: the agents actually sent).</summary>
        public int RequestedToday;

        /// <summary>
        /// Trips reported back today and their total travel time in seconds,
        /// both weighted: an outcome of weight 7 adds 7 trips and 7 times its
        /// time, so <see cref="TripSampling.AverageSeconds"/> of the two is the
        /// average trip at every pace.
        /// </summary>
        public int CompletedToday;
        public long TravelSecondsToday;
    }

    /// <summary>
    /// Plans a household's day on the calendar: commutes to work and school,
    /// shopping and going out, by weekday, school holidays and the hours of
    /// each person's job.
    /// </summary>
    public static class DayPlanner
    {
        public const uint StreamId = 0x50454F03u;

        /// <summary>Seconds of a typical door-to-door trip at the given straight-line distance.</summary>
        public static int EstimateTravelSeconds(float metres, bool car) =>
            300 + (int)(metres * 1.3f / (car ? 8.3f : metres < 1500f ? 1.3f : 5f));

        /// <summary>Seconds of a typical trip by a chosen mode: walking at 1.3 m/s and cycling at 15 km/h on streets 1.3 and 1.2 times the straight line.</summary>
        public static int EstimateTravelSeconds(float metres, TravelMode mode) => mode switch
        {
            TravelMode.Walk => (int)(metres * 1.3f / 1.3f),
            TravelMode.Bike => 120 + (int)(metres * 1.2f / 4.2f),
            TravelMode.Car => EstimateTravelSeconds(metres, true),
            _ => EstimateTravelSeconds(metres, false),
        };

        /// <summary>Monday = 0 ... Sunday = 6. Day 0 (1 January 1970) was a Thursday.</summary>
        public static int DayOfWeek(int day) => (int)(((long)day + 3) % 7 + 7) % 7;

        /// <summary>Pace to sampling: at the default pace every trip is driven (see <see cref="TripSampling"/>).</summary>
        public static int SampleEvery(CalendarPace pace) => TripSampling.SampleEvery(pace);

        /// <summary>
        /// Adds the household's trips for <paramref name="day"/> to <paramref name="trips"/>
        /// (only the sampled ones) and returns how many trips it makes in full.
        /// </summary>
        public static int Plan(Entity entity, in Household household, NativeArray<Person> members, int day, uint worldSeed,
            int sampleEvery, NativeQueue<TripRequest>.ParallelWriter trips)
        {
            if (household.IsHomeless || members.Length == 0)
            {
                return 0;
            }

            int dow = DayOfWeek(day);
            bool weekday = dow < 5;
            GameCalendar.CivilFromDays(day, out _, out int month, out _);
            bool schoolHoliday = month == 7 || month == 8;
            long dayStart = day * GameCalendar.MsPerDay;
            var home = new PlaceRef(PlaceKind.Home, household.HomeId, household.HomePosition);
            int cars = household.Cars;
            int planned = 0;
            var ctx = new Context { Entity = entity, HouseholdId = household.Id, DayStart = dayStart, Day = day, Seed = worldSeed, SampleEvery = sampleEvery };

            // The cars go to the adult commuters with the longest trips; what is left stays home for the others.
            int driving = 0;
            for (int i = 0; i < members.Length; i++)
            {
                if (CommutesByCar(members[i], day, worldSeed, weekday, home.Position, out _))
                {
                    driving++;
                }
            }

            int carsAtHome = math.max(0, cars - driving);

            PlaceRef shops = household.Shops;
            PlaceRef leisure = household.Leisure;
            bool shopped = false;
            for (int i = 0; i < members.Length; i++)
            {
                Person p = members[i];
                Random random = SimRandom.ForKey(worldSeed, StreamId, day, p.Id);
                int age = Demography.AgeOn(p.BirthDay, day);

                if (p.Activity == Activity.Working && p.Work.IsSet && (weekday ? random.NextInt(0, 100) < 96 : random.NextInt(0, 100) < 12))
                {
                    bool car = cars > 0 && CarRank(members, i, day, worldSeed, weekday, home.Position) < cars;
                    ctx.Car = (byte)(car ? 1 : 0);
                    int travel = EstimateTravelSeconds(math.distance(home.Position, p.Work.Position), car) / 60;
                    int leave = p.ShiftStartMinute - travel - random.NextInt(0, 16);
                    int back = p.ShiftStartMinute + 8 * 60 + 30 + random.NextInt(0, 31);
                    planned += Pair(ref ctx, p.Id, home, p.Work, TripPurpose.Work, leave, back, trips);
                }

                bool studies = p.Activity == Activity.Pupil || p.Activity == Activity.Student;
                if (studies && weekday && !schoolHoliday && p.School.IsSet && random.NextInt(0, 100) < 97)
                {
                    int leave = 7 * 60 + 45 + random.NextInt(0, 31);
                    int back = p.Activity == Activity.Pupil ? 15 * 60 + 30 + random.NextInt(0, 121) : 12 * 60 + random.NextInt(0, 6 * 60);
                    // Driven (or driving) only in a car nobody took to work.
                    ctx.Car = (byte)(carsAtHome > 0 ? 1 : 0);
                    planned += Pair(ref ctx, p.Id, home, p.School, TripPurpose.School, leave, back, trips);
                }

                if (age < Demography.AdultAge)
                {
                    continue;
                }

                // One adult does the household's shopping on some days.
                int shopChance = dow == 5 ? 55 : dow == 6 ? 10 : 35;
                if (!shopped && shops.IsSet && random.NextInt(0, 100) < shopChance)
                {
                    shopped = true;
                    int leave = 10 * 60 + random.NextInt(0, 9 * 60);
                    ctx.Car = CarAt(cars, carsAtHome, leave);
                    planned += Pair(ref ctx, p.Id, home, shops, TripPurpose.Shopping, leave, leave + 45 + random.NextInt(0, 46), trips);
                }

                bool daytime = p.Activity == Activity.Retired || p.Activity == Activity.JobSeeking || !weekday;
                int outChance = p.Activity == Activity.Retired ? 30 : weekday ? 15 : 35;
                if (leisure.IsSet && random.NextInt(0, 100) < outChance)
                {
                    int leave = daytime ? 9 * 60 + random.NextInt(0, 8 * 60) : 18 * 60 + random.NextInt(0, 3 * 60);
                    ctx.Car = CarAt(cars, carsAtHome, leave);
                    planned += Pair(ref ctx, p.Id, home, leisure, TripPurpose.Leisure, leave, leave + 60 + random.NextInt(0, 121), trips);
                }
            }

            return planned;
        }

        /// <summary>From this minute on, cars taken to work are back home for the evening.</summary>
        const int EveningMinute = 18 * 60;

        /// <summary>
        /// Whether <paramref name="p"/> is an adult who goes to work today (the
        /// same first draw <see cref="Plan"/> makes for them), and how far.
        /// </summary>
        static bool CommutesByCar(in Person p, int day, uint seed, bool weekday, float3 home, out float metres)
        {
            metres = 0f;
            if (p.Activity != Activity.Working || !p.Work.IsSet || Demography.AgeOn(p.BirthDay, day) < Demography.AdultAge)
            {
                return false;
            }

            Random random = SimRandom.ForKey(seed, StreamId, day, p.Id);
            if (!(weekday ? random.NextInt(0, 100) < 96 : random.NextInt(0, 100) < 12))
            {
                return false;
            }

            metres = math.distance(home, p.Work.Position);
            return true;
        }

        /// <summary>
        /// Place of member <paramref name="index"/> in the queue for the
        /// household's cars: how many adult commuters going today have a longer
        /// trip (or as long, and come first). int.MaxValue if not commuting.
        /// </summary>
        static int CarRank(NativeArray<Person> members, int index, int day, uint seed, bool weekday, float3 home)
        {
            if (!CommutesByCar(members[index], day, seed, weekday, home, out float mine))
            {
                return int.MaxValue;
            }

            int rank = 0;
            for (int j = 0; j < members.Length; j++)
            {
                if (j != index && CommutesByCar(members[j], day, seed, weekday, home, out float other) && (other > mine || (other == mine && j < index)))
                {
                    rank++;
                }
            }

            return rank;
        }

        /// <summary>A car for a trip leaving at <paramref name="leaveMinute"/>: one nobody took to work, or any in the evening.</summary>
        static byte CarAt(int cars, int carsAtHome, int leaveMinute) =>
            (byte)(carsAtHome > 0 || (cars > 0 && leaveMinute >= EveningMinute) ? 1 : 0);

        struct Context
        {
            public Entity Entity;
            public uint HouseholdId;
            public long DayStart;
            public int Day;
            public uint Seed;
            public int SampleEvery;
            public byte Car;
        }

        /// <summary>An outbound trip and the trip home, sampled together. Returns 2 (trips made in full).</summary>
        static int Pair(ref Context ctx, ulong personId, PlaceRef home, PlaceRef to, TripPurpose purpose, int leaveMinute, int backMinute, NativeQueue<TripRequest>.ParallelWriter trips)
        {
            if (ctx.SampleEvery > 1)
            {
                Random sample = SimRandom.ForKey(ctx.Seed, StreamId ^ (uint)(purpose + 1), ctx.Day, personId);
                if (sample.NextInt(0, ctx.SampleEvery) != 0)
                {
                    return 2;
                }
            }

            leaveMinute = math.clamp(leaveMinute, 0, 24 * 60 - 2);
            backMinute = math.clamp(backMinute, leaveMinute + 1, 24 * 60 - 1);
            trips.Enqueue(Make(ref ctx, personId, home, to, purpose, leaveMinute));
            trips.Enqueue(Make(ref ctx, personId, to, home, TripPurpose.Home, backMinute));
            return 2;
        }

        static TripRequest Make(ref Context ctx, ulong personId, PlaceRef from, PlaceRef to, TripPurpose purpose, int minute) =>
            new TripRequest
            {
                Household = ctx.Entity,
                HouseholdId = ctx.HouseholdId,
                PersonId = personId,
                DepartCalendarMs = ctx.DayStart + minute * GameCalendar.MsPerMinute,
                From = from,
                To = to,
                Purpose = purpose,
                CarAvailable = ctx.Car,
                Weight = (ushort)math.max(1, ctx.SampleEvery),
            };

        /// <summary>Sort order of a day's schedule: departure time, then household, person and purpose, so it never depends on job order.</summary>
        public struct DepartureOrder : System.Collections.Generic.IComparer<TripRequest>
        {
            public int Compare(TripRequest a, TripRequest b)
            {
                int c = a.DepartCalendarMs.CompareTo(b.DepartCalendarMs);
                if (c != 0) return c;
                c = a.HouseholdId.CompareTo(b.HouseholdId);
                if (c != 0) return c;
                c = a.PersonId.CompareTo(b.PersonId);
                if (c != 0) return c;
                c = ((int)a.Purpose).CompareTo((int)b.Purpose);
                return c != 0 ? c : ((int)a.From.Kind).CompareTo((int)b.From.Kind);
            }
        }
    }
}
