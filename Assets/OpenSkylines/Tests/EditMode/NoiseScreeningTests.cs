using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Traffic;

namespace OpenSkylines.Tests
{
    /// <summary>Noise walls and the ground screening traffic noise (issue #111): the insertion loss, walls, hills, cuttings, embankments, and the layers.</summary>
    public class NoiseScreeningTests
    {
        static NumberLayerSet Layers() => new NumberLayerSet(-1000f, -1000f, 2000f, 2000f, 8f);

        static float Busy => TrafficNoise.LinePowerDb(new SegmentTraffic(20f, 2f, 0f, 0f), 1000f, 50f);

        // A long straight road along z = 0 at ground level.
        static NoiseLine Road(float y = 0f) => new NoiseLine(-500f, y, 0f, 500f, y, 0f, Busy);

        static NoiseScreening Flat() => new NoiseScreening((x, z) => 0f);

        static float Loss(NoiseScreening screening, NoiseLine line, float x, float z)
        {
            screening.BeginLine(line, TrafficNoise.MaxReach);
            return screening.Db(x, 0f, x, z);
        }

        [Test]
        public void InsertionLossFollowsThePathDifference()
        {
            Assert.That(NoiseScreening.BarrierDb(0f), Is.EqualTo(0f), "in sight: nothing");
            Assert.That(NoiseScreening.BarrierDb(-1f), Is.EqualTo(0f));
            Assert.That(NoiseScreening.BarrierDb(1e-4f), Is.EqualTo(4.77f).Within(0.05f), "grazing: 10 log 3");
            Assert.That(NoiseScreening.BarrierDb(0.5f), Is.GreaterThan(NoiseScreening.BarrierDb(0.1f)));
            Assert.That(NoiseScreening.BarrierDb(100f), Is.EqualTo(NoiseScreening.MaxDb));
        }

        [Test]
        public void PathDifferenceIsTheDetourOverTheEdge()
        {
            // Source and listener at 0 m, 20 m apart, an edge 3 m high halfway: 2 x sqrt(100 + 9) - 20.
            Assert.That(NoiseScreening.PathDifference(0f, 0f, 20f, 10f, 3f), Is.EqualTo(2f * (float)Math.Sqrt(109.0) - 20f).Within(1e-4f));
            Assert.That(NoiseScreening.PathDifference(0f, 0f, 20f, 10f, -1f), Is.EqualTo(0f), "below the line of sight");
            Assert.That(NoiseScreening.PathDifference(0f, 0f, 20f, 25f, 3f), Is.EqualTo(0f), "beyond the listener");
        }

        [Test]
        public void AWallBesideTheRoadQuietensWhatIsBehindIt()
        {
            NoiseScreening screening = Flat();
            screening.SetWalls(new[] { new NoiseWall(-500f, 6f, 3f, 500f, 6f, 3f) });
            float behind = Loss(screening, Road(), 0f, 40f);
            Assert.That(behind, Is.InRange(9f, 14f), "a 3 m wall 6 m out, a house 40 m away");
            Assert.That(Loss(screening, Road(), 0f, -40f), Is.EqualTo(0f), "the other side has no wall");
            Assert.That(Loss(screening, Road(), 0f, 4f), Is.EqualTo(0f), "between the road and the wall");

            NoiseScreening higher = Flat();
            higher.SetWalls(new[] { new NoiseWall(-500f, 6f, 5f, 500f, 6f, 5f) });
            Assert.That(Loss(higher, Road(), 0f, 40f), Is.GreaterThan(behind), "a higher wall takes more");
        }

        [Test]
        public void FlatGroundAndNoWallsTakeNothing()
        {
            NoiseScreening screening = Flat();
            Assert.That(Loss(screening, Road(), 0f, 40f), Is.EqualTo(0f));
            Assert.That(Loss(screening, Road(), 0f, 400f), Is.EqualTo(0f));
            Assert.That(Loss(new NoiseScreening(null), new NoiseLine(-500f, 0f, 500f, 0f, Busy), 0f, 40f), Is.EqualTo(0f));
        }

        [Test]
        public void AHillHidesTheRoadFromThoseBehindIt()
        {
            // A ridge 10 m high along z = 60, its sides falling 1 in 2.
            var screening = new NoiseScreening((x, z) => Math.Max(0f, 10f - Math.Abs(z - 60f) / 2f));
            var road = new NoiseLine(-500f, 0f, 500f, 0f, Busy);
            Assert.That(Loss(screening, road, 0f, 120f), Is.GreaterThan(12f), "behind the ridge");
            Assert.That(Loss(screening, road, 0f, 60f), Is.EqualTo(0f), "on the top, in sight of the road");
            Assert.That(Loss(screening, road, 0f, 30f), Is.EqualTo(0f), "on the slope facing the road");
        }

        [Test]
        public void ACuttingHidesTheRoadInIt()
        {
            // The road 6 m down in a cutting 20 m wide; the ground beyond is level at its top.
            var screening = new NoiseScreening((x, z) => Math.Abs(z) < 10f ? 0f : 6f);
            Assert.That(Loss(screening, Road(), 0f, 50f), Is.GreaterThan(5f));

            NoiseScreening level = Flat();
            Assert.That(Loss(level, Road(), 0f, 50f), Is.EqualTo(0f));
        }

        [Test]
        public void AnEmbankmentShieldsOnlyTheNearGroundBelowIt()
        {
            // The road on an embankment 8 m high, 16 m wide at the top, its sides falling 1 in 1.5.
            var screening = new NoiseScreening((x, z) => Math.Abs(z) <= 8f ? 8f : Math.Max(0f, 8f - (Math.Abs(z) - 8f) / 1.5f));
            Assert.That(Loss(screening, Road(8f), 0f, 30f), Is.GreaterThan(3f), "at the foot of the bank");
            Assert.That(Loss(screening, Road(8f), 0f, 300f), Is.EqualTo(0f), "far off it is in sight");
        }

        [Test]
        public void WallsFarFromTheRoadAreNotLookedAt()
        {
            NoiseScreening screening = Flat();
            screening.SetWalls(new[] { new NoiseWall(-500f, NoiseScreening.WallReach + 20f, 5f, 500f, NoiseScreening.WallReach + 20f, 5f) });
            Assert.That(Loss(screening, Road(), 0f, 200f), Is.EqualTo(0f));
        }

        [Test]
        public void TheLayersAreQuieterBehindTheWall()
        {
            NumberLayerSet open = Layers(), walled = Layers();
            var lines = new List<NoiseLine> { Road() };
            NoiseScreening screening = Flat();
            screening.SetWalls(new[] { new NoiseWall(-600f, 8f, 4f, 600f, 8f, 4f) });
            TrafficNoise.Build(lines, TrafficNoise.Field(open), TrafficNoise.Near(open), Flat());
            TrafficNoise.Build(lines, TrafficNoise.Field(walled), TrafficNoise.Near(walled), screening);
            Assert.That(TrafficNoise.LevelAt(walled, 0f, -64f), Is.EqualTo(TrafficNoise.LevelAt(open, 0f, -64f)), "the side without a wall");
            Assert.That(TrafficNoise.LevelAt(open, 0f, 64f) - TrafficNoise.LevelAt(walled, 0f, 64f), Is.GreaterThan(8f));
        }

        [Test]
        public void BuildingWithScreeningTwiceGivesTheSameCells()
        {
            var lines = new List<NoiseLine>
            {
                new NoiseLine(-300f, 0f, -40f, 200f, 3f, 60f, Busy),
                new NoiseLine(200f, 3f, 60f, 260f, 8f, 300f, Busy - 6f),
                new NoiseLine(-100f, -400f, -100f, 400f, Busy + 4f),
            };

            byte[] Bytes()
            {
                var screening = new NoiseScreening((x, z) => 5f * (float)Math.Sin(x / 90f) + 4f * (float)Math.Cos(z / 70f));
                screening.SetWalls(new[] { new NoiseWall(-300f, -34f, 3f, 200f, 66f, 6f), new NoiseWall(-94f, -400f, 3f, -94f, 400f, 3f) });
                var field = new NumberLayer("a", NumberLayerKind.Saved, -1000f, -1000f, 2000f, 2000f, 8f, 0, 0f, 0f, TrafficNoise.MaxDb, 0.01f);
                var near = new NumberLayer("b", NumberLayerKind.Saved, -1000f, -1000f, 2000f, 2000f, 8f, -2, 0f, 0f, TrafficNoise.MaxDb, 0.01f);
                TrafficNoise.Build(lines, field, near, screening);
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

        sealed class Fixed : INoiseAttenuation
        {
            public float Db(float sourceX, float sourceZ, float listenerX, float listenerZ) => 2f;
        }

        [Test]
        public void CombinedAttenuationsAddUp()
        {
            NoiseScreening screening = Flat();
            screening.SetWalls(new[] { new NoiseWall(-500f, 6f, 3f, 500f, 6f, 3f) });
            Assert.That(CombinedNoiseAttenuation.Of(screening, null), Is.SameAs(screening));
            Assert.That(CombinedNoiseAttenuation.Of(null, null), Is.Null);
            var both = (INoiseLineAttenuation)CombinedNoiseAttenuation.Of(screening, new Fixed());
            both.BeginLine(Road(), TrafficNoise.MaxReach);
            float alone = Loss(screening, Road(), 0f, 40f);
            both.BeginLine(Road(), TrafficNoise.MaxReach);
            Assert.That(both.Db(0f, 0f, 0f, 40f), Is.EqualTo(alone + 2f).Within(1e-4f));
        }
    }
}
