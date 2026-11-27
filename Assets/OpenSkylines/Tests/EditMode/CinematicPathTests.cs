using System;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Cameras;

namespace OpenSkylines.Tests
{
    public class CinematicPathTests
    {
        const float Eps = 1e-3f;

        static CinematicKey Key(float x, float z, float yaw = 0f, float distance = 100f, float tilt = 0f) =>
            new CinematicKey { X = x, Y = 0f, Z = z, Yaw = yaw, Distance = distance, Tilt = tilt };

        static CinematicPath ThreeKeys()
        {
            var path = new CinematicPath();
            path.Add(Key(0f, 0f, 0f, 50f));
            path.Add(Key(100f, 0f, 90f, 200f), 4f);
            path.Add(Key(100f, 100f, 180f, 800f, 10f), 4f);
            return path;
        }

        [Test]
        public void KeyframesAreSpacedByTheirGap()
        {
            CinematicPath path = ThreeKeys();
            Assert.That(path.Keys[0].Time, Is.EqualTo(0f));
            Assert.That(path.Keys[1].Time, Is.EqualTo(4f));
            Assert.That(path.Keys[2].Time, Is.EqualTo(8f));
            Assert.That(path.Duration, Is.EqualTo(8f));
            path.Loop = true;
            path.LoopGap = 2f;
            Assert.That(path.Duration, Is.EqualTo(10f), "a loop adds the way back");
        }

        [Test]
        public void PlaybackPassesThroughEveryKeyframe()
        {
            CinematicPath path = ThreeKeys();
            for (int i = 0; i < path.Count; i++)
            {
                CinematicKey want = path.Keys[i];
                CinematicKey got = path.Evaluate(want.Time);
                Assert.That(got.X, Is.EqualTo(want.X).Within(Eps));
                Assert.That(got.Z, Is.EqualTo(want.Z).Within(Eps));
                Assert.That(got.Yaw, Is.EqualTo(want.Yaw % 360f).Within(Eps));
                Assert.That(got.Distance, Is.EqualTo(want.Distance).Within(want.Distance * 1e-4f));
                Assert.That(got.Tilt, Is.EqualTo(want.Tilt).Within(Eps));
            }
        }

        [Test]
        public void BeforeTheStartAndAfterTheEndItHolds()
        {
            CinematicPath path = ThreeKeys();
            Assert.That(path.Evaluate(-5f).X, Is.EqualTo(0f).Within(Eps));
            CinematicKey end = path.Evaluate(100f);
            Assert.That(end.X, Is.EqualTo(100f).Within(Eps));
            Assert.That(end.Z, Is.EqualTo(100f).Within(Eps));
        }

        [Test]
        public void TheMoveIsSmoothWithNoJumps()
        {
            CinematicPath path = ThreeKeys();
            const float step = 0.01f;
            float maxStep = 0f;
            CinematicKey previous = path.Evaluate(0f);
            for (float t = step; t <= path.Duration; t += step)
            {
                CinematicKey now = path.Evaluate(t);
                float moved = (float)Math.Sqrt((now.X - previous.X) * (now.X - previous.X) + (now.Z - previous.Z) * (now.Z - previous.Z));
                maxStep = Math.Max(maxStep, moved);
                previous = now;
            }

            // About 240 m in 8 s: never more than a few times the average step.
            Assert.That(maxStep, Is.LessThan(0.3f * 4f));
        }

        [Test]
        public void ItStartsAndStopsGently()
        {
            CinematicPath path = ThreeKeys();
            float early = path.Evaluate(0.05f).X - path.Evaluate(0f).X;
            float middle = path.Evaluate(4.05f).X - path.Evaluate(4f).X;
            Assert.That(middle, Is.GreaterThan(0.3f), "full speed through the middle keyframe");
            Assert.That(early, Is.LessThan(0.2f), "slow off the first keyframe");

            float late = path.Evaluate(8f).Z - path.Evaluate(7.95f).Z;
            Assert.That(late, Is.LessThan(0.2f), "slow into the last keyframe");
        }

        [Test]
        public void YawTurnsTheShortWayRound()
        {
            var path = new CinematicPath();
            path.Add(Key(0f, 0f, 350f));
            path.Add(Key(0f, 0f, 10f), 2f);
            float half = path.Evaluate(1f).Yaw;
            Assert.That(half > 355f || half < 5f, $"through north, not round the long way: {half}");
        }

        [Test]
        public void DistanceMovesOnALogScale()
        {
            var path = new CinematicPath();
            path.Add(Key(0f, 0f, 0f, 10f));
            path.Add(Key(0f, 0f, 0f, 1000f), 2f);
            Assert.That(path.Evaluate(1f).Distance, Is.EqualTo(100f).Within(0.5f), "halfway in time is halfway in zoom");
        }

        [Test]
        public void ALoopClosesBackOnTheFirstKeyframe()
        {
            CinematicPath path = ThreeKeys();
            path.Loop = true;
            path.LoopGap = 4f;
            CinematicKey back = path.Evaluate(12f);
            Assert.That(back.X, Is.EqualTo(0f).Within(Eps));
            Assert.That(back.Z, Is.EqualTo(0f).Within(Eps));
            Assert.That(back.Distance, Is.EqualTo(50f).Within(0.01f));

            // Going round again gives the same views.
            Assert.That(path.Evaluate(12f + 5f).X, Is.EqualTo(path.Evaluate(5f).X).Within(Eps));

            // And no jump where the lap closes.
            float before = path.Evaluate(11.99f).X;
            float after = path.Evaluate(12.01f).X;
            Assert.That(Math.Abs(after - before), Is.LessThan(1f));

            // The way back turns the short way: 180° to 0° (or 360°) through 270°.
            float yaw = path.Evaluate(10f).Yaw;
            Assert.That(yaw, Is.GreaterThan(200f).And.LessThan(340f));
        }

        [Test]
        public void OneKeyframeIsAStillShot()
        {
            var path = new CinematicPath();
            path.Add(Key(5f, 6f, 30f, 80f, 3f));
            CinematicKey k = path.Evaluate(2f);
            Assert.That(path.Duration, Is.EqualTo(0f));
            Assert.That(k.X, Is.EqualTo(5f));
            Assert.That(k.Distance, Is.EqualTo(80f));
        }

        [Test]
        public void RetimeSpacesKeyframesEvenly()
        {
            CinematicPath path = ThreeKeys();
            path.Retime(1.5f);
            Assert.That(path.Keys[2].Time, Is.EqualTo(3f));
            Assert.That(path.LoopGap, Is.EqualTo(1.5f));
            path.Retime(0f);
            Assert.That(path.Keys[1].Time, Is.EqualTo(CinematicPath.MinGap), "gaps are kept sensible");
        }

        [Test]
        public void ThePathIsFull()
        {
            var path = new CinematicPath();
            for (int i = 0; i < CinematicPath.MaxKeys; i++)
            {
                Assert.That(path.Add(Key(i, 0f)));
            }

            Assert.That(path.Add(Key(0f, 0f)), Is.False);
            Assert.That(path.RemoveLast());
            Assert.That(path.Count, Is.EqualTo(CinematicPath.MaxKeys - 1));
        }

        [Test]
        public void ItSurvivesWritingAndReading()
        {
            CinematicPath path = ThreeKeys();
            path.Loop = true;
            path.LoopGap = 7f;
            var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, true))
            {
                path.Write(w);
            }

            stream.Position = 0;
            var back = new CinematicPath();
            back.Add(Key(9f, 9f));
            using (var r = new BinaryReader(stream))
            {
                back.Read(r);
            }

            Assert.That(back.Count, Is.EqualTo(3));
            Assert.That(back.Loop, Is.True);
            Assert.That(back.LoopGap, Is.EqualTo(7f));
            for (int i = 0; i < 3; i++)
            {
                Assert.That(back.Keys[i].Time, Is.EqualTo(path.Keys[i].Time));
                Assert.That(back.Keys[i].X, Is.EqualTo(path.Keys[i].X));
                Assert.That(back.Keys[i].Z, Is.EqualTo(path.Keys[i].Z));
                Assert.That(back.Keys[i].Yaw, Is.EqualTo(path.Keys[i].Yaw));
                Assert.That(back.Keys[i].Distance, Is.EqualTo(path.Keys[i].Distance));
                Assert.That(back.Keys[i].Tilt, Is.EqualTo(path.Keys[i].Tilt));
            }
        }

        [Test]
        public void AnUnknownVersionIsRefused()
        {
            var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, true))
            {
                w.Write(CinematicPath.SaveVersion + 1);
            }

            stream.Position = 0;
            using var r = new BinaryReader(stream);
            Assert.Throws<InvalidDataException>(() => new CinematicPath().Read(r));
        }
    }
}
