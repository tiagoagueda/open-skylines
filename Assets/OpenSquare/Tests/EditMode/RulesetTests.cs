using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSquare.Commands;
using OpenSquare.Core;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Modding;
using OpenSquare.Core.Rules;
using OpenSquare.Core.Setup;
using OpenSquare.Scripting;
using Unity.Entities;
using UnityEngine;

namespace OpenSquare.Tests
{
    /// <summary>The ruleset API, the shipped rulesets (default and Portugal) and scenarios with unlocks.</summary>
    public class RulesetTests
    {
        static SimClock Clock(int year = 2026, int month = 1, int day = 1) =>
            SimClock.Create(42, GameCalendar.ToMilliseconds(year, month, day, 6));

        /// <summary>A clock whose last tick crossed midnight into the given day.</summary>
        static SimClock DayStart(int year, int month, int day)
        {
            SimClock c = SimClock.Create(42, GameCalendar.ToMilliseconds(year, month, day) - 500);
            c.Advance();
            return c;
        }

        static string PackagesFolder => Path.Combine(Application.streamingAssetsPath, "Packages");

        static Ruleset LoadShipped(string packageId)
        {
            using ModPackage package = ModPackage.Open(Path.Combine(PackagesFolder, packageId));
            return Ruleset.Load(package, package.Manifest.Rulesets[0], Clock());
        }

        static Scenario LoadRiverTown()
        {
            using ModPackage package = ModPackage.Open(Path.Combine(PackagesFolder, "core.scenarios"));
            return Scenario.FromSource(package.Id, package.ReadText("scenarios/river-town.lua"), "river-town.lua", Clock());
        }

        [TearDown]
        public void TearDown()
        {
            RuleStats.Clear();
            RulesQueries.Reset();
            Rules.Clear();
            Scenarios.Clear();
            CommandQueue.Clear();
        }

        // ---- seat allocation -------------------------------------------------

        static readonly long[] Votes = { 100_000, 80_000, 30_000, 20_000 };

        [Test]
        public void DHondtSharesSeatsByHighestAverages()
        {
            Assert.That(SeatAllocation.Allocate(SeatMethod.DHondt, Votes, 8), Is.EqualTo(new[] { 4, 3, 1, 0 }));
        }

        [Test]
        public void SainteLagueAndLargestRemainderFavourSmallerLists()
        {
            Assert.That(SeatAllocation.Allocate(SeatMethod.SainteLague, Votes, 8), Is.EqualTo(new[] { 3, 3, 1, 1 }));
            Assert.That(SeatAllocation.Allocate(SeatMethod.HareLargestRemainder, Votes, 8), Is.EqualTo(new[] { 3, 3, 1, 1 }));
            // The 1.4 first divisor holds back the smallest list.
            Assert.That(SeatAllocation.Allocate(SeatMethod.ModifiedSainteLague, new long[] { 1000, 160 }, 4), Is.EqualTo(new[] { 4, 0 }));
            Assert.That(SeatAllocation.Allocate(SeatMethod.SainteLague, new long[] { 1000, 160 }, 4), Is.EqualTo(new[] { 3, 1 }));
        }

        [Test]
        public void ThresholdKeepsSmallListsOut()
        {
            Assert.That(SeatAllocation.Allocate(SeatMethod.DHondt, new long[] { 500, 300, 200 }, 8, thresholdBp: 2500), Is.EqualTo(new[] { 5, 3, 0 }));
            Assert.That(SeatAllocation.Allocate(SeatMethod.DHondt, new long[] { 0, 0 }, 5), Is.EqualTo(new[] { 0, 0 }));
        }

        [Test]
        public void PortugueseTiesGoToTheListWithFewerVotes()
        {
            // Second seat: A's 60/2 = 30 against B's 30/1 = 30. B has fewer votes, so B.
            Assert.That(SeatAllocation.Allocate(SeatMethod.DHondt, new long[] { 60, 30 }, 2, tieBreak: SeatTieBreak.FewerVotes), Is.EqualTo(new[] { 1, 1 }));
            Assert.That(SeatAllocation.Allocate(SeatMethod.DHondt, new long[] { 60, 30 }, 2, tieBreak: SeatTieBreak.MoreVotes), Is.EqualTo(new[] { 2, 0 }));
            Assert.That(SeatAllocation.Allocate(SeatMethod.DHondt, new long[] { 60, 30 }, 3), Is.EqualTo(new[] { 2, 1 }));
        }

        [Test]
        public void TiesByLotAreTheSameForTheSameSeed()
        {
            long[] level = { 50, 50, 50, 50 };
            int[] first = SeatAllocation.Allocate(SeatMethod.DHondt, level, 2, tieBreak: SeatTieBreak.Lot, seed: 7);
            Assert.That(first.Sum(), Is.EqualTo(2));
            Assert.That(SeatAllocation.Allocate(SeatMethod.DHondt, level, 2, tieBreak: SeatTieBreak.Lot, seed: 7), Is.EqualTo(first));
        }

        // ---- the Portugal ruleset ---------------------------------------------

        [Test]
        public void ThePortugueseAndFrenchRulesetsHaveTheirPublicHolidays()
        {
            int Day(int y, int m, int d) => (int)GameCalendar.DaysFromCivil(y, m, d);
            int InYear(Core.People.PublicHolidayCalendar c, int year)
            {
                int n = 0;
                for (int d = Day(year, 1, 1); d <= Day(year, 12, 31); d++)
                {
                    if (c.IsHoliday(d)) n++;
                }

                return n;
            }

            using Ruleset pt = LoadShipped("core.rules-portugal");
            Assert.That(pt.PublicHolidays.Days.Count, Is.EqualTo(13));
            Assert.That(InYear(pt.PublicHolidays, 2026), Is.EqualTo(13));
            Assert.That(pt.PublicHolidays.On(Day(2026, 6, 4)).Name, Is.EqualTo("Corpus Christi"));
            Assert.That(pt.PublicHolidays.IsHoliday(Day(2026, 2, 17)), Is.False, "Carnival is optional");

            using Ruleset fr = LoadShipped("core.rules-france");
            Assert.That(fr.PublicHolidays.Days.Count, Is.EqualTo(13));
            Assert.That(InYear(fr.PublicHolidays, 2026), Is.EqualTo(11), "Alsace-Moselle's two are kept only in that region");
            Assert.That(fr.PublicHolidays.On(Day(2026, 5, 25)).Name, Is.EqualTo("Whit Monday"));
            Assert.That(fr.PublicHolidays.On(Day(2026, 7, 14)).Festival, Is.True);

            using Ruleset def = LoadShipped("core.rules");
            Assert.That(def.PublicHolidays, Is.Null, "the default ruleset keeps the game's New Year's Day");

            const string source = "return { id = \"x\", public_holidays = { { name = \"M\", month = 5, weekday = \"monday\", week = -1 } } }";
            using Ruleset mod = Ruleset.FromSource("a.mod", source, "r.lua", Clock());
            Assert.That(mod.PublicHolidays.IsHoliday(Day(2026, 5, 25)), Is.True);
            Assert.Throws<ScriptException>(() => Ruleset.FromSource("a.mod",
                "return { id = \"x\", public_holidays = { { name = \"M\", date = \"02-30\" } } }", "r.lua", Clock()));
        }

        [Test]
        public void ARulesetReadsSubstituteLunarAndRegionalHolidays()
        {
            int Day(int y, int m, int d) => (int)GameCalendar.DaysFromCivil(y, m, d);
            const string source = "return { id = \"x\", holiday_regions = { \"Lisbon\" }, public_holidays = {"
                + " { name = \"A\", date = \"12-25\", substitute = \"next_monday\" },"
                + " { name = \"B\", chinese_new_year = 0 },"
                + " { name = \"C\", islamic = \"10-01\" },"
                + " { name = \"D\", date = \"06-13\", region = \"Lisbon\" },"
                + " { name = \"E\", date = \"06-24\", region = \"Porto\" } } }";
            using Ruleset mod = Ruleset.FromSource("a.mod", source, "r.lua", Clock());
            Core.People.PublicHolidayCalendar c = mod.PublicHolidays;
            Assert.That(c.On(Day(2027, 12, 27)).Name, Is.EqualTo("A"), "Christmas on a Saturday moves to Monday");
            Assert.That(c.On(Day(2024, 2, 10)).Name, Is.EqualTo("B"));
            Assert.That(c.On(Day(2024, 4, 10)).Name, Is.EqualTo("C"));
            Assert.That(c.IsHoliday(Day(2026, 6, 13)), Is.True, "the city lies in Lisbon");
            Assert.That(c.IsHoliday(Day(2026, 6, 24)), Is.False, "and not in Porto");
            Assert.Throws<ScriptException>(() => Ruleset.FromSource("a.mod",
                "return { id = \"x\", public_holidays = { { name = \"M\", date = \"12-25\", substitute = \"later\" } } }", "r.lua", Clock()));
            Assert.Throws<ScriptException>(() => Ruleset.FromSource("a.mod",
                "return { id = \"x\", public_holidays = { { name = \"M\", islamic = \"13-01\" } } }", "r.lua", Clock()));
        }

        [Test]
        public void PortugalClosesSchoolsForCarnivalEasterAndSummer()
        {
            using Ruleset pt = LoadShipped("core.rules-portugal");
            Assert.That(pt.SchoolCalendar.HasValue, Is.True);
            Core.People.SchoolCalendar c = pt.SchoolCalendar.Value;
            int Day(int y, int m, int d) => (int)GameCalendar.DaysFromCivil(y, m, d);
            Assert.That(c.IsSchoolHoliday(Day(2026, 2, 17)), Is.True, "Carnival Tuesday");
            Assert.That(c.IsSchoolHoliday(Day(2026, 2, 19)), Is.False);
            Assert.That(c.IsSchoolHoliday(Day(2026, 4, 2)), Is.True, "Easter");
            Assert.That(c.IsSchoolHoliday(Day(2026, 4, 14)), Is.False);
            Assert.That(c.IsSchoolHoliday(Day(2026, 6, 30)), Is.True);
            Assert.That(c.IsSchoolHoliday(Day(2026, 9, 15)), Is.False);
            Assert.That(c.IsSchoolHoliday(Day(2026, 12, 31)), Is.True);
            Assert.That(c.IsDayCareClosed(Day(2026, 8, 10)), Is.True);
            Assert.That(c.IsDayCareClosed(Day(2026, 7, 10)), Is.False);

            using Ruleset def = LoadShipped("core.rules");
            Assert.That(def.SchoolCalendar.HasValue, Is.False, "the default ruleset keeps the game's calendar");

            const string source = "return { id = \"x\", school_calendar = { holidays = { { from = \"13-01\", to = \"01-02\" } } } }";
            Assert.Throws<ScriptException>(() => Ruleset.FromSource("a.mod", source, "r.lua", Clock()));
        }

        [Test]
        public void PortugalBuildsMainLinesIberianAndHighSpeedStandard()
        {
            using Ruleset pt = LoadShipped("core.rules-portugal");
            Core.Rail.RailRules rail = Rules.RailRulesOf(pt);
            Assert.That(rail.Kind(Core.Rail.RailKind.Heavy).GaugeMm, Is.EqualTo(1668));
            Assert.That(rail.Kind(Core.Rail.RailKind.Commuter).GaugeMm, Is.EqualTo(1668));
            Assert.That(rail.Kind(Core.Rail.RailKind.HighSpeed).GaugeMm, Is.EqualTo(1435));
            Assert.That(rail.Kind(Core.Rail.RailKind.Commuter).OverheadSystems, Does.Contain(Core.Rail.PowerSystem.Dc1500V), "the Cascais line");
            Assert.That(rail.Kind(Core.Rail.RailKind.Metro).ThirdRailSystem, Is.EqualTo(Core.Rail.PowerSystem.Dc750V));
            Assert.That(rail.DualGauges, Is.EqualTo(new[] { (1668, 1435) }));
            Assert.That(rail.GaugesOf(Core.Rail.RailKind.Heavy), Does.Contain(1000), "the Linha do Vouga");
            Assert.That(rail.GaugesOf(Core.Rail.RailKind.HighSpeed), Has.No.Member(1000));
            Assert.That(rail.OwnerOf(Core.Rail.RailKind.HighSpeed), Is.EqualTo(Core.Transport.TransportOwner.State));
            Assert.That(rail.OwnerOf(Core.Rail.RailKind.Metro), Is.EqualTo(Core.Transport.TransportOwner.State));
            Assert.That(Core.Rail.RailPresets.DefaultId(Core.Rail.RailKind.Heavy, 2, Core.Rail.Electrification.Overhead, rail),
                Is.EqualTo("core.rail.heavy-double-overhead-25kv-50hz-iberian"));

            using Ruleset def = LoadShipped("core.rules");
            Core.Rail.RailRules europe = Rules.RailRulesOf(def);
            Assert.That(europe.Kind(Core.Rail.RailKind.Heavy).GaugeMm, Is.EqualTo(1435));
            Assert.That(europe.Kind(Core.Rail.RailKind.Heavy).OverheadSystems.Length, Is.EqualTo(4));
            Assert.That(europe.OwnerOf(Core.Rail.RailKind.Commuter), Is.EqualTo(Core.Transport.TransportOwner.State));
            Assert.That(europe.OwnerOf(Core.Rail.RailKind.LightRail), Is.EqualTo(Core.Transport.TransportOwner.Municipal));
        }

        [Test]
        public void RulesetsSetChargingTariffsAndElectricCarShares()
        {
            using Ruleset pt = LoadShipped("core.rules-portugal");
            Assert.That(pt.TransportFacilities.AcChargingFeePerKwhCents, Is.EqualTo(30));
            Assert.That(pt.TransportFacilities.DcChargingFeePerKwhCents, Is.EqualTo(50));
            Assert.That(pt.TransportFacilities.EvSharePercent, Is.EqualTo(6));

            using Ruleset def = LoadShipped("core.rules");
            Assert.That(def.TransportFacilities.AcChargingFeePerKwhCents, Is.EqualTo(35));
            Assert.That(def.TransportFacilities.DcChargingFeePerKwhCents, Is.EqualTo(55));
            Assert.That(def.TransportFacilities.EvSharePercent, Is.EqualTo(10));
            Assert.That(def.TransportFacilities.HomeChargerPercent, Is.EqualTo(60));
            Assert.That(def.TransportFacilities.WorkChargerPercent, Is.EqualTo(25));
        }

        [Test]
        public void PortugalElectsACamaraAndAnAssembleiaByDHondt()
        {
            using Ruleset pt = LoadShipped("core.rules-portugal");
            Assert.That(pt.FullId, Is.EqualTo("core.rules-portugal/portugal"));
            Assert.That(pt.Country, Is.EqualTo("PT"));
            Assert.That(pt.ElectionTermYears, Is.EqualTo(4));
            Assert.That(pt.Elections.MaxConsecutiveTerms, Is.EqualTo(3));
            Assert.That(pt.Elections.MayorFrom, Is.EqualTo("camara"));
            Assert.That(pt.Body("camara").Method, Is.EqualTo(SeatMethod.DHondt));
            Assert.That(pt.Body("camara").TieBreak, Is.EqualTo(SeatTieBreak.FewerVotes));

            SimClock clock = Clock();
            Assert.That(pt.SeatsFor("camara", 8_000, "Alvito", clock), Is.EqualTo(5));
            Assert.That(pt.SeatsFor("camara", 30_000, "Tomar", clock), Is.EqualTo(7));
            Assert.That(pt.SeatsFor("camara", 75_000, "Viseu", clock), Is.EqualTo(9));
            Assert.That(pt.SeatsFor("camara", 100_000, "Braga", clock), Is.EqualTo(11));
            Assert.That(pt.SeatsFor("camara", 480_000, "Lisboa", clock), Is.EqualTo(17));
            Assert.That(pt.SeatsFor("camara", 210_000, "Porto", clock), Is.EqualTo(13));
            Assert.That(pt.SeatsFor("assembleia", 30_000, "Tomar", clock), Is.EqualTo(21));

            Assert.That(pt.AllocateSeats("camara", new long[] { 6_100, 4_400, 1_500 }, 7, 1), Is.EqualTo(new[] { 4, 2, 1 }));
        }

        [Test]
        public void PortugueseElectionsFallOnTheFirstSundayFrom22September()
        {
            using Ruleset pt = LoadShipped("core.rules-portugal");
            CalendarDate next = pt.Elections.NextElection(new CalendarDate(2026, 1, 1), 2026);
            Assert.That(next.Year, Is.EqualTo(2029), "four years after the 2025 elections");
            var expected = new DateTime(2029, 9, 22);
            while (expected.DayOfWeek != DayOfWeek.Sunday)
            {
                expected = expected.AddDays(1);
            }

            Assert.That((next.Month, next.Day), Is.EqualTo((expected.Month, expected.Day)));
            Assert.That(pt.Elections.NextElection(new CalendarDate(2029, 12, 1), 2026).Year, Is.EqualTo(2033), "after this term's election, the next one");
            Assert.That(pt.Elections.ElectionDay(2025), Is.EqualTo(new CalendarDate(2025, 9, 28)));
        }

        [Test]
        public void PortugalSaysWhatNeedsAVote()
        {
            using Ruleset pt = LoadShipped("core.rules-portugal");
            Assert.That(pt.ApprovalFor(PoliticalActions.Works, 10_000_000).By, Is.EqualTo(ApproverKind.Mayor), "100 000 € of works");
            ApprovalTier big = pt.ApprovalFor(PoliticalActions.Works, 20_000_000);
            Assert.That((big.By, big.BodyId), Is.EqualTo((ApproverKind.Body, "camara")), "200 000 € of works");
            Assert.That(pt.ApprovalFor(PoliticalActions.Budget).BodyId, Is.EqualTo("assembleia"));
            Assert.That(pt.ApprovalFor(PoliticalActions.TaxRate).BodyId, Is.EqualTo("assembleia"));
            ApprovalTier plan = pt.ApprovalFor(PoliticalActions.LandUsePlanChange);
            Assert.That(plan.ConsultationDays, Is.EqualTo(30));
            Assert.That(plan.StateOpinion, Is.True);
            Assert.That(pt.ApprovalFor(PoliticalActions.ContestedProject).ReferendumAllowed, Is.True);
            Assert.That(pt.ApprovalFor(PoliticalActions.Merger).By, Is.EqualTo(ApproverKind.State));
            Assert.That(pt.ApprovalFor(PoliticalActions.SellLand, 50_000_000).BodyId, Is.EqualTo("camara"));
            Assert.That(pt.ApprovalFor(PoliticalActions.SellLand, 100_000_000).BodyId, Is.EqualTo("assembleia"));
            Assert.That(pt.ApprovalFor("paint_the_town_hall").By, Is.EqualTo(ApproverKind.Mayor), "unknown decisions are the mayor's");
        }

        [Test]
        public void PortugalSetsSomeTaxesLocallyAndTheStateTheRest()
        {
            using Ruleset pt = LoadShipped("core.rules-portugal");
            TaxRule imi = pt.Tax("imi_urban");
            Assert.That((imi.MinRateBp, imi.MaxRateBp, imi.MunicipalitySetsRate), Is.EqualTo((30, 45, true)));
            Assert.That(pt.Tax("derrama").MaxRateBp, Is.EqualTo(150));
            Assert.That(pt.Tax("irs_participation").MaxRateBp, Is.EqualTo(500));
            Assert.That(pt.Tax("imt").SetBy, Is.EqualTo(GovernmentLevel.State));
            Assert.That(pt.Tax("imt").MunicipalShareBp, Is.EqualTo(10_000));
            Assert.That(pt.Tax("iva").MunicipalShareBp, Is.EqualTo(0));
            // Only god mode changes a state tax (state.taxes, issue #329): any rate unless the ruleset narrows it.
            Assert.That((pt.Tax("iva").DefaultRateBp, pt.Tax("iva").MinRateBp, pt.Tax("iva").MaxRateBp), Is.EqualTo((2300, 0, 10_000)));
            Assert.That(pt.Tax("iva").DefaultRateBp, Is.EqualTo(2300));

            SimClock clock = Clock();
            // IMT on a 200 000 € own home: 200 000 x 7 % - 10 022.42 = 3 977.58 €.
            Assert.That(pt.TaxDue("imt", 20_000_000, 650, clock, new Dictionary<string, object> { ["use"] = "own_home" }), Is.EqualTo(354_204), "2026 table: 7 % less 10 457.96");
            Assert.That(pt.TaxDue("imt", 9_000_000, 650, clock, new Dictionary<string, object> { ["use"] = "own_home" }), Is.EqualTo(0), "below the exempt limit");
            Assert.That(pt.TaxDue("imt", 10_000_000, 650, clock, new Dictionary<string, object> { ["use"] = "other_urban" }), Is.EqualTo(650_000));
            // A home that is not the buyer's own: Tabela III (1 % from the first euro), not the 6.5 % of other urban property (issue #588).
            Assert.That(pt.TaxDue("imt", 20_000_000, 650, clock, new Dictionary<string, object> { ["use"] = "home" }), Is.EqualTo(460_550));
            Assert.That(pt.TaxDue("imt", 9_000_000, 650, clock, new Dictionary<string, object> { ["use"] = "home" }), Is.EqualTo(90_000));
            // IMI: 150 000 € at 0.3 % = 450 €, less 70 € for two dependants.
            var family = new Dictionary<string, object> { ["own_home"] = true, ["dependents"] = 2 };
            Assert.That(pt.TaxDue("imi_urban", 15_000_000, 30, clock, family), Is.EqualTo(38_000));
            Assert.That(pt.TaxDue("imi_urban", 15_000_000, 30, clock), Is.EqualTo(45_000));

            Assert.That(pt.Debt.LimitCents(new long[] { 10_000, 20_000, 30_000, 99_999_999 }), Is.EqualTo(30_000), "1.5 x the average of the last three years");
        }

        [Test]
        public void PortugalGivesHealthPoliceAndTheHighVoltageGridToTheState()
        {
            using Ruleset pt = LoadShipped("core.rules-portugal");
            Assert.That(pt.Service("health").Owner, Is.EqualTo(GovernmentLevel.State));
            Assert.That(pt.Service("health").PlayerBuilds, Is.False);
            Assert.That(pt.Service("police").Owner, Is.EqualTo(GovernmentLevel.State));
            Assert.That(pt.Service("police").PlayerBuilds, Is.True, "a municipal police is optional");
            Assert.That(pt.Service("police").MunicipalCostShareBp, Is.EqualTo(0));
            Assert.That(pt.Service("fire").Owner, Is.EqualTo(GovernmentLevel.Municipality));
            Assert.That(pt.Service("education_primary").Owner, Is.EqualTo(GovernmentLevel.Shared));
            Assert.That(pt.Service("something_new").Owner, Is.EqualTo(GovernmentLevel.Municipality));

            Assert.That(pt.NetworkOwner("power", "transmission"), Is.EqualTo(GovernmentLevel.State));
            Assert.That(pt.NetworkOwner("power", "high"), Is.EqualTo(GovernmentLevel.State));
            Assert.That(pt.NetworkOwner("power", "low"), Is.EqualTo(GovernmentLevel.Municipality));
            Assert.That(pt.NetworkOwner("rail", "heavy"), Is.EqualTo(GovernmentLevel.State));
            Assert.That(pt.NetworkOwner("waste", "treatment"), Is.EqualTo(GovernmentLevel.Intermunicipal));
            Assert.That(pt.NetworkOwner("teleporters", "any"), Is.EqualTo(GovernmentLevel.Municipality));
        }

        [Test]
        public void GodModeLetsThePlayerActAsTheCentralGovernment()
        {
            using Ruleset pt = LoadShipped("core.rules-portugal");
            Assert.That(pt.Service("health").PlayerBuilds, Is.False);
            Assert.That(pt.RoadClass("autoestrada").PlayerBuilds, Is.False);
            Assert.That(pt.RoadClass("em").PlayerBuilds, Is.True);
            Assert.That(pt.PlayerControlsNetwork("power", "transmission"), Is.False);
            Assert.That(pt.PlayerApprovalFor(PoliticalActions.Merger).By, Is.EqualTo(ApproverKind.State));

            Rules.SetGodMode(true);
            Assert.That(pt.Service("health").PlayerBuilds, Is.True);
            Assert.That(pt.Service("courts").PlayerBuilds, Is.True);
            Assert.That(pt.RoadClass("autoestrada").PlayerBuilds, Is.True);
            Assert.That(pt.PlayerControlsNetwork("power", "transmission"), Is.True);
            Assert.That(pt.PlayerControlsNetwork("gas", "distribution"), Is.False, "private assets are still bought on the market");
            Assert.That(pt.PlayerApprovalFor(PoliticalActions.Merger).By, Is.EqualTo(ApproverKind.Mayor));
            Assert.That(pt.PlayerApprovalFor(PoliticalActions.Budget).BodyId, Is.EqualTo("assembleia"), "local votes still apply");
            Assert.That(pt.ApprovalFor(PoliticalActions.Merger).By, Is.EqualTo(ApproverKind.State), "the ruleset's own data does not change");

            Rules.Clear();
            Assert.That(Rules.GodMode, Is.False, "god mode lasts one game");
        }

        [Test]
        public void PortugalFollowsThePortugueseRoadCode()
        {
            using Ruleset pt = LoadShipped("core.rules-portugal");
            TrafficRules t = pt.Traffic;
            Assert.That(t.Sides.Road, Is.EqualTo(TrafficSide.Right));
            Assert.That(t.Sides.HeavyRail, Is.EqualTo(TrafficSide.Left));
            Assert.That(t.JunctionPriority, Is.EqualTo(JunctionPriority.Right));
            Assert.That(t.RoundaboutPriority, Is.EqualTo(RoundaboutPriority.Circulating));
            Assert.That(t.TurnOnRed, Is.EqualTo(TurnOnRed.WhereSigned));
            Assert.That(t.BloodAlcoholLimitMgPerL, Is.EqualTo(500));
            Assert.That(t.NoviceBloodAlcoholLimitMgPerL, Is.EqualTo(200));

            RoadClassRule a = pt.RoadClass("autoestrada");
            Assert.That((a.Owner, a.SpeedLimitKmh, a.HeavySpeedLimitKmh), Is.EqualTo((GovernmentLevel.State, 120, 90)));
            Assert.That(a.MaxGradeBp, Is.EqualTo(400));
            Assert.That(a.MinCurveRadiusCm, Is.EqualTo(70_000));
            Assert.That(a.MinClearanceCm, Is.EqualTo(500));
            Assert.That(a.SpeedLimitCmPerS, Is.EqualTo(3333));
            Assert.That(pt.RoadClass("arruamento").MinCurveRadiusCm, Is.EqualTo(5_500), "from the radius table at 40 km/h");
            Assert.That(pt.RoadClass("zona_30").MinCurveRadiusCm, Is.EqualTo(2_500), "given on the class");
            Assert.That(pt.RoadClass("em").Owner, Is.EqualTo(GovernmentLevel.Municipality));

            // Road classes govern the game's own kinds of road: their grade and clearance limits.
            Assert.That(a.GameClass, Is.EqualTo("motorway"));
            var limits = Rules.RoadLimitsOf(pt);
            Assert.That(limits(Core.Roads.Lanes.RoadClass.Motorway), Is.EqualTo((0.04f, 5f)));
            Assert.That(limits(Core.Roads.Lanes.RoadClass.Local), Is.EqualTo((0.12f, 4.5f)), "arruamento");
            Assert.That(limits(Core.Roads.Lanes.RoadClass.Collector), Is.Null, "no class names collectors");
            try
            {
                Core.Roads.RoadEngineering.Set(limits);
                Assert.That(Core.Roads.RoadEngineering.MaxGrade(Core.Roads.Lanes.RoadClass.Collector), Is.EqualTo(0.12f), "the local street's");
                Assert.That(Core.Roads.RoadEngineering.MinClearance(Core.Roads.Lanes.RoadClass.Motorway), Is.EqualTo(5f));
            }
            finally
            {
                Core.Roads.RoadEngineering.Reset();
            }
        }

        [Test]
        public void FranceLoadsWithItsRoadCodePluZonesDebtRuleAndMajorityBonus()
        {
            using Ruleset fr = LoadShipped("core.rules-france");
            Assert.That(fr.FullId, Is.EqualTo("core.rules-france/france"));
            ElectedBody council = fr.Body("conseil_municipal");
            Assert.That((council.MajorityBonusBp, council.ThresholdBp, council.TieBreak), Is.EqualTo((5000, 500, SeatTieBreak.MoreVotes)));
            // 29 seats: 15 to the first list, 14 by D'Hondt among lists with 5 % (the last has 4 %).
            Assert.That(fr.AllocateSeats("conseil_municipal", new long[] { 5200, 3000, 1400, 400 }, 29, 1), Is.EqualTo(new[] { 23, 4, 2, 0 }));
            using (Ruleset pt = LoadShipped("core.rules-portugal"))
            {
                Assert.That(pt.Body("camara").MajorityBonusBp, Is.EqualTo(0), "no bonus unless asked for");
            }

            Assert.That(fr.Traffic.MinDrivingAge, Is.EqualTo(17));
            RoadClassRule a = fr.RoadClass("autoroute");
            Assert.That((a.Owner, a.SpeedLimitKmh, a.HeavySpeedLimitKmh, a.MinCurveRadiusCm, a.MinClearanceCm), Is.EqualTo((GovernmentLevel.State, 130, 90, 66_500L, 475L)));
            Assert.That(fr.RoadClass("rd").SpeedLimitKmh, Is.EqualTo(80));
            Assert.That(fr.RoadClass("rd").PlayerBuilds, Is.False, "the département's");
            Assert.That(fr.RoadClass("vc").PlayerBuilds, Is.True);
            Assert.That(fr.RoadClass("zone_rencontre").SpeedLimitKmh, Is.EqualTo(20));

            Assert.That(fr.LandUse("uc").MaxFloorAreaRatioMilli, Is.EqualTo(500));
            Assert.That(fr.LandUse("2au"), Is.Not.Null);
            Assert.That(fr.Tax("cfe_business").MaxRateBp, Is.EqualTo(75));
            Assert.That(fr.Debt.LimitCents(new long[] { 100_000, 100_000, 100_000 }), Is.EqualTo(180_000), "1.8 x a year's revenue");
            Assert.That(fr.Tunnels.EmergencyExitSpacing, Is.EqualTo(400f));
            Assert.That(fr.TransportFacilities.EvSharePercent, Is.EqualTo(4));
        }

        [Test]
        public void PortugalSetsItsOwnBuildingTimesRoadPricesAndTunnelRules()
        {
            Ruleset pt = LoadShipped("core.rules-portugal");

            // Construction: the RJUE licence first (issue #323), then the works; setbacks from the RGEU.
            Assert.That(pt.Construction.BaseDays, Is.EqualTo(50f));
            Assert.That(pt.Construction.DaysPer100m2, Is.EqualTo(1f));
            Assert.That(pt.Construction.DemolitionBaseDays, Is.EqualTo(21f));
            Core.Zoning.BuildingPermitRules licence = pt.Construction.Permits;
            Assert.That((licence.Days(150), licence.Days(2_000), licence.Days(10_000)), Is.EqualTo((120, 150, 200)), "the câmara's deadlines by floor area");
            Assert.That(licence.FeeCents(1_000), Is.EqualTo(8_000_00L), "taxas urbanísticas: 8 € a m²");
            Assert.That(licence.FeeCents(10), Is.EqualTo(150_00L), "at least 150 €");
            Assert.That(licence.Days(150) + pt.Construction.Days(2, 0, 150f), Is.EqualTo(232), "a house with its licence: about 7 months");
            Core.Zoning.ZoneRules houses = pt.LandUse("habitacional_baixa").Rules;
            Assert.That((houses.FrontSetback, houses.SideSetback, houses.RearSetback), Is.EqualTo((5f, 3f, 6f)));
            Assert.That(pt.LandUse("habitacional").Rules.RearSetback, Is.EqualTo(6f));

            // Road prices, kept with the bulk supply prices.
            Core.Roads.RoadCostRules costs = pt.RoadCosts;
            Assert.That(costs.StructurePerSquareMetreCents[(int)Core.Roads.Lanes.RoadClass.Motorway], Is.EqualTo(9_200));
            Assert.That(costs.StructurePerSquareMetreCents[(int)Core.Roads.Lanes.RoadClass.Local], Is.EqualTo(5_000));
            Assert.That(costs.SurfacePerSquareMetreCents[(int)Core.Roads.Lanes.Surface.Calcada], Is.EqualTo(6_000));
            Assert.That(costs.LinePerMetreCents[(Core.Networks.UtilityKind.Water, false)], Is.EqualTo(35_000));
            Assert.That(costs.ChargerCents[(int)Core.Transport.ChargerKind.DcFast], Is.EqualTo(3_000_000));
            Assert.That(costs.TreesUpkeepBp, Is.EqualTo(500));
            Assert.That((costs.BulkElectricityCentsPerKwh, costs.BulkWaterCentsPerM3, costs.BulkGasCentsPerKwh), Is.EqualTo((11L, 45L, 4L)));
            Assert.That((costs.TariffElectricityCentsPerKwh, costs.TariffElectricityStandingCents, costs.TariffWaterCentsPerM3, costs.TariffSewageCentsPerM3),
                Is.EqualTo((16L, 1_000L, 110L, 80L)));
            Assert.That((costs.TariffGasCentsPerKwh, costs.TariffHeatingCentsPerKwh), Is.EqualTo((10L, 12L)));
            Assert.That(pt.NetworkOwner("water", "bulk"), Is.EqualTo(GovernmentLevel.Intermunicipal));

            // Bridges and tunnels (Decreto-Lei 75/2006, directive 2004/54/EC).
            Assert.That(pt.Bridges.CostOf(Core.Roads.Bridges.BridgeType.Viaduct), Is.EqualTo(1_800.0));
            Assert.That(pt.Bridges.WaterPierCost, Is.EqualTo(750_000.0));
            Core.Underground.TunnelRules tunnels = pt.Tunnels;
            Assert.That(tunnels.MechanicalVentilationFrom, Is.EqualTo(1_000f));
            Assert.That((tunnels.EmergencyExitSpacing, tunnels.EmergencyStationSpacing, tunnels.LayBySpacing), Is.EqualTo((500f, 150f, 1_000f)));
            Assert.That(tunnels.FitOutPerMetreCents, Is.EqualTo(340_000));
            Assert.That(tunnels.UpkeepPerMetreYearCents, Is.EqualTo(12_000));

            // Activated, the game's systems use them.
            try
            {
                Rules.Activate(pt, false);
                Assert.That(Core.Roads.RoadCostRules.Current.StructurePerSquareMetreCents[(int)Core.Roads.Lanes.RoadClass.Motorway], Is.EqualTo(9_200));
                Assert.That(Core.Roads.RoadCostRules.Current.BulkWaterCentsPerM3, Is.EqualTo(45));
                Assert.That(Core.Underground.TunnelRules.Current.MechanicalVentilationFrom, Is.EqualTo(1_000f));
                Assert.That(Core.Roads.Bridges.BridgeRules.Current.CostOf(Core.Roads.Bridges.BridgeType.Viaduct), Is.EqualTo(1_800.0));
                Assert.That(Core.Zoning.ZoneCatalog.Construction.BaseDays, Is.EqualTo(50f));
                Assert.That(Core.Zoning.ZoneCatalog.Construction.Permits.Days(150), Is.EqualTo(120));
            }
            finally
            {
                Rules.Clear();
                Core.Roads.Bridges.BridgeRules.Current = null;   // Rules.Clear leaves the bridge rules
            }
        }

        [Test]
        public void PortugalRemindsTheAssemblyToSetImiInNovember()
        {
            using Ruleset pt = LoadShipped("core.rules-portugal");
            var commands = new List<ISimCommand>();
            pt.Sandbox.CommandSink = commands.Add;
            pt.RunCalendarHooks(DayStart(2026, 10, 1));
            Assert.That(commands, Is.Empty);
            pt.RunCalendarHooks(DayStart(2026, 11, 1));
            Assert.That(commands.Count, Is.EqualTo(1));
            Assert.That(((PostNotificationCommand)commands[0]).Title, Does.Contain("IMI"));
        }

        // ---- the default ruleset ----------------------------------------------

        [Test]
        public void DefaultRulesLetTheMunicipalityRunAndTaxEverything()
        {
            using Ruleset d = LoadShipped("core.rules");
            Assert.That(d.Taxes, Is.Not.Empty);
            Assert.That(d.Taxes.All(t => t.MunicipalitySetsRate && t.MunicipalShareBp == 10_000), Is.True);
            foreach (string s in new[] { "police", "fire", "health", "education_primary", "garbage", "parks" })
            {
                Assert.That(d.Service(s).Owner, Is.EqualTo(GovernmentLevel.Municipality), s);
            }

            Assert.That(d.NetworkOwner("power", "transmission"), Is.EqualTo(GovernmentLevel.State), "the very-high-voltage grid is national");
            Assert.That(d.NetworkOwner("power", "high"), Is.EqualTo(GovernmentLevel.Municipality));
            Assert.That(d.NetworkOwner("rail", "heavy"), Is.EqualTo(GovernmentLevel.State));
            Assert.That(d.RoadClass("motorway").Owner, Is.EqualTo(GovernmentLevel.State));
            Assert.That(d.Elections.Bodies.Select(b => b.Id), Is.EqualTo(new[] { "assembly" }));
            Assert.That(d.SeatsFor("assembly", 12_000, "Anytown", Clock()), Is.EqualTo(15));
            Assert.That(d.ApprovalFor(PoliticalActions.Loan, 50_000_000).By, Is.EqualTo(ApproverKind.Mayor));
            Assert.That(d.ApprovalFor(PoliticalActions.Loan, 500_000_000).BodyId, Is.EqualTo("assembly"));
            Assert.That(d.ApprovalFor(PoliticalActions.ServiceLevel).By, Is.EqualTo(ApproverKind.Mayor));
            Assert.That(d.LandUse("mixed_centre").OtherUseShareBp, Is.EqualTo(5_000));
            Assert.That(d.Debt.RevenueMultipleMilli, Is.EqualTo(2_000));
        }

        [Test]
        public void EveryShippedPackageResolvesAndItsScriptsLoad()
        {
            var errors = new List<string>();
            List<ModPackage> packages = ModPackage.OpenFolder(PackagesFolder, errors);
            Assert.That(errors, Is.Empty);
            try
            {
                ModResolution resolution = ModResolver.Resolve(packages, packages.Select(p => new ModRequest(p.Id)));
                Assert.That(resolution.Success, Is.True, string.Join("; ", resolution.Errors));
                List<Ruleset> rulesets = Ruleset.LoadAll(resolution.LoadOrder, Clock());
                List<Scenario> scenarios = Scenario.LoadAll(resolution.LoadOrder, Clock());
                try
                {
                    Assert.That(rulesets.Select(r => r.FullId), Is.SupersetOf(new[] { "core.rules/default", "core.rules-portugal/portugal" }));
                    Assert.That(scenarios.Select(s => s.FullId), Does.Contain("core.scenarios/river-town"));
                    foreach (Scenario s in scenarios)
                    {
                        Assert.That(rulesets.Select(r => r.FullId), Does.Contain(s.RulesetId), $"{s.FullId} imposes a ruleset that is shipped");
                    }
                }
                finally
                {
                    rulesets.ForEach(r => r.Dispose());
                    scenarios.ForEach(s => s.Dispose());
                }
            }
            finally
            {
                packages.ForEach(p => p.Dispose());
            }
        }

        // ---- scenarios and unlocks --------------------------------------------

        [Test]
        public void ScenarioUnlocksServicesAsTheTownGrows()
        {
            using Scenario s = LoadRiverTown();
            Assert.That(s.RulesetId, Is.EqualTo("core.rules-portugal/portugal"));
            Assert.That(s.StartMoneyCents, Is.EqualTo(200_000_000));
            Assert.That(s.LockedFeatures, Does.Contain("service.police").And.Contain("transport.bus"));

            long population = 400;
            RuleStats.Register("population", () => population);
            var unlocked = new HashSet<string>();
            RulesQueries.IsUnlocked = unlocked.Contains;
            List<string> Evaluate(SimClock clock)
            {
                List<string> ids = s.Evaluate(clock, _ => null).OfType<UnlockFeatureCommand>().Select(c => c.FeatureId).ToList();
                unlocked.UnionWith(ids);
                return ids;
            }

            Assert.That(Evaluate(DayStart(2026, 2, 1)), Is.Empty);
            population = 600;
            Assert.That(Evaluate(DayStart(2026, 2, 2)), Is.EqualTo(new[] { "service.parks" }));
            Assert.That(Evaluate(DayStart(2026, 2, 3)), Is.Empty, "unlocked once");

            population = 2_600;
            Assert.That(Evaluate(DayStart(2026, 2, 4)), Is.EquivalentTo(new[] { "service.fire", "service.police", "service.deathcare" }));
            population = 5_000;
            Assert.That(Evaluate(DayStart(2026, 2, 5)), Is.EqualTo(new[] { "service.education_secondary" }), "after the fire service");
            Assert.That(unlocked, Does.Not.Contain("transport.bus"), "needs 20 km of streets too, and nothing provides that yet");

            RuleStats.Register("road_length_m", () => 25_000);
            Assert.That(Evaluate(DayStart(2026, 2, 6)), Is.EqualTo(new[] { "transport.bus" }));
            RuleStats.Register("jobs", () => 2_000);
            Assert.That(Evaluate(DayStart(2027, 6, 1)), Is.Empty, "heavy industry waits for 2028");
            Assert.That(Evaluate(DayStart(2028, 1, 1)), Is.EqualTo(new[] { "zone.industria_pesada" }));
        }

        [Test]
        public void ScenarioObjectivesAreWonOrLost()
        {
            using (Scenario s = LoadRiverTown())
            {
                RuleStats.Register("population", () => 10_500);
                List<ObjectiveResultCommand> results = s.Evaluate(DayStart(2030, 1, 1), _ => null).OfType<ObjectiveResultCommand>().ToList();
                Assert.That(results.Select(r => r.ObjectiveId), Is.EquivalentTo(new[] { "town", "solvent" }));
                Assert.That(results.All(r => !r.Failed && r.OutcomeAfter == ScenarioOutcome.Won), Is.True);
            }

            using (Scenario s = LoadRiverTown())
            {
                RuleStats.Register("population", () => 9_000);
                List<ObjectiveResultCommand> results = s.Evaluate(DayStart(2036, 1, 2), _ => null).OfType<ObjectiveResultCommand>().ToList();
                ObjectiveResultCommand town = results.Single(r => r.ObjectiveId == "town");
                Assert.That(town.Failed, Is.True, "missed the 2036 deadline");
                Assert.That(town.OutcomeAfter, Is.EqualTo(ScenarioOutcome.Lost));
                Assert.That(results.Single(r => r.ObjectiveId == "solvent").Failed, Is.False, "optional objectives can still be met");
            }
        }

        [Test]
        public void UnlockStateLivesInTheSimulation()
        {
            using var world = new World("Rules test world");
            EntityManager em = world.EntityManager;
            em.CreateEntity(typeof(SimClock));
            Assert.That(RulesStateAccess.IsUnlocked(em, Features.Police), Is.True, "no rules state: sandbox");

            new BeginRulesCommand(UnlockMode.ScenarioUnlocks, new[] { Features.Police, Features.Metro }).Apply(em, 1);
            Assert.That(RulesStateAccess.IsUnlocked(em, Features.Police), Is.False);
            Assert.That(RulesStateAccess.IsUnlocked(em, Features.Fire), Is.True, "never locked");

            new UnlockFeatureCommand(Features.Police).Apply(em, 2);
            new UnlockFeatureCommand(Features.Police).Apply(em, 3);
            Assert.That(RulesStateAccess.IsUnlocked(em, Features.Police), Is.True);
            Assert.That(RulesStateAccess.IsUnlocked(em, Features.Metro), Is.False);
            Assert.That(RulesStateAccess.TryGet(em, out Entity e), Is.True);
            Assert.That(em.GetBuffer<UnlockedFeature>(e).Length, Is.EqualTo(1));

            new SetTaxRateCommand("imi_urban", 40, 30, 45).Apply(em, 4);
            new SetTaxRateCommand("imi_urban", 99, 30, 45).Apply(em, 5);
            Assert.That(RulesStateAccess.TaxRateBp(em, "imi_urban", 30), Is.EqualTo(40));
            Assert.That(RulesStateAccess.TaxRateBp(em, "derrama", 150), Is.EqualTo(150));

            new ObjectiveResultCommand("town", false, ScenarioOutcome.Won).Apply(em, 6);
            Assert.That(RulesStateAccess.State(em).Outcome, Is.EqualTo(ScenarioOutcome.Won));
            Assert.That(RulesStateAccess.HasObjective(em, "town", out bool failed) && !failed, Is.True);

            new BeginRulesCommand(UnlockMode.AllUnlocked).Apply(em, 7);
            Assert.That(RulesStateAccess.IsUnlocked(em, Features.Metro), Is.True);
        }

        [Test]
        public void StartingAScenarioImposesItsRulesetAndLocksItsFeatures()
        {
            var errors = new List<string>();
            Assert.That(GameContent.StartScenario(null, "core.scenarios/river-town", errors), Is.True, string.Join("; ", errors));
            Assert.That(Rules.Current.FullId, Is.EqualTo("core.rules-portugal/portugal"));
            Assert.That(Rules.ImposedByScenario, Is.True);
            Assert.That(Scenarios.Current.FullId, Is.EqualTo("core.scenarios/river-town"));
            Assert.That(CommandQueue.PendingCount, Is.EqualTo(1));

            Assert.That(GameContent.StartScenario(null, "core.scenarios/missing", errors), Is.False);
            Assert.That(errors.Last(), Does.Contain("missing"));
        }

        // ---- what scripts can do ------------------------------------------------

        [Test]
        public void ScriptsSetTaxesOnlyInsideTheRulesetsRange()
        {
            Rules.Activate(LoadShipped("core.rules-portugal"), false);
            var commands = new List<ISimCommand>();
            using var s = new LuaSandbox("test.mod") { CommandSink = commands.Add };
            s.Enter(Clock());
            s.Run("game.command('set_tax_rate', { tax = 'imi_urban', rate = 0.004 })", "ok");
            var set = (SetTaxRateCommand)commands.Single();
            Assert.That((set.TaxId, set.RateBp, set.MinRateBp, set.MaxRateBp), Is.EqualTo(("imi_urban", 40, 30, 45)));

            var e = Assert.Throws<ScriptException>(() => s.Run("game.command('set_tax_rate', { tax = 'imi_urban', rate = 0.005 })", "too high"));
            Assert.That(e.Message, Does.Contain("0.0045"));
            e = Assert.Throws<ScriptException>(() => s.Run("game.command('set_tax_rate', { tax = 'iva', rate = 0.1 })", "state tax"));
            Assert.That(e.Message, Does.Contain("set by the state"));
            Assert.Throws<ScriptException>(() => s.Run("game.command('post_notification', { title = 'x', importance = 'loud' })", "bad word"));
            s.Run("game.command('post_notification', { title = 'Hello', importance = 'warning', area = 'finance' })", "note");
            s.Run("game.command('unlock', { feature = 'service.police' })", "unlock");
            Assert.That(commands.Count, Is.EqualTo(3));
            Assert.That(((PostNotificationCommand)commands[1]).Importance, Is.EqualTo(Core.Notifications.Importance.Warning));
        }

        [Test]
        public void ScriptsReadStatisticsInScriptUnits()
        {
            using var s = new LuaSandbox("test.mod");
            s.Enter(Clock());
            Assert.That(s.Run("return game.stat('population'), game.has_stat('population')", "none")[0].Read<double>(), Is.EqualTo(0));
            RuleStats.Register("population", () => 1234);
            RuleStats.Register("money", StatUnit.MoneyCents, () => 150_050);
            RuleStats.Register("approval", StatUnit.ShareBp, () => 5_500);
            Lua.LuaValue[] r = s.Run("return game.stat('population'), game.has_stat('population'), game.stat('money'), game.stat('approval')", "some");
            Assert.That(r[0].Read<double>(), Is.EqualTo(1234));
            Assert.That(r[1].Read<bool>(), Is.True);
            Assert.That(r[2].Read<double>(), Is.EqualTo(1500.5));
            Assert.That(r[3].Read<double>(), Is.EqualTo(0.55));
            Assert.Throws<ScriptException>(() => s.Run("return game.stat('populaton')", "typo"));
            Assert.Throws<ArgumentException>(() => RuleStats.Register("money", StatUnit.Count, () => 1));

            RulesQueries.IsUnlocked = id => id == "service.fire";
            Assert.That(s.Run("return game.is_unlocked('service.fire'), game.is_unlocked('service.police')", "q")[1].Read<bool>(), Is.False);
        }

        [TestCase("return { id = 'x', elections = { bodies = {} } }", "at least one")]
        [TestCase("return { id = 'x', elections = { bodies = { { id = 'a', seats = 5 } }, mayor_from = 'b' } }", "mayor_from")]
        [TestCase("return { id = 'x', elections = { weekday = 'funday', bodies = { { id = 'a', seats = 5 } } } }", "weekday")]
        [TestCase("return { id = 'x', elections = { bodies = { { id = 'a', seats = { { up_to_electors = 10, seats = 3 } } } } } }", "last 'seats' bracket")]
        [TestCase("return { id = 'x', elections = { bodies = { { id = 'a', method = 'coin_toss', seats = 3 } } } }", "dhondt, sainte_lague")]
        [TestCase("return { id = 'x', approvals = { budget = { by = 'senate' } } }", "elected body")]
        [TestCase("return { id = 'x', approvals = { works = { { up_to = 10, by = 'mayor' }, { up_to = 5, by = 'assembly' }, { by = 'assembly' } } } }", "rise")]
        [TestCase("return { id = 'x', approvals = { works = { { up_to = 10, by = 'mayor' } } } }", "last tier")]
        [TestCase("return { id = 'x', services = { police = 'aliens' } }", "municipality, intermunicipal, state")]
        [TestCase("return { id = 'x', traffic = { road_classes = { { id = 'r', max_grade = 0.9 } } } }", "max_grade")]
        [TestCase("return { id = 'x', taxes = { { id = 't', min_rate = 0.2, max_rate = 0.1 } } }", "min_rate")]
        [TestCase("return { id = 'x', rail = { monorail = { } } }", "unknown entry 'monorail'")]
        [TestCase("return { id = 'x', rail = { heavy = { overhead = { '25 bananas' } } } }", "power systems")]
        [TestCase("return { id = 'x', rail = { heavy = { gauge = 'russian' } } }", "gauge name")]
        [TestCase("return { id = 'x', rail = { metro = { other_gauges = { 'bosnian' } } } }", "other_gauges")]
        [TestCase("return { id = 'x', rail = { dual_gauge = { 'standard' } } }", "dual_gauge")]
        public void BadRulesetsExplainWhatIsWrong(string source, string expected)
        {
            var e = Assert.Throws<ScriptException>(() => Ruleset.FromSource("a.mod", source, "r.lua", Clock()));
            Assert.That(e.Message, Does.Contain(expected));
        }

        [TestCase("return { id = 's', unlocks = { { feature = 'service.police' } } }", "needs a condition")]
        [TestCase("return { id = 's', unlocks = { { feature = 'service.police', at_least = { populace = 3 } } } }", "unknown statistic")]
        [TestCase("return { id = 's', unlocks = { { feature = 'a', after = { 'b' }, at_least = { population = 1 } } } }", "never locks")]
        [TestCase("return { id = 's', objectives = { { id = 'o', at_least = { population = 1 }, by = { year = 2030, month = 2, day = 30 } } } }", "'day'")]
        [TestCase("return { id = 's', continue_with = 'freeplay' }", "continue_with")]
        public void BadScenariosExplainWhatIsWrong(string source, string expected)
        {
            var e = Assert.Throws<ScriptException>(() => Scenario.FromSource("a.mod", source, "s.lua", Clock()));
            Assert.That(e.Message, Does.Contain(expected));
        }

        // ---- #86: keep playing or stop when the scenario ends --------------------

        [Test]
        public void ScenariosSayWhetherPlayingOnIsASandbox()
        {
            using (Scenario s = Scenario.FromSource("a.mod", "return { id = 's' }", "s.lua", Clock()))
            {
                Assert.That(s.ContinueWith, Is.EqualTo(ScenarioContinuation.ScenarioRules), "default: the scenario's rules stay");
            }

            using (Scenario s = Scenario.FromSource("a.mod", "return { id = 's', continue_with = 'sandbox' }", "s.lua", Clock()))
            {
                Assert.That(s.ContinueWith, Is.EqualTo(ScenarioContinuation.Sandbox));
            }
        }

        [Test]
        public void PlayingOnAfterTheScenarioEndsIsRecordedOnce()
        {
            using var world = new World("Scenario end test world");
            EntityManager em = world.EntityManager;
            em.CreateEntity(typeof(SimClock));
            new BeginRulesCommand(UnlockMode.ScenarioUnlocks, new[] { Features.Metro }).Apply(em, 1);

            new PlayOnAfterScenarioCommand(UnlockMode.AllUnlocked).Apply(em, 2);
            Assert.That(RulesStateAccess.State(em).PlayingOn, Is.False, "nothing to play on from while the scenario runs");
            Assert.That(RulesStateAccess.IsUnlocked(em, Features.Metro), Is.False);

            new ObjectiveResultCommand("town", false, ScenarioOutcome.Won).Apply(em, 3);
            Assert.That(ScenarioEnd.ShouldAsk(RulesStateAccess.State(em).Outcome, RulesStateAccess.State(em).PlayingOn), Is.True);

            new PlayOnAfterScenarioCommand(UnlockMode.ScenarioUnlocks).Apply(em, 4);
            Assert.That(RulesStateAccess.State(em).PlayingOn, Is.True);
            Assert.That(RulesStateAccess.State(em).Outcome, Is.EqualTo(ScenarioOutcome.Won), "the outcome stays");
            Assert.That(RulesStateAccess.IsUnlocked(em, Features.Metro), Is.False, "the scenario's rules stay");

            new PlayOnAfterScenarioCommand(UnlockMode.AllUnlocked).Apply(em, 5);
            Assert.That(RulesStateAccess.IsUnlocked(em, Features.Metro), Is.False, "the choice is made once");
        }

        [Test]
        public void ScriptAuthorDocsCoverEveryCommandAndStatistic()
        {
            string doc = File.ReadAllText(Path.Combine(Application.dataPath, "..", "docs", "RULESETS.md"));
            foreach (string name in ScriptCommands.Names)
            {
                Assert.That(doc, Does.Contain($"`{name}`"), $"docs/RULESETS.md must describe the script command {name}");
            }

            foreach (string stat in RuleStats.Known.Keys)
            {
                Assert.That(doc, Does.Contain($"`{stat}`"), $"docs/RULESETS.md must list the statistic {stat}");
            }

            foreach (string action in PoliticalActions.All)
            {
                Assert.That(doc, Does.Contain($"`{action}`"), $"docs/RULESETS.md must list the decision {action}");
            }
        }
    }
}
