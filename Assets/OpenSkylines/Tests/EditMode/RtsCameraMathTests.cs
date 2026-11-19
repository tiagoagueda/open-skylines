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
