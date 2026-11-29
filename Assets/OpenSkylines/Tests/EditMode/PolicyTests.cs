using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Politics.Policies;

namespace OpenSkylines.Tests
{
    /// <summary>Policies (issues #318 and #319): definitions, what is in force, what it means for the mechanisms and for opinion.</summary>
    public class PolicyTests
    {
        static PolicyCatalog Catalog => PolicyCatalog.WithDefaults();

        // ---------------------------------------------------------------- the first set

        [Test]
        public void TheFirstSetIsWhatTheMechanismsCanCarryOut()
        {
            List<PolicyDefinition> all = PolicyDefaults.All();
            Assert.That(all.Select(d => d.Id).Distinct().Count(), Is.EqualTo(all.Count));
            Assert.That(all.Select(d => d.Mechanism), Is.EquivalentTo(new[]
            {
                PolicyMechanism.SpeedLimit, PolicyMechanism.ParkingCharge, PolicyMechanism.ParkingTimeLimit, PolicyMechanism.ResidentsParking,
                PolicyMechanism.PropertyTax, PolicyMechanism.LorryBan, PolicyMechanism.LowTraffic,
                PolicyMechanism.RideHailCap, PolicyMechanism.RideHailLevy, PolicyMechanism.AutonomousVehicles, PolicyMechanism.CarShareLicence, PolicyMechanism.CarShareZone,
            }));
            foreach (PolicyDefinition d in all)
            {
                MechanismLimits limits = PolicyDefaults.LimitsOf(d.Mechanism);
                Assert.That(d.Scopes & ~limits.Scopes, Is.EqualTo(PolicyScopes.None), d.Id);
                Assert.That(d.Value.Has, Is.EqualTo(limits.NeedsValue), d.Id);
                Assert.That(d.Value.Min, Is.GreaterThanOrEqualTo(limits.Min), d.Id);
                Assert.That(d.Value.Max, Is.LessThanOrEqualTo(limits.Max), d.Id);
                Assert.That(d.InRange(d.DefaultValue), Is.True, d.Id);
                Assert.That(d.ResidentImpactBp.Any(bp => bp != 0), Is.True, d.Id + " is felt by someone");
                Assert.That(string.IsNullOrEmpty(d.Name), Is.False, d.Id);
            }

            Assert.That(Catalog.Find(PolicyDefaults.DistrictPropertyTax).Decision, Is.EqualTo(Decisions.TaxRate));
            Assert.That(Catalog.Find(PolicyDefaults.ParkingCharges).Decision, Is.EqualTo(Decisions.Fees));
            Assert.That(Catalog.Find(PolicyDefaults.SpeedLimit).Decision, Is.EqualTo(Decisions.Policy));
        }

        [Test]
        public void ScopesSayWhereAPolicyMayBe()
        {
            PolicyDefinition speed = Catalog.Find(PolicyDefaults.SpeedLimit);
            PolicyDefinition lorries = Catalog.Find(PolicyDefaults.LorryBan);
            Assert.That(speed.Allows(0), Is.True);
            Assert.That(speed.Allows(3), Is.True);
            Assert.That(lorries.Allows(0), Is.False, "a heavy-traffic ban is a district's");
            Assert.That(lorries.Allows(3), Is.True);
        }

        [Test]
        public void ValuesReadAsThePlayerReadsThem()
        {
            PolicyCatalog c = Catalog;
            Assert.That(c.Find(PolicyDefaults.SpeedLimit).ValueText(30), Is.EqualTo("30 km/h"));
            // Charges are held in cents and shown in the ruleset's currency (#772); without one, bare.
            Core.Setup.Currency before = Core.Setup.Currency.Current;
            try
            {
                Core.Setup.Currency.Current = Core.Setup.Currency.None;
                Assert.That(c.Find(PolicyDefaults.ParkingCharges).ValueText(150), Is.EqualTo("1.50/h"));
                Core.Setup.Currency.Current = Core.Setup.Currency.Create("EUR", "€", "{amount} {symbol}");
                Assert.That(c.Find(PolicyDefaults.ParkingCharges).ValueText(150), Is.EqualTo("1.50 €/h"));
                Assert.That(c.Find(PolicyDefaults.RideHailLevy).ValueText(100), Is.EqualTo("1.00 €/trip"));
                Assert.That(c.Find(PolicyDefaults.CarShareLicence).ValueText(30_000), Is.EqualTo("300 €/car/yr"));
            }
            finally
            {
                Core.Setup.Currency.Current = before;
            }

            Assert.That(c.Find(PolicyDefaults.DistrictPropertyTax).ValueText(10), Is.EqualTo("+10 %"));
            Assert.That(c.Find(PolicyDefaults.DistrictPropertyTax).ValueText(-20), Is.EqualTo("-20 %"));
            Assert.That(c.Find(PolicyDefaults.LorryBan).ValueText(2), Is.EqualTo("No lorries"));
        }

        [Test]
        public void EffectsScaleWithTheDistanceFromNeutral()
        {
            PolicyDefinition speed = Catalog.Find(PolicyDefaults.SpeedLimit); // default 30, neutral 50
            Assert.That(speed.EffectScaleBp(30), Is.EqualTo(10_000));
            Assert.That(speed.EffectScaleBp(40), Is.EqualTo(5_000));
            Assert.That(speed.EffectScaleBp(20), Is.EqualTo(15_000));
            Assert.That(speed.EffectScaleBp(50), Is.EqualTo(0));
            PolicyDefinition tax = Catalog.Find(PolicyDefaults.DistrictPropertyTax); // default +10, neutral 0
            Assert.That(tax.EffectScaleBp(-10), Is.EqualTo(-10_000), "a cut is felt the other way");
            Assert.That(tax.EffectScaleBp(50), Is.EqualTo(20_000), "at most twice as strong");
            Assert.That(Catalog.Find(PolicyDefaults.LorryBan).EffectScaleBp(2), Is.EqualTo(10_000), "choices are felt as given");
        }

        // ---------------------------------------------------------------- what is in force

        [Test]
        public void ADistrictsOwnEntryHoldsThereOverTheCityWideOne()
        {
            var book = new PolicyBook();
            Assert.That(book.Enact(PolicyDefaults.SpeedLimit, 0, 40, 10), Is.True);
            Assert.That(book.Enact(PolicyDefaults.SpeedLimit, 2, 20, 11), Is.True);
            Assert.That(book.Enact(PolicyDefaults.SpeedLimit, 2, 20, 12), Is.False, "the same value changes nothing");

            Assert.That(book.At(PolicyDefaults.SpeedLimit, 2, out PolicyInForce here), Is.True);
            Assert.That(here.Value, Is.EqualTo(20));
            Assert.That(book.At(PolicyDefaults.SpeedLimit, 5, out PolicyInForce elsewhere), Is.True);
            Assert.That(elsewhere.Value, Is.EqualTo(40));
            Assert.That(book.At(PolicyDefaults.SpeedLimit, 0, out PolicyInForce outside), Is.True);
            Assert.That(outside.CityWide, Is.True);

            Assert.That(PolicyEffects.SpeedCapKmh(book, Catalog, 2), Is.EqualTo(20));
            Assert.That(PolicyEffects.SpeedCapKmh(book, Catalog, 5), Is.EqualTo(40));

            Assert.That(book.Repeal(PolicyDefaults.SpeedLimit, 0), Is.True);
            Assert.That(PolicyEffects.SpeedCapKmh(book, Catalog, 5), Is.EqualTo(0));
            Assert.That(book.Repeal(PolicyDefaults.SpeedLimit, 0), Is.False);
        }

        [Test]
        public void TheBookIsKeptInOrderWhateverTheOrderOfEnacting()
        {
            var a = new PolicyBook();
            a.Enact("b", 3, 1, 0);
            a.Enact("a", 7, 1, 0);
            a.Enact("b", 1, 1, 0);
            var b = new PolicyBook();
            b.Enact("b", 1, 1, 0);
            b.Enact("a", 7, 1, 0);
            b.Enact("b", 3, 1, 0);
            Assert.That(Bytes(a), Is.EqualTo(Bytes(b)));
            Assert.That(a.All.Select(p => p.Id + p.District), Is.EqualTo(new[] { "a7", "b1", "b3" }));
        }

        [Test]
        public void TheBookSurvivesASaveAndForgetsPoliciesNoPackageDefines()
        {
            var book = new PolicyBook();
            book.Enact(PolicyDefaults.LowTraffic, 4, 2, 100);
            book.Enact("gone.mod/policy", 0, 0, 101);
            book.Enact(PolicyDefaults.SpeedLimit, 0, 30, 102);
            book.SetFilters(4, new[] { new PolicyFilter(99, true), new PolicyFilter(12, false) });

            var read = new PolicyBook();
            var warnings = new List<string>();
            using (var r = new BinaryReader(new MemoryStream(Bytes(book))))
            {
                read.Read(r, PolicyBook.SaveVersion, Catalog.Contains, warnings);
            }

            Assert.That(read.Count, Is.EqualTo(2));
            Assert.That(read.TryGet(PolicyDefaults.LowTraffic, 4, out PolicyInForce ltn), Is.True);
            Assert.That(ltn.Value, Is.EqualTo(2));
            Assert.That(ltn.SinceDay, Is.EqualTo(100));
            Assert.That(read.FiltersOf(4), Is.EqualTo(new[] { new PolicyFilter(12, false), new PolicyFilter(99, true) }));
            Assert.That(warnings.Count, Is.EqualTo(1));
            Assert.That(warnings[0], Does.Contain("gone.mod/policy"));
        }

        [Test]
        public void ADeletedDistrictTakesItsPoliciesWithIt()
        {
            var book = new PolicyBook();
            book.Enact(PolicyDefaults.LorryBan, 3, 1, 0);
            book.Enact(PolicyDefaults.ParkingCharges, 3, 150, 0);
            book.Enact(PolicyDefaults.ParkingCharges, 4, 150, 0);
            book.SetFilters(3, new[] { new PolicyFilter(1, true) });
            Assert.That(book.RemoveDistrict(3), Is.EqualTo(new[] { PolicyDefaults.LorryBan, PolicyDefaults.ParkingCharges }));
            Assert.That(book.Count, Is.EqualTo(1));
            Assert.That(book.FiltersOf(3).Count, Is.EqualTo(0));
            Assert.That(PolicyEffects.LorryBan(book, Catalog, 3), Is.EqualTo(0), "a new district with the same number starts clean");
        }

        // ---------------------------------------------------------------- the mechanisms

        [Test]
        public void SpeedLimitsOnlyEverLowerLocalStreets()
        {
            Assert.That(PolicyEffects.CappedLimit(50 / 3.6f, 30), Is.EqualTo(30 / 3.6f).Within(1e-4));
            Assert.That(PolicyEffects.CappedLimit(20 / 3.6f, 30), Is.EqualTo(20 / 3.6f).Within(1e-4), "never raised");
            Assert.That(PolicyEffects.CappedLimit(50 / 3.6f, 0), Is.EqualTo(50 / 3.6f).Within(1e-4), "no policy, no change");
            Assert.That(PolicyEffects.SpeedCapApplies(Core.Roads.Lanes.RoadClass.Local), Is.True);
            Assert.That(PolicyEffects.SpeedCapApplies(Core.Roads.Lanes.RoadClass.Collector), Is.True);
            Assert.That(PolicyEffects.SpeedCapApplies(Core.Roads.Lanes.RoadClass.Arterial), Is.False);
            Assert.That(PolicyEffects.SpeedCapApplies(Core.Roads.Lanes.RoadClass.Motorway), Is.False);
        }

        [Test]
        public void TheSpeedStampFollowsSpeedPoliciesAndDistrictsOnlyWhenTheyMatter()
        {
            var book = new PolicyBook();
            ulong none = PolicyEffects.SpeedCapStamp(book, Catalog, 1);
            book.Enact(PolicyDefaults.LorryBan, 2, 1, 0);
            Assert.That(PolicyEffects.SpeedCapStamp(book, Catalog, 1), Is.EqualTo(none), "other policies do not rebuild the lanes for speed");
            book.Enact(PolicyDefaults.SpeedLimit, 0, 30, 0);
            ulong city = PolicyEffects.SpeedCapStamp(book, Catalog, 1);
            Assert.That(city, Is.Not.EqualTo(none));
            Assert.That(PolicyEffects.SpeedCapStamp(book, Catalog, 2), Is.EqualTo(city), "repainting districts does not matter to a city-wide limit");
            book.Enact(PolicyDefaults.SpeedLimit, 2, 20, 0);
            Assert.That(PolicyEffects.SpeedCapStamp(book, Catalog, 2), Is.Not.EqualTo(PolicyEffects.SpeedCapStamp(book, Catalog, 1)));
        }

        [Test]
        public void PropertyTaxByDistrictKeepsToTheLegalRange()
        {
            var book = new PolicyBook();
            book.Enact(PolicyDefaults.DistrictPropertyTax, 2, 20, 0);
            var zones = new PolicyTaxZones(at => at.X > 0 ? (byte)2 : (byte)0, () => book, () => Catalog);
            var tax = new TaxRate { Id = "property", RateBp = 50, MinRateBp = 30, MaxRateBp = 55 };
            Assert.That(zones.PropertyRateBp(tax, new MapPoint(10, 0)), Is.EqualTo(55), "50 + 20 % is 60, above the most the law allows");
            Assert.That(zones.PropertyRateBp(tax, new MapPoint(-10, 0)), Is.EqualTo(50), "outside the district, the town's rate");
            book.Enact(PolicyDefaults.DistrictPropertyTax, 2, -10, 1);
            Assert.That(zones.PropertyRateBp(tax, new MapPoint(10, 0)), Is.EqualTo(45));
            tax.SetByState = true;
            Assert.That(zones.PropertyRateBp(tax, new MapPoint(10, 0)), Is.EqualTo(50), "the state's taxes are not the town's to change");
            Assert.That(PolicyEffects.AdjustedRateBp(40, 0, 0, 50), Is.EqualTo(60), "no range given: only kept above zero");
            Assert.That(PolicyEffects.AdjustedRateBp(40, 35, 80, -50), Is.EqualTo(35));
        }

        [Test]
        public void ParkingAndBansReadTheStrictestInForce()
        {
            var book = new PolicyBook();
            Assert.That(PolicyEffects.ParkingChargeCents(book, Catalog, 1), Is.Null);
            book.Enact(PolicyDefaults.ParkingCharges, 1, 200, 0);
            book.Enact(PolicyDefaults.ParkingTimeLimit, 1, 90, 0);
            book.Enact(PolicyDefaults.ResidentsParking, 1, 2, 0);
            book.Enact(PolicyDefaults.LorryBan, 1, 2, 0);
            book.Enact(PolicyDefaults.LowTraffic, 1, 1, 0);
            Assert.That(PolicyEffects.ParkingChargeCents(book, Catalog, 1), Is.EqualTo(200));
            Assert.That(PolicyEffects.ParkingTimeLimitMinutes(book, Catalog, 1), Is.EqualTo(90));
            Assert.That(PolicyEffects.ResidentsParking(book, Catalog, 1), Is.EqualTo(2));
            Assert.That(PolicyEffects.LorryBan(book, Catalog, 1), Is.EqualTo(2));
            Assert.That(PolicyEffects.LowTraffic(book, Catalog, 1), Is.EqualTo(1));
            Assert.That(PolicyEffects.LorryBan(book, Catalog, 2), Is.EqualTo(0));
        }

        // ---------------------------------------------------------------- opinion

        sealed class Households : IVoterDirectory
        {
            public readonly List<VoterHousehold> All = new List<VoterHousehold>();
            public void GetVoters(List<VoterHousehold> into)
            {
                into.Clear();
                into.AddRange(All);
            }
        }

        static VoterHousehold Household(int id, int x) => new VoterHousehold
        {
            Id = id,
            Home = new MapPoint(x, 0),
            Electors = 2,
            AgeYears = 40,
            MonthlyIncomeCents = 250_000,
            Education = 2,
            CommuteMinutes = 25,
            HousingCostShareBp = 3_000,
            ServiceAccessBp = 5_000,
            PollutionBp = 3_000,
            NoiseBp = 4_000,
            CrimeBp = 1_500,
        };

        [Test]
        public void ResidentsFeelThePoliciesWhereTheyLive()
        {
            var book = new PolicyBook();
            book.Enact(PolicyDefaults.LowTraffic, 1, 1, 0);
            var policies = new PolicyOpinion(at => at.X > 0 ? (byte)1 : (byte)0, () => book, () => Catalog);
            var homes = new Households();
            homes.All.Add(Household(1, 100)); // in the district
            homes.All.Add(Household(2, -100)); // outside it, the same life
            var electorate = new Electorate(7);
            electorate.Refresh(homes, 0, policies);

            electorate.TryGet(1, out HouseholdOpinion inside);
            electorate.TryGet(2, out HouseholdOpinion outside);
            int noise = (int)Topic.Noise, commute = (int)Topic.Commute;
            Assert.That(inside.Satisfaction[noise] - outside.Satisfaction[noise], Is.EqualTo(1_200), "quieter streets");
            Assert.That(inside.Satisfaction[commute] - outside.Satisfaction[commute], Is.EqualTo(-800), "longer ways round by car");
            Assert.That(policies.TopicShiftBp(Household(3, -5), Topic.Noise), Is.EqualTo(0));
        }

        [Test]
        public void ResidentsWarmToAPolicySlowly()
        {
            var book = new PolicyBook();
            var policies = new PolicyOpinion(_ => 0, () => book, () => Catalog);
            var homes = new Households();
            homes.All.Add(Household(7, 0)); // looked at again on days 0, 7, 14...
            var electorate = new Electorate(7);
            electorate.Refresh(homes, 0, policies);
            electorate.TryGet(7, out HouseholdOpinion o);
            int before = o.Satisfaction[(int)Topic.Safety];

            book.Enact(PolicyDefaults.SpeedLimit, 0, 30, 1);
            electorate.Refresh(homes, 7, policies);
            int week = o.Satisfaction[(int)Topic.Safety] - before;
            Assert.That(week, Is.GreaterThan(0));
            Assert.That(week, Is.LessThan(1_000), "an eighth of the way in a week");
        }

        // ---------------------------------------------------------------- through politics

        [Test]
        public void ADistrictsPolicyIsWeighedByItsResidentsAsNeighbours()
        {
            PolicyDefinition ltn = Catalog.Find(PolicyDefaults.LowTraffic);
            var place = new PolicyPlace { District = 3, Name = "Graça", Centre = new MapPoint(500, 200), RadiusM = 400 };
            ProposalRequest r = PolicyRequests.Enact(ltn, place, 1, null, 0, payload: null);
            Assert.That(r.Kind, Is.EqualTo(Decisions.Policy));
            Assert.That(r.HasLocation, Is.True);
            Assert.That(r.RadiusM, Is.EqualTo(400));
            Assert.That(r.LocalImpactBp[(int)Topic.Noise], Is.EqualTo(1_200));
            Assert.That(r.CityImpactBp[(int)Topic.Commute], Is.EqualTo(-400));
            Assert.That(r.Stance.Environment, Is.GreaterThan(0));
            Assert.That(PolicyRequests.ParseEffectTarget(r.Effect.Target, out bool enact, out string id, out byte district), Is.True);
            Assert.That((enact, id, district), Is.EqualTo((true, PolicyDefaults.LowTraffic, (byte)3)));

            ProposalRequest repeal = PolicyRequests.Repeal(ltn, place, 1, 0, payload: null);
            Assert.That(repeal.LocalImpactBp[(int)Topic.Noise], Is.EqualTo(-1_200), "repealing it takes the quiet away");
            Assert.That(repeal.Stance.Environment, Is.EqualTo(-r.Stance.Environment));
            Assert.That(PolicyRequests.ParseEffectTarget(repeal.Effect.Target, out bool again, out _, out _), Is.True);
            Assert.That(again, Is.False);
        }

        [Test]
        public void ACityWidePolicyIsFeltByEveryone()
        {
            PolicyDefinition speed = Catalog.Find(PolicyDefaults.SpeedLimit);
            ProposalRequest r = PolicyRequests.Enact(speed, PolicyPlace.City, 30, null, 0, payload: null);
            Assert.That(r.HasLocation, Is.False);
            Assert.That(r.CityImpactBp[(int)Topic.Safety], Is.EqualTo(1_000));
            ProposalRequest change = PolicyRequests.Enact(speed, PolicyPlace.City, 40, 30, 0, payload: null);
            Assert.That(change.CityImpactBp[(int)Topic.Safety], Is.EqualTo(-500), "raising 30 to 40 gives half the safety back");
            Assert.That(PolicyRequests.ParseEffectTarget("nonsense", out _, out _, out _), Is.False);
        }

        [Test]
        public void APolicyGoesThroughTheAssemblyWhereTheRulesSaySo()
        {
            var rules = new SimpleRules();
            rules.Approvals[Decisions.Policy] = new ApprovalRule { By = Approver.Body, BodyId = "assembly" };
            var services = new PoliticsServices { Voters = new StubVoters { Count = () => 400, Seed = 5 }, City = new StubCity() };
            long start = GameCalendar.ToMilliseconds(2026, 1, 1);
            var w = new PoliticsWorld(rules, services, 5, start, new PoliticsSetup());
            w.StepDay(start);
            Proposal p = w.Submit(PolicyRequests.Enact(Catalog.Find(PolicyDefaults.SpeedLimit), PolicyPlace.City, 30, null, w.PlayerPartyId, payload: null));
            Assert.That(p.Stage, Is.EqualTo(ProposalStage.AwaitingVote));
            Assert.That(p.Kind, Is.EqualTo(Decisions.Policy));
        }

        // ---------------------------------------------------------------- the format

        static DataTable Table(Dictionary<string, object> values) => new DataTable(values, "test: policies[1]");

        static Dictionary<string, object> QuietStreets() => new Dictionary<string, object>
        {
            ["id"] = "tiago.quiet/quiet_streets",
            ["name"] = "Quiet streets",
            ["mechanism"] = "speed_limit",
            ["scopes"] = new List<object> { "district" },
            ["value"] = new Dictionary<string, object> { ["default"] = 20.0, ["min"] = 20.0, ["max"] = 30.0, ["neutral"] = 50.0, ["unit"] = "km/h" },
            ["stance"] = new Dictionary<string, object> { ["environment"] = 40.0 },
            ["residents"] = new Dictionary<string, object> { ["noise"] = 12.0, ["commute"] = -6.0 },
            ["town"] = new Dictionary<string, object> { ["safety"] = 2.0 },
        };

        [Test]
        public void APackagesPolicyIsReadFromItsTable()
        {
            PolicyDefinition d = PolicyReader.Read(Table(QuietStreets()), "tiago.quiet");
            Assert.That(d.Id, Is.EqualTo("tiago.quiet/quiet_streets"));
            Assert.That(d.Mechanism, Is.EqualTo(PolicyMechanism.SpeedLimit));
            Assert.That(d.Scopes, Is.EqualTo(PolicyScopes.District));
            Assert.That(d.Decision, Is.EqualTo(Decisions.Policy));
            Assert.That((d.Value.Min, d.Value.Max, d.Value.Default, d.Value.Neutral), Is.EqualTo((20, 30, 20, 50)));
            Assert.That(d.Stance.Environment, Is.EqualTo(40));
            Assert.That(d.ResidentImpactBp[(int)Topic.Noise], Is.EqualTo(1_200));
            Assert.That(d.ResidentImpactBp[(int)Topic.Commute], Is.EqualTo(-600));
            Assert.That(d.TownImpactBp[(int)Topic.Safety], Is.EqualTo(200));
            Assert.That(d.Package, Is.EqualTo("tiago.quiet"));

            var catalog = PolicyCatalog.WithDefaults();
            int before = catalog.Count;
            catalog.Add(d);
            Assert.That(catalog.Count, Is.EqualTo(before + 1));
            PolicyDefinition replacement = PolicyReader.Read(Table(new Dictionary<string, object>(QuietStreets()) { ["id"] = PolicyDefaults.SpeedLimit }), "tiago.quiet");
            catalog.Add(replacement);
            Assert.That(catalog.Count, Is.EqualTo(before + 1), "the same id replaces the built-in one");
            Assert.That(catalog.Find(PolicyDefaults.SpeedLimit).Package, Is.EqualTo("tiago.quiet"));
            Assert.That(catalog.All.First().Id, Is.EqualTo(PolicyDefaults.SpeedLimit), "in its place");
        }

        [Test]
        public void APolicyWithChoicesAndAnOpinionOnlyOne()
        {
            var permits = PolicyReader.Read(Table(new Dictionary<string, object>
            {
                ["id"] = "permits",
                ["name"] = "Permits",
                ["mechanism"] = "residents_parking",
                ["value"] = new Dictionary<string, object> { ["choices"] = new List<object> { "Free for residents", "Residents only" }, ["default"] = 2.0 },
            }), "p");
            Assert.That((permits.Value.Min, permits.Value.Max, permits.Value.Default), Is.EqualTo((1, 2, 2)));
            Assert.That(permits.Scopes, Is.EqualTo(PolicyScopes.District), "the mechanism's scopes when none are given");
            Assert.That(permits.ValueText(1), Is.EqualTo("Free for residents"));

            var dieselBan = PolicyReader.Read(Table(new Dictionary<string, object>
            {
                ["id"] = "no_diesel_buses",
                ["name"] = "No new diesel buses",
                ["scopes"] = "city",
                ["residents"] = new Dictionary<string, object> { ["pollution"] = 5.0 },
                ["asset_dates"] = new List<object> { "core.europe-vehicles/diesel-bus = never" },
            }), "p");
            Assert.That(dieselBan.Mechanism, Is.EqualTo(PolicyMechanism.None));
            Assert.That(dieselBan.Value.Has, Is.False);
            Assert.That(dieselBan.InRange(0), Is.True);
            Assert.That(dieselBan.AssetDates, Is.EqualTo(new[] { "core.europe-vehicles/diesel-bus = never" }));
        }

        [Test]
        public void AWrongPolicyIsRefusedWithAMessageForItsAuthor()
        {
            void Refused(string fragment, System.Action<Dictionary<string, object>> spoil)
            {
                Dictionary<string, object> t = QuietStreets();
                spoil(t);
                var e = Assert.Throws<GovernanceException>(() => PolicyReader.Read(Table(t), "tiago.quiet"));
                Assert.That(e.Message, Does.Contain(fragment));
            }

            Refused("unknown key 'colour'", t => t["colour"] = "red");
            Refused("'id' must be", t => t["id"] = "Quiet Streets");
            Refused("'mechanism' must be one of", t => t["mechanism"] = "teleport");
            Refused("works only in districts", t => { t["mechanism"] = "lorry_ban"; t["scopes"] = new List<object> { "city", "district" }; t["value"] = new Dictionary<string, object> { ["min"] = 1.0, ["max"] = 2.0 }; });
            Refused("'min' must be a whole number from 10 to 130", t => ((Dictionary<string, object>)t["value"])["min"] = 5.0);
            Refused("unknown topic 'happiness'", t => t["residents"] = new Dictionary<string, object> { ["happiness"] = 3.0 });
            Refused("from -50 to 50", t => t["residents"] = new Dictionary<string, object> { ["noise"] = 80.0 });
            Refused("needs a 'value' table", t => t.Remove("value"));
            Refused("assets have no district", t => t["asset_dates"] = new List<object> { "x/y = never" });

            Dictionary<string, object> twice = QuietStreets();
            Assert.Throws<GovernanceException>(() => PolicyReader.ReadAll(new[] { Table(twice), Table(QuietStreets()) }, "tiago.quiet"));
        }

        // ---------------------------------------------------------------- low-traffic neighbourhoods

        /// <summary>
        /// A neighbourhood of local streets in a 3 by 3 grid of junctions (nodes 0 to 8, row by row),
        /// with main roads meeting it at 0, 2, 6 and 8 (the corners) from nodes 100 to 103.
        /// </summary>
        static List<LowTrafficPlan.Street> Grid()
        {
            var streets = new List<LowTrafficPlan.Street>();
            ulong key = 1;
            void Inner(int a, int b) => streets.Add(new LowTrafficPlan.Street { Key = key++, Start = a, End = b, Inner = true, Filterable = true });
            for (int r = 0; r < 3; r++)
            {
                for (int c = 0; c < 3; c++)
                {
                    int n = r * 3 + c;
                    if (c < 2) Inner(n, n + 1);
                    if (r < 2) Inner(n, n + 3);
                }
            }

            int[] corners = { 0, 2, 6, 8 };
            for (int i = 0; i < corners.Length; i++)
            {
                streets.Add(new LowTrafficPlan.Street { Key = 1_000 + (ulong)i, Start = corners[i], End = 100 + i, Inner = false, Filterable = true });
            }

            return streets;
        }

        /// <summary>The nodes reached from <paramref name="from"/> on inner streets past no filter.</summary>
        static HashSet<int> Reached(List<LowTrafficPlan.Street> streets, List<PolicyFilter> filters, int from)
        {
            var seen = new HashSet<int> { from };
            var queue = new Queue<int>();
            queue.Enqueue(from);
            while (queue.Count > 0)
            {
                int node = queue.Dequeue();
                foreach (LowTrafficPlan.Street s in streets)
                {
                    if (!s.Inner || (s.Start != node && s.End != node)) continue;
                    // A filter at a street's end cuts it off from that junction.
                    bool cutAtStart = filters.Contains(new PolicyFilter(s.Key, true));
                    bool cutAtEnd = filters.Contains(new PolicyFilter(s.Key, false));
                    if (cutAtStart || cutAtEnd) continue;
                    int next = s.Start == node ? s.End : s.Start;
                    if (seen.Add(next)) queue.Enqueue(next);
                }
            }

            return seen;
        }

        [Test]
        public void ANeighbourhoodHasNoThroughRouteButEveryStreetIsReached()
        {
            List<LowTrafficPlan.Street> streets = Grid();
            List<PolicyFilter> filters = LowTrafficPlan.Filters(streets);
            Assert.That(filters.Count, Is.GreaterThan(0));

            int[] entries = { 0, 2, 6, 8 };
            foreach (int e in entries)
            {
                HashSet<int> reached = Reached(streets, filters, e);
                foreach (int other in entries.Where(o => o != e))
                {
                    Assert.That(reached, Has.No.Member(other), $"no way through from {e} to {other}");
                }
            }

            // Every junction belongs to one entry, and every filtered street is still reached from its other end.
            var all = new HashSet<int>();
            foreach (int e in entries) all.UnionWith(Reached(streets, filters, e));
            Assert.That(all.Count, Is.EqualTo(9));
            Assert.That(filters.Select(f => f.Road).Distinct().Count(), Is.EqualTo(filters.Count), "one filter a street at most");
        }

        [Test]
        public void TheSameStreetsGiveTheSameFilters()
        {
            List<LowTrafficPlan.Street> streets = Grid();
            List<LowTrafficPlan.Street> shuffled = streets.AsEnumerable().Reverse().ToList();
            Assert.That(LowTrafficPlan.Filters(shuffled), Is.EqualTo(LowTrafficPlan.Filters(streets)));
        }

        [Test]
        public void OneWayStreetsAndStreetsOutsideAreLeftAlone()
        {
            var streets = new List<LowTrafficPlan.Street>
            {
                // A street from one main road to another: a rat run.
                new LowTrafficPlan.Street { Key = 1, Start = 0, End = 1, Inner = true, Filterable = true },
                new LowTrafficPlan.Street { Key = 2, Start = 0, End = 10, Inner = false, Filterable = true },
                new LowTrafficPlan.Street { Key = 3, Start = 1, End = 11, Inner = false, Filterable = true },
                // A one-way one between the same main roads.
                new LowTrafficPlan.Street { Key = 4, Start = 10, End = 2, Inner = true, Filterable = false },
                new LowTrafficPlan.Street { Key = 5, Start = 2, End = 11, Inner = true, Filterable = false },
            };
            List<PolicyFilter> filters = LowTrafficPlan.Filters(streets);
            Assert.That(filters.Select(f => f.Road), Is.EqualTo(new ulong[] { 1 }), "the rat run is filtered, a one-way street cannot be");
        }

        static byte[] Bytes(PolicyBook book)
        {
            using var s = new MemoryStream();
            using (var w = new BinaryWriter(s, System.Text.Encoding.UTF8, leaveOpen: true)) book.Write(w);
            return s.ToArray();
        }
    }
}
