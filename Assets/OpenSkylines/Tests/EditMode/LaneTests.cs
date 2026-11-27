using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.Roads;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    public class CrossSectionTests
    {
        [Test]
        public void EveryBuiltInPresetIsValid()
        {
            foreach (CrossSection preset in RoadPresets.BuiltIn())
            {
                Assert.That(preset.Validate(), Is.Empty, preset.Id);
                Assert.That(RoadPresets.Get(preset.Id), Is.Not.Null, preset.Id);
            }
        }

        [Test]
        public void LocalStreetKeepsTheOriginalRoadDimensions()
        {
            CrossSection street = RoadPresets.Get(RoadPresets.LocalStreet);
            Assert.That(street.TotalWidth, Is.EqualTo(RoadSpec.Width).Within(1e-4f));
            Assert.That(street.CarriagewayEdges(), Is.EqualTo(new float2(-RoadSpec.AsphaltHalfWidth, RoadSpec.AsphaltHalfWidth)));
            Assert.That(street.LaneOffset(2), Is.EqualTo(RoadSpec.LaneOffset).Within(1e-4f));
            Assert.That(street.ToString(), Is.EqualTo("S2.5 D3.5< D3.5> S2.5"));
        }

        [Test]
        public void LeftHandTrafficMirrorsTheLanes()
        {
            CrossSection right = RoadPresets.Get(RoadPresets.LocalStreetParking, TrafficSide.Right);
            CrossSection left = RoadPresets.Get(RoadPresets.LocalStreetParking, TrafficSide.Left);
            int forwardRight = right.Lanes.FindIndex(l => l.Type == LaneType.Driving && l.Direction == LaneDirection.Forward);
            int forwardLeft = left.Lanes.FindIndex(l => l.Type == LaneType.Driving && l.Direction == LaneDirection.Forward);
            Assert.That(right.LaneOffset(forwardRight), Is.GreaterThan(0f), "forward traffic keeps right");
            Assert.That(left.LaneOffset(forwardLeft), Is.LessThan(0f), "forward traffic keeps left");
            Assert.That(left.TotalWidth, Is.EqualTo(right.TotalWidth).Within(1e-4f));
        }

        [Test]
        public void ReversingSwapsDirectionsAndModuleSides()
        {
            CrossSection street = RoadPresets.Get(RoadPresets.OneWayStreet).WithModule(UtilityKind.Water, true, 150);
            CrossSection reversed = street.Reversed();
            Assert.That(reversed.Count(LaneType.Driving, LaneDirection.Backward), Is.EqualTo(1));
            Assert.That(reversed.Count(LaneType.Driving, LaneDirection.Forward), Is.EqualTo(0));
            Assert.That(reversed.Modules[0].Offset, Is.EqualTo(-street.Modules[0].Offset));
            Assert.That(street.Reversed().Reversed().ToString(), Is.EqualTo(street.ToString()));
        }

        [Test]
        public void ParkingGoesInsideTheSidewalkWithTheTraffic()
        {
            CrossSection street = RoadPresets.Get(RoadPresets.LocalStreet).WithParking(RoadSide.Both, true);
            Assert.That(street.ToString(), Is.EqualTo("S2.5 P2.2< D3.5< D3.5> P2.2> S2.5"));
            Assert.That(street.WithParking(RoadSide.Right, false).ToString(), Is.EqualTo("S2.5 P2.2< D3.5< D3.5> S2.5"));
        }

        [Test]
        public void BikeLanesMediansAndNarrowingCompose()
        {
            CrossSection road = RoadPresets.Get(RoadPresets.LocalStreet)
                .WithBikeLanes(RoadSide.Both, true)
                .WithMedian(true, 2f, trees: true)
                .Narrow(true);
            Assert.That(road.Validate(), Is.Empty);
            Assert.That(road.Count(LaneType.Biking, LaneDirection.Forward), Is.EqualTo(1));
            Assert.That(road.Count(LaneType.Biking, LaneDirection.Backward), Is.EqualTo(1));
            int median = road.Lanes.FindIndex(l => l.Type == LaneType.Median);
            Assert.That(road.Lanes[median - 1].Direction, Is.EqualTo(LaneDirection.Backward));
            Assert.That(road.Lanes[median + 1].Direction, Is.EqualTo(LaneDirection.Forward));
            Assert.That(road.Lanes.Where(l => l.Type == LaneType.Driving).All(l => l.Width == 3.0f), Is.True);
        }

        [Test]
        public void UtilityLinesGoUnderTheSidewalksAtTheirDepth()
        {
            CrossSection avenue = RoadPresets.Get(RoadPresets.Avenue)
                .WithModule(UtilityKind.Water, true, 200)
                .WithModule(UtilityKind.Power, true, 150)
                .WithModule(UtilityKind.Sewage, true);
            Assert.That(avenue.Validate(), Is.Empty);
            UndergroundModule water = avenue.Modules.Single(m => m.Kind == UtilityKind.Water);
            UndergroundModule power = avenue.Modules.Single(m => m.Kind == UtilityKind.Power);
            UndergroundModule sewer = avenue.Modules.Single(m => m.Kind == UtilityKind.Sewage);
            float2 rightSidewalk = avenue.LaneEdges(avenue.Lanes.Count - 1);
            Assert.That(water.Offset, Is.InRange(rightSidewalk.x, rightSidewalk.y));
            Assert.That(power.Offset, Is.LessThan(0f));
            Assert.That(sewer.Offset, Is.EqualTo(0f));
            Assert.That(water.Depth, Is.EqualTo(UndergroundModuleDefaults.Depth(UtilityKind.Water)));
            Assert.That(avenue.WithModule(UtilityKind.Water, false).Modules.Count, Is.EqualTo(2));
        }

        [Test]
        public void TooNarrowLanesAreRejected()
        {
            CrossSection street = RoadPresets.Get(RoadPresets.LocalStreet);
            street.Lanes[1] = new LaneSpec(LaneType.Driving, LaneDirection.Backward, 1.5f);
            Assert.That(street.Validate(), Is.Not.Empty);
            Assert.That(RoadPresets.Get(RoadPresets.LocalStreet).SetWidth(1, 1.5f).Lanes[1].Width, Is.EqualTo(LaneType.Driving.MinWidth()));
        }

        [Test]
        public void SurfacesHaveSensibleProperties()
        {
            Assert.That(SurfaceInfo.Of(Surface.Setts).SpeedFactor, Is.LessThan(SurfaceInfo.Of(Surface.Asphalt).SpeedFactor));
            Assert.That(SurfaceInfo.Of(Surface.Asphalt).WetGrip, Is.LessThan(SurfaceInfo.Of(Surface.Asphalt).DryGrip));
            Assert.That(SurfaceInfo.Of(Surface.Grass).Drivable, Is.False);
            CrossSection street = RoadPresets.Get(RoadPresets.LocalStreet).SetSurface(LaneType.Sidewalk, Surface.Calcada);
            Assert.That(street.Lanes[0].Surface, Is.EqualTo(Surface.Calcada));
            Assert.That(street.Lanes[1].Surface, Is.EqualTo(Surface.Asphalt));
        }

        // ---- The lane editor's edits (issue #159)

        [Test]
        public void AddedLanesRunWithTheTrafficBesideThem()
        {
            CrossSection street = RoadPresets.Get(RoadPresets.LocalStreet); // S D< D> S
            CrossSection left = street.InsertLane(1, LaneType.Biking);
            Assert.That(left.Lanes[1].Type, Is.EqualTo(LaneType.Biking));
            Assert.That(left.Lanes[1].Direction, Is.EqualTo(LaneDirection.Backward));
            CrossSection right = street.InsertLane(3, LaneType.Driving);
            Assert.That(right.Lanes[3].Direction, Is.EqualTo(LaneDirection.Forward));
            Assert.That(right.Lanes[3].Width, Is.EqualTo(LaneType.Driving.DefaultWidth()));
            Assert.That(street.InsertLane(4, LaneType.Planting).Lanes[4].Direction, Is.EqualTo(LaneDirection.Both));
            Assert.That(right.Validate(), Is.Empty);
            Assert.That(street.Lanes.Count, Is.EqualTo(4), "the input is left alone");
        }

        [Test]
        public void RetypingAStripGivesItTheNewKindsWidthSurfaceAndDirection()
        {
            CrossSection street = RoadPresets.Get(RoadPresets.LocalStreet);
            CrossSection bus = street.SetLaneType(2, LaneType.Bus).SetTurns(2, TurnMask.Straight);
            Assert.That(bus.Lanes[2].Direction, Is.EqualTo(LaneDirection.Forward));
            CrossSection walk = bus.SetLaneType(2, LaneType.Sidewalk);
            Assert.That(walk.Lanes[2].Direction, Is.EqualTo(LaneDirection.Both));
            Assert.That(walk.Lanes[2].Turns, Is.EqualTo(TurnMask.None));
            Assert.That(walk.Lanes[2].Width, Is.EqualTo(LaneType.Sidewalk.DefaultWidth()));

            CrossSection verge = street.SetLaneType(0, LaneType.Planting);
            Assert.That(verge.Lanes[0].Surface, Is.EqualTo(Surface.Grass));
            CrossSection drive = verge.SetLaneType(0, LaneType.Driving);
            Assert.That(drive.Lanes[0].Surface, Is.EqualTo(Surface.Asphalt), "no driving on grass");
            Assert.That(drive.Lanes[0].Direction, Is.EqualTo(LaneDirection.Backward), "with the traffic on its side");
            Assert.That(drive.Validate(), Is.Empty);
        }

        [Test]
        public void LanesMoveAndTurnMarkingsToggle()
        {
            CrossSection street = RoadPresets.Get(RoadPresets.LocalStreet);
            CrossSection moved = street.MoveLane(0, 1);
            Assert.That(moved.Lanes[0].Type, Is.EqualTo(LaneType.Driving));
            Assert.That(moved.Lanes[1].Type, Is.EqualTo(LaneType.Sidewalk));
            Assert.That(street.MoveLane(0, -1).ToString(), Is.EqualTo(street.ToString()), "nothing past the edge");
            CrossSection marked = street.ToggleTurn(2, TurnMask.Left).ToggleTurn(2, TurnMask.Straight);
            Assert.That(marked.Lanes[2].Turns, Is.EqualTo(TurnMask.Left | TurnMask.Straight));
            Assert.That(marked.ToggleTurn(2, TurnMask.Left).Lanes[2].Turns, Is.EqualTo(TurnMask.Straight));
        }

        [Test]
        public void TidyingTakesDownWiresWithNothingUnderThemAndPullsLinesInside()
        {
            CrossSection tram = RoadPresets.Get(RoadPresets.LocalStreet).WithTramTracks(true).WithModule(UtilityKind.Water, true);
            int track = tram.Lanes.FindIndex(l => l.Type == LaneType.LightRail);
            CrossSection lessTrack = tram.RemoveLane(track);
            lessTrack = lessTrack.RemoveLane(lessTrack.Lanes.FindIndex(l => l.Type == LaneType.LightRail));
            Assert.That(lessTrack.Validate(), Is.Not.Empty, "tram wires with no track");
            CrossSection tidy = lessTrack.Tidy();
            Assert.That(tidy.Overhead & OverheadWires.TramCatenary, Is.EqualTo(OverheadWires.None));

            CrossSection narrow = tidy.RemoveLane(tidy.Lanes.Count - 1).RemoveLane(0);
            Assert.That(narrow.Tidy().Validate(), Is.Empty);
        }
    }

    public class IntersectionGeometryTests
    {
        static IntersectionGeometry.Arm Arm(float2 direction, float halfWidth, float length = 100f) => new IntersectionGeometry.Arm
        {
            Centre = new[] { float2.zero, math.normalize(direction) * length },
            LeftHalfWidth = halfWidth,
            RightHalfWidth = halfWidth,
        };

        [Test]
        public void EqualRoadsCrossingAreTrimmedToTheirHalfWidth()
        {
            var arms = new[] { Arm(new float2(1, 0), 6f), Arm(new float2(0, 1), 6f), Arm(new float2(-1, 0), 6f), Arm(new float2(0, -1), 6f) };
            IntersectionGeometry.Result result = IntersectionGeometry.Compute(arms);
            foreach (float trim in result.Trims)
            {
                Assert.That(trim, Is.EqualTo(6f + IntersectionGeometry.CornerMargin).Within(0.01f));
            }

            Assert.That(IntersectionGeometry.SignedArea(result.Polygon), Is.GreaterThan(0f));
            Assert.That(IntersectionGeometry.Contains(result.Polygon, float2.zero), Is.True);
            Assert.That(IntersectionGeometry.Contains(result.Polygon, new float2(20, 20)), Is.False);
        }

        [Test]
        public void ANarrowRoadIsTrimmedBackToTheWideRoadsKerb()
        {
            var arms = new[] { Arm(new float2(1, 0), 15f), Arm(new float2(0, 1), 5f), Arm(new float2(-1, 0), 15f) };
            IntersectionGeometry.Result result = IntersectionGeometry.Compute(arms);
            Assert.That(result.Trims[1], Is.EqualTo(15f + IntersectionGeometry.CornerMargin).Within(0.05f));
            Assert.That(result.Trims[0], Is.EqualTo(15f).Within(0.05f), "the wide road keeps its minimum box");
        }

        [Test]
        public void AStraightContinuationIsNotTrimmed()
        {
            var arms = new[] { Arm(new float2(1, 0), 6f), Arm(new float2(-1, 0), 6f) };
            IntersectionGeometry.Result result = IntersectionGeometry.Compute(arms);
            Assert.That(result.Trims[0], Is.EqualTo(0f));
            Assert.That(result.Trims[1], Is.EqualTo(0f));
        }

        [Test]
        public void ShortRoadsKeepSomeLength()
        {
            var arms = new[] { Arm(new float2(1, 0), 6f, 10f), Arm(new float2(0.2f, 1), 6f), Arm(new float2(-1, 0), 6f) };
            IntersectionGeometry.Result result = IntersectionGeometry.Compute(arms);
            Assert.That(result.Trims[0], Is.LessThanOrEqualTo(10f * IntersectionGeometry.MaxTrimShare + 1e-4f));
        }
    }

    public class LaneNetworkTests
    {
        /// <summary>A cross of four 100 m arms around the origin, ends at the compass points.</summary>
        static NetworkInput Cross(CrossSection eastWest, CrossSection northSouth, TrafficSide side = TrafficSide.Right)
        {
            var input = new NetworkInput { Side = side };
            input.Nodes.Add(new NetworkInput.Node { Position = float3.zero });
            float3[] ends = { new float3(100, 0, 0), new float3(0, 0, 100), new float3(-100, 0, 0), new float3(0, 0, -100) };
            for (int i = 0; i < 4; i++)
            {
                input.Nodes.Add(new NetworkInput.Node { Position = ends[i] });
                input.Segments.Add(new NetworkInput.Segment
                {
                    Key = (ulong)(i + 1),
                    Start = 0,
                    End = i + 1,
                    Curve = Bezier3.Line(float3.zero, ends[i]),
                    Section = (i % 2 == 0 ? eastWest : northSouth).Clone(),
                });
            }

            input.ShapeJunctions();
            return input;
        }

        static IEnumerable<NetTurn> TurnsAt(LaneNetwork network, int junction)
        {
            NetJunction j = network.Junctions[junction];
            for (int t = j.TurnStart; t < j.TurnStart + j.TurnCount; t++)
            {
                yield return network.Turns[t];
            }
        }

        static CrossSection Local(TrafficSide side = TrafficSide.Right) => RoadPresets.Get(RoadPresets.LocalStreet, side);

        [Test]
        public void EveryLaneOfEveryRoadIsInTheNetwork()
        {
            LaneNetwork network = LaneNetworkBuilder.Build(Cross(Local(), Local()));
            Assert.That(network.Lanes.Length, Is.EqualTo(16));
            Assert.That(network.Junctions.Length, Is.EqualTo(5));
            Assert.That(network.SegmentLaneStart[4], Is.EqualTo(16));
        }

        [Test]
        public void AFourWayCrossOfLocalStreetsHasTwelveDrivingTurns()
        {
            LaneNetwork network = LaneNetworkBuilder.Build(Cross(Local(), Local()));
            List<NetTurn> vehicle = TurnsAt(network, 0).Where(t => !t.Type.IsPedestrian()).ToList();
            Assert.That(vehicle.Count, Is.EqualTo(12));
            Assert.That(vehicle.Count(t => t.Type == TurnType.Straight), Is.EqualTo(4));
            Assert.That(vehicle.Count(t => t.Type == TurnType.Left), Is.EqualTo(4));
            Assert.That(vehicle.Count(t => t.Type == TurnType.Right), Is.EqualTo(4));
            Assert.That(network.Junctions[0].Control, Is.EqualTo(IntersectionControl.Uncontrolled));
        }

        [Test]
        public void PedestriansGetFourCornersAndFourCrossings()
        {
            LaneNetwork network = LaneNetworkBuilder.Build(Cross(Local(), Local()));
            List<NetTurn> walking = TurnsAt(network, 0).Where(t => t.Type.IsPedestrian()).ToList();
            Assert.That(walking.Count(t => t.Type == TurnType.SidewalkCorner), Is.EqualTo(4));
            Assert.That(walking.Count(t => t.Type == TurnType.Crosswalk), Is.EqualTo(4));
            Assert.That(walking.All(t => t.Bidirectional), Is.True);
        }

        [Test]
        public void TurnsJoinTheLanesTheyConnect()
        {
            LaneNetwork network = LaneNetworkBuilder.Build(Cross(Local(), Local()));
            foreach (NetTurn turn in network.Turns)
            {
                NetLane from = network.Lanes[turn.From];
                NetLane to = network.Lanes[turn.To];
                if (turn.Type.IsPedestrian())
                {
                    continue;
                }

                Assert.That(math.distance(turn.Curve.A, from.Curve.D), Is.LessThan(0.01f));
                Assert.That(math.distance(turn.Curve.D, to.Curve.A), Is.LessThan(0.01f));
                Assert.That(from.ToJunction, Is.EqualTo(turn.Junction));
                Assert.That(to.FromJunction, Is.EqualTo(turn.Junction));
            }
        }

        [Test]
        public void NearSideTurnsDoNotConflictButCrossingMovementsDo()
        {
            foreach (TrafficSide side in new[] { TrafficSide.Right, TrafficSide.Left })
            {
                LaneNetwork network = LaneNetworkBuilder.Build(Cross(Local(side), Local(side), side));
                TurnType nearSide = side == TrafficSide.Right ? TurnType.Right : TurnType.Left;
                var turns = TurnsAt(network, 0).Select((t, i) => (t, i: network.Junctions[0].TurnStart + i)).ToList();
                var near = turns.Where(x => x.t.Type == nearSide).ToList();
                Assert.That(near.Count, Is.EqualTo(4), side.ToString());
                foreach (var a in near)
                {
                    foreach (int other in network.ConflictsOf(a.i))
                    {
                        Assert.That(network.Turns[other].Type, Is.Not.EqualTo(nearSide), $"{side}: near-side turns never cross");
                    }
                }

                var straight = turns.Where(x => x.t.Type == TurnType.Straight).ToList();
                bool perpendicularConflict = straight.Any(a => straight.Any(b =>
                    a.i != b.i && math.abs(math.dot(network.Lanes[a.t.From].Curve.Direction(1f), network.Lanes[b.t.From].Curve.Direction(1f))) < 0.1f &&
                    network.ConflictsOf(a.i).Contains(b.i)));
                Assert.That(perpendicularConflict, Is.True, $"{side}: crossing straight movements conflict");
            }
        }

        [Test]
        public void DeadEndsAllowUTurns()
        {
            LaneNetwork network = LaneNetworkBuilder.Build(Cross(Local(), Local()));
            List<NetTurn> end = TurnsAt(network, 1).ToList();
            Assert.That(end.Count(t => t.Type == TurnType.UTurn), Is.EqualTo(1));
            Assert.That(end.Count(t => t.Type == TurnType.SidewalkCorner), Is.EqualTo(1));
            Assert.That(network.Junctions[1].Control, Is.EqualTo(IntersectionControl.None));
        }

        [Test]
        public void LeftTurnsBetweenTwoLaneRoadsMatchLanesInOrder()
        {
            // Two lanes each way and no median: an avenue's median would give it turn pockets (TurnPocketTests).
            CrossSection wide = RoadPresets.Get(RoadPresets.WideStreet);
            LaneNetwork network = LaneNetworkBuilder.Build(Cross(wide, wide));
            List<NetTurn> left = TurnsAt(network, 0).Where(t => t.Type == TurnType.Left && network.Lanes[t.From].Type == LaneType.Driving && network.Lanes[t.To].Type == LaneType.Driving).ToList();
            // Two lanes into two lanes on each of four approaches: matched pairs, no crossing over.
            Assert.That(left.Count, Is.EqualTo(8));
            Assert.That(left.Select(t => t.From).Distinct().Count(), Is.EqualTo(8));
        }

        [Test]
        public void TwoAvenuesCrossingGetSignalsWithSafeStages()
        {
            CrossSection avenue = RoadPresets.Get(RoadPresets.Avenue);
            LaneNetwork network = LaneNetworkBuilder.Build(Cross(avenue, avenue));
            NetJunction j = network.Junctions[0];
            Assert.That(j.Control, Is.EqualTo(IntersectionControl.Signal));
            Assert.That(j.StageCount, Is.GreaterThanOrEqualTo(2));

            ulong covered = 0;
            for (int s = 0; s < j.StageCount; s++)
            {
                SignalStage stage = network.Stages[j.StageStart + s];
                covered |= stage.ProtectedMask;
                for (int m = 0; m < j.MovementCount; m++)
                {
                    if ((stage.ProtectedMask & (1ul << m)) != 0)
                    {
                        Assert.That(network.Movements[j.MovementStart + m].ConflictMask & stage.ProtectedMask, Is.EqualTo(0ul),
                            "protected movements never conflict");
                    }
                }
            }

            ulong all = j.MovementCount >= 64 ? ulong.MaxValue : (1ul << j.MovementCount) - 1;
            Assert.That(covered, Is.EqualTo(all), "every movement gets green");
            Assert.That(network.StageAt(0, 0), Is.InRange(0, j.StageCount - 1));
        }

        [Test]
        public void ASmallStreetGivesWayToAnAvenue()
        {
            LaneNetwork network = LaneNetworkBuilder.Build(Cross(RoadPresets.Get(RoadPresets.Avenue), Local()));
            NetJunction j = network.Junctions[0];
            Assert.That(j.Control, Is.EqualTo(IntersectionControl.Priority));
            for (int a = j.ArmStart; a < j.ArmStart + j.ArmCount; a++)
            {
                NetArm arm = network.Arms[a];
                Assert.That(arm.Rule, Is.EqualTo(arm.Class == RoadClass.Arterial ? ApproachRule.Major : ApproachRule.Yield));
            }
        }

        [Test]
        public void LaneMarkingsRestrictTurns()
        {
            CrossSection marked = Local();
            int forward = marked.Lanes.FindIndex(l => l.Type == LaneType.Driving && l.Direction == LaneDirection.Backward);
            // Segments start at the centre, so the backward lane arrives there.
            marked = marked.SetTurns(forward, TurnMask.Straight);
            NetworkInput input = Cross(marked, Local());
            LaneNetwork network = LaneNetworkBuilder.Build(input);
            int east = network.SegmentLaneStart[0] + forward;
            var fromEast = TurnsAt(network, 0).Where(t => t.From == east).ToList();
            Assert.That(fromEast.Select(t => t.Type), Is.EquivalentTo(new[] { TurnType.Straight }));
        }

        [Test]
        public void BuildingTwiceGivesTheSameNetwork()
        {
            LaneNetwork a = LaneNetworkBuilder.Build(Cross(RoadPresets.Get(RoadPresets.Collector), Local()));
            LaneNetwork b = LaneNetworkBuilder.Build(Cross(RoadPresets.Get(RoadPresets.Collector), Local()));
            Assert.That(a.Turns.Select(t => t.Key), Is.EqualTo(b.Turns.Select(t => t.Key)));
            Assert.That(a.Lanes.Select(l => l.Key), Is.EqualTo(b.Lanes.Select(l => l.Key)));
            Assert.That(a.Conflicts, Is.EqualTo(b.Conflicts));
        }

        [Test]
        public void TheLaneNetworkFeedsTraffic()
        {
            CrossSection avenue = RoadPresets.Get(RoadPresets.Avenue);
            LaneNetwork lanes = LaneNetworkBuilder.Build(Cross(avenue, avenue));
            TrafficNetworkAdapter.Result result = TrafficNetworkAdapter.Build(lanes);
            Core.Traffic.TrafficNetwork traffic = result.Network;

            int travelled = lanes.Lanes.Count(l => l.Type is LaneType.Driving or LaneType.Biking or LaneType.Sidewalk or LaneType.Parking);
            Assert.That(traffic.Lanes.Count, Is.EqualTo(travelled));
            Assert.That(traffic.Intersections.Count, Is.EqualTo(lanes.Junctions.Length));
            Assert.That(traffic.Intersections[0].Control, Is.EqualTo(Core.Traffic.IntersectionControl.Signal));
            traffic.Intersections[0].Signals.Validate(traffic, 0);
            Assert.That(traffic.Turns.Count(t => t.Intersection == 0 && t.Kind == Core.Traffic.TurnKind.Crosswalk), Is.EqualTo(4));
        }

        [Test]
        public void BikesMayUseBikeLanesAndCarsMayNot()
        {
            CrossSection collector = RoadPresets.Get(RoadPresets.Collector);
            LaneNetwork network = LaneNetworkBuilder.Build(Cross(collector, Local()));
            foreach (NetTurn turn in TurnsAt(network, 0))
            {
                if (network.Lanes[turn.To].Type == LaneType.Biking)
                {
                    Assert.That(turn.Allowed, Is.EqualTo(VehicleMask.Bike));
                }
            }

            Assert.That(TurnsAt(network, 0).Any(t => network.Lanes[t.From].Type == LaneType.Biking), Is.True);
        }
    }

    public class RoadLaneEditorTests
    {
        World m_World;
        EntityManager Em => m_World.EntityManager;

        [SetUp]
        public void SetUp() => m_World = new World("Lane Test World");

        [TearDown]
        public void TearDown() => m_World.Dispose();

        int Build(float3 a, float3 b, string preset = null) => RoadNetworkEditor.BuildRoad(Em, Bezier3.Line(a, b),
            preset == null ? null : RoadPresets.Get(preset), TerraformContext.ScenarioEditor, out _);

        Entity SegmentAt(float3 p) => RoadNetworkEditor.FindSegment(Em, p, 2f, out _);

        [Test]
        public void NewRoadsCarryTheirCrossSection()
        {
            Build(new float3(-100, 0, 0), new float3(100, 0, 0), RoadPresets.Avenue);
            Entity segment = SegmentAt(new float3(50, 0, 0));
            CrossSection section = SegmentCrossSection.Read(Em, segment);
            Assert.That(section.Id, Is.EqualTo(RoadPresets.Avenue));
            Assert.That(section.ToString(), Is.EqualTo(RoadPresets.Get(RoadPresets.Avenue).ToString()));
            Assert.That(SegmentCrossSection.HalfWidth(Em, segment), Is.EqualTo(RoadPresets.Get(RoadPresets.Avenue).HalfWidth));
            Assert.That(Em.HasBuffer<Core.Networks.SegmentUndergroundModule>(segment), Is.True);
        }

        [Test]
        public void SplittingARoadKeepsItsLanesAndUtilityLines()
        {
            CrossSection withWater = RoadPresets.Get(RoadPresets.Collector).WithModule(UtilityKind.Water, true, 200);
            RoadNetworkEditor.BuildRoad(Em, Bezier3.Line(new float3(-100, 0, 0), new float3(100, 0, 0)), withWater, TerraformContext.ScenarioEditor, out _);
            Build(new float3(0, 0, -100), new float3(0, 0, 100));
            foreach (float x in new[] { -50f, 50f })
            {
                CrossSection piece = SegmentCrossSection.Read(Em, SegmentAt(new float3(x, 0, 0)));
                Assert.That(piece.Id, Is.EqualTo(RoadPresets.Collector));
                Assert.That(piece.Modules.Count, Is.EqualTo(1));
                Assert.That(piece.Modules[0].Offset, Is.EqualTo(withWater.Modules[0].Offset));
            }
        }

        [Test]
        public void JunctionsAreShapedByTheRoadsRealWidths()
        {
            Build(new float3(-100, 0, 0), new float3(100, 0, 0), RoadPresets.Avenue);
            Build(new float3(0, 0, 0), new float3(0, 0, 100), RoadPresets.LocalStreet);
            float avenueHalf = RoadPresets.Get(RoadPresets.Avenue).HalfWidth;
            RoadSegment side = Em.GetComponentData<RoadSegment>(SegmentAt(new float3(0, 0, 50)));
            float trim = math.lengthsq(side.Curve.A.xz) < 1f ? side.StartTrim : side.EndTrim;
            Assert.That(trim, Is.GreaterThanOrEqualTo(avenueHalf), "the side street stops at the avenue's kerb");
            Entity node = RoadNetworkEditor.FindNode(Em, float3.zero, 1f);
            Assert.That(Em.GetBuffer<JunctionOutline>(node).Length, Is.GreaterThanOrEqualTo(6));
        }

        [Test]
        public void ChangingACrossSectionInPlaceRebuildsTheLanes()
        {
            Build(new float3(-100, 0, 0), new float3(100, 0, 0));
            LaneNetwork before = LaneNetworkSystem.Rebuild(Em).Network;
            uint version = RoadNetworkEditor.GetVersion(Em);

            Entity segment = SegmentAt(new float3(0, 0, 0));
            CrossSection wider = SegmentCrossSection.Read(Em, segment).WithParking(RoadSide.Both, true).WithBikeLanes(RoadSide.Both, true);
            Assert.That(RoadNetworkEditor.SetCrossSection(Em, segment, wider, TerraformContext.ScenarioEditor, out _), Is.True);
            Assert.That(RoadNetworkEditor.GetVersion(Em), Is.GreaterThan(version));

            LaneNetwork after = LaneNetworkSystem.Rebuild(Em).Network;
            Assert.That(after.Lanes.Length, Is.EqualTo(before.Lanes.Length + 4));
            Assert.That(after.RoadVersion, Is.EqualTo(RoadNetworkEditor.GetVersion(Em)));
        }

        [Test]
        public void LoadingKeepsTheRoadVersionAndDropsTheOldLanes()
        {
            Build(new float3(-100, 0, 0), new float3(100, 0, 0));
            LaneNetworkSystem.Rebuild(Em);
            uint version = RoadNetworkEditor.GetVersion(Em);
            var sections = new SaveSection[] { new RoadSaveSection(), new JunctionSaveSection() };
            var warnings = new List<string>();
            List<SaveChunk> chunks = WorldSaver.Capture(Em, sections, warnings);

            WorldSaver.Restore(Em, chunks, sections, warnings);
            Assert.That(warnings, Is.Empty);
            Assert.That(RoadNetworkEditor.GetVersion(Em), Is.EqualTo(version), "the version is saved state");
            Assert.That(LaneNetworkSystem.Get(Em), Is.Null, "so the next tick rebuilds them from what was loaded");
        }

        [Test]
        public void InvalidCrossSectionsAreRefused()
        {
            Build(new float3(-100, 0, 0), new float3(100, 0, 0));
            Entity segment = SegmentAt(new float3(0, 0, 0));
            var broken = new CrossSection("x", "x", RoadClass.Local, 10f, new LaneSpec[0]);
            Assert.That(RoadNetworkEditor.SetCrossSection(Em, segment, broken, TerraformContext.ScenarioEditor, out _), Is.False);
            Assert.That(RoadNetworkEditor.BuildRoad(Em, Bezier3.Line(new float3(0, 0, 50), new float3(0, 0, 150)), broken,
                TerraformContext.ScenarioEditor, out _), Is.EqualTo(0));
        }

        [Test]
        public void TheLaneNetworkFollowsAGridOfStreets()
        {
            for (int i = -1; i <= 1; i++)
            {
                Build(new float3(-150, 0, i * 100), new float3(150, 0, i * 100));
                Build(new float3(i * 100, 0, -150), new float3(i * 100, 0, 150));
            }

            LaneNetwork network = LaneNetworkSystem.Rebuild(Em).Network;
            // Every driving lane that arrives at a junction can leave it.
            foreach (NetLane lane in network.Lanes)
            {
                if (lane.Type == LaneType.Driving)
                {
                    Assert.That(lane.TurnCount, Is.GreaterThan(0), $"lane {lane.Key} is a dead end");
                }
            }

            Assert.That(network.Junctions.Count(j => j.Control == IntersectionControl.Uncontrolled), Is.EqualTo(9));
        }
    }
}
