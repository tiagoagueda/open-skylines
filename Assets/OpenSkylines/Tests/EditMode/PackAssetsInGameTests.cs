using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Assets;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Package assets in a running game: zoning grows a model only where it
    /// fits the plot and the zone's rules, at its real size and facing the
    /// street, the same way every time; props are placed and removed by
    /// command, kept to the centimetre, and survive a save.
    /// </summary>
    public class PackAssetsInGameTests
    {
        static ZoneRules Houses() => new ZoneRules
        {
            Index = 0, Id = "houses", Name = "Houses", Group = "residential",
            MaxHeight = 10f, MaxFloorAreaRatio = 0.6f, MaxSiteCoverage = 0.4f,
            FrontSetback = 5f, SideSetback = 3f, RearSetback = 6f,
            MinFrontage = 12f, MaxFrontage = 20f, MinDepth = 25f, MaxDepth = 40f,
            Uses = new[] { new UseShare(BuildingUse.Housing, 850, 1000), new UseShare(BuildingUse.Shops, 0, 150) },
            ParkingPerHome = 1.5f,
        };

        static string Asset(string id, string type, string zones, double w, double d, double h, int storeys, int homes, int jobs = 0) =>
            System.FormattableString.Invariant($"id = \"{id}\"\ntype = \"{type}\"\nzones = [{zones}]\nmodel = \"model.glb\"\nwidth_m = {w}\ndepth_m = {d}\nheight_m = {h}\nstoreys = {storeys}\n[capacity]\nhouseholds = {homes}\njobs = {jobs}\n");

        static AssetCatalog Catalog(out ModPackage package)
        {
            var files = new Dictionary<string, string>
            {
                ["assets/house/asset.toml"] = Asset("house", "residential", "\"residential\"", 9, 10, 7.5, 2, 1),
                ["assets/tower/asset.toml"] = Asset("tower", "residential", "\"residential\"", 9, 10, 14, 4, 4),
                ["assets/shop/asset.toml"] = Asset("shop", "commercial", "\"commercial\"", 9, 10, 5, 1, 0, 6),
                ["assets/bench/asset.toml"] = "id = \"bench\"\ntype = \"prop\"\nmodel = \"model.glb\"\nwidth_m = 1.8\ndepth_m = 0.6\nheight_m = 0.9\n",
                ["assets/car/asset.toml"] = "id = \"car\"\ntype = \"vehicle\"\nmodel = \"model.glb\"\n[vehicle]\nmode = \"road\"\nmax_speed_kmh = 150\n",
            };
            foreach (string id in new[] { "house", "tower", "shop", "bench", "car" }) files[$"assets/{id}/model.glb"] = "glb";
            package = ModPackage.FromMemory("id = \"test.town\"\nname = \"Test town\"\nversion = \"1.0.0\"\n", files);
            var errors = new List<string>();
            AssetCatalog c = AssetCatalog.Build(new[] { package }, errors);
            Assert.That(errors, Is.Empty, string.Join("\n", errors));
            return c;
        }

        /// <summary>A 16 m by 30 m plot whose street is to the north (+Z).</summary>
        static Plot PlotFacingNorth() => new Plot
        {
            Area = new Rect2(new float2(0f, -15f), new float2(0f, 1f), new float2(8f, 15f)),
            Zone = 1,
            Key = 42,
        };

        [TearDown]
        public void TearDown() => AssetCatalog.Use(null);

        [Test]
        public void OnlyTheModelThatFitsGrows()
        {
            AssetCatalog c = Catalog(out ModPackage package);
            using (package)
            {
                var fits = new List<(CatalogAsset, Building)>();
                PackBuildings.Candidates(PlotFacingNorth(), Houses(), new ConstructionRules(), c.Growables, fits);
                // The tower is over the 10 m limit, the shop is for another zone.
                Assert.That(fits.ConvertAll(f => f.Item1.Definition.Id), Is.EqualTo(new[] { "house" }));

                var random = new Random(7);
                Assert.That(PackBuildings.TryPick(PlotFacingNorth(), Houses(), new ConstructionRules(), c.Growables, ref random, out Building b), Is.True);
                Assert.That(b.AssetKey, Is.EqualTo(AssetCatalog.KeyOf("test.town/house")));
                Assert.That(b.Footprint.HalfSize.x * 2f, Is.EqualTo(9f).Within(1e-4f), "true width");
                Assert.That(b.Footprint.HalfSize.y * 2f, Is.EqualTo(10f).Within(1e-4f), "true depth");
                Assert.That(b.Height, Is.EqualTo(7.5f).Within(1e-4f), "true height");
                Assert.That(b.Footprint.Forward.y, Is.EqualTo(1f).Within(1e-5f), "faces the street");
                Assert.That(b.Footprint.Centre.y, Is.EqualTo(-10f).Within(1e-4f), "its front on the 5 m setback line");
                Assert.That(b.Homes, Is.EqualTo(1));
                Assert.That(b.ParkingSurface + b.ParkingUnderground, Is.GreaterThanOrEqualTo(b.ParkingRequired));
                Assert.That(b.BasementLevels, Is.GreaterThanOrEqualTo(1));

                // Inside the side setbacks wherever it lands across the plot.
                Assert.That(math.abs(b.Footprint.Centre.x) + 4.5f, Is.LessThanOrEqualTo(8f - 3f + 1e-4f));
            }
        }

        [Test]
        public void PickingIsTheSameEveryTime()
        {
            AssetCatalog c = Catalog(out ModPackage package);
            using (package)
            {
                var r1 = new Random(99);
                var r2 = new Random(99);
                PackBuildings.TryPick(PlotFacingNorth(), Houses(), new ConstructionRules(), c.Growables, ref r1, out Building a);
                PackBuildings.TryPick(PlotFacingNorth(), Houses(), new ConstructionRules(), c.Growables, ref r2, out Building b);
                Assert.That(a.Footprint.Centre, Is.EqualTo(b.Footprint.Centre));
                Assert.That(a.StyleSeed, Is.EqualTo(b.StyleSeed));
            }
        }

        [Test]
        public void NoModelFitsATinyPlot()
        {
            AssetCatalog c = Catalog(out ModPackage package);
            using (package)
            {
                var plot = new Plot { Area = new Rect2(float2.zero, new float2(0f, 1f), new float2(6f, 12f)), Zone = 1 };
                var random = new Random(3);
                Assert.That(PackBuildings.TryPick(plot, Houses(), new ConstructionRules(), c.Growables, ref random, out _), Is.False);
            }
        }

        [Test]
        public void PropsArePlacedRemovedAndSaved()
        {
            AssetCatalog c = Catalog(out ModPackage package);
            using (package)
            {
                AssetCatalog.Use(c);
                using var world = new World("Props test");
                EntityManager em = world.EntityManager;

                var place = new PlaceAssetsCommand("test.town/bench", new[] { new float2(1.234567f, 2f), new float2(10f, 0f) }, new[] { 370.04f, -90f });
                place.Apply(em, 1);
                Assert.That(place.Placed, Is.EqualTo(2));
                List<PlacedAsset> all = PlacedAssets.All(em);
                Assert.That(all[0].Position.x, Is.EqualTo(1.23f).Within(1e-5f), "to the centimetre");
                Assert.That(all[0].Yaw, Is.EqualTo(10f).Within(1e-4f), "a tenth of a degree, 0 to 360");
                Assert.That(all[1].Yaw, Is.EqualTo(270f).Within(1e-4f));

                // Vehicles and growable buildings are not placed by hand; unknown assets neither.
                var car = new PlaceAssetsCommand("test.town/car", float2.zero, 0f);
                car.Apply(em, 2);
                Assert.That(car.Placed, Is.EqualTo(-2));
                var unknown = new PlaceAssetsCommand("test.town/nothing", float2.zero, 0f);
                unknown.Apply(em, 2);
                Assert.That(unknown.Placed, Is.EqualTo(-1));

                var sections = new SaveSection[] { new PlacedAssetSaveSection() };
                var warnings = new List<string>();
                List<SaveChunk> chunks = WorldSaver.Capture(em, sections, warnings);

                using var loaded = new World("Props loaded");
                WorldSaver.Restore(loaded.EntityManager, chunks, sections, warnings);
                Assert.That(warnings, Is.Empty, string.Join("\n", warnings));
                List<PlacedAsset> back = PlacedAssets.All(loaded.EntityManager);
                Assert.That(back.Count, Is.EqualTo(2));
                Assert.That(back[0].AssetKey, Is.EqualTo(all[0].AssetKey));
                Assert.That(back[1].Position, Is.EqualTo(all[1].Position));

                // A new prop after loading gets a new id, never a reused one.
                var more = new PlaceAssetsCommand("test.town/bench", new float2(20f, 0f), 0f);
                more.Apply(loaded.EntityManager, 3);
                Assert.That(more.FirstId, Is.EqualTo(3));

                var remove = new RemovePlacedAssetsCommand(new float2(1f, 2f), 1f);
                remove.Apply(loaded.EntityManager, 4);
                Assert.That(remove.Removed, Is.EqualTo(1));
                Assert.That(PlacedAssets.All(loaded.EntityManager).Count, Is.EqualTo(2));
            }
        }
    }
}
