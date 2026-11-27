using System;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using OpenSkylines.Core.Territory;

namespace OpenSkylines.Tests
{
    /// <summary>Municipal boundaries: the default territory of invented maps and reading OpenStreetMap's (Unity-free; also run in .NET).</summary>
    public class TerritorySetTests
    {
        // A flat projection for tests: 1 degree = 1000 m, centred on (0, 0).
        static BoundaryPoint Project(double lon, double lat) => new BoundaryPoint(lon * 1000.0, lat * 1000.0);

        [Test]
        public void WholeMapIsGovernedEverywhere()
        {
            TerritorySet whole = TerritorySet.Whole();
            Assert.That(whole.ValueAt(1e6, -1e6), Is.EqualTo(TerritorySet.Governed));
            var cells = new byte[4];
            whole.Fill(cells, 2, 2, 0, 0, 16);
            Assert.That(cells.All(c => c == TerritorySet.Governed), Is.True);
            Assert.That(whole.HasShapes, Is.False);
        }

        [Test]
        public void DefaultTerritoryLeavesNeighboursAround()
        {
            TerritorySet set = TerritorySet.Default(10_000, 6_000);
            Assert.That(set.Kind, Is.EqualTo(TerritoryKind.Default));
            Assert.That(set.Count, Is.EqualTo(5));
            Assert.That(set.HasShapes, Is.True);

            double margin = TerritorySet.DefaultMargin(10_000, 6_000);
            Assert.That(margin, Is.EqualTo(900).Within(1e-9));
            Assert.That(set.ValueAt(0, 0), Is.EqualTo(TerritorySet.Governed));
            Assert.That(set.ValueAt(4_000, 0), Is.EqualTo(TerritorySet.Governed));
            Assert.That(set.ValueAt(0, 2_950), Is.EqualTo(2), "north");
            Assert.That(set.ValueAt(4_990, 0), Is.EqualTo(3), "east");
            Assert.That(set.ValueAt(0, -2_950), Is.EqualTo(4), "south");
            Assert.That(set.ValueAt(-4_990, 0), Is.EqualTo(5), "west");

            // Same size, same territory: nothing needs storing.
            TerritorySet again = TerritorySet.Default(10_000, 6_000);
            for (double x = -5_000; x <= 5_000; x += 370)
                for (double z = -3_000; z <= 3_000; z += 290)
                    Assert.That(again.ValueAt(x, z), Is.EqualTo(set.ValueAt(x, z)));
        }

        [Test]
        public void FillAgreesWithPointTests()
        {
            TerritorySet set = TerritorySet.Default(4_000, 4_000);
            const int n = 64;
            const double step = 4_000.0 / (n - 1);
            // Offsets that keep every sample off the wedges' diagonals.
            double x0 = -2_000 + 0.37 * step, z0 = -2_000 + 0.11 * step;
            var cells = new byte[n * n];
            set.Fill(cells, n, n, x0, z0, step);
            int differ = 0;
            for (int j = 0; j < n; j++)
                for (int i = 0; i < n; i++)
                    if (cells[j * n + i] != set.ValueAt(x0 + i * step, z0 + j * step)) differ++;
            Assert.That(differ, Is.LessThanOrEqualTo(n / 8), "only cells right on an edge may differ");
            Assert.That(cells.Count(c => c == TerritorySet.Governed), Is.GreaterThan(n * n / 3));
            Assert.That(cells.Count(c => c == TerritorySet.Outside), Is.EqualTo(0), "the neighbours cover the rest");
        }

        [Test]
        public void SmallMapsKeepMostOfTheirLand()
        {
            double margin = TerritorySet.DefaultMargin(1_000, 1_000);
            Assert.That(margin, Is.EqualTo(250).Within(1e-9));
            Assert.That(TerritorySet.DefaultMargin(200_000, 200_000), Is.EqualTo(4_000).Within(1e-9));
        }

        [Test]
        public void CountriesHaveTheirMunicipalLevel()
        {
            Assert.That(AdminBoundaries.MunicipalityLevel("PT"), Is.EqualTo(7));
            Assert.That(AdminBoundaries.MunicipalityLevel("fr"), Is.EqualTo(8));
            Assert.That(AdminBoundaries.MunicipalityLevel(null), Is.EqualTo(AdminBoundaries.DefaultLevel));
            Assert.That(AdminBoundaries.MunicipalityLevel("ZZ"), Is.EqualTo(AdminBoundaries.DefaultLevel));
            string q = AdminBoundaries.OverpassQuery(-9.3, 38.6, -9.0, 38.8, 38.72, -9.14);
            Assert.That(q, Does.Contain("is_in(38.72,-9.14)"));
            Assert.That(q, Does.Contain("(38.6,-9.3,38.8,-9)"));
            Assert.That(q, Does.Contain("^(7|8)$"));
        }

        [Test]
        public void JoinsWaysEitherWayRound()
        {
            var ways = new[]
            {
                new[] { (0.0, 0.0), (1.0, 0.0) }.ToList(),
                new[] { (1.0, 1.0), (1.0, 0.0) }.ToList(), // reversed
                new[] { (1.0, 1.0), (0.0, 1.0), (0.0, 0.0) }.ToList(),
            };
            var rings = AdminBoundaries.JoinRings(ways);
            Assert.That(rings.Count, Is.EqualTo(1));
            Assert.That(rings[0].Count, Is.EqualTo(5));
            Assert.That(rings[0][0], Is.EqualTo(rings[0][4]));
        }

        // Three concelhos side by side (level 7), one freguesia (level 8) inside the middle one, and Portugal (tags only).
        static string Osm(string country = "PT") =>
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?><osm version=\"0.6\">" +
            (country == null ? "" :
                "<relation id=\"295480\"><tag k=\"boundary\" v=\"administrative\"/><tag k=\"admin_level\" v=\"2\"/>" +
                $"<tag k=\"ISO3166-1:alpha2\" v=\"{country}\"/><tag k=\"name\" v=\"Portugal\"/></relation>") +
            Square(30, 7, "Oeiras", -3, -1) + Square(20, 7, "Lisboa", -1, 1) + Square(40, 7, "Loures", 1, 3) +
            Square(50, 8, "Santa Maria Maior", -0.5, 0.5, split: true) +
            "</osm>";

        static string Square(long id, int level, string name, double west, double east, bool split = false)
        {
            string P(double lon, double lat) => $"<nd lat=\"{lat.ToString(System.Globalization.CultureInfo.InvariantCulture)}\" lon=\"{lon.ToString(System.Globalization.CultureInfo.InvariantCulture)}\"/>";
            var b = new StringBuilder();
            b.Append($"<relation id=\"{id}\"><bounds/>");
            if (split)
            {
                // Two ways, the second reversed, as relations often come.
                b.Append("<member type=\"way\" ref=\"1\" role=\"outer\">").Append(P(west, -1)).Append(P(east, -1)).Append(P(east, 1)).Append("</member>");
                b.Append("<member type=\"way\" ref=\"2\" role=\"outer\">").Append(P(west, -1)).Append(P(west, 1)).Append(P(east, 1)).Append("</member>");
            }
            else
            {
                b.Append("<member type=\"way\" ref=\"1\" role=\"outer\">").Append(P(west, -1)).Append(P(east, -1)).Append(P(east, 1)).Append(P(west, 1)).Append(P(west, -1)).Append("</member>");
            }

            b.Append("<member type=\"node\" ref=\"9\" role=\"admin_centre\"/>");
            b.Append($"<tag k=\"boundary\" v=\"administrative\"/><tag k=\"admin_level\" v=\"{level}\"/><tag k=\"name\" v=\"{name}\"/></relation>");
            return b.ToString();
        }

        static TerritorySet Load(string xml, double halfWidth = 2_500, double halfLength = 2_500, int? level = null)
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            return AdminBoundaries.FromOsm(stream, Project, halfWidth, halfLength, level);
        }

        [Test]
        public void ReadsTheConcelhoAroundTheCentreInPortugal()
        {
            TerritorySet set = Load(Osm());
            Assert.That(set.Kind, Is.EqualTo(TerritoryKind.Imported));
            Assert.That(set.Country, Is.EqualTo("PT"));
            Assert.That(set.AdminLevel, Is.EqualTo(7), "concelhos, not freguesias");
            Assert.That(set.GovernedMunicipality.Name, Is.EqualTo("Lisboa"));
            Assert.That(set.GovernedMunicipality.OsmId, Is.EqualTo(20));
            Assert.That(set.All.Select(m => m.Name), Is.EqualTo(new[] { "Lisboa", "Oeiras", "Loures" }), "neighbours by relation id");
            Assert.That(set.ValueAt(0, 0), Is.EqualTo(TerritorySet.Governed));
            Assert.That(set.ValueAt(-2_000, 0), Is.EqualTo(2));
            Assert.That(set.ValueAt(2_000, 0), Is.EqualTo(3));
            Assert.That(set.ValueAt(0, 2_000), Is.EqualTo(TerritorySet.Outside), "past every boundary read");
        }

        [Test]
        public void ElsewhereMunicipalitiesAreAtLevelEight()
        {
            TerritorySet set = Load(Osm("FR"));
            Assert.That(set.AdminLevel, Is.EqualTo(8));
            Assert.That(set.GovernedMunicipality.Name, Is.EqualTo("Santa Maria Maior"));
            Assert.That(set.Count, Is.EqualTo(1), "no other level-8 boundary");
            Assert.That(set.ValueAt(0, 0), Is.EqualTo(TerritorySet.Governed));
            Assert.That(set.ValueAt(700, 0), Is.EqualTo(TerritorySet.Outside));

            // Unknown country: level 8 first too.
            Assert.That(Load(Osm(null)).AdminLevel, Is.EqualTo(8));

            // A level asked for wins.
            Assert.That(Load(Osm("FR"), level: 7).GovernedMunicipality.Name, Is.EqualTo("Lisboa"));
        }

        [Test]
        public void NeighboursOutsideTheMapAreLeftOut()
        {
            TerritorySet set = Load(Osm(), halfWidth: 500, halfLength: 500);
            Assert.That(set.Count, Is.EqualTo(1));
        }

        [Test]
        public void ACentreOffshoreTakesTheNearestMunicipality()
        {
            string xml = "<osm>" + Square(70, 8, "Cascais", 2, 4) + Square(71, 8, "Sintra", 5, 7) + "</osm>";
            TerritorySet set = Load(xml);
            Assert.That(set.GovernedMunicipality.Name, Is.EqualTo("Cascais"));
        }

        [Test]
        public void NoBoundariesGiveNoTerritory()
        {
            Assert.That(Load("<osm></osm>"), Is.Null);
        }

        [Test]
        public void NumbersMustFitTheLayer()
        {
            var set = new TerritorySet();
            Assert.Throws<ArgumentOutOfRangeException>(() => set.Add(new Municipality { Number = 0 }));
            Assert.Throws<ArgumentOutOfRangeException>(() => set.Add(new Municipality { Number = 255 }));
            Assert.That(TerritorySet.IsNeighbour(2), Is.True);
            Assert.That(TerritorySet.IsNeighbour(TerritorySet.Governed), Is.False);
            Assert.That(TerritorySet.IsNeighbour(TerritorySet.Outside), Is.False);
        }
    }
}
