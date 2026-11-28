using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Politics;

namespace OpenSkylines.Tests
{
    /// <summary>Politics on the real population (issue #314): households turned into voters, and old saves' stand-in opinions.</summary>
    public class HouseholdVotersTests
    {
        static readonly long Start = GameCalendar.ToMilliseconds(2026, 1, 1);

        static VoterMember Adult(int age, int education = 2, bool religious = false, bool seeking = false, long wage = 0) =>
            new VoterMember { AgeYears = age, Education = education, Religious = religious, JobSeeking = seeking, MonthlyWageCents = wage };

        static VoterMember Child(int age) => new VoterMember { AgeYears = age, Education = 0 };

        static HouseholdLife Life(int id = 1) => new HouseholdLife
        {
            Id = id,
            Home = new MapPoint(100 * id, 50),
            MonthlyIncomeCents = 250_000,
            HousingCostCents = 75_000,
            CommuteMinutes = 25,
            QualityOfLife = 50,
        };

        [Test]
        public void OnlyResidentsOfVotingAgeAreElectors()
        {
            var members = new List<VoterMember> { Adult(44, education: 3, religious: true), Adult(41, education: 1), Child(17), Child(9) };
            VoterHousehold v = HouseholdVoters.Make(Life(), members);

            Assert.That(v.Electors, Is.EqualTo(2), "the two parents; the 17-year-old does not vote yet");
            Assert.That(v.AgeYears, Is.EqualTo(44), "the oldest adult");
            Assert.That(v.Education, Is.EqualTo(3), "the best educated adult");
            Assert.That(v.Religious, Is.True, "half the adults are religious");
            Assert.That(v.Id, Is.EqualTo(1));
            Assert.That(v.Home, Is.EqualTo(new MapPoint(100, 50)));
            Assert.That(v.CommuteMinutes, Is.EqualTo(25));
            Assert.That(v.MonthlyIncomeCents, Is.EqualTo(250_000));

            members.Add(Adult(19, religious: false));
            Assert.That(HouseholdVoters.Make(Life(), members).Religious, Is.False, "one religious adult of three");
            Assert.That(HouseholdVoters.Make(Life(), members).Electors, Is.EqualTo(3));
        }

        [Test]
        public void JobSeekersAreTheUnemployed()
        {
            var members = new List<VoterMember> { Adult(30, seeking: true), Adult(28, wage: 150_000), Adult(60, seeking: true) };
            VoterHousehold v = HouseholdVoters.Make(Life(), members);
            Assert.That(v.Unemployed, Is.EqualTo(2));
            Assert.That(Electorate.Target(Topic.Jobs, v), Is.LessThan(Electorate.Target(Topic.Jobs, HouseholdVoters.Make(Life(), new[] { Adult(30, wage: 150_000) }))),
                "two of three out of work are less happy about jobs");
        }

        [Test]
        public void ThePlaceShapesWhatTheyThink()
        {
            var members = new[] { Adult(35) };
            HouseholdLife clean = Life();
            HouseholdLife dirty = Life();
            dirty.AirPenalty = HouseholdVoters.AirPenaltyMax;
            dirty.NoisePenalty = HouseholdVoters.NoisePenaltyMax;
            dirty.CrimePenalty = HouseholdVoters.CrimePenaltyMax;
            dirty.QualityOfLife = 20;

            VoterHousehold a = HouseholdVoters.Make(clean, members), b = HouseholdVoters.Make(dirty, members);
            Assert.That(a.PollutionBp, Is.EqualTo(HouseholdVoters.PollutionFloorBp));
            Assert.That(a.NoiseBp, Is.EqualTo(HouseholdVoters.NoiseFloorBp));
            Assert.That(a.CrimeBp, Is.EqualTo(HouseholdVoters.CrimeFloorBp));
            Assert.That(a.ServiceAccessBp, Is.EqualTo(5_000), "an ordinary town's services");
            Assert.That(b.PollutionBp, Is.EqualTo(10_000));
            Assert.That(b.NoiseBp, Is.EqualTo(10_000));
            Assert.That(b.CrimeBp, Is.EqualTo(10_000));
            Assert.That(b.ServiceAccessBp, Is.EqualTo(2_000));
            foreach (Topic t in new[] { Topic.Pollution, Topic.Noise, Topic.Safety, Topic.Services })
            {
                Assert.That(Electorate.Target(t, b), Is.LessThan(Electorate.Target(t, a)), t.ToString());
            }

            dirty.WaterPenalty = 10;
            dirty.AirPenalty = 0;
            Assert.That(HouseholdVoters.Make(dirty, members).PollutionBp, Is.GreaterThan(a.PollutionBp), "sewage and polluted water count as pollution");
        }

        [Test]
        public void HousingCostsAgainstIncome()
        {
            Assert.That(HouseholdVoters.HousingShareBp(75_000, 250_000), Is.EqualTo(3_000));
            Assert.That(HouseholdVoters.HousingShareBp(0, 250_000), Is.EqualTo(0), "a home paid off");
            Assert.That(HouseholdVoters.HousingShareBp(50_000, 0), Is.EqualTo(10_000), "rent and no income");
            Assert.That(HouseholdVoters.HousingShareBp(900_000, 250_000), Is.EqualTo(10_000), "never more than all of it");

            HouseholdLife life = Life();
            life.OwnsHome = true;
            VoterHousehold housed = HouseholdVoters.Make(life, new[] { Adult(50) });
            Assert.That(housed.OwnsHome, Is.True);
            Assert.That(housed.HousingCostShareBp, Is.EqualTo(3_000));

            life.Homeless = true;
            VoterHousehold homeless = HouseholdVoters.Make(life, new[] { Adult(50) });
            Assert.That(homeless.OwnsHome, Is.False);
            Assert.That(homeless.HousingCostShareBp, Is.EqualTo(HouseholdVoters.HomelessHousingShareBp));
            Assert.That(homeless.Electors, Is.EqualTo(1), "the homeless still vote");
            Assert.That(Electorate.Target(Topic.Housing, homeless), Is.LessThan(Electorate.Target(Topic.Housing, housed)));
        }

        [Test]
        public void LocalTaxesAreTheFeesAndTheMunicipalShareOfIncomeTax()
        {
            var rules = new FixedFiscalRules();
            var budget = new MunicipalBudget(rules, Start);
            var bill = new LocalTaxBill(budget);
            Assert.That(bill.FeesCents, Is.EqualTo(8_00), "the waste fee");

            // The fixed rules' local income tax is 3 %, all of it the municipality's.
            var members = new[] { Adult(40, wage: 200_000), Adult(38, wage: 100_000), Child(5) };
            Assert.That(bill.For(members), Is.EqualTo(8_00 + 6_000 + 3_000));
            Assert.That(bill.For(new[] { Adult(70) }), Is.EqualTo(8_00), "a pensioner pays the fees only");

            // A tax the state keeps is not local.
            TaxRate income = rules.TaxList.Single(t => t.Id == "income");
            income.MunicipalShareBp = 0;
            rules.TaxList[rules.TaxList.FindIndex(t => t.Id == "income")] = income;
            Assert.That(new LocalTaxBill(new MunicipalBudget(rules, Start)).For(members), Is.EqualTo(8_00));

            Assert.That(new LocalTaxBill(null).For(members), Is.EqualTo(0), "no economy, no local taxes");
        }

        /// <summary>A people model in miniature: households of two adults and a child, the adults' ages varied.</summary>
        sealed class Households : IVoterDirectory
        {
            public int Count = 200;

            public void GetVoters(List<VoterHousehold> into)
            {
                into.Clear();
                for (int id = 1; id <= Count; id++)
                {
                    HouseholdLife life = Life(id);
                    life.Home = new MapPoint(id * 13 % 2000, id * 29 % 2000);
                    life.NoisePenalty = id % 20;
                    into.Add(HouseholdVoters.Make(life, new[] { Adult(25 + id % 50, education: id % 4), Adult(23 + id % 47), Child(id % 18) }));
                }
            }
        }

        [Test]
        public void PoliticsCountsTheHouseholdsElectors()
        {
            var voters = new Households();
            var w = new PoliticsWorld(new SimpleRules(), new PoliticsServices { Voters = voters }, 5, Start);
            w.StepDay(Start);
            Assert.That(w.Electorate.Voters.Count, Is.EqualTo(200));
            Assert.That(w.Electorate.Electors, Is.EqualTo(400), "two adults a household; the children do not vote");
            Assert.That(w.Electorate.TryGet(1, out _), Is.True);

            voters.Count = 150;
            w.StepDay(Start + GameCalendar.MsPerDay);
            Assert.That(w.Electorate.Electors, Is.EqualTo(300), "households that left take their votes with them");
            Assert.That(w.Electorate.TryGet(170, out _), Is.False);
        }

        [Test]
        public void AnOlderSaveDropsTheStandInsOpinions()
        {
            var w = new PoliticsWorld(new SimpleRules(), new PoliticsServices { Voters = new StubVoters { Count = () => 120, Seed = 4 } }, 5, Start);
            w.StepDay(Start);
            Assert.That(w.Electorate.TryGet(7, out _), Is.True, "the stand-in's household 7 has an opinion");

            byte[] bytes;
            using (var stream = new MemoryStream())
            {
                using (var o = new BinaryWriter(stream)) w.Write(o);
                bytes = stream.ToArray();
            }

            // The current layout keeps every opinion.
            var services = new PoliticsServices { Voters = new Households() };
            using (var i = new BinaryReader(new MemoryStream(bytes)))
            {
                PoliticsWorld same = PoliticsWorld.Read(i, new SimpleRules(), services);
                Assert.That(same.Electorate.TryGet(7, out _), Is.True);
                Assert.That(i.BaseStream.Position, Is.EqualTo(bytes.Length), "read to the end");
            }

            // Version 3 bytes are these up to the outages (what follows came later): their opinions were the stand-in's.
            using (var i = new BinaryReader(new MemoryStream(bytes)))
            {
                PoliticsWorld old = PoliticsWorld.Read(i, new SimpleRules(), services, 3);
                Assert.That(old.Electorate.TryGet(7, out _), Is.False, "household 7 of the stand-in is not the real household 7");
                Assert.That(old.Electorate.Opinions.Count, Is.EqualTo(0));

                // The real households form theirs at the next day.
                old.StepDay(Start + GameCalendar.MsPerDay);
                Assert.That(old.Electorate.TryGet(7, out _), Is.True);
                Assert.That(old.Electorate.Electors, Is.EqualTo(400));
            }
        }
    }
}
