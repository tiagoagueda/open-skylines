using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using NUnit.Framework;
using OpenSkylines.Core.Terrain.Import;

namespace OpenSkylines.Tests
{
    /// <summary>Real plots from OSM and cadastre data (Core.Terrain.Import.RealPlots, issue #261).</summary>
    public class RealPlotsTests
    {
        const double Lat0 = 38.72, Lon0 = -9.14;

        static double Lat(double z) => Lat0 + z / OsmBuildings.MetresPerDegree;
        static double Lon(double x) => Lon0 + x / (OsmBuildings.MetresPerDegree * Math.Cos(Lat0 * Math.PI / 180.0));

        /// <summary>The corners of an axis-aligned rectangle in map metres, closed, as longitude/latitude.</summary>
        static (double lon, double lat)[] Box(double x0, double z0, double x1, double z1) => new[]
        {
            (Lon(x0), Lat(z0)), (Lon(x1), Lat(z0)), (Lon(x1), Lat(z1)), (Lon(x0), Lat(z1)), (Lon(x0), Lat(z0)),
        };

        static string Way(long id, string tags, params (double lon, double lat)[] nodes)
        {
            var sb = new StringBuilder($"<way id=\"{id}\">");
            foreach ((double lon, double lat) in nodes) sb.Append(string.Format(CultureInfo.InvariantCulture, "<nd lat=\"{0:R}\" lon=\"{1:R}\"/>", lat, lon));
            return sb.Append(tags).Append("</way>").ToString();
        }

        static Dictionary<long, RealPlot> ReadOsm(string ways)
        {
            var found = new Dictionary<long, RealPlot>();
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes("<osm>" + ways + "</osm>"));
            RealPlots.ReadOsm(stream, Lat0, Lon0, -1000f, -1000f, 1000f, 1000f, found);
            return found;
        }

        static string Ring((double lon, double lat)[] nodes, bool latFirst = false)
        {
            var parts = new List<string>();
            foreach ((double lon, double lat) in nodes)
                parts.Add(string.Format(CultureInfo.InvariantCulture, "[{0:R},{1:R}]", latFirst ? lat : lon, latFirst ? lon : lat));
            return "[" + string.Join(",", parts) + "]";
        }

        [Test]
        public void OsmParcelsAreReadAsRectanglesOfTheirArea()
        {
            Dictionary<long, RealPlot> found = ReadOsm(
                Way(11, "<tag k=\"place\" v=\"plot\"/>", Box(0, 0, 15, 30)) +
                Way(12, "<tag k=\"boundary\" v=\"lot\"/>", Box(20, 0, 32, 25)) +
                Way(13, "<tag k=\"building\" v=\"yes\"/>", Box(40, 0, 50, 10)) +
                Way(14, "<tag k=\"place\" v=\"plot\"/>", Box(60, 0, 63, 5)) +
                Way(15, "<tag k=\"place\" v=\"plot\"/>", Box(5000, 0, 5015, 30)));

            Assert.That(found.Keys, Is.EquivalentTo(new long[] { 11, 12 }), "buildings, slivers under 20 m² and parcels off the map are left out");
            RealPlot p = found[11];
            Assert.That(p.Source, Is.EqualTo(RealPlotSource.OpenStreetMap));
            Assert.That(p.Area, Is.EqualTo(450f).Within(2f));
            Assert.That(p.CentreX, Is.EqualTo(7.5f).Within(0.1f));
            Assert.That(p.CentreZ, Is.EqualTo(15f).Within(0.1f));
            Assert.That(p.HalfWidth, Is.EqualTo(15f).Within(0.1f), "the longer side");
            Assert.That(p.HalfDepth, Is.EqualTo(7.5f).Within(0.1f));
            Assert.That(p.Ring.Length, Is.EqualTo(10));
        }

        [Test]
        public void CadastreGeoJsonIsReadEitherAxisOrderAndTheLargestPartOfAMultiPolygon()
        {
            string json = "{\"type\":\"FeatureCollection\",\"features\":[" +
                          "{\"type\":\"Feature\",\"properties\":{\"idu\":\"750560000AB0012\"},\"geometry\":{\"type\":\"Polygon\",\"coordinates\":[" + Ring(Box(0, 0, 12, 24)) + "]}}," +
                          "{\"type\":\"Feature\",\"id\":\"CP.1234\",\"properties\":{},\"geometry\":{\"type\":\"Polygon\",\"coordinates\":[" + Ring(Box(20, 0, 30, 20), true) + "]}}," +
                          "{\"type\":\"Feature\",\"properties\":{\"nationalCadastralReference\":\"AB-9\"},\"geometry\":{\"type\":\"MultiPolygon\",\"coordinates\":[[" +
                          Ring(Box(40, 0, 45, 6)) + "],[" + Ring(Box(50, 0, 70, 30)) + "]]}}," +
                          "{\"type\":\"Feature\",\"properties\":{\"idu\":\"field\"},\"geometry\":{\"type\":\"Polygon\",\"coordinates\":[" + Ring(Box(0, 100, 200, 300)) + "]}}" +
                          "]}";
            var found = new Dictionary<long, RealPlot>();
            RealPlots.ReadGeoJson(json, Lat0, Lon0, -1000f, -1000f, 1000f, 1000f, found);

            Assert.That(found.Count, Is.EqualTo(3), "a 4 ha field is left to generated plots");
            RealPlot first = found[RealPlots.IdOf("750560000AB0012")];
            Assert.That(first.Source, Is.EqualTo(RealPlotSource.Cadastre));
            Assert.That(first.Area, Is.EqualTo(288f).Within(2f));
            RealPlot swapped = found[RealPlots.IdOf("CP.1234")];
            Assert.That(swapped.CentreX, Is.EqualTo(25f).Within(0.1f), "latitude-first coordinates are turned round");
            Assert.That(swapped.CentreZ, Is.EqualTo(10f).Within(0.1f));
            RealPlot multi = found[RealPlots.IdOf("AB-9")];
            Assert.That(multi.Area, Is.EqualTo(600f).Within(3f), "the largest part");
            Assert.That(multi.CentreX, Is.EqualTo(60f).Within(0.1f));
        }

        [Test]
        public void CadastreWinsOverOsmWhereBothHaveAParcel()
        {
            Dictionary<long, RealPlot> osm = ReadOsm(
                Way(1, "<tag k=\"place\" v=\"plot\"/>", Box(1, 1, 11, 21)) +
                Way(2, "<tag k=\"place\" v=\"plot\"/>", Box(100, 0, 112, 25)));
            var cadastre = new Dictionary<long, RealPlot>();
            RealPlots.ReadGeoJson("{\"features\":[{\"properties\":{\"idu\":\"A\"},\"geometry\":{\"type\":\"Polygon\",\"coordinates\":[" + Ring(Box(0, 0, 12, 24)) + "]}}]}",
                Lat0, Lon0, -1000f, -1000f, 1000f, 1000f, cadastre);

            List<RealPlot> all = RealPlots.Combine(osm.Values, cadastre.Values);
            Assert.That(all.Count, Is.EqualTo(2));
            Assert.That(all.Exists(p => p.Source == RealPlotSource.Cadastre), Is.True);
            Assert.That(all.Exists(p => p.Source == RealPlotSource.OpenStreetMap && p.Id == 2), Is.True, "OSM fills in where the cadastre has nothing");
            for (int i = 1; i < all.Count; i++) Assert.That(all[i].PlotKey, Is.GreaterThan(all[i - 1].PlotKey), "key order");
        }

        [Test]
        public void PlotsFileKeepsParcelsAndAttributions()
        {
            string folder = Path.Combine(Path.GetTempPath(), "os-realplots-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                string osm = Path.Combine(folder, "a.osm");
                File.WriteAllText(osm, "<osm>" + Way(7, "<tag k=\"place\" v=\"plot\"/>", Box(0, 0, 15, 30)) + "</osm>");
                string json = Path.Combine(folder, "b.json");
                File.WriteAllText(json, "{\"features\":[{\"properties\":{\"idu\":\"B\"},\"geometry\":{\"type\":\"Polygon\",\"coordinates\":[" + Ring(Box(50, 0, 62, 24)) + "]}}]}");
                int count = RealPlots.Convert(new[] { osm, json }, folder, Lat0, Lon0, -1000f, -1000f, 1000f, 1000f, new[] { "Plots: test cadastre." });
                Assert.That(count, Is.EqualTo(2));

                List<RealPlot> loaded = RealPlots.Load(folder, out List<string> attributions);
                Assert.That(loaded.Count, Is.EqualTo(2));
                Assert.That(attributions, Has.Member(RealPlots.OsmAttribution));
                Assert.That(attributions, Has.Member("Plots: test cadastre."));
                RealPlot p = loaded.Find(x => x.Id == 7);
                Assert.That(p.HalfWidth, Is.EqualTo(15f).Within(0.1f));
                Assert.That(p.Ring.Length, Is.EqualTo(10));
                Assert.That(RealPlots.Load(Path.Combine(folder, "none")), Is.Empty, "a map without plots has none");
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        [Test]
        public void PlotKeysNameTheParcelAndDifferFromOtherKeys()
        {
            ulong osm = RealPlots.PlotKeyOf(RealPlotSource.OpenStreetMap, 123456789L);
            ulong cadastre = RealPlots.PlotKeyOf(RealPlotSource.Cadastre, 123456789L);
            Assert.That(osm, Is.Not.EqualTo(cadastre));
            Assert.That(RealPlots.TryParseKey(cadastre, out RealPlotSource source, out long id), Is.True);
            Assert.That(source, Is.EqualTo(RealPlotSource.Cadastre));
            Assert.That(id, Is.EqualTo(123456789L));
            Assert.That(OsmBuildings.TryIdOf(osm, out _), Is.False, "not taken for an OSM building's key");
            Assert.That(RealPlots.TryParseKey(OsmBuildings.PlotKeyOf(5), out _, out _), Is.False);
            Assert.That(RealPlots.IdOf("x"), Is.EqualTo(RealPlots.IdOf("x")));
            Assert.That(RealPlots.IdOf("x"), Is.Not.EqualTo(RealPlots.IdOf("y")));
        }

        [Test]
        public void CadastresAreChosenByPlaceAndAskedForBySquareAndPage()
        {
            Assert.That(RealPlots.CadastresFor(38.72, -9.14).ConvertAll(s => s.Id), Is.EqualTo(new List<string> { "pt-dgt" }));
            Assert.That(RealPlots.CadastresFor(48.86, 2.35).ConvertAll(s => s.Id), Is.EqualTo(new List<string> { "fr-pci" }));
            Assert.That(RealPlots.CadastresFor(52.52, 13.40), Is.Empty);

            CadastreSource france = RealPlots.Cadastres[0];
            string url = france.Url(2.35, 48.86, 2.36, 48.87, 2);
            Assert.That(url, Does.Contain("_start=2000"));
            Assert.That(url, Does.Contain("_limit=1000"));
            Assert.That(url, Does.Contain(Uri.EscapeDataString("\"Polygon\"")));
            Assert.That(RealPlots.Tiles(2.351, 48.861, 2.369, 48.869, 0.01).Count, Is.EqualTo(2));
            Assert.That(RealPlots.FeatureCount("{\"features\":[{},{}]}"), Is.EqualTo(2));
            Assert.That(RealPlots.FeatureCount("<html>busy</html>"), Is.EqualTo(0));
        }

        /// <summary>
        /// DGT's live WFS as tried on 28 November 2026 (issue #588): host snicws,
        /// layer inspire:cadastralparcel, lower-case properties and a numeric
        /// "id" beside the parcel's reference, which must win.
        /// </summary>
        [Test]
        public void ThePortugueseCadastreIsAskedForAsDgtServesIt()
        {
            CadastreSource portugal = RealPlots.CadastresFor(38.57, -7.91)[0];
            string url = portugal.Url(-7.92, 38.56, -7.91, 38.57, 0);
            Assert.That(url, Does.StartWith("https://snicws.dgterritorio.gov.pt/geoserver/inspire/ows?"));
            Assert.That(url, Does.Contain("typeNames=inspire:cadastralparcel"));
            Assert.That(portugal.Attribution, Does.Contain("Carta Cadastral Digital"));

            string json = "{\"type\":\"FeatureCollection\",\"features\":[{\"type\":\"Feature\",\"id\":\"cadastralparcel.1325296818\"," +
                          "\"properties\":{\"inspireid\":\"PT.DGT.CP.AAA000912868\",\"nationalcadastralreference\":\"AAA000912868\",\"id\":1325296818}," +
                          "\"geometry\":{\"type\":\"MultiPolygon\",\"coordinates\":[[" + Ring(Box(0, 0, 20, 30)) + "]]}}]}";
            var found = new Dictionary<long, RealPlot>();
            RealPlots.ReadGeoJson(json, Lat0, Lon0, -1000f, -1000f, 1000f, 1000f, found, portugal.IdProperties);
            Assert.That(found.Keys, Has.Member(RealPlots.IdOf("AAA000912868")));
        }
    }
}
