using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Parks and leisure areas (issue #294): what leisure coverage adds to
    /// quality of life and health, parks counting as green space, and the
    /// base package's park service types and their models. The Lua file
    /// itself is loaded in ParksServiceContentTests (Unity only).
    /// </summary>
    public class ParksServiceTests
    {
        const string Parks = "core.europe-parks";

        static string PackageFolder()
        {
            foreach (string start in new[] { TestContext.CurrentContext.TestDirectory, Directory.GetCurrentDirectory() })
            {
                for (string d = Path.GetFullPath(start); d != null; d = Path.GetDirectoryName(d))
                {
                    string candidate = Path.Combine(d, "Assets", "StreamingAssets", "Packages", Parks);
                    if (Directory.Exists(candidate)) return candidate;
                }
            }

            Assert.Fail($"{Parks} not found");
            return null;
        }

        [Test]
        public void LeisureAddsAShareToQualityAndHealth()
        {
            Assert.That(LeisureEffects.QualityBonus(0), Is.EqualTo(0));
            Assert.That(LeisureEffects.HealthBonus(0), Is.EqualTo(0));
            Assert.That(LeisureEffects.QualityBonus(70), Is.EqualTo(7));
            Assert.That(LeisureEffects.HealthBonus(70), Is.EqualTo(10));
            Assert.That(LeisureEffects.QualityBonus(100), Is.EqualTo(10));
            Assert.That(LeisureEffects.HealthBonus(100), Is.EqualTo(15));
            Assert.That(LeisureEffects.QualityBonus(500), Is.EqualTo(10), "points are capped at 100");
            Assert.That(LeisureEffects.HealthBonus(-5), Is.EqualTo(0));
        }

        [Test]
        public void ParkTypesServeLeisureFromTheCoverage()
        {
            var r = new ServiceRegistry();
            r.Register(new ServiceCategory("parks", "Parks and leisure"));
            r.Register(new ServiceType
            {
                Id = "parks.small", Name = "Small park", CategoryId = "parks", Capacity = 100, Staff = 1, RangeMetres = 500,
                Effects = { new ServiceEffect(ServiceEffects.Leisure, 40), new ServiceEffect(ServiceEffects.Quality, 6), new ServiceEffect(ServiceEffects.GreenSpace, 85) },
            });
            var points = new List<ServicePoint> { new ServicePoint { Id = 1, TypeKey = r.Find("parks.small").Key, X = 0, Z = 0, StaffingBp = 10_000, Open = true } };
            var sites = new List<ServiceSite> { new ServiceSite { Key = ServiceSite.KeyOf(100, 0), X = 100, Z = 0, Residents = 4, Households = 1 } };
            ServiceCoverageMap map = ServiceCoverageMap.Assign(r, sites, points);

            Assert.That(map.TryServing(100, 0, ServiceEffects.Leisure, out ServicePoint park), Is.True, "leisure trips go to the park");
            Assert.That(park.Id, Is.EqualTo(1));
            Assert.That(map.Score(100, 0, ServiceEffects.Leisure), Is.EqualTo(40));
            Assert.That(r.Find("parks.small").PointsOf(ServiceEffects.GreenSpace), Is.EqualTo(85));
        }

        [Test]
        public void AParkCountsAsGreenSpaceByItsDeclaredShare()
        {
            var set = new NumberLayerSet(0f, 0f, 1000f, 1000f, 8f);
            NumberLayer trees = GreenCover.TreeCover(set);
            NumberLayer green = GreenCover.GreenSpace(set);
            // A paved 40 x 32 m square: as a prop it is not green at all.
            var square = new AssetDefinition { Id = "town-square", Type = BuildingType.Prop, WidthMetres = 40, DepthMetres = 32, Icon = "layout-grid" };
            Assert.That(GreenCover.ServiceSource(square, 504, 504, 0f, 0), Is.Null);

            GreenCover.Source? park = GreenCover.ServiceSource(square, 504, 504, 0f, 85);
            Assert.That(park.HasValue, Is.True);
            GreenCover.Rebuild(trees, green, null, new[] { park.Value });
            Assert.That(green.Sample(504, 504), Is.EqualTo(0.85f).Within(0.01f), "inside the park");
            Assert.That(green.Sample(800, 800), Is.EqualTo(0f), "away from it");
            Assert.That(trees.Sample(504, 504), Is.EqualTo(0f), "grass, not canopy");

            // A type that declares no green space counts as its asset would placed as a prop.
            var playground = new AssetDefinition { Id = "playground", Type = BuildingType.Prop, WidthMetres = 20, DepthMetres = 15, Icon = "baby" };
            Assert.That(GreenCover.ServiceSource(playground, 0, 0, 0f, 0)?.Share, Is.EqualTo(0.3f));
        }

        [Test]
        public void TheParksPackageDeclaresItsServicesAndHasTheirModels()
        {
            string folder = PackageFolder();
            using ModPackage package = ModPackage.Open(folder);
            Assert.That(package.Manifest.Raw.TryGetValue("services", out object files), Is.True, "the manifest lists services/parks.lua");
            Assert.That(((IList<object>)files).Cast<string>(), Has.Member("services/parks.lua"));
            Assert.That(package.Exists("services/parks.lua"), Is.True);

            string lua = package.ReadText("services/parks.lua");
            var ids = Regex.Matches(lua, "id = \"(parks\\.[a-z-]+)\"").Cast<Match>().Select(m => m.Groups[1].Value).ToList();
            Assert.That(ids, Is.EquivalentTo(new[] { "parks.playground", "parks.small", "parks.plaza", "parks.large" }));

            var assets = new List<string>();
            Dictionary<string, AssetDefinition> defs = AssetDefinition.ReadAll(package, new List<string>()).ToDictionary(a => a.Id);
            foreach (Match m in Regex.Matches(lua, "\"core\\.europe-parks/([a-z-]+)\""))
            {
                string id = m.Groups[1].Value;
                assets.Add(id);
                Assert.That(defs.ContainsKey(id), Is.True, $"{id} is in the package");
            }

            Assert.That(assets, Is.EquivalentTo(new[] { "playground", "pocket-park", "town-square", "town-park" }));
            Assert.That(defs["pocket-park"].WidthMetres, Is.EqualTo(30.0).Within(0.1));
            Assert.That(defs["town-square"].WidthMetres, Is.EqualTo(40.0).Within(0.1));
            Assert.That(defs["town-park"].WidthMetres, Is.EqualTo(120.0).Within(0.1));
            Assert.That(defs["town-park"].DepthMetres, Is.EqualTo(90.0).Within(0.1));
            Assert.That(GreenCover.IsTree(defs["pocket-park"]), Is.False, "a whole park is not a tree");
            Assert.That(GreenCover.IsTree(defs["town-park"]), Is.False);
        }
    }
}
