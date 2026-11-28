using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Services;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The AI mayor acting on its agenda (issue #317): reading the agenda
    /// back, which services it builds for first, where and which type.
    /// <c>Scripting/AiMayorSystem</c> (Unity only) issues the commands.
    /// </summary>
    public class MayorPlannerTests
    {
        static ServiceRegistry Registry()
        {
            var r = new ServiceRegistry();
            r.Register(new ServiceCategory("health", "Health"));
            r.Register(new ServiceCategory("parks", "Parks"));
            r.Register(new ServiceCategory("education.primary", "Primary schools"));
            r.Register(new ServiceType { Id = "health.clinic", Name = "Clinic", CategoryId = "health", Capacity = 500, RangeMetres = 1000, BuildCostCents = 1_000_000_00 });
            r.Register(new ServiceType { Id = "parks.small", Name = "Small park", CategoryId = "parks", Capacity = 300, RangeMetres = 400, BuildCostCents = 100_000_00 });
            r.Register(new ServiceType { Id = "parks.large", Name = "Town park", CategoryId = "parks", Capacity = 3000, RangeMetres = 1200, BuildCostCents = 800_000_00 });
            r.Register(new ServiceType
            {
                Id = "education.primary", Name = "Primary school", CategoryId = "education.primary", Demand = ServiceDemand.PrimaryPupils,
                Capacity = 300, RangeMetres = 800, BuildCostCents = 2_000_000_00,
            });
            return r;
        }

        static ServiceSite Home(float x, float z, int residents, int primaryPupils = 0) => new ServiceSite
        {
            Key = ServiceSite.KeyOf(x, z), X = x, Z = z, Residents = residents, Households = residents / 2,
            Pupils = primaryPupils, PrimaryPupils = primaryPupils,
        };

        static List<string> Agenda(Ideology stance, params string[] builds)
        {
            var agenda = new List<string>();
            foreach (string b in builds) agenda.Add("build:" + b);
            agenda.Add("stance:economy:" + stance.Economy);
            agenda.Add("stance:environment:" + stance.Environment);
            agenda.Add("stance:growth:" + stance.Growth);
            agenda.Add("stance:social:" + stance.Social);
            return agenda;
        }

        [Test]
        public void TheAgendaIsReadBack()
        {
            Assert.IsTrue(MayorAgendaItem.TryParse("build:park", out MayorAgendaItem build));
            Assert.IsTrue(build.IsBuild);
            Assert.That(build.Build, Is.EqualTo("park"));

            Assert.IsTrue(MayorAgendaItem.TryParse("stance:growth:-40", out MayorAgendaItem stance));
            Assert.IsFalse(stance.IsBuild);
            Assert.That(stance.Axis, Is.EqualTo(Axis.Growth));
            Assert.That(stance.Stance, Is.EqualTo(-40));

            Assert.IsFalse(MayorAgendaItem.TryParse("build:", out _));
            Assert.IsFalse(MayorAgendaItem.TryParse("stance:mood:10", out _));
            Assert.IsFalse(MayorAgendaItem.TryParse("stance:economy:lots", out _));
            Assert.IsFalse(MayorAgendaItem.TryParse("whatever", out _));

            List<string> agenda = Agenda(new Ideology(30, -20, 10, 5), "park", "school", "park");
            Ideology read = MayorPlanner.StanceOf(agenda);
            Assert.That(read, Is.EqualTo(new Ideology(30, -20, 10, 5)));
            Assert.That(MayorPlanner.PromisedBuilds(agenda), Is.EqualTo(new[] { "park", "school" }));
        }

        [Test]
        public void TagsAreThePromisesOnes()
        {
            ServiceRegistry r = Registry();
            Assert.That(MayorPlanner.TagOf(r.Find("parks.small")), Is.EqualTo(PromiseTags.Park));
            Assert.That(MayorPlanner.TagOf(r.Find("education.primary")), Is.EqualTo(PromiseTags.School));
            Assert.That(MayorPlanner.TagOf(r.Find("health.clinic")), Is.Null);
        }

        [Test]
        public void APromisedBuildComesFirst()
        {
            ServiceRegistry r = Registry();
            var sites = new List<ServiceSite> { Home(0, 0, 400), Home(50, 0, 400), Home(2000, 0, 400) };
            var centre = new Ideology(0, 0, 0, 0);

            // Nobody is served: health and parks have the same need; without promises the registry order breaks the tie by id.
            List<MayorNeed> plain = MayorPlanner.Needs(r, sites, (s, c) => false, Agenda(centre), t => true);
            Assert.That(plain.Count, Is.EqualTo(2), "no pupils, so no school is needed");
            Assert.That(plain[0].CategoryId, Is.EqualTo("health"));

            List<MayorNeed> promised = MayorPlanner.Needs(r, sites, (s, c) => false, Agenda(centre, "park"), t => true);
            Assert.That(promised[0].CategoryId, Is.EqualTo("parks"));
            Assert.IsTrue(promised[0].Promised);
            Assert.That(promised[0].Unserved, Is.EqualTo(1200));
        }

        [Test]
        public void ThePartyLineWeighsTheRest()
        {
            ServiceRegistry r = Registry();
            var sites = new List<ServiceSite> { Home(0, 0, 400), Home(50, 0, 400) };
            List<MayorNeed> green = MayorPlanner.Needs(r, sites, (s, c) => false, Agenda(new Ideology(0, 60, 0, 0)), t => true);
            Assert.That(green[0].CategoryId, Is.EqualTo("parks"), "an environmental party builds parks before clinics");
            List<MayorNeed> grey = MayorPlanner.Needs(r, sites, (s, c) => false, Agenda(new Ideology(0, -60, 0, 0)), t => true);
            Assert.That(grey[0].CategoryId, Is.EqualTo("health"));
        }

        [Test]
        public void ALowTaxPartyLeavesSmallerGaps()
        {
            ServiceRegistry r = Registry();
            // 1 000 residents, 250 of them (25 %) without a clinic.
            var sites = new List<ServiceSite> { Home(0, 0, 750), Home(3000, 0, 250) };
            bool Served(ServiceSite s, string c) => c != "health" || s.X < 1000;
            Assert.That(MayorPlanner.GapBp(new Ideology(-60, 0, 0, 0)), Is.LessThan(2_500));
            Assert.That(MayorPlanner.GapBp(new Ideology(60, 0, 0, 0)), Is.GreaterThan(2_500));

            List<MayorNeed> left = MayorPlanner.Needs(r, sites, Served, Agenda(new Ideology(-60, 0, 0, 0)), t => t.CategoryId == "health");
            Assert.That(left.Count, Is.EqualTo(1));
            Assert.That(left[0].Unserved, Is.EqualTo(250));
            List<MayorNeed> right = MayorPlanner.Needs(r, sites, Served, Agenda(new Ideology(60, 0, 0, 0)), t => t.CategoryId == "health");
            Assert.That(right, Is.Empty);
        }

        [Test]
        public void NothingIsBuiltForAFewOrWhatCannotBeBuilt()
        {
            ServiceRegistry r = Registry();
            var few = new List<ServiceSite> { Home(0, 0, MayorPlanner.MinUnserved - 1) };
            Assert.That(MayorPlanner.Needs(r, few, (s, c) => false, Agenda(new Ideology()), t => true), Is.Empty);
            var many = new List<ServiceSite> { Home(0, 0, 500) };
            Assert.That(MayorPlanner.Needs(r, many, (s, c) => false, Agenda(new Ideology()), t => false), Is.Empty);
            Assert.That(MayorPlanner.Needs(r, many, (s, c) => true, Agenda(new Ideology(), "park"), t => true), Is.Empty, "everyone is served");
        }

        [Test]
        public void TheBuildingGoesWhereMostAreUnserved()
        {
            var sites = new List<ServiceSite>
            {
                Home(0, 0, 300), // a big block alone
                Home(1000, 1000, 120), Home(1050, 1000, 120), Home(1000, 1060, 120), // a neighbourhood
                Home(1030, 1030, 500), // served already
            };
            bool Unserved(ServiceSite s) => s.Residents != 500;
            Assert.IsTrue(MayorPlanner.TryPickCentre(sites, Unserved, ServiceDemand.Residents, 200f, out float x, out float z, out int reached));
            Assert.That(reached, Is.EqualTo(360));
            Assert.That(x, Is.EqualTo(1000f).Within(100f));
            Assert.That(z, Is.EqualTo(1000f).Within(100f));

            Assert.IsFalse(MayorPlanner.TryPickCentre(sites, s => false, ServiceDemand.Residents, 200f, out _, out _, out _));
        }

        [Test]
        public void TheSmallestTypeThatTakesThemAllIfTheCityCanPay()
        {
            ServiceRegistry r = Registry();
            var parks = new List<ServiceType>(r.TypesOf("parks"));
            long Cost(ServiceType t) => t.BuildCostCents;
            var centre = new Ideology();
            Assert.That(MayorPlanner.PickType(parks, 200, Cost, 10_000_000_00, centre).Id, Is.EqualTo("parks.small"));
            Assert.That(MayorPlanner.PickType(parks, 2000, Cost, 10_000_000_00, centre).Id, Is.EqualTo("parks.large"));
            Assert.That(MayorPlanner.PickType(parks, 9000, Cost, 10_000_000_00, centre).Id, Is.EqualTo("parks.large"), "too many for any: the largest");
            Assert.That(MayorPlanner.PickType(parks, 2000, Cost, 500_000_00, centre).Id, Is.EqualTo("parks.small"), "what the city can pay");
            Assert.That(MayorPlanner.PickType(parks, 2000, Cost, 50_000_00, centre), Is.Null);
            Assert.That(MayorPlanner.PickType(parks, 2000, Cost, 50_000_00, centre, unlimitedMoney: true).Id, Is.EqualTo("parks.large"));

            // A low-tax party keeps a reserve: 900 k€ pays for the town park, but not with 80 % of its cost kept back as well.
            var lowTax = new Ideology(40, 0, 0, 0);
            Assert.That(MayorPlanner.ReserveCents(lowTax, 800_000_00), Is.EqualTo(640_000_00));
            Assert.That(MayorPlanner.ReserveCents(new Ideology(-40, 0, 0, 0), 800_000_00), Is.EqualTo(0));
            Assert.That(MayorPlanner.PickType(parks, 2000, Cost, 900_000_00, centre).Id, Is.EqualTo("parks.large"));
            Assert.That(MayorPlanner.PickType(parks, 2000, Cost, 900_000_00, lowTax).Id, Is.EqualTo("parks.small"));
        }

        [Test]
        public void SpotsRingTheCentreNearestFirst()
        {
            List<(float x, float z)> spots = MayorPlanner.SpotsAround(100f, 200f, 30f);
            Assert.That(spots.Count, Is.EqualTo(40));
            Assert.That(spots, Is.EqualTo(MayorPlanner.SpotsAround(100f, 200f, 30f)), "the same every time");
            float last = 0f;
            foreach ((float x, float z) in spots)
            {
                float d = (float)System.Math.Sqrt((x - 100f) * (x - 100f) + (z - 200f) * (z - 200f));
                Assert.That(d, Is.GreaterThanOrEqualTo(30f), "clear of the home at the centre");
                Assert.That(d, Is.GreaterThanOrEqualTo(last - 0.2f));
                last = d;
            }
        }

        [Test]
        public void SocialHousingGoesToTheBiggestBlocksFirst()
        {
            var sites = new List<ServiceSite> { Home(0, 0, 20), Home(10, 0, 200), Home(20, 0, 0), Home(30, 0, 80) };
            List<ServiceSite> list = MayorPlanner.SocialHousingCandidates(sites, max: 2);
            Assert.That(list.Count, Is.EqualTo(2));
            Assert.That(list[0].Residents, Is.EqualTo(200));
            Assert.That(list[1].Residents, Is.EqualTo(80));
        }
    }
}
