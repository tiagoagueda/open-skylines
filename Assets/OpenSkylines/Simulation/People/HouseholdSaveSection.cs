using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Transport;
using Unity.Entities;

namespace OpenSkylines.Simulation.People
{
    /// <summary>
    /// Households and their people in saved games, with everything waiting for
    /// them: today's planned trips and the cursor through them, trips handed
    /// to traffic and outcomes not yet read, job leavers the economy has not
    /// yet heard about, and the stand-in housing and job markets (which homes and
    /// jobs are taken). Also the people settings, the id counter and the
    /// population statistics and history.
    ///
    /// <para>Household and person ids are written as they are, so the economy
    /// and politics sections, which refer to households by
    /// <see cref="Household.Id"/>, still point at the right ones. Household
    /// entities are owned here, so other sections (traffic, transit) can refer
    /// to them with <see cref="SaveWriter.WriteEntity"/>.</para>
    ///
    /// <para>Homes are the housing market's numbers (<see cref="Household.HomeId"/>)
    /// and, from version 4, the zoned building as an entity reference
    /// (<see cref="Household.HomeBuilding"/>). The zoned market itself is not
    /// saved: it recounts its homes from the households after a load
    /// (<see cref="ZonedHousingMarket"/>).</para>
    /// </summary>
    [SaveSection]
    public sealed class HouseholdSaveSection : SaveSection
    {
        public override string Id => "people.households";
        /// <summary>
        /// 2: trip outcomes keep their sampling weight. 3: households own a
        /// number of cars (and electric ones) instead of a yes/no, and the
        /// statistics count them. 4: households live in zoned buildings, saved
        /// as a reference to the building after the cars. 5: the months of
        /// notice an evicted household has left (<see cref="Household.NoticeMonths"/>),
        /// one byte after the building. 6: homelessness as a lasting state
        /// (issue #268): the stand-in shelters' beds after the markets, and each
        /// household's months homeless and whether it is sheltered, one byte
        /// each after the notice. 7: each person's months at school in the
        /// current level and the mean quality of their school places (issue
        /// #292), a byte and a ushort after the months seeking work. 8: whether
        /// the household owns or rents its home, what it paid and its mortgage
        /// (issue #275: <see cref="Household.Tenure"/>, a byte, then the price
        /// and the mortgage owed, longs, and the instalment, an int), after
        /// whether it is sheltered; older saves read <see cref="Core.Zoning.HomeTenure.Unknown"/>.
        /// </summary>
        public override int Version => 8;

        /// <summary>After the buildings (400 to 449) that homes will be.</summary>
        public override int Order => 450;

        public override ComponentType[] OwnedComponents => new[] { ComponentType.ReadOnly<Household>() };

        /// <summary>Who provides homes or jobs: someone else (who saves them), the stand-in, or the economy's firms.</summary>
        const byte NotStub = 0, Stub = 1, Firms = 2;

        /// <summary>Fewest bytes a person, a trip and a trip outcome take in any version: what bounds their counts (#444).</summary>
        const int PersonMinBytes = 64, TripMinBytes = 64, OutcomeMinBytes = 32;

        public override void Write(SaveWriter w)
        {
            EntityManager em = w.EntityManager;
            BinaryWriter o = w.Out;

            // Without the people singleton (no people system has run yet), what a new one would hold.
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<PeopleSingleton>());
            bool has = query.TryGetSingletonEntity<PeopleSingleton>(out Entity singleton);

            WriteSettings(o, has ? em.GetComponentData<PeopleSettings>(singleton) : PeopleSettings.Default);
            o.Write(has ? em.GetComponentData<PeopleIds>(singleton).NextHouseholdId : 1u);

            // Statistics: plain counters, written as their bytes (change the structs, bump the version).
            w.WriteRaw(has ? em.GetComponentData<PopulationStats>(singleton) : default);
            if (has)
            {
                DynamicBuffer<AgePyramidBand> pyramid = em.GetBuffer<AgePyramidBand>(singleton, true);
                o.Write(pyramid.Length);
                for (int i = 0; i < pyramid.Length; i++) w.WriteRaw(pyramid[i]);
                DynamicBuffer<PopulationMonth> history = em.GetBuffer<PopulationMonth>(singleton, true);
                o.Write(history.Length);
                for (int i = 0; i < history.Length; i++) w.WriteRaw(history[i]);
            }
            else
            {
                o.Write(AgePyramidBand.Count);
                for (int i = 0; i < AgePyramidBand.Count; i++) w.WriteRaw(default(AgePyramidBand));
                o.Write(0);
            }

            WriteMarkets(o);
            // The stand-in shelters' beds, or -1 when services provide shelters (and save them).
            o.Write(CityMarkets.Shelters is StubShelters shelters ? shelters.Beds : -1);

            List<Entity> households = w.Owned(ComponentType.ReadOnly<Household>());
            o.Write(households.Count);
            foreach (Entity e in households)
            {
                w.WriteOwned(e);
                Household household = em.GetComponentData<Household>(e);
                WriteHousehold(o, household);
                w.WriteEntity(household.HomeBuilding);
                o.Write(household.NoticeMonths);
                o.Write(household.HomelessMonths);
                o.Write(household.Sheltered);
                o.Write((byte)household.Tenure);
                o.Write(household.HomePriceCents);
                o.Write(household.MortgageCents);
                o.Write(household.MortgagePaymentCents);
                DynamicBuffer<Person> members = em.GetBuffer<Person>(e, true);
                o.Write(members.Length);
                for (int i = 0; i < members.Length; i++) WritePerson(o, members[i]);
            }

            TripExchange exchange = has ? em.GetComponentData<TripExchange>(singleton) : new TripExchange { SampleEvery = 1 };
            o.Write(exchange.ExternalTraffic);
            o.Write(exchange.Cursor);
            o.Write(exchange.SampleEvery);
            o.Write(exchange.PlannedToday);
            o.Write(exchange.RequestedToday);
            o.Write(exchange.CompletedToday);
            o.Write(exchange.TravelSecondsToday);

            if (!has)
            {
                o.Write(0); // planned trips
                o.Write(0); // requests
                o.Write(0); // outcomes
                return;
            }

            DynamicBuffer<ScheduledTrip> schedule = em.GetBuffer<ScheduledTrip>(singleton, true);
            o.Write(schedule.Length);
            for (int i = 0; i < schedule.Length; i++) WriteTrip(w, schedule[i].Trip);
            DynamicBuffer<TripRequest> requests = em.GetBuffer<TripRequest>(singleton, true);
            o.Write(requests.Length);
            for (int i = 0; i < requests.Length; i++) WriteTrip(w, requests[i]);
            DynamicBuffer<TripOutcome> outcomes = em.GetBuffer<TripOutcome>(singleton, true);
            o.Write(outcomes.Length);
            for (int i = 0; i < outcomes.Length; i++)
            {
                TripOutcome t = outcomes[i];
                o.Write(t.TripId);
                WriteHouseholdRef(w, t.Household);
                o.Write(t.HouseholdId);
                o.Write(t.PersonId);
                o.Write((byte)t.Purpose);
                o.Write((byte)t.Mode);
                o.Write(t.TravelSeconds);
                o.Write(t.Arrived);
                o.Write(t.Weight);
            }
        }

        public override void Read(SaveReader r)
        {
            EntityManager em = r.EntityManager;
            BinaryReader i = r.In;
            Entity singleton = PeopleWorld.Ensure(em);

            em.SetComponentData(singleton, ReadSettings(i));
            em.SetComponentData(singleton, new PeopleIds { NextHouseholdId = i.ReadUInt32() });

            em.SetComponentData(singleton, r.Version >= 3 ? r.ReadRaw<PopulationStats>() : ReadStatsV2(i));
            int bands = r.ReadRawCount<AgePyramidBand>(1024, "the age pyramid");
            var pyramid = new AgePyramidBand[bands];
            for (int n = 0; n < bands; n++) pyramid[n] = r.ReadRaw<AgePyramidBand>();
            int months = r.ReadRawCount<PopulationMonth>(what: "the population history");
            var history = new PopulationMonth[months];
            for (int n = 0; n < months; n++) history[n] = r.ReadRaw<PopulationMonth>();

            ReadMarkets(i);
            // Before version 6 there were no shelters; -1: services provide them and put them back themselves.
            int shelterBeds = r.Version >= 6 ? i.ReadInt32() : 0;
            if (shelterBeds >= 0) CityMarkets.Shelters = new StubShelters(shelterBeds);

            int count = i.ReadInt32();
            for (int n = 0; n < count; n++)
            {
                Entity e = r.ReadEntity();
                Household h = ReadHousehold(i, r.Version);
                // Before version 4 households only lived in stand-in flats.
                h.HomeBuilding = r.Version >= 4 ? r.ReadEntity() : Entity.Null;
                // Before version 5 nobody was on notice: homeless households were simply homeless.
                h.NoticeMonths = r.Version >= 5 ? i.ReadByte() : (byte)0;
                // Before version 6 nobody counted months homeless or had a shelter bed (issue #268).
                h.HomelessMonths = r.Version >= 6 ? i.ReadByte() : (byte)0;
                h.Sheltered = r.Version >= 6 && i.ReadBoolean();
                // Before version 8 no household had a deed (issue #275): Unknown, it owns when its building is owner-occupied.
                if (r.Version >= 8)
                {
                    h.Tenure = (Core.Zoning.HomeTenure)i.ReadByte();
                    h.HomePriceCents = i.ReadInt64();
                    h.MortgageCents = i.ReadInt64();
                    h.MortgagePaymentCents = i.ReadInt32();
                }
                int people = r.ReadCount(PersonMinBytes, 4096, "a household");
                var members = new Person[people];
                for (int p = 0; p < people; p++) members[p] = ReadPerson(i, r.Version);
                if (e == Entity.Null)
                {
                    continue;
                }

                if (r.Version < 3)
                {
                    OldSaveCars(ref h, members);
                }

                em.AddComponentData(e, h);
                DynamicBuffer<Person> buffer = em.AddBuffer<Person>(e);
                foreach (Person p in members) buffer.Add(p);
            }

            var exchange = new TripExchange
            {
                ExternalTraffic = i.ReadByte(),
                Cursor = i.ReadInt32(),
                SampleEvery = i.ReadInt32(),
                PlannedToday = i.ReadInt32(),
                RequestedToday = i.ReadInt32(),
                CompletedToday = i.ReadInt32(),
                TravelSecondsToday = i.ReadInt64(),
            };
            em.SetComponentData(singleton, exchange);

            var schedule = new TripRequest[r.ReadCount(TripMinBytes, what: "the trip schedule")];
            for (int n = 0; n < schedule.Length; n++) schedule[n] = ReadTrip(r);
            var requests = new TripRequest[r.ReadCount(TripMinBytes, what: "the trip requests")];
            for (int n = 0; n < requests.Length; n++) requests[n] = ReadTrip(r);
            var outcomes = new TripOutcome[r.ReadCount(OutcomeMinBytes, what: "the trip outcomes")];
            for (int n = 0; n < outcomes.Length; n++)
            {
                outcomes[n] = new TripOutcome
                {
                    TripId = i.ReadUInt64(),
                    Household = r.ReadEntity(),
                    HouseholdId = i.ReadUInt32(),
                    PersonId = i.ReadUInt64(),
                    Purpose = (TripPurpose)i.ReadByte(),
                    Mode = (TravelMode)i.ReadByte(),
                    TravelSeconds = i.ReadInt32(),
                    Arrived = i.ReadByte(),
                };

                // Version 1 had no weight: 0 counts at the day's sampling rate.
                if (r.Version >= 2) outcomes[n].Weight = i.ReadUInt16();
            }

            // Buffers last: no structural change may follow while they are held.
            DynamicBuffer<AgePyramidBand> pyramidBuffer = em.GetBuffer<AgePyramidBand>(singleton);
            pyramidBuffer.Clear();
            foreach (AgePyramidBand b in pyramid) pyramidBuffer.Add(b);
            DynamicBuffer<PopulationMonth> historyBuffer = em.GetBuffer<PopulationMonth>(singleton);
            historyBuffer.Clear();
            foreach (PopulationMonth m in history) historyBuffer.Add(m);
            DynamicBuffer<ScheduledTrip> scheduleBuffer = em.GetBuffer<ScheduledTrip>(singleton);
            scheduleBuffer.Clear();
            foreach (TripRequest t in schedule) scheduleBuffer.Add(new ScheduledTrip { Trip = t });
            DynamicBuffer<TripRequest> requestBuffer = em.GetBuffer<TripRequest>(singleton);
            requestBuffer.Clear();
            foreach (TripRequest t in requests) requestBuffer.Add(t);
            DynamicBuffer<TripOutcome> outcomeBuffer = em.GetBuffer<TripOutcome>(singleton);
            outcomeBuffer.Clear();
            foreach (TripOutcome t in outcomes) outcomeBuffer.Add(t);
        }

        /// <summary>A save from before people were saved: a city with nobody in it yet.</summary>
        public override void ReadMissing(SaveReader r)
        {
            EntityManager em = r.EntityManager;
            Entity singleton = PeopleWorld.Ensure(em);
            em.SetComponentData(singleton, PeopleSettings.Default);
            em.SetComponentData(singleton, new PeopleIds { NextHouseholdId = 1 });
            em.SetComponentData(singleton, default(PopulationStats));
            em.SetComponentData(singleton, new TripExchange { SampleEvery = 1 });
            em.GetBuffer<ScheduledTrip>(singleton).Clear();
            em.GetBuffer<TripRequest>(singleton).Clear();
            em.GetBuffer<TripOutcome>(singleton).Clear();
            em.GetBuffer<PopulationMonth>(singleton).Clear();
            DynamicBuffer<AgePyramidBand> pyramid = em.GetBuffer<AgePyramidBand>(singleton);
            pyramid.Clear();
            for (int n = 0; n < AgePyramidBand.Count; n++) pyramid.Add(default);

            // A fresh stand-in; the zoned market is put back around it and recounted on the next tick.
            if (CityMarkets.Housing is StubHousingMarket || CityMarkets.Housing is ZonedHousingMarket) CityMarkets.Housing = new StubHousingMarket();
            if (CityMarkets.Jobs is StubJobMarket) CityMarkets.Jobs = new StubJobMarket();
        }

        // ---------------- Markets and the economy ----------------

        static void WriteMarkets(BinaryWriter o)
        {
            // The stand-in flats, alone or as the zoned market's fallback; who lives in zoned homes is saved with the households.
            if (CityMarkets.StubHousing is StubHousingMarket homes)
            {
                o.Write(Stub);
                o.Write(homes.Count);
                for (int id = 0; id < homes.Count; id++) o.Write(homes.OccupantOf(id));
            }
            else
            {
                o.Write(NotStub);
            }

            if (CityMarkets.Jobs is StubJobMarket jobs)
            {
                o.Write(Stub);
                o.Write(jobs.Count);
                for (int id = 0; id < jobs.Count; id++) o.Write(jobs.IsOpen(id));
            }
            else if (CityMarkets.Jobs is EconomyJobs economy)
            {
                // The firms save the jobs; what waits here is who left one since the economy last asked.
                o.Write(Firms);
                var leavers = new List<(long personId, int firmId)>();
                economy.PeekLeavers(leavers);
                o.Write(leavers.Count);
                foreach ((long personId, int firmId) in leavers)
                {
                    o.Write(personId);
                    o.Write(firmId);
                }
            }
            else
            {
                o.Write(NotStub);
            }
        }

        static void ReadMarkets(BinaryReader i)
        {
            if (i.ReadByte() == Stub)
            {
                var homes = new StubHousingMarket();
                int count = i.ReadInt32();
                homes.AddHomes(count);
                for (int id = 0; id < count; id++) homes.Occupy(id, i.ReadUInt32());
                CityMarkets.Housing = homes;
            }
            else
            {
                // Never keep a market counted before the load; the zoned one is put back and recounted on the next tick.
                CityMarkets.Housing = new StubHousingMarket();
            }

            byte jobsKind = i.ReadByte();
            if (jobsKind == Stub)
            {
                var jobs = new StubJobMarket();
                int count = i.ReadInt32();
                jobs.AddJobs(count);
                for (int id = 0; id < count; id++)
                {
                    if (!i.ReadBoolean()) jobs.Fill(id);
                }

                CityMarkets.Jobs = jobs;
            }
            else if (jobsKind == Firms)
            {
                // Holds the leavers until the first tick connects the economy (PeopleEconomy.Connect takes them over).
                var economy = new EconomyJobs();
                int count = i.ReadInt32();
                for (int n = 0; n < count; n++)
                {
                    long personId = i.ReadInt64();
                    economy.Release(i.ReadInt32(), (ulong)personId);
                }

                CityMarkets.Jobs = economy;
            }
        }

        // ---------------- Records ----------------

        static void WriteSettings(BinaryWriter o, in PeopleSettings s)
        {
            o.Write(s.FertilityPercent);
            o.Write(s.MortalityPercent);
            o.Write(s.RetirementAge);
            o.Write(s.OutsideUnemploymentPermille);
            o.Write(s.OutsideQualityOfLife);
            o.Write(s.ReligiousPercent);
            o.Write(s.UnemploymentBenefitCents);
            o.Write(s.LivingCostAdultCents);
            o.Write(s.LivingCostChildCents);
        }

        static PeopleSettings ReadSettings(BinaryReader i) => new PeopleSettings
        {
            FertilityPercent = i.ReadInt32(),
            MortalityPercent = i.ReadInt32(),
            RetirementAge = i.ReadInt32(),
            OutsideUnemploymentPermille = i.ReadInt32(),
            OutsideQualityOfLife = i.ReadInt32(),
            ReligiousPercent = i.ReadInt32(),
            UnemploymentBenefitCents = i.ReadInt32(),
            LivingCostAdultCents = i.ReadInt32(),
            LivingCostChildCents = i.ReadInt32(),
        };

        static void WriteHousehold(BinaryWriter o, in Household h)
        {
            o.Write(h.Id);
            o.Write(h.HomeId);
            WriteFloat3(o, h.HomePosition);
            o.Write((byte)h.Kind);
            o.Write(h.MovedInDay);
            o.Write(h.NextMemberSerial);
            o.Write(h.MonthlyIncomeCents);
            o.Write(h.IncomeThisMonthCents);
            o.Write(h.MonthlyRentCents);
            o.Write(h.CashCents);
            o.Write(h.Satisfaction);
            o.Write(h.CommuteMinutes);
            WritePlace(o, h.Shops);
            WritePlace(o, h.Leisure);
            o.Write(h.Cars);
            o.Write(h.ElectricCars);
        }

        static Household ReadHousehold(BinaryReader i, int version)
        {
            Household h = ReadHouseholdFields(i);
            // Version 2 had one byte, whether the household had a car (see OldSaveCars); 3 has the cars and the electric ones.
            h.Cars = i.ReadByte();
            h.ElectricCars = version >= 3 ? i.ReadByte() : (byte)0;
            return h;
        }

        /// <summary>
        /// Cars of a household from a version 2 save, which only knew whether
        /// it had one: none stays none; otherwise the cars it wants by its
        /// income, people and home (at least one), electric at the fleet's share
        /// in the year it was saved. Deterministic from the household's seed.
        /// </summary>
        static void OldSaveCars(ref Household h, Person[] members)
        {
            if (h.Cars == 0)
            {
                return;
            }

            int today = h.MovedInDay;
            foreach (Person p in members)
            {
                today = System.Math.Max(today, p.BirthDay);
            }

            using var array = new Unity.Collections.NativeArray<Person>(members, Unity.Collections.Allocator.Temp);
            int target = System.Math.Max(1, HouseholdOps.CarTarget(h, array, today));
            OpenSkylines.Core.Calendar.GameCalendar.CivilFromDays(today, out int year, out _, out _);
            HouseholdOps.SetCars(ref h, CarOwnership.Arriving(target, year, CarOwnership.HouseholdSeed(h.Id)));
        }

        /// <summary>The statistics as version 2 wrote them: without the car counts at the end.</summary>
        static unsafe PopulationStats ReadStatsV2(BinaryReader i)
        {
            PopulationStats s = default;
            var bytes = new System.Span<byte>(&s, sizeof(PopulationStats) - PopulationStats.CarFieldsBytes);
            if (i.Read(bytes) != bytes.Length)
            {
                throw new EndOfStreamException();
            }

            return s;
        }

        static Household ReadHouseholdFields(BinaryReader i) => new Household
        {
            Id = i.ReadUInt32(),
            HomeId = i.ReadInt32(),
            HomePosition = ReadFloat3(i),
            Kind = (HouseholdKind)i.ReadByte(),
            MovedInDay = i.ReadInt32(),
            NextMemberSerial = i.ReadUInt16(),
            MonthlyIncomeCents = i.ReadInt32(),
            IncomeThisMonthCents = i.ReadInt32(),
            MonthlyRentCents = i.ReadInt32(),
            CashCents = i.ReadInt64(),
            Satisfaction = i.ReadByte(),
            CommuteMinutes = i.ReadUInt16(),
            Shops = ReadPlace(i),
            Leisure = ReadPlace(i),
        };

        static void WritePerson(BinaryWriter o, in Person p)
        {
            o.Write(p.Id);
            o.Write(p.BirthDay);
            o.Write((byte)p.Sex);
            o.Write((byte)p.Role);
            o.Write((byte)p.Education);
            o.Write((byte)p.Skill);
            o.Write((byte)p.Activity);
            o.Write(p.Health);
            o.Write(p.Religious);
            o.Write(p.JobId);
            o.Write(p.MonthlyWageCents);
            WritePlace(o, p.Work);
            WritePlace(o, p.School);
            o.Write(p.ShiftStartMinute);
            o.Write(p.DaysWorked);
            o.Write(p.MonthsSeeking);
            o.Write(p.SchoolMonths);
            o.Write(p.SchoolQuality);
        }

        static Person ReadPerson(BinaryReader i, int version)
        {
            Person p = ReadPersonV6(i);
            // Before version 7 nobody had counted their school places (issue #292): the stand-in's quality.
            if (version >= 7)
            {
                p.SchoolMonths = i.ReadByte();
                p.SchoolQuality = i.ReadUInt16();
            }

            return p;
        }

        static Person ReadPersonV6(BinaryReader i) => new Person
        {
            Id = i.ReadUInt64(),
            BirthDay = i.ReadInt32(),
            Sex = (Sex)i.ReadByte(),
            Role = (HouseholdRole)i.ReadByte(),
            Education = (Education)i.ReadByte(),
            Skill = (SkillLevel)i.ReadByte(),
            Activity = (Activity)i.ReadByte(),
            Health = i.ReadByte(),
            Religious = i.ReadByte(),
            JobId = i.ReadInt32(),
            MonthlyWageCents = i.ReadInt32(),
            Work = ReadPlace(i),
            School = ReadPlace(i),
            ShiftStartMinute = i.ReadInt16(),
            DaysWorked = i.ReadInt32(),
            MonthsSeeking = i.ReadByte(),
        };

        static void WriteTrip(SaveWriter w, in TripRequest t)
        {
            BinaryWriter o = w.Out;
            o.Write(t.TripId);
            WriteHouseholdRef(w, t.Household);
            o.Write(t.HouseholdId);
            o.Write(t.PersonId);
            o.Write(t.DepartCalendarMs);
            WritePlace(o, t.From);
            WritePlace(o, t.To);
            o.Write((byte)t.Purpose);
            o.Write(t.CarAvailable);
            o.Write((byte)t.Mode);
            o.Write(t.Weight);
        }

        static TripRequest ReadTrip(SaveReader r)
        {
            BinaryReader i = r.In;
            return new TripRequest
            {
                TripId = i.ReadUInt64(),
                Household = r.ReadEntity(),
                HouseholdId = i.ReadUInt32(),
                PersonId = i.ReadUInt64(),
                DepartCalendarMs = i.ReadInt64(),
                From = ReadPlace(i),
                To = ReadPlace(i),
                Purpose = (TripPurpose)i.ReadByte(),
                CarAvailable = i.ReadByte(),
                Mode = (TravelMode)i.ReadByte(),
                Weight = i.ReadUInt16(),
            };
        }

        /// <summary>
        /// A trip's household, or 0 when it has left the city since the trip
        /// was planned: such trips are dropped when due, and are after a load too
        /// (without the warning <see cref="SaveWriter.WriteEntity"/> would give).
        /// </summary>
        static void WriteHouseholdRef(SaveWriter w, Entity household) =>
            w.Out.Write(PersistentIds.Of(w.EntityManager, household));

        static void WritePlace(BinaryWriter o, in PlaceRef p)
        {
            o.Write((byte)p.Kind);
            o.Write(p.Id);
            WriteFloat3(o, p.Position);
        }

        static PlaceRef ReadPlace(BinaryReader i) => new PlaceRef((PlaceKind)i.ReadByte(), i.ReadInt32(), ReadFloat3(i));

        static void WriteFloat3(BinaryWriter o, Unity.Mathematics.float3 v)
        {
            o.Write(v.x);
            o.Write(v.y);
            o.Write(v.z);
        }

        static Unity.Mathematics.float3 ReadFloat3(BinaryReader i) => new Unity.Mathematics.float3(i.ReadSingle(), i.ReadSingle(), i.ReadSingle());
    }
}
