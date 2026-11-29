using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Tests.EditMode
{
    /// <summary>Auto-replace of worn vehicles (issue #719).</summary>
    public class FleetRenewalTests
    {
        const string City = "bus.city";
        const string Articulated = "bus.articulated";
        const string Municipal = TransitOperator.MunicipalId;

        static TransitFleet Line(int running, out List<FleetDemand> demands)
        {
            var fleet = new TransitFleet();
            demands = new List<FleetDemand> { new FleetDemand(1, City, Municipal, running) };
            fleet.Reconcile(demands, 100, null);
            return fleet;
        }

        static int Count(TransitFleet fleet, string type)
        {
            int n = 0;
            foreach (FleetVehicle v in fleet.Vehicles)
            {
                if (v.TypeId == type) n++;
            }

            return n;
        }

        static void Wear(TransitFleet fleet, int id) => fleet.Find(id).ConditionBp = FleetRenewal.WornConditionBp - 1;

        static int Renew(TransitFleet fleet, List<FleetDemand> demands, ICollection<int> changed = null, bool canBuy = true, bool fits = true) =>
            fleet.Renew(100, demands, op => op == Municipal, (line, model) => fits, model => canBuy, null, changed);

        [Test]
        public void WornIsOldOrInPoorCondition()
        {
            TransitFleet fleet = Line(1, out _);
            FleetVehicle v = fleet.Find(1);
            Assert.That(FleetRenewal.IsWorn(v, 100), Is.False, "new");
            Assert.That(FleetRenewal.IsWorn(v, 100 + 40 * 365), Is.True, "past its life");
            Wear(fleet, 1);
            Assert.That(FleetRenewal.IsWorn(v, 100), Is.True, "in poor condition");
        }

        [Test]
        public void WithoutARuleWornVehiclesStay()
        {
            TransitFleet fleet = Line(2, out List<FleetDemand> demands);
            Wear(fleet, 1);
            Assert.That(Renew(fleet, demands), Is.Zero);
            Assert.That(fleet.Find(1), Is.Not.Null);
        }

        [Test]
        public void AWornVehicleIsReplacedByANewOneOfItsType()
        {
            TransitFleet fleet = Line(3, out List<FleetDemand> demands);
            fleet.SetRenewal(City, City);
            Wear(fleet, 2);
            var changed = new List<int>();
            Assert.That(Renew(fleet, demands, changed), Is.EqualTo(1));
            Assert.That(changed, Is.Empty, "the line's types are as before");
            Assert.That(fleet.Find(2), Is.Null);
            Assert.That(fleet.Vehicles.Count, Is.EqualTo(4));
            Dictionary<int, List<int>> service = fleet.Reconcile(demands, 100, (type, op) => throw new AssertionException("nothing more to buy"));
            Assert.That(service[1], Is.EqualTo(new[] { 1, 3, 4 }), "three running, the new one the spare");
            Assert.That(fleet.Find(5).Line, Is.EqualTo(1));
        }

        [Test]
        public void AnotherModelTakesTheLineOverOneByOne()
        {
            TransitFleet fleet = Line(3, out List<FleetDemand> demands);
            fleet.SetRenewal(City, Articulated);
            Wear(fleet, 1);
            var changed = new List<int>();
            Assert.That(Renew(fleet, demands, changed), Is.EqualTo(1));
            Assert.That(changed, Is.EqualTo(new[] { 1 }));
            Assert.That(demands[0].TypeId, Is.EqualTo(City), "the line keeps its type while it runs one");
            Assert.That(demands[0].Mix[0].TypeId, Is.EqualTo(Articulated));
            Assert.That(demands[0].Mix[0].Count, Is.EqualTo(1));
            Assert.That(fleet.Reconcile(demands, 100, null)[1].Count, Is.EqualTo(3));

            foreach (FleetVehicle v in new List<FleetVehicle>(fleet.Vehicles))
            {
                if (v.TypeId == City) Wear(fleet, v.Id);
            }

            Renew(fleet, demands, changed);
            Assert.That(demands[0].TypeId, Is.EqualTo(Articulated), "none of the old left: the model is the line's own");
            Assert.That(demands[0].Mix, Is.Null);
            Assert.That(fleet.Reconcile(demands, 100, null)[1].Count, Is.EqualTo(3));
            Assert.That(Count(fleet, City), Is.Zero, "the one no line needed any more was sold too");
            Assert.That(Count(fleet, Articulated), Is.EqualTo(4), "three running and one spare");
        }

        [Test]
        public void WhatCannotBeBoughtOrRunIsKept()
        {
            TransitFleet fleet = Line(2, out List<FleetDemand> demands);
            fleet.SetRenewal(City, Articulated);
            Wear(fleet, 1);
            Assert.That(Renew(fleet, demands, canBuy: false), Is.Zero);
            Assert.That(Renew(fleet, demands, fits: false), Is.Zero);
            fleet.Find(1).State = FleetVehicleState.Workshop;
            Assert.That(Renew(fleet, demands), Is.Zero, "it waits until it is out of the workshop");
            Assert.That(fleet.Find(1), Is.Not.Null);
            Assert.That(demands[0].Mix, Is.Null);
        }

        [Test]
        public void AnIdleWornVehicleIsSoldAndNotReplaced()
        {
            TransitFleet fleet = Line(1, out List<FleetDemand> demands);
            FleetVehicle idle = fleet.Buy(TransitVehicleCatalog.Type(City), Municipal, 100);
            FleetVehicle theirs = fleet.Buy(TransitVehicleCatalog.Type(City), "someone.else", 100);
            fleet.SetRenewal(City, City);
            Wear(fleet, idle.Id);
            Wear(fleet, theirs.Id);
            long fetched = 0;
            int before = fleet.Vehicles.Count;
            Assert.That(fleet.Renew(100, demands, op => op == Municipal, null, model => true, (v, cents) => fetched += cents, null), Is.EqualTo(1));
            Assert.That(fleet.Vehicles.Count, Is.EqualTo(before - 1));
            Assert.That(fleet.Find(theirs.Id), Is.Not.Null, "another operator's are theirs to replace");
            Assert.That(fetched, Is.GreaterThan(0));
        }

        [Test]
        public void ALineRunsAtMostFourTypes()
        {
            Assert.That(FleetMix.MaxTypes, Is.EqualTo(4));
            var line = new FleetDemand(1, "a", Municipal, 6, new[] { new FleetShare("b", 2), new FleetShare("c", 1), new FleetShare("d", 1) });
            Assert.That(FleetRenewal.TryMoveOne(line, "a", "e", out _), Is.False);
            Assert.That(FleetRenewal.TryMoveOne(line, "x", "b", out _), Is.False, "it runs none");
            Assert.That(FleetRenewal.TryMoveOne(line, "a", "b", out FleetDemand after), Is.True);
            Assert.That(after.Shares().Find(s => s.TypeId == "b").Count, Is.EqualTo(3));
            Assert.That(after.Shares().Find(s => s.TypeId == "a").Count, Is.EqualTo(1));
        }

        [Test]
        public void TheRulesAreSaved()
        {
            TransitFleet fleet = Line(1, out _);
            fleet.SetRenewal(City, Articulated);
            fleet.SetRenewal(Articulated, Articulated);
            fleet.SetRenewal(Articulated, null);

            var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, true)) fleet.Write(w);
            stream.Position = 0;
            var loaded = new TransitFleet();
            loaded.SetRenewal("old.rule", City);
            using (var r = new BinaryReader(stream, System.Text.Encoding.UTF8, true)) loaded.Read(r);
            Assert.That(loaded.Renewals.Count, Is.EqualTo(1));
            Assert.That(loaded.RenewalOf(City), Is.EqualTo(Articulated));
            Assert.That(stream.Position, Is.EqualTo(stream.Length));

            // A fleet saved before the rules (format 2) has none: it ends where the rules would begin.
            var old = new MemoryStream();
            using (var w = new BinaryWriter(old, System.Text.Encoding.UTF8, true))
            {
                w.Write(1); w.Write(10L); w.Write(0); w.Write(5_000L);
            }

            old.Position = 0;
            using (var r = new BinaryReader(old)) loaded.Read(r, 2);
            Assert.That(loaded.Renewals.Count, Is.Zero);
        }
    }
}
