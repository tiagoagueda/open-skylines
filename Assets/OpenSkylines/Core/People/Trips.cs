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

        /// <summary>
        /// An adult taking children to school or day care, or fetching them;
        /// the children ride along and make no trip of their own.
        /// </summary>
        Escort,

        /// <summary>
        /// A household leaving its home under an evacuation order, to a
        /// shelter or out of town (issue #358, <see cref="EvacuationLedger"/>);
        /// the whole household goes along. The way back is a <see cref="Home"/> trip.
        /// </summary>
        Evacuation,
    }

    /// <summary>How a trip was made, as traffic reports it.</summary>
    public enum TravelMode : byte
    {
        None,
        Walk,
        Bike,
        Car,
        PublicTransport,

        /// <summary>By taxi (issue #184). Appended: saved as a byte.</summary>
        Taxi,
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
    /// each person's job (from the firm's opening hours, see
    /// <c>OpeningHours.ShiftStartMinute</c>). Shopping keeps to the usual shop
    /// hours, and on Friday and Saturday nights young adults go out late and
    /// come home after midnight (issue #272): trips home may leave up to
    /// <see cref="LatestReturnMinute"/>, on the next morning, and the day's
    /// schedule carries them over.
    /// </summary>
    public static class DayPlanner
    {
        public const uint StreamId = 0x50454F03u;

        /// <summary>Stream of the lifelong draw that decides whether an infant goes to day care.</summary>
        public const uint DayCareStreamId = 0x50454F0Du;

        /// <summary>Pupils under this age are taken to school by an adult of the household when one can.</summary>
        public const int EscortAge = 10;

        /// <summary>Most different schools or day cares one escort goes round; further children go alone (or stay home).</summary>
        public const int MaxEscortStops = 3;

        /// <summary>Seconds of a typical door-to-door trip at the given straight-line distance.</summary>
        public static int EstimateTravelSeconds(float metres, bool car) =>
            300 + (int)(metres * 1.3f / (car ? 8.3f : metres < 1500f ? 1.3f : 5f));

        /// <summary>Seconds of a typical trip by a chosen mode: walking at 1.3 m/s and cycling at 15 km/h on streets 1.3 and 1.2 times the straight line.</summary>
        public static int EstimateTravelSeconds(float metres, TravelMode mode) => mode switch
        {
            TravelMode.Walk => (int)(metres * 1.3f / 1.3f),
            TravelMode.Bike => 120 + (int)(metres * 1.2f / 4.2f),
            TravelMode.Car => EstimateTravelSeconds(metres, true),
            TravelMode.Taxi => EstimateTravelSeconds(metres, true),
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
            int sampleEvery, NativeQueue<TripRequest>.ParallelWriter trips) =>
            Plan(entity, household, members, day, worldSeed, sampleEvery, SchoolCalendar.Default, trips);

        /// <summary>
        /// As above, with the school holidays and day care closures of
        /// <paramref name="calendar"/> (the game passes <see cref="SchoolCalendar.Current"/>).
        /// </summary>
        public static int Plan(Entity entity, in Household household, NativeArray<Person> members, int day, uint worldSeed,
            int sampleEvery, in SchoolCalendar calendar, NativeQueue<TripRequest>.ParallelWriter trips) =>
            Plan(entity, household, members, day, worldSeed, sampleEvery, calendar, default(HolidayDay), trips);

        /// <summary>
        /// As above, on a public holiday or its eve (issue #760; the game
        /// passes <see cref="PublicHolidayCalendar.At"/>). A holiday is no
        /// weekday: few work, schools and day care are closed, shopping is as
        /// on a Sunday and people go out by day. The evening before is like a
        /// Friday's, and a festival's like a Saturday's, with more going out.
        /// </summary>
        public static int Plan(Entity entity, in Household household, NativeArray<Person> members, int day, uint worldSeed,
            int sampleEvery, in SchoolCalendar calendar, HolidayDay holiday, NativeQueue<TripRequest>.ParallelWriter trips)
        {
            if (household.IsHomeless || members.Length == 0)
            {
                return 0;
            }

            int dow = DayOfWeek(day);
            bool weekday = dow < 5 && !holiday.IsHoliday;
            bool schoolHoliday = calendar.IsSchoolHoliday(day);
            bool dayCareOpen = weekday && !calendar.IsDayCareClosed(day);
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

            // Who takes the young children to school and day care today (-1: nobody can, so pupils go alone).
            bool escortWorks = false, carerAtHome = false;
            int escort = weekday ? Escort(members, day, worldSeed, home.Position, out escortWorks, out carerAtHome) : -1;

            var stops = new FixedList128Bytes<EscortStop>();
            int workLeave = 0, workBack = 0;
            byte workCar = 0;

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
                    if (i == escort && escortWorks)
                    {
                        // The commute goes by the children's school: planned with the escort below.
                        workLeave = leave;
                        workBack = back;
                        workCar = ctx.Car;
                    }
                    else
                    {
                        planned += Pair(ref ctx, p.Id, home, p.Work, TripPurpose.Work, leave, back, trips);
                    }
                }

                bool studies = p.Activity == Activity.Pupil || p.Activity == Activity.Student;
                if (studies && weekday && !schoolHoliday && p.School.IsSet && random.NextInt(0, 100) < 97)
                {
                    int leave = 7 * 60 + 45 + random.NextInt(0, 31);
                    int back = p.Activity == Activity.Pupil ? 15 * 60 + 30 + random.NextInt(0, 121) : 12 * 60 + random.NextInt(0, 6 * 60);
                    bool escorted = p.Activity == Activity.Pupil && age < EscortAge && escort >= 0 && AddStop(ref stops, p.School, leave, back);
                    if (!escorted)
                    {
                        // Driven (or driving) only in a car nobody took to work.
                        ctx.Car = (byte)(carsAtHome > 0 ? 1 : 0);
                        planned += Pair(ref ctx, p.Id, home, p.School, TripPurpose.School, leave, back, trips);
                    }
                }

                // Infants in day care are always taken there; with nobody to take them they stay home.
                if (p.Activity == Activity.Infant && dayCareOpen && escort >= 0 && p.School.IsSet
                    && InDayCare(p, age, carerAtHome, worldSeed) && random.NextInt(0, 100) < 95)
                {
                    int leave = 7 * 60 + 45 + random.NextInt(0, 76);
                    int back = 16 * 60 + 30 + random.NextInt(0, 121);
                    AddStop(ref stops, p.School, leave, back);
                }

                if (age < Demography.AdultAge)
                {
                    continue;
                }

                // One adult does the household's shopping on some days, while the shops are open.
                int shopChance = holiday.IsHoliday || dow == 6 ? 10 : dow == 5 ? 55 : 35;
                if (!shopped && shops.IsSet && random.NextInt(0, 100) < shopChance)
                {
                    shopped = true;
                    int leave = ShopsOpenMinute + 60 + random.NextInt(0, ShopsCloseMinute - ShopsOpenMinute - 120);
                    ctx.Car = CarAt(cars, carsAtHome, leave);
                    planned += Pair(ref ctx, p.Id, home, shops, TripPurpose.Shopping, leave, leave + 45 + random.NextInt(0, 46), trips);
                }

                bool daytime = p.Activity == Activity.Retired || p.Activity == Activity.JobSeeking || !weekday;
                int outChance = p.Activity == Activity.Retired ? 30 : weekday ? 15 : 35;
                if (holiday.Festival != 0) outChance += FestivalOutingBonus;
                bool wentOut = false;
                if (leisure.IsSet && random.NextInt(0, 100) < outChance)
                {
                    wentOut = !daytime;
                    int leave = daytime ? 9 * 60 + random.NextInt(0, 8 * 60) : 18 * 60 + random.NextInt(0, 3 * 60);
                    ctx.Car = CarAt(cars, carsAtHome, leave);
                    planned += Pair(ref ctx, p.Id, home, leisure, TripPurpose.Leisure, leave, leave + 60 + random.NextInt(0, 121), trips);
                }

                // A night out: bars and clubs, home after midnight.
                if (!wentOut && leisure.IsSet && random.NextInt(0, 1000) < NightOutPermille(age, holiday.NightDayOfWeek(dow)))
                {
                    int leave = 22 * 60 + random.NextInt(0, 91);
                    int back = leave + 150 + random.NextInt(0, 151);
                    ctx.Car = CarAt(cars, carsAtHome, leave);
                    planned += Pair(ref ctx, p.Id, home, leisure, TripPurpose.Leisure, leave, back, trips);
                }
            }

            if (escort >= 0)
            {
                Person e = members[escort];
                if (stops.Length == 0)
                {
                    if (escortWorks)
                    {
                        ctx.Car = workCar;
                        planned += Pair(ref ctx, e.Id, home, e.Work, TripPurpose.Work, workLeave, workBack, trips);
                    }
                }
                else
                {
                    ctx.Car = escortWorks ? workCar : (byte)(carsAtHome > 0 ? 1 : 0);
                    planned += EscortRound(ref ctx, e.Id, home, e.Work, ref stops, escortWorks, workBack, trips);
                }
            }

            return planned;
        }

        /// <summary>A school or day care the escort goes to: when the first child there starts and the last one finishes.</summary>
        struct EscortStop
        {
            public PlaceRef Place;
            public short Leave;
            public short Back;
        }

        /// <summary>Adds a child's school to the escort's round. False when the round is full (the child goes alone).</summary>
        static bool AddStop(ref FixedList128Bytes<EscortStop> stops, PlaceRef place, int leave, int back)
        {
            for (int s = 0; s < stops.Length; s++)
            {
                EscortStop stop = stops[s];
                if (stop.Place.Kind == place.Kind && stop.Place.Id == place.Id)
                {
                    stop.Leave = (short)math.min(stop.Leave, leave);
                    stop.Back = (short)math.max(stop.Back, back);
                    stops[s] = stop;
                    return true;
                }
            }

            if (stops.Length >= MaxEscortStops)
            {
                return false;
            }

            stops.Add(new EscortStop { Place = place, Leave = (short)leave, Back = (short)back });
            return true;
        }

        /// <summary>
        /// Who takes the children today: the first adult at home in the
        /// morning (not going to work, not at university), else the first
        /// commuter starting between 8:00 and 10:00, who drops them off on the
        /// way and fetches them after work. -1 if nobody can.
        /// <paramref name="carerAtHome"/> tells whether some adult stays home
        /// by occupation (retired, looking for work), which makes day care for
        /// the youngest less likely.
        /// </summary>
        static int Escort(NativeArray<Person> members, int day, uint seed, float3 home, out bool commutes, out bool carerAtHome)
        {
            commutes = false;
            carerAtHome = false;
            int free = -1, commuter = -1;
            for (int i = 0; i < members.Length; i++)
            {
                Person p = members[i];
                if (Demography.AgeOn(p.BirthDay, day) < Demography.AdultAge)
                {
                    continue;
                }

                carerAtHome |= p.Activity == Activity.Retired || p.Activity == Activity.JobSeeking;
                if (CommutesByCar(p, day, seed, true, home, out _))
                {
                    if (commuter < 0 && p.ShiftStartMinute >= 8 * 60 && p.ShiftStartMinute <= 10 * 60)
                    {
                        commuter = i;
                    }
                }
                else if (free < 0 && p.Activity != Activity.Student)
                {
                    free = i;
                }
            }

            if (free >= 0)
            {
                return free;
            }

            commutes = commuter >= 0;
            return commuter;
        }

        /// <summary>
        /// Whether an infant goes to day care: one lifelong draw per child
        /// against the share at that age (about 30 % under one, 60 % at one and
        /// two, 90 % from three, as in Portugal; far fewer under three when an
        /// adult stays home).
        /// </summary>
        public static bool InDayCare(in Person p, int age, bool carerAtHome, uint seed)
        {
            int share = age >= 3 ? 90 : age >= 1 ? (carerAtHome ? 20 : 60) : (carerAtHome ? 5 : 30);
            Random draw = SimRandom.ForKey(seed, DayCareStreamId, 0, p.Id);
            return draw.NextInt(0, 100) < share;
        }

        /// <summary>
        /// The escort's day: drops the children at each stop in turn, then
        /// goes on to work (or back home); in the afternoon fetches them, from
        /// work after the shift or from home in time for the last one, and
        /// brings them home. Sampled as one round. Returns the trips made in full.
        /// </summary>
        static int EscortRound(ref Context ctx, ulong personId, PlaceRef home, PlaceRef work, ref FixedList128Bytes<EscortStop> stops,
            bool works, int workBack, NativeQueue<TripRequest>.ParallelWriter trips)
        {
            bool send = true;
            if (ctx.SampleEvery > 1)
            {
                Random sample = SimRandom.ForKey(ctx.Seed, StreamId ^ (uint)(TripPurpose.Escort + 1), ctx.Day, personId);
                send = sample.NextInt(0, ctx.SampleEvery) == 0;
            }

            int made = 0;

            // Morning, earliest start first.
            SortStops(ref stops, false);
            PlaceRef from = home;
            int minute = stops[0].Leave;
            for (int s = 0; s < stops.Length; s++)
            {
                made += Leg(ref ctx, send, personId, ref from, stops[s].Place, TripPurpose.Escort, ref minute, trips);
            }

            made += Leg(ref ctx, send, personId, ref from, works ? work : home, works ? TripPurpose.Work : TripPurpose.Home, ref minute, trips);

            // Afternoon, earliest finish first.
            SortStops(ref stops, true);
            from = works ? work : home;
            minute = works ? math.max(workBack, minute) : 0;
            for (int s = 0; s < stops.Length; s++)
            {
                if (!works)
                {
                    minute = math.max(minute, stops[s].Back - TravelMinutes(from, stops[s].Place, ctx.Car != 0));
                }

                made += Leg(ref ctx, send, personId, ref from, stops[s].Place, TripPurpose.Escort, ref minute, trips);
            }

            made += Leg(ref ctx, send, personId, ref from, home, TripPurpose.Home, ref minute, trips);
            return made;
        }

        static int TravelMinutes(PlaceRef from, PlaceRef to, bool car) => EstimateTravelSeconds(math.distance(from.Position, to.Position), car) / 60;

        /// <summary>One leg of the escort's round at <paramref name="minute"/>; moves on to the arrival plus a few minutes at a stop.</summary>
        static int Leg(ref Context ctx, bool send, ulong personId, ref PlaceRef from, PlaceRef to, TripPurpose purpose, ref int minute,
            NativeQueue<TripRequest>.ParallelWriter trips)
        {
            int at = math.clamp(minute, 0, 24 * 60 - 1);
            if (send)
            {
                trips.Enqueue(Make(ref ctx, personId, from, to, purpose, at));
            }

            minute = at + 1 + TravelMinutes(from, to, ctx.Car != 0) + (purpose == TripPurpose.Escort ? 5 : 0);
            from = to;
            return 1;
        }

        /// <summary>Insertion sort by start (or finish) minute, then by place, so the round never depends on member order alone.</summary>
        static void SortStops(ref FixedList128Bytes<EscortStop> stops, bool byBack)
        {
            for (int i = 1; i < stops.Length; i++)
            {
                EscortStop x = stops[i];
                int j = i - 1;
                while (j >= 0 && Before(x, stops[j], byBack))
                {
                    stops[j + 1] = stops[j];
                    j--;
                }

                stops[j + 1] = x;
            }
        }

        static bool Before(in EscortStop a, in EscortStop b, bool byBack)
        {
            int ka = byBack ? a.Back : a.Leave, kb = byBack ? b.Back : b.Leave;
            if (ka != kb) return ka < kb;
            if (a.Place.Kind != b.Place.Kind) return a.Place.Kind < b.Place.Kind;
            return a.Place.Id < b.Place.Id;
        }

        /// <summary>From this minute on, cars taken to work are back home for the evening.</summary>
        const int EveningMinute = 18 * 60;

        /// <summary>The usual shop hours (<c>OpeningHours.For(IndustryKind.Retail)</c>): shoppers leave from an hour after opening to an hour before closing.</summary>
        public const int ShopsOpenMinute = 9 * 60;
        public const int ShopsCloseMinute = 20 * 60;

        /// <summary>Per cent more of each adult going out on a festival holiday (issue #760).</summary>
        public const int FestivalOutingBonus = 25;

        /// <summary>Latest a trip home may leave, in minutes from the start of the planned day: 08:00 the next morning (night shifts, nights out).</summary>
        public const int LatestReturnMinute = 32 * 60;

        /// <summary>
        /// Chance, in thousandths, that an adult of <paramref name="age"/> goes
        /// out at night on day <paramref name="dayOfWeek"/> (Monday 0): mostly on
        /// Friday and Saturday nights, and mostly the young.
        /// </summary>
        public static int NightOutPermille(int age, int dayOfWeek)
        {
            bool weekend = dayOfWeek == 4 || dayOfWeek == 5;
            if (age < Demography.AdultAge) return 0;
            if (age < 30) return weekend ? 200 : 25;
            if (age < 45) return weekend ? 90 : 8;
            if (age < 65) return weekend ? 30 : 0;
            return weekend ? 5 : 0;
        }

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
            backMinute = math.clamp(backMinute, leaveMinute + 1, LatestReturnMinute);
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
