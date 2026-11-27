using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;
using OpenSkylines.UI;

namespace OpenSkylines.Tests
{
    /// <summary>The vehicle inspect panel (issue #90): how a vehicle is kept as a target, and what the panel says about it.</summary>
    public class VehicleInspectTests
    {
        [Test]
        public void ALineVehicleKeepsItsLineAndRunAndIsNeverAnAgentId()
        {
            foreach ((int line, int run) in new[] { (1, 0), (7, 3), (702, 41), (1, (1 << 20) - 1) })
            {
                long id = VehicleFacts.RunTarget(line, run);
                Assert.That(VehicleFacts.IsRun(id), Is.True);
                Assert.That(VehicleFacts.RunOf(id), Is.EqualTo((line, run)));
            }

            Assert.That(VehicleFacts.IsRun(0), Is.False, "agent 0");
            Assert.That(VehicleFacts.IsRun(123456), Is.False);
            Assert.That(VehicleFacts.RunTarget(1, 0), Is.Not.EqualTo(VehicleFacts.RunTarget(0, 0)));
        }

        [Test]
        public void KindsComeFromTheDeliveryVehicleAndTheTransitMode()
        {
            Assert.That(VehicleFacts.OfDelivery(DeliveryVehicle.Van), Is.EqualTo(VehicleKind.Van));
            Assert.That(VehicleFacts.OfDelivery(DeliveryVehicle.RigidLorry), Is.EqualTo(VehicleKind.Lorry));
            Assert.That(VehicleFacts.OfDelivery(DeliveryVehicle.ArticulatedLorry), Is.EqualTo(VehicleKind.ArticulatedLorry));
            Assert.That(VehicleFacts.OfTransit(TransitMode.Bus), Is.EqualTo(VehicleKind.Bus));
            Assert.That(VehicleFacts.OfTransit(TransitMode.Trolleybus), Is.EqualTo(VehicleKind.Trolleybus));
            Assert.That(VehicleFacts.OfTransit(TransitMode.LightRail), Is.EqualTo(VehicleKind.Tram));
            Assert.That(VehicleFacts.OfTransit(TransitMode.CommuterRail), Is.EqualTo(VehicleKind.Train));
            foreach (VehicleKind kind in System.Enum.GetValues(typeof(VehicleKind)))
            {
                Assert.That(VehicleFacts.Name(kind), Is.Not.Empty, kind.ToString());
            }
        }

        [Test]
        public void SpeedIsBadOnlyOverTheLimitAndAWarningWhenCrawling()
        {
            const float limit = 50f / 3.6f;
            Assert.That(VehicleFacts.SpeedTone(limit, limit), Is.EqualTo(FactTone.Normal));
            Assert.That(VehicleFacts.SpeedTone(limit * 0.7f, limit), Is.EqualTo(FactTone.Normal));
            Assert.That(VehicleFacts.SpeedTone(limit * 1.3f, limit), Is.EqualTo(FactTone.Bad));
            Assert.That(VehicleFacts.SpeedTone(2f, limit), Is.EqualTo(FactTone.Warning));
            Assert.That(VehicleFacts.SpeedTone(0f, limit), Is.EqualTo(FactTone.Normal), "standing is told by its reason, not the tone");
            Assert.That(VehicleFacts.SpeedTone(10f, 0f), Is.EqualTo(FactTone.Normal), "no limit known");
        }

        [Test]
        public void EveryWaitReasonButNoneIsSaid()
        {
            Assert.That(VehicleFacts.Waiting(0), Is.Null);
            for (int reason = 1; reason <= 6; reason++)
            {
                Assert.That(VehicleFacts.Waiting(reason), Is.Not.Null.And.Not.Empty, reason.ToString());
            }
        }

        [Test]
        public void LoadAndBatteryTones()
        {
            Assert.That(VehicleFacts.LoadTone(20, 30, 80), Is.EqualTo(FactTone.Good));
            Assert.That(VehicleFacts.LoadTone(50, 30, 80), Is.EqualTo(FactTone.Normal));
            Assert.That(VehicleFacts.LoadTone(72, 30, 80), Is.EqualTo(FactTone.Warning));
            Assert.That(VehicleFacts.LoadTone(80, 30, 80), Is.EqualTo(FactTone.Bad));
            Assert.That(VehicleFacts.BatteryTone(800), Is.EqualTo(FactTone.Normal));
            Assert.That(VehicleFacts.BatteryTone(250), Is.EqualTo(FactTone.Warning));
            Assert.That(VehicleFacts.BatteryTone(100), Is.EqualTo(FactTone.Bad));
            Assert.That(VehicleFacts.Cargo(CargoClass.Refrigerated), Is.Not.EqualTo(VehicleFacts.Cargo(CargoClass.General)));
        }

        [Test]
        public void ALineVehicleHeadsForTheNextPlaceAndTheTerminusAfterIt()
        {
            // A two-way line 1 2 3 4 3 2: termini at round places 0 and 3.
            var termini = new List<int> { 0, 3 };
            Assert.That(VehicleFacts.NextPlace(-1, 6), Is.EqualTo(0), "out of the depot");
            Assert.That(VehicleFacts.NextPlace(1, 6), Is.EqualTo(2));
            Assert.That(VehicleFacts.NextPlace(5, 6), Is.EqualTo(0), "round again");
            Assert.That(VehicleFacts.Towards(1, 6, termini), Is.EqualTo(3));
            Assert.That(VehicleFacts.Towards(3, 6, termini), Is.EqualTo(3), "the next place is the terminus");
            Assert.That(VehicleFacts.Towards(4, 6, termini), Is.EqualTo(0));
            Assert.That(VehicleFacts.Towards(2, 6, new List<int>()), Is.EqualTo(-1));
        }

        [Test]
        public void StopsAreNumberedAsThePlayerKnowsThem()
        {
            var outbound = new List<long> { 10, 20, 30 };
            var back = new List<long> { 31, 21 };
            Assert.That(VehicleFacts.StopNumber(20, outbound, back), Is.EqualTo(2));
            Assert.That(VehicleFacts.StopNumber(21, outbound, back), Is.EqualTo(5));
            Assert.That(VehicleFacts.StopNumber(99, outbound, back), Is.EqualTo(0));
            Assert.That(VehicleFacts.StopNumber(30, outbound, null), Is.EqualTo(3));
        }
    }
}
