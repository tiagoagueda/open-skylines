using System;
using System.IO;
using System.Text;
using NUnit.Framework;
using OpenSkylines.Core.Terrain.Import;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The real-place builder's rules (issues #527, #528, #530, #531): wrapped
    /// longitudes, which server answers are data, where the sea is, and the
    /// staging folder a map is built in.
    /// </summary>
    public class ImportRulesTests
    {
        // ---------- Longitudes (#531) ----------

        [Test]
        public void LongitudesWrapIntoOneTurn()
        {
            Assert.That(Longitudes.Wrap(351.0), Is.EqualTo(-9.0).Within(1e-9), "Lisbon after one turn of panning");
            Assert.That(Longitudes.Wrap(-9.14), Is.EqualTo(-9.14).Within(1e-9));
            Assert.That(Longitudes.Wrap(-190.0), Is.EqualTo(170.0).Within(1e-9));
            Assert.That(Longitudes.Wrap(180.0), Is.EqualTo(-180.0).Within(1e-9));
            Assert.That(Longitudes.Wrap(-180.0), Is.EqualTo(-180.0).Within(1e-9));
            Assert.That(Longitudes.Wrap(730.0), Is.EqualTo(10.0).Within(1e-9));
            Assert.That(Longitudes.Wrap(-541.0), Is.EqualTo(179.0).Within(1e-9));
            Assert.That(Longitudes.Difference(179.9, -179.9), Is.EqualTo(0.2).Within(1e-9), "east across the antimeridian");
            Assert.That(Longitudes.Difference(-179.9, 179.9), Is.EqualTo(-0.2).Within(1e-9));
        }

        [Test]
        public void ElevationTilesAreNamedByWrappedLongitudes()
        {
            Assert.That(CopernicusTileNames.Name(38, 351), Is.EqualTo("Copernicus_DSM_COG_10_N38_00_W009_00_DEM"));
            Assert.That(CopernicusTileNames.Name(-34, 151), Is.EqualTo("Copernicus_DSM_COG_10_S34_00_E151_00_DEM"));

            var lisbon = CopernicusTileNames.Covering(-9.5, 38.5, -8.5, 38.9);
            Assert.That(lisbon.Count, Is.EqualTo(2));
            Assert.That(lisbon, Has.Member("Copernicus_DSM_COG_10_N38_00_W010_00_DEM"));
            Assert.That(lisbon, Has.Member("Copernicus_DSM_COG_10_N38_00_W009_00_DEM"));

            // Lisbon given a turn east of itself takes the same tiles.
            var turned = CopernicusTileNames.Covering(350.5, 38.5, 351.5, 38.9);
            Assert.That(turned, Is.EqualTo(lisbon));

            // Fiji, across 180 degrees.
            var fiji = CopernicusTileNames.Covering(179.5, -17.2, 180.5, -16.8);
            Assert.That(fiji, Has.Member("Copernicus_DSM_COG_10_S18_00_E179_00_DEM"));
            Assert.That(fiji, Has.Member("Copernicus_DSM_COG_10_S18_00_W180_00_DEM"));
            Assert.That(fiji, Has.No.Member("Copernicus_DSM_COG_10_S18_00_E180_00_DEM"));
        }

        // ---------- Server answers (#527) ----------

        const string CompleteOsm = "<?xml version=\"1.0\"?>\n<osm version=\"0.6\">\n<way id=\"1\"/>\n</osm>\n";

        [Test]
        public void OverpassAnswersCutShortOrEndingInAnErrorAreRefused()
        {
            Assert.That(DownloadChecks.OverpassProblem(CompleteOsm), Is.Null);
            Assert.That(DownloadChecks.OverpassProblem("<osm>\n<remark> runtime remark: Timeout is ignored </remark>\n</osm>"), Is.Null,
                "a remark that is not an error");
            Assert.That(DownloadChecks.OverpassProblem(
                    "<osm>\n<way id=\"1\"/>\n<remark> runtime error: Query timed out in \"query\" at line 1 after 301 seconds. </remark>\n</osm>"),
                Does.Contain("timed out"));
            Assert.That(DownloadChecks.OverpassProblem("<osm>\n<way id=\"1\"/>\n<way id="), Is.Not.Null, "cut short");
            Assert.That(DownloadChecks.OverpassProblem(""), Is.Not.Null);
            Assert.That(DownloadChecks.OverpassProblem("<html><body>502 Bad Gateway</body></html>"), Is.Not.Null);
        }

        [Test]
        public void AnOverpassFileIsJudgedByItsEnd()
        {
            string path = Path.Combine(Path.GetTempPath(), "os_overpass_" + Guid.NewGuid().ToString("N") + ".osm");
            try
            {
                var text = new StringBuilder("<osm>\n");
                for (int i = 0; i < 5000; i++) text.Append("<node id=\"").Append(i).Append("\" lat=\"38.7\" lon=\"-9.1\"/>\n");
                File.WriteAllText(path, text + "</osm>\n");
                Assert.That(DownloadChecks.OverpassFileProblem(path), Is.Null);
                File.WriteAllText(path, text + "<remark> runtime error: Query run out of memory using about 2048 MB of RAM. </remark>\n</osm>\n");
                Assert.That(DownloadChecks.OverpassFileProblem(path), Does.Contain("out of memory"));
                File.WriteAllText(path, text.ToString());
                Assert.That(DownloadChecks.OverpassFileProblem(path), Is.Not.Null);
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
        }

        [Test]
        public void OnlyTiffsAreKeptAsElevationTiles()
        {
            Assert.That(DownloadChecks.IsTiff(new byte[] { (byte)'I', (byte)'I', 42, 0 }, 4), Is.True);
            Assert.That(DownloadChecks.IsTiff(new byte[] { (byte)'M', (byte)'M', 0, 42 }, 4), Is.True);
            Assert.That(DownloadChecks.IsTiff(new byte[] { (byte)'I', (byte)'I', 43, 0 }, 4), Is.True, "BigTIFF");
            Assert.That(DownloadChecks.IsTiff(Encoding.ASCII.GetBytes("<?xml"), 5), Is.False);
            Assert.That(DownloadChecks.IsTiff(Encoding.ASCII.GetBytes("<html>"), 6), Is.False);
            Assert.That(DownloadChecks.IsTiff(new byte[] { (byte)'I', (byte)'I' }, 2), Is.False);
        }

        [Test]
        public void OnlyS3ItselfCanSayATileIsMissing()
        {
            const string denied = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<Error><Code>AccessDenied</Code><Message>Access Denied</Message></Error>";
            const string noKey = "<Error><Code>NoSuchKey</Code><Message>The specified key does not exist.</Message></Error>";
            Assert.That(DownloadChecks.IsS3Missing(403, denied), Is.True);
            Assert.That(DownloadChecks.IsS3Missing(404, noKey), Is.True);
            Assert.That(DownloadChecks.IsS3Missing(403, "<html><body>Blocked by your network administrator</body></html>"), Is.False, "a proxy");
            Assert.That(DownloadChecks.IsS3Missing(404, ""), Is.False);
            Assert.That(DownloadChecks.IsS3Missing(200, denied), Is.False);
            Assert.That(DownloadChecks.IsS3Missing(500, denied), Is.False);
        }

        [Test]
        public void AMissingTileIsAskedForAgainAfterAWhile()
        {
            var now = new DateTime(2026, 11, 28, 12, 0, 0, DateTimeKind.Utc);
            Assert.That(DownloadChecks.MissingMarkerExpired(now.AddDays(-1), now), Is.False);
            Assert.That(DownloadChecks.MissingMarkerExpired(now.AddDays(-DownloadChecks.MissingMarkerDays - 1), now), Is.True);
            Assert.That(DownloadChecks.MissingMarkerExpired(now.AddDays(10), now), Is.True, "a clock that was wrong");
        }

        [Test]
        public void CadastreErrorPagesAreNotFeatureCollections()
        {
            Assert.That(DownloadChecks.IsFeatureCollection("{\"type\":\"FeatureCollection\",\"features\":[]}"), Is.True, "an empty answer is an answer");
            Assert.That(DownloadChecks.IsFeatureCollection("{\"type\":\"FeatureCollection\",\"features\":[{\"type\":\"Feature\"}]}"), Is.True);
            Assert.That(DownloadChecks.IsFeatureCollection("{\"error\":{\"code\":500,\"message\":\"Unable to complete operation.\"}}"), Is.False);
            Assert.That(DownloadChecks.IsFeatureCollection("<html><body>Service unavailable</body></html>"), Is.False);
            Assert.That(DownloadChecks.IsFeatureCollection("{\"type\":\"FeatureCollection\",\"features\":[{\"type\":"), Is.False, "cut short");
            Assert.That(DownloadChecks.IsFeatureCollection(""), Is.False);
        }

        // ---------- The sea (#528) ----------

        const float N = float.NaN;

        /// <summary>A grid of samples from its rows, row 0 first.</summary>
        static float[] Grid(params float[][] rows)
        {
            int w = rows[0].Length;
            var g = new float[w * rows.Length];
            for (int j = 0; j < rows.Length; j++)
                for (int i = 0; i < w; i++)
                    g[j * w + i] = rows[j][i];
            return g;
        }

        [Test]
        public void AnInlandDepressionStaysDry()
        {
            // The sea (0 m) along the west edge, a coast, and a basin far below sea level inland (Death Valley, the Dead Sea shore).
            float[] g = Grid(
                new[] { 0f, 0f, 5f, 20f, 20f, 20f, 20f },
                new[] { 0f, 0f, 5f, 20f, -50f, -80f, 20f },
                new[] { 0f, 0f, 5f, 20f, -60f, -86f, 20f },
                new[] { 0f, 0f, 5f, 20f, 0f, 0.2f, 20f },
                new[] { 0f, 0f, 5f, 20f, 20f, 20f, 20f });
            bool[] sea = SeaRule.Flood(g, 7, 5, 0.3f);
            Assert.That(sea[1 * 7 + 0], Is.True, "the sea");
            Assert.That(sea[2 * 7 + 1], Is.True, "the sea");
            Assert.That(sea[1 * 7 + 2], Is.False, "the coast");
            Assert.That(sea[2 * 7 + 5], Is.False, "-86 m inland");
            Assert.That(sea[1 * 7 + 4], Is.False, "-50 m inland");
            Assert.That(sea[3 * 7 + 4], Is.False, "flat 0 m ground in the hollow, not joined to the sea");
            Assert.That(sea[3 * 7 + 5], Is.False);
        }

        [Test]
        public void APolderBehindTheShoreIsLandBelowSeaLevel()
        {
            // Sea, a dyke, a polder at -4 m; and on the second row the polder touches the sea with no dyke at all.
            float[] g = Grid(
                new[] { 0f, 0f, 6f, -4f, -4f, -4f, 3f },
                new[] { 0f, 0f, -4f, -4f, -4f, -4f, 3f },
                new[] { 0f, 0f, 6f, -4f, -4f, -4f, 3f });
            bool[] sea = SeaRule.Flood(g, 7, 3, 0.3f);
            Assert.That(sea[0], Is.True);
            for (int i = 2; i <= 5; i++)
            {
                Assert.That(sea[1 * 7 + i], Is.False, $"the polder at column {i}");
            }

            // A sample in the polder right beside the sea counts as sea (the shore is fuzzy at the grid's spacing); one further in does not.
            Assert.That(SeaRule.Reaches(sea, 7, 3, 1.5, 1.0), Is.True);
            Assert.That(SeaRule.Reaches(sea, 7, 3, 3.5, 1.0), Is.False);
        }

        [Test]
        public void NoDataIsTheSeaAndCarriesItInland()
        {
            // No tile over the open sea in the east; flat 0 m ground joins it inside the map (a lagoon) but not across a ridge.
            float[] g = Grid(
                new[] { 10f, 10f, 10f, 10f, 10f, N },
                new[] { 10f, 0f, 10f, 0.1f, 0f, N },
                new[] { 10f, 0f, 10f, 0f, 10f, N },
                new[] { 10f, 10f, 10f, 10f, 10f, 10f });
            bool[] sea = SeaRule.Flood(g, 6, 4, 0.3f);
            Assert.That(sea[1 * 6 + 5], Is.True, "no data");
            Assert.That(sea[1 * 6 + 4], Is.True, "the lagoon's mouth");
            Assert.That(sea[1 * 6 + 3], Is.True);
            Assert.That(sea[2 * 6 + 3], Is.True);
            Assert.That(sea[1 * 6 + 1], Is.False, "a 0 m hollow behind the ridge");
            Assert.That(sea[2 * 6 + 1], Is.False);
        }

        // ---------- Staging a build (#530) ----------

        [Test]
        public void AMapIsMovedIntoPlaceOnlyWhenComplete()
        {
            string maps = Path.Combine(Path.GetTempPath(), "os_maps_" + Guid.NewGuid().ToString("N"));
            try
            {
                string output = Path.Combine(maps, "Lisboa");
                string staging = MapBuildFolder.Begin(output);
                Assert.That(Path.GetDirectoryName(Path.GetDirectoryName(staging)), Is.EqualTo(Path.GetFullPath(maps)));
                File.WriteAllText(Path.Combine(staging, MapBuildFolder.MapFileName), "{}");
                Directory.CreateDirectory(Path.Combine(staging, "layer0"));
                File.WriteAllText(Path.Combine(staging, "layer0", "t.bin"), "tile");

                // Half-way, the maps folder holds no map: the staging folder has no map.json of its own.
                Assert.That(Directory.Exists(output), Is.False);
                foreach (string folder in Directory.GetDirectories(maps))
                {
                    Assert.That(File.Exists(Path.Combine(folder, MapBuildFolder.MapFileName)), Is.False, folder);
                }

                MapBuildFolder.Commit(staging, output);
                Assert.That(File.Exists(Path.Combine(output, MapBuildFolder.MapFileName)), Is.True);
                Assert.That(File.ReadAllText(Path.Combine(output, "layer0", "t.bin")), Is.EqualTo("tile"));
                Assert.That(Directory.Exists(staging), Is.False);
            }
            finally
            {
                if (Directory.Exists(maps)) Directory.Delete(maps, true);
            }
        }

        [Test]
        public void ARebuildKeepsThePlayersOwnFilesAndAFailedOneLeavesNoMap()
        {
            string maps = Path.Combine(Path.GetTempPath(), "os_maps_" + Guid.NewGuid().ToString("N"));
            try
            {
                string output = Path.Combine(maps, "Porto");
                Directory.CreateDirectory(Path.Combine(output, "gtfs"));
                File.WriteAllText(Path.Combine(output, "gtfs", "feed.zip"), "the player's feed");
                File.WriteAllText(Path.Combine(output, "streets.bin"), "old");

                // A failed build: nothing in the map folder changes, and it is still no map.
                string failed = MapBuildFolder.Begin(output);
                File.WriteAllText(Path.Combine(failed, MapBuildFolder.MapFileName), "{}");
                MapBuildFolder.Abandon(failed);
                Assert.That(File.Exists(Path.Combine(output, MapBuildFolder.MapFileName)), Is.False);
                Assert.That(Directory.Exists(failed), Is.False);

                string staging = MapBuildFolder.Begin(output);
                File.WriteAllText(Path.Combine(staging, "streets.bin"), "new");
                File.WriteAllText(Path.Combine(staging, MapBuildFolder.MapFileName), "{}");
                MapBuildFolder.Commit(staging, output);
                Assert.That(File.ReadAllText(Path.Combine(output, "streets.bin")), Is.EqualTo("new"));
                Assert.That(File.ReadAllText(Path.Combine(output, "gtfs", "feed.zip")), Is.EqualTo("the player's feed"));
                Assert.That(File.Exists(Path.Combine(output, MapBuildFolder.MapFileName)), Is.True);
            }
            finally
            {
                if (Directory.Exists(maps)) Directory.Delete(maps, true);
            }
        }
    }
}
