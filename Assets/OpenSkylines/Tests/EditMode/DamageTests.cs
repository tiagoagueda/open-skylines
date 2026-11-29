using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Economy;

namespace OpenSkylines.Tests
{
    /// <summary>The shared damage model (issue #360): damage states, rebuilding over time and who pays, recovery funds by ruleset, saving.</summary>
    public class DamageTests
    {
        sealed class Purse : IDamagePurse
        {
            public bool CanPay = true;
            public long City, Owners, Refunds, Aid;
            public int Refusals;

            public bool TryPay(DamageRecord record, long cents)
            {
                if (!CanPay)
                {
                    Refusals++;
                    return false;
                }

                City += cents;
                return true;
            }

            public void OwnersPay(DamageRecord record, long cents) => Owners += cents;
            public void Refund(RecoveryRule rule, long cents) => Refunds += cents;
            public void AidOwners(RecoveryRule rule, long cents) => Aid += cents;
        }

        static DamageHit Road(ulong id, int severity, int disaster = 1, DisasterHazard cause = DisasterHazard.Shaking) => new DamageHit
        {
            Target = DamageTarget.Road, Id = id, SeverityPermille = severity, Cause = cause, DisasterId = disaster, Size = 100f, CityPays = true,
        };

        static DamageHit House(ulong id, int severity, int disaster = 1) => new DamageHit
        {
            Target = DamageTarget.Building, Id = id, SeverityPermille = severity, Cause = DisasterHazard.Wind, DisasterId = disaster, Size = 200f,
        };

        /// <summary>Steps day by day until nothing is left to repair or the limit, returning the last day stepped.</summary>
        static long RunOut(CityDamage city, IDamagePurse purse, long from, int maxDays = 2_000)
        {
            long day = from;
            for (; day < from + maxDays; day++)
            {
                city.Step(day, purse);
                if (city.Count == 0) break;
            }

            return day;
        }

        [Test]
        public void SeverityGivesTheState()
        {
            Assert.That(DamageRules.StateOf(0), Is.EqualTo(DamageState.Intact));
            Assert.That(DamageRules.StateOf(49), Is.EqualTo(DamageState.Intact));
            Assert.That(DamageRules.StateOf(50), Is.EqualTo(DamageState.Damaged));
            Assert.That(DamageRules.StateOf(399), Is.EqualTo(DamageState.Damaged));
            Assert.That(DamageRules.StateOf(400), Is.EqualTo(DamageState.Unusable));
            Assert.That(DamageRules.StateOf(900), Is.EqualTo(DamageState.Destroyed));
            Assert.That(DamageRules.Combine(500, 500), Is.EqualTo(750));
            Assert.That(DamageRules.Combine(0, 300), Is.EqualTo(300));
            Assert.That(DamageRules.Combine(1000, 300), Is.EqualTo(1000));
            Assert.That(DamageRules.ConditionAfter(800, 500), Is.EqualTo(400));
        }

        [Test]
        public void VulnerabilityDependsOnTheHazard()
        {
            Assert.That(DamageRules.VulnerabilityPermille(DamageTarget.Line, DisasterHazard.Wind),
                Is.GreaterThan(DamageRules.VulnerabilityPermille(DamageTarget.Road, DisasterHazard.Wind)));
            Assert.That(DamageRules.VulnerabilityPermille(DamageTarget.Building, DisasterHazard.Disease), Is.EqualTo(0));
            Assert.That(DamageRules.VulnerabilityPermille(DamageTarget.Building, DisasterHazard.Dryness), Is.EqualTo(0));
            // The worst of several hazards.
            Assert.That(DamageRules.VulnerabilityPermille(DamageTarget.Road, DisasterHazard.Wind | DisasterHazard.Ground), Is.EqualTo(1200));
            Assert.That(DamageRules.Reaches(DamageTargets.Roads | DamageTargets.Lines, DamageTarget.Line), Is.True);
            Assert.That(DamageRules.Reaches(DamageTargets.Roads, DamageTarget.Building), Is.False);
        }

        [Test]
        public void ABlowMakesARecordAndATollAndSmallOnesNone()
        {
            var city = new CityDamage();
            DamageOutcome small = city.Damage(House(1, 30), 10);
            Assert.That(small.Worse, Is.False);
            Assert.That(city.Count, Is.EqualTo(0));

            DamageOutcome o = city.Damage(House(1, 950), 10);
            Assert.That(o.Worse, Is.True);
            Assert.That(o.After, Is.EqualTo(DamageState.Destroyed));
            Assert.That(o.NowUnusable, Is.True);
            Assert.That(o.Toll.Destroyed, Is.EqualTo(1));
            Assert.That(o.Toll.Damaged, Is.EqualTo(0));
            // 200 m² at 1 200: 240 000 of value; 95 % of it plus 10 % to clear the ruins.
            long value = 200L * DamageRules.BuildingPerM2Cents;
            Assert.That(o.AddedCostCents, Is.EqualTo(value / 1000 * 950 + value / 10));
            Assert.That(o.Toll.CostCents, Is.EqualTo(o.AddedCostCents));
            Assert.That(city.StateOf(DamageTarget.Building, 1), Is.EqualTo(DamageState.Destroyed));
            Assert.That(city.StateOf(DamageTarget.Road, 1), Is.EqualTo(DamageState.Intact), "kinds are kept apart");
            DamageRecord r = city.Record(DamageTarget.Building, 1);
            Assert.That(r.StartDay, Is.EqualTo(10 + DamageRules.AssessDays(DamageTarget.Building, 950)));

            // A road's toll carries only the cost.
            DamageOutcome road = city.Damage(Road(7, 500), 10);
            Assert.That(road.Toll.Damaged + road.Toll.Destroyed, Is.EqualTo(0));
            Assert.That(road.Toll.CostCents, Is.GreaterThan(0));
        }

        [Test]
        public void BlowsCombineOrRaise()
        {
            var city = new CityDamage();
            city.Damage(Road(1, 500), 0);
            DamageOutcome again = city.Damage(Road(1, 500), 0);
            Assert.That(again.Record.SeverityPermille, Is.EqualTo(750));
            Assert.That(again.Before, Is.EqualTo(DamageState.Unusable));

            city.RaiseTo(Road(2, 300), 0);
            DamageOutcome lower = city.RaiseTo(Road(2, 200), 0);
            Assert.That(lower.Worse, Is.False);
            Assert.That(city.Record(DamageTarget.Road, 2).SeverityPermille, Is.EqualTo(300));
            DamageOutcome higher = city.RaiseTo(Road(2, 600), 0);
            Assert.That(higher.Worse, Is.True);
            Assert.That(city.Record(DamageTarget.Road, 2).SeverityPermille, Is.EqualTo(600));
            Assert.That(higher.Toll.CostCents, Is.EqualTo(higher.Record.CostLeftCents - DamageRules.RepairCostCents(higher.Record.ValueCents, 300)));
        }

        [Test]
        public void TheCityPaysARoadsRepairADayAtATimeAndItEnds()
        {
            var city = new CityDamage { Rule = RecoveryRule.None };
            var purse = new Purse();
            DamageRecord r = city.Damage(Road(1, 600), 0).Record;
            long cost = r.CostLeftCents;
            int days = r.WorkDays;
            Assert.That(cost, Is.EqualTo(DamageRules.RepairCostCents(DamageRules.ValueCents(DamageTarget.Road, 100f), 600)));

            // Nothing happens while it is assessed.
            city.Step(0, purse);
            city.Step(1, purse);
            Assert.That(purse.City, Is.EqualTo(0));
            Assert.That(r.RepairedPercent, Is.EqualTo(0));

            var states = new List<DamageState>();
            DamageDay last = null;
            for (long day = 2; day < 2 + days; day++)
            {
                last = city.Step(day, purse);
                states.Add(r.State);
            }

            Assert.That(purse.City, Is.EqualTo(cost), "the instalments add up to the cost");
            Assert.That(city.Count, Is.EqualTo(0));
            Assert.That(last.Repaired, Has.Member(r));
            Assert.That(states, Has.Member(DamageState.Damaged), "the damage left falls with the work: closed, then half open");
            Assert.That(city.CityPaidTotalCents, Is.EqualTo(cost));
            Assert.That(city.Event(r.EventId).CityPaidCents, Is.EqualTo(cost));
        }

        [Test]
        public void WorkWaitsWhileTheCityCannotPay()
        {
            var city = new CityDamage { Rule = RecoveryRule.None };
            var purse = new Purse { CanPay = false };
            DamageRecord r = city.Damage(Road(1, 300), 0).Record;
            for (long day = 0; day < 30; day++) city.Step(day, purse);
            Assert.That(r.WorkDaysLeft, Is.EqualTo(r.WorkDays));
            Assert.That(r.WaitingDays, Is.GreaterThan(0));
            Assert.That(purse.Refusals, Is.GreaterThan(0));
            purse.CanPay = true;
            RunOut(city, purse, 30);
            Assert.That(city.Count, Is.EqualTo(0));
            Assert.That(purse.City, Is.EqualTo(r.PaidCents));
        }

        [Test]
        public void OwnersPayForTheirBuildingsAndARuinTakesAboutAYear()
        {
            var city = new CityDamage { Rule = RecoveryRule.None };
            var purse = new Purse { CanPay = false };
            DamageRecord r = city.Damage(House(1, 1000), 0).Record;
            long cost = r.CostLeftCents;
            Assert.That(r.WorkDays + (r.StartDay - 0), Is.InRange(330, 480));
            long end = RunOut(city, purse, 0);
            Assert.That(city.Count, Is.EqualTo(0), "a city that cannot pay does not hold up private rebuilding");
            Assert.That(purse.Owners, Is.EqualTo(cost));
            Assert.That(purse.City, Is.EqualTo(0));
            Assert.That(end, Is.EqualTo(r.StartDay + r.WorkDays - 1));
        }

        [Test]
        public void HitsMakeEventsByDisasterOrByCauseAndTime()
        {
            var city = new CityDamage();
            city.Damage(Road(1, 500, disaster: 7), 0);
            city.Damage(Road(2, 500, disaster: 7), 3);
            city.Damage(Road(3, 500, disaster: 8), 3);
            Assert.That(city.EventOfDisaster(7).Damaged, Is.EqualTo(2));
            Assert.That(city.EventOfDisaster(8).Damaged, Is.EqualTo(1));

            // Without a disaster: the same cause within a week joins, later starts a new event.
            int a = city.Damage(Road(10, 500, 0, DisasterHazard.Wind), 0).Record.EventId;
            int b = city.Damage(Road(11, 500, 0, DisasterHazard.Wind), 5).Record.EventId;
            int c = city.Damage(Road(12, 500, 0, DisasterHazard.Water), 5).Record.EventId;
            int d = city.Damage(Road(13, 500, 0, DisasterHazard.Wind), 30).Record.EventId;
            Assert.That(b, Is.EqualTo(a));
            Assert.That(c, Is.Not.EqualTo(a));
            Assert.That(d, Is.Not.EqualTo(a));
        }

        [Test]
        public void TheStateRefundsItsShareOfACalamity()
        {
            var rule = new RecoveryRule { Id = "fund", Name = "Fund", MinLossCents = 10_000_00, PublicShareBp = 6_000, PrivateAidBp = 2_000, DelayDays = 45 };
            var city = new CityDamage { Rule = rule };
            var purse = new Purse();
            // Ten destroyed streets and a destroyed house: well over the threshold.
            for (ulong id = 1; id <= 10; id++) city.Damage(Road(id, 1000), 0);
            city.Damage(House(1, 1000), 0);
            DamageEvent ev = city.EventOfDisaster(1);
            Assert.That(ev.LossCents, Is.GreaterThan(rule.MinLossCents));

            DamageDay first = city.Step(0, purse);
            Assert.That(first.Declared, Has.Member(ev));
            Assert.That(ev.Declared, Is.True);
            for (long day = 1; day < 45; day++) city.Step(day, purse);
            Assert.That(purse.Refunds, Is.EqualTo(0), "nothing before the delay");
            city.Step(45, purse);
            Assert.That(purse.Refunds, Is.GreaterThan(0));
            Assert.That(purse.Refunds, Is.LessThanOrEqualTo(purse.City * 6 / 10 + 1));

            long end = RunOut(city, purse, 46);
            for (long day = end + 1; day <= end + 10; day++) city.Step(day, purse);
            Assert.That(ev.Over, Is.True);
            Assert.That(ev.RefundedCents, Is.EqualTo(ev.CityPaidCents / 10_000 * 6_000 + ev.CityPaidCents % 10_000 * 6_000 / 10_000));
            Assert.That(purse.Refunds, Is.EqualTo(ev.RefundedCents));
            Assert.That(purse.Aid, Is.EqualTo(ev.OwnersPaidCents / 10_000 * 2_000 + ev.OwnersPaidCents % 10_000 * 2_000 / 10_000));
            Assert.That(city.RefundedTotalCents, Is.EqualTo(ev.RefundedCents));
        }

        [Test]
        public void SmallLossesOrNoFundGetNoHelp()
        {
            var city = new CityDamage { Rule = RecoveryRule.Default };
            var purse = new Purse();
            city.Damage(Road(1, 100), 0);
            long end = RunOut(city, purse, 0);
            for (long day = end + 1; day <= end + 10; day++) city.Step(day, purse);
            DamageEvent ev = city.EventOfDisaster(1);
            Assert.That(ev.Declared, Is.False);
            Assert.That(ev.Over, Is.True);
            Assert.That(purse.Refunds, Is.EqualTo(0));

            var none = new CityDamage { Rule = RecoveryRule.None };
            for (ulong id = 1; id <= 50; id++) none.Damage(Road(id, 1000), 0);
            Assert.That(none.Step(0, purse).Declared.Count, Is.EqualTo(0));
            Assert.That(RecoveryRule.None.Helps, Is.False);
        }

        [Test]
        public void ForgettingAThingClosesItsPartOfTheEvent()
        {
            var city = new CityDamage();
            int ev = city.Damage(House(5, 700), 0).Record.EventId;
            Assert.That(city.Event(ev).Open, Is.EqualTo(1));
            Assert.That(city.Forget(DamageTarget.Building, 5), Is.True);
            Assert.That(city.Forget(DamageTarget.Building, 5), Is.False);
            Assert.That(city.Event(ev).Open, Is.EqualTo(0));
            Assert.That(city.Count, Is.EqualTo(0));
        }

        [Test]
        public void DamageIsSavedAndLoaded()
        {
            var city = new CityDamage();
            var purse = new Purse();
            for (ulong id = 1; id <= 4; id++) city.Damage(Road(id, 300 * (int)id % 1000 + 100), 0);
            city.Damage(House(9, 950), 2).Record.Before = 700;
            city.Record(DamageTarget.Building, 9).Closed = true;
            for (long day = 0; day < 20; day++) city.Step(day, purse);

            byte[] saved = Save(city);
            var loaded = new CityDamage();
            using (var reader = new BinaryReader(new MemoryStream(saved))) loaded.Read(reader, CityDamage.SaveVersion);
            Assert.That(Save(loaded), Is.EqualTo(saved));
            DamageRecord r = loaded.Record(DamageTarget.Building, 9);
            Assert.That(r.Before, Is.EqualTo(700));
            Assert.That(r.Closed, Is.True);
            Assert.That(loaded.LastStepDay, Is.EqualTo(19));

            // Both go on the same way.
            var p1 = new Purse();
            var p2 = new Purse();
            for (long day = 20; day < 400; day++)
            {
                city.Step(day, p1);
                loaded.Step(day, p2);
            }

            Assert.That(p2.City, Is.EqualTo(p1.City));
            Assert.That(p2.Owners, Is.EqualTo(p1.Owners));
            Assert.That(Save(loaded), Is.EqualTo(Save(city)));
        }

        [Test]
        public void TheFiscalProfileCarriesTheRecoveryRule()
        {
            var profile = new Dictionary<string, object>
            {
                ["ruleset"] = "test/rules",
                ["recovery"] = new Dictionary<string, object>
                {
                    ["id"] = "fem", ["name"] = "Emergency fund", ["min_loss"] = 500000d, ["public_share"] = 0.6d, ["private_aid"] = 0.2d, ["delay_days"] = 90d,
                },
            };
            List<FiscalProfile> read = GoodsContentReader.ReadFiscal(new List<object> { profile, new Dictionary<string, object> { ["ruleset"] = "*" } }, "test");
            RecoveryRule rule = read[0].Recovery;
            Assert.That(rule.Id, Is.EqualTo("fem"));
            Assert.That(rule.MinLossCents, Is.EqualTo(500_000_00L));
            Assert.That(rule.PublicShareBp, Is.EqualTo(6_000));
            Assert.That(rule.PrivateAidBp, Is.EqualTo(2_000));
            Assert.That(rule.DelayDays, Is.EqualTo(90));
            Assert.That(read[1].Recovery.Id, Is.EqualTo(RecoveryRule.Default.Id), "a profile without the table gets the default");
        }

        [Test]
        public void RepairsOnHoldNoticeIsSavedAndCleared()
        {
            // Issue #535: "Repairs on hold" is said once; a load must not say it again, a new game must not inherit it.
            var city = new CityDamage();
            city.Damage(House(3, 800), 0);
            city.WaitingNoticed = true;
            byte[] saved = Save(city);
            var loaded = new CityDamage();
            using (var reader = new BinaryReader(new MemoryStream(saved))) loaded.Read(reader, CityDamage.SaveVersion);
            Assert.That(loaded.WaitingNoticed, Is.True);
            Assert.That(Save(loaded), Is.EqualTo(saved));

            // Layout 1 had no flag after the records (nor the repair priority after it): it reads as not said yet.
            byte[] v1 = new byte[saved.Length - 2];
            Array.Copy(saved, v1, v1.Length);
            var old = new CityDamage();
            using (var reader = new BinaryReader(new MemoryStream(v1))) old.Read(reader, 1);
            Assert.That(old.WaitingNoticed, Is.False);
            Assert.That(old.Count, Is.EqualTo(1));

            loaded.Clear();
            Assert.That(loaded.WaitingNoticed, Is.False);
        }

        static DamageHit Line(ulong id, int severity) => new DamageHit
        {
            Target = DamageTarget.Line, Id = id, SeverityPermille = severity, Cause = DisasterHazard.Wind, DisasterId = 1, Size = 100f, CityPays = true,
        };

        [Test]
        public void TheKindRepairedFirstGoesTwiceAsFastAndTheRestHalf()
        {
            var plain = new CityDamage { Rule = RecoveryRule.None };
            var first = new CityDamage { Rule = RecoveryRule.None, Priority = RepairPriority.Roads };
            foreach (CityDamage city in new[] { plain, first })
            {
                city.Damage(Road(1, 800), 0);
                city.Damage(Line(2, 800), 0);
                city.Damage(House(3, 800), 0);
            }

            var purse = new Purse();
            for (long day = 0; day < 12; day++)
            {
                plain.Step(day, purse);
                first.Step(day, purse);
            }

            // The road starts on day 2: ten working days against twenty.
            DamageRecord road = first.Record(DamageTarget.Road, 1), plainRoad = plain.Record(DamageTarget.Road, 1);
            Assert.That(plainRoad.WorkDays - plainRoad.WorkDaysLeft, Is.EqualTo(10));
            Assert.That(road.WorkDays - road.WorkDaysLeft, Is.EqualTo(20));

            // The city's line starts on day 1, alone that day, then every other day beside the road.
            DamageRecord line = first.Record(DamageTarget.Line, 2), plainLine = plain.Record(DamageTarget.Line, 2);
            Assert.That(line.WorkDays - line.WorkDaysLeft, Is.LessThan(plainLine == null ? line.WorkDays : plainLine.WorkDays - plainLine.WorkDaysLeft));

            // The owners' house is not the city's to reorder.
            Assert.That(first.Record(DamageTarget.Building, 3).WorkDaysLeft, Is.EqualTo(plain.Record(DamageTarget.Building, 3).WorkDaysLeft));
        }

        [Test]
        public void TheKindRepairedFirstIsPaidFirstWhenMoneyIsShort()
        {
            var city = new CityDamage { Rule = RecoveryRule.None, Priority = RepairPriority.Lines };
            city.Damage(Road(1, 800), 0);
            city.Damage(Line(2, 800), 0);
            var purse = new OneADay();
            city.Step(2, purse);
            Assert.That(purse.Paid, Is.EqualTo(new[] { DamageTarget.Line }));
        }

        /// <summary>Money for one instalment a day.</summary>
        sealed class OneADay : IDamagePurse
        {
            public readonly List<DamageTarget> Paid = new List<DamageTarget>();

            public bool TryPay(DamageRecord record, long cents)
            {
                if (Paid.Count > 0) return false;
                Paid.Add(record.Target);
                return true;
            }

            public void OwnersPay(DamageRecord record, long cents) { }
            public void Refund(RecoveryRule rule, long cents) { }
            public void AidOwners(RecoveryRule rule, long cents) { }
        }

        [Test]
        public void AKindWithNothingToRepairHoldsNothingBack()
        {
            var city = new CityDamage { Rule = RecoveryRule.None, Priority = RepairPriority.PublicBuildings };
            city.Damage(Road(1, 800), 0);
            var purse = new Purse();
            for (long day = 0; day < 6; day++) city.Step(day, purse);
            DamageRecord road = city.Record(DamageTarget.Road, 1);
            Assert.That(road.WorkDays - road.WorkDaysLeft, Is.EqualTo(4));
        }

        [Test]
        public void ThePriorityRepairStillCostsTheSameAndEndsSooner()
        {
            var city = new CityDamage { Rule = RecoveryRule.None, Priority = RepairPriority.Roads };
            DamageOutcome hit = city.Damage(Road(1, 800), 0);
            var purse = new Purse();
            long end = RunOut(city, purse, 0);
            Assert.That(purse.City, Is.EqualTo(hit.AddedCostCents));
            Assert.That(end, Is.LessThan(2 + hit.Record.WorkDays - 1));
        }

        [Test]
        public void TheRepairPriorityIsSaved()
        {
            var city = new CityDamage { Priority = RepairPriority.CityHousing };
            city.Damage(Road(1, 800), 0);
            DamageHit council = House(2, 800);
            council.CityPays = true;
            city.Damage(council, 0);
            Assert.That(city.Outstanding(RepairPriority.CityHousing).Things, Is.EqualTo(1));
            Assert.That(city.Outstanding(RepairPriority.Roads).CostLeftCents, Is.GreaterThan(0));
            Assert.That(city.Outstanding(RepairPriority.Lines).Things, Is.EqualTo(0));

            byte[] saved = Save(city);
            var loaded = new CityDamage();
            using (var reader = new BinaryReader(new MemoryStream(saved))) loaded.Read(reader, CityDamage.SaveVersion);
            Assert.That(loaded.Priority, Is.EqualTo(RepairPriority.CityHousing));

            byte[] v2 = new byte[saved.Length - 1];
            Array.Copy(saved, v2, v2.Length);
            var old = new CityDamage();
            using (var reader = new BinaryReader(new MemoryStream(v2))) old.Read(reader, 2);
            Assert.That(old.Priority, Is.EqualTo(RepairPriority.None));

            loaded.Clear();
            Assert.That(loaded.Priority, Is.EqualTo(RepairPriority.None));
        }

        static byte[] Save(CityDamage city)
        {
            var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream)) city.Write(writer);
            return stream.ToArray();
        }
    }
}
