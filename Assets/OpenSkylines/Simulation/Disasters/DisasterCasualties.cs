using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Services;
using OpenSkylines.Simulation.People;
using OpenSkylines.Simulation.Services;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Simulation.Disasters
{
    /// <summary>The people a disaster's blow took: dead (gone from their households), hurt (health emergencies) and out of the way.</summary>
    public struct CasualtyCount
    {
        public int Deaths, Injured, Away;

        public void Add(in CasualtyCount o)
        {
            Deaths += o.Deaths;
            Injured += o.Injured;
            Away += o.Away;
        }

        /// <summary>As a toll for <see cref="DisasterScheduler.Report"/> (<see cref="Away"/> as evacuated).</summary>
        public readonly DisasterToll Toll => new DisasterToll { Deaths = Deaths, Injured = Injured, Evacuated = Away };
    }

    /// <summary>
    /// Where a person is when a blow lands (issue #580): their home (with its
    /// building), their job's or school's place, or out (a blow on a building
    /// or a point does not find them there).
    /// </summary>
    public readonly struct CasualtySpot
    {
        public readonly float X, Z;

        /// <summary>The building they are in when it is known (their home), else <see cref="Entity.Null"/>.</summary>
        public readonly Entity Building;

        public readonly Whereabouts Where;

        public CasualtySpot(float x, float z, Entity building, Whereabouts where)
        {
            X = x;
            Z = z;
            Building = building;
            Where = where;
        }
    }

    /// <summary>
    /// The buildings a blow damaged and the chances of the people inside
    /// each (issue #580), found by the building for people at home and by the
    /// place for people at work or school (a footprint containing it, on a
    /// 64 m grid). Filled in a fixed order by the kind.
    /// </summary>
    public sealed class BuildingHits
    {
        const float CellM = 64f;

        readonly Dictionary<Entity, CasualtyChance> m_ByBuilding = new Dictionary<Entity, CasualtyChance>();
        readonly Dictionary<long, List<(float x, float z, float r, CasualtyChance c)>> m_Grid = new Dictionary<long, List<(float, float, float, CasualtyChance)>>();

        public int Count => m_ByBuilding.Count;

        /// <summary>What of the chances inside falls on someone out of doors beside a damaged building (issue #580; a tornado's flying debris may set more).</summary>
        public double OutdoorsShare = BuildingCasualties.InTheStreetShare;

        /// <summary>A building at (x, z), <paramref name="radiusM"/> across its footprint's half, with these chances inside (the later of two adds for one building wins).</summary>
        public void Add(Entity building, float x, float z, float radiusM, in CasualtyChance chance)
        {
            if (chance.None) return;
            m_ByBuilding[building] = chance;
            long key = Key((int)Math.Floor(x / CellM), (int)Math.Floor(z / CellM));
            if (!m_Grid.TryGetValue(key, out var list)) m_Grid[key] = list = new List<(float, float, float, CasualtyChance)>();
            list.Add((x, z, Math.Max(1f, radiusM) + 5f, chance));
        }

        static long Key(int i, int j) => ((long)i << 32) ^ (uint)j;

        /// <summary>The chances of someone at a spot.</summary>
        public CasualtyChance At(in CasualtySpot spot)
        {
            if (spot.Where == Whereabouts.Out) return default;
            if (spot.Building != Entity.Null) return m_ByBuilding.TryGetValue(spot.Building, out CasualtyChance c) ? c : default;
            int ci = (int)Math.Floor(spot.X / CellM), cj = (int)Math.Floor(spot.Z / CellM);
            for (int dj = -1; dj <= 1; dj++)
            {
                for (int di = -1; di <= 1; di++)
                {
                    if (!m_Grid.TryGetValue(Key(ci + di, cj + dj), out var list)) continue;
                    foreach ((float x, float z, float r, CasualtyChance c) in list)
                    {
                        float dx = spot.X - x, dz = spot.Z - z;
                        if (dx * dx + dz * dz <= r * r) return spot.Where == Whereabouts.Outdoors ? c.Scaled(OutdoorsShare, OutdoorsShare) : c;
                    }
                }
            }

            return default;
        }
    }

    /// <summary>
    /// Disaster casualties taken from the population (issue #580,
    /// docs/design/DISASTERS.md "Casualties"): each person of the households
    /// not evacuated (<see cref="EvacuationLedger.IsAway"/>) is first placed
    /// where they are by the time of day (<see cref="PeopleWhereabouts"/>: at
    /// home, at their job's or school's place, or out), then drawn under the
    /// chances the kind gives that spot (<see cref="Casualties.Draw"/>). The
    /// dead leave their households and jobs, are counted in the population's
    /// deaths and wait for the hearses (<see cref="DeathcareLedger.Died"/>);
    /// households left empty go. The hurt are emergencies of the health
    /// service where they are (<see cref="HealthCare.Report"/>,
    /// <see cref="EmergencyCause.Disaster"/>, the first
    /// <see cref="DisasterResponseRules.MaxDispatchedCasualties"/> of a blow
    /// with an ambulance of their own), marked hurt at the response's scene
    /// when it has one, so nobody is hurt twice. Households in id order,
    /// people in their order: the same game takes the same people. Main thread.
    /// </summary>
    public static class DisasterCasualties
    {
        /// <summary>Salt of the draw of who got out of the way, mixed into the kind's stream.</summary>
        const uint AwayStreamSalt = 0xA3A7_0580u;

        /// <summary>Salt of the draw of how badly the hurt are hurt.</summary>
        const uint CriticalStreamSalt = 0xC217_0580u;

        /// <summary>Random stream of where people are (the same for every disaster within <see cref="WhereaboutsPeriodMs"/>). Never reuse it.</summary>
        public const uint WhereaboutsStream = 0x3E7E_0580u;

        /// <summary>A person is drawn at one place for this long, calendar ms.</summary>
        public const long WhereaboutsPeriodMs = 10 * DisasterTime.Minute;

        /// <summary>Lets tests stop disasters taking people (the tolls then count nobody).</summary>
        public static bool Enabled = true;

        /// <summary>The households living in each building (not the homeless), in household id order.</summary>
        public static Dictionary<Entity, List<Entity>> HomesByBuilding(EntityManager em)
        {
            var homes = new Dictionary<Entity, List<Entity>>();
            using NativeArray<Entity> households = HouseholdOps.SortedHouseholds(em, Allocator.Temp);
            foreach (Entity e in households)
            {
                Household h = em.GetComponentData<Household>(e);
                if (h.IsHomeless || h.HomeBuilding == Entity.Null) continue;
                if (!homes.TryGetValue(h.HomeBuilding, out List<Entity> list)) homes[h.HomeBuilding] = list = new List<Entity>();
                list.Add(e);
            }

            return homes;
        }

        /// <summary>Where a person of a household is now (<see cref="PeopleWhereabouts.Of"/>), by their own draw for the time.</summary>
        public static CasualtySpot SpotOf(in Household h, in Person p, in SimClock clock)
        {
            long ms = clock.CalendarMs;
            long day = Core.Calendar.GameCalendar.DayNumber(ms);
            int minute = (int)((ms - day * Core.Calendar.GameCalendar.MsPerDay) / DisasterTime.Minute);
            bool hasWork = p.JobId >= 0 && p.Work.IsSet;
            bool hasSchool = (p.Activity == Activity.Pupil || p.Activity == Activity.Student) && p.School.IsSet;
            DisasterRandom random = DisasterRandom.For(clock.WorldSeed, WhereaboutsStream, Core.Calendar.GameCalendar.FloorDiv(ms, WhereaboutsPeriodMs), p.Id);
            double u = random.NextDouble();
            Whereabouts where = PeopleWhereabouts.Of(hasWork, p.ShiftStartMinute, hasSchool, minute, PeopleWhereabouts.IsWorkday(day) && !PublicHolidayCalendar.Current.IsHoliday((int)day), u);
            // Of those out, a share by the time of day is out of doors round their home (issue #580), by the same person's next draws.
            if (where == Whereabouts.Out) where = PeopleWhereabouts.OutOf(minute, random.NextDouble());
            switch (where)
            {
                case Whereabouts.Work: return new CasualtySpot(p.Work.Position.x, p.Work.Position.z, Entity.Null, where);
                case Whereabouts.School: return new CasualtySpot(p.School.Position.x, p.School.Position.z, Entity.Null, where);
                case Whereabouts.Out: return new CasualtySpot(h.HomePosition.x, h.HomePosition.z, Entity.Null, where);
                case Whereabouts.Outdoors:
                    PeopleWhereabouts.OutdoorsOffset(random.NextDouble(), random.NextDouble(), out float dx, out float dz);
                    return new CasualtySpot(h.HomePosition.x + dx, h.HomePosition.z + dz, Entity.Null, where);
                default: return new CasualtySpot(h.HomePosition.x, h.HomePosition.z, h.HomeBuilding, where);
            }
        }

        /// <summary>
        /// Draws the people of <paramref name="households"/> (every household,
        /// in id order, when null) where they are, under the chances
        /// <paramref name="chanceAt"/> gives each spot (people out get none
        /// unless the kind gives them some). <paramref name="awayShareAt"/>,
        /// when given, is the share of the people at a spot who got out of the
        /// way first (a tsunami's warning), each by their own draw.
        /// <paramref name="salt"/> tells one disaster's blows apart (0 for one
        /// blow). With <paramref name="atHome"/> everyone is taken to be at
        /// home. With <paramref name="tidy"/> households left empty are
        /// removed at once; else call <see cref="Tidy"/> when the blows are done.
        /// </summary>
        public static CasualtyCount Take(EntityManager em, int disasterId, uint stream, ulong salt, in SimClock clock,
            Func<CasualtySpot, CasualtyChance> chanceAt, IReadOnlyList<Entity> households = null,
            Func<CasualtySpot, double> awayShareAt = null, bool tidy = true, bool atHome = false)
        {
            if (chanceAt == null) return default;
            return TakePeople(em, disasterId, stream, clock, (p, spot) => chanceAt(spot), _ => salt, households, awayShareAt, tidy, atHome);
        }

        /// <summary>
        /// <see cref="Take"/> with chances and salt of each person: a kind that
        /// keeps what each person has been through (the flood water's worst)
        /// draws them only for what a blow adds.
        /// </summary>
        public static CasualtyCount TakePeople(EntityManager em, int disasterId, uint stream, in SimClock clock,
            Func<Person, CasualtySpot, CasualtyChance> chanceOf, Func<Person, ulong> saltOf, IReadOnlyList<Entity> households = null,
            Func<CasualtySpot, double> awayShareAt = null, bool tidy = true, bool atHome = false)
        {
            var count = new CasualtyCount();
            if (!Enabled || chanceOf == null) return count;
            if (households == null)
            {
                using NativeArray<Entity> all = HouseholdOps.SortedHouseholds(em, Allocator.Temp);
                var list = new List<Entity>(all.Length);
                foreach (Entity e in all) list.Add(e);
                households = list;
            }

            World world = em.World;
            EvacuationLedger ledger = EvacuationSystem.Of(world);
            HealthCare care = HealthSystem.CareOf(world);
            DisasterResponse response = DisasterResponseSystem.Of(world);
            bool scene = response?.Scene(disasterId) != null;
            int today = (int)clock.DayNumber;
            var dead = new List<(Entity household, ulong person, float x, float z)>();
            foreach (Entity e in households)
            {
                if (!em.Exists(e) || !em.HasComponent<Household>(e)) continue;
                Household h = em.GetComponentData<Household>(e);
                if (h.IsHomeless) continue;
                if (ledger != null && ledger.IsAway(h.Id, clock.CalendarMs)) continue;
                DynamicBuffer<Person> members = em.GetBuffer<Person>(e, true);
                for (int i = 0; i < members.Length; i++)
                {
                    Person p = members[i];
                    CasualtySpot spot = atHome ? new CasualtySpot(h.HomePosition.x, h.HomePosition.z, h.HomeBuilding, Whereabouts.Home) : SpotOf(h, p, clock);
                    ulong personSalt = saltOf != null ? saltOf(p) : 0;
                    CasualtyChance chance = chanceOf(p, spot);
                    double away = awayShareAt != null ? awayShareAt(spot) : 0d;
                    if (chance.None && !(away > 0)) continue;
                    if (away > 0 && DisasterRandom.For(clock.WorldSeed, stream ^ AwayStreamSalt, disasterId, Casualties.Key(p.Id, personSalt)).NextDouble() < away)
                    {
                        count.Away++;
                        continue;
                    }

                    CasualtyOutcome o = Casualties.Draw(clock.WorldSeed, stream, disasterId, p.Id, personSalt, chance);
                    if (o == CasualtyOutcome.Killed)
                    {
                        dead.Add((e, p.Id, spot.X, spot.Z));
                    }
                    else if (o == CasualtyOutcome.Injured)
                    {
                        // Already hurt at the scene (an earlier blow): an emergency already, counted already.
                        if (scene && !response.MarkHurt(disasterId, p.Id)) continue;
                        count.Injured++;
                        if (care == null) continue;
                        int age = Demography.AgeOn(p.BirthDay, today);
                        Unity.Mathematics.Random random = SimRandom.ForKey(clock.WorldSeed, stream ^ CriticalStreamSalt, disasterId, Casualties.Key(p.Id, personSalt));
                        bool critical = random.NextInt(0, 100) < HealthRules.CriticalPercent(EmergencyCause.Disaster, age);
                        care.Report(h.Id, p.Id, age, EmergencyCause.Disaster, critical, spot.X, spot.Z, clock.CalendarMs,
                            random.NextUInt(), count.Injured <= DisasterResponseRules.MaxDispatchedCasualties);
                    }
                }
            }

            count.Deaths = Die(em, dead, today, tidy);
            return count;
        }

        /// <summary>Households the dead left empty go (after blows taken with <c>tidy: false</c>).</summary>
        public static void Tidy(EntityManager em) => HouseholdOps.RemoveEmptyHouseholds(em);

        /// <summary>The dead leave their households and jobs, are counted and wait for the hearses where they died. How many died.</summary>
        public static int Die(EntityManager em, List<(Entity household, ulong person, float x, float z)> dead, int today, bool tidy = true)
        {
            if (dead == null || dead.Count == 0) return 0;
            DeathcareLedger deathcare = DeathcareSystem.Of(em.World);
            int n = 0;
            foreach ((Entity e, ulong id, float x, float z) in dead)
            {
                if (!em.Exists(e) || !em.HasBuffer<Person>(e)) continue;
                Household h = em.GetComponentData<Household>(e);
                DynamicBuffer<Person> members = em.GetBuffer<Person>(e);
                for (int i = 0; i < members.Length; i++)
                {
                    if (members[i].Id != id) continue;
                    if (members[i].JobId >= 0) CityMarkets.Jobs.Release(members[i].JobId, id);
                    members.RemoveAt(i);
                    deathcare?.Died(x, z, today, h.Id);
                    n++;
                    break;
                }
            }

            if (n == 0) return 0;
            using (EntityQuery q = em.CreateEntityQuery(typeof(PopulationStats)))
            {
                if (q.CalculateEntityCount() == 1)
                {
                    Entity statsEntity = q.GetSingletonEntity();
                    PopulationStats stats = em.GetComponentData<PopulationStats>(statsEntity);
                    stats.DeathsThisMonth += n;
                    stats.DeathsThisYear += n;
                    em.SetComponentData(statsEntity, stats);
                }
            }

            if (tidy) HouseholdOps.RemoveEmptyHouseholds(em);
            return n;
        }

        /// <summary>The people in the buildings a blow damaged (<see cref="BuildingHits"/>), wherever they are: at home or at work or school in them.</summary>
        public static CasualtyCount InBuildings(EntityManager em, BuildingHits hits, int disasterId, uint stream, ulong salt, in SimClock clock, bool tidy = true)
        {
            if (hits == null || hits.Count == 0) return default;
            return Take(em, disasterId, stream, salt, clock, spot => hits.At(spot), tidy: tidy);
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Enabled = true;
    }
}
