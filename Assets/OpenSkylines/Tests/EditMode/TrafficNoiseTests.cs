using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Traffic;

namespace OpenSkylines.Tests
{
    /// <summary>Traffic noise (issue #110): emission by kind and speed, decibel sums, falloff, the two layers and their effects.</summary>
    public class TrafficNoiseTests
    {
        // A 2000 m by 2000 m map with 8 m terrain cells, centred on the origin.
        static NumberLayerSet Layers() => new NumberLayerSet(-1000f, -1000f, 2000f, 2000f, 8f);

        static float Busy => TrafficNoise.LinePowerDb(new SegmentTraffic(20f, 2f, 0f, 0f), 1000f, 50f);

        [Test]
        public void DecibelsAddAsEnergies()
        {
            Assert.That(TrafficNoise.Sum(60f, 60f), Is.EqualTo(63.01f).Within(0.01f));
            Assert.That(TrafficNoise.Sum(70f, 50f), Is.EqualTo(70.04f).Within(0.01f));
            Assert.That(TrafficNoise.Sum(float.NegativeInfinity, 55f), Is.EqualTo(55f));
        }

        [Test]
        public void EmissionRisesWithSpeedAndWeight()
        {
            Assert.That(TrafficNoise.LightVehicleDb(100f), Is.GreaterThan(TrafficNoise.LightVehicleDb(50f)));
            Assert.That(TrafficNoise.LightVehicleDb(50f), Is.GreaterThan(TrafficNoise.LightVehicleDb(30f)));
            Assert.That(TrafficNoise.HeavyVehicleDb(50f), Is.GreaterThan(TrafficNoise.LightVehicleDb(50f) + 5f));
            Assert.That(TrafficNoise.TrainDb(80f), Is.GreaterThan(TrafficNoise.TramDb(50f)));
            Assert.That(TrafficNoise.LightVehicleDb(1f), Is.EqualTo(TrafficNoise.LightVehicleDb(TrafficNoise.MinKmh)), "crawling makes the idling noise");
            Assert.That(TrafficNoise.HeavyVehicleDb(130f), Is.EqualTo(TrafficNoise.HeavyVehicleDb(TrafficNoise.HeavyMaxKmh)));
        }

        [Test]
        public void TwiceTheVehiclesIsThreeDecibelsMore()
        {
            float one = TrafficNoise.LinePowerDb(new SegmentTraffic(5f, 0f, 0f, 0f), 200f, 50f);
            float two = TrafficNoise.LinePowerDb(new SegmentTraffic(10f, 0f, 0f, 0f), 200f, 50f);
            Assert.That(two - one, Is.EqualTo(3.01f).Within(0.01f));
            Assert.That(float.IsNegativeInfinity(TrafficNoise.LinePowerDb(default, 200f, 50f)));
            Assert.That(TrafficNoise.LinePowerDb(new SegmentTraffic(0f, 1f, 0f, 0f), 200f, 50f),
                Is.GreaterThan(TrafficNoise.LinePowerDb(new SegmentTraffic(1f, 0f, 0f, 0f), 200f, 50f)), "a lorry is louder than a car");
        }

        [Test]
        public void ABusyStreetIsAboutSixtyFiveDecibelsAtTenMetres()
        {
            // 1000 cars an hour at 50 km/h: 0.02 cars a metre.
            float power = TrafficNoise.LinePowerDb(new SegmentTraffic(20f, 0f, 0f, 0f), 1000f, 50f);
            Assert.That(TrafficNoise.LevelBeside(power, 10f), Is.InRange(60f, 70f));
        }

        [Test]
        public void LevelFallsWithDistanceAndReachIsWhereItMeetsTheFloor()
        {
            float power = Busy;
            Assert.That(TrafficNoise.LevelBeside(power, 10f), Is.GreaterThan(TrafficNoise.LevelBeside(power, 50f)));
            Assert.That(TrafficNoise.LevelBeside(power, 50f), Is.GreaterThan(TrafficNoise.LevelBeside(power, 200f)));
            float reach = TrafficNoise.Reach(power);
            Assert.That(reach, Is.GreaterThan(TrafficNoise.MinDistance).And.LessThan(TrafficNoise.MaxReach));
            Assert.That(TrafficNoise.LevelBeside(power, reach), Is.EqualTo(TrafficNoise.FloorDb).Within(0.05f));
            Assert.That(TrafficNoise.Reach(20f), Is.EqualTo(0f), "too quiet to be heard anywhere");
        }

        [Test]
        public void AFiniteLineMatchesTheLongLineBesideItsMiddle()
        {
            var line = new NoiseLine(-900f, 0f, 900f, 0f, Busy);
            Assert.That(TrafficNoise.LevelFrom(line, 0f, 20f), Is.EqualTo(TrafficNoise.LevelBeside(Busy, 20f)).Within(0.1f));
            // Past its end it is quieter than beside it at the same distance from the line's axis.
            Assert.That(TrafficNoise.LevelFrom(line, 950f, 20f), Is.LessThan(TrafficNoise.LevelFrom(line, 0f, 20f) - 2f));
        }

        [Test]
        public void BuildFillsTheFieldAroundTheRoadAndTheFineStripBesideIt()
        {
            NumberLayerSet layers = Layers();
            NumberLayer field = TrafficNoise.Field(layers), near = TrafficNoise.Near(layers);
            Assert.That(field.CellSize, Is.EqualTo(8f));
            Assert.That(near.CellSize, Is.EqualTo(2f));
            Assert.That(field.Kind, Is.EqualTo(NumberLayerKind.Derived));

            TrafficNoise.Build(new List<NoiseLine> { new NoiseLine(-500f, 0f, 500f, 0f, Busy) }, field, near);
            Assert.That(field.IsEmpty, Is.False);
            Assert.That(near.IsEmpty, Is.False);
            Assert.That(field.Sample(0f, 16f), Is.EqualTo(TrafficNoise.LevelBeside(Busy, 16f)).Within(1f));
            Assert.That(field.Sample(0f, 16f), Is.GreaterThan(field.Sample(0f, 80f)));
            Assert.That(field.Sample(0f, 900f), Is.EqualTo(0f), "far away: under the floor");

            // Along the road the fine layer holds the exact level; past the strip it holds nothing.
            Assert.That(near.Sample(0f, 6f), Is.EqualTo(TrafficNoise.LevelBeside(Busy, 6f)).Within(0.3f));
            Assert.That(near.Nearest(0f, 60f), Is.EqualTo(0f));
            Assert.That(TrafficNoise.LevelAt(layers, 0f, 6f), Is.EqualTo(near.Sample(0f, 6f)));
            Assert.That(TrafficNoise.LevelAt(layers, 0f, 60f), Is.EqualTo(field.Sample(0f, 60f)));
            Assert.That(TrafficNoise.LevelAt(null, 0f, 0f), Is.EqualTo(0f));
        }

        [Test]
        public void TwoEqualRoadsTogetherAreThreeDecibelsLouder()
        {
            NumberLayerSet one = Layers(), two = Layers();
            var line = new NoiseLine(-500f, 0f, 500f, 0f, Busy);
            TrafficNoise.Build(new List<NoiseLine> { line }, TrafficNoise.Field(one), TrafficNoise.Near(one));
            TrafficNoise.Build(new List<NoiseLine> { line, line }, TrafficNoise.Field(two), TrafficNoise.Near(two));
            Assert.That(TrafficNoise.LevelAt(two, 0f, 40f) - TrafficNoise.LevelAt(one, 0f, 40f), Is.EqualTo(3.01f).Within(0.05f));
            Assert.That(TrafficNoise.LevelAt(two, 0f, 10f) - TrafficNoise.LevelAt(one, 0f, 10f), Is.EqualTo(3.01f).Within(0.05f));
        }

        sealed class Wall : INoiseAttenuation
        {
            // Ten decibels lost by anything heard across z = 20.
            public float Db(float sourceX, float sourceZ, float listenerX, float listenerZ) => (sourceZ < 20f) != (listenerZ < 20f) ? 10f : 0f;
        }

        [Test]
        public void AttenuationTakesItsDecibelsOffBehindTheBarrier()
        {
            NumberLayerSet open = Layers(), walled = Layers();
            var lines = new List<NoiseLine> { new NoiseLine(-500f, 0f, 500f, 0f, Busy) };
            TrafficNoise.Build(lines, TrafficNoise.Field(open), TrafficNoise.Near(open));
            TrafficNoise.Build(lines, TrafficNoise.Field(walled), TrafficNoise.Near(walled), new Wall());
            Assert.That(TrafficNoise.LevelAt(walled, 0f, 10f), Is.EqualTo(TrafficNoise.LevelAt(open, 0f, 10f)), "in front of the wall");
            Assert.That(TrafficNoise.LevelAt(open, 0f, 64f) - TrafficNoise.LevelAt(walled, 0f, 64f), Is.EqualTo(10f).Within(0.05f));
        }

        [Test]
        public void BuildingTwiceGivesTheSameCells()
        {
            var lines = new List<NoiseLine>
            {
                new NoiseLine(-300f, -40f, 200f, 60f, Busy),
                new NoiseLine(200f, 60f, 260f, 300f, Busy - 6f),
                new NoiseLine(-100f, -400f, -100f, 400f, Busy + 4f),
            };

            byte[] Bytes()
            {
                NumberLayerSet layers = Layers();
                // Built into saved copies of the layers, so Write writes them.
                var field = new NumberLayer("a", NumberLayerKind.Saved, -1000f, -1000f, 2000f, 2000f, 8f, 0, 0f, 0f, TrafficNoise.MaxDb, 0.01f);
                var near = new NumberLayer("b", NumberLayerKind.Saved, -1000f, -1000f, 2000f, 2000f, 8f, -2, 0f, 0f, TrafficNoise.MaxDb, 0.01f);
                TrafficNoise.Build(lines, field, near);
                var stream = new MemoryStream();
                using (var writer = new BinaryWriter(stream))
                {
                    field.Write(writer);
                    near.Write(writer);
                }

                return stream.ToArray();
            }

            Assert.That(Bytes(), Is.EqualTo(Bytes()));
        }

        [Test]
        public void RebuildingReplacesTheOldNoise()
        {
            NumberLayerSet layers = Layers();
            NumberLayer field = TrafficNoise.Field(layers), near = TrafficNoise.Near(layers);
            TrafficNoise.Build(new List<NoiseLine> { new NoiseLine(-500f, 0f, 500f, 0f, Busy) }, field, near);
            TrafficNoise.Build(new List<NoiseLine>(), field, near);
            Assert.That(field.IsEmpty && near.IsEmpty, "the road went quiet");
            Assert.That(TrafficNoise.Field(layers), Is.SameAs(field), "same settings: the same layer");
        }

        [Test]
        public void EffectsOnHomesAndLand()
        {
            Assert.That(TrafficNoise.QualityPenalty(45f), Is.EqualTo(0));
            Assert.That(TrafficNoise.QualityPenalty(60f), Is.EqualTo(10));
            Assert.That(TrafficNoise.QualityPenalty(90f), Is.EqualTo(TrafficNoise.MaxQualityPenalty));
            Assert.That(TrafficNoise.LandValuePermille(50f), Is.EqualTo(1000));
            Assert.That(TrafficNoise.LandValuePermille(60f), Is.EqualTo(900));
            Assert.That(TrafficNoise.LandValuePermille(100f), Is.EqualTo(700));
            Assert.That(TrafficNoise.NoiseBp(30f), Is.EqualTo(0));
            Assert.That(TrafficNoise.NoiseBp(75f), Is.EqualTo(10_000));
        }

        [Test]
        public void TrafficAveragesBlend()
        {
            var average = new SegmentTraffic(10f, 2f, 0f, 1f);
            SegmentTraffic next = SegmentTraffic.Blend(average, new SegmentTraffic(20f, 0f, 1f, 1f), 0.5f);
            Assert.That(next, Is.EqualTo(new SegmentTraffic(15f, 1f, 0.5f, 1f)));
            Assert.That(default(SegmentTraffic).IsEmpty);
            Assert.That(next.IsEmpty, Is.False);
        }
    }
}
