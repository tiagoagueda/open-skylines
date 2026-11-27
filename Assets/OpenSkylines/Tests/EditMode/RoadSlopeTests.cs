using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Bridges;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.Roads;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>Constant-slope roads: graded through layer 1, or on viaducts, within the grade limit.</summary>
    public class RoadSlopeTests
    {
        /// <summary>Ground at <c>baseHeight</c> with a bump of <c>bump</c> metres (negative: a valley) centred on the origin.</summary>
        sealed class Bump : IHeightSource
        {
            readonly float m_Base, m_Bump;

            public Bump(float baseHeight, float bump)
            {
                m_Base = baseHeight;
                m_Bump = bump;
            }

            public void FillTile(in MapDefinition map, TileKey key, float[] heights)
            {
                int step = 1 << key.Level;
                for (int j = 0; j < HeightTile.Size; j++)
                for (int i = 0; i < HeightTile.Size; i++)
                {
                    int gi = math.min(((key.X << HeightTile.Shift) + i) * step, map.SamplesX - 1);
                    int gj = math.min(((key.Z << HeightTile.Shift) + j) * step, map.SamplesZ - 1);
                    float2 p = map.Min + new float2(gi, gj) * map.CellSize;
                    heights[(j << HeightTile.Shift) + i] = m_Base + m_Bump * math.exp(-math.lengthsq(p) / (120f * 120f));
                }
            }

            public void Dispose()
            {
            }
        }

        World m_World;

        EntityManager Em => m_World.EntityManager;
        static TerrainMap Map => MapSession.Current;

        [SetUp]
        public void SetUp() => m_World = new World("Road Slope Test World");

        [TearDown]
        public void TearDown()
        {
            MapSession.Close();
            RoadEngineering.Reset();
            m_World.Dispose();
        }

        static void Open(float baseHeight, float bump) =>
            MapSession.Open(new TerrainMap(MapDefinition.Create(2048f, 2048f, 8f), new Bump(baseHeight, bump)), "Bump");

        static readonly Bezier3 AcrossTheMiddle = Bezier3.Line(new float3(-400, 0, 0), new float3(400, 0, 0));

        /// <summary>
        /// What earthworks cost now that cuttings are priced by the ground they go through (issue #233):
        /// terraforming's rate for the volume, with the cut repriced at <paramref name="digCostBp"/>, the
        /// dig cost of the ground along the profile (<see cref="RoadGrading.CuttingDigCostBp"/>), which
        /// must be read before grading, as the game does: afterwards the cuttings are gone and only
        /// shallow topsoil is left to read. The volume, cut and fill come from the detail samples (issue #129).
        /// </summary>
        static double GeologyPriced(TerraformResult r, int digCostBp) =>
            OpenSkylines.Core.Geology.Trenches.EarthworksCost(r.Volume * Terraformer.GameCostPerCubicMetre, r.Cut, r.Fill, digCostBp);

        int Build(in Bezier3 curve, RoadVerticalMode mode, out TerraformResult grading, out RoadGrading.StructureResult structures) =>
            RoadNetworkEditor.BuildRoad(Em, curve, null, mode, TerraformContext.Game, out grading, out structures);

        List<RoadSegment> Segments()
        {
            using EntityQuery q = Em.CreateEntityQuery(typeof(RoadSegment));
            using NativeArray<RoadSegment> all = q.ToComponentDataArray<RoadSegment>(Allocator.Temp);
            return new List<RoadSegment>(all.ToArray());
        }

        [Test]
        public void AConstantSlopeCutsStraightThroughAHill()
        {
            Open(20f, 40f);
            // The profile it is graded to, one piece, read before the hill is cut.
            RoadPlan plan = RoadNetworkEditor.Plan(Em, AcrossTheMiddle, null, RoadVerticalMode.ConstantSlopeGraded, TerraformContext.Game);
            Assert.That(plan.PieceStarts.Count, Is.EqualTo(1));
            int dig = RoadGrading.CuttingDigCostBp(Map, plan.Profile.ToArray(), null, 0f);
            int created = Build(AcrossTheMiddle, RoadVerticalMode.ConstantSlopeGraded, out TerraformResult grading, out var structures);

            Assert.That(created, Is.EqualTo(1));
            Assert.That(structures.Length, Is.Zero, "no viaducts when the terrain adapts");
            Assert.That(grading.Applied, Is.True);
            Assert.That(grading.Cut + grading.Fill, Is.EqualTo(grading.Volume).Within(1e-6));
            Assert.That(grading.Cost, Is.EqualTo(GeologyPriced(grading, dig)).Within(0.5).Percent);

            // Both ends are at 20 m, so the road stays at 20 m and the hilltop is cut down to it.
            Assert.That(Map.HeightAt(float2.zero), Is.EqualTo(20f).Within(0.5f));
            Assert.That(Map.BaseHeightAt(float2.zero), Is.EqualTo(60f).Within(0.01f), "layer 0 is untouched");

            RoadSegment road = Segments()[0];
            Assert.That(road.Vertical, Is.EqualTo(RoadVerticalMode.ConstantSlopeGraded));
            Assert.That(road.Curve.Position(0.5f).y, Is.EqualTo(20f).Within(0.1f));
        }

        [Test]
        public void FollowingTheTerrainClimbsTheSameHill()
        {
            Open(20f, 40f);
            Build(AcrossTheMiddle, RoadVerticalMode.FollowTerrain, out _, out _);

            // The profile follows the hill (within the grade limit), so the top is only trimmed.
            Assert.That(Map.HeightAt(float2.zero), Is.GreaterThan(35f));
            Assert.That(Segments()[0].Vertical, Is.EqualTo(RoadVerticalMode.FollowTerrain));
        }

        [Test]
        public void AConstantSlopeFillsAValley()
        {
            Open(60f, -40f);
            Build(AcrossTheMiddle, RoadVerticalMode.ConstantSlopeGraded, out TerraformResult grading, out _);

            Assert.That(Map.HeightAt(float2.zero), Is.EqualTo(60f).Within(0.5f), "an embankment across the valley");
            Assert.That(grading.Volume, Is.GreaterThan(10_000.0));
        }

        [Test]
        public void AnElevatedRoadCrossesAValleyOnAViaduct()
        {
            Open(60f, -40f);
            int created = Build(AcrossTheMiddle, RoadVerticalMode.ConstantSlopeElevated, out TerraformResult grading, out var structures);

            Assert.That(created, Is.EqualTo(1));
            Assert.That(structures.Length, Is.GreaterThan(100.0), "the deep middle of the valley is bridged");
            Assert.That(structures.Length, Is.LessThan(800.0), "the shallow ends are embankments");
            Assert.That(structures.Cost, Is.GreaterThan(structures.Length * 10.0 * RoadEngineering.ViaductCostPerSquareMetre));

            // The valley floor under the viaduct is as it was.
            Assert.That(Map.HeightAt(float2.zero), Is.EqualTo(Map.BaseHeightAt(float2.zero)).Within(0.01f));
            RoadSegment road = Segments()[0];
            Assert.That(road.Vertical, Is.EqualTo(RoadVerticalMode.ConstantSlopeElevated));
            Assert.That(road.OnStructureAt(0.5f, Map.HeightAt(float2.zero)), Is.True);
            Assert.That(road.OnStructureAt(0.01f, Map.HeightAt(road.Curve.Position(0.01f).xz)), Is.False);

            // Cheaper than an embankment there, and earthworks are only the approaches.
            RoadPlan graded = RoadNetworkEditor.Plan(Em, Bezier3.Line(new float3(-400, 0, 50), new float3(400, 0, 50)), null,
                RoadVerticalMode.ConstantSlopeGraded, TerraformContext.Game);
            Assert.That(grading.Volume, Is.LessThan(graded.Earthworks.Volume));
        }

        [Test]
        public void AViaductIsFreeInTheScenarioEditor()
        {
            Open(60f, -40f);
            RoadNetworkEditor.BuildRoad(Em, AcrossTheMiddle, null, RoadVerticalMode.ConstantSlopeElevated, TerraformContext.ScenarioEditor,
                out TerraformResult grading, out var structures);
            Assert.That(structures.Length, Is.GreaterThan(0.0));
            Assert.That(structures.Cost, Is.Zero);
            Assert.That(grading.Cost, Is.Zero);
        }

        [Test]
        public void ARailwayCurveTighterThanItsKindAllowsIsRefused()
        {
            Open(20f, 0f);
            var rules = Core.Rail.RailRules.Current;
            CrossSection commuter = RoadPresets.Get(Core.Rail.RailPresets.DefaultId(Core.Rail.RailKind.Commuter, 2, Core.Rail.Electrification.Overhead, rules));

            // A quarter turn in 120 m: about 80 m radius, under a commuter line's 190 m.
            Bezier3 tight = Bezier3.FromQuadratic(new float3(0, 0, 0), new float3(80, 0, 0), new float3(80, 0, 80));
            RoadPlan plan = RoadNetworkEditor.Plan(Em, tight, commuter, RoadVerticalMode.FollowTerrain, TerraformContext.Game);
            Assert.That(plan.Issue, Is.EqualTo(RoadPlan.Problem.TooTightCurve));
            Assert.That(plan.Radius, Is.LessThan(plan.LeastRadius));
            Assert.That(plan.LeastRadius, Is.EqualTo(rules.Kind(Core.Rail.RailKind.Commuter).AbsoluteMinRadius).Within(0.01f));

            // The same turn over 600 m is fine, and so is a street as tight as the first.
            Bezier3 gentle = Bezier3.FromQuadratic(new float3(0, 0, 0), new float3(400, 0, 0), new float3(400, 0, 400));
            Assert.That(RoadNetworkEditor.Plan(Em, gentle, commuter, RoadVerticalMode.FollowTerrain, TerraformContext.Game).Issue,
                Is.Not.EqualTo(RoadPlan.Problem.TooTightCurve));
            Assert.That(RoadNetworkEditor.Plan(Em, tight, null, RoadVerticalMode.FollowTerrain, TerraformContext.Game).Issue,
                Is.Not.EqualTo(RoadPlan.Problem.TooTightCurve));
        }

        [Test]
        public void AMotorwayCurveTighterThanItsDesignSpeedAllowsIsRefusedAStreetCornerIsNot()
        {
            Open(20f, 0f);
            CrossSection motorway = RoadPresets.Get(RoadPresets.Motorway);

            // A quarter turn in 120 m (about 80 m radius) is far under a motorway's ~700 m.
            Bezier3 tight = Bezier3.FromQuadratic(new float3(0, 0, 0), new float3(80, 0, 0), new float3(80, 0, 80));
            RoadPlan plan = RoadNetworkEditor.Plan(Em, tight, motorway, RoadVerticalMode.FollowTerrain, TerraformContext.ScenarioEditor);
            Assert.That(plan.Issue, Is.EqualTo(RoadPlan.Problem.TooTightCurve));
            Assert.That(plan.Railway, Is.False);
            Assert.That(plan.LeastRadius, Is.EqualTo(RoadCurves.MinRadius(RoadClass.Motorway)));

            // A straight motorway is fine.
            Assert.That(RoadNetworkEditor.Plan(Em, Bezier3.Line(new float3(0, 0, 0), new float3(200, 0, 0)), motorway,
                RoadVerticalMode.FollowTerrain, TerraformContext.ScenarioEditor).Issue, Is.Not.EqualTo(RoadPlan.Problem.TooTightCurve));

            // A local street takes a 15 m corner, with traffic advised slower than its design speed.
            Bezier3 corner = Bezier3.FromQuadratic(new float3(0, 0, 0), new float3(15, 0, 0), new float3(15, 0, 15));
            RoadPlan street = RoadNetworkEditor.Plan(Em, corner, RoadPresets.Get(RoadPresets.LocalStreet), RoadVerticalMode.FollowTerrain,
                TerraformContext.ScenarioEditor);
            Assert.That(street.Issue, Is.Not.EqualTo(RoadPlan.Problem.TooTightCurve));
            Assert.That(street.AdvisedSpeedKmh, Is.LessThan(RoadCurves.DesignSpeedKmh(RoadClass.Local)));
        }

        [Test]
        public void AConstantSlopeSteeperThanTheLimitIsRefused()
        {
            Open(20f, 40f);

            // From the hilltop (60 m) down to 22 m in 200 m: 19 %.
            var steep = Bezier3.Line(new float3(0, 0, 0), new float3(200, 0, 0));
            RoadPlan plan = RoadNetworkEditor.Plan(Em, steep, null, RoadVerticalMode.ConstantSlopeGraded, TerraformContext.Game);
            Assert.That(plan.Valid, Is.False);
            Assert.That(plan.Issue, Is.EqualTo(RoadPlan.Problem.TooSteep));
            Assert.That(plan.Grade, Is.GreaterThan(0.15f));
            Assert.That(Build(steep, RoadVerticalMode.ConstantSlopeGraded, out _, out _), Is.Zero);
            Assert.That(Map.HeightAt(new float2(100f, 0f)), Is.EqualTo(Map.BaseHeightAt(new float2(100f, 0f))).Within(0.01f), "nothing was graded");

            // Following the terrain the same road is built: it bends to the ground instead.
            Assert.That(Build(steep, RoadVerticalMode.FollowTerrain, out _, out _), Is.EqualTo(1));
        }

        [Test]
        public void TheGradeLimitComesFromTheRuleset()
        {
            Open(20f, 40f);

            // From 40 m on the hillside at x = 100 down to 20 m at x = 500: 5 %.
            var run = Bezier3.Line(new float3(100, 0, 0), new float3(500, 0, 0));
            RoadPlan plan = RoadNetworkEditor.Plan(Em, run, null, RoadVerticalMode.ConstantSlopeGraded, TerraformContext.Game);
            Assert.That(plan.Valid, Is.True, $"{plan.Grade:P1} is within the default limit");
            Assert.That(plan.MaxGrade, Is.EqualTo(RoadEngineering.DefaultMaxGrade));

            RoadEngineering.Set(c => c == RoadClass.Local ? (plan.Grade * 0.5f, 4.5f) : ((float, float)?)null);
            RoadPlan strict = RoadNetworkEditor.Plan(Em, run, null, RoadVerticalMode.ConstantSlopeGraded, TerraformContext.Game);
            Assert.That(strict.Issue, Is.EqualTo(RoadPlan.Problem.TooSteep));
            Assert.That(strict.MaxGrade, Is.EqualTo(plan.Grade * 0.5f).Within(1e-6f));
        }

        [Test]
        public void AViaductPassesOverARoadInTheValley()
        {
            Open(60f, -40f);
            Assert.That(Build(Bezier3.Line(new float3(0, 0, -300), new float3(0, 0, 300)), RoadVerticalMode.FollowTerrain, out _, out _), Is.EqualTo(1));

            RoadPlan plan = RoadNetworkEditor.Plan(Em, AcrossTheMiddle, null, RoadVerticalMode.ConstantSlopeElevated, TerraformContext.Game);
            Assert.That(plan.Valid, Is.True);
            Assert.That(plan.GradeSeparations, Is.EqualTo(1));
            Assert.That(plan.Junctions, Is.Zero);

            Assert.That(Build(AcrossTheMiddle, RoadVerticalMode.ConstantSlopeElevated, out _, out _), Is.EqualTo(1), "one segment: no junction");
            Assert.That(Segments().Count, Is.EqualTo(2), "the road below is not split");
        }

        [Test]
        public void AGradedConstantSlopeCannotJoinARoadFarBelowIt()
        {
            Open(60f, -40f);
            Build(Bezier3.Line(new float3(0, 0, -300), new float3(0, 0, 300)), RoadVerticalMode.FollowTerrain, out _, out _);

            RoadPlan plan = RoadNetworkEditor.Plan(Em, AcrossTheMiddle, null, RoadVerticalMode.ConstantSlopeGraded, TerraformContext.Game);
            Assert.That(plan.Issue, Is.EqualTo(RoadPlan.Problem.CrossingHeight));
        }

        [Test]
        public void AFollowTerrainRoadPassesUnderAViaduct()
        {
            Open(60f, -40f);
            Build(AcrossTheMiddle, RoadVerticalMode.ConstantSlopeElevated, out _, out _);

            // Between two piers, where the viaduct leaves room for it.
            using EntityQuery q = Em.CreateEntityQuery(typeof(RoadSegment), typeof(RoadBridgeSpan));
            using NativeArray<Entity> viaducts = q.ToEntityArray(Allocator.Temp);
            DynamicBuffer<RoadBridgeSpan> spans = Em.GetBuffer<RoadBridgeSpan>(viaducts[0]);
            RoadBridgeSpan middle = spans[spans.Length / 2];
            float x = Em.GetComponentData<RoadSegment>(viaducts[0]).Curve.Position((middle.T0 + middle.T1) * 0.5f).x;

            int created = Build(Bezier3.Line(new float3(x, 0, -300), new float3(x, 0, 300)), RoadVerticalMode.FollowTerrain, out _, out _);
            Assert.That(created, Is.EqualTo(1));
            Assert.That(Segments().Count, Is.EqualTo(2), "no junction up on the viaduct");
        }

        [Test]
        public void AViaductCrossingAnotherAtItsHeightJoinsItInTheAir()
        {
            Open(60f, -40f);
            Build(AcrossTheMiddle, RoadVerticalMode.ConstantSlopeElevated, out _, out _);

            // A second viaduct over the same valley, level with the first where they cross (#164).
            Bezier3 across = Bezier3.Line(new float3(0, 0, -300), new float3(0, 0, 300));
            RoadPlan plan = RoadNetworkEditor.Plan(Em, across, null, RoadVerticalMode.ConstantSlopeElevated, TerraformContext.Game);
            Assert.That(plan.Valid, Is.True, plan.Issue.ToString());
            Assert.That(plan.Junctions, Is.EqualTo(1));

            Assert.That(Build(across, RoadVerticalMode.ConstantSlopeElevated, out _, out _), Is.EqualTo(2), "split at the junction");
            Assert.That(Segments().Count, Is.EqualTo(4));
            Entity junction = RoadNetworkEditor.FindNode(Em, float3.zero, 2f);
            Assert.That(junction, Is.Not.EqualTo(Entity.Null));
            Assert.That(Em.GetBuffer<NodeSegment>(junction).Length, Is.EqualTo(4));
            Assert.That(Em.GetComponentData<RoadNode>(junction).Position.y - Map.HeightAt(float2.zero), Is.GreaterThan(30f), "up in the air");
            foreach (RoadSegment s in Segments())
            {
                Assert.That(s.Vertical, Is.EqualTo(RoadVerticalMode.ConstantSlopeElevated));
            }

            // A road on the ground still passes under it, never joining it up there.
            RoadPlan below = RoadNetworkEditor.Plan(Em, Bezier3.Line(new float3(-300, 0, 30), new float3(300, 0, 30)), null,
                RoadVerticalMode.FollowTerrain, TerraformContext.Game);
            Assert.That(below.Junctions, Is.Zero);
        }

        /// <summary>A viaduct 15 m above flat ground at 20 m, from x = -400 to 400 along z = 0.</summary>
        void HighViaductOnTheFlat()
        {
            Open(20f, 0f);
            int created = RoadNetworkEditor.BuildRoad(Em, AcrossTheMiddle, null, RoadVerticalMode.ConstantSlopeElevated, TerraformContext.Game,
                out _, out RoadGrading.StructureResult structures, shape: new RoadShape(BridgeStyle.Auto, 15f, 15f));
            Assert.That(created, Is.EqualTo(1));
            Assert.That(structures.Length, Is.GreaterThan(700.0), "on a viaduct all along");
        }

        [Test]
        public void ARoadLeavingAViaductIsARampBuiltElevatedWhereHigh()
        {
            HighViaductOnTheFlat();

            // Drawn to follow the terrain from the viaduct's deck down to the ground: 15 m over 300 m (#164).
            Bezier3 ramp = Bezier3.Line(new float3(100, 0, 0), new float3(100, 0, 300));
            RoadPlan plan = RoadNetworkEditor.Plan(Em, ramp, null, RoadVerticalMode.FollowTerrain, TerraformContext.Game);
            Assert.That(plan.Valid, Is.True, plan.Issue.ToString());
            Assert.That(plan.Ramp, Is.True);
            Assert.That(plan.Mode, Is.EqualTo(RoadVerticalMode.ConstantSlopeElevated));
            Assert.That(plan.StartHeight, Is.EqualTo(35f).Within(0.1f));
            Assert.That(plan.EndHeight, Is.EqualTo(20f).Within(0.1f), "the free end on the ground");
            Assert.That(plan.OnStructure.Contains(true), "the high part on structures");

            Assert.That(RoadNetworkEditor.BuildRoad(Em, ramp, null, RoadVerticalMode.FollowTerrain, TerraformContext.Game, out _, out _),
                Is.EqualTo(1));
            Assert.That(Segments().Count, Is.EqualTo(3), "the viaduct split at the ramp");
            int elevated = 0;
            foreach (RoadSegment s in Segments())
            {
                elevated += s.Vertical == RoadVerticalMode.ConstantSlopeElevated ? 1 : 0;
            }

            Assert.That(elevated, Is.EqualTo(3));

            // No earth piled under the deck where the ramp leaves it.
            Assert.That(Map.HeightAt(new float2(100f, 20f)), Is.EqualTo(20f).Within(0.5f));
        }

        [Test]
        public void ARampTooShortForItsHeightSaysHowLongItMustBe()
        {
            HighViaductOnTheFlat();

            RoadPlan plan = RoadNetworkEditor.Plan(Em, Bezier3.Line(new float3(100, 0, 0), new float3(100, 0, 60)), null,
                RoadVerticalMode.FollowTerrain, TerraformContext.Game);
            Assert.That(plan.Ramp, Is.True);
            Assert.That(plan.Issue, Is.EqualTo(RoadPlan.Problem.TooSteep));
            Assert.That(plan.LeastLength, Is.EqualTo(15f / plan.MaxGrade).Within(0.5f));
        }

        [Test]
        public void ConstantSlopeRoadsJoinLevelRoads()
        {
            Open(20f, 0f);
            Build(Bezier3.Line(new float3(0, 0, -300), new float3(0, 0, 300)), RoadVerticalMode.FollowTerrain, out _, out _);

            int created = Build(AcrossTheMiddle, RoadVerticalMode.ConstantSlopeElevated, out _, out var structures);
            Assert.That(created, Is.EqualTo(2), "split at a junction with the level road");
            Assert.That(structures.Length, Is.Zero, "nothing high enough to bridge on flat ground");
            Assert.That(Segments().Count, Is.EqualTo(4));
        }

        [Test]
        public void TheElevatedPlanMarksWhatIsBridged()
        {
            Open(60f, -40f);
            RoadPlan follow = RoadNetworkEditor.Plan(Em, AcrossTheMiddle, null, RoadVerticalMode.FollowTerrain, TerraformContext.Game);
            RoadPlan elevated = RoadNetworkEditor.Plan(Em, AcrossTheMiddle, null, RoadVerticalMode.ConstantSlopeElevated, TerraformContext.Game);
            Assert.That(follow.Valid && elevated.Valid);
            Assert.That(follow.OnStructure.Contains(true), Is.False, "only elevated roads have viaducts");
            Assert.That(elevated.Structures.Length, Is.GreaterThan(0.0));
            Assert.That(elevated.OnStructure.Contains(true));
        }

        [Test]
        public void SplitsKeepTheVerticalMode()
        {
            Open(60f, -40f);
            Build(AcrossTheMiddle, RoadVerticalMode.ConstantSlopeElevated, out _, out _);

            // A road ending on the approach splits the elevated road there.
            Build(Bezier3.Line(new float3(-300, 0, 0), new float3(-300, 0, 200)), RoadVerticalMode.FollowTerrain, out _, out _);
            int elevated = 0;
            foreach (RoadSegment s in Segments())
            {
                elevated += s.Vertical == RoadVerticalMode.ConstantSlopeElevated ? 1 : 0;
            }

            Assert.That(elevated, Is.EqualTo(2));
        }

        [Test]
        public void TheVerticalModeSurvivesASave()
        {
            Open(60f, -40f);
            Build(AcrossTheMiddle, RoadVerticalMode.ConstantSlopeElevated, out _, out _);

            var sections = new SaveSection[] { new RoadSaveSection() };
            List<SaveChunk> chunks = WorldSaver.Capture(Em, sections, new List<string>());
            using var other = new World("Road Slope Load World");
            WorldSaver.Restore(other.EntityManager, chunks, sections, new List<string>());

            using EntityQuery q = other.EntityManager.CreateEntityQuery(typeof(RoadSegment));
            using NativeArray<RoadSegment> loaded = q.ToComponentDataArray<RoadSegment>(Allocator.Temp);
            Assert.That(loaded.Length, Is.EqualTo(1));
            Assert.That(loaded[0].Vertical, Is.EqualTo(RoadVerticalMode.ConstantSlopeElevated));
        }

        [Test]
        public void PlanningChangesNothing()
        {
            Open(20f, 40f);
            RoadPlan plan = RoadNetworkEditor.Plan(Em, AcrossTheMiddle, null, RoadVerticalMode.ConstantSlopeGraded, TerraformContext.Game);
            Assert.That(plan.Valid, Is.True);
            Assert.That(plan.Earthworks.Volume, Is.GreaterThan(1000.0));
            Assert.That(plan.PieceStarts.Count, Is.EqualTo(1), "one piece, so one dig cost");
            Assert.That(plan.Earthworks.Cost, Is.EqualTo(GeologyPriced(plan.Earthworks, RoadGrading.CuttingDigCostBp(Map, plan.Profile.ToArray(), null, 0f))).Within(1.0));
            Assert.That(Map.HeightAt(float2.zero), Is.EqualTo(60f).Within(0.01f));
            Assert.That(Segments().Count, Is.Zero);

            // The plan's estimate is what building it moves.
            Build(AcrossTheMiddle, RoadVerticalMode.ConstantSlopeGraded, out TerraformResult grading, out _);
            Assert.That(grading.Volume, Is.EqualTo(plan.Earthworks.Volume).Within(plan.Earthworks.Volume * 0.01));
            Assert.That(grading.Cost, Is.EqualTo(plan.Earthworks.Cost).Within(plan.Earthworks.Cost * 0.01), "and costs");
        }
    }
}
