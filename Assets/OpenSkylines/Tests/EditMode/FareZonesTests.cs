using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Fare zones and the fares the player sets over the ruleset's (issue
    /// #187): rings round a centre, a ticket dearer by the zones it covers,
    /// the player's prices with their limits, and the request that puts a
    /// fare change through politics as a fee change is.
    /// </summary>
    public class FareZonesTests
    {
        static FareZones Rings(params float[] radii)
        {
            var z = new FareZones { CentreX = 0, CentreZ = 0 };
            z.Rings.AddRange(radii);
            return z;
        }

        // Stops along the x axis at 0, 1.5 km, 2.5 km and 4 km, on one line.
        static TransitGraph Graph()
        {
            var g = new TransitGraph();
            g.AddStop(1, 0, 0);
            g.AddStop(2, 1500, 0);
            g.AddStop(3, 2500, 0);
            g.AddStop(4, 4000, 0);
            var def = new TransitLine { Id = 1, Mode = TransitMode.Bus, Shape = LineShape.TwoWay };
            def.Outbound.AddRange(new long[] { 1, 2, 3, 4 });
            int n = def.RoundStops().Count;
            g.AddLine(TransitGraph.Line.Of(def, Enumerable.Repeat(90f, n).ToList(), Enumerable.Repeat(1000f, n).ToList(), 600));
            return g;
        }

        static Journey Ride(long from, long to)
        {
            var j = new Journey { InVehicleSeconds = 600, InVehicleMetres = 2000 };
            j.Legs.Add(new TransitLeg(1, 0, 1));
            j.BoardStops.Add(from);
            j.AlightStops.Add(to);
            return j;
        }

        [Test]
        public void StopsBelongToTheRingTheyStandIn()
        {
            FareZones z = Rings(1000, 2000, 3000);
            Assert.That(z.Count, Is.EqualTo(4));
            Assert.That(z.ZoneOf(0, 0), Is.EqualTo(1));
            Assert.That(z.ZoneOf(600, 800), Is.EqualTo(1), "exactly on the ring is inside it");
            Assert.That(z.ZoneOf(1500, 0), Is.EqualTo(2));
            Assert.That(z.ZoneOf(0, -2500), Is.EqualTo(3));
            Assert.That(z.ZoneOf(9000, 9000), Is.EqualTo(4), "beyond the last ring: the outermost zone");

            TransitGraph g = Graph();
            Assert.That(z.ZonesCovered(g, new long[] { 1, 4 }), Is.EqualTo(4));
            Assert.That(z.ZonesCovered(g, new long[] { 3, 2 }), Is.EqualTo(2), "either direction");
            Assert.That(z.ZonesCovered(g, new long[] { 2, 2 }), Is.EqualTo(1));
            Assert.That(z.ZonesCovered(g, new long[] { 99 }), Is.EqualTo(1), "an unknown stop counts as the centre");
        }

        [Test]
        public void TicketsCostMoreForEveryZoneBeyondTheFirst()
        {
            TransitGraph g = Graph();
            var f = new FareRules { SingleCents = 150, Zones = Rings(1000, 2000, 3000), PerZoneCents = 50 };
            Assert.That(f.FareFor(Ride(1, 4), FareGroup.Adult, false, g), Is.EqualTo(150 + 3 * 50));
            Assert.That(f.FareFor(Ride(2, 3), FareGroup.Adult, false, g), Is.EqualTo(150 + 50));
            Assert.That(f.FareFor(Ride(1, 4), FareGroup.Adult, false), Is.EqualTo(150), "without the graph: no zones");
            Assert.That(f.FareFor(Ride(1, 4), FareGroup.Senior, false, g), Is.EqualTo(150), "concessions apply to the zoned fare");
            Assert.That(f.FareFor(Ride(1, 4), FareGroup.Adult, true, g), Is.EqualTo(4_000 / 44), "the pass covers every zone");

            // Not integrated: every leg is a ticket for the zones it covers.
            var two = new Journey { InVehicleSeconds = 600, InVehicleMetres = 4000 };
            two.Legs.Add(new TransitLeg(1, 0, 1));
            two.Legs.Add(new TransitLeg(1, 1, 3));
            two.BoardStops.AddRange(new long[] { 1, 2 });
            two.AlightStops.AddRange(new long[] { 2, 4 });
            f.Integrated = false;
            Assert.That(f.FareFor(two, FareGroup.Adult, false, g), Is.EqualTo(2 * 150 + 50 + 2 * 50));
        }

        [Test]
        public void ThePlayersFaresGoOverTheRulesets()
        {
            var ruleset = new FareRules { SingleCents = 180, MonthlyPassCents = 4_000, StudentDiscountBp = 2_500 };
            var p = new FarePolicy { Custom = true, SingleCents = 120, MonthlyPassCents = 3_000 };
            FareRules f = p.Apply(ruleset);
            Assert.That(f.SingleCents, Is.EqualTo(120));
            Assert.That(f.MonthlyPassCents, Is.EqualTo(3_000));
            Assert.That(f.StudentDiscountBp, Is.EqualTo(2_500), "concessions stay the ruleset's");
            Assert.That(ruleset.SingleCents, Is.EqualTo(180), "the ruleset's own fares are untouched");

            Assert.That(new FarePolicy { Custom = true }.Apply(ruleset).Kind, Is.EqualTo(FareKind.Free), "no price at all: free transit");
            Assert.That(new FarePolicy { Custom = true, SingleCents = 100 }.Apply(new FareRules { Kind = FareKind.Free }).Kind, Is.EqualTo(FareKind.Flat));

            var zonesOnly = new FarePolicy { PerZoneCents = 40, Zones = Rings(1000) };
            FareRules z = zonesOnly.Apply(ruleset);
            Assert.That(z.SingleCents, Is.EqualTo(180), "not custom: the ruleset's prices");
            Assert.That(z.PerZoneCents, Is.EqualTo(40));
            Assert.That(z.Zones.Rings, Is.EqualTo(new[] { 1000f }));
            zonesOnly.Zones.Rings.Add(5000);
            Assert.That(z.Zones.Rings.Count, Is.EqualTo(1), "the fares in force keep their own copy");

            FarePolicy edit = FarePolicy.From(f, p);
            Assert.That(edit.SameAs(p), Is.True);
            edit.SingleCents += 10;
            Assert.That(edit.SameAs(p), Is.False);
        }

        [Test]
        public void PricesAndRingsHaveLimits()
        {
            Assert.That(new FarePolicy { Custom = true, SingleCents = 200, MonthlyPassCents = 4_000 }.Check(), Is.Null);
            Assert.That(new FarePolicy { SingleCents = -1 }.Check(), Is.Not.Null);
            Assert.That(new FarePolicy { SingleCents = FarePolicy.MaxSingleCents + 1 }.Check(), Is.Not.Null);
            Assert.That(new FarePolicy { MonthlyPassCents = FarePolicy.MaxMonthlyPassCents + 1 }.Check(), Is.Not.Null);
            Assert.That(new FarePolicy { PerZoneCents = FarePolicy.MaxPerZoneCents + 1 }.Check(), Is.Not.Null);
            Assert.That(new FarePolicy { Zones = Rings(1000, 1100) }.Check(), Is.Not.Null, "rings too close");
            Assert.That(new FarePolicy { Zones = Rings(2000, 1000) }.Check(), Is.Not.Null, "rings out of order");
            Assert.That(new FarePolicy { Zones = Rings(Enumerable.Range(1, FareZones.MaxRings + 1).Select(i => i * 1000f).ToArray()) }.Check(), Is.Not.Null);
            Assert.That(new FarePolicy { Zones = Rings(1000, 2000) }.Check(), Is.Null);
        }

        [Test]
        public void AFareChangeIsDecidedAsFeesAre()
        {
            object payload = new object();
            ProposalRequest raise = PlayerRequests.TransitFares(2, 180, 200, 4_000, payload);
            Assert.That(raise.Kind, Is.EqualTo(Decisions.Fees), "the ruleset's approvals for fees decide it");
            Assert.That(raise.Payload, Is.SameAs(payload), "carried out from the player's command once enacted");
            Assert.That(raise.SponsorParty, Is.EqualTo(2));
            Assert.That(raise.CityImpactBp[(int)Topic.Commute], Is.LessThan(0), "dearer fares are unpopular with commuters");
            Assert.That(PlayerRequests.TransitFares(2, 180, 150, 4_000, payload).CityImpactBp[(int)Topic.Commute], Is.GreaterThan(0));
        }

        /// <summary>The lines map draws each ring as a closed circle and writes each zone's number inside it (#567).</summary>
        [Test]
        public void TheMapDrawsTheRingsAndNumbersEachZone()
        {
            FareZones z = Rings(1000, 2000, 3000);
            z.CentreX = 500;
            z.CentreZ = -200;
            var outline = z.Outline(1, 64);
            Assert.That(outline.Count, Is.EqualTo(65));
            Assert.That(outline[0], Is.EqualTo(outline[outline.Count - 1]), "closed");
            foreach ((float x, float zz) in outline)
            {
                Assert.That(System.Math.Sqrt((x - 500) * (x - 500) + (zz + 200) * (zz + 200)), Is.EqualTo(2000).Within(0.5));
            }

            Assert.That(z.Outline(3), Is.Empty, "no such ring");
            Assert.That(z.Outline(-1), Is.Empty);

            var labels = z.LabelPoints();
            Assert.That(labels.Select(l => l.zone), Is.EqualTo(new[] { 1, 2, 3, 4 }));
            foreach ((float x, float lz, int zone) in labels)
            {
                Assert.That(z.ZoneOf(x, lz), Is.EqualTo(zone), $"zone {zone}'s number stands in zone {zone}");
            }

            Assert.That(Rings(1500).LabelPoints().Select(l => Rings(1500).ZoneOf(l.x, l.z)), Is.EqualTo(new[] { 1, 2 }), "one ring");
        }
    }
}
