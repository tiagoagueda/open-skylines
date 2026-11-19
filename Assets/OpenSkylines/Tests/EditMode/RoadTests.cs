using NUnit.Framework;
using OpenSkylines.Core.Roads;
using OpenSkylines.Simulation.Roads;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    public class BezierTests
    {
        [Test]
        public void StraightLineHasExactLengthAndEnds()
        {
            var line = Bezier3.Line(new float3(0, 0, 0), new float3(100, 0, 0));
            Assert.That(line.Length(), Is.EqualTo(100f).Within(0.01f));
            Assert.That(math.distance(line.Position(0.5f), new float3(50, 0, 0)), Is.LessThan(0.001f));
        }

        [Test]
        public void SplitHalvesMeetAtTheSplitPoint()
        {
            var curve = Bezier3.FromQuadratic(new float3(0, 0, 0), new float3(50, 0, 50), new float3(100, 0, 0));
            curve.Split(0.3f, out Bezier3 left, out Bezier3 right);
            Assert.That(math.distance(left.D, curve.Position(0.3f)), Is.LessThan(0.001f));
            Assert.That(math.distance(right.A, curve.Position(0.3f)), Is.LessThan(0.001f));
            Assert.That(left.Length() + right.Length(), Is.EqualTo(curve.Length()).Within(0.1f));
        }

        [Test]
        public void SubCurveCoversTheRequestedRange()
        {
            var line = Bezier3.Line(new float3(0, 0, 0), new float3(100, 0, 0));
            Bezier3 sub = line.Sub(0.25f, 0.75f);
            Assert.That(math.distance(sub.A, new float3(25, 0, 0)), Is.LessThan(0.01f));
            Assert.That(math.distance(sub.D, new float3(75, 0, 0)), Is.LessThan(0.01f));
        }

        [Test]
        public void ClosestPointFindsTheFoot()
        {
            var line = Bezier3.Line(new float3(0, 0, 0), new float3(100, 0, 0));
            Assert.That(line.ClosestT(new float3(40, 0, 7)), Is.EqualTo(0.4f).Within(0.002f));
            Assert.That(line.DistanceXZ(new float3(40, 0, 7)), Is.EqualTo(7f).Within(0.01f));
        }

        [Test]
        public void OffsetIsToTheRightOfTravel()
        {
            // Travelling +Z, the right-hand side is +X.
            var line = Bezier3.Line(new float3(0, 0, 0), new float3(0, 0, 100));
            Bezier3 lane = line.Offset(2f);
            Assert.That(math.distance(lane.A, new float3(2, 0, 0)), Is.LessThan(0.001f));
            Assert.That(math.distance(lane.D, new float3(2, 0, 100)), Is.LessThan(0.001f));
        }

        [Test]
        public void OffsetOfACurveKeepsItsDistance()
        {
            var curve = Bezier3.FromQuadratic(new float3(0, 0, 0), new float3(50, 0, 50), new float3(100, 0, 0));
            Bezier3 lane = curve.Offset(3f);
            for (int i = 1; i < 10; i++)
            {
                float3 p = lane.Position(i / 10f);
                Assert.That(curve.DistanceXZ(p), Is.EqualTo(3f).Within(0.3f));
            }
        }
    }

    public class RoadNetworkTests
    {
        World m_World;
        EntityManager Em => m_World.EntityManager;

        [SetUp]
        public void SetUp() => m_World = new World("Road Test World");

        [TearDown]
        public void TearDown() => m_World.Dispose();

        int Count<T>()
        {
            using var query = Em.CreateEntityQuery(typeof(T));
            return query.CalculateEntityCount();
        }

        int Degree(float3 p)
        {
            Entity node = RoadNetworkEditor.FindNode(Em, p, 1f);
            Assert.That(node, Is.Not.EqualTo(Entity.Null), $"no node at {p}");
            return Em.GetBuffer<NodeSegment>(node).Length;
        }

        int Build(float3 a, float3 b) => RoadNetworkEditor.BuildRoad(Em, Bezier3.Line(a, b));

        [Test]
        public void OneRoadMakesTwoNodesAndOneSegment()
        {
            Assert.That(Build(new float3(0, 0, 0), new float3(100, 0, 0)), Is.EqualTo(1));
            Assert.That(Count<RoadNode>(), Is.EqualTo(2));
            Assert.That(Count<RoadSegment>(), Is.EqualTo(1));
            Assert.That(RoadNetworkEditor.GetVersion(Em), Is.GreaterThan(0u));
        }

        [Test]
        public void TooShortRoadIsRejected()
        {
            Assert.That(Build(new float3(0, 0, 0), new float3(3, 0, 0)), Is.EqualTo(0));
            Assert.That(Count<RoadSegment>(), Is.EqualTo(0));
        }

        [Test]
        public void RoadOutsideTheMapIsRejected()
        {
            Assert.That(Build(new float3(1990, 0, 0), new float3(2100, 0, 0)), Is.EqualTo(0));
        }

        [Test]
        public void ContinuingFromAnEndSnapsToTheNode()
        {
            Build(new float3(0, 0, 0), new float3(100, 0, 0));
            Build(new float3(103, 0, 2), new float3(100, 0, 100));
            Assert.That(Count<RoadNode>(), Is.EqualTo(3));
            Assert.That(Degree(new float3(100, 0, 0)), Is.EqualTo(2));
        }

        [Test]
        public void EndingOnARoadMakesATJunction()
        {
            Build(new float3(-100, 0, 0), new float3(100, 0, 0));
            Build(new float3(0, 0, 100), new float3(0, 0, 3));
            Assert.That(Count<RoadSegment>(), Is.EqualTo(3));
            Assert.That(Degree(new float3(0, 0, 0)), Is.EqualTo(3));
        }

        [Test]
        public void CrossingRoadsMakeAFourWayJunction()
        {
            Build(new float3(-100, 0, 0), new float3(100, 0, 0));
            Build(new float3(0, 0, -100), new float3(0, 0, 100));
            Assert.That(Count<RoadNode>(), Is.EqualTo(5));
            Assert.That(Count<RoadSegment>(), Is.EqualTo(4));
            Assert.That(Degree(new float3(0, 0, 0)), Is.EqualTo(4));
        }

        [Test]
        public void ARoadCrossingTwoRoadsGetsTwoJunctions()
        {
            Build(new float3(-100, 0, 0), new float3(100, 0, 0));
            Build(new float3(-100, 0, 50), new float3(100, 0, 50));
            Build(new float3(0, 0, -100), new float3(0, 0, 100));
            Assert.That(Degree(new float3(0, 0, 0)), Is.EqualTo(4));
            Assert.That(Degree(new float3(0, 0, 50)), Is.EqualTo(4));
            Assert.That(Count<RoadSegment>(), Is.EqualTo(7));
        }

        [Test]
        public void ARoadThroughAnExistingJunctionReusesIt()
        {
            Build(new float3(-100, 0, 0), new float3(100, 0, 0));
            Build(new float3(0, 0, -100), new float3(0, 0, 100));
            Build(new float3(-100, 0, -100), new float3(100, 0, 100));
            Assert.That(Degree(new float3(0, 0, 0)), Is.EqualTo(6));
        }

        [Test]
        public void ACrossingNextToAJunctionJoinsIt()
        {
            Build(new float3(-100, 0, 0), new float3(100, 0, 0));
            Build(new float3(0, 0, -100), new float3(0, 0, 100));
            Build(new float3(-100, 0, 14), new float3(100, 0, 14));
            // The new road crosses the vertical road 14 m from the junction,
            // so it joins the junction rather than making a second one beside it.
            Assert.That(Degree(new float3(0, 0, 0)), Is.EqualTo(6));
            Assert.That(Count<RoadNode>(), Is.EqualTo(7));
        }

        [Test]
        public void CurvedRoadCrossingAStraightOneIsSplitTwice()
        {
            Build(new float3(-100, 0, 0), new float3(100, 0, 0));
            RoadNetworkEditor.BuildRoad(Em, Bezier3.FromQuadratic(
                new float3(-60, 0, -50), new float3(0, 0, 150), new float3(60, 0, -50)));
            // The straight road is cut in three, the curve in three.
            Assert.That(Count<RoadSegment>(), Is.EqualTo(6));
        }

        [Test]
        public void JunctionArmsAreTrimmedAndEndsAreNot()
        {
            Build(new float3(-100, 0, 0), new float3(100, 0, 0));
            Build(new float3(0, 0, -100), new float3(0, 0, 100));

            using var query = Em.CreateEntityQuery(typeof(RoadSegment));
            using NativeArray<RoadSegment> segments = query.ToComponentDataArray<RoadSegment>(Allocator.Temp);
            foreach (RoadSegment s in segments)
            {
                bool startIsCentre = math.lengthsq(s.Curve.A.xz) < 1f;
                float centreTrim = startIsCentre ? s.StartTrim : s.EndTrim;
                float outerTrim = startIsCentre ? s.EndTrim : s.StartTrim;
                Assert.That(centreTrim, Is.GreaterThanOrEqualTo(RoadSpec.HalfWidth - 0.01f));
                Assert.That(outerTrim, Is.EqualTo(0f));
            }
        }

        [Test]
        public void BulldozeRemovesTheSegmentAndLooseNodes()
        {
            Build(new float3(-100, 0, 0), new float3(100, 0, 0));
            Build(new float3(0, 0, 0), new float3(0, 0, 100));
            Assert.That(Count<RoadSegment>(), Is.EqualTo(3));

            Assert.That(RoadNetworkEditor.Bulldoze(Em, new float3(0, 0, 60), 5f), Is.True);
            Assert.That(Count<RoadSegment>(), Is.EqualTo(2));
            Assert.That(Count<RoadNode>(), Is.EqualTo(3));
            Assert.That(Degree(new float3(0, 0, 0)), Is.EqualTo(2));
            Assert.That(RoadNetworkEditor.Bulldoze(Em, new float3(500, 0, 500), 5f), Is.False);
        }

        [Test]
        public void BuildingTheSameRoadTwiceAddsNothing()
        {
            Build(new float3(0, 0, 0), new float3(100, 0, 0));
            Assert.That(Build(new float3(0, 0, 0), new float3(100, 0, 0)), Is.EqualTo(0));
            Assert.That(Count<RoadSegment>(), Is.EqualTo(1));
        }
    }
}
