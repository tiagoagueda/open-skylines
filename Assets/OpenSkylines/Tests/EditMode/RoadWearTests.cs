using NUnit.Framework;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;

namespace OpenSkylines.Tests
{
    /// <summary>Roads wearing with age and traffic, slowing their users, and coming up for repair (<see cref="RoadWear"/>). Pure: runs in .NET too.</summary>
    public sealed class RoadWearTests
    {
        static RoadWearRoad Road(RoadClass roadClass = RoadClass.Arterial, int light = 0, int heavy = 0, float length = 200f, float lanes = 2f) => new RoadWearRoad
        {
            Class = roadClass,
            Length = length,
            Lanes = lanes,
            SurfaceWearRate = 1f,
            Light = light,
            Heavy = heavy,
        };

        [Test]
        public void AnEmptyRoadOnlyAges()
        {
            float hour = RoadWear.HourWear(Road(), 1f);
            Assert.That(hour, Is.EqualTo(1f / (RoadWear.AgeingYears * RoadWear.HoursPerYear)).Within(1e-12f));
        }

        [Test]
        public void HeavyVehiclesWearTheRoadFarMoreThanCars()
        {
            float age = RoadWear.HourWear(Road(), 1f);
            float cars = RoadWear.HourWear(Road(light: 10), 1f) - age;
            float lorries = RoadWear.HourWear(Road(heavy: 10), 1f) - age;
            Assert.That(cars, Is.GreaterThan(0f));
            Assert.That(lorries, Is.GreaterThan(cars * 1000f), "a lorry's axles weigh thousands of cars'");
        }

        [Test]
        public void RoadsBuiltForHeavyTrafficWearSlower()
        {
            float local = RoadWear.HourWear(Road(RoadClass.Local, heavy: 2), 1f);
            float motorway = RoadWear.HourWear(Road(RoadClass.Motorway, heavy: 2), 1f);
            Assert.That(motorway, Is.LessThan(local));
        }

        [Test]
        public void PassesAreCappedAtWhatTheLanesCarry()
        {
            Assert.That(RoadWear.PassesPerHour(0, 100f, 2f), Is.Zero);
            Assert.That(RoadWear.PassesPerHour(1, 100f, 2f), Is.EqualTo(360f).Within(1e-3f));
            Assert.That(RoadWear.PassesPerHour(500, 100f, 2f), Is.EqualTo(2f * RoadWear.MaxPassesPerLaneHour));
        }

        [Test]
        public void MaintenancePutOffMakesRoadsWearFaster()
        {
            Assert.That(RoadWear.BacklogFactor(0, 1000), Is.EqualTo(1f));
            Assert.That(RoadWear.BacklogFactor(500, 1000), Is.EqualTo(1.5f).Within(1e-6f));
            Assert.That(RoadWear.BacklogFactor(5000, 1000), Is.EqualTo(2f));
            Assert.That(RoadWear.HourWear(Road(light: 5), 2f), Is.EqualTo(2f * RoadWear.HourWear(Road(light: 5), 1f)).Within(1e-12f));
        }

        [Test]
        public void AFairRoadDoesNotSlowItsUsersAWornOneDoes()
        {
            Assert.That(RoadWear.SpeedLossPermille(0f), Is.Zero);
            Assert.That(RoadWear.SpeedLossPermille(RoadWear.SlowFrom), Is.Zero);
            Assert.That(RoadWear.SpeedLossPermille(0.7f), Is.GreaterThan(0).And.LessThan(300));
            Assert.That(RoadWear.SpeedLossPermille(1f), Is.EqualTo((int)(RoadWear.MaxSpeedLoss * 1000f)));
        }

        [Test]
        public void ABusyArterialComesUpForRepairInYearsNotDays()
        {
            // About 400 vehicles an hour on a 2 km, two-lane arterial, one in twenty a lorry or a bus.
            var cells = new RoadWearCell[1];
            var roads = new[] { Road(light: 21, heavy: 1, length: 2000f) };
            int hours = 0;
            while (!RoadWear.NeedsRepair(cells[0]) && hours < 50 * 365 * 24)
            {
                RoadWear.Step(cells, roads, 1, 1f);
                hours++;
            }

            float years = hours / RoadWear.HoursPerYear;
            Assert.That(years, Is.GreaterThan(3f).And.LessThan(25f));
        }

        [Test]
        public void RoadsBeingRepairedOrClosedDoNotWear()
        {
            var cells = new[] { new RoadWearCell { Wear = 0.6f, Repairing = true }, new RoadWearCell { Wear = 0.2f }, new RoadWearCell { Wear = 0.2f } };
            RoadWearRoad closed = Road(heavy: 5);
            closed.UnderWorks = true;
            var roads = new[] { Road(heavy: 5), closed, Road(heavy: 5) };
            RoadWear.Step(cells, roads, 3, 1f);
            Assert.That(cells[0].Wear, Is.EqualTo(0.6f));
            Assert.That(cells[1].Wear, Is.EqualTo(0.2f));
            Assert.That(cells[2].Wear, Is.GreaterThan(0.2f));
        }

        [Test]
        public void TheWorstRoadsAreRepairedFirst()
        {
            var cells = new[]
            {
                new RoadWearCell { Wear = 0.6f },
                new RoadWearCell { Wear = 0.3f },
                new RoadWearCell { Wear = 0.9f },
                new RoadWearCell { Wear = 0.95f, Repairing = true },
                new RoadWearCell { Wear = 0.6f },
            };
            Assert.That(RoadWear.RepairQueue(cells, cells.Length), Is.EqualTo(new[] { 2, 0, 4 }));
        }

        [Test]
        public void ResurfacingIsPricedByArea()
        {
            Assert.That(RoadWear.RepairCostCents(100.0, 3000), Is.EqualTo(100L * (3000 + RoadWear.MillingPerSquareMetreCents)));
            Assert.That(RoadWear.RepairCostCents(-5.0, 3000), Is.Zero);
            Assert.That(RoadWear.MaxConcurrentRepairs(0), Is.EqualTo(RoadWear.BaseConcurrentRepairs));
            Assert.That(RoadWear.MaxConcurrentRepairs(1000), Is.EqualTo(RoadWear.BaseConcurrentRepairs + 5));
        }

        [Test]
        public void SidewalksAndVergesAreNotResurfaced()
        {
            Assert.That(RoadWear.IsCarriageway(LaneType.Driving), Is.True);
            Assert.That(RoadWear.IsCarriageway(LaneType.Parking), Is.True);
            Assert.That(RoadWear.IsCarriageway(LaneType.Sidewalk), Is.False);
            Assert.That(RoadWear.IsCarriageway(LaneType.Planting), Is.False);
        }

        [Test]
        public void GroundSinkingUnderARoadBreaksItsSurfaceOncePerClass()
        {
            // #572, settlement classes as the groundwater works number them: 2 slight, 3 moderate, 4 severe.
            Assert.That(RoadWear.AfterSettlement(0f, 0, 1), Is.Zero, "settling ground breaks nothing");
            float slight = RoadWear.AfterSettlement(0f, 0, 2);
            Assert.That(RoadWear.SpeedLossPermille(slight), Is.GreaterThan(0), "cracked paving slows traffic a little");
            Assert.That(RoadWear.NeedsRepair(new RoadWearCell { Wear = slight }), Is.False);

            float moderate = RoadWear.AfterSettlement(slight, 2, 3);
            Assert.That(RoadWear.SpeedLossPermille(moderate), Is.GreaterThan(RoadWear.SpeedLossPermille(slight)));
            Assert.That(RoadWear.NeedsRepair(new RoadWearCell { Wear = moderate }), Is.True, "broken kerbs and a stepped surface call for resurfacing");

            float severe = RoadWear.AfterSettlement(moderate, 3, 4);
            Assert.That(RoadWear.SpeedLossPermille(severe), Is.GreaterThan(RoadWear.SpeedLossPermille(moderate)));

            // A class already taken, or a resurfaced road over ground that sinks no further, takes nothing more.
            Assert.That(RoadWear.AfterSettlement(0.1f, 3, 3), Is.EqualTo(0.1f));
            Assert.That(RoadWear.AfterSettlement(0.1f, 4, 2), Is.EqualTo(0.1f));

            // Wear already worse than the class's stays as it is.
            Assert.That(RoadWear.AfterSettlement(0.9f, 0, 2), Is.EqualTo(0.9f));
        }
    }
}
