using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using NUnit.Framework;
using OpenSkylines.Core.Terrain.Import;

namespace OpenSkylines.Tests
{
    /// <summary>Building footprints from OpenStreetMap (issue #150).</summary>
    public class OsmBuildingsTests
    {
        static OsmBuildingKind? Kind(params string[] pairs)
        {
            var tags = new Dictionary<string, string>();
            for (int i = 0; i + 1 < pairs.Length; i += 2) tags[pairs[i]] = pairs[i + 1];
            return OsmBuildings.Classify(tags);
        }

        [Test]
        public void TagsGiveTheKind()
        {
            Assert.That(Kind("highway", "residential"), Is.Null);
            Assert.That(Kind("building", "roof"), Is.Null);
            Assert.That(Kind("building", "construction"), Is.Null);
            Assert.That(Kind("building", "house"), Is.EqualTo(OsmBuildingKind.House));
            Assert.That(Kind("building", "apartments"), Is.EqualTo(OsmBuildingKind.Apartments));
            Assert.That(Kind("building", "apartments", "shop", "bakery"), Is.EqualTo(OsmBuildingKind.MixedUse));
            Assert.That(Kind("building", "yes"), Is.EqualTo(OsmBuildingKind.Unknown));
            Assert.That(Kind("building", "yes", "building:use", "residential"), Is.EqualTo(OsmBuildingKind.Residential));
            Assert.That(Kind("building", "yes", "amenity", "school"), Is.EqualTo(OsmBuildingKind.Civic));
            Assert.That(Kind("building", "yes", "shop", "supermarket"), Is.EqualTo(OsmBuildingKind.Retail));
            Assert.That(Kind("building", "yes", "office", "company"), Is.EqualTo(OsmBuildingKind.Office));
            Assert.That(Kind("building", "yes", "tourism", "hotel"), Is.EqualTo(OsmBuildingKind.Hotel));
            Assert.That(Kind("building", "warehouse"), Is.EqualTo(OsmBuildingKind.Warehouse));
            Assert.That(Kind("building", "barn"), Is.EqualTo(OsmBuildingKind.FarmAuxiliary));
            Assert.That(Kind("building", "church"), Is.EqualTo(OsmBuildingKind.Civic));
            Assert.That(Kind("building", "garage"), Is.EqualTo(OsmBuildingKind.Outbuilding));
            Assert.That(OsmBuildings.IsEmpty(OsmBuildingKind.Outbuilding));
            Assert.That(OsmBuildings.IsEmpty(OsmBuildingKind.House), Is.False);
        }

        [Test]
        public void StoreysComeFromLevelsThenHeightThenKind()
        {
            var tagged = new OsmBuilding { Levels = 6, Height = 21f, Roof = OsmRoofShape.Flat, UndergroundLevels = 2 };
            OsmStoreys s = OsmBuildings.Storeys(tagged, OsmBuildingKind.Apartments);
            Assert.That(s.Floors, Is.EqualTo(6));
            Assert.That(s.BasementLevels, Is.EqualTo(2));
            Assert.That(s.Gable, Is.False);
            Assert.That(s.Height, Is.EqualTo(21f).Within(0.01f), "storeys stretch to the tagged height");

            var heightOnly = new OsmBuilding { Height = 31f };
            OsmStoreys h = OsmBuildings.Storeys(heightOnly, OsmBuildingKind.Apartments);
            Assert.That(h.Floors, Is.EqualTo(10));
            Assert.That(h.Gable, Is.False, "ten storeys get a flat roof");

            OsmStoreys house = OsmBuildings.Storeys(new OsmBuilding(), OsmBuildingKind.House);
            Assert.That(house.Floors, Is.EqualTo(2));
            Assert.That(house.Gable);
            Assert.That(house.BasementLevels, Is.EqualTo(1));
            Assert.That(house.GroundFloorHeight, Is.EqualTo(OsmBuildings.HousingFloorHeight));

            OsmStoreys shed = OsmBuildings.Storeys(new OsmBuilding(), OsmBuildingKind.Outbuilding);
            Assert.That(shed.Floors, Is.EqualTo(1));
            Assert.That(shed.BasementLevels, Is.EqualTo(0));

            Assert.That(OsmBuildings.Metres("12.5 m"), Is.EqualTo(12.5f));
            Assert.That(OsmBuildings.Metres("10'"), Is.EqualTo(3.048f).Within(0.001f));
            Assert.That(float.IsNaN(OsmBuildings.Metres("tall")));

            Assert.That(OsmBuildings.Year("1890-05-01"), Is.EqualTo(1890));
            Assert.That(OsmBuildings.Year("1950s"), Is.EqualTo(1950));
            Assert.That(OsmBuildings.Year("C18"), Is.EqualTo(1750));
            Assert.That(OsmBuildings.Year("old"), Is.EqualTo(0));
        }

        [Test]
        public void HomesOverAShopGiveTheShopTheGroundFloor()
        {
            float[] areas = OsmBuildings.UseAreas(OsmBuildingKind.MixedUse, 4, 100f);
            Assert.That(areas[OsmBuildings.Shops], Is.EqualTo(100f));
            Assert.That(areas[OsmBuildings.Housing], Is.EqualTo(300f));
            Assert.That(OsmBuildings.UseAreas(OsmBuildingKind.Warehouse, 1, 500f)[OsmBuildings.Industry], Is.EqualTo(500f));
            Assert.That(OsmBuildings.UseAreas(OsmBuildingKind.Outbuilding, 1, 30f), Is.All.EqualTo(0f));
        }

        [Test]
        public void ARotatedRectangleIsFoundExactly()
        {
            // 20 by 8 m, turned 30 degrees, centred on (100, -50).
            double a = Math.PI / 6;
            var pts = new List<(double x, double z)>();
            foreach ((double u, double v) in new[] { (-10.0, -4.0), (10.0, -4.0), (10.0, 4.0), (-10.0, 4.0), (0.0, 0.0), (3.0, 1.0) })
            {
                pts.Add((100 + u * Math.Cos(a) - v * Math.Sin(a), -50 + u * Math.Sin(a) + v * Math.Cos(a)));
            }

            Assert.That(OsmBuildings.MinAreaRectangle(pts, out double cx, out double cz, out double fx, out double fz, out double hw, out double hd));
            Assert.That(cx, Is.EqualTo(100).Within(1e-6));
            Assert.That(cz, Is.EqualTo(-50).Within(1e-6));
            Assert.That(hw, Is.EqualTo(10).Within(1e-6));
            Assert.That(hd, Is.EqualTo(4).Within(1e-6));
            // Forward runs along the short side: across the 20 m length.
            Assert.That(Math.Abs(fx * Math.Cos(a) + fz * Math.Sin(a)), Is.LessThan(1e-6));
            Assert.That(fz, Is.LessThanOrEqualTo(0), "the same one of the two directions every time");
        }

        [Test]
        public void PlotKeysNameTheElement()
        {
            foreach (long id in new[] { 1L, 123456789012L, -98765L })
            {
                Assert.That(OsmBuildings.TryIdOf(OsmBuildings.PlotKeyOf(id), out long back));
                Assert.That(back, Is.EqualTo(id));
            }

            Assert.That(OsmBuildings.TryIdOf(0x1234_5678_0000_0010UL, out _), Is.False);
        }

        // A small Overpass answer around (38.72, -9.14): an L-shaped block, a multipolygon with a courtyard,
        // a roof (not a building), a slip too small to keep, and a house off the map.
        const string Xml = @"<?xml version='1.0' encoding='UTF-8'?>
<osm version='0.6'>
  <way id='10'>
    <nd lat='38.72' lon='-9.14'/><nd lat='38.72' lon='-9.1396'/><nd lat='38.7202' lon='-9.1396'/>
    <nd lat='38.7202' lon='-9.1398'/><nd lat='38.7204' lon='-9.1398'/><nd lat='38.7204' lon='-9.14'/><nd lat='38.72' lon='-9.14'/>
    <tag k='building' v='apartments'/><tag k='building:levels' v='5'/><tag k='roof:shape' v='flat'/><tag k='start_date' v='~1925'/>
  </way>
  <way id='11'>
    <nd lat='38.721' lon='-9.14'/><nd lat='38.721' lon='-9.1399'/><nd lat='38.7211' lon='-9.1399'/><nd lat='38.7211' lon='-9.14'/><nd lat='38.721' lon='-9.14'/>
    <tag k='building' v='roof'/>
  </way>
  <way id='12'>
    <nd lat='38.722' lon='-9.14'/><nd lat='38.722' lon='-9.13999'/><nd lat='38.72201' lon='-9.13999'/><nd lat='38.72201' lon='-9.14'/><nd lat='38.722' lon='-9.14'/>
    <tag k='building' v='yes'/>
  </way>
  <way id='13'>
    <nd lat='39.5' lon='-9.14'/><nd lat='39.5' lon='-9.1399'/><nd lat='39.5001' lon='-9.1399'/><nd lat='39.5001' lon='-9.14'/><nd lat='39.5' lon='-9.14'/>
    <tag k='building' v='house'/>
  </way>
  <relation id='20'>
    <member type='way' ref='1' role='outer'>
      <nd lat='38.719' lon='-9.141'/><nd lat='38.719' lon='-9.1405'/><nd lat='38.7194' lon='-9.1405'/>
    </member>
    <member type='way' ref='2' role='outer'>
      <nd lat='38.7194' lon='-9.1405'/><nd lat='38.7194' lon='-9.141'/><nd lat='38.719' lon='-9.141'/>
    </member>
    <member type='way' ref='3' role='inner'>
      <nd lat='38.7191' lon='-9.1409'/><nd lat='38.7191' lon='-9.1406'/><nd lat='38.7193' lon='-9.1406'/><nd lat='38.7193' lon='-9.1409'/><nd lat='38.7191' lon='-9.1409'/>
    </member>
    <tag k='type' v='multipolygon'/><tag k='building' v='office'/><tag k='height' v='18'/>
  </relation>
</osm>";

        [Test]
        public void OverpassBuildingsAreReadOntoTheMap()
        {
            var found = new Dictionary<long, OsmBuilding>();
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(Xml)))
            {
                OsmBuildings.Read(stream, 38.72, -9.14, -5000f, -5000f, 5000f, 5000f, found);
            }

            CollectionAssert.AreEquivalent(new[] { 10L, -20L }, found.Keys);

            OsmBuilding block = found[10];
            Assert.That(block.Kind, Is.EqualTo(OsmBuildingKind.Apartments));
            Assert.That(block.Levels, Is.EqualTo(5));
            Assert.That(block.Roof, Is.EqualTo(OsmRoofShape.Flat));
            Assert.That(block.StartYear, Is.EqualTo(1925));
            Assert.That(block.Rings.Count, Is.EqualTo(1));
            // The L is about 35 m by 44 m less a 17 by 22 m corner; the rectangle keeps that area.
            Assert.That(block.Area, Is.EqualTo(Math.Abs(OsmBuildings.RingArea(block.Rings[0]))).Within(0.01f));
            Assert.That(block.HalfWidth * block.HalfDepth * 4f, Is.EqualTo(block.Area).Within(0.5f));
            Assert.That(block.Area, Is.GreaterThan(1000f).And.LessThan(1300f));

            OsmBuilding offices = found[-20];
            Assert.That(offices.Kind, Is.EqualTo(OsmBuildingKind.Office));
            Assert.That(offices.Height, Is.EqualTo(18f));
            Assert.That(offices.OuterRings, Is.EqualTo(1), "two outer pieces join into one ring");
            Assert.That(offices.Rings.Count, Is.EqualTo(2));
            Assert.That(offices.Area, Is.LessThan(Math.Abs(OsmBuildings.RingArea(offices.Rings[0]))), "the courtyard is taken out");
        }

        [Test]
        public void TheMapFileKeepsEverything()
        {
            var found = new Dictionary<long, OsmBuilding>();
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(Xml)))
            {
                OsmBuildings.Read(stream, 38.72, -9.14, -5000f, -5000f, 5000f, 5000f, found);
            }

            string folder = Path.Combine(Path.GetTempPath(), "OsmBuildingsTests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                Assert.That(OsmBuildings.Load(folder), Is.Empty, "a map without the file has no buildings");
                var list = new List<OsmBuilding>(found.Values);
                list.Sort((a, b) => a.Id.CompareTo(b.Id));
                OsmBuildings.Write(Path.Combine(folder, OsmBuildings.FileName), list);
                List<OsmBuilding> back = OsmBuildings.Load(folder);
                Assert.That(back.Count, Is.EqualTo(2));
                for (int i = 0; i < list.Count; i++)
                {
                    Assert.That(back[i].Id, Is.EqualTo(list[i].Id));
                    Assert.That(back[i].Kind, Is.EqualTo(list[i].Kind));
                    Assert.That(back[i].Levels, Is.EqualTo(list[i].Levels));
                    Assert.That(back[i].UndergroundLevels, Is.EqualTo(list[i].UndergroundLevels));
                    Assert.That(back[i].Height, Is.EqualTo(list[i].Height));
                    Assert.That(back[i].StartYear, Is.EqualTo(list[i].StartYear));
                    Assert.That(back[i].Area, Is.EqualTo(list[i].Area));
                    Assert.That(back[i].CentreX, Is.EqualTo(list[i].CentreX));
                    Assert.That(back[i].ForwardZ, Is.EqualTo(list[i].ForwardZ));
                    Assert.That(back[i].HalfDepth, Is.EqualTo(list[i].HalfDepth));
                    Assert.That(back[i].OuterRings, Is.EqualTo(list[i].OuterRings));
                    Assert.That(back[i].Rings.Count, Is.EqualTo(list[i].Rings.Count));
                    CollectionAssert.AreEqual(list[i].Rings[0], back[i].Rings[0]);
                }
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        [Test]
        public void TilesCoverTheRectangleOnAFixedGrid()
        {
            var tiles = OsmBuildings.Tiles(-9.16, 38.71, -9.12, 38.74);
            // -9.16..-9.12 crosses -9.15: two columns; 38.71..38.74 lies inside 38.70..38.75: one row.
            Assert.That(tiles.Count, Is.EqualTo(2));
            foreach (var t in tiles)
            {
                Assert.That(t.east - t.west, Is.EqualTo(OsmBuildings.TileDegrees).Within(1e-9));
                Assert.That(t.west, Is.LessThanOrEqualTo(-9.12));
                Assert.That(t.east, Is.GreaterThanOrEqualTo(-9.16));
            }

            Assert.That(OsmBuildings.TileFileName(tiles[0]), Does.StartWith("buildings1_"));
        }
    }
}
