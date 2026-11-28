using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Core.Transport;
using OpenSkylines.Simulation.Traffic;
using Unity.Mathematics;
using RoadControl = OpenSkylines.Core.Roads.Lanes.IntersectionControl;
using TrafficControl = OpenSkylines.Core.Traffic.IntersectionControl;

namespace OpenSkylines.Tests
{
    /// <summary>Player settings at junctions: control, right of way, crossings, signal timings and tolls.</summary>
    public class JunctionSettingsTests
    {
        // A junction at the origin with arms 100 m long: east, north, west, south (segment i ends at node i + 1).
        static NetworkInput Junction(int arms, string preset = RoadPresets.LocalStreet, JunctionInput settings = null)
        {
            var input = new NetworkInput();
            input.Nodes.Add(new NetworkInput.Node { Position = float3.zero, Junction = settings });
            float3[] ends = { new float3(100, 0, 0), new float3(0, 0, 100), new float3(-100, 0, 0), new float3(0, 0, -100) };
            for (int i = 0; i < arms; i++)
            {
                input.Nodes.Add(new NetworkInput.Node { Position = ends[i] });
                input.Segments.Add(new NetworkInput.Segment
                {
                    Key = (ulong)(i + 1),
                    Start = 0,
                    End = i + 1,
                    Curve = Bezier3.Line(float3.zero, ends[i]),
                    Section = RoadPresets.Get(preset),
                });
            }

            input.ShapeJunctions();
            return input;
        }

        // A straight road through a node at the origin: segment 0 east, segment 1 west.
        static NetworkInput Straight(JunctionInput settings, string preset = RoadPresets.LocalStreet)
        {
            var input = new NetworkInput();
            input.Nodes.Add(new NetworkInput.Node { Position = float3.zero, Junction = settings });
            input.Nodes.Add(new NetworkInput.Node { Position = new float3(200, 0, 0) });
            input.Nodes.Add(new NetworkInput.Node { Position = new float3(-200, 0, 0) });
            input.Segments.Add(new NetworkInput.Segment { Key = 1, Start = 0, End = 1, Curve = Bezier3.Line(float3.zero, new float3(200, 0, 0)), Section = RoadPresets.Get(preset) });
            input.Segments.Add(new NetworkInput.Segment { Key = 2, Start = 0, End = 2, Curve = Bezier3.Line(float3.zero, new float3(-200, 0, 0)), Section = RoadPresets.Get(preset) });
            input.ShapeJunctions();
            return input;
        }

        static JunctionInput With(RoadControl control)
        {
            var settings = new JunctionInput { Settings = JunctionSettings.Of(control) };
            return settings;
        }

        static NetArm[] ArmsOf(LaneNetwork network, int junction)
        {
            NetJunction j = network.Junctions[junction];
            return network.Arms.Skip(j.ArmStart).Take(j.ArmCount).ToArray();
        }

        [Test]
        public void WithoutSettingsTheGameChoosesAsBefore()
        {
            LaneNetwork network = LaneNetworkBuilder.Build(Junction(4));
            Assert.That(network.Junctions[0].Control, Is.EqualTo(RoadControl.Uncontrolled));
            Assert.That(network.Junctions[0].PlayerControl, Is.False);
        }

        [Test]
        public void TrafficLightsCanBeTurnedOnAndOff()
        {
            LaneNetwork on = LaneNetworkBuilder.Build(Junction(4, settings: With(RoadControl.Signal)));
            Assert.That(on.Junctions[0].Control, Is.EqualTo(RoadControl.Signal));
            Assert.That(on.Junctions[0].StageCount, Is.GreaterThan(1));
            Assert.That(on.StageAt(0, 0), Is.GreaterThanOrEqualTo(0));

            LaneNetwork avenues = LaneNetworkBuilder.Build(Junction(4, RoadPresets.Avenue));
            Assert.That(avenues.Junctions[0].Control, Is.EqualTo(RoadControl.Signal), "avenues get lights by default");
            LaneNetwork off = LaneNetworkBuilder.Build(Junction(4, RoadPresets.Avenue, With(RoadControl.Uncontrolled)));
            Assert.That(off.Junctions[0].Control, Is.EqualTo(RoadControl.Uncontrolled));
            Assert.That(off.Junctions[0].StageCount, Is.Zero);

            TrafficNetwork traffic = TrafficNetworkAdapter.Build(off).Network;
            Assert.That(traffic.Intersections[0].Control, Is.EqualTo(TrafficControl.Uncontrolled));
        }

        [Test]
        public void GreenTimeAndOffsetCanBeSet()
        {
            JunctionInput settings = With(RoadControl.Signal);
            settings.Settings.GreenMs = 40_000;
            settings.Settings.OffsetMs = 12_000;
            LaneNetwork network = LaneNetworkBuilder.Build(Junction(4, settings: settings));
            NetJunction j = network.Junctions[0];
            Assert.That(j.SignalOffsetMs, Is.EqualTo(12_000));
            for (int s = 0; s < j.StageCount; s++)
            {
                Assert.That(network.Stages[j.StageStart + s].GreenMs, Is.GreaterThanOrEqualTo(40_000));
            }

            Assert.That(network.Stages[j.StageStart].GreenMs, Is.EqualTo(40_000).Or.GreaterThan(40_000), "never shorter than a crossing needs");
        }

        [Test]
        public void SettingsAreClampedToSensibleValues()
        {
            JunctionSettings s = JunctionSettings.Of(RoadControl.Signal);
            s.GreenMs = 1_000;
            s.TollCents = -5;
            JunctionSettings c = s.Clamped();
            Assert.That(c.GreenMs, Is.EqualTo(JunctionSettings.MinGreenMs));
            Assert.That(c.TollCents, Is.Zero);
            Assert.That(JunctionSettings.Auto.IsAuto, Is.True);
        }

        [Test]
        public void ATurnOnRedSignIsSetPerApproach()
        {
            // Lights, and a "turning on red allowed" sign on the east road only (segment 0); the rules say never.
            JunctionInput settings = With(RoadControl.Signal);
            settings.Arms[0] = new ArmSettings { TurnOnRed = TurnOnRedSign.Allowed };
            TrafficNetwork traffic = TrafficNetworkAdapter.Build(LaneNetworkBuilder.Build(Junction(4, settings: settings))).Network;
            Intersection node = traffic.Intersections[0];
            int signed = 0, unsigned = 0;
            foreach (int id in node.Turns)
            {
                Turn turn = traffic.Turns[id];
                if (turn.IsWalking || turn.Kind != traffic.NearSideTurn)
                {
                    continue;
                }

                bool allowed = traffic.MayTurnOnRed(node, turn);
                if (traffic.Lanes[turn.FromLane].TurnOnRedSign == TurnOnRedSign.Allowed)
                {
                    Assert.That(allowed, Is.True, "the signed approach may turn on red");
                    signed++;
                }
                else
                {
                    Assert.That(allowed, Is.False, "the others keep to the rules");
                    unsigned++;
                }
            }

            Assert.That(signed, Is.GreaterThan(0), "the east road's near-side turn carries the sign");
            Assert.That(unsigned, Is.GreaterThan(0));
            Assert.That(new ArmSettings { TurnOnRed = TurnOnRedSign.Forbidden }.IsAuto, Is.False, "a sign alone is kept");
        }

        [Test]
        public void TransitPriorityIsSetPerJunctionAndReachesTheTraffic()
        {
            JunctionInput settings = With(RoadControl.Signal);
            settings.Settings.TransitPriority = TransitPrioritySetting.TramsAndBuses;
            TrafficNetwork traffic = TrafficNetworkAdapter.Build(LaneNetworkBuilder.Build(Junction(4, settings: settings))).Network;
            Assert.That(traffic.Intersections[0].TransitPriority, Is.EqualTo(TransitPrioritySetting.TramsAndBuses));
            Assert.That(TrafficNetworkAdapter.Build(LaneNetworkBuilder.Build(Junction(4))).Network.Intersections[0].TransitPriority,
                Is.EqualTo(TransitPrioritySetting.Auto), "as the rules say unless set");

            JunctionSettings only = JunctionSettings.Auto;
            only.TransitPriority = TransitPrioritySetting.Off;
            Assert.That(only.IsAuto, Is.False, "a junction with only a transit setting keeps it");
            only.TransitPriority = (TransitPrioritySetting)200;
            Assert.That(only.Clamped().TransitPriority, Is.EqualTo(TransitPrioritySetting.Auto), "a setting the game does not know is refused");
        }

        [Test]
        public void APriorityRoadBetweenEqualsRunsStraightThrough()
        {
            LaneNetwork network = LaneNetworkBuilder.Build(Junction(4, settings: With(RoadControl.Priority)));
            Assert.That(network.Junctions[0].Control, Is.EqualTo(RoadControl.Priority));
            NetArm[] arms = ArmsOf(network, 0);
            NetArm[] majors = arms.Where(a => a.Rule == ApproachRule.Major).ToArray();
            Assert.That(majors.Length, Is.EqualTo(2));
            Assert.That(math.dot(majors[0].Direction, majors[1].Direction), Is.LessThan(-0.99f), "the two majors face each other");
            Assert.That(arms.Count(a => a.Rule == ApproachRule.Yield), Is.EqualTo(2));
        }

        [Test]
        public void EachRoadCanBeGivenPriorityYieldOrStop()
        {
            JunctionInput settings = With(RoadControl.Priority);
            settings.Arms[1] = ArmSettings.WithRule(ApproachRule.Major); // north
            settings.Arms[3] = ArmSettings.WithRule(ApproachRule.Major); // south
            settings.Arms[0] = ArmSettings.WithRule(ApproachRule.Stop);  // east
            settings.Arms[2] = ArmSettings.WithRule(ApproachRule.Yield); // west
            LaneNetwork network = LaneNetworkBuilder.Build(Junction(4, settings: settings));
            NetArm[] arms = ArmsOf(network, 0);
            Assert.That(arms.First(a => a.Segment == 0).Rule, Is.EqualTo(ApproachRule.Stop));
            Assert.That(arms.First(a => a.Segment == 1).Rule, Is.EqualTo(ApproachRule.Major));
            Assert.That(arms.First(a => a.Segment == 2).Rule, Is.EqualTo(ApproachRule.Yield));

            TrafficNetworkAdapter.Result result = TrafficNetworkAdapter.Build(network);
            Intersection node = result.Network.Intersections[0];
            Assert.That(node.Control, Is.EqualTo(TrafficControl.StopSign));
            foreach (int lane in node.StopLanes)
            {
                Assert.That(network.Lanes[result.RoadLane[lane]].Segment, Is.EqualTo(0), "only the east road stops");
            }

            foreach (int lane in node.YieldLanes)
            {
                Assert.That(network.Lanes[result.RoadLane[lane]].Segment, Is.EqualTo(2), "the west road gives way without stopping");
            }

            Assert.That(node.StopLanes.Count, Is.GreaterThan(0));
            Assert.That(node.YieldLanes.Count, Is.GreaterThan(0));
        }

        [Test]
        public void AnAllWayStopStopsEveryApproach()
        {
            LaneNetwork network = LaneNetworkBuilder.Build(Junction(4, settings: With(RoadControl.AllWayStop)));
            TrafficNetwork traffic = TrafficNetworkAdapter.Build(network).Network;
            Intersection node = traffic.Intersections[0];
            Assert.That(node.StopLanes.Count, Is.EqualTo(traffic.IncomingLanes(0).Count(l => traffic.Lanes[l].Kind == LaneKind.Driving)));
        }

        [Test]
        public void ControlsThatDoNotFitFallBackToTheGamesChoice()
        {
            // A toll needs a road through a point, not a crossroads; an all-way stop needs a junction.
            LaneNetwork toll = LaneNetworkBuilder.Build(Junction(4, settings: With(RoadControl.TollBarrier)));
            Assert.That(toll.Junctions[0].Control, Is.EqualTo(RoadControl.Uncontrolled));
            LaneNetwork stop = LaneNetworkBuilder.Build(Straight(With(RoadControl.AllWayStop)));
            Assert.That(stop.Junctions[0].Control, Is.EqualTo(RoadControl.None));
        }

        [Test]
        public void CrossingsCanBeRemovedUnmarkedOrAddedOnAStraightRoad()
        {
            int Crossings(LaneNetwork n, TurnType type) => n.Turns.Count(t => t.Junction == 0 && t.Type == type);

            LaneNetwork plain = LaneNetworkBuilder.Build(Junction(4));
            Assert.That(Crossings(plain, TurnType.Crosswalk), Is.EqualTo(4));

            var settings = new JunctionInput();
            settings.Arms[0] = new ArmSettings { Crossing = CrossingRule.None };
            settings.Arms[1] = new ArmSettings { Crossing = CrossingRule.Unmarked };
            LaneNetwork edited = LaneNetworkBuilder.Build(Junction(4, settings: settings));
            Assert.That(Crossings(edited, TurnType.Crosswalk), Is.EqualTo(2));
            Assert.That(Crossings(edited, TurnType.UnmarkedCrossing), Is.EqualTo(1));

            Assert.That(Crossings(LaneNetworkBuilder.Build(Straight(null)), TurnType.Crosswalk), Is.Zero, "no crossing mid-road by default");
            var zebra = new JunctionInput();
            zebra.Arms[0] = new ArmSettings { Crossing = CrossingRule.Marked };
            Assert.That(Crossings(LaneNetworkBuilder.Build(Straight(zebra)), TurnType.Crosswalk), Is.EqualTo(1), "a zebra crossing mid-road");
            Assert.That(Crossings(LaneNetworkBuilder.Build(Straight(With(RoadControl.Signal))), TurnType.Crosswalk), Is.GreaterThan(0), "a light-controlled crossing");
        }

        // ------------------------------------------------------------ tolls

        static TrafficSim TollRoad(RoadControl control, int cents, out int from, out int to)
        {
            JunctionInput settings = With(control);
            settings.Settings.TollCents = cents;
            LaneNetwork network = LaneNetworkBuilder.Build(Straight(settings, RoadPresets.TrunkRoad));
            Assert.That(network.Junctions[0].Control, Is.EqualTo(control));
            TrafficNetwork traffic = TrafficNetworkAdapter.Build(network).Network;
            // West node (2) to the toll (0), then on to the east node (1).
            from = traffic.Lanes.First(l => l.Kind == LaneKind.Driving && l.From == 2 && l.To == 0).Id;
            to = traffic.Lanes.First(l => l.Kind == LaneKind.Driving && l.From == 0 && l.To == 1).Id;
            return new TrafficSim(traffic);
        }

        static ulong Drive(TrafficSim sim, int from, int to, out ulong arrivedTick)
        {
            sim.AddTrip(TravelMode.Car, from, 20f, to, 180f, 0);
            ulong tick = 0;
            arrivedTick = 0;
            for (int i = 0; i < 5 * 60 * SimConstants.TicksPerSecond; i++)
            {
                sim.Step(++tick);
                if (sim.Stats.Arrived > 0)
                {
                    arrivedTick = tick;
                    break;
                }
            }

            return tick;
        }

        [Test]
        public void ATollBarrierStopsEveryCarAndCharges()
        {
            TrafficSim barrier = TollRoad(RoadControl.TollBarrier, 150, out int from, out int to);
            Intersection node = barrier.Network.Intersections[0];
            Assert.That(node.StopTicks, Is.EqualTo(JunctionSettings.DefaultTollServiceMs * SimConstants.TicksPerSecond / 1000));
            Assert.That(node.TollCents, Is.EqualTo(150));
            Drive(barrier, from, to, out ulong barrierTime);
            Assert.That(barrier.Stats.Arrived, Is.EqualTo(1));
            Assert.That(barrier.Stats.TollsPaid, Is.EqualTo(1));
            Assert.That(barrier.Stats.TollCents, Is.EqualTo(150));

            TrafficSim gantry = TollRoad(RoadControl.TollGantry, 150, out from, out to);
            Assert.That(gantry.Network.Intersections[0].StopLanes, Is.Empty, "nobody stops at a gantry");
            Drive(gantry, from, to, out ulong gantryTime);
            Assert.That(gantry.Stats.TollCents, Is.EqualTo(150));
            Assert.That(barrierTime - gantryTime, Is.GreaterThanOrEqualTo((ulong)(10 * SimConstants.TicksPerSecond)),
                "stopping to pay takes the booth's service time");
        }

        [Test]
        public void TheSameSettingsGiveTheSameNetwork()
        {
            JunctionInput settings = With(RoadControl.Signal);
            settings.Settings.GreenMs = 30_000;
            LaneNetwork a = LaneNetworkBuilder.Build(Junction(4, settings: settings));
            LaneNetwork b = LaneNetworkBuilder.Build(Junction(4, settings: settings));
            Assert.That(a.Stages.Select(s => (s.ProtectedMask, s.GreenMs)), Is.EqualTo(b.Stages.Select(s => (s.ProtectedMask, s.GreenMs))));
        }
    }

    /// <summary>Road supplements, the wider range of presets, tram track and trolleybus wires.</summary>
    public class RoadSupplementTests
    {
        [Test]
        public void ParkingLayoutsWidenTheStripAndKeepTheirSettings()
        {
            CrossSection street = RoadPresets.Get(RoadPresets.LocalStreet);
            CrossSection angled = KerbParkingChoices.SetLayout(street, ParkingLayout.Angled);
            Assert.That(angled.Validate(), Is.Empty);
            Assert.That(angled.Lanes.Where(l => l.Type == LaneType.Parking).Select(l => l.Width), Is.All.EqualTo(4.8f).Within(1e-4f));
            Assert.That(angled.Lanes.Count(l => l.Type == LaneType.Parking), Is.EqualTo(2), "parking added on both sides");

            CrossSection perpendicular = angled.WithParkingLayout(ParkingLayout.Perpendicular);
            Assert.That(perpendicular.TotalWidth, Is.EqualTo(angled.TotalWidth + 0.4f).Within(1e-3f));

            CrossSection reserved = KerbParkingChoices.ToggleReserved(perpendicular, BayUse.Disabled);
            reserved = KerbParkingChoices.SetCharger(reserved, ChargerKind.DcFast);
            Assert.That(reserved.Kerb.Disabled, Is.EqualTo(1));
            Assert.That(reserved.Kerb.EvCharging, Is.EqualTo(2), "choosing a charger adds charging bays");
            Assert.That(reserved.Kerb.Charger, Is.EqualTo(ChargerKind.DcFast));
            Assert.That(reserved.Mirrored().Kerb, Is.EqualTo(reserved.Kerb));
            Assert.That(reserved.Clone().Kerb, Is.EqualTo(reserved.Kerb));
            Assert.That(KerbParkingChoices.ToggleReserved(reserved, BayUse.Disabled).Kerb.Disabled, Is.EqualTo(0));
        }

        [Test]
        public void TrafficParkingLanesCarryTheKerbLayout()
        {
            CrossSection section = KerbParkingChoices.SetReserved(
                KerbParkingChoices.SetLayout(RoadPresets.Get(RoadPresets.LocalStreet), ParkingLayout.Perpendicular), BayUse.Taxi, 1);
            var input = new NetworkInput();
            input.Nodes.Add(new NetworkInput.Node { Position = float3.zero });
            input.Nodes.Add(new NetworkInput.Node { Position = new float3(200, 0, 0) });
            input.Segments.Add(new NetworkInput.Segment { Key = 1, Start = 0, End = 1, Curve = Bezier3.Line(float3.zero, new float3(200, 0, 0)), Section = section });
            input.ShapeJunctions();
            TrafficNetwork traffic = TrafficNetworkAdapter.Build(LaneNetworkBuilder.Build(input)).Network;
            Lane[] parking = traffic.Lanes.Where(l => l.Kind == LaneKind.Parking).ToArray();
            Assert.That(parking, Has.Length.EqualTo(2));
            foreach (Lane lane in parking)
            {
                Assert.That(lane.Kerb.Layout, Is.EqualTo(ParkingLayout.Perpendicular));
                Assert.That(lane.Kerb.Taxi, Is.EqualTo(1));
            }

            Assert.That(traffic.Lanes.Where(l => l.Kind == LaneKind.Driving).Select(l => l.Kerb), Is.All.EqualTo(default(KerbParking)));
        }

        [Test]
        public void ParkingWordsParse()
        {
            Assert.That(KerbParkingChoices.TryParseLayout("angled", out ParkingLayout layout) && layout == ParkingLayout.Angled);
            Assert.That(KerbParkingChoices.TryParseUse("ev", out BayUse use) && use == BayUse.EvCharging);
            Assert.That(KerbParkingChoices.TryParseCharger("dc150", out ChargerKind charger) && charger == ChargerKind.DcHigh);
            foreach (BayUse u in KerbParkingChoices.Uses)
            {
                Assert.That(OpenSkylines.UI.LucideIcons.Shapes.ContainsKey(KerbParkingChoices.UseIcon(u)), Is.True, u.ToString());
            }

            foreach (ChargerKind c in Chargers.All)
            {
                Assert.That(OpenSkylines.UI.LucideIcons.Shapes.ContainsKey(Chargers.Icon(c)), Is.True, c.ToString());
            }

            foreach (ParkingLayout l in KerbParkingChoices.Layouts)
            {
                Assert.That(OpenSkylines.UI.LucideIcons.Shapes.ContainsKey(KerbParkingChoices.LayoutIcon(l)), Is.True, l.ToString());
            }
        }

        [Test]
        public void EverySupplementSwitchesOnAndOffCleanly()
        {
            foreach (string id in new[] { RoadPresets.LocalStreet, RoadPresets.Avenue, RoadPresets.WideStreet, RoadPresets.Collector })
            {
                foreach (RoadSupplement supplement in RoadSupplements.All)
                {
                    CrossSection start = RoadPresets.Get(id);
                    if (supplement == RoadSupplement.Trees && RoadSupplements.Has(start, supplement))
                    {
                        continue;
                    }

                    CrossSection on = RoadSupplements.Apply(start, supplement, true);
                    Assert.That(on.Validate(), Is.Empty, $"{id} + {supplement}");
                    Assert.That(RoadSupplements.Has(on, supplement), Is.True, $"{id} + {supplement}: {on}");
                    CrossSection off = RoadSupplements.Apply(on, supplement, false);
                    Assert.That(off.Validate(), Is.Empty, $"{id} - {supplement}");
                    Assert.That(RoadSupplements.Has(off, supplement), Is.False, $"{id} - {supplement}: {off}");
                }
            }
        }

        [Test]
        public void UtilitiesGoUnderTheRoadAtTheirUsualDepth()
        {
            CrossSection street = RoadPresets.Get(RoadPresets.LocalStreet);
            foreach (RoadSupplement s in RoadSupplements.Utilities)
            {
                street = RoadSupplements.Apply(street, s, true);
            }

            Assert.That(street.Validate(), Is.Empty);
            Assert.That(street.Modules.Count, Is.EqualTo(RoadSupplements.Utilities.Length));
            Assert.That(street.Modules.Count(m => m.Kind == UtilityKind.Power), Is.EqualTo(2), "low and medium voltage side by side");
            UndergroundModule sewer = street.Modules.First(m => m.Kind == UtilityKind.Sewage);
            Assert.That(sewer.Depth, Is.EqualTo(UndergroundModuleDefaults.Depth(UtilityKind.Sewage)));
            Assert.That(sewer.Rating, Is.EqualTo(300));
            Assert.That(street.Modules.First(m => m.Kind == UtilityKind.Storm).Rating, Is.EqualTo(400));

            CrossSection lvOnly = RoadSupplements.Apply(street, RoadSupplement.MediumVoltage, false);
            Assert.That(RoadSupplements.Has(lvOnly, RoadSupplement.LowVoltage), Is.True, "switching off medium voltage keeps low voltage");
            Assert.That(RoadSupplements.Has(lvOnly, RoadSupplement.MediumVoltage), Is.False);
        }

        [Test]
        public void BusLanesTakeTheKerbLaneOfAWideRoadOrAreAdded()
        {
            CrossSection wide = RoadSupplements.Apply(RoadPresets.Get(RoadPresets.WideStreet), RoadSupplement.BusLanes, true);
            Assert.That(wide.Count(LaneType.Bus, LaneDirection.Forward), Is.EqualTo(1));
            Assert.That(wide.Count(LaneType.Driving, LaneDirection.Forward), Is.EqualTo(1), "the kerb lane became a bus lane");
            Assert.That(wide.TotalWidth, Is.EqualTo(RoadPresets.Get(RoadPresets.WideStreet).TotalWidth).Within(0.3f));

            CrossSection local = RoadSupplements.Apply(RoadPresets.Get(RoadPresets.LocalStreet), RoadSupplement.BusLanes, true);
            Assert.That(local.Count(LaneType.Bus, LaneDirection.Forward), Is.EqualTo(1));
            Assert.That(local.Count(LaneType.Driving, LaneDirection.Forward), Is.EqualTo(1), "a bus lane was added beside the only lane");
            CrossSection back = RoadSupplements.Apply(local, RoadSupplement.BusLanes, false);
            Assert.That(back.ToString(), Is.EqualTo(RoadPresets.Get(RoadPresets.LocalStreet).ToString()));
        }

        [Test]
        public void PavementsCanBeWideOrNarrow()
        {
            CrossSection wide = RoadSupplements.Apply(RoadPresets.Get(RoadPresets.LocalStreet), RoadSupplement.WideSidewalks, true);
            Assert.That(wide.Lanes.Where(l => l.Type == LaneType.Sidewalk).All(l => l.Width == RoadSupplements.WideSidewalk));
            CrossSection narrow = RoadSupplements.Apply(wide, RoadSupplement.NarrowSidewalks, true);
            Assert.That(RoadSupplements.Has(narrow, RoadSupplement.WideSidewalks), Is.False);
            Assert.That(narrow.TotalWidth, Is.EqualTo(10f).Within(0.01f));
        }

        [Test]
        public void TramTrackRunsInTheMiddleWithItsWire()
        {
            CrossSection tram = RoadPresets.Get(RoadPresets.TramStreet);
            Assert.That(tram.Validate(), Is.Empty);
            Assert.That(tram.Count(LaneType.LightRail, LaneDirection.Forward), Is.EqualTo(1));
            Assert.That(tram.Count(LaneType.LightRail, LaneDirection.Backward), Is.EqualTo(1));
            Assert.That(tram.Overhead & OverheadWires.TramCatenary, Is.Not.EqualTo(OverheadWires.None));
            int backward = tram.Lanes.FindIndex(l => l.Type == LaneType.LightRail && l.Direction == LaneDirection.Backward);
            int forward = tram.Lanes.FindIndex(l => l.Type == LaneType.LightRail && l.Direction == LaneDirection.Forward);
            Assert.That(tram.LaneOffset(backward), Is.LessThan(0f));
            Assert.That(tram.LaneOffset(forward), Is.GreaterThan(0f));

            CrossSection avenue = RoadSupplements.Apply(RoadPresets.Get(RoadPresets.Avenue), RoadSupplement.TramTracks, true);
            int median = avenue.Lanes.FindIndex(l => l.Type == LaneType.Median);
            Assert.That(avenue.Lanes[median - 1].Type, Is.EqualTo(LaneType.LightRail), "track either side of the median");
            Assert.That(avenue.Lanes[median + 1].Type, Is.EqualTo(LaneType.LightRail));

            CrossSection gone = tram.WithTramTracks(false);
            Assert.That(gone.Has(LaneType.LightRail), Is.False);
            Assert.That(gone.Overhead, Is.EqualTo(OverheadWires.None));
        }

        [Test]
        public void WiresSurviveMirroringAndReversing()
        {
            CrossSection trolleybus = RoadPresets.Get(RoadPresets.TrolleybusAvenue, Core.Setup.TrafficSide.Left);
            Assert.That(trolleybus.Overhead, Is.EqualTo(OverheadWires.Trolleybus));
            Assert.That(trolleybus.Reversed().Overhead, Is.EqualTo(OverheadWires.Trolleybus));
            Assert.That(new CrossSection("x", "x", RoadClass.Footway, 3f, new[] { new LaneSpec(LaneType.Sidewalk, LaneDirection.Both, 3f) })
                .WithOverhead(OverheadWires.Trolleybus, true).Validate(), Is.Not.Empty, "no trolleybus wires without a road for buses");
        }

        [Test]
        public void TheRoadRangeCoversPedestrianToMotorway()
        {
            string[] range =
            {
                RoadPresets.PedestrianStreet, RoadPresets.NarrowStreet, RoadPresets.LocalStreet, RoadPresets.Collector,
                RoadPresets.WideStreet, RoadPresets.Avenue, RoadPresets.TrunkRoad, RoadPresets.Expressway, RoadPresets.Motorway,
                RoadPresets.GravelRoad, RoadPresets.DirtTrack, RoadPresets.TramStreet, RoadPresets.TrolleybusAvenue, RoadPresets.ServicedStreet,
            };
            foreach (string id in range)
            {
                CrossSection preset = RoadPresets.Get(id);
                Assert.That(preset, Is.Not.Null, id);
                Assert.That(preset.Validate(), Is.Empty, id);
            }

            Assert.That(RoadPresets.Get(RoadPresets.TrunkRoad).Class, Is.EqualTo(RoadClass.Trunk));
            Assert.That(RoadPresets.Get(RoadPresets.GravelRoad).Lanes.All(l => l.Surface == Surface.Gravel));
            Assert.That(RoadPresets.Get(RoadPresets.DirtTrack).Lanes.All(l => l.Surface == Surface.Dirt));
            Assert.That(RoadPresets.Get(RoadPresets.NarrowStreet).TotalWidth, Is.LessThan(RoadPresets.Get(RoadPresets.LocalStreet).TotalWidth));
            Assert.That(RoadSupplements.Of(RoadPresets.Get(RoadPresets.ServicedStreet)), Has.Member(RoadSupplement.WaterMain).And.Member(RoadSupplement.Sewer));
        }

        [Test]
        public void ConsoleNamesParse()
        {
            Assert.That(RoadSupplements.TryParse("tram", out RoadSupplement tram) && tram == RoadSupplement.TramTracks);
            Assert.That(RoadSupplements.TryParse("storm", out RoadSupplement storm) && storm == RoadSupplement.StormDrain);
            Assert.That(RoadSupplements.TryParse("nonsense", out _), Is.False);
            foreach (RoadSupplement s in RoadSupplements.All)
            {
                Assert.That(RoadSupplements.Icon(s), Is.Not.EqualTo("plus"), s.ToString());
            }
        }
    }
}
