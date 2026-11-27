using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Terrain.Import;

namespace OpenSkylines.Tests
{
    /// <summary>Real geological maps on imported places (issue #131): reading their units and downloading them.</summary>
    public class LithologyMapTests
    {
        [TestCase("sand", "holocene", GeologyUnit.Alluvium)]
        [TestCase("sand", "miocene", GeologyUnit.MarlBasin)]
        [TestCase("gravel", null, GeologyUnit.Alluvium)]
        [TestCase("clay", "eocene", GeologyUnit.ClayVale)]
        [TestCase("clay", "quaternary", GeologyUnit.Alluvium)]
        [TestCase("impureCarbonateSedimentaryRock", "upperCretaceous", GeologyUnit.MarlBasin)]
        [TestCase("carbonateSedimentaryRock", "jurassic", GeologyUnit.Limestone)]
        [TestCase("limestone", null, GeologyUnit.Limestone)]
        [TestCase("chalk", "upperCretaceous", GeologyUnit.Chalk)]
        [TestCase("diamicton", "pleistocene", GeologyUnit.GlacialTill)]
        [TestCase("peat", "holocene", GeologyUnit.PeatBog)]
        [TestCase("basalt", null, GeologyUnit.Volcanic)]
        [TestCase("pyroclasticMaterial", null, GeologyUnit.Volcanic)]
        [TestCase("granite", null, GeologyUnit.Granite)]
        [TestCase("gneiss", null, GeologyUnit.Granite)]
        [TestCase("metamorphicRock", null, GeologyUnit.Schist)]
        [TestCase("conglomerate", "miocene", GeologyUnit.Sandstone)]
        [TestCase("genericMudstone", "triassic", GeologyUnit.MarlBasin)]
        [TestCase("rockSalt", "permian", GeologyUnit.SaltBasin)]
        [TestCase("coal", "carboniferous", GeologyUnit.CoalMeasures)]
        public void ReadsInspireLithologyTerms(string lithology, string age, GeologyUnit expected)
        {
            Assert.That(Lithology.Classify(lithology, age), Is.EqualTo(expected));
        }

        [TestCase("Aluviões", "Holocénico", GeologyUnit.Alluvium)]
        [TestCase("Dunas", "Holocénico", GeologyUnit.DuneSand)]
        [TestCase("Terraços, Areias e Cascalheiras", "Plistocénico", GeologyUnit.Alluvium)]
        [TestCase("Belasiano: calcários", "Inferior; Cretácico", GeologyUnit.Limestone)]
        [TestCase("Complexo Vulcânico de Lisboa; Rochas magmáticas extrusivas", "Superior; Cretácico", GeologyUnit.Volcanic)]
        [TestCase("Gabros e outras rochas básicas", null, GeologyUnit.Granite)]
        [TestCase("Miocénico de Lisboa; Depósitos miocénicos de Lisboa e Península de Setúbal", "Miocénico; Neogénico", GeologyUnit.MarlBasin)]
        [TestCase("Complexo Xisto-Grauváquico", "Câmbrico", GeologyUnit.Schist)]
        [TestCase("Complexo de Benfica: conglomerados, argilitos arcósicos, argilitos", "Eocénico", GeologyUnit.Sandstone)]
        [TestCase("Craie blanche à silex", "Crétacé supérieur", GeologyUnit.Chalk)]
        [TestCase("Argiles plastiques", "Éocène", GeologyUnit.ClayVale)]
        [TestCase("Marnes et calcaires", "Lias", GeologyUnit.MarlBasin)]
        [TestCase("Calcareous sandstone", null, GeologyUnit.Sandstone)]
        [TestCase("Basaltos de Lisboa", null, GeologyUnit.Volcanic)]
        public void ReadsDescriptions(string description, string age, GeologyUnit expected)
        {
            Assert.That(Lithology.Classify(description, age), Is.EqualTo(expected));
        }

        [TestCase("Plano de água")]
        [TestCase("Cretácico superior")]
        [TestCase("anthropogenicMaterial")]
        [TestCase("")]
        [TestCase(null)]
        public void SaysNothingWhenNoRockIsNamed(string description)
        {
            Assert.That(Lithology.Classify(description), Is.Null);
        }

        static readonly LithologySource Egdi = LithologyMap.Sources.First(s => s.Id == "egdi-1m");
        static readonly LithologySource Lneg = LithologyMap.Sources.First(s => s.Id == "pt-lneg-500k");

        [Test]
        public void PicksTheMapsCoveringAPlaceNationalLast()
        {
            List<LithologySource> lisbon = LithologyMap.SourcesFor(-9.2, 38.7, -9.1, 38.8);
            Assert.That(lisbon.Select(s => s.Id), Is.EqualTo(new[] { "egdi-1m", "pt-lneg-500k" }));
            List<LithologySource> paris = LithologyMap.SourcesFor(2.25, 48.8, 2.4, 48.9);
            Assert.That(paris.Select(s => s.Id), Is.EqualTo(new[] { "egdi-1m" }));
            Assert.That(LithologyMap.SourcesFor(-75, 40, -74, 41), Is.Empty);
            foreach (LithologySource s in LithologyMap.Sources)
            {
                Assert.That(s.Attribution, Does.Contain("CC BY 4.0"), s.Id);
            }
        }

        [Test]
        public void BuildsPagedUrls()
        {
            string first = Egdi.Url(-9.25, 38.5, -9.0, 38.75, 0);
            Assert.That(first, Does.Contain("bbox=38.5,-9.25,38.75,-9,EPSG:4326"));
            Assert.That(first, Does.EndWith("startIndex=1"));
            Assert.That(Egdi.Url(-9.25, 38.5, -9.0, 38.75, 1), Does.Contain("startIndex=501"));
            string lneg = Lneg.Url(-9.5, 38.5, -9.0, 39.0, 2);
            Assert.That(lneg, Does.Contain("geometry=-9.5,38.5,-9,39&"));
            Assert.That(lneg, Does.Contain("resultOffset=2000&resultRecordCount=1000"));
            Assert.That(LithologyMap.FileName(Lneg, (-9.5, 38.5, -9.0, 39.0), 2), Is.EqualTo("pt-lneg-500k_38.500_-9.500_p2.json"));
        }

        // Two features around (lon -9.14, lat 38.72): a 0.02 degree square of sand with a hole,
        // and a far-away MultiPolygon part; then one of limestone written latitude first.
        const string EgdiPage = @"{""type"":""FeatureCollection"",""features"":[
 {""type"":""Feature"",""id"":7,""properties"":{""ogc_fid"":7,""representativelithology_title"":""sand"",""representativeage_title"":""holocene""},
  ""geometry"":{""type"":""MultiPolygon"",""coordinates"":[
   [[[-9.15,38.71],[-9.13,38.71],[-9.13,38.73],[-9.15,38.73],[-9.15,38.71]],[[-9.145,38.715],[-9.135,38.715],[-9.135,38.725],[-9.145,38.725],[-9.145,38.715]]],
   [[[-8.0,40.0],[-7.9,40.0],[-7.9,40.1],[-8.0,40.0]]]]}},
 {""type"":""Feature"",""id"":8,""properties"":{""ogc_fid"":8,""representativelithology_title"":""limestone""},
  ""geometry"":{""type"":""Polygon"",""coordinates"":[[[38.70,-9.16],[38.70,-9.12],[38.74,-9.12],[38.74,-9.16],[38.70,-9.16]]]}},
 {""type"":""Feature"",""id"":9,""properties"":{""ogc_fid"":9,""representativelithology_title"":""anthropogenicMaterial""},
  ""geometry"":{""type"":""Polygon"",""coordinates"":[[[-9.15,38.71],[-9.13,38.71],[-9.13,38.73],[-9.15,38.71]]]}}]}";

        const string LnegPage = @"{""type"":""FeatureCollection"",""features"":[
 {""type"":""Feature"",""id"":1,""properties"":{""OBJECTID"":1,""Código"":""a"",""Descrição"":""Aluviões"",""Sistema"":""Quaternário""},
  ""geometry"":{""type"":""Polygon"",""coordinates"":[[[-9.142,38.718],[-9.138,38.718],[-9.138,38.722],[-9.142,38.722],[-9.142,38.718]]]}}]}";

        [Test]
        public void ReadsUnitsIntoMapAreas()
        {
            var found = new List<LithologyArea>();
            var seen = new HashSet<string>();
            LithologyMap.ReadGeoJson(EgdiPage, Egdi, 38.72, -9.14, -5000, -5000, 5000, 5000, found, seen);
            // The same page again (squares and pages overlap) adds nothing.
            LithologyMap.ReadGeoJson(EgdiPage, Egdi, 38.72, -9.14, -5000, -5000, 5000, 5000, found, seen);

            Assert.That(found.Count, Is.EqualTo(2), "the far MultiPolygon part and the made ground are left out");
            LithologyArea sand = found.Single(a => a.Unit == GeologyUnit.Alluvium);
            Assert.That(sand.Rings.Count, Is.EqualTo(2), "outer ring and hole");
            Assert.That(sand.MinX, Is.EqualTo(-870).Within(15));
            Assert.That(sand.MaxZ, Is.EqualTo(1113).Within(5));
            LithologyArea limestone = found.Single(a => a.Unit == GeologyUnit.Limestone);
            Assert.That(limestone.MinX, Is.EqualTo(-1740).Within(20), "latitude-first coordinates are turned round");
            Assert.That(limestone.MinZ, Is.EqualTo(-2226).Within(5));
        }

        [Test]
        public void NationalMapsArePaintedOverThePanEuropeanOne()
        {
            SurveyedGeology geology = LithologyMap.Read(new[] { (Egdi, EgdiPage), (Lneg, LnegPage) }, 38.72, -9.14, -5000, -5000, 5000, 5000);
            Assert.That(geology.Areas.Select(a => a.Unit), Is.EqualTo(new[] { GeologyUnit.Limestone, GeologyUnit.Alluvium, GeologyUnit.Alluvium }),
                "EGDI big first, then LNEG");
            Assert.That(geology.Areas[2].Size, Is.LessThan(geology.Areas[1].Size));
            Assert.That(geology.Attributions, Is.EqualTo(new[] { Egdi.Attribution, Lneg.Attribution }));

            SurveyedGeology nothing = LithologyMap.Read(new[] { (Egdi, "<html>Service unavailable</html>") }, 38.72, -9.14, -5000, -5000, 5000, 5000);
            Assert.That(nothing.Areas, Is.Empty);
            Assert.That(nothing.Attributions, Is.Empty, "no credit for a map that gave nothing");
        }
    }
}
