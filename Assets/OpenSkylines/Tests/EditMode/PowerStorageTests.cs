using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Tests
{
    /// <summary>Battery and pumped-storage plants (issue #248): ratings, losses, state of charge, and their place in the power solve.</summary>
    public class PowerStorageTests
    {
        static readonly RoadCostRules Prices = new RoadCostRules();

        static FacilityType Type(string id) => UtilityCatalog.Facility(id);

        const long Hour = 3_600_000;
        const long TenMinutes = 10 * 60_000;

        [Test]
        public void TheStoragePlantsHavePowerAndEnergyRatings()
        {
            foreach (string id in new[] { PowerStorage.BatteryTypeId, PowerStorage.PumpedTypeId })
            {
                FacilityType t = Type(id);
                Assert.That(t, Is.Not.Null, id);
                Assert.That(PowerStorage.IsStorage(t), Is.True, id);
                Assert.That(PowerPlants.IsDispatched(t), Is.False, id + " is not a fuel-burning plant");
                Assert.That(t.Capacity, Is.GreaterThan(0), id);
                Assert.That(t.EnergyWh, Is.GreaterThan(t.Capacity), id + " holds at least an hour");
                Assert.That(t.RoundTripPermille, Is.InRange(700, 950), id);
            }

            FacilityType battery = Type(PowerStorage.BatteryTypeId);
            FacilityType pumped = Type(PowerStorage.PumpedTypeId);
            Assert.That(battery.EnergyWh / battery.Capacity, Is.EqualTo(2), "a two-hour battery");
            Assert.That(pumped.EnergyWh / pumped.Capacity, Is.EqualTo(8), "eight hours of pumped storage");
            Assert.That(pumped.RoundTripPermille, Is.LessThan(battery.RoundTripPermille), "pumping loses more than a battery");
            Assert.That(pumped.Site, Is.EqualTo(SiteRequirement.FreshWater), "pumped storage needs water");
            Assert.That(PowerStorage.IsStorage(Type("power.large_hydro")), Is.False);
            Assert.That(PowerStorage.EnergyRatingWh(0f, 0f, pumped), Is.EqualTo(pumped.EnergyWh), "until #396 links a reservoir");
        }

        [Test]
        public void StorageGivesBackWhenPowerIsDearAndChargesWhenItIsCheap()
        {
            long import = PowerPlants.ImportMeritCentsPerMwh(Prices);
            foreach (string id in new[] { PowerStorage.BatteryTypeId, PowerStorage.PumpedTypeId })
            {
                FacilityType t = Type(id);
                long give = PowerStorage.DischargeMeritCentsPerMwh(t, Prices);
                long below = PowerStorage.ChargeBelowCentsPerMwh(t, Prices);
                Assert.That(give, Is.GreaterThan(import), id + ": after the grid connections");
                Assert.That(give, Is.LessThan(PowerPlants.MeritCentsPerMwh(Type("power.gas_peaker"), Prices)), id + ": before the peakers");
                Assert.That(below, Is.LessThan(import), id + ": never charges by buying in");
                Assert.That(below, Is.GreaterThan(PowerPlants.MeritCentsPerMwh(Type("power.large_hydro"), Prices)), id + ": charges from hydro and nuclear");
                Assert.That(below, Is.LessThan(PowerPlants.MeritCentsPerMwh(Type("power.gas_ccgt"), Prices)), id + ": not from gas");
                Assert.That(below, Is.EqualTo(give * t.RoundTripPermille / 1000), id + ": a cycle never costs more than it saves");
            }
        }

        [Test]
        public void ChargingLosesEnergyAndTheChargeStaysWithinItsRating()
        {
            FacilityType battery = Type(PowerStorage.BatteryTypeId);
            long full = battery.EnergyWh;

            Assert.That(PowerStorage.Step(battery, 0, full, 10_000_000, 0, Hour), Is.EqualTo(8_800_000), "10 MW for an hour stores 8.8 MWh");
            Assert.That(PowerStorage.Step(battery, 20_000_000, full, 0, 10_000_000, Hour), Is.EqualTo(10_000_000), "and giving 10 MW for an hour takes 10 MWh");
            Assert.That(PowerStorage.Step(battery, full - 1000, full, 20_000_000, 0, Hour), Is.EqualTo(full), "never above full");
            Assert.That(PowerStorage.Step(battery, 1000, full, 0, 20_000_000, Hour), Is.Zero, "never below empty");

            Assert.That(PowerStorage.DischargeAvailable(battery, 0, TenMinutes), Is.Zero, "an empty battery gives nothing");
            Assert.That(PowerStorage.DischargeAvailable(battery, full, TenMinutes), Is.EqualTo(battery.Capacity), "a full one its rating");
            Assert.That(PowerStorage.DischargeAvailable(battery, 1_000_000, TenMinutes), Is.EqualTo(6_000_000), "1 MWh lasts ten minutes at 6 MW");
            Assert.That(PowerStorage.ChargeAvailable(battery, full, full, TenMinutes), Is.Zero, "a full battery takes nothing");
            Assert.That(PowerStorage.ChargeAvailable(battery, 0, full, TenMinutes), Is.EqualTo(battery.Capacity));

            // What it may take in fills it, after its losses, and no more.
            long stored = full - 1_000_000;
            long take = PowerStorage.ChargeAvailable(battery, stored, full, TenMinutes);
            Assert.That(take, Is.LessThan(battery.Capacity));
            Assert.That(PowerStorage.Step(battery, stored, full, take, 0, TenMinutes), Is.InRange(full - 2, full));
            Assert.That(PowerStorage.ChargePermille(full / 4, full), Is.EqualTo(250));
        }

        /// <summary>A town with a cheap source and a load at one node, and a storage plant at another behind a line.</summary>
        static (UtilityGraph g, int cheap, int storage) Town(long cheapW, long loadW, long lineW, long dischargeW, long chargeW)
        {
            FacilityType battery = Type(PowerStorage.BatteryTypeId);
            var g = new UtilityGraph(UtilityKind.Power);
            int town = g.AddNode(0);
            int yard = g.AddNode(0);
            g.AddLine(town, yard, lineW, 100);
            int cheap = g.AddSource(town, cheapW);
            g.AddConsumer(town, loadW);
            int storage = g.AddSource(yard, 0);
            g.SetStorage(storage, dischargeW, chargeW, PowerStorage.DischargeMeritCentsPerMwh(battery, Prices), PowerStorage.ChargeBelowCentsPerMwh(battery, Prices));
            return (g, cheap, storage);
        }

        [Test]
        public void StorageChargesFromWhatTheCheapSourcesHaveSpare()
        {
            (UtilityGraph g, int cheap, int storage) = Town(50_000_000, 20_000_000, 100_000_000, 0, 20_000_000);
            PowerResult r = PowerSolver.Solve(g);
            Assert.That(r.SourceCharge[storage], Is.EqualTo(20_000_000), "the sun's surplus fills it at its rating");
            Assert.That(r.SourceOutput[cheap], Is.EqualTo(40_000_000), "the load and the charging");
            Assert.That(r.SourceOutput[storage], Is.Zero);
            Assert.That(r.TotalServed, Is.EqualTo(20_000_000), "charging is not demand served");
            Assert.That(r.Consumer.All(c => c == PowerService.On), Is.True);

            (g, cheap, storage) = Town(30_000_000, 20_000_000, 100_000_000, 0, 20_000_000);
            Assert.That(PowerSolver.Solve(g).SourceCharge[storage], Is.EqualTo(10_000_000), "only what is spare");

            (g, cheap, storage) = Town(50_000_000, 20_000_000, 5_000_000, 0, 20_000_000);
            r = PowerSolver.Solve(g);
            Assert.That(r.SourceCharge[storage], Is.EqualTo(5_000_000), "as far as the line to it allows");
            Assert.That(r.LinkTripped.Any(t => t), Is.False, "charging never trips a line");
        }

        [Test]
        public void StorageNeverChargesFromADearPlantOrTheGrid()
        {
            (UtilityGraph g, int dear, int storage) = Town(100_000_000, 20_000_000, 100_000_000, 0, 20_000_000);
            g.SetMerit(dear, PowerPlants.MeritCentsPerMwh(Type("power.gas_ccgt"), Prices));
            int grid = g.AddSource(0, 100_000_000);
            g.SetMerit(grid, PowerPlants.ImportMeritCentsPerMwh(Prices));

            PowerResult r = PowerSolver.Solve(g);
            Assert.That(r.SourceCharge[storage], Is.Zero);
            Assert.That(r.SourceOutput[grid], Is.EqualTo(20_000_000), "the grid serves the load");
            Assert.That(r.SourceOutput[dear], Is.Zero, "the gas plant is not run to fill a battery");
        }

        [Test]
        public void StorageCoversWhatTheCheaperSourcesAndTheGridCannot()
        {
            // 10 MW of sun, a 10 MW grid connection and a 25 MW load: the battery gives the last 5 MW, before a peaker.
            (UtilityGraph g, int cheap, int storage) = Town(10_000_000, 25_000_000, 100_000_000, 20_000_000, 20_000_000);
            int grid = g.AddSource(0, 10_000_000);
            g.SetMerit(grid, PowerPlants.ImportMeritCentsPerMwh(Prices));
            int peaker = g.AddSource(0, 20_000_000);
            g.SetMerit(peaker, PowerPlants.MeritCentsPerMwh(Type("power.gas_peaker"), Prices));

            PowerResult r = PowerSolver.Solve(g);
            Assert.That(r.SourceOutput[cheap], Is.EqualTo(10_000_000));
            Assert.That(r.SourceOutput[grid], Is.EqualTo(10_000_000));
            Assert.That(r.SourceOutput[storage], Is.EqualTo(5_000_000), "the battery takes the peak");
            Assert.That(r.SourceOutput[peaker], Is.Zero);
            Assert.That(r.SourceCharge[storage], Is.Zero, "it does not charge while it gives");
            Assert.That(r.Consumer.All(c => c == PowerService.On), Is.True);
        }

        [Test]
        public void StorageDoesNotChargeDuringARotaCut()
        {
            // 10 MW for 15 MW of load: one block is shed and 3 MW is left over, which the empty battery may not take.
            FacilityType battery = Type(PowerStorage.BatteryTypeId);
            var g = new UtilityGraph(UtilityKind.Power);
            int town = g.AddNode(0);
            g.AddSource(town, 10_000_000);
            g.AddConsumer(town, 8_000_000);
            g.AddConsumer(town, 7_000_000);
            int storage = g.AddSource(town, 0);
            g.SetStorage(storage, 0, 10_000_000, PowerStorage.DischargeMeritCentsPerMwh(battery, Prices), PowerStorage.ChargeBelowCentsPerMwh(battery, Prices));

            PowerResult r = PowerSolver.Solve(g);
            Assert.That(r.Count(PowerService.Shed), Is.GreaterThan(0));
            Assert.That(r.SourceCharge[storage], Is.Zero);
        }

        [Test]
        public void TheSameGridChargesTheSameWay()
        {
            PowerResult Run()
            {
                (UtilityGraph g, _, _) = Town(50_000_000, 20_000_000, 100_000_000, 0, 20_000_000);
                FacilityType pumped = Type(PowerStorage.PumpedTypeId);
                int second = g.AddSource(1, 0);
                g.SetStorage(second, 0, 40_000_000, PowerStorage.DischargeMeritCentsPerMwh(pumped, Prices), PowerStorage.ChargeBelowCentsPerMwh(pumped, Prices));
                return PowerSolver.Solve(g);
            }

            PowerResult a = Run();
            PowerResult b = Run();
            Assert.That(a.SourceCharge, Is.EqualTo(b.SourceCharge));
            Assert.That(a.LinkFlow, Is.EqualTo(b.LinkFlow));
            Assert.That(a.SourceCharge.Sum(), Is.EqualTo(30_000_000), "both share the 30 MW spare");
            Assert.That(a.SourceCharge[2], Is.EqualTo(30_000_000), "the pickier pumped storage (lower threshold) charges first");
        }
    }
}
