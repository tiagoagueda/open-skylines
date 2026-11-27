using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Import;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Zoning;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>Plots laid on real parcels before generated ones (PlotLayout.PlaceReal, issue #261).</summary>
    public class RealPlotLayoutTests
    {
        static ZoneRules Houses() => new ZoneRules
        {
            Index = 0,
            Id = "houses",
            Name = "Houses",
            Group = "residential",
            PlanClasses = new[] { LandUse.Residential },
            MaxHeight = 10f,
            MaxFloorAreaRatio = 0.6f,
            MaxSiteCoverage = 0.4f,
            FrontSetback = 5f,
            SideSetback = 3f,
            RearSetback = 6f,
            MinFrontage = 12f,
            MaxFrontage = 20f,
            MinDepth = 25f,
            MaxDepth = 40f,
            Uses = new[] { new UseShare(BuildingUse.Housing, 850, 1000) },
        };

        [TearDown]
        public void TearDown()
        {
            ZoneCatalog.Clear();
            PlotService.Clear();
        }

        /// <summary>An east-west road along z = 0, 12 m wide, kerb to kerb at z = ±6.</summary>
        static RoadEdgeList Road()
        {
            var roads = new RoadEdgeList();
            roads.AddStraight(new float3(-200f, 10f, 0f), new float3(200f, 10f, 0f));
            return roads;
        }

        /// <summary>A parcel's rectangle the way the importer gives it: forward along its shorter side.</summary>
        static (ulong, Rect2) Parcel(long id, float x0, float z0, float x1, float z1)
        {
            float2 centre = new float2(x0 + x1, z0 + z1) * 0.5f, size = new float2(x1 - x0, z1 - z0);
            bool deep = size.y >= size.x;
            var area = new Rect2(centre, deep ? new float2(1f, 0f) : new float2(0f, -1f), deep ? new float2(size.y, size.x) * 0.5f : size * 0.5f);
            return (RealPlots.PlotKeyOf(RealPlotSource.Cadastre, id), area);
        }

        static PlotLayout LayOut(IReadOnlyList<(ulong, Rect2)> real, IReadOnlyList<Plot> occupied = null)
        {
            ZoneCatalog.Set(new[] { Houses() }, null);
            var map = new TerrainMap(MapDefinition.Create(2048f, 2048f, 8f), new FlatHeightSource(10f));
            map.LandUsePlan.Paint(float2.zero, 600f, (byte)LandUse.Residential);
            ZoningMap.Paint(map, float2.zero, 600f, ZoneCatalog.Zones[0]);
            var layout = new PlotLayout();
            MapDefinition d = map.Definition;
            layout.Build(Road(), p => map.Zoning.At(p), ZoneCatalog.FromValue, occupied, new float4(d.Min, d.Max), 7u, null, real);
            map.Dispose();
            return layout;
        }

        [Test]
        public void ARealParcelBecomesAPlotFacingTheStreetAndGeneratedPlotsKeepOffIt()
        {
            var parcel = Parcel(1, 0f, 6f, 15f, 36f);
            PlotLayout layout = LayOut(new[] { parcel });

            Plot real = layout.Plots.Single(p => p.Key == parcel.Item1);
            Assert.That(real.Area.Forward.y, Is.EqualTo(-1f).Within(0.01f), "faces the road to its south");
            Assert.That(real.Frontage, Is.EqualTo(15f).Within(0.01f));
            Assert.That(real.Depth, Is.EqualTo(30f).Within(0.01f));
            Assert.That(real.RoadKey, Is.EqualTo(Road().Edges[0].Key));
            Assert.That(layout.Plots.Count, Is.GreaterThan(10), "generated plots cover the rest");
            foreach (Plot p in layout.Plots)
            {
                if (p.Key != parcel.Item1) Assert.That(Rect2.Overlap(p.Area, real.Area), Is.False);
            }
        }

        [Test]
        public void AParcelOverTheRoadGivesUpItsFrontAndOneTooDeepKeepsItsFront()
        {
            var overRoad = Parcel(2, 0f, 3f, 15f, 33f);
            var deep = Parcel(3, 40f, -66f, 55f, -6f);
            PlotLayout layout = LayOut(new[] { overRoad, deep });

            Plot trimmed = layout.Plots.Single(p => p.Key == overRoad.Item1);
            Assert.That(trimmed.FrontMiddle.y, Is.GreaterThanOrEqualTo(5.7f), "off the road");
            Assert.That(trimmed.Area.Centre.y + trimmed.Depth * 0.5f, Is.EqualTo(33f).Within(0.01f), "the back stays");
            Plot front = layout.Plots.Single(p => p.Key == deep.Item1);
            Assert.That(front.Area.Forward.y, Is.EqualTo(1f).Within(0.01f));
            Assert.That(front.Depth, Is.EqualTo(40f).Within(0.01f), "the zone's deepest plot");
            Assert.That(front.FrontMiddle.y, Is.EqualTo(-6f).Within(0.01f));
        }

        [Test]
        public void ParcelsFarFromRoadsTooWideOrAlreadyBuiltOnAreLeftToGeneratedPlots()
        {
            var far = Parcel(4, 0f, 100f, 15f, 130f);
            var wide = Parcel(5, -150f, 6f, -50f, 36f);
            var built = Parcel(6, 80f, 6f, 95f, 36f);
            var standing = new Plot { Area = new Rect2(new float2(87.5f, 20f), new float2(0f, -1f), new float2(5f, 5f)), Zone = 1, Key = 99 };
            PlotLayout layout = LayOut(new[] { far, wide, built }, new[] { standing });

            Assert.That(layout.Plots.Any(p => p.Key == far.Item1 || p.Key == wide.Item1 || p.Key == built.Item1), Is.False);
            Assert.That(layout.Plots.Any(p => p.Area.Centre.x > -150f && p.Area.Centre.x < -50f && p.Area.Centre.y > 0f && p.Key != wide.Item1), Is.True,
                "generated plots where the wide parcel was");
        }

        [Test]
        public void AMapWithoutAPlotsFileHasNoRealParcels()
        {
            Assert.That(PlotService.RealParcels(null), Is.Empty, "an invented map");
            Assert.That(PlotService.RealParcels(System.IO.Path.GetTempPath()), Is.Empty, "a folder without plots.bin");
        }
    }
}
