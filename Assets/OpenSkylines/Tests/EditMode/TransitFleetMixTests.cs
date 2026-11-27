using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Tests.EditMode
{
    /// <summary>Mixed fleets on one line (issue #190): the split among types, the runs' order, and the fleet giving each type its vehicles.</summary>
    public class TransitFleetMixTests
    {
        const string City = "bus.city";
        const string Articulated = "bus.articulated";
        const string Municipal = TransitOperator.MunicipalId;

        static FleetShare[] Mix(params (string type, int count)[] shares)
        {
            var mix = new FleetShare[shares.Length];
            for (int i = 0; i < shares.Length; i++) mix[i] = new FleetShare(shares[i].type, shares[i].count);
            return mix;
        }

        [Test]
        public void TheLinesOwnTypeRunsWhatTheMixLeaves()
        {
            List<FleetShare> s = FleetMix.Split(City, 5, Mix((Articulated, 2)));
            Assert.That(s.Count, Is.EqualTo(2));
            Assert.That(s[0].TypeId, Is.EqualTo(City));
            Assert.That(s[0].Count, Is.EqualTo(3));
            Assert.That(s[1].TypeId, Is.EqualTo(Articulated));
            Assert.That(s[1].Count, Is.EqualTo(2));

            // No mix: all of the line's type.
            s = FleetMix.Split(City, 4, null);
            Assert.That(s.Count, Is.EqualTo(1));
            Assert.That(s[0].Count, Is.EqualTo(4));

            // The mix asks for more than the line runs: cut to the total, the line's own type gets none.
            s = FleetMix.Split(City, 3, Mix((Articulated, 2), ("bus.midi", 4)));
            Assert.That(s.Count, Is.EqualTo(2));
            Assert.That(s[0].TypeId, Is.EqualTo(Articulated));
            Assert.That(s[0].Count, Is.EqualTo(2));
            Assert.That(s[1].Count, Is.EqualTo(1));

            // Repeats merge; nothing for a line with no vehicles.
            s = FleetMix.Split(City, 6, Mix((Articulated, 1), (Articulated, 2), (City, 1)));
            Assert.That(s.Count, Is.EqualTo(2));
            Assert.That(s[0].Count, Is.EqualTo(3));
            Assert.That(s[1].Count, Is.EqualTo(3));
            Assert.That(FleetMix.Split(City, 0, Mix((Articulated, 2))), Is.Empty);
        }

        [Test]
        public void RunsSpreadTheTypesEvenly()
        {
            List<int> order = FleetMix.Interleave(new List<List<int>> { new List<int> { 1, 2, 3 }, new List<int> { 10, 11 } });
            Assert.That(order, Is.EqualTo(new[] { 1, 10, 2, 11, 3 }));

            order = FleetMix.Interleave(new List<List<int>> { new List<int> { 1, 2, 3, 4 }, new List<int> { 9 } });
            Assert.That(order, Is.EqualTo(new[] { 1, 2, 9, 3, 4 }));

            order = FleetMix.Interleave(new List<List<int>> { new List<int> { 5, 6 } });
            Assert.That(order, Is.EqualTo(new[] { 5, 6 }));
        }

        [Test]
        public void ALineGetsVehiclesOfEachType()
        {
            var fleet = new TransitFleet();
            Dictionary<int, List<int>> s = fleet.Reconcile(new[] { new FleetDemand(1, City, Municipal, 5, Mix((Articulated, 2))) }, 50, null);
            Assert.That(s[1].Count, Is.EqualTo(5));
            var types = new List<string>();
            foreach (int id in s[1]) types.Add(fleet.Find(id).TypeId);
            Assert.That(types, Is.EqualTo(new[] { City, Articulated, City, Articulated, City }));

            // Each type has its own spare.
            int citySpares = 0, artSpares = 0;
            foreach (FleetVehicle v in fleet.Vehicles)
            {
                if (v.State != FleetVehicleState.Spare) continue;
                if (v.TypeId == City) citySpares++;
                else artSpares++;
            }

            Assert.That(citySpares, Is.EqualTo(1));
            Assert.That(artSpares, Is.EqualTo(1));
            Assert.That(fleet.Vehicles.Count, Is.EqualTo(7));

            // Asking again changes nothing, the same vehicles in the same order.
            Dictionary<int, List<int>> again = fleet.Reconcile(new[] { new FleetDemand(1, City, Municipal, 5, Mix((Articulated, 2))) }, 51, null);
            Assert.That(again[1], Is.EqualTo(s[1]));
            Assert.That(fleet.Vehicles.Count, Is.EqualTo(7));

            // Dropping the articulated buses: they go idle, the city buses buy what is missing.
            s = fleet.Reconcile(new[] { new FleetDemand(1, City, Municipal, 5) }, 52, null);
            foreach (int id in s[1]) Assert.That(fleet.Find(id).TypeId, Is.EqualTo(City));
            int idle = 0;
            foreach (FleetVehicle v in fleet.Vehicles)
            {
                if (v.TypeId == Articulated)
                {
                    Assert.That(v.Line, Is.EqualTo(0));
                    idle++;
                }
            }

            Assert.That(idle, Is.EqualTo(3));

            // Back to the mix: the idle articulated buses come back before any is bought.
            int before = fleet.Vehicles.Count;
            fleet.Reconcile(new[] { new FleetDemand(1, City, Municipal, 5, Mix((Articulated, 2))) }, 53, null);
            Assert.That(fleet.Vehicles.Count, Is.EqualTo(before));
        }

        [Test]
        public void AMixedLineShortOfOneTypeRunsTheOthers()
        {
            var fleet = new TransitFleet();
            Dictionary<int, List<int>> s = fleet.Reconcile(new[] { new FleetDemand(4, City, Municipal, 4, Mix((Articulated, 2))) }, 0,
                (type, op) => type.Id == City);
            Assert.That(s[4].Count, Is.EqualTo(2));
            Assert.That(fleet.Short, Is.EqualTo(new[] { 4 }));

            // A type no one knows: the line runs the rest of its mix.
            s = fleet.Reconcile(new[] { new FleetDemand(4, City, Municipal, 4, Mix(("no.such.bus", 1))) }, 0, null);
            Assert.That(s[4].Count, Is.EqualTo(3));
        }
    }
}
