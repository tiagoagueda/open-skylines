using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Scripting;
using OpenSkylines.Simulation.Traffic;
using Unity.Mathematics;
using Lanes = OpenSkylines.Core.Roads.Lanes;

namespace OpenSkylines.Tests
{
    /// <summary>Turning on red: the ruleset's <c>turn_on_red</c>, junction signs, and what vehicles at a red signal do.</summary>
    public class TurnOnRedTests
    {
        static readonly float3[] Ends = { new float3(120, 0, 0), new float3(0, 0, 120), new float3(-120, 0, 0), new float3(0, 0, -120) };
        const int East = 0, North = 1, West = 2, South = 3;

        [TearDown]
        public void TearDown() => Rules.Clear();

        static SimClock Clock() => SimClock.Create(42, GameCalendar.ToMilliseconds(2026, 1, 1, 6));

        static void Activate(string traffic) =>
            Rules.Activate(Ruleset.FromSource("test", $"return {{ id = 'x', traffic = {{ {traffic} }} }}", "x.lua", Clock()), false);

        [Test]
        public void TheRulesetsWordReachesTheRules()
        {
            Activate("turn_on_red = 'kerb_side_after_stop'");
            Assert.That(TrafficPriorityRules.Current.TurnOnRed, Is.EqualTo(TurnOnRedRule.NearSideAfterStop));

            Activate("turn_on_red = 'where_signed'");
            Assert.That(TrafficPriorityRules.Current.TurnOnRed, Is.EqualTo(TurnOnRedRule.WhereSigned));

            Activate(string.Empty);
            Assert.That(TrafficPriorityRules.Current.TurnOnRed, Is.EqualTo(TurnOnRedRule.Never));
            Assert.That(TrafficPriorityRules.Current, Is.Not.EqualTo(new TrafficPriorityRules(turnOnRed: TurnOnRedRule.NearSideAfterStop)),
                "a change of the rule rebuilds the traffic network");
        }

        /// <summary>
        /// A crossroads of local streets with signals that show the east-west road green
        /// for ten minutes: everyone coming from the south faces red.
        /// </summary>
        static TrafficSim Crossroads(TurnOnRedRule rule, TrafficSide side = TrafficSide.Right, TurnOnRedSign sign = TurnOnRedSign.None)
        {
            var input = new Lanes.NetworkInput { Side = side };
            input.Nodes.Add(new Lanes.NetworkInput.Node { Position = float3.zero });
            for (int i = 0; i < Ends.Length; i++)
            {
                input.Nodes.Add(new Lanes.NetworkInput.Node { Position = Ends[i] });
                input.Segments.Add(new Lanes.NetworkInput.Segment
                {
                    Key = (ulong)(i + 1),
                    Start = 0,
                    End = i + 1,
                    Curve = Bezier3.Line(float3.zero, Ends[i]),
                    Section = Lanes.RoadPresets.Get(Lanes.RoadPresets.LocalStreet, side),
                });
            }

            input.ShapeJunctions();
            TrafficNetwork network = Lanes.TrafficNetworkAdapter.Build(Lanes.LaneNetworkBuilder.Build(input), PriorityRule.FirstCome,
                turnOnRed: rule).Network;

            var green = new SignalStage { GreenTicks = 10 * 60 * SimConstants.TicksPerSecond };
            foreach (int id in network.Intersections[0].Turns)
            {
                Turn turn = network.Turns[id];
                int from = network.Lanes[turn.FromLane].From;
                if (!turn.IsWalking && (from == East + 1 || from == West + 1))
                {
                    green.Protected.Add(id);
                }
            }

            var plan = new SignalPlan();
            plan.Stages.Add(green);
            network.SetSignals(0, plan);
            network.SetTurnOnRedSign(0, sign);
            return new TrafficSim(network);
        }

        static int Drive(TrafficSim sim, int from, int to, ulong depart = 0)
        {
            Lane start = sim.Network.Lanes.First(l => l.Kind == LaneKind.Driving && l.From == from + 1);
            Lane end = sim.Network.Lanes.First(l => l.Kind == LaneKind.Driving && l.To == to + 1);
            return sim.AddTrip(TravelMode.Car, start.Id, 10f, end.Id, end.Length - 10f, depart);
        }

        /// <summary>Seconds until a car from the south, facing red, gets to <paramref name="to"/>; infinity if it is still waiting after two minutes.</summary>
        static float SecondsFromTheSouth(TrafficSim sim, int to, out bool stoppedAtRed)
        {
            int car = Drive(sim, South, to);
            stoppedAtRed = false;
            for (ulong tick = 1; tick < (ulong)(120 * SimConstants.TicksPerSecond); tick++)
            {
                sim.Step(tick);
                TrafficAgent agent = sim.Agents[car];
                stoppedAtRed |= agent.Waiting == WaitReason.Signal;
                if (agent.Arrived)
                {
                    return tick / (float)SimConstants.TicksPerSecond;
                }
            }

            return float.PositiveInfinity;
        }

        [Test]
        public void WhereTheRulesetAllowsItACarTurnsToTheKerbSideAfterStopping()
        {
            float turned = SecondsFromTheSouth(Crossroads(TurnOnRedRule.NearSideAfterStop), East, out bool stopped);
            Assert.That(turned, Is.LessThan(60f), "a right turn on red, where traffic keeps right");
            Assert.That(stopped, Is.True, "but only after stopping at the line");

            Assert.That(SecondsFromTheSouth(Crossroads(TurnOnRedRule.NearSideAfterStop), North, out _), Is.EqualTo(float.PositiveInfinity),
                "straight on waits for green");
            Assert.That(SecondsFromTheSouth(Crossroads(TurnOnRedRule.NearSideAfterStop), West, out _), Is.EqualTo(float.PositiveInfinity),
                "so does the turn across the road");
        }

        [Test]
        public void ElsewhereRedMeansWaitUnlessASignSaysOtherwise()
        {
            Assert.That(SecondsFromTheSouth(Crossroads(TurnOnRedRule.Never), East, out _), Is.EqualTo(float.PositiveInfinity));
            Assert.That(SecondsFromTheSouth(Crossroads(TurnOnRedRule.WhereSigned), East, out _), Is.EqualTo(float.PositiveInfinity),
                "no sign here");
            Assert.That(SecondsFromTheSouth(Crossroads(TurnOnRedRule.WhereSigned, sign: TurnOnRedSign.Allowed), East, out _), Is.LessThan(60f),
                "a sign (or flashing arrow) allows it");
            Assert.That(SecondsFromTheSouth(Crossroads(TurnOnRedRule.NearSideAfterStop, sign: TurnOnRedSign.Forbidden), East, out _),
                Is.EqualTo(float.PositiveInfinity), "\"no turn on red\"");
        }

        [Test]
        public void WhereTrafficKeepsLeftTheTurnIsToTheLeft()
        {
            Assert.That(SecondsFromTheSouth(Crossroads(TurnOnRedRule.NearSideAfterStop, TrafficSide.Left), West, out _), Is.LessThan(60f));
            Assert.That(SecondsFromTheSouth(Crossroads(TurnOnRedRule.NearSideAfterStop, TrafficSide.Left), East, out _),
                Is.EqualTo(float.PositiveInfinity));
        }

        [Test]
        public void TheTurnGivesWayToTrafficOnGreen()
        {
            TrafficSim sim = Crossroads(TurnOnRedRule.NearSideAfterStop);
            // A close stream eastbound, on the green, into the lane the turn joins; it ends after 40 s.
            for (int i = 0; i < 20; i++)
            {
                Drive(sim, West, East, (ulong)(2 * i * SimConstants.TicksPerSecond));
            }

            int car = Drive(sim, South, East);
            bool gaveWay = false;
            for (ulong tick = 1; tick < (ulong)(5 * 60 * SimConstants.TicksPerSecond) && (sim.ActiveCount > 0 || sim.PendingCount > 0); tick++)
            {
                sim.Step(tick);
                gaveWay |= sim.Agents[car].Waiting == WaitReason.GiveWay;
            }

            Assert.That(gaveWay, Is.True, "it waits for a gap in the traffic the signal lets go");
            Assert.That(sim.Agents[car].Arrived, Is.True, "and takes one");
            Assert.That(sim.Stats.Arrived, Is.EqualTo(21));
            Assert.That(sim.Stats.GridlockRemovals + sim.Stats.StuckRemovals, Is.EqualTo(0));
        }

        [Test]
        public void TheSameTripsTurnOnRedTheSameWay()
        {
            float RunOnce()
            {
                TrafficSim sim = Crossroads(TurnOnRedRule.NearSideAfterStop);
                for (int i = 0; i < 10; i++)
                {
                    Drive(sim, West, East, (ulong)(3 * i * SimConstants.TicksPerSecond));
                }

                return SecondsFromTheSouth(sim, East, out _);
            }

            float first = RunOnce();
            Assert.That(first, Is.LessThan(120f));
            Assert.That(RunOnce(), Is.EqualTo(first));
        }
    }
}
