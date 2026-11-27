using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Simulation;
using OpenSkylines.Simulation.Roads;
using OpenSkylines.Simulation.Traffic;
using OpenSkylines.Simulation.Underground;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using RoadControl = OpenSkylines.Core.Roads.Lanes.IntersectionControl;
using TrafficControl = OpenSkylines.Core.Traffic.IntersectionControl;

namespace OpenSkylines.Tests
{
    public class RoundaboutDesignTests
    {
        [Test]
        public void ArcsStayOnTheCircle()
        {
            float3 c = new float3(10, 0, -5);
            Bezier3 arc = RoundaboutDesign.Arc(c, 15f, 0.3f, 0.3f + math.PI * 0.5f);
            for (int i = 0; i <= 20; i++)
            {
                float r = math.sqrt(Bezier3.DistanceSqXZ(arc.Position(i / 20f), c));
                Assert.That(r, Is.EqualTo(15f).Within(0.01f));
            }

            Assert.That(arc.Length(), Is.EqualTo(15f * math.PI * 0.5f).Within(0.05f));
        }

        [Test]
        public void RingNodesSplitArcsToQuarterTurns()
        {
            foreach (bool anticlockwise in new[] { true, false })
            {
                List<float> angles = RoundaboutDesign.RingNodeAngles(new[] { 0.1f, 2.0f }, anticlockwise);
                float total = 0f;
                for (int i = 0; i < angles.Count; i++)
                {
                    float sweep = RoundaboutDesign.Sweep(angles[i], angles[(i + 1) % angles.Count], anticlockwise);
                    Assert.That(math.abs(sweep), Is.LessThanOrEqualTo(RoundaboutDesign.MaxArcRadians + 1e-3f));
                    Assert.That(math.sign(sweep), Is.EqualTo(anticlockwise ? 1f : -1f));
                    total += sweep;
                }

                Assert.That(math.abs(total), Is.EqualTo(2f * math.PI).Within(1e-3f), "the ring closes once");
            }

            Assert.That(RoundaboutDesign.RingNodeAngles(new float[0], true).Count, Is.EqualTo(4));
        }

        [Test]
        public void SizesHaveRealDimensions()
        {
            foreach (RoundaboutSize size in RoundaboutDesign.Sizes)
            {
                RoundaboutSpec spec = RoundaboutDesign.Spec(size);
                Assert.That(spec.IslandRadius, Is.GreaterThan(4f), $"{size} keeps an island");
                CrossSection ring = RoundaboutDesign.RingSection(size, TrafficSide.Right, RoadClass.Local);
                Assert.That(ring.Validate(), Is.Empty);
                Assert.That(ring.TotalWidth, Is.EqualTo(spec.OuterRadius - spec.IslandRadius).Within(0.01f));
                Assert.That(RoundaboutDesign.IsRing(ring));
                Assert.That(ring.Lanes.Count(l => l.Type == LaneType.Driving), Is.EqualTo(spec.RingLanes));
                Assert.That(ring.Lanes.Last().Type, Is.EqualTo(LaneType.Sidewalk), "the footway is outside, on the right of anticlockwise travel");
                Assert.That(RoundaboutDesign.RingSection(size, TrafficSide.Left, RoadClass.Local).Lanes.First().Type, Is.EqualTo(LaneType.Sidewalk));
            }

            Assert.That(RoundaboutDesign.Spec(RoundaboutSize.Compact).InscribedDiameter, Is.EqualTo(26f));
            Assert.That(RoundaboutDesign.Spec(RoundaboutSize.TwoLane).InscribedDiameter, Is.EqualTo(50f));
            Assert.That(RoundaboutDesign.IsRing(RoadPresets.Get(RoadPresets.LocalStreet)), Is.False);
        }

        [Test]
        public void TheRingCarriesTheUtilityLinesOfItsRoads()
        {
            var modules = new[]
            {
                UndergroundModule.Standard(UtilityKind.Water, 150),
                UndergroundModule.Standard(UtilityKind.Water, 200),
                UndergroundModule.Standard(UtilityKind.Power, 4),
            };
            CrossSection ring = RoundaboutDesign.RingSection(RoundaboutSize.SingleLane, TrafficSide.Right, RoadClass.Local, modules);
            Assert.That(ring.Modules.Count, Is.EqualTo(2));
            Assert.That(ring.Modules.Single(m => m.Kind == UtilityKind.Water).Rating, Is.EqualTo(200));
            Assert.That(ring.Validate(), Is.Empty);
        }
    }

    public class RoundaboutBuildTests
    {
        World m_World;
        GameSetup m_Setup;
        EntityManager Em => m_World.EntityManager;

        [SetUp]
        public void SetUp()
        {
            m_World = new World("Roundabout Test World");
            m_Setup = GameSetup.Current;
            GameSetup.Current = new GameSetup();
        }

        [TearDown]
        public void TearDown()
        {
            m_World.Dispose();
            GameSetup.Current = m_Setup;
            MapSession.Close();
        }

        int Count<T>()
        {
            using var query = Em.CreateEntityQuery(typeof(T));
            return query.CalculateEntityCount();
        }

        void Road(float3 a, float3 b) => Assert.That(RoadNetworkEditor.BuildRoad(Em, Bezier3.Line(a, b)), Is.GreaterThan(0));

        void Crossroads()
        {
            Road(new float3(-150, 0, 0), new float3(150, 0, 0));
            Road(new float3(0, 0, -150), new float3(0, 0, 150));
        }

        bool Build(float3 p, RoundaboutSize size, out RoundaboutPlan plan) =>
            RoadNetworkEditor.BuildRoundabout(Em, p, size, TerraformContext.ScenarioEditor, out plan, out _);

        List<(Entity entity, RoadSegment data, CrossSection section)> Segments()
        {
            using var query = Em.CreateEntityQuery(typeof(RoadSegment));
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            return entities.ToArray()
                .Select(e => (e, Em.GetComponentData<RoadSegment>(e), SegmentCrossSection.Read(Em, e)))
                .ToList();
        }

        [Test]
        public void AJunctionBecomesARing()
        {
            Crossroads();
            Assert.That(Count<RoadNode>(), Is.EqualTo(5));
            Assert.That(Build(new float3(3, 0, 2), RoundaboutSize.SingleLane, out RoundaboutPlan plan), Is.True);
            Assert.That(plan.Centre.x, Is.EqualTo(0f).Within(0.01f), "snapped to the junction");
            Assert.That(plan.ArmAngles.Count, Is.EqualTo(4));

            var segments = Segments();
            var ring = segments.Where(s => RoundaboutDesign.IsRing(s.section)).ToList();
            Assert.That(ring.Count, Is.EqualTo(4));
            Assert.That(segments.Count, Is.EqualTo(8));
            Assert.That(RoadNetworkEditor.FindNode(Em, float3.zero, 1f), Is.EqualTo(Entity.Null), "the old junction is gone");

            float rc = RoundaboutDesign.Spec(RoundaboutSize.SingleLane).CentreRadius;
            foreach (var (entity, data, _) in ring)
            {
                for (int i = 0; i <= 8; i++)
                {
                    Assert.That(math.sqrt(Bezier3.DistanceSqXZ(data.Curve.Position(i / 8f), float3.zero)), Is.EqualTo(rc).Within(0.05f));
                }

                // Anticlockwise (right-hand traffic): the end is further round than the start.
                float a0 = RoundaboutDesign.AngleOf(float3.zero, data.Curve.A);
                float a1 = RoundaboutDesign.AngleOf(float3.zero, data.Curve.D);
                Assert.That(RoundaboutDesign.Sweep(a0, a1, true), Is.LessThan(math.PI * 0.51f));
                Assert.That(Em.GetBuffer<NodeSegment>(data.Start).Length, Is.EqualTo(3), "each ring node joins one road");
            }

            // The four roads now end on the ring.
            foreach (var (_, data, section) in segments.Where(s => !RoundaboutDesign.IsRing(s.section)))
            {
                float3 inner = math.lengthsq(data.Curve.A.xz) < math.lengthsq(data.Curve.D.xz) ? data.Curve.A : data.Curve.D;
                Assert.That(math.length(inner.xz), Is.EqualTo(rc).Within(0.05f));
                Assert.That(data.Length, Is.EqualTo(150f - rc).Within(0.5f));
            }
        }

        [Test]
        public void ARoadThroughGetsTwoEntries()
        {
            Road(new float3(-200, 0, 0), new float3(200, 0, 0));
            Assert.That(Build(new float3(40, 0, 3), RoundaboutSize.Compact, out RoundaboutPlan plan), Is.True);
            Assert.That(plan.Road, Is.Not.EqualTo(Entity.Null));
            Assert.That(plan.Centre.z, Is.EqualTo(0f).Within(0.01f), "snapped onto the road");
            Assert.That(plan.ArmAngles.Count, Is.EqualTo(2));

            var segments = Segments();
            Assert.That(segments.Count(s => RoundaboutDesign.IsRing(s.section)), Is.EqualTo(4), "two half turns, each split in two");
            Assert.That(segments.Count(s => !RoundaboutDesign.IsRing(s.section)), Is.EqualTo(2));
        }

        [Test]
        public void ARoundaboutStandsAloneOnOpenGround()
        {
            Assert.That(Build(new float3(500, 0, 500), RoundaboutSize.TwoLane, out _), Is.True);
            Assert.That(Count<RoadSegment>(), Is.EqualTo(4));
            Assert.That(Count<RoadNode>(), Is.EqualTo(4));

            // A road drawn to it joins it at a ring node.
            float rc = RoundaboutDesign.Spec(RoundaboutSize.TwoLane).CentreRadius;
            Road(new float3(500 + rc, 0, 500), new float3(700, 0, 500));
            Entity node = RoadNetworkEditor.FindNode(Em, new float3(500 + rc, 0, 500), 1f);
            Assert.That(Em.GetBuffer<NodeSegment>(node).Length, Is.EqualTo(3));
        }

        [Test]
        public void ARoadPassingTooCloseIsRefusedAndNothingChanges()
        {
            RoundaboutSpec spec = RoundaboutDesign.Spec(RoundaboutSize.SingleLane);
            Road(new float3(-150, 0, spec.OuterRadius + 2f), new float3(150, 0, spec.OuterRadius + 2f));
            uint version = RoadNetworkEditor.GetVersion(Em);
            Assert.That(Build(new float3(0, 0, 0), RoundaboutSize.SingleLane, out RoundaboutPlan plan), Is.False);
            Assert.That(plan.Issue, Is.EqualTo(RoundaboutPlan.Problem.RoadTooClose));
            Assert.That(RoadNetworkEditor.GetVersion(Em), Is.EqualTo(version));
            Assert.That(Count<RoadSegment>(), Is.EqualTo(1));
        }

        [Test]
        public void AJunctionJustOutsideTheRingIsRefused()
        {
            Crossroads();
            RoundaboutSpec spec = RoundaboutDesign.Spec(RoundaboutSize.TwoLane);
            Road(new float3(spec.CentreRadius + 4f, 0, 0), new float3(spec.CentreRadius + 4f, 0, -100));
            Assert.That(Build(float3.zero, RoundaboutSize.TwoLane, out RoundaboutPlan plan), Is.False);
            Assert.That(plan.Issue, Is.EqualTo(RoundaboutPlan.Problem.JunctionTooClose));
        }

        /// <summary>Flat ground at 20 m with a 40 m hill at the origin.</summary>
        sealed class Hill : IHeightSource
        {
            public void FillTile(in MapDefinition map, TileKey key, float[] heights)
            {
                int step = 1 << key.Level;
                for (int j = 0; j < HeightTile.Size; j++)
                for (int i = 0; i < HeightTile.Size; i++)
                {
                    int gi = math.min(((key.X << HeightTile.Shift) + i) * step, map.SamplesX - 1);
                    int gj = math.min(((key.Z << HeightTile.Shift) + j) * step, map.SamplesZ - 1);
                    float2 p = map.Min + new float2(gi, gj) * map.CellSize;
                    heights[(j << HeightTile.Shift) + i] = 20f + 40f * math.exp(-math.lengthsq(p) / (120f * 120f));
                }
            }

            public void Dispose()
            {
            }
        }

        void TunnelThroughAHill()
        {
            MapSession.Open(new TerrainMap(MapDefinition.Create(2048f, 2048f, 8f), new Hill()), "Hill");
            Assert.That(RoadNetworkEditor.BuildRoad(Em, Bezier3.Line(new float3(-400, 0, 0), new float3(400, 0, 0)), null,
                RoadVerticalMode.ConstantSlopeTunnel, TerraformContext.ScenarioEditor, out _, out _), Is.EqualTo(3), "the tunnel and its two approaches");
        }

        [Test]
        public void ATunnelUnderTheRingIsNotCut()
        {
            TunnelThroughAHill();
            uint version = RoadNetworkEditor.GetVersion(Em);
            Assert.That(Build(float3.zero, RoundaboutSize.SingleLane, out RoundaboutPlan plan), Is.False);
            Assert.That(plan.Issue, Is.EqualTo(RoundaboutPlan.Problem.OnStructure));
            Assert.That(RoadNetworkEditor.GetVersion(Em), Is.EqualTo(version));
        }

        [Test]
        public void ARingOnATunnelsApproachKeepsHowTheTunnelWasBuilt()
        {
            TunnelThroughAHill();
            // The tunnel is a stretch of its own (#224); the approaches are open roads.
            var tunnelled = Segments().Where(s => Em.HasComponent<RoadTunnel>(s.entity)).ToList();
            Assert.That(tunnelled.Count, Is.EqualTo(1));
            RoadTunnel whole = Em.GetComponentData<RoadTunnel>(tunnelled[0].entity);
            Assert.That(whole.UpkeepPerYearCents, Is.GreaterThan(0));
            Assert.That(Build(new float3(-350, 0, 0), RoundaboutSize.SingleLane, out _), Is.True);
            var roads = Segments().Where(s => !RoundaboutDesign.IsRing(s.section)).ToList();
            Assert.That(roads.Count, Is.GreaterThanOrEqualTo(3), "the cut approach's pieces, the tunnel, the other approach");
            long upkeep = 0;
            float load = 0f;
            int tunnels = 0;
            foreach (var (entity, _, _) in roads)
            {
                if (!Em.HasComponent<RoadTunnel>(entity))
                {
                    continue;
                }

                tunnels++;
                Assert.That(Em.GetComponentData<RoadTunnel>(entity).Method, Is.EqualTo(whole.Method), "the tunnel keeps how it was built");
                Assert.That(Em.GetComponentData<RoadTunnel>(entity).Layout, Is.EqualTo(whole.Layout));
                upkeep += Em.GetComponentData<RoadTunnel>(entity).UpkeepPerYearCents;
                load += Em.GetComponentData<RoadTunnel>(entity).LoadKw;
            }

            Assert.That(tunnels, Is.EqualTo(1), "a ring on the approach leaves the tunnel stretch whole and adds none");

            Assert.That(upkeep, Is.EqualTo(whole.UpkeepPerYearCents), "the tunnel's upkeep is shared, not charged twice");
            Assert.That(load, Is.EqualTo(whole.LoadKw).Within(0.01f));
        }

        [Test]
        public void BuildingOneNeedsTheRoadBuildingPermission()
        {
            Assert.That(CommandPermissions.For(new BuildRoundaboutCommand(float3.zero, RoundaboutSize.Compact, TerraformContext.ScenarioEditor)),
                Is.EqualTo(Permissions.RoadsBuild));
        }

        [Test]
        public void TakingInAStateRoadNeedsTheState()
        {
            var command = new BuildRoundaboutCommand(float3.zero, RoundaboutSize.SingleLane, TerraformContext.ScenarioEditor);
            Assert.That(CommandPermissions.For(command, Em), Is.EqualTo(Permissions.RoadsBuild));
            RoadNetworkEditor.BuildRoad(Em, Bezier3.Line(new float3(-150, 0, 0), new float3(150, 0, 0)),
                RoadPresets.Get(RoadPresets.Motorway), TerraformContext.ScenarioEditor, out _);
            Assert.That(CommandPermissions.For(command, Em), Is.EqualTo(Permissions.StateRoads));
        }

        [Test]
        public void TheJunctionPanelTurnsAJunctionIntoARoundabout()
        {
            Crossroads();
            var command = new SetJunctionRoundaboutCommand(new float3(3, 0, 2), RoundaboutSize.SingleLane, TerraformContext.ScenarioEditor);
            command.Apply(Em, 0);
            Assert.That(command.Built, Is.True, command.Reason);
            Assert.That(command.Reason, Is.Null);
            Assert.That(command.Plan.Centre.x, Is.EqualTo(0f).Within(0.01f), "centred on the junction");
            Assert.That(Segments().Count(s => RoundaboutDesign.IsRing(s.section)), Is.EqualTo(4));
            Assert.That(RoadNetworkEditor.FindNode(Em, float3.zero, 1f), Is.EqualTo(Entity.Null), "the old junction is gone");

            // A node of the ring is already a roundabout.
            float rc = RoundaboutDesign.Spec(RoundaboutSize.SingleLane).CentreRadius;
            var again = new SetJunctionRoundaboutCommand(new float3(rc, 0, 0), RoundaboutSize.SingleLane, TerraformContext.ScenarioEditor);
            again.Apply(Em, 0);
            Assert.That(again.Built, Is.False);
            Assert.That(again.Reason, Is.EqualTo("This junction is already on a roundabout."));
        }

        [Test]
        public void TheJunctionPanelRefusesWhereNoRoundaboutFits()
        {
            var nothing = new SetJunctionRoundaboutCommand(new float3(500, 0, 500), RoundaboutSize.Compact, TerraformContext.ScenarioEditor);
            nothing.Apply(Em, 0);
            Assert.That(nothing.Reason, Is.EqualTo("There is no junction there."));
            Assert.That(Count<RoadSegment>(), Is.EqualTo(0), "the panel never builds a ring on open ground");

            // A bend is not a junction.
            Road(new float3(-150, 0, 300), new float3(0, 0, 300));
            Road(new float3(0, 0, 300), new float3(0, 0, 450));
            var bend = new SetJunctionRoundaboutCommand(new float3(0, 0, 300), RoundaboutSize.Compact, TerraformContext.ScenarioEditor);
            bend.Apply(Em, 0);
            Assert.That(bend.Reason, Is.EqualTo("A roundabout needs a junction of three or more roads."));

            // The roundabout tool's own check: a junction just outside the ring.
            Crossroads();
            RoundaboutSpec spec = RoundaboutDesign.Spec(RoundaboutSize.TwoLane);
            Road(new float3(spec.CentreRadius + 4f, 0, 0), new float3(spec.CentreRadius + 4f, 0, -100));
            uint version = RoadNetworkEditor.GetVersion(Em);
            var tooClose = new SetJunctionRoundaboutCommand(float3.zero, RoundaboutSize.TwoLane, TerraformContext.ScenarioEditor);
            tooClose.Apply(Em, 0);
            Assert.That(tooClose.Built, Is.False);
            Assert.That(tooClose.Plan.Issue, Is.EqualTo(RoundaboutPlan.Problem.JunctionTooClose));
            Assert.That(tooClose.Reason, Is.EqualTo(JunctionArms.RoundaboutProblem(RoundaboutPlan.Problem.JunctionTooClose)));
            Assert.That(RoadNetworkEditor.GetVersion(Em), Is.EqualTo(version), "nothing changed");
        }

        [Test]
        public void TheJunctionPanelsRoundaboutNeedsTheJunctionsPermission()
        {
            Crossroads();
            var local = new SetJunctionRoundaboutCommand(float3.zero, RoundaboutSize.SingleLane, TerraformContext.ScenarioEditor);
            Assert.That(CommandPermissions.For(local, Em), Is.EqualTo(Permissions.RoadsTraffic));

            // A trunk road ending at a junction: the state's.
            RoadNetworkEditor.BuildRoad(Em, Bezier3.Line(new float3(500, 0, 0), new float3(700, 0, 0)),
                RoadPresets.Get(RoadPresets.TrunkRoad), TerraformContext.ScenarioEditor, out _);
            var state = new SetJunctionRoundaboutCommand(new float3(700, 0, 0), RoundaboutSize.SingleLane, TerraformContext.ScenarioEditor);
            Assert.That(CommandPermissions.For(state, Em), Is.EqualTo(Permissions.StateRoads));
        }

        [Test]
        public void TheRingIsChargedLikeRoad()
        {
            Crossroads();
            double before = GameSession.RoadSpent, ground = GameSession.TerraformSpent;
            try
            {
                var command = new BuildRoundaboutCommand(float3.zero, RoundaboutSize.SingleLane, TerraformContext.Game);
                command.Apply(Em, 0);
                Assert.That(command.Built, Is.True, command.Reason);
                Assert.That(command.CostCents, Is.GreaterThan(0));
                Assert.That(GameSession.RoadSpent - before, Is.EqualTo(command.CostCents / 100.0).Within(0.01));
            }
            finally
            {
                GameSession.RoadSpent = before;
                GameSession.TerraformSpent = ground;
            }
        }

        [Test]
        public void CutRoadsKeepTheirAge()
        {
            Entity clock = Em.CreateEntity(typeof(SimClock));
            SimClock time = Em.GetComponentData<SimClock>(clock);
            time.CalendarMs = 1000;
            Em.SetComponentData(clock, time);
            Crossroads();
            time.CalendarMs = 9_000_000;
            Em.SetComponentData(clock, time);
            Assert.That(Build(float3.zero, RoundaboutSize.SingleLane, out _), Is.True);
            foreach (var (entity, _, section) in Segments())
            {
                Assert.That(Em.GetComponentData<RoadBuilt>(entity).CalendarMs,
                    Is.EqualTo(RoundaboutDesign.IsRing(section) ? 9_000_000L : 1000L));
            }
        }

        [Test]
        public void TramTrackIsRefused()
        {
            CrossSection section = RoadPresets.Get(RoadPresets.LocalStreet);
            section.Lanes.Add(new LaneSpec(LaneType.LightRail, LaneDirection.Forward));
            Assert.That(RoadNetworkEditor.BuildRoad(Em, Bezier3.Line(new float3(-150, 0, 0), new float3(150, 0, 0)), section,
                TerraformContext.ScenarioEditor, out _), Is.EqualTo(1));
            Assert.That(Build(float3.zero, RoundaboutSize.SingleLane, out RoundaboutPlan plan), Is.False);
            Assert.That(plan.Issue, Is.EqualTo(RoundaboutPlan.Problem.TramTrack));
        }

        [Test]
        public void TrolleybusWiresGoRoundTheRing()
        {
            CrossSection section = RoadPresets.Get(RoadPresets.LocalStreet);
            section.Overhead = OverheadWires.Trolleybus;
            Assert.That(RoadNetworkEditor.BuildRoad(Em, Bezier3.Line(new float3(-150, 0, 0), new float3(150, 0, 0)), section,
                TerraformContext.ScenarioEditor, out _), Is.EqualTo(1));
            Assert.That(Build(float3.zero, RoundaboutSize.SingleLane, out _), Is.True);
            foreach (var (_, _, ring) in Segments().Where(s => RoundaboutDesign.IsRing(s.section)))
            {
                Assert.That(ring.Overhead, Is.EqualTo(OverheadWires.Trolleybus));
            }
        }

        [Test]
        public void LeftHandTrafficGoesRoundClockwise()
        {
            var setup = new GameSetup();
            setup.TrafficSides.Road = TrafficSide.Left;
            GameSetup.Current = setup;
            Crossroads();
            Assert.That(Build(float3.zero, RoundaboutSize.SingleLane, out _), Is.True);
            foreach (var (_, data, section) in Segments().Where(s => RoundaboutDesign.IsRing(s.section)))
            {
                float a0 = RoundaboutDesign.AngleOf(float3.zero, data.Curve.A);
                float a1 = RoundaboutDesign.AngleOf(float3.zero, data.Curve.D);
                Assert.That(RoundaboutDesign.Sweep(a0, a1, false), Is.GreaterThan(-math.PI * 0.51f));
                Assert.That(section.Lanes.First().Type, Is.EqualTo(LaneType.Sidewalk), "footway on the outside, the driver's left");
            }
        }

        [Test]
        public void EntriesGiveWayToTheRing()
        {
            Crossroads();
            Assert.That(Build(float3.zero, RoundaboutSize.SingleLane, out _), Is.True);
            LaneNetwork lanes = LaneNetworkBuilder.Build(LaneNetworkSystem.ReadInput(Em, out _, out _));

            int ringJunctions = 0;
            foreach (NetJunction j in lanes.Junctions)
            {
                if (j.Control != RoadControl.Roundabout)
                {
                    continue;
                }

                ringJunctions++;
                for (int a = j.ArmStart; a < j.ArmStart + j.ArmCount; a++)
                {
                    NetArm arm = lanes.Arms[a];
                    bool ring = lanes.Lanes.Any(l => l.Segment == arm.Segment && l.Type == LaneType.Driving && l.SpeedLimit < 9f);
                    Assert.That(arm.Rule, Is.EqualTo(ring ? ApproachRule.Major : ApproachRule.Yield));
                }
            }

            Assert.That(ringJunctions, Is.EqualTo(4));

            TrafficNetwork traffic = TrafficNetworkAdapter.Build(lanes).Network;
            var nodes = traffic.Intersections.Where(i => i.Control == TrafficControl.Roundabout).ToList();
            Assert.That(nodes.Count, Is.EqualTo(4));
            foreach (Intersection node in nodes)
            {
                Assert.That(node.YieldLanes.Count, Is.EqualTo(1), "the one lane coming in from the road");

                // No turn from the ring onto the ring back the way it came: it is one-way.
                foreach (int lane in traffic.IncomingLanes(node.Id))
                {
                    Assert.That(traffic.Lanes[lane].Kind, Is.Not.EqualTo(LaneKind.Sidewalk));
                }
            }

            // The old rule: the same nodes, with the ring's lane giving way instead, whatever the junction rule.
            foreach (PriorityRule junctionRule in new[] { PriorityRule.YieldToRight, PriorityRule.YieldToLeft, PriorityRule.FirstCome })
            {
                TrafficNetwork old = TrafficNetworkAdapter.Build(lanes, junctionRule, roundaboutEntriesGiveWay: false).Network;
                var reversed = old.Intersections.Where(i => i.Control == TrafficControl.Roundabout).ToList();
                Assert.That(reversed.Count, Is.EqualTo(4));
                foreach (Intersection node in reversed)
                {
                    Assert.That(node.RingGivesWay);
                    Assert.That(node.YieldLanes.Count, Is.EqualTo(1));
                    Assert.That(old.Lanes[node.YieldLanes.First()].SpeedLimit, Is.LessThan(9f), "the ring's lane, at 30 km/h");
                }
            }
        }

        [Test]
        public void TrafficFlowsRoundTheRingAndEntriesWait()
        {
            Crossroads();
            Assert.That(Build(float3.zero, RoundaboutSize.SingleLane, out _), Is.True);
            LaneNetwork lanes = LaneNetworkBuilder.Build(LaneNetworkSystem.ReadInput(Em, out _, out _));
            TrafficNetwork network = TrafficNetworkAdapter.Build(lanes).Network;
            var sim = new TrafficSim(network);

            // Every road end to every other road end, in both directions: left turns go three quarters round.
            var ends = new List<int>();
            foreach (Lane lane in network.Lanes)
            {
                if (lane.Kind == LaneKind.Driving && math.length(lane.Path.Start.xz) > 100f)
                {
                    ends.Add(lane.Id);
                }
            }

            var exits = new List<int>();
            foreach (Lane lane in network.Lanes)
            {
                if (lane.Kind == LaneKind.Driving && math.length(lane.Path.End.xz) > 100f)
                {
                    exits.Add(lane.Id);
                }
            }

            Assert.That(ends.Count, Is.EqualTo(4));
            Assert.That(exits.Count, Is.EqualTo(4));
            int trips = 0;
            for (int round = 0; round < 6; round++)
            {
                foreach (int from in ends)
                {
                    foreach (int to in exits)
                    {
                        if (network.Lanes[from].From == network.Lanes[to].To)
                        {
                            continue; // same road
                        }

                        sim.AddTrip(TravelMode.Car, from, 10f, to, network.Lanes[to].Length - 10f,
                            (ulong)((round * 12 + trips % 12) * SimConstants.TicksPerSecond / 2));
                        trips++;
                    }
                }
            }

            bool sawGiveWay = false;
            ulong tick = 0;
            for (int i = 0; i < 30 * 60 * SimConstants.TicksPerSecond && (sim.ActiveCount > 0 || sim.PendingCount > 0); i++)
            {
                sim.Step(++tick);
                foreach (int id in sim.Active)
                {
                    TrafficAgent agent = sim.Agents[id];
                    if (agent.Waiting == WaitReason.GiveWay && agent.RequestedTurn >= 0 &&
                        network.Intersections[network.Turns[agent.RequestedTurn].Intersection].Control == TrafficControl.Roundabout)
                    {
                        sawGiveWay = true;
                    }
                }

                foreach (Turn turn in network.Turns)
                {
                    if (sim.UsersOf(turn.Id) == 0)
                    {
                        continue;
                    }

                    foreach (int other in turn.Conflicts)
                    {
                        Assert.That(sim.UsersOf(other), Is.EqualTo(0), $"conflicting turns {turn.Id} and {other} at tick {tick}");
                    }
                }
            }

            TrafficStats stats = sim.Stats;
            Assert.That(stats.NoRoute, Is.EqualTo(0), "every entry reaches every exit round the ring");
            Assert.That(stats.Arrived, Is.EqualTo(trips));
            Assert.That(stats.GridlockRemovals + stats.StuckRemovals, Is.EqualTo(0));
            Assert.That(sawGiveWay, "entering cars gave way to the ring");
        }
    }

    /// <summary>Spiral markings, turbo lanes and signalised rings, on a ring drawn straight into the lane builder.</summary>
    public class RoundaboutDesignLaneTests
    {
        static readonly float3[] Ends = { new float3(160, 0, 0), new float3(0, 0, 160), new float3(-160, 0, 0), new float3(0, 0, -160) };

        /// <summary>A ring of the given design with four roads joining it; ring segments are the even ones.</summary>
        static LaneNetwork Ring(RoundaboutSize size, string armPreset)
        {
            var input = new NetworkInput();
            CrossSection ring = RoundaboutDesign.RingSection(size, TrafficSide.Right, RoadClass.Arterial);
            float radius = RoundaboutDesign.Spec(size).CentreRadius;
            for (int i = 0; i < Ends.Length; i++)
            {
                input.Nodes.Add(new NetworkInput.Node { Position = math.normalize(Ends[i]) * radius });
            }

            for (int i = 0; i < Ends.Length; i++)
            {
                input.Segments.Add(new NetworkInput.Segment
                {
                    Key = (ulong)(100 + i),
                    Start = i,
                    End = (i + 1) % Ends.Length,
                    Curve = RoundaboutDesign.Arc(float3.zero, radius, i * math.PI * 0.5f, (i + 1) * math.PI * 0.5f),
                    Section = ring,
                });
                input.Nodes.Add(new NetworkInput.Node { Position = Ends[i] });
                input.Segments.Add(new NetworkInput.Segment
                {
                    Key = (ulong)(i + 1),
                    Start = input.Nodes.Count - 1,
                    End = i,
                    Curve = Bezier3.Line(Ends[i], input.Nodes[i].Position),
                    Section = RoadPresets.Get(armPreset),
                });
            }

            input.ShapeJunctions();
            return LaneNetworkBuilder.Build(input);
        }

        static bool OnRing(LaneNetwork n, int lane) => n.Lanes[lane].Segment % 2 == 0;

        static float Radius(LaneNetwork n, int lane) => math.length(n.Lanes[lane].Curve.Position(0.5f).xz);

        /// <summary>The ring's driving lanes arriving at the node, the one by the island first.</summary>
        static List<int> RingInto(LaneNetwork n, int node) => Enumerable.Range(0, n.Lanes.Length)
            .Where(l => OnRing(n, l) && n.Lanes[l].Type == LaneType.Driving && n.Lanes[l].ToJunction == node)
            .OrderBy(l => Radius(n, l)).ToList();

        static List<int> To(LaneNetwork n, int lane, bool ring) =>
            n.TurnsFrom(lane).Select(t => n.Turns[t].To).Where(l => n.Lanes[l].Type == LaneType.Driving && OnRing(n, l) == ring).ToList();

        [Test]
        public void TwoLaneRingsAreSpiralledAndTurbosKerbed()
        {
            Assert.That(RoundaboutDesign.Discipline(RoundaboutDesign.RingSection(RoundaboutSize.SingleLane, TrafficSide.Right, RoadClass.Local)),
                Is.EqualTo(RingLaneDiscipline.Free));
            Assert.That(RoundaboutDesign.Discipline(RoundaboutDesign.RingSection(RoundaboutSize.TwoLane, TrafficSide.Left, RoadClass.Local)),
                Is.EqualTo(RingLaneDiscipline.Spiral));
            CrossSection turbo = RoundaboutDesign.RingSection(RoundaboutSize.Turbo, TrafficSide.Right, RoadClass.Local);
            Assert.That(RoundaboutDesign.Discipline(turbo), Is.EqualTo(RingLaneDiscipline.Turbo));
            Assert.That(turbo.Lanes.Select(l => l.Type).ToArray(), Is.EqualTo(new[]
            {
                LaneType.Buffer, LaneType.Driving, LaneType.Buffer, LaneType.Driving, LaneType.Sidewalk,
            }), "apron, inner lane, divider, outer lane, footway");
            Assert.That(RoundaboutDesign.IsSignalised(RoundaboutDesign.RingSection(RoundaboutSize.Signalised, TrafficSide.Right, RoadClass.Local)));
            Assert.That(RoundaboutDesign.IsSignalised(turbo), Is.False);
            Assert.That(RoundaboutDesign.TryParse("turbo", out RoundaboutSize parsed) && parsed == RoundaboutSize.Turbo);
            Assert.That(RoundaboutDesign.TryParse("signals", out parsed) && parsed == RoundaboutSize.Signalised);
        }

        [TestCase(RoundaboutSize.TwoLane)]
        [TestCase(RoundaboutSize.Turbo)]
        public void TheOuterLaneLeavesAndTheInnerLaneSpiralsOut(RoundaboutSize size)
        {
            LaneNetwork n = Ring(size, RoadPresets.WideStreet);
            for (int node = 0; node < 4; node++)
            {
                Assert.That(n.Junctions.Single(j => j.Node == node).Control, Is.EqualTo(RoadControl.Roundabout));
                List<int> into = RingInto(n, node);
                Assert.That(into.Count, Is.EqualTo(2));
                int inner = into[0], outer = into[1];

                Assert.That(To(n, outer, ring: true), Is.Empty, "the outer lane must take the exit");
                Assert.That(To(n, outer, ring: false), Is.Not.Empty);

                List<int> onwards = To(n, inner, ring: true);
                Assert.That(onwards.Count, Is.EqualTo(2), "the inner lane keeps its place or spirals out");
                // The street has two lanes out: the inner lane leaves by the one nearer the middle, so both are fed.
                Assert.That(To(n, inner, ring: false).Count, Is.EqualTo(1));
                Assert.That(To(n, outer, ring: false).Count, Is.EqualTo(1));
                Assert.That(To(n, inner, ring: false), Is.Not.EquivalentTo(To(n, outer, ring: false)));
            }
        }

        [Test]
        public void ASingleLaneRingIsUnchanged()
        {
            LaneNetwork n = Ring(RoundaboutSize.SingleLane, RoadPresets.LocalStreet);
            for (int node = 0; node < 4; node++)
            {
                int lane = RingInto(n, node).Single();
                Assert.That(To(n, lane, ring: true), Is.Not.Empty);
                Assert.That(To(n, lane, ring: false), Is.Not.Empty);
            }
        }

        [Test]
        public void ASignalisedRingHasLightsAtEveryEntry()
        {
            LaneNetwork n = Ring(RoundaboutSize.Signalised, RoadPresets.WideStreet);
            for (int node = 0; node < 4; node++)
            {
                NetJunction j = n.Junctions.Single(x => x.Node == node);
                Assert.That(j.Control, Is.EqualTo(RoadControl.Signal));
                Assert.That(j.StageCount, Is.GreaterThan(1), "the ring and the entry take turns");
            }
        }

        [TestCase(RoundaboutSize.TwoLane)]
        [TestCase(RoundaboutSize.Turbo)]
        [TestCase(RoundaboutSize.Signalised)]
        public void TrafficGetsEverywhere(RoundaboutSize size)
        {
            TrafficNetwork network = TrafficNetworkAdapter.Build(Ring(size, RoadPresets.WideStreet)).Network;
            var sim = new TrafficSim(network);
            List<Lane> starts = network.Lanes.Where(l => l.Kind == LaneKind.Driving && math.length(l.Path.Start.xz) > 150f).ToList();
            List<Lane> exits = network.Lanes.Where(l => l.Kind == LaneKind.Driving && math.length(l.Path.End.xz) > 150f).ToList();
            Assert.That(starts, Is.Not.Empty);
            int trips = 0;
            for (int round = 0; round < 1; round++)
            {
                foreach (Lane from in starts)
                {
                    foreach (Lane to in exits)
                    {
                        if (math.distance(from.Path.Start, to.Path.End) > 20f)
                        {
                            sim.AddTrip(TravelMode.Car, from.Id, 10f, to.Id, to.Length - 10f, (ulong)((trips + 1) * SimConstants.TicksPerSecond));
                            trips++;
                        }
                    }
                }
            }

            for (ulong tick = 1; tick < (ulong)(40 * 60 * SimConstants.TicksPerSecond) && (sim.ActiveCount > 0 || sim.PendingCount > 0); tick++)
            {
                sim.Step(tick);
            }

            Assert.That(sim.Stats.NoRoute, Is.EqualTo(0), "every entry reaches every exit round the ring");
            Assert.That(sim.Stats.Arrived, Is.EqualTo(trips));
            Assert.That(sim.Stats.GridlockRemovals + sim.Stats.StuckRemovals, Is.EqualTo(0));
        }
    }
}
