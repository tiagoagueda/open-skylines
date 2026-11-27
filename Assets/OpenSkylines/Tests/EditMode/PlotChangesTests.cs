using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation;
using OpenSkylines.Simulation.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>Merging and splitting plots (Core.Zoning.PlotChanges, issue #260).</summary>
    public class PlotChangesTests
    {
        static ZoneRules Dense(int index = 0) => new ZoneRules
        {
            Index = index,
            Id = "blocks",
            Name = "Blocks",
            Group = "mixed",
            PlanClasses = new[] { LandUse.Residential, LandUse.Commercial },
            MaxHeight = 35f,
            MaxFloorAreaRatio = 3f,
            MaxSiteCoverage = 0.8f,
            FrontSetback = 0f,
            SideSetback = 0f,
            RearSetback = 4f,
            MinFrontage = 12f,
            MaxFrontage = 20f,
            MinDepth = 20f,
            MaxDepth = 35f,
            Uses = new[] { new UseShare(BuildingUse.Housing, 0, 900), new UseShare(BuildingUse.Shops, 0, 600), new UseShare(BuildingUse.Offices, 0, 600) },
        };

        static ZoneRules Sparse(int index = 0) => new ZoneRules
        {
            Index = index,
            Id = "sheds",
            Name = "Sheds",
            Group = "industrial",
            PlanClasses = new[] { LandUse.Residential },
            MaxHeight = 15f,
            MaxFloorAreaRatio = 0.8f,
            MaxSiteCoverage = 0.6f,
            FrontSetback = 5f,
            SideSetback = 3f,
            RearSetback = 5f,
            MinFrontage = 30f,
            MaxFrontage = 80f,
            MinDepth = 40f,
            MaxDepth = 60f,
            Uses = new[] { new UseShare(BuildingUse.Industry, 1000, 1000) },
        };

        /// <summary>A plot facing a street to its north (+z), its street side on z = 0.</summary>
        static Plot Facing(float x, float frontage, float depth, ulong key, ulong road = 1, byte zone = 1, PlotEnds ends = PlotEnds.None) => new Plot
        {
            Area = new Rect2(new float2(x, -depth * 0.5f), new float2(0f, 1f), new float2(frontage * 0.5f, depth * 0.5f)),
            Zone = zone,
            RoadKey = road,
            Key = key,
            Ends = ends,
        };

        [TearDown]
        public void TearDown()
        {
            ZoneCatalog.Clear();
            PlotService.Clear();
            MapSession.Close();
        }

        [Test]
        public void PlotsSideBySideMergeIntoOneAsDeepAsTheShallower()
        {
            // Forward is +z, so Right is +x: the plot further east is on the left as seen from the street.
            Plot west = Facing(0f, 12f, 30f, 10, ends: PlotEnds.OpenRight | PlotEnds.CornerRight);
            // West ends at x = 6; east starts half a metre on, at 6.5 (centre 6.5 + 7).
            Plot east = Facing(13.5f, 14f, 25f, 4, ends: PlotEnds.OpenLeft);
            Assert.That(PlotChanges.TryMerge(west, east, out Plot merged), Is.True);
            Assert.That(merged.Frontage, Is.EqualTo(26.5f).Within(0.01f), "both and the half-metre gap");
            Assert.That(merged.Depth, Is.EqualTo(25f).Within(0.01f));
            Assert.That(merged.FrontMiddle.y, Is.EqualTo(0f).Within(0.01f), "still on the street");
            Assert.That(merged.Key, Is.EqualTo(4UL), "the smaller key");
            Assert.That(merged.Ends, Is.EqualTo(PlotEnds.OpenRight | PlotEnds.CornerRight | PlotEnds.OpenLeft), "the outer ends' open sides");
            Assert.That(PlotChanges.TryMerge(east, west, out Plot again), Is.True);
            Assert.That(again.Area.Centre.x, Is.EqualTo(merged.Area.Centre.x).Within(0.01f), "the same either way round");
        }

        [Test]
        public void PlotsApartAcrossAZoneOrARoadDoNotMerge()
        {
            Plot a = Facing(0f, 12f, 30f, 1);
            Assert.That(PlotChanges.TryMerge(a, Facing(15f, 12f, 30f, 2), out _), Is.False, "3 m apart");
            Assert.That(PlotChanges.TryMerge(a, Facing(12f, 12f, 30f, 2, road: 2), out _), Is.False, "another street");
            Assert.That(PlotChanges.TryMerge(a, Facing(12f, 12f, 30f, 2, zone: 2), out _), Is.False, "another zone");
            Plot setBack = Facing(12f, 12f, 30f, 2);
            setBack.Area.Centre.y -= 3f;
            Assert.That(PlotChanges.TryMerge(a, setBack, out _), Is.False, "fronts not in line");
            Plot turned = Facing(12f, 12f, 30f, 2);
            turned.Area = new Rect2(turned.Area.Centre, new float2(0.2f, 1f), turned.Area.HalfSize);
            Assert.That(PlotChanges.TryMerge(a, turned, out _), Is.False, "facing another way");
        }

        [Test]
        public void AWidePlotSplitsIntoTwoOfAtLeastTheNarrowestFrontage()
        {
            ZoneRules zone = Sparse();
            Plot wide = Facing(0f, 70f, 50f, 0x0000000500000020UL, ends: PlotEnds.OpenLeft | PlotEnds.OpenRight);
            Assert.That(PlotChanges.CanSplit(Facing(0f, 50f, 50f, 1), zone), Is.False, "two need 60 m");
            foreach (float share in new[] { 0f, 0.37f, 1f })
            {
                Assert.That(PlotChanges.TrySplit(wide, zone, share, out Plot first, out Plot rest), Is.True);
                Assert.That(first.Frontage + rest.Frontage, Is.EqualTo(70f).Within(0.01f));
                Assert.That(first.Frontage, Is.GreaterThanOrEqualTo(30f));
                Assert.That(rest.Frontage, Is.GreaterThanOrEqualTo(30f));
                Assert.That(first.Frontage * 2f, Is.EqualTo(math.round(first.Frontage * 2f)).Within(0.001f), "to the half metre");
                Assert.That(Rect2.Overlap(first.Area, rest.Area), Is.False);
                Assert.That(wide.Area.Contains(first.Area.Centre) && wide.Area.Contains(rest.Area.Centre), Is.True);
                Assert.That(first.Key, Is.EqualTo(wide.Key));
                Assert.That(rest.Key, Is.Not.EqualTo(wide.Key));
                Assert.That(rest.Key >> 32, Is.EqualTo(wide.Key >> 32), "same road and side");
                Assert.That(first.Ends, Is.EqualTo(PlotEnds.OpenRight));
                Assert.That(rest.Ends, Is.EqualTo(PlotEnds.OpenLeft));
                Assert.That(first.FrontMiddle.y, Is.EqualTo(0f).Within(0.01f));
            }
        }

        [Test]
        public void DenseZonesMergeAndSparseZonesSplit()
        {
            Plot narrow = Facing(0f, 16f, 30f, 1);
            Plot wide = Facing(0f, 70f, 50f, 1);
            Assert.That(PlotChanges.Choose(Dense(), narrow, 0.1f), Is.EqualTo(PlotChange.Merge));
            Assert.That(PlotChanges.Choose(Dense(), narrow, 0.9f), Is.EqualTo(PlotChange.None));
            Assert.That(PlotChanges.Choose(Sparse(), wide, 0.1f), Is.EqualTo(PlotChange.Split));
            Assert.That(PlotChanges.Choose(Sparse(), Facing(0f, 40f, 50f, 1), 0.1f), Is.EqualTo(PlotChange.None), "too narrow to split");
            Assert.That(PlotChanges.Choose(null, narrow, 0f), Is.EqualTo(PlotChange.None));
        }

        static TerrainMap ZonedMap(ZoneRules zone)
        {
            var map = new TerrainMap(MapDefinition.Create(2048f, 2048f, 8f), new FlatHeightSource(10f));
            map.LandUsePlan.Paint(float2.zero, 600f, (byte)LandUse.Residential);
            ZoningMap.Paint(map, float2.zero, 600f, zone);
            return map;
        }

        [Test]
        public void AMergeRunTakesNeighboursUpToTwiceTheWidestFrontage()
        {
            ZoneCatalog.Set(new[] { Dense() }, null);
            using TerrainMap map = ZonedMap(ZoneCatalog.Zones[0]);
            var roads = new RoadEdgeList();
            roads.AddStraight(new float3(-100f, 10f, 0f), new float3(100f, 10f, 0f));
            var layout = new PlotLayout();
            MapDefinition d = map.Definition;
            layout.Build(roads, p => map.Zoning.At(p), ZoneCatalog.FromValue, null, new float4(d.Min, d.Max), 7u);

            int start = layout.Plots.Count / 4;
            var absorbed = new List<int>();
            Assert.That(PlotChanges.TryMergeRun(layout.Plots[start], ZoneCatalog.Zones[0], layout.Plots, layout.PlotAt, j => j != start, absorbed, out Plot merged), Is.True);
            Assert.That(absorbed.Count, Is.InRange(1, PlotChanges.MaxMergedPlots - 1));
            Assert.That(merged.Frontage, Is.LessThanOrEqualTo(PlotChanges.MaxMergedFrontage(ZoneCatalog.Zones[0]) + 0.01f));
            Assert.That(merged.Frontage, Is.GreaterThan(layout.Plots[start].Frontage));
            for (int j = 0; j < layout.Plots.Count; j++)
            {
                if (j == start || absorbed.Contains(j)) continue;
                Assert.That(Rect2.Overlap(merged.Area, layout.Plots[j].Area), Is.False, "no other plot under it");
            }

            Assert.That(PlotChanges.TryMergeRun(layout.Plots[start], ZoneCatalog.Zones[0], layout.Plots, layout.PlotAt, _ => false, absorbed, out _), Is.False,
                "nothing to merge when the neighbours are taken");
        }

        [Test]
        public void DevelopersMergePlotsAndTheMergedPlotsStayUnderTheirBuildings()
        {
            (int count, float widest, float4 sum) Run()
            {
                using var world = new World("Plot changes test");
                EntityManager em = world.EntityManager;
                ZoneCatalog.Set(new[] { Dense() }, new ConstructionRules());
                MapSession.Open(ZonedMap(ZoneCatalog.Zones[0]), "test");
                var roads = new RoadEdgeList();
                roads.AddStraight(new float3(-200f, 10f, 0f), new float3(200f, 10f, 0f));
                PlotService.Clear();
                PlotService.RoadsOverride = roads;
                world.CreateSystem<SimClockSystem>();
                using EntityQuery clockQuery = em.CreateEntityQuery(typeof(SimClock));
                SimClock clock = clockQuery.GetSingleton<SimClock>();
                float chance = DevelopmentSystem.DailyChance;
                try
                {
                    DevelopmentSystem.DailyChance = 1f;
                    for (int day = 0; day < 6; day++)
                    {
                        clock.Tick += 1000;
                        DevelopmentSystem.Run(em, clock, MapSession.Current);
                    }
                }
                finally
                {
                    DevelopmentSystem.DailyChance = chance;
                }

                using EntityQuery query = em.CreateEntityQuery(typeof(Building));
                using NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp);
                float widest = 0f;
                float4 sum = float4.zero;
                for (int i = 0; i < buildings.Length; i++)
                {
                    widest = math.max(widest, buildings[i].Plot.HalfSize.x * 2f);
                    sum += new float4(buildings[i].Plot.Centre, buildings[i].Plot.HalfSize);
                    for (int j = i + 1; j < buildings.Length; j++)
                    {
                        Assert.That(Rect2.Overlap(buildings[i].Plot, buildings[j].Plot), Is.False, "no two buildings on the same land");
                    }
                }

                // Plots are rebuilt from the buildings: each merged plot is still one plot, and no free plot overlaps it.
                PlotLayout layout = PlotService.Get(em, MapSession.Current);
                for (int i = PlotService.OccupiedCount; i < layout.Plots.Count; i++)
                {
                    foreach (Building b in buildings)
                    {
                        Assert.That(Rect2.Overlap(b.Plot, layout.Plots[i].Area), Is.False);
                    }
                }

                return (buildings.Length, widest, sum);
            }

            (int count, float widest, float4 sum) first = Run();
            Assert.That(first.count, Is.GreaterThan(10));
            Assert.That(first.widest, Is.GreaterThan(Dense().MaxFrontage + 0.01f), "some developer merged plots");
            (int count, float widest, float4 sum) second = Run();
            Assert.That(second.count, Is.EqualTo(first.count), "the same every time");
            Assert.That(second.sum.Equals(first.sum), Is.True);
        }
    }
}
