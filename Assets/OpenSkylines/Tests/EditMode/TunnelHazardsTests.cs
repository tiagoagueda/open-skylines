using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Underground;

namespace OpenSkylines.Tests
{
    /// <summary>Dangerous goods, fires and maintenance closures in road tunnels (issue #235, docs/TUNNELS.md).</summary>
    public class TunnelHazardsTests
    {
        [Test]
        public void ALoadIsKeptOutOfTunnelsOfItsCodeAndStricter()
        {
            // Fuel (code D) may use A to C, not D or E.
            Assert.That(TunnelDangerousGoods.Forbidden(TunnelAdr.A, AdrTunnelCode.D), Is.False);
            Assert.That(TunnelDangerousGoods.Forbidden(TunnelAdr.C, AdrTunnelCode.D), Is.False);
            Assert.That(TunnelDangerousGoods.Forbidden(TunnelAdr.D, AdrTunnelCode.D), Is.True);
            Assert.That(TunnelDangerousGoods.Forbidden(TunnelAdr.E, AdrTunnelCode.D), Is.True);

            // LPG (code B) only through A; code E only kept out of E.
            Assert.That(TunnelDangerousGoods.Forbidden(TunnelAdr.A, AdrTunnelCode.B), Is.False);
            Assert.That(TunnelDangerousGoods.Forbidden(TunnelAdr.B, AdrTunnelCode.B), Is.True);
            Assert.That(TunnelDangerousGoods.Forbidden(TunnelAdr.D, AdrTunnelCode.E), Is.False);
            Assert.That(TunnelDangerousGoods.Forbidden(TunnelAdr.E, AdrTunnelCode.E), Is.True);

            // Ordinary goods go anywhere; an unresolved category restricts nothing.
            Assert.That(TunnelDangerousGoods.Forbidden(TunnelAdr.E, AdrTunnelCode.None), Is.False);
            Assert.That(TunnelDangerousGoods.Forbidden(TunnelAdr.Auto, AdrTunnelCode.B), Is.False);
        }

        [Test]
        public void ACategoryClosesTheBitsOfTheCodesItKeepsOut()
        {
            Assert.That(TunnelDangerousGoods.ClosedCodes(TunnelAdr.Auto), Is.EqualTo(0));
            Assert.That(TunnelDangerousGoods.ClosedCodes(TunnelAdr.A), Is.EqualTo(0));
            Assert.That(TunnelDangerousGoods.ClosedCodes(TunnelAdr.B), Is.EqualTo(0b0001));
            Assert.That(TunnelDangerousGoods.ClosedCodes(TunnelAdr.C), Is.EqualTo(0b0011));
            Assert.That(TunnelDangerousGoods.ClosedCodes(TunnelAdr.D), Is.EqualTo(0b0111));
            Assert.That(TunnelDangerousGoods.ClosedCodes(TunnelAdr.E), Is.EqualTo(0b1111));

            // The bits agree with Forbidden for every pair.
            foreach (TunnelAdr category in new[] { TunnelAdr.Auto, TunnelAdr.A, TunnelAdr.B, TunnelAdr.C, TunnelAdr.D, TunnelAdr.E })
            {
                foreach (AdrTunnelCode code in new[] { AdrTunnelCode.None, AdrTunnelCode.B, AdrTunnelCode.C, AdrTunnelCode.D, AdrTunnelCode.E })
                {
                    bool closed = (TunnelDangerousGoods.ClosedCodes(category) & TunnelDangerousGoods.CodeBit(code)) != 0;
                    Assert.That(closed, Is.EqualTo(TunnelDangerousGoods.Forbidden(category, code)), $"{category} and {code}");
                }
            }
        }

        [Test]
        public void TheRulesSuggestACategoryByLengthAndWater()
        {
            var rules = new TunnelRules();
            Assert.That(TunnelDangerousGoods.Suggested(rules, 400f, false), Is.EqualTo(TunnelAdr.A));
            Assert.That(TunnelDangerousGoods.Suggested(rules, 1_000f, false), Is.EqualTo(TunnelAdr.C));
            Assert.That(TunnelDangerousGoods.Suggested(rules, 6_000f, false), Is.EqualTo(TunnelAdr.D));
            Assert.That(TunnelDangerousGoods.Suggested(rules, 400f, true), Is.EqualTo(TunnelAdr.E));

            // A ruleset may change them; the traffic office's own choice wins over the rules.
            rules.AdrShort = TunnelAdr.B;
            Assert.That(TunnelDangerousGoods.Resolve(TunnelAdr.Auto, rules, 300f, false), Is.EqualTo(TunnelAdr.B));
            Assert.That(TunnelDangerousGoods.Resolve(TunnelAdr.A, rules, 6_000f, true), Is.EqualTo(TunnelAdr.A));

            // A category from a newer save counts as the strictest.
            Assert.That(TunnelDangerousGoods.Clean((TunnelAdr)200), Is.EqualTo(TunnelAdr.E));
        }

        [Test]
        public void LettersReadAndWrite()
        {
            Assert.That(TunnelDangerousGoods.TryParse("d", out TunnelAdr d), Is.True);
            Assert.That(d, Is.EqualTo(TunnelAdr.D));
            Assert.That(TunnelDangerousGoods.TryParse("auto", out TunnelAdr auto), Is.True);
            Assert.That(auto, Is.EqualTo(TunnelAdr.Auto));
            Assert.That(TunnelDangerousGoods.TryParse("F", out _), Is.False);
            Assert.That(TunnelDangerousGoods.TryParseCode("B", out AdrTunnelCode b), Is.True);
            Assert.That(b, Is.EqualTo(AdrTunnelCode.B));
            Assert.That(TunnelDangerousGoods.TryParseCode("A", out _), Is.False, "A is a tunnel category, not a load's code");
            Assert.That(TunnelDangerousGoods.Letter(TunnelAdr.C), Is.EqualTo("C"));
            Assert.That(TunnelDangerousGoods.Letter(AdrTunnelCode.None), Is.EqualTo("-"));
        }

        [Test]
        public void LoadsKnownOnlyByCargoAreGuessedFromIt()
        {
            Assert.That(TunnelDangerousGoods.ForCargo(CargoClass.Gas), Is.EqualTo(AdrTunnelCode.B));
            Assert.That(TunnelDangerousGoods.ForCargo(CargoClass.Liquid), Is.EqualTo(AdrTunnelCode.D));
            Assert.That(TunnelDangerousGoods.ForCargo(CargoClass.General), Is.EqualTo(AdrTunnelCode.None));
        }

        [Test]
        public void GoodsCarryTheirTunnelCodeFromTheCatalogue()
        {
            var root = new Dictionary<string, object>
            {
                ["goods"] = new List<object>
                {
                    new Dictionary<string, object> { ["id"] = "fuel", ["cargo"] = "liquid", ["price"] = 1000.0, ["adr"] = "D" },
                    new Dictionary<string, object> { ["id"] = "milk", ["sector"] = "primary", ["cargo"] = "liquid", ["price"] = 450.0 },
                },
                ["industries"] = new List<object>(),
            };
            var c = new GoodsCatalog();
            GoodsContentReader.Read(c, root, "test");
            Assert.That(c.Good("fuel").Adr, Is.EqualTo(AdrTunnelCode.D));
            Assert.That(c.Good("milk").Adr, Is.EqualTo(AdrTunnelCode.None));

            ((Dictionary<string, object>)((List<object>)root["goods"])[0])["adr"] = "Z";
            var ex = Assert.Throws<GoodsContentReader.ContentException>(() => GoodsContentReader.Read(new GoodsCatalog(), root, "test"));
            StringAssert.Contains("adr", ex.Message);
        }

        [Test]
        public void FiresFollowTheTrafficAndAreTheSameEveryRun()
        {
            var rules = new TunnelRules();
            // A 1 km tunnel carrying 40 000 vehicles a day, a tenth of them heavy.
            double light = 36_000, heavy = 4_000;
            double expected = TunnelFires.ExpectedPerDay(rules, light, heavy);
            Assert.That(expected * 365.0, Is.EqualTo(0.31).Within(0.02), "about a fire every three years");

            Assert.That(TunnelFires.Roll(rules, 7, 100, 42, 0, 0, TunnelAdr.A), Is.EqualTo(TunnelFireKind.None), "no traffic, no fires");

            // Many tunnels-days at a high rate: as many fires as expected, each the same when rolled again.
            double busyLight = 3e6, busyHeavy = 1e6;
            double rate = TunnelFires.ExpectedPerDay(rules, busyLight, busyHeavy);
            int fires = 0, cars = 0, major = 0;
            const int Days = 20_000;
            for (long day = 0; day < Days; day++)
            {
                TunnelFireKind k = TunnelFires.Roll(rules, 2026, day, 9, busyLight, busyHeavy, TunnelAdr.A);
                Assert.That(TunnelFires.Roll(rules, 2026, day, 9, busyLight, busyHeavy, TunnelAdr.A), Is.EqualTo(k));
                if (k == TunnelFireKind.None) continue;
                fires++;
                if (k == TunnelFireKind.Car) cars++;
                if (k == TunnelFireKind.Major) major++;
            }

            double chance = 1.0 - System.Math.Exp(-rate);
            Assert.That(fires, Is.EqualTo(chance * Days).Within(chance * Days * 0.1));
            double carShare = busyLight * rules.CarFiresPer100MVehicleKm / (busyLight * rules.CarFiresPer100MVehicleKm + busyHeavy * rules.LorryFiresPer100MVehicleKm);
            Assert.That(cars / (double)fires, Is.EqualTo(carShare).Within(0.05));
            Assert.That(major, Is.GreaterThan(0), "some lorry fires become major");
            Assert.That(major, Is.LessThan((fires - cars) / 10), "but few");
        }

        [Test]
        public void TunnelsClosedToFuelHaveFewerMajorFires()
        {
            var rules = new TunnelRules();
            Assert.That(TunnelFires.MajorShare(rules, TunnelAdr.A), Is.EqualTo(0.03).Within(1e-9));
            Assert.That(TunnelFires.MajorShare(rules, TunnelAdr.C), Is.EqualTo(0.03).Within(1e-9));
            Assert.That(TunnelFires.MajorShare(rules, TunnelAdr.D), Is.EqualTo(0.01).Within(1e-9));
            Assert.That(TunnelFires.MajorShare(rules, TunnelAdr.E), Is.EqualTo(0.01).Within(1e-9));

            int open = 0, closed = 0;
            for (long day = 0; day < 40_000; day++)
            {
                if (TunnelFires.Roll(rules, 5, day, 3, 0, 5e7, TunnelAdr.A) == TunnelFireKind.Major) open++;
                if (TunnelFires.Roll(rules, 5, day, 3, 0, 5e7, TunnelAdr.E) == TunnelFireKind.Major) closed++;
            }

            Assert.That(closed, Is.LessThan(open));
        }

        [Test]
        public void WhatAFireClosesAndWhatItsRepairsTake()
        {
            var rules = new TunnelRules();
            Assert.That(TunnelFires.ClosureHours(rules, TunnelFireKind.Car), Is.EqualTo(2f));
            Assert.That(TunnelFires.ClosureHours(rules, TunnelFireKind.Lorry), Is.EqualTo(8f));
            Assert.That(TunnelFires.ClosureHours(rules, TunnelFireKind.Major), Is.EqualTo(0f), "a major fire closes it for repairs");

            Assert.That(TunnelFires.DamagedLength(rules, 3_000f, ventilated: true), Is.EqualTo(200f));
            Assert.That(TunnelFires.DamagedLength(rules, 3_000f, ventilated: false), Is.EqualTo(400f), "smoke and heat spread without fans");
            Assert.That(TunnelFires.DamagedLength(rules, 150f, ventilated: false), Is.EqualTo(150f), "never more than the tunnel");

            Assert.That(TunnelFires.RepairDays(rules, 200f), Is.EqualTo(70));
            Assert.That(TunnelFires.RepairCostCents(rules, 200f), Is.EqualTo(200L * 3_000_000));
        }

        [Test]
        public void TunnelsCloseForMaintenanceOnceAYearSpreadOut()
        {
            var rules = new TunnelRules();
            Assert.That(TunnelMaintenance.Needs(rules, 60f), Is.False, "too short to be equipped");
            Assert.That(TunnelMaintenance.Needs(rules, 800f), Is.True);
            Assert.That(TunnelMaintenance.ClosureDays(rules, 400f), Is.EqualTo(1));
            Assert.That(TunnelMaintenance.ClosureDays(rules, 2_500f), Is.EqualTo(3));

            const long Today = 20_000;
            var first = new HashSet<long>();
            for (ulong key = 1; key <= 50; key++)
            {
                long day = TunnelMaintenance.FirstDay(rules, Today, key);
                Assert.That(day, Is.GreaterThan(Today));
                Assert.That(day, Is.LessThanOrEqualTo(Today + rules.MaintenanceIntervalDays));
                Assert.That(TunnelMaintenance.FirstDay(rules, Today, key), Is.EqualTo(day), "the same every run");
                first.Add(day);
            }

            Assert.That(first.Count, Is.GreaterThan(30), "not all on the same days");
            Assert.That(TunnelMaintenance.NextDay(rules, Today), Is.EqualTo(Today + 365));
            Assert.That(TunnelMaintenance.Due(0, Today), Is.False, "not scheduled yet");
            Assert.That(TunnelMaintenance.Due(Today, Today), Is.True);
            Assert.That(TunnelMaintenance.Due(Today + 1, Today), Is.False);

            rules.MaintenanceIntervalDays = 0;
            Assert.That(TunnelMaintenance.Needs(rules, 800f), Is.False, "a ruleset may turn them off");
        }
    }
}
