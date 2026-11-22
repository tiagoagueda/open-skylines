using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Scripting;
using OpenSkylines.Simulation;
using OpenSkylines.Simulation.Roads;
using OpenSkylines.Simulation.Traffic;
using Unity.Entities;
using Unity.Mathematics;
using Lanes = OpenSkylines.Core.Roads.Lanes;

namespace OpenSkylines.Tests
{
    /// <summary>The ruleset's three priority rules, from its Lua to what vehicles do.</summary>
    public class TrafficPriorityRulesTests
    {
        static readonly float3[] Ends = { new float3(120, 0, 0), new float3(0, 0, 120), new float3(-120, 0, 0), new float3(0, 0, -120) };
        const int East = 0, North = 1, West = 2, South = 3;

        [TearDown]
        public void TearDown() => Rules.Clear();

        static SimClock Clock() => SimClock.Create(42, GameCalendar.ToMilliseconds(2026, 1, 1, 6));

        static void Activate(string traffic) =>
            Rules.Activate(Ruleset.FromSource("test", $"return {{ id = 'x', traffic = {{ {traffic} }} }}", "x.lua", Clock()), false);

        static TrafficNetwork Crossroads(TrafficPriorityRules rules, string eastWest = Lanes.RoadPresets.LocalStreet,
            Lanes.CrossingRule crossings = Lanes.CrossingRule.Auto)
        {
            var settings = new Lanes.JunctionInput();
            for (int i = 0; i < Ends.Length; i++)
            {
                settings.Arms[i] = new Lanes.ArmSettings { Crossing = crossings };
            }

            var input = new Lanes.NetworkInput();
            input.Nodes.Add(new Lanes.NetworkInput.Node { Position = float3.zero, Junction = settings });
            for (int i = 0; i < Ends.Length; i++)
            {
                input.Nodes.Add(new Lanes.NetworkInput.Node { Position = Ends[i] });
                input.Segments.Add(new Lanes.NetworkInput.Segment
                {
                    Key = (ulong)(i + 1),
                    Start = 0,
                    End = i + 1,
                    Curve = Bezier3.Line(float3.zero, Ends[i]),
                    Section = Lanes.RoadPresets.Get(i == East || i == West ? eastWest : Lanes.RoadPresets.LocalStreet),
                });
            }

            input.ShapeJunctions();
            return Lanes.TrafficNetworkAdapter.Build(Lanes.LaneNetworkBuilder.Build(input), rules.Junction,
                rules.PedestriansFirstAtCrossings, rules.RoundaboutEntriesGiveWay).Network;
        }

        static void Drive(TrafficSim sim, int from, int to, ulong depart = 0)
        {
            Lane start = sim.Network.Lanes.First(l => l.Kind == LaneKind.Driving && l.From == from + 1);
            Lane end = sim.Network.Lanes.First(l => l.Kind == LaneKind.Driving && l.To == to + 1);
            sim.AddTrip(TravelMode.Car, start.Id, 10f, end.Id, end.Length - 10f, depart);
        }

        [Test]
        public void TheRulesetsThreeWordsReachTheRules()
        {
            Activate("junction_priority = 'first_to_arrive', roundabout_priority = 'entering', pedestrian_priority_at_crossings = false");
            Assert.That(TrafficPriorityRules.Current, Is.EqualTo(new TrafficPriorityRules(PriorityRule.FirstCome, false, false)));

            Activate("junction_priority = 'left'");
            Assert.That(TrafficPriorityRules.Current, Is.EqualTo(new TrafficPriorityRules(PriorityRule.YieldToLeft)));

            Activate("sides = { road = 'left' }");
            Assert.That(TrafficPriorityRules.Current.Junction, Is.EqualTo(PriorityRule.YieldToLeft), "left-hand traffic's default");

            Activate(string.Empty);
            Assert.That(TrafficPriorityRules.Current, Is.EqualTo(TrafficPriorityRules.Default));

            Activate("roundabout_priority = 'entering'");
            Rules.Clear();
            Assert.That(TrafficPriorityRules.Current, Is.EqualTo(TrafficPriorityRules.Default), "nothing left over from the last game");
        }

        /// <summary>Two cars meet, one northbound and one westbound (on the first one's right): who gets there first.</summary>
        static int FirstThrough(PriorityRule rule, bool northboundAddedFirst)
        {
            var sim = new TrafficSim(Crossroads(new TrafficPriorityRules(rule)));
            if (northboundAddedFirst)
            {
                Drive(sim, South, North);
                Drive(sim, East, West);
            }
            else
            {
                Drive(sim, East, West);
                Drive(sim, South, North);
            }

            for (ulong tick = 1; tick < (ulong)(120 * SimConstants.TicksPerSecond); tick++)
            {
                sim.Step(tick);
                TrafficAgent first = sim.Agents.FirstOrDefault(a => a.Arrived);
                if (first != null)
                {
                    return sim.Network.Lanes[first.EndLane].To - 1;
                }
            }

            return -1;
        }

        [TestCase(true)]
        [TestCase(false)]
        public void JunctionPriorityDecidesWhoGoesFirst(bool northboundAddedFirst)
        {
            Assert.That(FirstThrough(PriorityRule.YieldToRight, northboundAddedFirst), Is.EqualTo(West), "the car from the right");
            Assert.That(FirstThrough(PriorityRule.YieldToLeft, northboundAddedFirst), Is.EqualTo(North), "the car from the left");
            Assert.That(FirstThrough(PriorityRule.FirstCome, northboundAddedFirst), Is.EqualTo(northboundAddedFirst ? North : West), "the first to ask");
        }

        /// <summary>
        /// Ticks cars spent giving way where only pedestrians can make them: no car has priority
        /// over another (first come at equal streets; all from the minor road at a priority junction).
        /// </summary>
        static int GivingWayToPedestrians(bool pedestriansFirst, string eastWest, Lanes.CrossingRule crossings = Lanes.CrossingRule.Auto,
            bool onMajorRoad = false)
        {
            var sim = new TrafficSim(Crossroads(new TrafficPriorityRules(PriorityRule.FirstCome, true, pedestriansFirst), eastWest, crossings));
            var random = new Random(7);
            List<int> walkways = sim.Network.Lanes.Where(l => l.IsWalkway).Select(l => l.Id).ToList();
            for (int i = 0; i < 120; i++)
            {
                int a = walkways[random.NextInt(walkways.Count)], b = walkways[random.NextInt(walkways.Count)];
                sim.AddTrip(TravelMode.Walk, a, 0.5f * sim.Network.Lanes[a].Length, b, 0.5f * sim.Network.Lanes[b].Length,
                    (ulong)random.NextInt(0, 60 * SimConstants.TicksPerSecond));
            }

            for (int i = 0; i < 30; i++)
            {
                bool forward = i % 2 == 0;
                (int a, int b) = onMajorRoad ? (East, West) : (South, North);
                Drive(sim, forward ? a : b, forward ? b : a, (ulong)((30 + 3 * i) * SimConstants.TicksPerSecond));
            }

            // Cars leave from 30 s, so until the patience after that nobody on foot can have waited long
            // enough for a car for drivers to let them across whatever the rules.
            ulong window = (ulong)(30 * SimConstants.TicksPerSecond + TrafficSim.PedestrianPatienceTicks);
            int waited = 0;
            for (ulong tick = 1; tick < window && (sim.ActiveCount > 0 || sim.PendingCount > 0); tick++)
            {
                sim.Step(tick);
                waited += sim.Active.Count(id => sim.Agents[id].IsVehicle && sim.Agents[id].Waiting == WaitReason.GiveWay);
            }

            return waited;
        }

        [TestCase(Lanes.RoadPresets.LocalStreet)]
        [TestCase(Lanes.RoadPresets.Collector)]
        public void PedestrianPriorityTurnsOnAndOff(string eastWest)
        {
            Assert.That(GivingWayToPedestrians(true, eastWest), Is.GreaterThan(0));
            Assert.That(GivingWayToPedestrians(false, eastWest), Is.EqualTo(0));
        }

        [TestCase(Lanes.CrossingRule.Auto)]
        [TestCase(Lanes.CrossingRule.Marked)]
        public void AZebraStopsThePriorityRoad(Lanes.CrossingRule crossings)
        {
            TrafficNetwork network = Crossroads(TrafficPriorityRules.Default, Lanes.RoadPresets.Collector, crossings);
            Intersection junction = network.Intersections[0];
            Assert.That(junction.Control, Is.EqualTo(IntersectionControl.StopSign), "a collector crossing local streets has priority");
            Assert.That(network.Lanes.Where(l => l.Kind == LaneKind.Driving && l.To == 0 && (l.From == East + 1 || l.From == West + 1))
                .All(l => !junction.MustStop(l.Id) && !junction.MustYield(l.Id)), "and the cars below come along it, with no sign");

            Assert.That(GivingWayToPedestrians(true, Lanes.RoadPresets.Collector, crossings, onMajorRoad: true), Is.GreaterThan(0));
            Assert.That(GivingWayToPedestrians(false, Lanes.RoadPresets.Collector, crossings, onMajorRoad: true), Is.EqualTo(0), "unless the ruleset says otherwise");
        }

        [TestCase(Lanes.RoadPresets.LocalStreet, false)]
        [TestCase(Lanes.RoadPresets.Collector, false)]
        [TestCase(Lanes.RoadPresets.Collector, true)]
        public void ACrossingWithoutMarkingsGivesNoPriority(string eastWest, bool onMajorRoad)
        {
            TrafficNetwork network = Crossroads(TrafficPriorityRules.Default, eastWest, Lanes.CrossingRule.Unmarked);
            List<Turn> crossings = network.Turns.Where(t => t.Kind == TurnKind.Crosswalk).ToList();
            Assert.That(crossings, Is.Not.Empty);
            Assert.That(crossings.Any(t => t.Marked), Is.False);
            Assert.That(GivingWayToPedestrians(true, eastWest, Lanes.CrossingRule.Unmarked, onMajorRoad), Is.EqualTo(0));
        }

        /// <summary>One person crosses the major road through a stream of cars: seconds until they are across.</summary>
        static float SecondsToCross(Lanes.CrossingRule crossings, bool pedestriansFirst, float carEverySeconds, out TrafficStats stats)
        {
            var sim = new TrafficSim(Crossroads(new TrafficPriorityRules(PriorityRule.FirstCome, true, pedestriansFirst),
                Lanes.RoadPresets.Collector, crossings));
            TrafficNetwork network = sim.Network;

            // The crossing of the east arm, entered from the sidewalk on one side of it to the other's.
            Turn crossing = network.Turns.First(t => t.Kind == TurnKind.Crosswalk &&
                (network.Lanes[t.FromLane].From == East + 1 || network.Lanes[t.FromLane].To == East + 1));
            Lane from = network.Lanes[crossing.FromLane], to = network.Lanes[crossing.ToLane];
            ulong depart = (ulong)(40 * SimConstants.TicksPerSecond);
            int walker = sim.AddTrip(TravelMode.Walk, from.Id, crossing.FromLaneEnd ? from.Length - 2f : 2f,
                to.Id, crossing.ToLaneStart ? 2f : to.Length - 2f, depart);
            for (float t = 0f; t < 240f; t += carEverySeconds)
            {
                Drive(sim, East, West, (ulong)(t * SimConstants.TicksPerSecond));
                Drive(sim, West, East, (ulong)(t * SimConstants.TicksPerSecond));
            }

            float seconds = float.PositiveInfinity;
            for (ulong tick = 1; tick < (ulong)(20 * 60 * SimConstants.TicksPerSecond) && (sim.ActiveCount > 0 || sim.PendingCount > 0); tick++)
            {
                sim.Step(tick);
                if (float.IsPositiveInfinity(seconds) && sim.Agents[walker].Arrived)
                {
                    seconds = (tick - depart) / (float)SimConstants.TicksPerSecond;
                }
            }

            stats = sim.Stats;
            return seconds;
        }

        [Test]
        public void WithoutPriorityPeopleWaitForAGapButNotForEver()
        {
            float zebra = SecondsToCross(Lanes.CrossingRule.Marked, true, 1.5f, out TrafficStats atZebra);
            float unmarked = SecondsToCross(Lanes.CrossingRule.Unmarked, true, 1.5f, out TrafficStats atUnmarked);
            float ruleOff = SecondsToCross(Lanes.CrossingRule.Marked, false, 1.5f, out _);
            float quiet = SecondsToCross(Lanes.CrossingRule.Unmarked, true, 60f, out _);

            Assert.That(unmarked, Is.GreaterThan(zebra + 10f), "they wait for the traffic");
            Assert.That(unmarked, Is.LessThan(zebra + 120f), "drivers let them across in the end");
            Assert.That(ruleOff, Is.EqualTo(unmarked).Within(0.1f), "a zebra is paint where the ruleset gives no priority");
            Assert.That(quiet, Is.LessThan(30f), "an empty road is crossed at once");
            Assert.That(atZebra.StuckRemovals + atZebra.GridlockRemovals + atUnmarked.StuckRemovals + atUnmarked.GridlockRemovals, Is.EqualTo(0));
        }

        static TrafficNetwork Ring(bool entriesGiveWay)
        {
            var input = new Lanes.NetworkInput();
            Lanes.CrossSection ring = Lanes.RoundaboutDesign.RingSection(Lanes.RoundaboutSize.SingleLane, Core.Setup.TrafficSide.Right, Lanes.RoadClass.Local);
            float radius = Lanes.RoundaboutDesign.Spec(Lanes.RoundaboutSize.SingleLane).CentreRadius;
            for (int i = 0; i < Ends.Length; i++)
            {
                input.Nodes.Add(new Lanes.NetworkInput.Node { Position = math.normalize(Ends[i]) * radius });
            }

            for (int i = 0; i < Ends.Length; i++)
            {
                input.Segments.Add(new Lanes.NetworkInput.Segment
                {
                    Key = (ulong)(100 + i),
                    Start = i,
                    End = (i + 1) % Ends.Length,
                    Curve = Lanes.RoundaboutDesign.Arc(float3.zero, radius, i * math.PI * 0.5f, (i + 1) * math.PI * 0.5f),
                    Section = ring,
                });
                input.Nodes.Add(new Lanes.NetworkInput.Node { Position = Ends[i] });
                input.Segments.Add(new Lanes.NetworkInput.Segment
                {
                    Key = (ulong)(i + 1),
                    Start = input.Nodes.Count - 1,
                    End = i,
                    Curve = Bezier3.Line(Ends[i], input.Nodes[i].Position),
                    Section = Lanes.RoadPresets.Get(Lanes.RoadPresets.LocalStreet),
                });
            }

            input.ShapeJunctions();
            return Lanes.TrafficNetworkAdapter.Build(Lanes.LaneNetworkBuilder.Build(input), PriorityRule.FirstCome,
                roundaboutEntriesGiveWay: entriesGiveWay).Network;
        }

        [TestCase(true)]
        [TestCase(false)]
        public void RoundaboutPriorityDecidesWhoWaits(bool entriesGiveWay)
        {
            TrafficNetwork network = Ring(entriesGiveWay);
            var sim = new TrafficSim(network);
            List<Lane> starts = network.Lanes.Where(l => l.Kind == LaneKind.Driving && l.From >= 4).ToList();
            List<Lane> exits = network.Lanes.Where(l => l.Kind == LaneKind.Driving && l.To >= 4).ToList();
            int trips = 0;
            for (int round = 0; round < 20; round++)
            {
                foreach (Lane from in starts)
                {
                    foreach (Lane to in exits)
                    {
                        if (from.From != to.To)
                        {
                            sim.AddTrip(TravelMode.Car, from.Id, 10f, to.Id, to.Length - 10f,
                                (ulong)((round * 12 + trips % 12) * SimConstants.TicksPerSecond / 2));
                            trips++;
                        }
                    }
                }
            }

            int entryWaits = 0, ringWaits = 0;
            for (ulong tick = 1; tick < (ulong)(30 * 60 * SimConstants.TicksPerSecond) && (sim.ActiveCount > 0 || sim.PendingCount > 0); tick++)
            {
                sim.Step(tick);
                foreach (int id in sim.Active)
                {
                    TrafficAgent car = sim.Agents[id];
                    if (car.Waiting == WaitReason.GiveWay && car.RequestedTurn >= 0)
                    {
                        if (network.Lanes[network.Turns[car.RequestedTurn].FromLane].From >= 4) entryWaits++;
                        else ringWaits++;
                    }
                }
            }

            Assert.That(sim.Stats.Arrived, Is.EqualTo(trips));
            Assert.That(sim.Stats.GridlockRemovals + sim.Stats.StuckRemovals, Is.EqualTo(0));
            Assert.That(entriesGiveWay ? entryWaits : ringWaits, Is.GreaterThan(0), "those told to give way do");
            Assert.That(entriesGiveWay ? ringWaits : entryWaits, Is.EqualTo(0), "those with priority don't");
        }

        [Test]
        public void RunningTrafficFollowsAChangeOfRuleset()
        {
            EconomyServices services = EconomySession.Services;
            var freight = services.Freight;
            var travel = services.Travel;
            var connections = services.Connections;
            using var world = new World("Traffic Rules Test World");
            try
            {
                EntityManager em = world.EntityManager;
                em.SetComponentData(em.CreateEntity(typeof(SimClock)), Clock());
                RoadNetworkEditor.BuildRoad(em, Bezier3.Line(new float3(-150, 0, 0), new float3(150, 0, 0)));
                RoadNetworkEditor.BuildRoad(em, Bezier3.Line(new float3(0, 0, -150), new float3(0, 0, 150)));
                LaneNetworkSystem.Rebuild(em);
                var traffic = world.CreateSystemManaged<TrafficSystem>();

                Activate(string.Empty);
                traffic.Update();
                TrafficSim before = traffic.Sim;
                Assert.That(before.Network.Priority, Is.EqualTo(PriorityRule.YieldToRight));
                Assert.That(before.Network.PedestriansFirstAtCrossings, Is.True);
                Lane lane = before.Network.Lanes.First(l => l.Kind == LaneKind.Driving);
                before.AddTrip(TravelMode.Car, lane.Id, 5f, lane.Id, lane.Length - 5f, before.Tick + 1000);
                Assert.That(before.PendingCount, Is.EqualTo(1));

                Activate("junction_priority = 'right'");
                traffic.Update();
                Assert.That(traffic.Sim, Is.SameAs(before), "the same rules again rebuild nothing");

                Activate("junction_priority = 'left', pedestrian_priority_at_crossings = false");
                traffic.Update();
                Assert.That(traffic.Sim, Is.Not.SameAs(before));
                Assert.That(traffic.Sim.Network.Priority, Is.EqualTo(PriorityRule.YieldToLeft));
                Assert.That(traffic.Sim.Network.PedestriansFirstAtCrossings, Is.False);
                Assert.That(traffic.Sim.ActiveCount + traffic.Sim.PendingCount, Is.EqualTo(1), "the trip carries on");
            }
            finally
            {
                services.Freight = freight;
                services.Travel = travel;
                services.Connections = connections;
            }
        }
    }
}
