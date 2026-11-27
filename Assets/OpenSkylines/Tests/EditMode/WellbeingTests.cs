using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Air;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Tests
{
    /// <summary>Wellbeing (issue #126): grades, the index, missing layers as neutral, households blended, and the layer.</summary>
    public class WellbeingTests
    {
        // A 2000 m square map with 8 m terrain cells, centred on the origin.
        static NumberLayerSet Set() => new NumberLayerSet(-1000f, -1000f, 2000f, 2000f, 8f);

        static List<WellbeingHome> Homes(int satisfaction, float x = 0f, float z = 0f) =>
            new List<WellbeingHome> { new WellbeingHome(x, z, 4, satisfaction), new WellbeingHome(x + 10f, z, 3, satisfaction) };

        [Test]
        public void GradesRunFromGoodThroughNeutralToBadEitherWayRound()
        {
            // Bad above good (noise).
            Assert.That(Wellbeing.Grade(40f, 45f, 55f, 70f), Is.EqualTo(1f));
            Assert.That(Wellbeing.Grade(50f, 45f, 55f, 70f), Is.EqualTo(0.5f).Within(1e-5f));
            Assert.That(Wellbeing.Grade(55f, 45f, 55f, 70f), Is.EqualTo(0f).Within(1e-6f));
            Assert.That(Wellbeing.Grade(62.5f, 45f, 55f, 70f), Is.EqualTo(-0.5f).Within(1e-5f));
            Assert.That(Wellbeing.Grade(90f, 45f, 55f, 70f), Is.EqualTo(-1f));
            // Bad below good (walkability).
            Assert.That(Wellbeing.Grade(1f, 0.8f, 0.4f, 0f), Is.EqualTo(1f));
            Assert.That(Wellbeing.Grade(0.2f, 0.8f, 0.4f, 0f), Is.EqualTo(-0.5f).Within(1e-5f));
            Assert.That(Wellbeing.Grade(float.NaN, 0.8f, 0.4f, 0f), Is.EqualTo(0f));
        }

        [Test]
        public void TheIndexIsFiftyWhenEveryPartIsNeutralAndSpansTheRange()
        {
            Assert.That(Wellbeing.IndexOf(new float[Wellbeing.PartCount]), Is.EqualTo(50f));
            float[] best = new float[Wellbeing.PartCount], worst = new float[Wellbeing.PartCount];
            for (int p = 0; p < Wellbeing.PartCount; p++)
            {
                best[p] = 1f;
                worst[p] = -1f;
            }

            Assert.That(Wellbeing.IndexOf(best), Is.EqualTo(100f).Within(1e-4f));
            Assert.That(Wellbeing.IndexOf(worst), Is.EqualTo(0f).Within(1e-4f));
        }

        [Test]
        public void WithNoLayersAndContentHouseholdsThePlaceIsNeutral()
        {
            var map = new Wellbeing(new WellbeingInputs { Layers = Set(), Homes = Homes(50) });
            WellbeingBreakdown b = map.At(0f, 0f);
            Assert.That(b.Has(WellbeingPart.Households), Is.True);
            Assert.That(b.Has(WellbeingPart.Environment), Is.False, "a missing layer is left out");
            Assert.That(b.Has(WellbeingPart.Safety), Is.False);
            Assert.That(b.Index, Is.EqualTo(50f).Within(0.5f));
        }

        [Test]
        public void HappyNeighboursRaiseItAndUnhappyOnesLowerIt()
        {
            float happy = new Wellbeing(new WellbeingInputs { Layers = Set(), Homes = Homes(90) }).At(0f, 0f).Index;
            float unhappy = new Wellbeing(new WellbeingInputs { Layers = Set(), Homes = Homes(15) }).At(0f, 0f).Index;
            Assert.That(happy, Is.GreaterThan(55f));
            Assert.That(unhappy, Is.LessThan(45f));
        }

        [Test]
        public void SatisfactionIsBlendedByPeople()
        {
            var homes = new List<WellbeingHome> { new WellbeingHome(0f, 0f, 3, 90), new WellbeingHome(0f, 0f, 1, 10) };
            WellbeingBreakdown b = new Wellbeing(new WellbeingInputs { Layers = Set(), Homes = homes }).At(0f, 0f);
            Assert.That(b.Satisfaction, Is.EqualTo(70f).Within(0.5f));
        }

        [Test]
        public void CrimeDirtyAirAndHeatLowerItWhereTheyAre()
        {
            NumberLayerSet set = Set();
            Crime.Layer(set).Splat(0f, 0f, 200f, 70f, NumberFalloff.Flat, NumberCombine.Replace);
            AirPollution.Layer(set).Splat(0f, 0f, 200f, 40f, NumberFalloff.Flat, NumberCombine.Replace);
            HeatIsland.Layer(set).Splat(0f, 0f, 200f, 7f, NumberFalloff.Flat, NumberCombine.Replace);
            var map = new Wellbeing(new WellbeingInputs { Layers = set, Homes = Homes(50) });
            WellbeingBreakdown b = map.At(0f, 0f);
            Assert.That(b.Grade(WellbeingPart.Safety), Is.EqualTo(-1f));
            Assert.That(b.Grade(WellbeingPart.Environment), Is.EqualTo(-1f));
            Assert.That(b.Grade(WellbeingPart.Heat), Is.EqualTo(-1f));
            Assert.That(b.Index, Is.LessThan(30f));
            Assert.That(b.CrimeIndex, Is.EqualTo(70f).Within(0.01f));

            // Far from it all, the same layers read clean and safe.
            WellbeingBreakdown far = map.At(600f, 600f);
            Assert.That(far.Grade(WellbeingPart.Safety), Is.EqualTo(1f));
            Assert.That(far.Grade(WellbeingPart.Environment), Is.EqualTo(1f));
        }

        [Test]
        public void ServicesAndNatureCountWhereGiven()
        {
            var inputs = new WellbeingInputs
            {
                Layers = Set(), Homes = Homes(50),
                ServicesAt = (x, z) => x < 500f ? 100f : float.NaN,
                NatureNear = (x, z) => true,
            };
            WellbeingBreakdown b = new Wellbeing(inputs).At(0f, 0f);
            Assert.That(b.Grade(WellbeingPart.Services), Is.EqualTo(1f));
            Assert.That(b.Grade(WellbeingPart.Green), Is.EqualTo(Wellbeing.NatureBonus).Within(1e-6f));
            Assert.That(b.Index, Is.GreaterThan(50f));
        }

        [Test]
        public void TheLayerCoversOnlyPlacesWherePeopleLive()
        {
            NumberLayerSet set = Set();
            var map = new Wellbeing(new WellbeingInputs { Layers = set, Homes = Homes(80) });
            NumberLayer layer = Wellbeing.Layer(set);
            Assert.That(layer.Kind, Is.EqualTo(NumberLayerKind.Derived), "never saved");
            int cells = map.Paint(layer);
            Assert.That(cells, Is.GreaterThan(0));
            Assert.That(layer.Sample(0f, 0f), Is.GreaterThan(50f));
            Assert.That(layer.Sample(800f, 800f), Is.EqualTo(0f), "nobody lives there: blank");
            Assert.That(map.MeanAtHomes(), Is.GreaterThan(50f));

            // No households and no building land: an empty layer.
            Assert.That(new Wellbeing(new WellbeingInputs { Layers = set }).Paint(layer), Is.EqualTo(0));
            Assert.That(layer.IsEmpty, Is.True);
        }

        [Test]
        public void EveryPartHasALabel()
        {
            for (int p = 0; p < Wellbeing.PartCount; p++)
            {
                Assert.That(Wellbeing.PartLabel((WellbeingPart)p), Is.Not.Empty);
            }

            Assert.That(Wellbeing.Weights.Length, Is.EqualTo(Wellbeing.PartCount));
            Assert.That(Wellbeing.IndexLabel(90f), Is.EqualTo("Very good"));
            Assert.That(Wellbeing.IndexLabel(50f), Is.EqualTo("Average"));
            Assert.That(Wellbeing.IndexLabel(5f), Is.EqualTo("Very poor"));
        }
    }
}
