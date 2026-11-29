using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Tests
{
    /// <summary>Rent and affordability (issue #754): costs against incomes per area, and the households displaced.</summary>
    public class AffordabilityTests
    {
        const int Today = 20_000;

        static NumberLayer Layer(string name) =>
            new NumberLayerSet(-1000f, -1000f, 2000f, 2000f, 8f)
                .GetOrCreateMetres(name, NumberLayerKind.Derived, Affordability.CellMetres, baseline: 0f, min: 0f, max: 100_000f);

        static List<HouseholdCost> Homes() => new List<HouseholdCost>
        {
            new HouseholdCost(0f, 0f, 30_000, 200_000, 0),
            new HouseholdCost(20f, 0f, 90_000, 100_000, 0),
            new HouseholdCost(700f, 0f, 20_000, 200_000, 0),
        };

        [Test]
        public void AnAreaSumsCostsAgainstIncomesAndCountsThoseWhoCannotAfford()
        {
            var map = new Affordability(Homes(), null, Today);
            AffordabilityArea here = map.At(0f, 0f);
            Assert.That(here.Households, Is.EqualTo(2));
            Assert.That(here.SharePercent, Is.EqualTo(40));
            Assert.That(here.OverBudget, Is.EqualTo(1));
            Assert.That(here.MeanCostCents, Is.EqualTo(60_000));
            Assert.That(here.MeanIncomeCents, Is.EqualTo(150_000));
            Assert.That(map.At(700f, 0f).SharePercent, Is.EqualTo(10));
            Assert.That(map.At(0f, 800f).Households, Is.Zero);
            Assert.That(map.City.Households, Is.EqualTo(3));
        }

        [Test]
        public void SavingsCanCarryADearHomeAndNoIncomeReadsAsAllOfIt()
        {
            var map = new Affordability(new[] { new HouseholdCost(0f, 0f, 50_000, 0, 12_000_000) }, null, Today);
            Assert.That(map.At(0f, 0f).OverBudget, Is.Zero);
            Assert.That(map.At(0f, 0f).SharePercent, Is.EqualTo(100));
            Assert.That(Affordability.SharePercent(0, 0), Is.Zero);
        }

        [Test]
        public void OnlyThePastYearsDisplacedShowByKindWhereTheyLived()
        {
            var events = new[]
            {
                new DisplacementEvent(Today - DisplacementHistory.KeepDays, 0f, 0f, DisplacementKind.LostHome),
                new DisplacementEvent(Today - 100, 0f, 0f, DisplacementKind.MovedForCost),
                new DisplacementEvent(Today - 10, 30f, 0f, DisplacementKind.LeftForCost),
                new DisplacementEvent(Today, 600f, 0f, DisplacementKind.LostHome),
            };
            var map = new Affordability(null, events, Today);
            AffordabilityArea here = map.At(0f, 0f);
            Assert.That(here.Displaced, Is.EqualTo(2));
            Assert.That(here.MovedForCost, Is.EqualTo(1));
            Assert.That(here.LeftForCost, Is.EqualTo(1));
            Assert.That(here.LostHome, Is.Zero, "a year old");
            Assert.That(map.City.Displaced, Is.EqualTo(3));

            NumberLayer layer = Layer(Affordability.DisplacementLayerName);
            Assert.That(map.PaintDisplacement(layer), Is.GreaterThan(0));
            Assert.That(layer.Nearest(0f, 0f), Is.EqualTo(2f));
            Assert.That(layer.Nearest(0f, 500f), Is.Zero);
        }

        [Test]
        public void TheRentLayerColoursWherePeopleLiveByTheShare()
        {
            NumberLayer layer = Layer(Affordability.RentLayerName);
            Assert.That(new Affordability(Homes(), null, Today).PaintRent(layer), Is.GreaterThan(0));
            Assert.That(layer.Nearest(0f, 0f), Is.EqualTo(40f));
            Assert.That(layer.Nearest(700f, 0f), Is.EqualTo(10f));
            Assert.That(layer.Nearest(350f, 0f), Is.Zero);
        }

        [Test]
        public void OldAndSurplusEventsAreDropped()
        {
            int[] days = { Today - 400, Today - 365, Today - 364, Today };
            Assert.That(DisplacementHistory.Expired(days.Length, i => days[i], Today), Is.EqualTo(2));
            int full = DisplacementHistory.MaxEvents;
            Assert.That(DisplacementHistory.Expired(full, _ => Today, Today, adding: 1), Is.EqualTo(1));
            Assert.That(DisplacementHistory.Expired(0, _ => 0, Today, adding: 1), Is.Zero);
        }

        [Test]
        public void TheHistoryIsSavedAsItIsAndABrokenOneIsRefused()
        {
            var events = new[]
            {
                new DisplacementEvent(5, 1.5f, -2f, DisplacementKind.MovedForCost),
                new DisplacementEvent(9, 3f, 4f, DisplacementKind.LostHome),
            };
            var stream = new MemoryStream();
            DisplacementHistory.Write(new BinaryWriter(stream), events);
            Assert.That(stream.Length, Is.EqualTo(sizeof(int) + events.Length * DisplacementHistory.EventBytes));
            stream.Position = 0;
            List<DisplacementEvent> back = DisplacementHistory.Read(new BinaryReader(stream));
            Assert.That(back.Select(e => (e.Day, e.X, e.Z, e.Kind)), Is.EqualTo(events.Select(e => (e.Day, e.X, e.Z, e.Kind))));

            byte[] bytes = stream.ToArray();
            bytes[bytes.Length - 1] = 9;
            Assert.Throws<InvalidDataException>(() => DisplacementHistory.Read(new BinaryReader(new MemoryStream(bytes))));
        }
    }
}
