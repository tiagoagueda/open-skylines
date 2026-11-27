using NUnit.Framework;
using OpenSkylines.Core.Zoning;

namespace OpenSkylines.Tests.EditMode
{
    public class BuildingStylesTests
    {
        [Test]
        public void RealPlacesPickTheirRegion()
        {
            Assert.That(BuildingStyles.RegionAt(38.72, -9.14), Is.EqualTo(BuildingRegion.Iberian), "Lisbon");
            Assert.That(BuildingStyles.RegionAt(41.15, -8.61), Is.EqualTo(BuildingRegion.Iberian), "Porto");
            Assert.That(BuildingStyles.RegionAt(40.42, -3.70), Is.EqualTo(BuildingRegion.Iberian), "Madrid");
            Assert.That(BuildingStyles.RegionAt(52.37, 4.90), Is.EqualTo(BuildingRegion.LowCountries), "Amsterdam");
            Assert.That(BuildingStyles.RegionAt(51.22, 4.40), Is.EqualTo(BuildingRegion.LowCountries), "Antwerp");
            Assert.That(BuildingStyles.RegionAt(51.51, -0.13), Is.EqualTo(BuildingRegion.British), "London");
            Assert.That(BuildingStyles.RegionAt(59.33, 18.07), Is.EqualTo(BuildingRegion.Nordic), "Stockholm");
            Assert.That(BuildingStyles.RegionAt(52.52, 13.40), Is.EqualTo(BuildingRegion.CentralEurope), "Berlin");
            Assert.That(BuildingStyles.RegionAt(48.86, 2.35), Is.EqualTo(BuildingRegion.CentralEurope), "Paris");
            Assert.That(BuildingStyles.RegionAt(41.90, 12.50), Is.EqualTo(BuildingRegion.Mediterranean), "Rome");
            Assert.That(BuildingStyles.RegionAt(37.98, 23.73), Is.EqualTo(BuildingRegion.Mediterranean), "Athens");
            Assert.That(BuildingStyles.RegionAt(40.71, -74.01), Is.EqualTo(BuildingRegion.NorthAmerica), "New York");
            Assert.That(BuildingStyles.RegionAt(-33.87, 151.21), Is.EqualTo(BuildingRegion.Generic), "Sydney is not in the table");
            Assert.That(BuildingStyles.RegionAt(double.NaN, double.NaN), Is.EqualTo(BuildingRegion.Generic));
        }

        [Test]
        public void ThePlaceWinsAndInventedMapsTakeTheRulesetsCountry()
        {
            // A real Amsterdam map under the Portuguese rules still looks Dutch.
            Assert.That(BuildingStyles.RegionFor(true, 52.37, 4.90, "PT"), Is.EqualTo(BuildingRegion.LowCountries));
            Assert.That(BuildingStyles.RegionFor(false, double.NaN, double.NaN, "PT"), Is.EqualTo(BuildingRegion.Iberian));
            Assert.That(BuildingStyles.RegionFor(false, double.NaN, double.NaN, "nl"), Is.EqualTo(BuildingRegion.LowCountries));
            Assert.That(BuildingStyles.RegionFor(false, double.NaN, double.NaN, string.Empty), Is.EqualTo(BuildingRegion.Generic));
            Assert.That(BuildingStyles.RegionFor(false, double.NaN, double.NaN, null), Is.EqualTo(BuildingRegion.Generic));
            // A real place the table does not know falls back on the ruleset.
            Assert.That(BuildingStyles.RegionFor(true, -33.87, 151.21, "PT"), Is.EqualTo(BuildingRegion.Iberian));
        }

        [Test]
        public void EveryRegionHasAWellFormedStyle()
        {
            for (int i = 0; i <= (int)BuildingRegion.NorthAmerica; i++)
            {
                var region = (BuildingRegion)i;
                BuildingStyle s = BuildingStyles.For(region);
                Assert.That(s.Region, Is.EqualTo(region));
                Assert.That(BuildingStyles.ById(s.Id), Is.SameAs(s));
                Assert.That(s.Walls.Length, Is.EqualTo(BuildingStyle.WallCount), s.Id);
                Assert.That(s.Eras.Length, Is.GreaterThan(0), s.Id);
                Assert.That(s.Eras[0].From, Is.Null, s.Id + ": the first era is open towards the past");
                Assert.That(s.Eras[s.Eras.Length - 1].Until, Is.Null, s.Id + ": the last era is open towards the future");
                for (int e = 0; e < s.Eras.Length; e++)
                {
                    BuildingStyleEra era = s.Eras[e];
                    Assert.That(era.Walls.Length, Is.GreaterThan(0));
                    foreach (int w in era.Walls) Assert.That(w, Is.InRange(0, BuildingStyle.WallCount - 1), s.Id + "/" + era.Id);
                    Assert.That(era.WindowSill, Is.LessThan(era.WindowHead));
                    Assert.That(era.RoofRise, Is.InRange(0f, 1f), "a roof never rises above the generated height");
                    // Eras follow each other without gaps.
                    if (e > 0) Assert.That(era.From, Is.EqualTo(s.Eras[e - 1].Until), s.Id + "/" + era.Id);
                }
            }

            Assert.That(BuildingStyles.Count, Is.EqualTo((int)BuildingRegion.NorthAmerica + 1));
        }

        [Test]
        public void TheBuildYearPicksTheEraLikeAssetDates()
        {
            BuildingStyle lisbon = BuildingStyles.For(BuildingRegion.Iberian);
            Assert.That(lisbon.EraFor(1890).Id, Is.EqualTo("traditional"));
            Assert.That(lisbon.EraFor(1929).Id, Is.EqualTo("traditional"));
            Assert.That(lisbon.EraFor(1930).Id, Is.EqualTo("mid-century"), "from is inclusive");
            Assert.That(lisbon.EraFor(1975).Id, Is.EqualTo("modern"), "until is exclusive");
            Assert.That(lisbon.EraFor(2026).Id, Is.EqualTo("modern"));

            BuildingStyle amsterdam = BuildingStyles.For(BuildingRegion.LowCountries);
            Assert.That(amsterdam.EraFor(1850).PitchedRoof, Is.EqualTo(StyleRoof.GableToStreet), "canal houses turn their gables to the street");
            Assert.That(lisbon.EraFor(1850).PitchedRoof, Is.EqualTo(StyleRoof.Hipped), "Lisbon's old roofs are hipped");

            // Unknown build year (old saves): the game's start year.
            Assert.That(BuildingStyles.StyleYear(0, 1960), Is.EqualTo(1960));
            Assert.That(BuildingStyles.StyleYear(1999, 1960), Is.EqualTo(1999));
        }

        [Test]
        public void WallColoursComeFromTheEraAndTheSeed()
        {
            BuildingStyle lisbon = BuildingStyles.For(BuildingRegion.Iberian);
            for (uint seed = 0; seed < 50; seed++)
            {
                Assert.That(lisbon.EraFor(1990).Walls, Has.Member(lisbon.WallFor(seed, 1990)));
                Assert.That(lisbon.WallFor(seed, 1990), Is.EqualTo(lisbon.WallFor(seed, 1990)), "the same building, the same colour");
            }

            // The generic style keeps the look the game always had: seed modulo six.
            BuildingStyle generic = BuildingStyles.For(BuildingRegion.Generic);
            for (uint seed = 0; seed < 12; seed++) Assert.That(generic.WallFor(seed, 2000), Is.EqualTo((int)(seed % 6)));
        }

        [Test]
        public void CountriesMapToRegions()
        {
            Assert.That(BuildingStyles.RegionOfCountry("PT"), Is.EqualTo(BuildingRegion.Iberian));
            Assert.That(BuildingStyles.RegionOfCountry(" gb "), Is.EqualTo(BuildingRegion.British));
            Assert.That(BuildingStyles.RegionOfCountry("SE"), Is.EqualTo(BuildingRegion.Nordic));
            Assert.That(BuildingStyles.RegionOfCountry("IT"), Is.EqualTo(BuildingRegion.Mediterranean));
            Assert.That(BuildingStyles.RegionOfCountry("DE"), Is.EqualTo(BuildingRegion.CentralEurope));
            Assert.That(BuildingStyles.RegionOfCountry("US"), Is.EqualTo(BuildingRegion.NorthAmerica));
            Assert.That(BuildingStyles.RegionOfCountry("JP"), Is.EqualTo(BuildingRegion.Generic));
        }

        [Test]
        public void ColoursUnpack()
        {
            (float r, float g, float b) = BuildingStyles.Rgb(0xFF8000);
            Assert.That(r, Is.EqualTo(1f));
            Assert.That(g, Is.EqualTo(128f / 255f).Within(1e-6f));
            Assert.That(b, Is.EqualTo(0f));
        }
    }
}
