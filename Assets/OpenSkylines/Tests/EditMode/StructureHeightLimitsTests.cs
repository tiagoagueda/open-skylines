using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Roads.Bridges;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Height limits for every kind of structure (issue #573): lines of
    /// structure (viaducts, bridges' towers, overhead lines) against the
    /// limits, what stands on a bridge's deck, and the protected views a map ships with.
    /// </summary>
    public class StructureHeightLimitsTests
    {
        const float Elevation = 50f;

        // A 3 km precision runway along X through the origin: 45 m inner horizontal out to 4 km.
        static HeightLimitSet WithRunway()
        {
            var limits = new HeightLimitSet(null);
            limits.SetRunway(7, 0, AerodromeClass.International, Elevation, -1500f, 0f, 1500f, 0f);
            return limits;
        }

        static List<(float x, float z)> Line(float z, float x0, float x1, int points)
        {
            var list = new List<(float, float)>();
            for (int i = 0; i < points; i++) list.Add((x0 + (x1 - x0) * i / (points - 1), z));
            return list;
        }

        static List<float> Tops(int points, float top)
        {
            var list = new List<float>();
            for (int i = 0; i < points; i++) list.Add(top);
            return list;
        }

        [Test]
        public void AStructureUnderTheLimitsPassesAndOneOverIsCaughtByHowMuch()
        {
            HeightLimitSet limits = WithRunway();
            var points = Line(3000f, -1000f, 1000f, 21); // in the inner horizontal surface, 95 m world Y
            Assert.That(limits.WorstExcessAlong(points, Tops(21, Elevation + 40f), 5f, out _, out _, out _), Is.EqualTo(0f));

            float over = limits.WorstExcessAlong(points, Tops(21, Elevation + 52f), 5f, out float limit, out float x, out float z);
            Assert.That(over, Is.EqualTo(7f).Within(0.01f));
            Assert.That(limit, Is.EqualTo(Elevation + 45f).Within(0.01f));
            Assert.That(z, Is.EqualTo(3000f).Within(1f));
            Assert.That(limits.SourceAt(x, z), Is.EqualTo(HeightLimitSource.Airport));
        }

        [Test]
        public void OneTallPointAlongALineIsEnough()
        {
            HeightLimitSet limits = WithRunway();
            var points = Line(3000f, -1000f, 1000f, 21);
            List<float> tops = Tops(21, Elevation + 10f);
            tops[13] = Elevation + 60f; // a bridge's tower
            float over = limits.WorstExcessAlong(points, tops, 5f, out _, out float x, out _);
            Assert.That(over, Is.EqualTo(15f).Within(0.01f));
            Assert.That(x, Is.InRange(200f, 300f), "a stretch either side of the tower");
        }

        [Test]
        public void AStretchOnTheGroundIsNeverOverAndNoLimitsMeansNoProblem()
        {
            HeightLimitSet limits = WithRunway();
            var points = Line(0f, -500f, 500f, 11); // along the runway strip itself
            Assert.That(limits.WorstExcessAlong(points, Tops(11, float.NegativeInfinity), 5f, out _, out _, out _), Is.EqualTo(0f));
            Assert.That(new HeightLimitSet(null).WorstExcessAlong(points, Tops(11, 10_000f), 5f, out _, out _, out _), Is.EqualTo(0f));
            Assert.That(limits.WorstExcessAlong(new List<(float, float)> { (0f, 3000f) }, new List<float> { Elevation + 50f }, 2f, out _, out _, out _),
                Is.EqualTo(5f).Within(0.01f), "a single point");
        }

        [Test]
        public void ALineIsReadAlongItsSlopeNotHeldToItsHigherEnd()
        {
            HeightLimitSet limits = WithRunway();
            // A rope climbing out of the inner horizontal surface (95 m) over the conical one (5 %) onto the outer horizontal
            // (200 m), rising 3 % from 60 m: always under, though its far end is far above the inner horizontal.
            var rope = new List<(float x, float z, float top)> { (0f, 3000f, 60f), (0f, 7000f, 60f + 0.03f * 4000f) };
            Assert.That(limits.WorstExcessAlongLine(rope, 3f, out _, out _, out _), Is.EqualTo(0f));
            Assert.That(limits.RefusalAlongLine(rope, 3f), Is.Null);
            var ends = new List<(float x, float z)> { (0f, 3000f), (0f, 7000f) };
            Assert.That(limits.WorstExcessAlong(ends, new List<float> { rope[0].top, rope[1].top }, 3f, out _, out _, out _), Is.GreaterThan(50f),
                "read only at its ends, the stretch is held to its higher end");

            // Steeper, 4 %: over the inner horizontal before it reaches the conical surface.
            var steep = new List<(float x, float z, float top)> { (0f, 3000f, 60f), (0f, 6000f, 60f + 0.04f * 3000f) };
            float over = limits.WorstExcessAlongLine(steep, 3f, out float limit, out _, out float z);
            Assert.That(over, Is.EqualTo(5f).Within(0.5f), "at 4 km: 100 m against 95 m");
            Assert.That(limit, Is.EqualTo(Elevation + 45f).Within(0.5f));
            Assert.That(z, Is.InRange(3950f, 4050f));
            Assert.That(new HeightLimitSet(null).WorstExcessAlongLine(steep, 3f, out _, out _, out _), Is.EqualTo(0f), "no limits, no problem");
        }

        [Test]
        public void AHeliportHasHorizontalSurfacesRoundItsPad()
        {
            var limits = new HeightLimitSet(null);
            const float pad = 30f; // a rooftop pad
            limits.SetAirport(9, AerodromeClass.Heliport, pad, new[] { (0f, -1f, 0f, 1f) });
            Assert.That(limits.LimitAt(0f, 0f), Is.EqualTo(pad), "nothing above the pad");
            Assert.That(limits.LimitAt(200f, 0f), Is.EqualTo(pad + 45f).Within(1e-3f), "inner horizontal, 45 m out to 300 m");
            Assert.That(limits.LimitAt(31f, 0f), Is.EqualTo(pad + 10f).Within(1e-3f), "transitional, one in two up from the pad's side");
            Assert.That(limits.LimitAt(700f, 0f), Is.EqualTo(pad + 45f + 400f * 0.05f).Within(1e-3f), "conical, 5 %");
            Assert.That(limits.LimitAt(1500f, 0f), Is.EqualTo(float.PositiveInfinity), "past the conical surface's 55 m");
            Assert.That(limits.LimitAt(0f, 1f + 11f + 200f), Is.EqualTo(pad + 25f).Within(1e-3f), "under the inner horizontal the approach is lower: one in eight");
            Assert.That(limits.LimitAt(0f, 1f + 11f + 800f), Is.EqualTo(pad + 45f + 511f * 0.05f).Within(0.01f), "further out the conical surface is lower than the approach");
        }

        [Test]
        public void TheOuterHorizontalSurfaceLiesPastTheConicalOne()
        {
            var limits = new HeightLimitSet(null);
            limits.SetRunway(4, 0, AerodromeClass.Regional, Elevation, -1000f, 0f, 1000f, 0f);
            Assert.That(limits.LimitAt(0f, 4000f + 1500f), Is.EqualTo(Elevation + 45f + 75f).Within(1e-3f), "the conical surface's top, 75 m above the inner horizontal");
            Assert.That(limits.LimitAt(0f, 8000f), Is.EqualTo(Elevation + 150f).Within(1e-3f), "outer horizontal, 150 m");
            Assert.That(limits.LimitAt(0f, 10100f), Is.EqualTo(float.PositiveInfinity), "a regional airport's reaches 10 km");
            Assert.That(limits.SourceAt(0f, 8000f), Is.EqualTo(HeightLimitSource.Airport));

            var airfield = new HeightLimitSet(null);
            airfield.SetRunway(5, 0, AerodromeClass.Airfield, Elevation, -400f, 0f, 400f, 0f);
            Assert.That(airfield.LimitAt(0f, 2500f + 1100f + 500f), Is.EqualTo(float.PositiveInfinity), "a small airfield has none");
            Assert.That(ObstacleSurfaces.For(AerodromeClass.International).Reach, Is.GreaterThanOrEqualTo(15000f));
        }

        [Test]
        public void ALineOverTheLimitIsRefusedWithABuildingsWording()
        {
            HeightLimitSet limits = WithRunway();
            var beam = new List<(float x, float z, float top)> { (-500f, 3000f, 100f), (500f, 3000f, 100f) };
            string refusal = limits.RefusalAlongLine(beam, 3f);
            Assert.That(refusal, Is.Not.Null);
            Assert.That(refusal, Is.EqualTo(HeightLimits.Refusal(Elevation + 45f, Elevation, 50f, HeightLimitSource.Airport)), "5 m too tall, as a building would be");
            Assert.That(limits.RefusalAlongLine(new List<(float, float, float)> { (-500f, 3000f, 94f), (500f, 3000f, 94f) }, 3f), Is.Null);
        }

        [Test]
        public void ACableCarsRopeAndTowersAreCheckedAlongTheLine()
        {
            HeightLimitSet limits = WithRunway();
            OpenSkylines.Core.Transit.RopewayType gondola = OpenSkylines.Core.Transit.RopewayCatalog.Type(OpenSkylines.Core.Transit.RopewayCatalog.Gondola);
            List<(float x, float z, float top)> Rope(float ground)
            {
                var stations = new List<(float x, float z)> { (-1500f, 3000f), (1500f, 3000f) };
                OpenSkylines.Core.Transit.RopewayLayout layout = OpenSkylines.Core.Transit.RopewayLayout.Plan(gondola, stations, (x, z) => ground);
                Assert.That(layout.Ok, Is.True, layout.Problem);
                Assert.That(layout.Towers, Is.GreaterThan(0), "a span that long needs towers");
                var rope = new List<(float, float, float)>();
                foreach (OpenSkylines.Core.Transit.RopewaySupport s in layout.Supports) rope.Add((s.X, s.Z, s.Y));
                return rope;
            }

            // On ground 50 m up the rope keeps well under the 95 m inner horizontal surface; on a plateau 45 m higher it cannot.
            Assert.That(limits.RefusalAlongLine(Rope(Elevation), 3f), Is.Null);
            Assert.That(limits.RefusalAlongLine(Rope(Elevation + 45f), 3f), Is.Not.Null);
        }

        [Test]
        public void TowersStandOverTheDeckAtTheirSpansEnds()
        {
            BridgeRules rules = BridgeRules.Default();
            var suspension = new BridgeSpan(0f, 1000f, BridgeType.Suspension);
            float tower = rules.TowerHeight(BridgeType.Suspension, 1000f);
            Assert.That(rules.SuperstructureAt(suspension, 5f), Is.EqualTo(tower));
            Assert.That(rules.SuperstructureAt(suspension, 995f), Is.EqualTo(tower));
            Assert.That(rules.SuperstructureAt(suspension, 500f), Is.EqualTo(tower - rules.CableSag(1000f)).Within(1e-3f), "the cable's low point");

            var stayed = new BridgeSpan(0f, 400f, BridgeType.CableStayed);
            Assert.That(rules.SuperstructureAt(stayed, 200f), Is.EqualTo(0f).Within(1e-3f), "stays meet the deck mid-span");
            Assert.That(rules.SuperstructureAt(stayed, 100f), Is.EqualTo(rules.TowerHeight(BridgeType.CableStayed, 400f) * 0.5f).Within(1e-3f));

            Assert.That(rules.SuperstructureAt(new BridgeSpan(0f, 300f, BridgeType.Arch, above: true), 150f), Is.EqualTo(rules.ArchRise(300f)).Within(1e-3f));
            Assert.That(rules.SuperstructureAt(new BridgeSpan(0f, 300f, BridgeType.Arch), 150f), Is.EqualTo(0f), "an arch under the deck");
            Assert.That(rules.SuperstructureAt(new BridgeSpan(0f, 30f, BridgeType.Viaduct), 15f), Is.EqualTo(0f));
        }

        [Test]
        public void AMapsProtectedViewsGoWithItAboveTheGround()
        {
            var limits = new HeightLimitSet(null);
            float Ground(float x, float z) => x * 0.01f + 20f;
            limits.AddView("St Paul's \"from\" the mound", -2000f, 100f, Ground(-2000f, 100f) + HeightLimits.EyeHeight, 1500f, 300f, Ground(1500f, 300f) + 111f, 5f, 30f);
            string text = ProtectedViewFile.Write(limits, Ground);
            Assert.That(text, Is.Not.Null);

            List<ProtectedViewFile.Entry> entries = ProtectedViewFile.Read(text);
            Assert.That(entries.Count, Is.EqualTo(1));
            Assert.That(entries[0].Name, Is.EqualTo("St Paul's \"from\" the mound"));
            Assert.That(entries[0].TargetHeight, Is.EqualTo(111f).Within(0.01f));

            var loaded = new HeightLimitSet(null);
            Assert.That(ProtectedViewFile.Apply(loaded, entries, Ground), Is.EqualTo(1));
            ProtectedView view = loaded.Views[0];
            Assert.That(view.TargetElevation, Is.EqualTo(limits.Views[0].TargetElevation).Within(0.01f));
            Assert.That(view.EyeElevation, Is.EqualTo(limits.Views[0].EyeElevation).Within(0.01f));
            float onLine = 100f + 200f * 2000f / 3500f; // the sight line's z where it crosses x = 0
            Assert.That(limits.LimitAt(0f, onLine), Is.LessThan(1000f), "the point is in the view's corridor");
            Assert.That(loaded.LimitAt(0f, onLine), Is.EqualTo(limits.LimitAt(0f, onLine)).Within(0.01f));

            Assert.That(ProtectedViewFile.Write(new HeightLimitSet(null), Ground), Is.Null, "no views, no file");
        }

        [Test]
        public void AHostileViewsFileGivesNoneOrOnlyItsWholeEntries()
        {
            Assert.That(ProtectedViewFile.Read("not json"), Is.Empty);
            Assert.That(ProtectedViewFile.Read("{\"views\": 3}"), Is.Empty);
            Assert.That(ProtectedViewFile.Read(null), Is.Empty);
            var entries = ProtectedViewFile.Read(
                "{\"views\": [ {\"eye\": [0, 0]}, {\"eye\": [0, 0], \"target\": [100, 0], \"targetHeight\": -5}," +
                " {\"eye\": [0, 0, 1], \"target\": [100, 0]}, {\"eye\": [0, 0], \"target\": [500, 0], \"targetHalfWidth\": 1e9} ] }");
            Assert.That(entries.Count, Is.EqualTo(1), "only the last is whole");
            Assert.That(entries[0].TargetHalfWidth, Is.EqualTo(2000f), "clamped");

            var many = new System.Text.StringBuilder("{\"views\": [");
            for (int i = 0; i < ProtectedViewFile.MaxViews + 50; i++) many.Append(i == 0 ? "" : ",").Append("{\"eye\": [0, 0], \"target\": [100, 0]}");
            Assert.That(ProtectedViewFile.Read(many.Append("]}").ToString()).Count, Is.EqualTo(ProtectedViewFile.MaxViews));
        }
    }
}
