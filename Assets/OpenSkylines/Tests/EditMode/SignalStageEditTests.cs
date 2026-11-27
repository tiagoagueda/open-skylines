using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Simulation.Traffic;
using Unity.Mathematics;
using RoadControl = OpenSkylines.Core.Roads.Lanes.IntersectionControl;
using TrafficControl = OpenSkylines.Core.Traffic.IntersectionControl;

namespace OpenSkylines.Tests
{
    /// <summary>The player's signal stages and actuated and adaptive signals at junctions (issue #162).</summary>
    public class SignalStageEditTests
    {
        // A four-arm junction at the origin: segment 0 east, 1 north, 2 west, 3 south.
        static NetworkInput Crossroads(JunctionInput settings)
        {
            var input = new NetworkInput();
            input.Nodes.Add(new NetworkInput.Node { Position = float3.zero, Junction = settings });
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
                    Section = RoadPresets.Get(RoadPresets.LocalStreet),
                });
            }

            input.ShapeJunctions();
            return input;
        }

        static JunctionInput Signals(SignalMode mode = SignalMode.FixedTime)
        {
            var settings = new JunctionInput { Settings = JunctionSettings.Of(RoadControl.Signal) };
            settings.Settings.Mode = mode;
            return settings;
        }

        static SignalStageInput Stage(params (int from, int to)[] movements)
        {
            var stage = new SignalStageInput();
            foreach ((int from, int to) in movements)
            {
                stage.Movements.Add(new StageMovementInput { FromSegment = from, ToSegment = to });
            }

            return stage;
        }

        /// <summary>The junction's movement from one segment to another, as an index from its first.</summary>
        static int Movement(LaneNetwork network, int from, int to)
        {
            NetJunction j = network.Junctions[0];
            for (int m = 0; m < j.MovementCount; m++)
            {
                NetMovement movement = network.Movements[j.MovementStart + m];
                if (!movement.Type.IsCrossing() && network.Arms[j.ArmStart + movement.FromArm].Segment == from &&
                    network.Arms[j.ArmStart + movement.ToArm].Segment == to)
                {
                    return m;
                }
            }

            return -1;
        }

        [Test]
        public void ThePlayersStagesReplaceTheGames()
        {
            JunctionInput settings = Signals();
            settings.Stages = new System.Collections.Generic.List<SignalStageInput>
            {
                Stage((0, 2), (0, 1), (0, 3)),
                Stage((2, 0), (2, 1), (2, 3)),
                Stage((1, 3), (3, 1)),
            };
            settings.Stages[1].GreenMs = 40_000;

            LaneNetwork network = LaneNetworkBuilder.Build(Crossroads(settings));
            NetJunction j = network.Junctions[0];
            Assert.That(j.PlayerStages, Is.True);
            Assert.That(j.StageCount, Is.EqualTo(3));
            int eastWest = Movement(network, 0, 2);
            Assert.That(eastWest, Is.GreaterThanOrEqualTo(0));
            OpenSkylines.Core.Roads.Lanes.SignalStage first = network.Stages[j.StageStart];
            Assert.That(((first.ProtectedMask | first.YieldMask) >> eastWest) & 1ul, Is.EqualTo(1ul), "east to west goes in the first stage");
            OpenSkylines.Core.Roads.Lanes.SignalStage second = network.Stages[j.StageStart + 1];
            Assert.That(((second.ProtectedMask | second.YieldMask) >> eastWest) & 1ul, Is.Zero, "and not in the second");
            Assert.That(second.GreenMs, Is.EqualTo(40_000));
            Assert.That(second.MinGreenMs, Is.InRange(1, second.GreenMs));
            Assert.That(second.MaxGreenMs, Is.GreaterThanOrEqualTo(second.GreenMs));
        }

        [Test]
        public void ConflictingMovementsInOneStageGiveWay()
        {
            JunctionInput settings = Signals();
            settings.Stages = new System.Collections.Generic.List<SignalStageInput> { Stage((0, 2), (1, 3)), Stage((2, 0)) };
            LaneNetwork network = LaneNetworkBuilder.Build(Crossroads(settings));
            NetJunction j = network.Junctions[0];
            OpenSkylines.Core.Roads.Lanes.SignalStage first = network.Stages[j.StageStart];
            int eastWest = Movement(network, 0, 2), northSouth = Movement(network, 1, 3);
            Assert.That((first.ProtectedMask >> eastWest) & 1ul, Is.EqualTo(1ul), "the first named keeps its green arrow");
            Assert.That((first.ProtectedMask >> northSouth) & 1ul, Is.Zero, "the crossing one does not get one too");
            Assert.That((first.YieldMask >> northSouth) & 1ul, Is.EqualTo(1ul), "it goes, giving way");
        }

        [Test]
        public void StagesOnRoadsThatAreGoneFallBackToTheGames()
        {
            JunctionInput settings = Signals();
            settings.Stages = new System.Collections.Generic.List<SignalStageInput> { Stage((7, 8)) };
            LaneNetwork network = LaneNetworkBuilder.Build(Crossroads(settings));
            Assert.That(network.Junctions[0].PlayerStages, Is.False);
            Assert.That(network.Junctions[0].StageCount, Is.GreaterThan(1));
        }

        [Test]
        public void TheModeReachesTheTrafficsPlan()
        {
            LaneNetwork network = LaneNetworkBuilder.Build(Crossroads(Signals(SignalMode.Actuated)));
            Assert.That(network.Junctions[0].SignalMode, Is.EqualTo(SignalMode.Actuated));
            TrafficNetwork traffic = TrafficNetworkAdapter.Build(network).Network;
            Intersection node = traffic.Intersections.First(i => i.Control == TrafficControl.Signal);
            Assert.That(node.Signals.Mode, Is.EqualTo(SignalMode.Actuated));
            Assert.That(node.Signals.Stages.All(s => s.MinGreenTicks > 0 && s.MaxGreen >= s.GreenTicks), Is.True);
        }

        [Test]
        public void AnEmptyActuatedJunctionRestsOnGreenAndAFixedOneCycles()
        {
            TrafficNetwork actuated = TrafficNetworkAdapter.Build(LaneNetworkBuilder.Build(Crossroads(Signals(SignalMode.Actuated)))).Network;
            TrafficNetwork fixedTime = TrafficNetworkAdapter.Build(LaneNetworkBuilder.Build(Crossroads(Signals()))).Network;
            int junction = actuated.Intersections.First(i => i.Control == TrafficControl.Signal).Id;
            var a = new TrafficSim(actuated);
            var f = new TrafficSim(fixedTime);
            var stagesA = new System.Collections.Generic.HashSet<int>();
            var stagesF = new System.Collections.Generic.HashSet<int>();
            for (ulong t = 1; t < 300 * (ulong)SimConstants.TicksPerSecond; t++)
            {
                a.Step(t);
                f.Step(t);
                if (t < 60 * (ulong)SimConstants.TicksPerSecond)
                {
                    continue; // it may be finishing an amber when it takes over
                }

                stagesA.Add(a.SignalState(junction).stage);
                stagesF.Add(f.SignalState(junction).stage);
                Assert.That(a.SignalState(junction).phase, Is.EqualTo(SignalPhase.Green));
            }

            Assert.That(a.SignalControl.Has(junction), Is.True, "the actuated junction runs its own state");
            Assert.That(stagesA.Count, Is.EqualTo(1), "nobody calls another stage: it rests on green");
            Assert.That(stagesF.Count, Is.GreaterThan(1), "fixed time goes round regardless");
            Assert.That(f.SignalControl.Count, Is.Zero);
        }
    }
}
