using NUnit.Framework;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Tests
{
    /// <summary>Road prices, upkeep, rebuilding, demolition refunds and owners: the Unity-free parts.</summary>
    public class RoadCostRulesTests
    {
        const long DayMs = 24L * 3600 * 1000;

        /// <summary>100 m of a 12 m local street: two 3.5 m asphalt lanes, two 2.5 m pavements.</summary>
        static RoadCostQuantities LocalStreet(double metres = 100.0)
        {
            var q = new RoadCostQuantities { Class = RoadClass.Local, Length = metres };
            q.AddArea(LaneType.Driving, Surface.Asphalt, 7.0 * metres);
            q.AddArea(LaneType.Sidewalk, Surface.Pavers, 5.0 * metres);
            return q;
        }

        [Test]
        public void ALocalStreetCostsAboutAThousandEurosAMetre()
        {
            RoadCostEstimate e = RoadCostRules.Default().Build(LocalStreet());
            // Lanes: 700 m² x (60 structure + 45 asphalt); pavements: 500 m² x (25 + 60 pavers).
            Assert.That(e[RoadCostItem.Paving], Is.EqualTo(700 * 10_500L + 500 * 8_500L));
            Assert.That(e.Total / 100 / 100, Is.InRange(900, 1_400), "euros a metre");
        }

        [Test]
        public void SupplementsAddTheirOwnItems()
        {
            RoadCostRules r = RoadCostRules.Default();
            RoadCostQuantities q = LocalStreet();
            long bare = r.Build(q).Total;

            q.AddLine(UtilityKind.Water, false, 100);
            q.AddLine(UtilityKind.Power, true, 100);
            q.AddArea(LaneType.Planting, Surface.Grass, 150);
            q.TramTrack = 200;
            q.TramWire = 200;
            q.TrolleybusWire = 200;
            q.ChargePoints = 4;
            q.Charger = ChargerKind.DcFast;
            RoadCostEstimate e = r.Build(q);

            Assert.That(e[RoadCostItem.Utilities], Is.EqualTo(100 * (45_000L + 30_000L)));
            Assert.That(e[RoadCostItem.Trees], Is.EqualTo(150 * 15_000L));
            Assert.That(e[RoadCostItem.TramTrack], Is.EqualTo(200 * 150_000L));
            Assert.That(e[RoadCostItem.Wires], Is.EqualTo(200 * 60_000L + 200 * 40_000L));
            Assert.That(e[RoadCostItem.Chargers], Is.EqualTo(4 * 3_500_000L));
            Assert.That(e.Total, Is.GreaterThan(bare));
        }

        [Test]
        public void MediumVoltageCostsMoreThanLowVoltage()
        {
            RoadCostRules r = RoadCostRules.Default();
            var lv = new RoadCostQuantities { Length = 100 };
            lv.AddLine(UtilityKind.Power, false, 100);
            var mv = new RoadCostQuantities { Length = 100 };
            mv.AddLine(UtilityKind.Power, true, 100);
            Assert.That(r.Build(mv).Total, Is.GreaterThan(r.Build(lv).Total));
        }

        [Test]
        public void MotorwaysAreBuiltStrongerThanLocalStreets()
        {
            RoadCostRules r = RoadCostRules.Default();
            RoadCostQuantities local = LocalStreet();
            RoadCostQuantities motorway = LocalStreet();
            motorway.Class = RoadClass.Motorway;
            Assert.That(r.Build(motorway).Total, Is.GreaterThan(r.Build(local).Total));
            Assert.That(r.UpkeepPerYear(motorway).Total, Is.GreaterThan(r.UpkeepPerYear(local).Total));
        }

        [Test]
        public void UpkeepIsAFewPercentOfThePriceAYear()
        {
            RoadCostRules r = RoadCostRules.Default();
            RoadCostQuantities q = LocalStreet();
            q.AddLine(UtilityKind.Sewage, false, 100);
            long build = r.Build(q).Total, upkeep = r.UpkeepPerYear(q).Total;
            Assert.That(upkeep, Is.GreaterThan(0));
            Assert.That(upkeep * 100 / build, Is.InRange(0, 5), "percent a year");
        }

        [Test]
        public void RebuildingPaysOnlyForWhatGrowsAndTheRework()
        {
            RoadCostRules r = RoadCostRules.Default();
            RoadCostQuantities before = LocalStreet();
            RoadCostQuantities after = LocalStreet();
            after.AddLine(UtilityKind.Fibre, false, 100);

            RoadCostEstimate same = r.Upgrade(before, after, layoutChanged: false);
            Assert.That(same.Total, Is.EqualTo(100 * 8_000L), "only the fibre");

            RoadCostEstimate relaid = r.Upgrade(before, after, layoutChanged: true);
            Assert.That(relaid[RoadCostItem.Paving], Is.EqualTo(r.Build(after)[RoadCostItem.Paving] * r.ReworkBp / RoadCostRules.BasisPoints));

            RoadCostEstimate removing = r.Upgrade(after, before, layoutChanged: false);
            Assert.That(removing.Total, Is.Zero, "nothing is paid back for what goes");
        }

        [Test]
        public void DemolishingARoadSoonAfterGivesItsPriceBack()
        {
            RoadCostRules r = RoadCostRules.Default();
            Assert.That(r.DemolitionCents(1_000_000, 0), Is.EqualTo(1_000_000));
            Assert.That(r.DemolitionCents(1_000_000, DayMs - 1), Is.EqualTo(1_000_000));
            Assert.That(r.DemolitionCents(1_000_000, DayMs), Is.EqualTo(-50_000), "5 % to remove it");
            Assert.That(r.DemolitionCents(1_000_000, -1), Is.EqualTo(-50_000), "old roads have no date");

            r.LaterRefundBp = 2_000;
            r.DemolitionBp = 0;
            Assert.That(r.DemolitionCents(1_000_000, 30 * DayMs), Is.EqualTo(200_000));
        }

        /// <summary>
        /// Issue #543: what comes back is what was paid. A road built free (a
        /// console demo, the scenario editor) gives nothing back however new;
        /// a road that cost more than the list price (a trench, rock) gives that
        /// back; removing an old free road still costs its demolition.
        /// </summary>
        [Test]
        public void ARefundIsWhatWasPaidNotThePriceList()
        {
            RoadCostRules r = RoadCostRules.Default();
            Assert.That(r.DemolitionCents(1_000_000, 0, 0), Is.EqualTo(0), "built free: nothing back");
            Assert.That(r.DemolitionCents(1_000_000, 0, 1_300_000), Is.EqualTo(1_300_000), "paid with a trench: what it cost");
            Assert.That(r.DemolitionCents(1_000_000, 0, -1), Is.EqualTo(1_000_000), "not known (an older save): the price, as before");
            Assert.That(r.DemolitionCents(1_000_000, DayMs, 0), Is.EqualTo(-50_000), "an old free road still costs 5 % to remove");

            r.LaterRefundBp = 2_000;
            Assert.That(r.DemolitionCents(1_000_000, 30 * DayMs, 0), Is.EqualTo(-50_000), "no later refund of money never paid");
            Assert.That(r.DemolitionCents(1_000_000, 30 * DayMs, 500_000), Is.EqualTo(100_000 - 50_000));
        }

        [Test]
        public void TrunkRoadsAndMotorwaysAreTheStates()
        {
            RoadCostRules r = RoadCostRules.Default();
            Assert.That(r.IsState(RoadClass.Trunk), Is.True);
            Assert.That(r.IsState(RoadClass.Motorway), Is.True);
            foreach (RoadClass c in new[] { RoadClass.Local, RoadClass.Collector, RoadClass.Arterial, RoadClass.Rural, RoadClass.Footway })
            {
                Assert.That(r.OwnerOf(c), Is.EqualTo(TransportOwner.Municipal), c.ToString());
            }
        }

        [Test]
        public void CloneIsDeep()
        {
            RoadCostRules a = RoadCostRules.Default();
            RoadCostRules b = a.Clone();
            b.Owners[(int)RoadClass.Local] = TransportOwner.State;
            b.StructurePerSquareMetreCents[(int)RoadClass.Local] = 1;
            b.LinePerMetreCents[(UtilityKind.Water, false)] = 1;
            b.RefundDays = 9;
            Assert.That(a.OwnerOf(RoadClass.Local), Is.EqualTo(TransportOwner.Municipal));
            Assert.That(a.StructurePerSquareMetreCents[(int)RoadClass.Local], Is.EqualTo(6_000));
            Assert.That(a.LinePerMetreCents[(UtilityKind.Water, false)], Is.EqualTo(45_000));
            Assert.That(a.RefundDays, Is.EqualTo(1));
            Assert.That(b.RefundDays, Is.EqualTo(9));
            Assert.That(b.ChargerCents[(int)ChargerKind.DcHigh], Is.EqualTo(9_000_000));
        }
    }
}
