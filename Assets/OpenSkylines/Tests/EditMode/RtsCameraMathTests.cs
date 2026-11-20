using NUnit.Framework;
using OpenSkylines.Presentation.Cameras;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    public class RtsCameraMathTests
    {
        const float Eps = 1e-4f;

        static void AssertClose(float3 expected, float3 actual)
        {
            Assert.That(math.distance(expected, actual), Is.LessThan(Eps), $"expected {expected}, got {actual}");
        }

        [Test]
        public void PanForwardAtZeroYawMovesAlongPositiveZ()
        {
            AssertClose(new float3(0f, 0f, 1f), RtsCameraMath.PanToWorld(new float2(0f, 1f), 0f));
            AssertClose(new float3(1f, 0f, 0f), RtsCameraMath.PanToWorld(new float2(1f, 0f), 0f));
        }

        [Test]
        public void PanForwardFollowsYaw()
        {
            AssertClose(new float3(1f, 0f, 0f), RtsCameraMath.PanToWorld(new float2(0f, 1f), 90f));
            AssertClose(new float3(0f, 0f, -1f), RtsCameraMath.PanToWorld(new float2(1f, 0f), 90f));
        }

        [Test]
        public void ClampKeepsFocusOnMap()
        {
            AssertClose(new float3(2000f, 5f, -2000f), RtsCameraMath.ClampToMap(new float3(9000f, 5f, -9000f), 2000f));
            AssertClose(new float3(10f, 0f, 20f), RtsCameraMath.ClampToMap(new float3(10f, 0f, 20f), 2000f));
        }

        [Test]
        public void ZoomInShrinksDistanceAndRespectsLimits()
        {
            Assert.That(RtsCameraMath.Zoom(100f, 1f, 2f, 10f, 1000f), Is.EqualTo(50f).Within(Eps));
            Assert.That(RtsCameraMath.Zoom(100f, -1f, 2f, 10f, 1000f), Is.EqualTo(200f).Within(Eps));
            Assert.That(RtsCameraMath.Zoom(15f, 5f, 2f, 10f, 1000f), Is.EqualTo(10f));
            Assert.That(RtsCameraMath.Zoom(900f, -5f, 2f, 10f, 1000f), Is.EqualTo(1000f));
        }

        [Test]
        public void PitchRisesWithDistance()
        {
            Assert.That(RtsCameraMath.PitchForDistance(25f, 25f, 4000f, 25f, 70f), Is.EqualTo(25f).Within(Eps));
            Assert.That(RtsCameraMath.PitchForDistance(4000f, 25f, 4000f, 25f, 70f), Is.EqualTo(70f).Within(Eps));
            float mid = RtsCameraMath.PitchForDistance(300f, 25f, 4000f, 25f, 70f);
            Assert.That(mid, Is.GreaterThan(25f).And.LessThan(70f));
        }

        [Test]
        public void CameraSitsAboveAndBehindFocusAndLooksAtIt()
        {
            float3 focus = new float3(100f, 0f, 50f);
            float3 position = RtsCameraMath.CameraPosition(focus, 0f, 45f, 100f);
            Assert.That(position.y, Is.GreaterThan(0f));
            Assert.That(position.z, Is.LessThan(focus.z));
            Assert.That(math.distance(position, focus), Is.EqualTo(100f).Within(1e-3f));

            float3 forward = math.mul(RtsCameraMath.CameraRotation(0f, 45f), new float3(0f, 0f, 1f));
            AssertClose(math.normalize(focus - position), forward);
        }

        [Test]
        public void AutoPitchGoesFromStreetLevelToStraightDown()
        {
            Assert.That(RtsCameraMath.AutoPitch(1f), Is.EqualTo(6f).Within(Eps));
            Assert.That(RtsCameraMath.AutoPitch(4f), Is.EqualTo(6f).Within(Eps));
            Assert.That(RtsCameraMath.AutoPitch(1500f), Is.EqualTo(55f).Within(Eps));
            Assert.That(RtsCameraMath.AutoPitch(1e7f), Is.EqualTo(85f).Within(Eps));
            float previous = 0f;
            for (float d = 4f; d < 300_000f; d *= 1.1f)
            {
                float p = RtsCameraMath.AutoPitch(d);
                Assert.That(p, Is.GreaterThanOrEqualTo(previous - Eps), $"pitch drops at {d} m");
                previous = p;
            }
        }

        [Test]
        public void ZoomTowardsKeepsTheAnchorUnderTheSamePixel()
        {
            // Same angle, half the distance: the anchor's offset from the focus halves too,
            // so the anchor keeps its place on screen.
            float3 focus = new float3(0f, 0f, 0f);
            float3 anchor = new float3(100f, 0f, 40f);
            float3 next = RtsCameraMath.ZoomFocusTowards(focus, anchor, 200f, 100f);
            AssertClose(new float3(50f, 0f, 20f), next);

            float3 before = RtsCameraMath.CameraPosition(focus, 30f, 40f, 200f);
            float3 after = RtsCameraMath.CameraPosition(next, 30f, 40f, 100f);
            AssertClose(math.normalize(anchor - before), math.normalize(anchor - after));
        }

        [Test]
        public void RayMeetsPlane()
        {
            Assert.That(RtsCameraMath.RayPlane(new float3(0f, 10f, 0f), math.normalize(new float3(1f, -1f, 0f)), 0f, out float3 hit), Is.True);
            AssertClose(new float3(10f, 0f, 0f), hit);
            Assert.That(RtsCameraMath.RayPlane(new float3(0f, 10f, 0f), new float3(0f, 1f, 0f), 0f, out _), Is.False);
            Assert.That(RtsCameraMath.RayPlane(new float3(0f, 10f, 0f), new float3(1f, 0f, 0f), 0f, out _), Is.False);
        }

        [Test]
        public void HeadingsAndAngleDifferences()
        {
            Assert.That(RtsCameraMath.Heading(new float3(0f, 0f, 1f), 7f), Is.EqualTo(0f).Within(Eps));
            Assert.That(RtsCameraMath.Heading(new float3(1f, 0f, 0f), 7f), Is.EqualTo(90f).Within(Eps));
            Assert.That(RtsCameraMath.Heading(float3.zero, 7f), Is.EqualTo(7f));
            Assert.That(RtsCameraMath.DeltaAngle(350f, 10f), Is.EqualTo(20f).Within(Eps));
            Assert.That(RtsCameraMath.DeltaAngle(10f, 350f), Is.EqualTo(-20f).Within(Eps));
            Assert.That(RtsCameraMath.DeltaAngle(0f, 180f), Is.EqualTo(180f).Within(Eps));
        }

        [Test]
        public void DampIsFramerateIndependent()
        {
            // Two half frames move as far as one whole frame.
            float one = RtsCameraMath.Damp(10f, 0.1f);
            float half = RtsCameraMath.Damp(10f, 0.05f);
            Assert.That(1f - (1f - half) * (1f - half), Is.EqualTo(one).Within(1e-5f));
            Assert.That(RtsCameraMath.Damp(0f, 0.1f), Is.EqualTo(1f));
        }

        [Test]
        public void EdgeScrollOnlyNearEdges()
        {
            float2 screen = new float2(1000f, 500f);
            Assert.That(RtsCameraMath.EdgeScroll(new float2(500f, 250f), screen, 10f), Is.EqualTo(float2.zero));
            Assert.That(RtsCameraMath.EdgeScroll(new float2(0f, 250f), screen, 10f).x, Is.EqualTo(-1f).Within(Eps));
            Assert.That(RtsCameraMath.EdgeScroll(new float2(1000f, 250f), screen, 10f).x, Is.EqualTo(1f).Within(Eps));
            Assert.That(RtsCameraMath.EdgeScroll(new float2(500f, 500f), screen, 10f).y, Is.EqualTo(1f).Within(Eps));
            Assert.That(RtsCameraMath.EdgeScroll(new float2(-5f, 250f), screen, 10f), Is.EqualTo(float2.zero));
        }
    }
}
