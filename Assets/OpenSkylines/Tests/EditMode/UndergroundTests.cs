using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Rail;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Underground;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Simulation.Roads;
using OpenSkylines.Simulation.Underground;
using OpenSkylines.Simulation.Utilities;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>Road tunnels and the city's underground index, on a real (in-memory) map.</summary>
    public class UndergroundTests
    {
        /// <summary>Ground at <c>baseHeight</c> with a bump of <c>bump</c> metres centred on the origin.</summary>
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
        public void SetUp() => m_World = new World("Underground Test World");

        [TearDown]
        public void TearDown()
        {
            MapSession.Close();
            GroundModel.Current = null;
            RoadEngineering.Reset();
            m_World.Dispose();
        }

        static void OpenHill() =>
            MapSession.Open(new TerrainMap(MapDefinition.Create(2048f, 2048f, 8f), new Bump(20f, 40f)), "Hill");

        static readonly Bezier3 ThroughTheHill = Bezier3.Line(new float3(-400, 0, 0), new float3(400, 0, 0));

        List<RoadSegment> Segments()
        {
            using EntityQuery q = Em.CreateEntityQuery(typeof(RoadSegment));
            using NativeArray<RoadSegment> all = q.ToComponentDataArray<RoadSegment>(Allocator.Temp);
            return new List<RoadSegment>(all.ToArray());
        }

        [Test]
        public void ATunnelledRoadGoesUnderTheHillAndLeavesItStanding()
        {
            OpenHill();
            RoadPlan plan = RoadNetworkEditor.Plan(Em, ThroughTheHill, null, RoadVerticalMode.ConstantSlopeTunnel, TerraformContext.Game);
            Assert.That(plan.Valid, Is.True, plan.Issue + " " + plan.Tunnel.Problem);
            Assert.That(plan.Tunnel.Length, Is.GreaterThan(50.0), "the middle of the hill is 40 m over a road at 20 m");
            Assert.That(plan.Tunnel.Method, Is.Not.Null);
            Assert.That(plan.Tunnel.Cost, Is.GreaterThan(0.0));

            int created = RoadNetworkEditor.BuildRoad(Em, ThroughTheHill, null, RoadVerticalMode.ConstantSlopeTunnel, TerraformContext.Game,
                out _, out RoadGrading.StructureResult structures);
            Assert.That(created, Is.EqualTo(1));
            Assert.That(structures.Cost, Is.GreaterThanOrEqualTo(plan.Tunnel.Cost - 1.0), "the tunnel is booked with the structures");
            Assert.That(Map.HeightAt(float2.zero), Is.EqualTo(60f).Within(0.5f), "the hilltop over the tunnel is not cut");

            RoadSegment road = Segments()[0];
            Assert.That(road.Vertical, Is.EqualTo(RoadVerticalMode.ConstantSlopeTunnel));
            Assert.That(road.InTunnelAt(0.5f, Map.HeightAt(float2.zero), RoadClass.Local), Is.True);
            Assert.That(road.InTunnelAt(0.01f, Map.HeightAt(road.Curve.Position(0.01f).xz), RoadClass.Local), Is.False);

            // The index holds the tunnel's envelope, under the hill.
            List<UndergroundVolume> volumes = UndergroundIndex.Collect(Em);
            Assert.That(volumes.Exists(v => v.Kind == UndergroundKind.Tunnel && v.Top < 60f - RoadEngineering.TunnelMinCover + 0.01f), Is.True);
        }

        [Test]
        public void ATunnelRemembersHowItWasBuiltAndSlowsTraffic()
        {
            OpenHill();
            CrossSection fast = RoadPresets.Get(RoadPresets.Default).WithSpeedLimit(120f / 3.6f);
            RoadPlan plan = RoadNetworkEditor.Plan(Em, ThroughTheHill, fast, RoadVerticalMode.ConstantSlopeTunnel, TerraformContext.Game,
                null, TunnelLayout.SingleBore);
            Assert.That(plan.Valid, Is.True, plan.Issue + " " + plan.Tunnel.Problem);
            Assert.That(plan.Tunnel.Section.Bores, Is.EqualTo(1));
            Assert.That(plan.Tunnel.Portals, Is.EqualTo(2));
            Assert.That(plan.Tunnel.SpeedLimitKmh, Is.EqualTo(TunnelRules.Current.TwoWaySpeedLimitKmh), "one bore, both ways");

            RoadNetworkEditor.BuildRoad(Em, ThroughTheHill, fast, RoadVerticalMode.ConstantSlopeTunnel, TerraformContext.Game,
                out _, out _, null, TunnelLayout.SingleBore);
            using EntityQuery q = Em.CreateEntityQuery(typeof(RoadSegment), typeof(RoadTunnel));
            using NativeArray<Entity> tunnels = q.ToEntityArray(Allocator.Temp);
            Assert.That(tunnels.Length, Is.EqualTo(1));
            RoadTunnel how = Em.GetComponentData<RoadTunnel>(tunnels[0]);
            Assert.That(how.Method, Is.EqualTo(plan.Tunnel.Method.Value));
            Assert.That(how.Layout, Is.EqualTo(TunnelLayout.SingleBore));
            Assert.That(SegmentCrossSection.Read(Em, tunnels[0]).SpeedLimit, Is.EqualTo(TunnelRules.Current.TwoWaySpeedLimitKmh / 3.6f).Within(0.01f));

            // Its upkeep rides on the segment and goes into the roads' upkeep.
            Assert.That(how.UpkeepPerYearCents, Is.EqualTo((long)System.Math.Round(plan.Tunnel.UpkeepPerYear * 100.0)).Within(100));
            Assert.That(how.UpkeepPerYearCents, Is.GreaterThan(0));
            Assert.That(how.LoadKw, Is.GreaterThan(0f));
            using EntityQuery roads = Em.CreateEntityQuery(typeof(RoadSegment));
            long plain = RoadCosts.UpkeepPerYear(SegmentCrossSection.Read(Em, tunnels[0]), Em.GetComponentData<RoadSegment>(tunnels[0]).Length).Total;
            RoadTotals totals = RoadUpkeepSystem.Measure(Em, roads);
            Assert.That(totals.MunicipalUpkeepPerYearCents + totals.OtherUpkeepPerYearCents, Is.EqualTo(plain + how.UpkeepPerYearCents));

            // Saved and loaded with the roads.
            var sections = new Core.Saving.SaveSection[] { new RoadSaveSection(), new TunnelSaveSection() };
            List<Core.Saving.SaveChunk> chunks = Core.Saving.WorldSaver.Capture(Em, sections, new List<string>());
            using var other = new World("Tunnel Load World");
            Core.Saving.WorldSaver.Restore(other.EntityManager, chunks, sections, new List<string>());
            using EntityQuery loaded = other.EntityManager.CreateEntityQuery(typeof(RoadTunnel));
            using NativeArray<RoadTunnel> after = loaded.ToComponentDataArray<RoadTunnel>(Allocator.Temp);
            Assert.That(after.Length, Is.EqualTo(1));
            Assert.That(after[0].Layout, Is.EqualTo(TunnelLayout.SingleBore));
            Assert.That(after[0].UpkeepPerYearCents, Is.EqualTo(how.UpkeepPerYearCents));
        }

        [Test]
        public void ATunnelSplitForATollStaysATunnelAndSharesItsUpkeep()
        {
            OpenHill();
            RoadNetworkEditor.BuildRoad(Em, ThroughTheHill, null, RoadVerticalMode.ConstantSlopeTunnel, TerraformContext.Game,
                out _, out _, DigMethod.TunnelBoring, TunnelLayout.TwinBore);
            using EntityQuery q = Em.CreateEntityQuery(typeof(RoadSegment), typeof(RoadTunnel));
            Entity whole;
            using (NativeArray<Entity> before = q.ToEntityArray(Allocator.Temp)) whole = before[0];
            RoadTunnel was = Em.GetComponentData<RoadTunnel>(whole);
            float3 middle = Em.GetComponentData<RoadSegment>(whole).Curve.Position(0.4f);

            Assert.That(RoadNetworkEditor.NodeAt(Em, middle, 5f), Is.Not.EqualTo(Entity.Null));
            using NativeArray<RoadTunnel> pieces = q.ToComponentDataArray<RoadTunnel>(Allocator.Temp);
            Assert.That(pieces.Length, Is.EqualTo(2), "both pieces stay tunnelled");
            Assert.That(pieces[0].Method, Is.EqualTo(DigMethod.TunnelBoring));
            Assert.That(pieces[1].Layout, Is.EqualTo(TunnelLayout.TwinBore));
            Assert.That(pieces[0].UpkeepPerYearCents + pieces[1].UpkeepPerYearCents, Is.EqualTo(was.UpkeepPerYearCents));
            Assert.That(pieces[0].LoadKw + pieces[1].LoadKw, Is.EqualTo(was.LoadKw).Within(0.01f));
            Assert.That(System.Math.Min(pieces[0].UpkeepPerYearCents, pieces[1].UpkeepPerYearCents), Is.GreaterThan(was.UpkeepPerYearCents / 4), "shared by length, not all on one piece");
        }

        [Test]
        public void ATunnelCanCarryAnEnergyCorridor()
        {
            CrossSection road = RoadPresets.Get(RoadPresets.Default);
            CrossSection energy = TunnelServicePresets.Apply(road, TunnelServices.Energy);
            Assert.That(energy.Modules.Exists(m => m.Kind == UtilityKind.Power && m.Rating == TunnelServicePresets.HighVoltage), Is.True, "60 kV cable");
            Assert.That(energy.Modules.Exists(m => m.Kind == UtilityKind.Power && m.Rating == 150), Is.True, "15 kV beside it");
            Assert.That(energy.Modules.Exists(m => m.Kind == UtilityKind.Fibre), Is.True);
            Assert.That(energy.Modules.Exists(m => m.Kind == UtilityKind.Heating), Is.True);
            Assert.That(energy.Validate(), Is.Empty);

            CrossSection utilities = TunnelServicePresets.Apply(road, TunnelServices.Utilities);
            Assert.That(RoadSupplements.Has(utilities, RoadSupplement.WaterMain), Is.True);
            Assert.That(RoadSupplements.Has(utilities, RoadSupplement.LowVoltage), Is.True);
            Assert.That(RoadSupplements.Has(utilities, RoadSupplement.MediumVoltage), Is.True);
            Assert.That(TunnelServicePresets.Apply(road, TunnelServices.AsTheRoad).Modules.Count, Is.EqualTo(road.Modules.Count));

            // Built in tunnel mode, the lines run through the bore with the road.
            OpenHill();
            RoadNetworkEditor.BuildRoad(Em, ThroughTheHill, energy, RoadVerticalMode.ConstantSlopeTunnel, TerraformContext.Game, out _, out _);
            using EntityQuery q = Em.CreateEntityQuery(typeof(RoadSegment), typeof(RoadTunnel));
            using NativeArray<Entity> tunnels = q.ToEntityArray(Allocator.Temp);
            Assert.That(tunnels.Length, Is.GreaterThan(0));
            Assert.That(SegmentCrossSection.Read(Em, tunnels[0]).Modules.Exists(m => m.Rating == TunnelServicePresets.HighVoltage), Is.True);
        }

        [Test]
        public void ARailwayTunnelIsSizedForTrainsNotRoadTraffic()
        {
            CrossSection railway = RoadPresets.Get(RailPresets.Default);
            RailCrossSection rail = RailSections.RailOf(railway);
            Assert.That(rail.Kind, Is.EqualTo(RailKind.Commuter));

            TunnelSection bores = UndergroundTunnels.SectionOf(railway, DigMethod.TunnelBoring, TunnelLayout.SingleBore, 2000f, DigClass.Soil);
            TunnelSection expected = TunnelProfiles.Rail(RailKind.Commuter, 2, Electrification.Overhead, rail.GaugeMm,
                TunnelShape.Circular, TunnelLayout.SingleBore, 2000f, DigClass.Soil);
            Assert.That(bores.InnerWidth, Is.EqualTo(expected.InnerWidth), "the bore comes from the rail profile");
            Assert.That(bores.InnerHeight, Is.EqualTo(expected.InnerHeight));
            Assert.That(bores.CentreAbove, Is.EqualTo(expected.CentreAbove).Within(1e-4f));
            Assert.That(bores.FreeArea, Is.EqualTo(expected.FreeArea).Within(1e-3f));
            Assert.That(bores.PerBore, Is.EqualTo(2), "both tracks in the one bore");

            // A road keeps the road profile.
            CrossSection road = RoadPresets.Get(RoadPresets.Default);
            TunnelSection roadBores = UndergroundTunnels.SectionOf(road, DigMethod.TunnelBoring, TunnelLayout.SingleBore, 2000f, DigClass.Soil);
            RoadTunnelNeeds needs = UndergroundTunnels.NeedsOf(road);
            needs.JetFans = 2000f >= TunnelRules.Current.MechanicalVentilationFrom;
            Assert.That(roadBores.InnerWidth, Is.EqualTo(TunnelProfiles.Road(needs, TunnelShape.Circular, TunnelLayout.SingleBore, 2000f, DigClass.Soil).InnerWidth));
        }

        [Test]
        public void TwinBoresAreTwoEnvelopesSideBySide()
        {
            OpenHill();
            RoadNetworkEditor.BuildRoad(Em, ThroughTheHill, null, RoadVerticalMode.ConstantSlopeTunnel, TerraformContext.Game,
                out _, out _, DigMethod.TunnelBoring, TunnelLayout.TwinBore);
            List<UndergroundVolume> volumes = UndergroundIndex.Collect(Em);
            Assert.That(volumes.Exists(v => v.Kind == UndergroundKind.Tunnel && v.Owner.Detail == 1), Is.True);
            Assert.That(volumes.Exists(v => v.Kind == UndergroundKind.Tunnel && v.Owner.Detail == 2), Is.True);
        }

        [Test]
        public void TheSameRoadGradedCutsTheHillDown()
        {
            OpenHill();
            RoadNetworkEditor.BuildRoad(Em, ThroughTheHill, null, RoadVerticalMode.ConstantSlopeGraded, TerraformContext.Game, out _, out _);
            Assert.That(Map.HeightAt(float2.zero), Is.EqualTo(20f).Within(0.5f));
        }

        [Test]
        public void ARoadOverTheHillCrossesTheTunnelWithoutAJunction()
        {
            OpenHill();
            RoadNetworkEditor.BuildRoad(Em, ThroughTheHill, null, RoadVerticalMode.ConstantSlopeTunnel, TerraformContext.Game, out _, out _);
            Bezier3 over = Bezier3.Line(new float3(0, 0, -300), new float3(0, 0, 300));
            RoadPlan plan = RoadNetworkEditor.Plan(Em, over, null, RoadVerticalMode.FollowTerrain, TerraformContext.Game);
            Assert.That(plan.Valid, Is.True, plan.Issue.ToString());
            Assert.That(plan.Junctions, Is.Zero);
            Assert.That(plan.GradeSeparations, Is.EqualTo(1));
        }

        [Test]
        public void ABlastedTunnelThroughSoilIsRefused()
        {
            OpenHill();
            // Soil all the way down: no rock to blast.
            GroundModel.Current = new AllSoil();
            RoadPlan plan = RoadNetworkEditor.Plan(Em, ThroughTheHill, null, RoadVerticalMode.ConstantSlopeTunnel, TerraformContext.Game,
                DigMethod.DrillAndBlast);
            Assert.That(plan.Valid, Is.False);
            Assert.That(plan.Issue, Is.EqualTo(RoadPlan.Problem.Tunnel));
        }

        [Test]
        public void LinesUnderARoadAreInTheIndexAtTheirDepth()
        {
            OpenHill();
            CrossSection section = RoadPresets.Get(RoadPresets.Default).Clone();
            section.Modules.Clear();
            section.Modules.Add(UndergroundModule.Standard(UtilityKind.Water, 150));
            RoadNetworkEditor.BuildRoad(Em, Bezier3.Line(new float3(600, 0, 600), new float3(700, 0, 600)), section,
                RoadVerticalMode.FollowTerrain, TerraformContext.ScenarioEditor, out _, out _);

            List<UndergroundVolume> volumes = UndergroundIndex.Collect(Em);
            Assert.That(volumes, Is.Not.Empty);
            UndergroundVolume main = volumes.Find(v => v.Kind == UndergroundKind.UtilityLine);
            float surface = Map.HeightAt(new float2((main.A.X + main.B.X) * 0.5f, (main.A.Z + main.B.Z) * 0.5f));
            Assert.That(surface - main.Top, Is.EqualTo(UndergroundModuleDefaults.Depth(UtilityKind.Water)).Within(0.3f));
            Assert.That(main.Owner.Detail, Is.EqualTo((int)UtilityKind.Water + 1));
        }

        [Test]
        public void ABuriedLineStaysAtItsDepthOverTheHill()
        {
            OpenHill();
            LineType pipe = UtilityCatalog.Line("water.pipe_100");
            Entity line = UtilityEditor.BuildLine(Em, pipe, new float3(-300, 0, 0), new float3(300, 0, 0), true, out string reason, out _);
            Assert.That(line, Is.Not.EqualTo(Entity.Null), reason);

            List<UndergroundVolume> pieces = UndergroundIndex.Collect(Em).FindAll(v => v.Owner.Index == line.Index && v.Kind == UndergroundKind.UtilityLine);
            Assert.That(pieces.Count, Is.GreaterThan(10), "laid in short pieces along the ground");
            foreach (UndergroundVolume v in pieces)
            {
                foreach (System.Numerics.Vector3 end in new[] { v.A, v.B })
                {
                    float surface = Map.HeightAt(new float2(end.X, end.Z));
                    Assert.That(surface - end.Y, Is.EqualTo(UndergroundModuleDefaults.Depth(UtilityKind.Water) + UndergroundModuleDefaults.Clearance(UtilityKind.Water)).Within(0.05f),
                        "every bend lies at the pipe's depth under the ground above it, never above the surface");
                }
            }
        }

        [Test]
        public void ABuriedLineJoinsTheRoadsLineAtAJunction()
        {
            OpenHill();
            CrossSection section = RoadPresets.Get(RoadPresets.Default).Clone();
            section.Modules.Clear();
            section.Modules.Add(UndergroundModule.Standard(UtilityKind.Water, 0));
            RoadNetworkEditor.BuildRoad(Em, Bezier3.Line(new float3(600, 0, 600), new float3(700, 0, 600)), section,
                RoadVerticalMode.FollowTerrain, TerraformContext.ScenarioEditor, out _, out _);
            Entity line = UtilityEditor.BuildLine(Em, UtilityCatalog.Line("water.pipe_100"), new float3(700, 0, 600), new float3(700, 0, 700), true, out string reason, out _);
            Assert.That(line, Is.Not.EqualTo(Entity.Null), reason);

            List<UndergroundVolume> volumes = UndergroundIndex.Collect(Em);
            var roadEnds = new List<System.Numerics.Vector3>();
            var lineEnds = new List<System.Numerics.Vector3>();
            foreach (UndergroundVolume v in volumes)
            {
                if (v.Kind != UndergroundKind.UtilityLine) continue;
                (v.Owner.Index == line.Index ? lineEnds : roadEnds).Add(v.A);
                (v.Owner.Index == line.Index ? lineEnds : roadEnds).Add(v.B);
            }

            float nearest = float.MaxValue;
            foreach (System.Numerics.Vector3 a in lineEnds)
            {
                foreach (System.Numerics.Vector3 b in roadEnds)
                {
                    nearest = math.min(nearest, System.Numerics.Vector3.Distance(a, b));
                }
            }

            Assert.That(nearest, Is.LessThan(0.05f), "the pipe reaches the main under the road, 4.5 m off its centre");
        }

        sealed class AllSoil : IGroundModel
        {
            public DigClass DigClassAt(float x, float z, float depth) => DigClass.Soil;
            public float WaterTableDepth(float x, float z) => 100f;
        }
    }
}
