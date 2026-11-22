using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Roads.Bridges;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Bridges chosen from a road's profile: where structures go, where piers
    /// stand, which type spans each gap, headroom over boats, roads and roofs,
    /// and the price. True scale, metres, world Y up.
    /// </summary>
    public class BridgeDesignTests
    {
        const float Width = 12f;
        static readonly BridgeRules Rules = BridgeRules.Default();

        /// <summary>Stations every 4 m along a road <paramref name="length"/> long.</summary>
        static List<BridgeStation> Profile(float length, Func<float, float> deck, Func<float, float> ground, Func<float, float> water = null)
        {
            var list = new List<BridgeStation>();
            int n = (int)Math.Ceiling(length / 4f);
            for (int k = 0; k <= n; k++)
            {
                float x = length * k / n;
                list.Add(new BridgeStation(x, deck(x), ground(x), water?.Invoke(x) ?? float.NaN));
            }

            return list;
        }

        /// <summary>A river <paramref name="wide"/> metres wide centred at <paramref name="centre"/>, its surface at 0 m and its bed 6 m down; banks at 2 m.</summary>
        static Func<float, float> RiverBed(float centre, float wide) => x => Math.Abs(x - centre) < wide * 0.5f ? -6f : 2f;
        static Func<float, float> RiverSurface(float centre, float wide) => x => Math.Abs(x - centre) < wide * 0.5f ? 0f : float.NaN;

        static BridgeDesign Design(List<BridgeStation> stations, BridgeStyle style = BridgeStyle.Auto, params BridgeObstacle[] obstacles) =>
            BridgeDesigner.Design(stations, obstacles, Width, style, Rules);

        static IEnumerable<float> AllPiers(BridgeDesign d) => d.Structures.SelectMany(s => s.Piers);

        [Test]
        public void ARoadOnTheGroundHasNoBridge()
        {
            BridgeDesign d = Design(Profile(400f, x => 10f, x => 10f));
            Assert.That(d.Structures, Is.Empty);
            Assert.That(d.Valid, Is.True);
            Assert.That(d.Cost, Is.Zero);
        }

        [Test]
        public void AValleyGetsAViaductWithPiersAtMostFiftyMetresApartWhereItIsLow()
        {
            // Deck level at 30 m; the ground dips to 10 m over the middle 300 m (20 m piers).
            BridgeDesign d = Design(Profile(600f, x => 30f, x => x > 150f && x < 450f ? 10f : 29f));

            Assert.That(d.Structures, Has.Count.EqualTo(1));
            BridgeStructure s = d.Structures[0];
            Assert.That(s.From, Is.EqualTo(144f).Within(5f));
            Assert.That(s.To, Is.EqualTo(456f).Within(5f));
            Assert.That(s.Spans.All(x => x.Length <= 50f && x.Length >= Rules.MinSpan), Is.True);
            Assert.That(s.Spans.All(x => x.Type == BridgeType.Viaduct), Is.True, "20 m piers: a plain viaduct");
            Assert.That(d.Valid, Is.True);

            // 312 m of 12 m deck at about 2,500 EUR a square metre, more for the 20 m piers.
            Assert.That(d.Cost, Is.GreaterThan(312.0 * Width * 2_500.0));
            Assert.That(d.Cost, Is.LessThan(312.0 * Width * 4_500.0));
        }

        [Test]
        public void TallPiersStandFurtherApart()
        {
            BridgeDesign low = Design(Profile(600f, x => 30f, x => x > 100f && x < 500f ? 15f : 29f));
            BridgeDesign high = Design(Profile(600f, x => 90f, x => x > 100f && x < 500f ? 15f : 89f));
            Assert.That(high.Structures[0].Spans.Count, Is.LessThan(low.Structures[0].Spans.Count));
            Assert.That(high.Structures[0].Spans.Any(s => s.Type == BridgeType.Girder), Is.True, "75 m piers carry girders over 70 m spans");
        }

        [Test]
        public void ARiverBridgeKeepsItsChannelFreeOfPiersAndClearsBoats()
        {
            // A 60 m river: small boats, 5 m headroom, a 36 m channel. Deck 12 m above the water.
            BridgeDesign d = Design(Profile(300f, x => 12f, RiverBed(150f, 60f), RiverSurface(150f, 60f)));

            Assert.That(d.Valid, Is.True, string.Join(", ", d.Issues.Select(i => i.Kind)));
            Assert.That(d.Structures, Has.Count.EqualTo(1));
            Assert.That(d.OnStructure(150f), Is.True);
            foreach (float pier in AllPiers(d))
            {
                Assert.That(pier < 150f - 18f || pier > 150f + 18f, Is.True, $"pier at {pier} m stands in the channel");
            }
        }

        [Test]
        public void ALowDeckOverANavigableRiverIsRefusedWithTheHeightMissing()
        {
            // 60 m river: 5 m headroom above the water. A deck 4 m above the water with a 1.5 m deep viaduct falls 2.5 m short.
            BridgeDesign d = Design(Profile(300f, x => 4f, RiverBed(150f, 60f), RiverSurface(150f, 60f)));

            BridgeIssue issue = d.Issues.Single(i => i.Over == ObstacleKind.Channel);
            Assert.That(issue.Kind, Is.EqualTo(BridgeIssueKind.LowClearance));
            Assert.That(issue.Short, Is.EqualTo(2.5f).Within(0.3f));
        }

        [Test]
        public void AStreamIsSpannedWithoutAPierInIt()
        {
            // 12 m stream: too narrow for boats, so no pier in it; 1 m freeboard only.
            BridgeDesign d = Design(Profile(200f, x => 4f, RiverBed(100f, 12f), RiverSurface(100f, 12f)));

            Assert.That(d.Valid, Is.True, string.Join(", ", d.Issues.Select(i => $"{i.Kind} {i.Over} {i.Short}")));
            Assert.That(AllPiers(d).All(p => p < 94f - Rules.PierMargin + 0.01f || p > 106f + Rules.PierMargin - 0.01f), Is.True);
            Assert.That(d.Structures.Single().Length, Is.LessThan(40f), "a short bridge, not a viaduct the whole way");
        }

        [Test]
        public void AWideEstuaryGetsACableStayedMainSpanOverItsShippingChannel()
        {
            // 1.5 km of water: ships, 45 m headroom, a 300 m channel over the deepest part. Deck 60 m up.
            Func<float, float> bed = x => x > 250f && x < 1750f ? (Math.Abs(x - 1000f) < 200f ? -25f : -8f) : 3f;
            Func<float, float> surface = x => x > 250f && x < 1750f ? 0f : float.NaN;
            BridgeDesign d = Design(Profile(2000f, x => 60f, bed, surface));

            Assert.That(d.Valid, Is.True, string.Join(", ", d.Issues.Select(i => $"{i.Kind} {i.Over} {i.Short}")));
            BridgeSpan main = d.Main;
            Assert.That(main.Length, Is.GreaterThanOrEqualTo(300f));
            Assert.That(main.Type, Is.EqualTo(BridgeType.CableStayed));
            Assert.That((main.From + main.To) * 0.5f, Is.EqualTo(1000f).Within(10f), "over the deepest water");
            Assert.That(d.Structures.Single().PiersInWater, Is.GreaterThan(10), "the approach viaducts stand in the water");
        }

        [Test]
        public void AGapLongerThanAnyBridgeIsRefused()
        {
            var nothing = new BridgeObstacle(ObstacleKind.Structure, 100f, 2_600f, 0f, noPiers: true);
            BridgeDesign d = Design(Profile(2_700f, x => 80f, x => 0f), BridgeStyle.Auto, nothing);
            BridgeIssue issue = d.Issues.Single();
            Assert.That(issue.Kind, Is.EqualTo(BridgeIssueKind.SpanTooLong));
            Assert.That(issue.Type, Is.EqualTo(BridgeType.Suspension));
        }

        [Test]
        public void AViaductPassesOverARoadWithoutAPierOnItAndWithItsClearance()
        {
            // A road 15 m wide crosses at 100-115 m; its traffic needs 4.5 m.
            var road = new BridgeObstacle(ObstacleKind.Road, 100f, 115f, 4.5f, noPiers: true);
            BridgeDesign ok = Design(Profile(220f, x => 7f, x => 0f), BridgeStyle.Auto, road);
            Assert.That(ok.Valid, Is.True);
            Assert.That(AllPiers(ok).All(p => p <= 98f + 1e-3f || p >= 117f - 1e-3f), Is.True);

            BridgeDesign low = Design(Profile(220f, x => 5f, x => 0f), BridgeStyle.Auto, road);
            BridgeIssue issue = low.Issues.Single();
            Assert.That(issue.Over, Is.EqualTo(ObstacleKind.Road));
            Assert.That(issue.Short, Is.EqualTo(1f).Within(0.05f));
        }

        [Test]
        public void AnElevatedRoadOverBuildingsClearsTheirRoofs()
        {
            // Two buildings 20 m tall under the road: the deck must clear 22.5 m and no pier stands on them.
            var a = new BridgeObstacle(ObstacleKind.Building, 50f, 80f, 20f + Rules.BuildingClearance, noPiers: true);
            var b = new BridgeObstacle(ObstacleKind.Building, 100f, 130f, 20f + Rules.BuildingClearance, noPiers: true);
            BridgeDesign high = Design(Profile(200f, x => 26f, x => 0f), BridgeStyle.Auto, a, b);
            Assert.That(high.Valid, Is.True);
            Assert.That(AllPiers(high).Any(p => p > 80f && p < 100f), Is.True, "a pier in the street between them");
            Assert.That(AllPiers(high).All(p => p <= 48.01f || (p >= 81.99f && p <= 98.01f) || p >= 131.99f), Is.True);

            BridgeDesign low = Design(Profile(200f, x => 12f, x => 0f), BridgeStyle.Auto, a, b);
            Assert.That(low.Issues.Select(i => i.Over), Has.All.EqualTo(ObstacleKind.Building));
            Assert.That(low.Issues.Max(i => i.Short), Is.EqualTo(12f).Within(0.1f));
        }

        [Test]
        public void AChosenArchSitsUnderTheDeckInAGorgeAndOverItOnTheFlat()
        {
            // A gorge 160 m wide and 80 m deep.
            BridgeDesign gorge = Design(Profile(400f, x => 100f, x => Math.Abs(x - 200f) < 80f ? 20f : 99f), BridgeStyle.Arch);
            BridgeSpan main = gorge.Main;
            Assert.That(main.Type, Is.EqualTo(BridgeType.Arch));
            Assert.That(main.Length, Is.GreaterThanOrEqualTo(Rules.PreferredMainOf(BridgeType.Arch) - 1f));
            Assert.That(main.Above, Is.False, "a deck arch, springing from the gorge's sides");

            BridgeDesign flat = Design(Profile(300f, x => 8f, RiverBed(150f, 60f), RiverSurface(150f, 60f)), BridgeStyle.Arch);
            Assert.That(flat.Main.Type, Is.EqualTo(BridgeType.Arch));
            Assert.That(flat.Main.Above, Is.True, "no room under a low deck: a tied arch over it");
        }

        [Test]
        public void AChosenArchFindsTheLongestSpanAValleyHasRoomFor()
        {
            // A rounded valley 40 m deep: the arch springs where the ground is a sixth of its span under the deck.
            BridgeDesign d = Design(Profile(800f, x => 60f, x => 60f - 40f * (float)Math.Exp(-(x - 400f) * (x - 400f) / (120f * 120f))), BridgeStyle.Arch);
            BridgeSpan main = d.Main;
            Assert.That(main.Type, Is.EqualTo(BridgeType.Arch));
            Assert.That(main.Above, Is.False);
            Assert.That(main.Length, Is.InRange(120f, 170f));
            Assert.That((main.From + main.To) * 0.5f, Is.EqualTo(400f).Within(8f));
            Assert.That(d.Valid, Is.True);
        }

        [Test]
        public void AChosenTypeThatCannotSpanTheGapIsRefused()
        {
            // An 80 m river channel cannot be a 50 m viaduct span.
            BridgeDesign d = Design(Profile(500f, x => 20f, RiverBed(250f, 200f), RiverSurface(250f, 200f)), BridgeStyle.Viaduct);
            BridgeIssue issue = d.Issues.First(i => i.Kind == BridgeIssueKind.StyleCannotSpan);
            Assert.That(issue.Type, Is.EqualTo(BridgeType.Viaduct));
            Assert.That(issue.Short, Is.GreaterThan(30f));
        }

        [Test]
        public void SignatureBridgesCostMoreThanViaductsForTheSameCrossing()
        {
            List<BridgeStation> crossing = Profile(300f, x => 20f, RiverBed(150f, 60f), RiverSurface(150f, 60f));
            double viaduct = Design(crossing, BridgeStyle.Viaduct).Cost;
            double cable = Design(crossing, BridgeStyle.CableStayed).Cost;
            double suspension = Design(crossing, BridgeStyle.Suspension).Cost;
            Assert.That(cable, Is.GreaterThan(viaduct));
            Assert.That(suspension, Is.GreaterThan(cable));
        }

        [Test]
        public void TheSameRoadAlwaysGetsTheSameBridge()
        {
            List<BridgeStation> p = Profile(2000f, x => 50f + x * 0.01f, x => 20f * (float)Math.Sin(x / 90f), x => x > 600f && x < 900f ? 1f : float.NaN);
            BridgeDesign a = Design(p), b = Design(p);
            Assert.That(AllPiers(a), Is.EqualTo(AllPiers(b)));
            Assert.That(a.Cost, Is.EqualTo(b.Cost));
        }

        [Test]
        public void RulesCanBeChangedWithoutTouchingTheDefaults()
        {
            BridgeRules cheap = BridgeRules.Default().Clone();
            cheap.CostPerSquareMetre[(int)BridgeType.Viaduct] = 1_000.0;
            Assert.That(BridgeRules.Default().CostOf(BridgeType.Viaduct), Is.EqualTo(2_500.0));
            List<BridgeStation> p = Profile(600f, x => 30f, x => 10f);
            Assert.That(BridgeDesigner.Design(p, null, Width, BridgeStyle.Auto, cheap).Cost,
                Is.LessThan(BridgeDesigner.Design(p, null, Width, BridgeStyle.Auto, Rules).Cost));
        }
    }
}
