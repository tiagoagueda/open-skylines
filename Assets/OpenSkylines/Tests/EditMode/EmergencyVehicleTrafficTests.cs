using System.Collections.Generic;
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
    /// <summary>
    /// Emergency vehicles at signals (issue #157): pre-emption, going through red with
    /// care, and others giving way. The emergency vehicles are synthetic: an agent the
    /// test says has blue lights (<see cref="TrafficSim.IsEmergency"/>).
    /// </summary>
    public class EmergencyVehicleTrafficTests
    {
        static readonly float3[] Ends = { new float3(120, 0, 0), new float3(0, 0, 120), new float3(-120, 0, 0), new float3(0, 0, -120) };
        const int East = 0, North = 1, West = 2, South = 3;
        static readonly int Minute = 60 * SimConstants.TicksPerSecond;

        [TearDown]
        public void TearDown() => Rules.Clear();

        static SimClock Clock() => SimClock.Create(42, GameCalendar.ToMilliseconds(2026, 1, 1, 6));

        /// <summary>
        /// A signalled crossroads of local streets: east-west green for the first minute,
        /// then north-south for a minute. Anyone from the south faces red at first.
        /// </summary>
        static TrafficSim Crossroads(HashSet<int> blueLights)
        {
            var input = new Lanes.NetworkInput { Side = TrafficSide.Right };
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
                    Section = Lanes.RoadPresets.Get(Lanes.RoadPresets.LocalStreet, TrafficSide.Right),
                });
            }

            input.ShapeJunctions();
            TrafficNetwork network = Lanes.TrafficNetworkAdapter.Build(Lanes.LaneNetworkBuilder.Build(input), PriorityRule.FirstCome).Network;

            var eastWest = new SignalStage { GreenTicks = Minute };
            var northSouth = new SignalStage { GreenTicks = Minute };
            foreach (int id in network.Intersections[0].Turns)
            {
                Turn turn = network.Turns[id];
                if (turn.IsWalking)
                {
                    continue;
                }

                int from = network.Lanes[turn.FromLane].From;
                (from == East + 1 || from == West + 1 ? eastWest : northSouth).Protected.Add(id);
            }

            var plan = new SignalPlan();
            plan.Stages.Add(eastWest);
            plan.Stages.Add(northSouth);
            network.SetSignals(0, plan);
            return new TrafficSim(network) { IsEmergency = blueLights.Contains };
        }

        static int Drive(TrafficSim sim, int from, int to, ulong depart = 0, float along = 10f)
        {
            Lane start = sim.Network.Lanes.First(l => l.Kind == LaneKind.Driving && l.From == from + 1);
            Lane end = sim.Network.Lanes.First(l => l.Kind == LaneKind.Driving && l.To == to + 1);
            return sim.AddTrip(TravelMode.Car, start.Id, along, end.Id, end.Length - 10f, depart);
        }

        /// <summary>Steps until <paramref name="agent"/> arrives; its arrival tick, or 0 after three minutes.</summary>
        static ulong RunUntilArrived(TrafficSim sim, int agent, System.Action<ulong> each = null)
        {
            for (ulong tick = 1; tick < (ulong)(3 * Minute); tick++)
            {
                sim.Step(tick);
                each?.Invoke(tick);
                if (sim.Agents[agent].Arrived)
                {
                    return tick;
                }
            }

            return 0;
        }

        [Test]
        public void AnOrdinaryCarWaitsForItsGreen()
        {
            TrafficSim sim = Crossroads(new HashSet<int>());
            int car = Drive(sim, South, North);
            ulong arrived = RunUntilArrived(sim, car);
            Assert.That(arrived, Is.GreaterThan((ulong)Minute), "red for the first minute");
            Assert.That(sim.Preemption.Preemptions, Is.Zero);
        }

        [Test]
        public void AnEmergencyVehicleTurnsTheSignalGreenForItsApproach()
        {
            var blue = new HashSet<int>();
            TrafficSim sim = Crossroads(blue);
            int ambulance = Drive(sim, South, North);
            blue.Add(ambulance);

            bool clearedFirst = false, greenForIt = false;
            ulong arrived = RunUntilArrived(sim, ambulance, tick =>
            {
                (int stage, SignalPhase phase, _) = sim.SignalState(0);
                clearedFirst |= stage == 0 && phase == SignalPhase.Amber && !greenForIt;
                greenForIt |= stage == 1 && phase == SignalPhase.Green && tick < (ulong)Minute;
            });

            Assert.That(sim.Preemption.Preemptions, Is.EqualTo(1));
            Assert.That(clearedFirst, Is.True, "the east-west green ran its amber first");
            Assert.That(greenForIt, Is.True, "north-south went green long before its time");
            Assert.That(arrived, Is.GreaterThan(0UL).And.LessThan((ulong)(30 * SimConstants.TicksPerSecond)));

            // Once it has gone, the junction goes back to its plan.
            for (ulong tick = arrived + 1; tick < arrived + (ulong)(10 * SimConstants.TicksPerSecond); tick++)
            {
                sim.Step(tick);
            }

            Assert.That(sim.Preemption.Count, Is.Zero);
            Assert.That(sim.SignalState(0), Is.EqualTo(sim.Network.Intersections[0].Signals.StateAt(sim.Tick)));
        }

        [Test]
        public void WithoutPreemptionItGoesThroughRedWithCare()
        {
            var blue = new HashSet<int>();
            TrafficSim sim = Crossroads(blue);
            sim.SignalPreemptionEnabled = false;
            int fireEngine = Drive(sim, South, North);
            blue.Add(fireEngine);

            bool stopped = false;
            float fastestOnTheTurn = 0f;
            ulong arrived = RunUntilArrived(sim, fireEngine, _ =>
            {
                TrafficAgent a = sim.Agents[fireEngine];
                stopped |= a.Waiting == WaitReason.Signal;
                if (!a.Finished && a.Spawned && sim.Network.IsTurnTraversable(a.CurrentStep.Traversable))
                {
                    fastestOnTheTurn = math.max(fastestOnTheTurn, a.Speed);
                }
            });

            Assert.That(sim.Preemption.Preemptions, Is.Zero, "the ruleset turned pre-emption off");
            Assert.That(stopped, Is.True, "it stops at the red first");
            Assert.That(arrived, Is.GreaterThan(0UL).And.LessThan((ulong)Minute), "then goes before the green");
            Assert.That(fastestOnTheTurn, Is.LessThanOrEqualTo(TrafficSim.EmergencyRedSpeed + 0.01f), "slowly, across the red");
        }

        [Test]
        public void CrossTrafficGivesWayAndNothingLocks()
        {
            var blue = new HashSet<int>();
            TrafficSim sim = Crossroads(blue);
            sim.SignalPreemptionEnabled = false;
            var others = new List<int>();
            for (int i = 0; i < 6; i++)
            {
                others.Add(Drive(sim, East, West, (ulong)(i * 2 * SimConstants.TicksPerSecond)));
                others.Add(Drive(sim, West, East, (ulong)(i * 2 * SimConstants.TicksPerSecond)));
            }

            int police = Drive(sim, South, North);
            blue.Add(police);
            ulong arrived = RunUntilArrived(sim, police);
            Assert.That(arrived, Is.GreaterThan(0UL).And.LessThan((ulong)Minute), "through the green cross traffic, before its own green");

            for (ulong tick = arrived + 1; tick < (ulong)(3 * Minute); tick++)
            {
                sim.Step(tick);
            }

            Assert.That(others.All(id => sim.Agents[id].Arrived), Is.True, "everyone else got through too");
        }

        [Test]
        public void ItIsDeterministic()
        {
            ulong Run()
            {
                var blue = new HashSet<int>();
                TrafficSim sim = Crossroads(blue);
                for (int i = 0; i < 4; i++)
                {
                    Drive(sim, East, West, (ulong)(i * SimConstants.TicksPerSecond));
                }

                int ambulance = Drive(sim, South, North, (ulong)(3 * SimConstants.TicksPerSecond));
                blue.Add(ambulance);
                return RunUntilArrived(sim, ambulance);
            }

            ulong first = Run();
            Assert.That(first, Is.GreaterThan(0UL));
            Assert.That(Run(), Is.EqualTo(first));
        }

        [Test]
        public void TheRulesetCanTurnPreemptionOff()
        {
            Assert.That(TrafficPriorityRules.Default.EmergencyPreemption, Is.True);
            Rules.Activate(Ruleset.FromSource("test", "return { id = 'x', traffic = { emergency_signal_preemption = false } }", "x.lua", Clock()), false);
            Assert.That(TrafficPriorityRules.Current.EmergencyPreemption, Is.False);
            Assert.That(TrafficPriorityRules.Current, Is.EqualTo(TrafficPriorityRules.Default), "nothing to rebuild: the traffic reads it every tick");

            Rules.Activate(Ruleset.FromSource("test", "return { id = 'x', traffic = { } }", "x.lua", Clock()), false);
            Assert.That(TrafficPriorityRules.Current.EmergencyPreemption, Is.True, "on unless a ruleset says otherwise");
        }
    }
}
