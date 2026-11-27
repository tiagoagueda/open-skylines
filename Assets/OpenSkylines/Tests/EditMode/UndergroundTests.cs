using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core.Calendar;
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

            // The portals are where the road is just deep enough for the tunnel (measured before the
            // approaches' cuttings are dug up to the headwalls).
            Assert.That(plan.Breaks.Count, Is.EqualTo(2), "a node at each portal");
            var portalHeights = new List<float>();
            foreach ((float t, float height) portal in plan.Breaks)
            {
                float3 at = ThroughTheHill.Position(portal.t);
                Assert.That(Map.HeightAt(at.xz) - portal.height, Is.EqualTo(RoadEngineering.TunnelFrom(RoadClass.Local)).Within(1f));
                portalHeights.Add(portal.height);
            }

            int created = RoadNetworkEditor.BuildRoad(Em, ThroughTheHill, null, RoadVerticalMode.ConstantSlopeTunnel, TerraformContext.Game,
                out _, out RoadGrading.StructureResult structures);
            Assert.That(created, Is.EqualTo(3), "the tunnel is split from its two approaches at the portals");
            Assert.That(structures.Cost, Is.GreaterThanOrEqualTo(plan.Tunnel.Cost - 1.0), "the tunnel is booked with the structures");
            Assert.That(Map.HeightAt(float2.zero), Is.EqualTo(60f).Within(0.5f), "the hilltop over the tunnel is not cut");
            Assert.That(plan.TunnelStretches.Count, Is.EqualTo(1));

            using EntityQuery all = Em.CreateEntityQuery(typeof(RoadSegment));
            using NativeArray<Entity> segments = all.ToEntityArray(Allocator.Temp);
            int inTunnel = 0;
            foreach (Entity e in segments)
            {
                RoadSegment road = Em.GetComponentData<RoadSegment>(e);
                float3 middle = road.Curve.Position(0.5f);
                if (UndergroundTunnels.IsInTunnel(Em, e))
                {
                    inTunnel++;
                    Assert.That(road.Vertical, Is.EqualTo(RoadVerticalMode.ConstantSlopeTunnel));
                    Assert.That(UndergroundTunnels.IsStretch(Em, e), Is.True);
                    Assert.That(road.InTunnelAt(0.5f, Map.HeightAt(middle.xz), RoadClass.Local), Is.True);

                    // Its ends are the portals.
                    Assert.That(portalHeights.Exists(h => math.abs(h - road.Curve.Position(0f).y) < 0.01f), Is.True);
                    Assert.That(portalHeights.Exists(h => math.abs(h - road.Curve.Position(1f).y) < 0.01f), Is.True);
                    Assert.That(UndergroundTunnels.PortalAtEnd(Em, e, atEnd: false), Is.True);
                    Assert.That(UndergroundTunnels.PortalAtEnd(Em, e, atEnd: true), Is.True);
                }
                else
                {
                    Assert.That(Em.HasComponent<RoadTunnel>(e), Is.False, "the approaches are not in the tunnel");
                    Assert.That(road.Vertical, Is.EqualTo(RoadVerticalMode.ConstantSlopeElevated), "an approach is an open road, in a cutting");
                    Assert.That(road.InTunnelAt(0.5f, Map.HeightAt(middle.xz), RoadClass.Local), Is.False);
                }
            }

            Assert.That(inTunnel, Is.EqualTo(1));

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
            Assert.That(how.Stretch, Is.True);

            // The approaches keep the road's own limit: the tunnel's holds only inside.
            using EntityQuery roads = Em.CreateEntityQuery(typeof(RoadSegment));
            using NativeArray<Entity> all = roads.ToEntityArray(Allocator.Temp);
            Assert.That(all.Length, Is.EqualTo(3));
            long plain = 0;
            foreach (Entity e in all)
            {
                CrossSection lanes = SegmentCrossSection.Read(Em, e);
                plain += RoadCosts.UpkeepPerYear(lanes, Em.GetComponentData<RoadSegment>(e).Length).Total;
                if (e != tunnels[0])
                {
                    Assert.That(lanes.SpeedLimit, Is.EqualTo(120f / 3.6f).Within(0.01f), "an approach is signed as the road");
                }
            }

            // Its upkeep rides on the segment and goes into the roads' upkeep.
            Assert.That(how.UpkeepPerYearCents, Is.EqualTo((long)System.Math.Round(plan.Tunnel.UpkeepPerYear * 100.0)).Within(100));
            Assert.That(how.UpkeepPerYearCents, Is.GreaterThan(0));
            Assert.That(how.LoadKw, Is.GreaterThan(0f));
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
            Assert.That(after[0].Stretch, Is.True, "core.tunnels v3 keeps the stretch");
        }

        [Test]
        public void ATunnelIsClosedToTrafficUntilItIsBuilt()
        {
            OpenHill();
            long start = GameCalendar.ToMilliseconds(2027, 3, 1, 8);
            Entity clock = Em.CreateEntity(typeof(Core.SimClock));
            Em.SetComponentData(clock, Core.SimClock.Create(7, start));
            RoadPlan plan = RoadNetworkEditor.Plan(Em, ThroughTheHill, null, RoadVerticalMode.ConstantSlopeTunnel, TerraformContext.Game,
                DigMethod.TunnelBoring, TunnelLayout.SingleBore);
            RoadNetworkEditor.BuildRoad(Em, ThroughTheHill, null, RoadVerticalMode.ConstantSlopeTunnel, TerraformContext.Game,
                out _, out _, DigMethod.TunnelBoring, TunnelLayout.SingleBore);
            using EntityQuery q = Em.CreateEntityQuery(typeof(RoadSegment), typeof(RoadTunnel));
            Entity tunnel;
            using (NativeArray<Entity> found = q.ToEntityArray(Allocator.Temp)) tunnel = found[0];
            RoadTunnel how = Em.GetComponentData<RoadTunnel>(tunnel);
            Assert.That(how.UnderConstruction, Is.True);
            Assert.That(how.WorksStartMs, Is.EqualTo(start));
            Assert.That(how.WorksDays, Is.EqualTo(plan.Tunnel.Days));
            Assert.That(TunnelConstructionSystem.Closed(Em), Has.Member(tunnel));

            int TunnelLanes(LaneType type)
            {
                LaneNetworkSingleton lanes = LaneNetworkSystem.Rebuild(Em);
                int index = System.Array.IndexOf(lanes.Segments, tunnel), n = 0;
                foreach (NetLane lane in lanes.Network.Lanes)
                {
                    if (lane.Segment == index && lane.Type == type) n++;
                }

                return n;
            }

            Assert.That(TunnelLanes(LaneType.Driving), Is.EqualTo(0), "no traffic while it is dug");
            Assert.That(TunnelLanes(LaneType.Construction), Is.GreaterThan(0));
            TunnelConstructionState state = TunnelConstructionSystem.State(Em, tunnel, start + 30 * GameCalendar.MsPerDay);
            Assert.That(state.Phase, Is.Not.EqualTo(TunnelConstructionPhase.Open));
            Assert.That(state.DaysLeft, Is.EqualTo(how.WorksDays - 30));

            // Saved and loaded mid-works (core.tunnels v4).
            var sections = new Core.Saving.SaveSection[] { new RoadSaveSection(), new TunnelSaveSection() };
            List<Core.Saving.SaveChunk> chunks = Core.Saving.WorldSaver.Capture(Em, sections, new List<string>());
            using (var other = new World("Tunnel Works Load World"))
            {
                Core.Saving.WorldSaver.Restore(other.EntityManager, chunks, sections, new List<string>());
                using EntityQuery loaded = other.EntityManager.CreateEntityQuery(typeof(RoadTunnel));
                using NativeArray<RoadTunnel> after = loaded.ToComponentDataArray<RoadTunnel>(Allocator.Temp);
                Assert.That(after[0].WorksStartMs, Is.EqualTo(start));
                Assert.That(after[0].WorksDays, Is.EqualTo(how.WorksDays));
            }

            // Opens when its days are up, and the lanes come back.
            long end = TunnelConstructionSystem.EndMs(how);
            Assert.That(TunnelConstructionSystem.Run(Em, end - 1), Is.EqualTo(0));
            uint version = RoadNetworkEditor.GetVersion(Em);
            Assert.That(TunnelConstructionSystem.Run(Em, end), Is.EqualTo(1));
            Assert.That(RoadNetworkEditor.GetVersion(Em), Is.GreaterThan(version), "the lanes are rebuilt");
            Assert.That(Em.GetComponentData<RoadTunnel>(tunnel).UnderConstruction, Is.False);
            Assert.That(TunnelConstructionSystem.Closed(Em), Is.Empty);
            Assert.That(TunnelLanes(LaneType.Driving), Is.GreaterThan(0));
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
        public void GasFibreAndHeatRunThroughATunnelButNothingOnTheHillTapsThem()
        {
            Entity clock = Em.CreateEntity(typeof(Core.SimClock));
            Em.SetComponentData(clock, Core.SimClock.Create(7, GameCalendar.ToMilliseconds(2027, 1, 14, 12)));
            UtilitySystem system = m_World.CreateSystemManaged<UtilitySystem>();
            UtilityRules.Current = null;
            UtilityStatus.Clear();
            TunnelPower.Clear();
            try
            {
                OpenHill();
                CrossSection energy = TunnelServicePresets.Apply(RoadPresets.Get(RoadPresets.Default), TunnelServices.Energy);
                RoadNetworkEditor.BuildRoad(Em, ThroughTheHill, energy, RoadVerticalMode.ConstantSlopeTunnel, TerraformContext.Game, out _, out _);
                using EntityQuery q = Em.CreateEntityQuery(typeof(RoadSegment), typeof(RoadTunnel));
                using NativeArray<Entity> tunnels = q.ToEntityArray(Allocator.Temp);
                Assert.That(tunnels.Length, Is.EqualTo(1));
                Entity tunnel = tunnels[0];
                RoadSegment seg = Em.GetComponentData<RoadSegment>(tunnel);
                float3 a = Em.GetComponentData<RoadNode>(seg.Start).Position, b = Em.GetComponentData<RoadNode>(seg.End).Position;
                float3 west = a.x < b.x ? a : b;

                // A city gate west of the hill feeds the gas main at the west portal's approach.
                float3 gate = west - new float3(80f, 0f, 0f);
                var place = new PlaceUtilityFacilityCommand("gas.city_gate", gate, 0f, editor: true);
                place.Apply(Em, 0);
                Assert.That(place.Placed, Is.Not.EqualTo(Entity.Null), place.Reason);
                var pipe = new BuildUtilityLineCommand("gas.pipe_200", gate, west, editor: true);
                pipe.Apply(Em, 0);
                Assert.That(pipe.Built, Is.Not.EqualTo(Entity.Null), pipe.Reason);

                // Homes beside the open approach east of the hill, and homes on the hilltop right over the bore.
                Entity east = Homes(new float3(300f, 0f, 30f));
                Entity hilltop = Homes(new float3(0f, 0f, 30f));
                system.TestWeather = new WeatherSample(40, 600);
                system.SolveNow();

                foreach (UtilityKind kind in new[] { UtilityKind.Gas, UtilityKind.Fibre, UtilityKind.Heating })
                {
                    Assert.That(UtilityStatus.Modules.ContainsKey((tunnel, kind, (ushort)0)), Is.True, kind + " joins its network through the tunnel");
                }

                Assert.That(UtilityStatus.Modules[(tunnel, UtilityKind.Gas, (ushort)0)].Live, Is.True, "gas flows through the bore");
                Assert.That(Em.GetComponentData<UtilityService>(east).Gas, Is.EqualTo(PowerService.On), "the main carried through the hill reaches the far side");
                Assert.That(Em.GetComponentData<UtilityService>(hilltop).Gas, Is.Not.EqualTo(PowerService.On), "a main deep in the bore has no taps for the hill above");
                Assert.That(Em.GetComponentData<UtilityService>(hilltop).HeatedBy, Is.EqualTo(HeatSource.Electric));
            }
            finally
            {
                UtilityStatus.Clear();
                TunnelPower.Clear();
                SanitationSession.Reset();
            }
        }

        Entity Homes(float3 at)
        {
            var place = new PlaceUtilityFacilityCommand("demand.homes", at, 0f, editor: true);
            place.Apply(Em, 0);
            Assert.That(place.Placed, Is.Not.EqualTo(Entity.Null), place.Reason);
            return place.Placed;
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

        // ------------------------------------------------------------ clash checks for lines, car parks and basements (#231)

        static Core.Transport.TransportFacilityType UndergroundParking => Core.Transport.TransportCatalog.Type("parking.underground");

        /// <summary>An underground car park of two levels at (x, z), its length along z.</summary>
        Entity CarParkAt(float x, float z)
        {
            Entity e = Em.CreateEntity(typeof(Simulation.Transport.TransportFacility));
            Em.SetComponentData(e, new Simulation.Transport.TransportFacility
            {
                Type = new FixedString64Bytes("parking.underground"),
                Position = new float3(x, 0f, z),
                Yaw = 0f,
                Levels = 2,
            });
            return e;
        }

        static Core.Zoning.Building BuildingAt(float x, float z, byte basementLevels) => new Core.Zoning.Building
        {
            Footprint = new Core.Zoning.Rect2(new float2(x, z), new float2(0f, 1f), new float2(8f, 8f)),
            GroundLevel = 0f,
            Floors = 3,
            BasementLevels = basementLevels,
            BasementLevelHeight = 3f,
        };

        [Test]
        public void ABuriedLineMayNotCutThroughAnUndergroundCarPark()
        {
            CarParkAt(0f, 0f);
            LineType pipe = UtilityCatalog.Line("water.pipe_100");
            Assert.That(UtilityEditor.CheckLine(Em, pipe, new float3(-100, 0, 0), new float3(100, 0, 0), true),
                Is.EqualTo("Runs into an underground car park."));
            Entity line = UtilityEditor.BuildLine(Em, pipe, new float3(-100, 0, 0), new float3(100, 0, 0), true, out string reason, out _);
            Assert.That(line, Is.EqualTo(Entity.Null));
            Assert.That(reason, Is.EqualTo("Runs into an underground car park."));

            // Beside it, and across another line, it goes.
            Assert.That(UtilityEditor.BuildLine(Em, pipe, new float3(-100, 0, 200), new float3(100, 0, 200), true, out reason, out _),
                Is.Not.EqualTo(Entity.Null), reason);
            Assert.That(UtilityEditor.CheckLine(Em, UtilityCatalog.Line("fibre.cable_96"), new float3(0, 0, 150), new float3(0, 0, 250), true), Is.Null,
                "lines cross lines at their own depths");
        }

        [Test]
        public void AnOverheadLinePassesOverACarPark()
        {
            CarParkAt(0f, 0f);
            foreach (LineType type in UtilityCatalog.Lines)
            {
                if (type.Overhead)
                {
                    Assert.That(UndergroundIndex.CheckBuriedLine(Em, type, new float3(-100, 0, 0), new float3(100, 0, 0)), Is.Null);
                    return;
                }
            }
        }

        [Test]
        public void AnUndergroundCarParkMovesTheLinesInItsWayAtAPrice()
        {
            LineType pipe = UtilityCatalog.Line("water.pipe_100");
            Entity line = UtilityEditor.BuildLine(Em, pipe, new float3(-100, 0, 0), new float3(100, 0, 0), true, out string reason, out _);
            Assert.That(line, Is.Not.EqualTo(Entity.Null), reason);

            Assert.That(UndergroundIndex.CheckCarPark(Em, UndergroundParking, float3.zero, new float2(0f, 1f), 2, out long cents), Is.Null);
            Assert.That(cents, Is.GreaterThan(0L), "the pipe is diverted round the dig");
            Assert.That(cents % ClashCheck.RelocatePerMetreCents, Is.Zero);

            Assert.That(UndergroundIndex.CheckCarPark(Em, UndergroundParking, new float3(0, 0, 300), new float2(0f, 1f), 2, out cents), Is.Null);
            Assert.That(cents, Is.Zero, "nothing in the way over there");

            // Another car park is in the way.
            CarParkAt(0f, 300f);
            Assert.That(UndergroundIndex.CheckCarPark(Em, UndergroundParking, new float3(10, 0, 310), new float2(0f, 1f), 2, out _),
                Is.EqualTo("Runs into an underground car park."));
        }

        [Test]
        public void ABasementMayNotCutIntoACarParkButIgnoresLinesAndNeighbours()
        {
            CarParkAt(0f, 0f);
            Assert.That(UndergroundIndex.BasementClear(Em, BuildingAt(5f, 5f, 1), out UndergroundKind by), Is.False);
            Assert.That(by, Is.EqualTo(UndergroundKind.CarPark));
            Assert.That(UndergroundIndex.BasementClear(Em, BuildingAt(200f, 200f, 1), out _), Is.True);

            UtilityEditor.BuildLine(Em, UtilityCatalog.Line("water.pipe_100"), new float3(100, 0, 200), new float3(300, 0, 200), true, out _, out _);
            Entity neighbour = Em.CreateEntity(typeof(Core.Zoning.Building));
            Em.SetComponentData(neighbour, BuildingAt(205f, 205f, 2));
            Assert.That(UndergroundIndex.BasementClear(Em, BuildingAt(200f, 200f, 1), out _), Is.True,
                "the developer diverts service lines; plots keep neighbours apart");
        }

        [Test]
        public void ARegisteredSourceIsCollectedAndChecked()
        {
            const string key = "95 test station";
            UndergroundIndex.Register(key, (em, into) =>
                into.Add(UndergroundVolume.Box(new UndergroundOwner(UndergroundKind.Station, 1), 0f, 0f, System.Numerics.Vector2.UnitY,
                    100f, 20f, 0f, -12f)), UndergroundKind.Station);
            try
            {
                Assert.That(UndergroundIndex.Collect(Em).Exists(v => v.Kind == UndergroundKind.Station), Is.True);
                Assert.That(UndergroundIndex.Collect(Em, null, ClashCheck.Mask(UndergroundKind.CarPark)), Is.Empty, "only the kinds asked for");
                Assert.That(UtilityEditor.CheckLine(Em, UtilityCatalog.Line("water.pipe_100"), new float3(-100, 0, 0), new float3(100, 0, 0), true),
                    Is.EqualTo("Runs into a station."));
            }
            finally
            {
                UndergroundIndex.Unregister(key);
            }

            Assert.That(UndergroundIndex.Collect(Em).Exists(v => v.Kind == UndergroundKind.Station), Is.False);
        }

        sealed class AllSoil : IGroundModel
        {
            public DigClass DigClassAt(float x, float z, float depth) => DigClass.Soil;
            public float WaterTableDepth(float x, float z) => 100f;
        }
    }
}
