using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Tests.EditMode
{
    /// <summary>Battery buses (issue #189): range, heating and cooling, charging at depots and termini, holding a bus that runs low, saving.</summary>
    public class BusBatteriesTests
    {
        const string Midi = "bus.midi";
        const string Diesel = "bus.city";
        const string Municipal = TransitOperator.MunicipalId;

        static TransitVehicleType Type(string id) => TransitVehicleCatalog.Type(id);

        [Test]
        public void TheBatteryIsTheRangeTimesTheConsumption()
        {
            TransitVehicleType midi = Type(Midi);
            Assert.That(BusBatteries.HasBattery(midi), Is.True);
            Assert.That(BusBatteries.WhPerKm(midi), Is.EqualTo((long)System.Math.Round(midi.Spec.PrimaryPerKm * 1000)));
            Assert.That(BusBatteries.CapacityWh(midi), Is.EqualTo((long)System.Math.Round(midi.RangeKm * BusBatteries.WhPerKm(midi))));
            Assert.That(BusBatteries.HasBattery(Type(Diesel)), Is.False);
            Assert.That(BusBatteries.CapacityWh(Type(Diesel)), Is.EqualTo(0));
            Assert.That(BusBatteries.HasBattery(Type("trolleybus.standard")), Is.False, "a trolleybus charges under its wires");
        }

        [Test]
        public void ColdAndHeatCostMorePerKilometre()
        {
            Assert.That(BusBatteries.ClimatePermille(18f), Is.EqualTo(1000), "a mild day");
            Assert.That(BusBatteries.ClimatePermille(0f), Is.EqualTo(1388), "heating at freezing");
            Assert.That(BusBatteries.ClimatePermille(32f), Is.EqualTo(1200), "air conditioning");
            Assert.That(BusBatteries.ClimatePermille(-60f), Is.EqualTo(2000), "never more than twice");
        }

        [Test]
        public void ShortStretchesCostWhatOneLongOneDoes()
        {
            long many = 0;
            long odometer = 12_345;
            for (int i = 0; i < 1000; i++)
            {
                many += BusBatteries.WhFor(900, 1138, odometer, 7);
                odometer += 7;
            }

            Assert.That(many, Is.EqualTo(BusBatteries.WhFor(900, 1138, 12_345, 7000)));
            Assert.That(BusBatteries.WhFor(900, 1000, 0, 1000), Is.EqualTo(900));
            Assert.That(BusBatteries.WhFor(900, 1000, 5_000_000_000_000, 1000), Is.EqualTo(900), "no overflow on a long odometer");
        }

        static TransitFleet LineOfMidis(out Dictionary<int, List<int>> service)
        {
            var fleet = new TransitFleet();
            service = fleet.Reconcile(new[] { new FleetDemand(1, Midi, Municipal, 3) }, 0, null);
            return fleet;
        }

        static long Depot(FleetVehicle v) => BusBatteries.DepotWatts(v, true, true);

        [Test]
        public void NewBusesAreFullAndRunningDrainsThem()
        {
            TransitFleet fleet = LineOfMidis(out _);
            long cap = BusBatteries.CapacityWh(Type(Midi));
            Assert.That(fleet.Find(1).ChargeWh, Is.EqualTo(cap));
            fleet.AddMetres(1, 10_000);
            fleet.AddMetres(2, 10_000, BusBatteries.ClimatePermille(0f));
            Assert.That(fleet.Find(1).ChargeWh, Is.EqualTo(cap - 10 * BusBatteries.WhPerKm(Type(Midi))));
            Assert.That(fleet.Find(2).ChargeWh, Is.LessThan(fleet.Find(1).ChargeWh), "the heating takes its share");
            fleet.AddMetres(1, 10_000_000);
            Assert.That(fleet.Find(1).ChargeWh, Is.EqualTo(0), "empty, not below");
        }

        [Test]
        public void ABusRunningLowIsHeldAndASpareTakesItsRuns()
        {
            TransitFleet fleet = LineOfMidis(out Dictionary<int, List<int>> service);
            Assert.That(service[1], Is.EqualTo(new[] { 1, 2, 3 }));
            int spares = fleet.Vehicles.Count - 3;
            Assume.That(spares, Is.GreaterThan(0), "the line keeps a spare");
            long cap = BusBatteries.CapacityWh(Type(Midi));
            Assert.That(fleet.StepBatteries(0, Depot, null), Is.False, "the first step only starts the clock");

            // Bus 1 has run most of its range.
            long range = cap * 1000 / BusBatteries.WhPerKm(Type(Midi));
            fleet.AddMetres(1, range * 85 / 100);
            Assert.That(fleet.StepBatteries(30_000, Depot, null), Is.False, "not a minute yet");

            var events = new List<FleetEvent>();
            Assert.That(fleet.StepBatteries(60_000, Depot, events), Is.True);
            Assert.That(fleet.Find(1).State, Is.EqualTo(FleetVehicleState.Charging));
            Assert.That(events.Count, Is.EqualTo(1));
            Assert.That(events[0].Kind, Is.EqualTo(FleetEventKind.HeldToCharge));
            Assert.That(fleet.Find(2).State, Is.EqualTo(FleetVehicleState.InService), "the others run on");

            service = fleet.Reconcile(new[] { new FleetDemand(1, Midi, Municipal, 3) }, 0, null);
            Assert.That(service[1], Has.No.Member(1));
            Assert.That(service[1].Count, Is.EqualTo(3), "a spare took its runs");
            Assert.That(fleet.Find(1).Line, Is.EqualTo(1), "still the line's");
            Assert.That(fleet.Vehicles.Count, Is.EqualTo(3 + spares), "nothing bought");

            // An hour on the depot's 150 kW plug brings it back above 80 %: a spare again.
            events.Clear();
            Assert.That(fleet.StepBatteries(60_000 + 3_600_000, Depot, events), Is.True);
            Assert.That(BusBatteries.Permille(fleet.Find(1)), Is.GreaterThanOrEqualTo(BusBatteries.ReturnPermille));
            Assert.That(fleet.Find(1).State, Is.EqualTo(FleetVehicleState.Spare));
            Assert.That(events[0].Kind, Is.EqualTo(FleetEventKind.Charged));
        }

        /// <summary>A line closing while one of its buses charges: the bus stays on charge (not idle with a flat battery for the next line) and goes idle once charged (#542).</summary>
        [Test]
        public void ABusChargingWhenItsLineClosesStaysOnChargeUntilCharged()
        {
            TransitFleet fleet = LineOfMidis(out _);
            long cap = BusBatteries.CapacityWh(Type(Midi));
            fleet.StepBatteries(0, Depot, null);
            fleet.AddMetres(1, cap * 1000 / BusBatteries.WhPerKm(Type(Midi)) * 85 / 100);
            fleet.StepBatteries(60_000, Depot, null);
            Assert.That(fleet.Find(1).State, Is.EqualTo(FleetVehicleState.Charging));

            // The line closes, and another one of midis opens at once.
            Dictionary<int, List<int>> service = fleet.Reconcile(new[] { new FleetDemand(2, Midi, Municipal, 3) }, 0, null);
            Assert.That(fleet.Find(1).Line, Is.EqualTo(0), "off the closed line");
            Assert.That(fleet.Find(1).State, Is.EqualTo(FleetVehicleState.Charging), "still on charge");
            Assert.That(service[2], Has.No.Member(1), "not sent out with a low battery");

            var events = new List<FleetEvent>();
            fleet.StepBatteries(60_000 + 3_600_000, Depot, events);
            Assert.That(fleet.Find(1).State, Is.EqualTo(FleetVehicleState.Idle), "charged: idle, free for a line");
        }

        [Test]
        public void ADepotWithoutPowerChargesNothing()
        {
            TransitFleet fleet = LineOfMidis(out _);
            fleet.AddMetres(1, 200_000);
            fleet.Find(1).State = FleetVehicleState.Spare;
            long before = fleet.Find(1).ChargeWh;
            fleet.StepBatteries(0, v => BusBatteries.DepotWatts(v, true, false), null);
            fleet.StepBatteries(8 * 3_600_000, v => BusBatteries.DepotWatts(v, true, false), null);
            Assert.That(fleet.Find(1).ChargeWh, Is.EqualTo(before));

            // In service while the line runs: on the road, not on a plug; overnight it charges.
            fleet.Find(1).State = FleetVehicleState.InService;
            Assert.That(BusBatteries.DepotWatts(fleet.Find(1), true, true), Is.EqualTo(0));
            Assert.That(BusBatteries.DepotWatts(fleet.Find(1), false, true), Is.EqualTo(BusBatteries.DepotChargerWatts));
        }

        [Test]
        public void AFastChargerAtATerminusTopsUpDuringTheLayover()
        {
            TransitFleet fleet = LineOfMidis(out _);
            long cap = BusBatteries.CapacityWh(Type(Midi));
            fleet.AddMetres(1, 150_000);
            long before = fleet.Find(1).ChargeWh;

            // Six minutes under a 450 kW pantograph: 45 kWh, about 50 km.
            long wh = fleet.ChargeAt(1, BusBatteries.PantographWatts, 360);
            Assert.That(wh, Is.EqualTo(45_000));
            Assert.That(fleet.Find(1).ChargeWh, Is.EqualTo(before + 45_000));

            // Never beyond full, and nothing for a diesel bus or an unknown one.
            fleet.ChargeAt(1, BusBatteries.PantographWatts, 3600);
            Assert.That(fleet.Find(1).ChargeWh, Is.EqualTo(cap));
            Assert.That(fleet.ChargeAt(99, BusBatteries.PantographWatts, 360), Is.EqualTo(0));
            FleetVehicle diesel = fleet.Buy(Type(Diesel), Municipal, 0);
            Assert.That(fleet.ChargeAt(diesel.Id, BusBatteries.PantographWatts, 360), Is.EqualTo(0));
            Assert.That(diesel.ChargeWh, Is.EqualTo(0));
        }

        [Test]
        public void TheSameDayReplaysTheSame()
        {
            string Run()
            {
                TransitFleet fleet = LineOfMidis(out _);
                fleet.StepBatteries(0, Depot, null);
                var log = new System.Text.StringBuilder();
                for (int minute = 1; minute <= 18 * 60; minute += 7)
                {
                    foreach (FleetVehicle v in fleet.Vehicles)
                    {
                        if (v.State == FleetVehicleState.InService) fleet.AddMetres(v.Id, 1_700 + v.Id * 13, 1000 + minute % 300);
                    }

                    if (minute % 31 == 0) fleet.ChargeAt(2, BusBatteries.PantographWatts, 240);
                    if (fleet.StepBatteries(minute * 60_000L, Depot, null)) fleet.Reconcile(new[] { new FleetDemand(1, Midi, Municipal, 3) }, 0, null);
                }

                foreach (FleetVehicle v in fleet.Vehicles) log.Append(v.Id).Append(':').Append(v.ChargeWh).Append(':').Append(v.State).Append(' ');
                return log.ToString();
            }

            Assert.That(Run(), Is.EqualTo(Run()));
        }

        [Test]
        public void BatteriesAreSavedAndOldFleetsLoadFull()
        {
            TransitFleet fleet = LineOfMidis(out _);
            fleet.StepBatteries(5_000, Depot, null);
            fleet.AddMetres(2, 33_333);

            var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, true)) fleet.Write(w);
            stream.Position = 0;
            var loaded = new TransitFleet();
            using (var r = new BinaryReader(stream, System.Text.Encoding.UTF8, true)) loaded.Read(r);
            Assert.That(loaded.Find(2).ChargeWh, Is.EqualTo(fleet.Find(2).ChargeWh));
            Assert.That(loaded.LastChargeMs, Is.EqualTo(5_000));

            // A fleet saved before batteries (format 1): no charge, no clock.
            var old = new MemoryStream();
            using (var w = new BinaryWriter(old, System.Text.Encoding.UTF8, true))
            {
                w.Write(2); w.Write(10L); w.Write(1);
                w.Write(1); w.Write(Midi); w.Write(Municipal); w.Write(0L); w.Write(Type(Midi).PurchaseCents);
                w.Write(5_000L); w.Write(0L); w.Write(10_000); w.Write(1); w.Write((byte)FleetVehicleState.InService); w.Write(0L); w.Write(0);
            }

            old.Position = 0;
            var before = new TransitFleet();
            using (var r = new BinaryReader(old)) before.Read(r, 1);
            Assert.That(before.Find(1).ChargeWh, Is.EqualTo(-1), "not known yet");
            Assert.That(BusBatteries.Permille(before.Find(1)), Is.EqualTo(1000), "counts as full");
            before.AddMetres(1, 1000);
            Assert.That(before.Find(1).ChargeWh, Is.EqualTo(BusBatteries.CapacityWh(Type(Midi)) - BusBatteries.WhPerKm(Type(Midi))));
            Assert.That(before.LastChargeMs, Is.EqualTo(long.MinValue));
        }
    }
}
