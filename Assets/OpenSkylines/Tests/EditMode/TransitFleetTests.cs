using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Tests.EditMode
{
    /// <summary>The transit fleet (issue #188): buying, lines, ageing, breakdowns, selling, saving.</summary>
    public class TransitFleetTests
    {
        const string City = "bus.city";
        const string Articulated = "bus.articulated";
        const string Municipal = TransitOperator.MunicipalId;

        static Dictionary<int, List<int>> Give(TransitFleet fleet, long day, params FleetDemand[] demands) => fleet.Reconcile(demands, day, null);

        [Test]
        public void LinesGetTheirVehiclesAndSpares()
        {
            var fleet = new TransitFleet();
            Dictionary<int, List<int>> s = Give(fleet, 100, new FleetDemand(1, City, Municipal, 4));
            Assert.That(fleet.Vehicles.Count, Is.EqualTo(5), "four in service and one spare");
            Assert.That(s[1], Is.EqualTo(new[] { 1, 2, 3, 4 }));
            Assert.That(fleet.Find(5).State, Is.EqualTo(FleetVehicleState.Spare));
            Assert.That(fleet.Find(1).BoughtDay, Is.EqualTo(100));
            Assert.That(fleet.Find(1).PriceCents, Is.EqualTo(TransitVehicleCatalog.Type(City).PurchaseCents));

            // Asking again buys nothing.
            Give(fleet, 101, new FleetDemand(1, City, Municipal, 4));
            Assert.That(fleet.Vehicles.Count, Is.EqualTo(5));

            // Fewer: the newest go idle; another line of the same type takes them before buying.
            s = Give(fleet, 102, new FleetDemand(1, City, Municipal, 2), new FleetDemand(2, City, Municipal, 1));
            Assert.That(s[1], Is.EqualTo(new[] { 1, 2 }));
            Assert.That(fleet.Vehicles.Count, Is.EqualTo(5), "line 2 took idle buses");
            Assert.That(s[2].Count, Is.EqualTo(1));
            int lineTwo = 0;
            foreach (FleetVehicle v in fleet.Vehicles) if (v.Line == 2) lineTwo++;
            Assert.That(lineTwo, Is.EqualTo(2), "one in service, one spare");

            // A new type: the old buses go idle and new ones are bought.
            s = Give(fleet, 103, new FleetDemand(1, Articulated, Municipal, 2), new FleetDemand(2, City, Municipal, 1));
            Assert.That(s[1].Count, Is.EqualTo(2));
            foreach (int id in s[1]) Assert.That(fleet.Find(id).TypeId, Is.EqualTo(Articulated));
            Assert.That(fleet.Vehicles.Count, Is.EqualTo(8));
        }

        [Test]
        public void ALineRunsWhatItCanGet()
        {
            var fleet = new TransitFleet();
            int bought = 0;
            Dictionary<int, List<int>> s = fleet.Reconcile(new[] { new FleetDemand(7, City, Municipal, 5) }, 0, (type, op) => bought++ < 3);
            Assert.That(s[7].Count, Is.EqualTo(3));
            Assert.That(fleet.Short, Has.Member(7));

            // An unknown type runs without fleet records.
            s = Give(fleet, 0, new FleetDemand(8, "no.such.bus", Municipal, 2));
            Assert.That(s[8], Is.Null);
        }

        [Test]
        public void VehiclesWearBreakDownAndAreRepaired()
        {
            var fleet = new TransitFleet();
            Give(fleet, 0, new FleetDemand(1, City, Municipal, 10));
            Assert.That(fleet.Step(0, 42, true, null), Is.False, "the first step only starts the clock");

            // A long day for every bus in service: some break down, the same ones every time.
            var events = new List<FleetEvent>();
            int day = 0;
            while (events.Count == 0 && day < 200)
            {
                day++;
                foreach (FleetVehicle v in fleet.Vehicles)
                {
                    if (v.State == FleetVehicleState.InService) fleet.AddMetres(v.Id, 5_000_000);
                }

                fleet.Step(day, 42, true, events);
            }

            Assert.That(events, Is.Not.Empty);
            FleetEvent broke = events[0];
            Assert.That(broke.Kind, Is.EqualTo(FleetEventKind.BrokeDown));
            Assert.That(broke.Cents, Is.EqualTo(FleetEconomics.RepairCents(fleet.Find(broke.Vehicle))));
            FleetVehicle broken = fleet.Find(broke.Vehicle);
            Assert.That(broken.State, Is.EqualTo(FleetVehicleState.Workshop));
            Assert.That(broken.ConditionBp, Is.LessThan(VehicleEconomics.FullBp));
            Assert.That(broken.Breakdowns, Is.EqualTo(1));

            // The spare stands in.
            Dictionary<int, List<int>> s = Give(fleet, day, new FleetDemand(1, City, Municipal, 10));
            Assert.That(s[1], Has.No.Member(broken.Id));
            Assert.That(s[1].Count, Is.EqualTo(System.Math.Min(10, 11 - events.Count)), "ten in service and a spare, less those broken");

            // Out of the workshop after its repair days.
            fleet.Step(broken.WorkshopUntilDay, 42, true, null);
            Assert.That(broken.State, Is.Not.EqualTo(FleetVehicleState.Workshop));

            // The same seed breaks the same vehicle on the same day.
            var again = new TransitFleet();
            Give(again, 0, new FleetDemand(1, City, Municipal, 10));
            again.Step(0, 42, true, null);
            var events2 = new List<FleetEvent>();
            for (int d = 1; d <= day; d++)
            {
                foreach (FleetVehicle v in again.Vehicles)
                {
                    if (v.State == FleetVehicleState.InService) again.AddMetres(v.Id, 5_000_000);
                }

                again.Step(d, 42, true, events2);
            }

            Assert.That(events2.Count, Is.EqualTo(events.Count));
            Assert.That(events2[0].Vehicle, Is.EqualTo(broke.Vehicle));
        }

        [Test]
        public void NeglectWearsFaster()
        {
            var kept = new TransitFleet();
            var neglected = new TransitFleet();
            foreach (TransitFleet f in new[] { kept, neglected })
            {
                f.Buy(TransitVehicleCatalog.Type(City), Municipal, 0);
                f.Step(0, 1, true, null);
            }

            kept.Step(365, 1, true, null);
            neglected.Step(365, 1, false, null);
            int keptLoss = VehicleEconomics.FullBp - kept.Find(1).ConditionBp;
            int neglectLoss = VehicleEconomics.FullBp - neglected.Find(1).ConditionBp;
            Assert.That(keptLoss, Is.GreaterThan(0));
            Assert.That(neglectLoss, Is.EqualTo(keptLoss * VehicleEconomics.NeglectWearFactor));
        }

        [Test]
        public void VehiclesLoseValueAndSell()
        {
            var fleet = new TransitFleet();
            FleetVehicle v = fleet.Buy(TransitVehicleCatalog.Type(City), Municipal, 1_000);
            long price = v.PriceCents;
            Assert.That(FleetEconomics.ValueCents(v, 1_000), Is.EqualTo(price));
            long fiveYears = FleetEconomics.ValueCents(v, 1_000 + 5 * 365);
            Assert.That(fiveYears, Is.LessThan(price).And.GreaterThan(price / 2));
            long old = FleetEconomics.ValueCents(v, 1_000 + 40 * 365);
            Assert.That(old, Is.GreaterThan(0).And.LessThan(price / 10), "down to its residual value");
            Assert.That(FleetEconomics.IsPastLife(v, 1_000 + 40 * 365), Is.True);
            Assert.That(FleetEconomics.YearlyFixedCents(v, 1_000 + 10 * 365), Is.GreaterThan(FleetEconomics.YearlyFixedCents(v, 1_000)), "maintenance grows with age");

            Assert.That(fleet.Sell(v.Id, 1_000 + 5 * 365), Is.EqualTo(fiveYears));
            Assert.That(fleet.Vehicles, Is.Empty);
            Assert.That(fleet.Sell(v.Id, 0), Is.EqualTo(-1));

            // Fleet numbers are never reused.
            Assert.That(fleet.Buy(TransitVehicleCatalog.Type(City), Municipal, 0).Id, Is.EqualTo(2));
        }

        [Test]
        public void TheFleetIsSaved()
        {
            var fleet = new TransitFleet();
            Give(fleet, 10, new FleetDemand(3, City, Municipal, 3), new FleetDemand(4, Articulated, Municipal, 1));
            fleet.Step(10, 5, true, null);
            fleet.AddMetres(1, 123_456);
            fleet.Step(11, 5, false, null);
            fleet.AddMetres(2, 77);

            var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, true)) fleet.Write(w);
            stream.Position = 0;
            var loaded = new TransitFleet();
            using (var r = new BinaryReader(stream)) loaded.Read(r);

            Assert.That(loaded.NextId, Is.EqualTo(fleet.NextId));
            Assert.That(loaded.LastDay, Is.EqualTo(11));
            Assert.That(loaded.Vehicles.Count, Is.EqualTo(fleet.Vehicles.Count));
            for (int i = 0; i < fleet.Vehicles.Count; i++)
            {
                FleetVehicle a = fleet.Vehicles[i], b = loaded.Vehicles[i];
                foreach (System.Reflection.FieldInfo f in typeof(FleetVehicle).GetFields())
                {
                    Assert.That(f.GetValue(b), Is.EqualTo(f.GetValue(a)), $"#{a.Id}.{f.Name}");
                }
            }
        }
    }
}
