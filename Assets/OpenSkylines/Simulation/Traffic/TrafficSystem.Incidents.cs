using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Simulation.Disasters;
using OpenSkylines.Simulation.People;
using OpenSkylines.Simulation.Services;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Simulation.Traffic
{
    // Road incidents' people (issue #580; docs/design/DISASTERS.md "Road incidents"; the traffic's side is TrafficSim.Incidents.cs).
    public sealed partial class TrafficSystem
    {
        /// <summary>Random stream of who is in a vehicle a crash or flood water stops, and what befalls them. Never reuse it.</summary>
        public const uint IncidentPeopleStream = 0x1EC0_0580u;

        /// <summary>Households tried for each seat before the seat counts as nobody the city knows (a visitor).</summary>
        const int SeatTries = 16;

        /// <summary>Before the step: incidents happen on the player's roads (not on a demo grid), keyed by the world seed.</summary>
        void PrepareIncidents(in SimClock clock)
        {
            if (Sim == null)
            {
                return;
            }

            Sim.IncidentsOn = !DemoActive;
            Sim.Seed = clock.WorldSeed;
        }

        /// <summary>
        /// After the step: the people of incidents not yet drawn for. A crash's
        /// victims (<see cref="RoadIncidentRules.Victims"/>) once, a stall's
        /// occupants (<see cref="RoadIncidentRules.Occupants"/>) each time the
        /// water over it deepens (<see cref="FloodHazard.InVehicleBetween"/>).
        /// The people in the vehicle are residents out now
        /// (<see cref="DisasterCasualties.SpotOf"/>: out, out of doors), each
        /// seat by its own draw keyed by (world seed, the stream, the
        /// incident, the seat), households in id order. The dead leave their
        /// households and wait for the hearses; the hurt are emergencies of
        /// the health service where the vehicle stands (an accident; in flood
        /// water, the flood's, counted with it).
        /// </summary>
        void TakeIncidentCasualties(in SimClock clock)
        {
            if (Sim == null || DemoActive || Sim.Incidents.Count == 0 || !DisasterCasualties.Enabled)
            {
                return;
            }

            List<RoadIncident> due = null;
            foreach (RoadIncident i in Sim.Incidents.All)
            {
                bool crash = i.Kind == RoadIncidentKind.Crash && !i.Reported;
                bool deeper = i.Kind == RoadIncidentKind.FloodStall && i.WaterMm > i.DrawnMm;
                if (crash || deeper)
                {
                    (due ??= new List<RoadIncident>()).Add(i);
                }
            }

            if (due == null)
            {
                return;
            }

            CompleteDependency();
            EntityManager em = EntityManager;
            using NativeArray<Entity> households = HouseholdOps.SortedHouseholds(em, Allocator.Temp);
            EvacuationLedger ledger = EvacuationSystem.Of(World);
            HealthCare care = HealthSystem.CareOf(World);
            HouseholdTraffic trips = HouseholdTrafficSystem.Of(World);
            int today = (int)clock.DayNumber;
            var dead = new List<(Entity household, ulong person, float x, float z)>();
            var taken = new HashSet<ulong>();
            int floodDead = 0, floodHurt = 0;
            foreach (RoadIncident i in due)
            {
                if (i.Kind == RoadIncidentKind.Crash)
                {
                    i.Reported = true;
                    RoadIncidentRules.Victims(i.Severity, out int killed, out int hurt, out bool critical);
                    CallPolice(i, clock);
                    NoticeCrash(i, clock);
                    for (int seat = 0; seat < killed + hurt; seat++)
                    {
                        if (!PickOccupant(em, trips, i.Agent, households, ledger, clock, i.Id, seat, taken, out Entity e, out Household h, out Person p))
                        {
                            continue;
                        }

                        if (seat < killed)
                        {
                            dead.Add((e, p.Id, i.X, i.Z));
                        }
                        else
                        {
                            Hurt(care, h, p, EmergencyCause.Accident, critical && seat == killed, i, today, clock, seat);
                        }
                    }

                    continue;
                }

                // A stall: its people drawn for what the deeper water adds.
                bool bus = Sim.Agents[i.Agent].Mode == Core.Traffic.TravelMode.Bus;
                CasualtyChance chance = FloodHazard.InVehicleBetween(i.DrawnMm / 1000.0, i.WaterMm / 1000.0, bus);
                ulong salt = (ulong)i.DrawnMm + 1;
                i.DrawnMm = i.WaterMm;
                if (chance.None)
                {
                    continue;
                }

                int occupants = RoadIncidentRules.Occupants(bus, DisasterRandom.For(clock.WorldSeed, IncidentPeopleStream, i.Id, ulong.MaxValue).NextDouble());
                for (int seat = 0; seat < occupants; seat++)
                {
                    if (!PickOccupant(em, trips, i.Agent, households, ledger, clock, i.Id, seat, taken, out Entity e, out Household h, out Person p))
                    {
                        continue;
                    }

                    CasualtyOutcome o = Casualties.Draw(clock.WorldSeed, IncidentPeopleStream, i.Id, p.Id, salt, chance);
                    if (o == CasualtyOutcome.Killed)
                    {
                        dead.Add((e, p.Id, i.X, i.Z));
                        floodDead++;
                    }
                    else if (o == CasualtyOutcome.Injured)
                    {
                        Hurt(care, h, p, EmergencyCause.Disaster, false, i, today, clock, seat);
                        floodHurt++;
                    }
                }
            }

            int died = DisasterCasualties.Die(em, dead, today);
            floodDead = System.Math.Min(floodDead, died);
            FloodPeopleSystem.CaughtInVehicles(floodDead, floodHurt, clock.CalendarMs);
        }

        /// <summary>
        /// One of the people in a vehicle. A household's trip
        /// (<see cref="HouseholdTraffic.TryTravellerOf"/>) carries its own
        /// traveller in the first seat and members of the same household in
        /// the others (each seat by its own draw among those not yet drawn);
        /// any other vehicle, or a seat its household cannot fill, is a
        /// resident out now (<see cref="PickTraveller"/>).
        /// </summary>
        static bool PickOccupant(EntityManager em, HouseholdTraffic trips, int agent, NativeArray<Entity> households, EvacuationLedger ledger, in SimClock clock,
            int incident, int seat, HashSet<ulong> taken, out Entity household, out Household h, out Person person)
        {
            if (trips != null && trips.TryTravellerOf(agent, out Entity e, out ulong traveller) && em.Exists(e) && em.HasComponent<Household>(e) && em.HasBuffer<Person>(e))
            {
                Household hh = em.GetComponentData<Household>(e);
                DynamicBuffer<Person> members = em.GetBuffer<Person>(e, true);
                int n = members.Length;
                int start = seat == 0 ? 0 : DisasterRandom.For(clock.WorldSeed, IncidentPeopleStream ^ 0x5EA7u, incident, (ulong)seat).NextInt(System.Math.Max(1, n));
                for (int k = 0; k < n; k++)
                {
                    Person p = members[(start + k) % n];
                    bool fits = seat == 0 ? p.Id == traveller : p.Id != traveller;
                    if (!fits || taken.Contains(p.Id)) continue;
                    taken.Add(p.Id);
                    household = e;
                    h = hh;
                    person = p;
                    return true;
                }
            }

            return PickTraveller(em, households, ledger, clock, incident, seat, taken, out household, out h, out person);
        }

        /// <summary>A crash with someone hurt calls the police to it (<see cref="PoliceDepartment.Report"/>, through the services' dispatch); the ambulances come with the hurt.</summary>
        void CallPolice(RoadIncident i, in SimClock clock)
        {
            if (i.Severity == RoadIncidentSeverity.DamageOnly)
            {
                return;
            }

            PoliceDepartment police = PoliceSystem.Of(World);
            ServiceDispatcher dispatcher = ServiceDispatchSystem.Of(World);
            if (police == null || dispatcher == null)
            {
                return;
            }

            police.Report(dispatcher, i.X, i.Z, i.Severity >= RoadIncidentSeverity.Serious ? IncidentSeverity.Serious : IncidentSeverity.Minor, clock.Tick);
        }

        /// <summary>A notice of a bad or deadly crash, at most one an hour in each square kilometre (<see cref="RoadIncidentLog.NoticeDue"/>).</summary>
        void NoticeCrash(RoadIncident i, in SimClock clock)
        {
            if (i.Severity < RoadIncidentSeverity.Serious)
            {
                return;
            }

            long hour = Core.Calendar.GameCalendar.FloorDiv(clock.CalendarMs, Core.Calendar.GameCalendar.MsPerHour);
            if (!Sim.Incidents.NoticeDue(i.X, i.Z, hour))
            {
                return;
            }

            bool fatal = i.Severity == RoadIncidentSeverity.Fatal;
            NotificationFeed.Post(clock.CalendarMs, NotificationArea.Transport, fatal ? Importance.Critical : Importance.Warning,
                fatal ? Translations.T("Fatal road crash") : Translations.T("Serious road crash"),
                Translations.T("A lane is blocked while the police and ambulances deal with it. Ice, snow, ash and speed make crashes likelier."),
                new Unity.Mathematics.float3(i.X, Core.Terrain.MapSession.GroundHeight(i.X, i.Z), i.Z), "transport");
        }

        /// <summary>One of the people in a vehicle: a resident out now, not evacuated, not already drawn this step; false for nobody the city knows.</summary>
        static bool PickTraveller(EntityManager em, NativeArray<Entity> households, EvacuationLedger ledger, in SimClock clock, int incident, int seat,
            HashSet<ulong> taken, out Entity household, out Household h, out Person person)
        {
            household = Entity.Null;
            h = default;
            person = default;
            if (households.Length == 0)
            {
                return false;
            }

            DisasterRandom random = DisasterRandom.For(clock.WorldSeed, IncidentPeopleStream, incident, (ulong)seat);
            for (int t = 0; t < SeatTries; t++)
            {
                Entity e = households[random.NextInt(households.Length)];
                int pick = (int)(random.NextDouble() * 1_000_000);
                if (!em.Exists(e) || !em.HasComponent<Household>(e) || !em.HasBuffer<Person>(e))
                {
                    continue;
                }

                Household hh = em.GetComponentData<Household>(e);
                if (hh.IsHomeless || ledger != null && ledger.IsAway(hh.Id, clock.CalendarMs))
                {
                    continue;
                }

                DynamicBuffer<Person> members = em.GetBuffer<Person>(e, true);
                if (members.Length == 0)
                {
                    continue;
                }

                Person p = members[pick % members.Length];
                Whereabouts where = DisasterCasualties.SpotOf(hh, p, clock).Where;
                if (where != Whereabouts.Out && where != Whereabouts.Outdoors || !taken.Add(p.Id))
                {
                    continue;
                }

                household = e;
                h = hh;
                person = p;
                return true;
            }

            return false;
        }

        static void Hurt(HealthCare care, in Household h, in Person p, EmergencyCause cause, bool critical, RoadIncident i, int today, in SimClock clock, int seat)
        {
            if (care == null)
            {
                return;
            }

            int age = Demography.AgeOn(p.BirthDay, today);
            DisasterRandom random = DisasterRandom.For(clock.WorldSeed, IncidentPeopleStream ^ 0xC217u, i.Id, (ulong)seat);
            critical = critical || random.NextDouble() * 100 < HealthRules.CriticalPercent(cause, age);
            care.Report(h.Id, p.Id, age, cause, critical, i.X, i.Z, clock.CalendarMs, (uint)random.NextULong());
        }
    }
}
