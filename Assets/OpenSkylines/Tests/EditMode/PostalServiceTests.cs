using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Services;

namespace OpenSkylines.Tests
{
    /// <summary>The post, pure part (issue #296, docs/design/SERVICES.md "Post"): mail, rounds, reliability and the ledger.</summary>
    public class PostalServiceTests
    {
        static ServicePoint Office(int id, float x, float z) => new ServicePoint { Id = id, X = x, Z = z, StaffingBp = 10_000, Open = true };

        static MailStop Stop(float x, float z, int items, int office) =>
            new MailStop { Key = ServiceSite.KeyOf(x, z), X = x, Z = z, Items = items, Office = office };

        [Test]
        public void MailComesFromHouseholdsAndFirms()
        {
            Assert.That(PostalRules.HouseholdItems(4), Is.EqualTo(4 * PostalRules.ItemsPerHouseholdMonth));
            Assert.That(PostalRules.FirmItems(0), Is.EqualTo(PostalRules.ItemsPerFirmMonth), "even a firm with nobody gets its bills");
            Assert.That(PostalRules.FirmItems(10), Is.EqualTo(10 * PostalRules.ItemsPerWorkerMonth));
        }

        [Test]
        public void SortingShareIsCapacityOverMailAtMostAll()
        {
            Assert.That(PostalRules.SortedShareBp(0, 1000), Is.Zero);
            Assert.That(PostalRules.SortedShareBp(500, 1000), Is.EqualTo(5000));
            Assert.That(PostalRules.SortedShareBp(5000, 1000), Is.EqualTo(10_000));
        }

        [Test]
        public void ReliabilityCountsDeliveredMailAndRegionalSortingAtSixtyPercent()
        {
            Assert.That(PostalRules.ReliabilityBp(0, 0, 0), Is.EqualTo(10_000), "nothing due: nothing late");
            Assert.That(PostalRules.ReliabilityBp(1000, 1000, 10_000), Is.EqualTo(10_000));
            Assert.That(PostalRules.ReliabilityBp(1000, 500, 10_000), Is.EqualTo(5000));
            Assert.That(PostalRules.ReliabilityBp(1000, 1000, 0), Is.EqualTo(PostalRules.RegionalOnTimePercent * 100), "no sorting centre");
            Assert.That(PostalRules.ReliabilityBp(1000, 1000, 5000), Is.EqualTo(8000));
        }

        [Test]
        public void QualityBonusIsAShareOfThePostScoreTimesReliability()
        {
            Assert.That(PostalRules.QualityBonus(100, 10_000), Is.EqualTo(PostalRules.QualityWeightPercent));
            Assert.That(PostalRules.QualityBonus(100, 0), Is.Zero);
            Assert.That(PostalRules.QualityBonus(0, 10_000), Is.Zero);
            Assert.That(PostalRules.QualityBonus(80, 5000), Is.EqualTo(2));
        }

        [Test]
        public void RoundsSweepEachOfficesStopsAndRespectTheLimits()
        {
            var stops = new List<MailStop>();
            // 100 buildings round office 1, 3 round office 2, 2 with no office.
            for (int i = 0; i < 100; i++)
            {
                stops.Add(Stop(1000 + (i % 10) * 30 - 135, 1000 + (i / 10) * 30 - 135, 300, 1));
            }

            stops.Add(Stop(-500, -500, 3000, 2));
            stops.Add(Stop(-520, -500, 3000, 2));
            stops.Add(Stop(-540, -500, 3000, 2));
            stops.Add(Stop(0, 0, 500, 0));
            stops.Add(Stop(10, 0, 500, 0));
            int next = 1;
            List<PostRound> rounds = PostalRules.Plan(stops, new[] { Office(1, 1000, 1000), Office(2, -500, -490) }, 30, ref next);

            int stopsOf1 = 0;
            long itemsOf1 = 0;
            foreach (PostRound r in rounds)
            {
                Assert.That(r.Stops, Is.LessThanOrEqualTo(PostalRules.MaxStopsPerRound));
                Assert.That(r.DailyItems, Is.LessThanOrEqualTo(PostalRules.MaxDailyItemsPerRound));
                Assert.That(r.ServiceSeconds, Is.EqualTo(PostalRules.BaseRoundSeconds + r.Stops * PostalRules.SecondsPerStop));
                Assert.That(new[] { 1, 2 }, Has.Member(r.Office), "stops with no office are not delivered by the city");
                if (r.Office == 1)
                {
                    stopsOf1 += r.Stops;
                    itemsOf1 += r.MonthlyItems;
                }
            }

            Assert.That(stopsOf1, Is.EqualTo(100));
            Assert.That(itemsOf1, Is.EqualTo(30_000));
            // 10 items a day a stop, 600 a round: 60 stops by items, but 40 by stops: 3 rounds.
            Assert.That(rounds.FindAll(r => r.Office == 1).Count, Is.EqualTo(3));
            // Office 2: 100 items a day per stop, three stops: one round.
            Assert.That(rounds.FindAll(r => r.Office == 2).Count, Is.EqualTo(1));
            Assert.That(next, Is.EqualTo(rounds.Count + 1), "round ids are handed out in order");
            Assert.That(rounds[0].Id, Is.EqualTo(1));

            // The same mail plans the same rounds, whatever order it came in.
            stops.Reverse();
            int again = 1;
            List<PostRound> twice = PostalRules.Plan(stops, new[] { Office(2, -500, -490), Office(1, 1000, 1000) }, 30, ref again);
            Assert.That(twice.Count, Is.EqualTo(rounds.Count));
            for (int i = 0; i < rounds.Count; i++)
            {
                Assert.That((twice[i].Office, twice[i].X, twice[i].Z, twice[i].Stops, twice[i].MonthlyItems),
                    Is.EqualTo((rounds[i].Office, rounds[i].X, rounds[i].Z, rounds[i].Stops, rounds[i].MonthlyItems)));
            }
        }

        [Test]
        public void RoundsParkAtOneOfTheirStops()
        {
            int next = 1;
            List<PostRound> rounds = PostalRules.Plan(new[] { Stop(0, 0, 30, 1), Stop(100, 0, 30, 1), Stop(48, 0, 30, 1) }, new[] { Office(1, 50, 200) }, 30, ref next);
            Assert.That(rounds.Count, Is.EqualTo(1));
            Assert.That((rounds[0].X, rounds[0].Z), Is.EqualTo((48f, 0f)), "the stop nearest the round's middle");
            Assert.That(rounds[0].DailyItems, Is.EqualTo(3));
        }

        [Test]
        public void TheLedgerCountsDailyRoundsAndWorksOutReliabilityAtMonthEnd()
        {
            var ledger = new PostalLedger();
            var rounds = new List<PostRound>
            {
                new PostRound { Id = 1, Office = 7, DailyItems = 100, MonthlyItems = 3000, Stops = 10 },
                new PostRound { Id = 2, Office = 7, DailyItems = 100, MonthlyItems = 3000, Stops = 10 },
            };
            Assert.That(ledger.StartMonth(rounds, 6000, 0, 10_000), Is.Empty);

            List<PostRound> day1 = ledger.ReleaseDay();
            Assert.That(day1.Count, Is.EqualTo(2));
            ledger.Released(1, 501);
            ledger.Released(2, 502);
            Assert.That(ledger.Delivered(501), Is.True);
            Assert.That(ledger.Delivered(501), Is.False, "once");

            // Day 2: round 2's van is still out, so it is not sent again.
            List<PostRound> day2 = ledger.ReleaseDay();
            Assert.That(day2.Count, Is.EqualTo(1));
            Assert.That(day2[0].Id, Is.EqualTo(1));
            ledger.Released(1, 503);
            ledger.Failed(503);
            Assert.That(ledger.RoundsMissed, Is.EqualTo(2));
            Assert.That(ledger.DueThisMonth(7), Is.EqualTo(400));
            Assert.That(ledger.DeliveredThisMonth(7), Is.EqualTo(100));
            Assert.That(ledger.ReliabilityBp(7), Is.EqualTo(10_000), "no month behind it yet");

            List<long> late = ledger.StartMonth(new List<PostRound>(), 0, 0, 0);
            Assert.That(late, Is.EqualTo(new long[] { 502 }), "the round still out is late");
            Assert.That(ledger.ReliabilityBp(7), Is.EqualTo(2500));
            Assert.That(ledger.Delivered(502), Is.False, "last month's call no longer counts");
        }

        [Test]
        public void TheLedgerSavesAndLoads()
        {
            var ledger = new PostalLedger { NextRoundId = 3 };
            ledger.StartMonth(new List<PostRound>
            {
                new PostRound { Id = 1, Office = 7, X = 10.5f, Z = -3f, DailyItems = 100, MonthlyItems = 3000, Stops = 10, ServiceSeconds = 270 },
                new PostRound { Id = 2, Office = 8, X = 1f, Z = 2f, DailyItems = 50, MonthlyItems = 1500, Stops = 4, ServiceSeconds = 180 },
            }, 4500, 200, 7000);
            ledger.ReleaseDay();
            ledger.Released(1, 11);
            ledger.Released(2, 12);
            ledger.Delivered(11);

            var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, true)) ledger.Write(w);
            ms.Position = 0;
            PostalLedger back;
            using (var r = new BinaryReader(ms)) back = PostalLedger.Read(r);

            Assert.That(back.NextRoundId, Is.EqualTo(3));
            Assert.That(back.RoundCount, Is.EqualTo(2));
            Assert.That(back.MailThisMonth, Is.EqualTo(4500));
            Assert.That(back.UnservedThisMonth, Is.EqualTo(200));
            Assert.That(back.SortedShareBp, Is.EqualTo(7000));
            Assert.That(back.OpenJobs, Is.EqualTo(new long[] { 12 }));
            Assert.That(back.DueThisMonth(7), Is.EqualTo(100));
            Assert.That(back.DeliveredThisMonth(7), Is.EqualTo(100));
            Assert.That(back.TotalDelivered, Is.EqualTo(100));

            var again = new MemoryStream();
            using (var w = new BinaryWriter(again, System.Text.Encoding.UTF8, true)) back.Write(w);
            Assert.That(again.ToArray(), Is.EqualTo(ms.ToArray()), "the same bytes again");
            Assert.That(back.Delivered(12), Is.True, "the van out when saved still delivers");
        }

        /// <summary>Rounds through the generic dispatcher (#281): a post office's vans do them and the ledger hears it.</summary>
        [Test]
        public void VansDoTheRoundsThroughTheDispatcher()
        {
            var registry = new ServiceRegistry();
            registry.Register(new ServiceCategory(PostalRules.Category, "Post"));
            registry.Register(new ServiceType
            {
                Id = "post.office", CategoryId = PostalRules.Category, Demand = ServiceDemand.Households, Capacity = 5000, RangeMetres = 2000,
                Vehicles = new ServiceVehicles { Count = 1, Kind = "van", LengthMetres = 5.9f, SpeedKmh = 90f, ServiceSeconds = 600 },
            });
            registry.Register(new ServiceType { Id = "post.sorting", CategoryId = PostalRules.Category, Demand = ServiceDemand.Mail, Capacity = 100_000, RangeMetres = 5000 });
            Assert.That(new ServiceSite { Households = 3, Residents = 7 }.DemandFor(ServiceDemand.Mail), Is.Zero, "a sorting centre serves no home");

            var d = new ServiceDispatcher();
            var ledger = new PostalLedger();
            d.Handle(PostalRules.RoundKind, new Hear(ledger));
            ServicePoint office = Office(1, 0, 0);
            office.TypeKey = registry.Find("post.office").Key;
            d.SetBuildings(new[] { office }, registry);

            int next = 1;
            List<PostRound> rounds = PostalRules.Plan(new[] { Stop(200, 0, 300, 1), Stop(-200, 0, 300, 1) }, new[] { office }, 30, ref next);
            ledger.StartMonth(rounds, 600, 0, 10_000);
            ulong day = 3600 * SimConstants.TicksPerSecond;
            foreach (PostRound r in ledger.ReleaseDay())
            {
                ledger.Released(r.Id, d.Call(new ServiceCall
                {
                    Category = PostalRules.Category, Kind = PostalRules.RoundKind, X = r.X, Z = r.Z,
                    ServiceSeconds = r.ServiceSeconds, Target = r.Id, Amount = r.DailyItems, ExpiresAfterTicks = day,
                }, 0));
            }

            for (ulong t = 0; t <= day; t++) d.Update(t, null);
            Assert.That(ledger.DeliveredThisMonth(1), Is.EqualTo(ledger.DueThisMonth(1)), "one van, done well within the day");
            Assert.That(ledger.OpenJobs, Is.Empty);
            Assert.That(d.Stats.Completed, Is.EqualTo(rounds.Count));
        }

        sealed class Hear : ServiceJobHandler
        {
            readonly PostalLedger m_Ledger;
            public Hear(PostalLedger ledger) => m_Ledger = ledger;
            public override void Completed(ServiceDispatcher d, ServiceJob job, ulong tick) => m_Ledger.Delivered(job.Id);
            public override void Failed(ServiceDispatcher d, ServiceJob job, ServiceJobEnd why, ulong tick) => m_Ledger.Failed(job.Id);
        }
    }
}
