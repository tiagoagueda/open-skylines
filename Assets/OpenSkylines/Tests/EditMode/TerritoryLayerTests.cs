using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Territory;
using OpenSkylines.Core.Zoning;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>The map's territory layer: where it comes from, saving it with the map, and planning only inside the governed municipality (Unity).</summary>
    public class TerritoryLayerTests
    {
        string m_Folder;

        [SetUp]
        public void SetUp()
        {
            m_Folder = Path.Combine(Path.GetTempPath(), "os-territory-" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_Folder);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(m_Folder)) Directory.Delete(m_Folder, true);
        }

        static TerrainMap Invented()
        {
            MapDefinition d = MapDefinition.Create(2048f, 2048f, 8f);
            return new TerrainMap(d, new FlatHeightSource(5f)) { Territory = TerritorySet.Default(d.Width, d.Length) };
        }

        [Test]
        public void OlderMapsAreGovernedEverywhere()
        {
            var map = new TerrainMap(MapDefinition.Create(2048f, 2048f, 8f), new FlatHeightSource(5f));
            Assert.That(map.Territory.Kind, Is.EqualTo(TerritoryKind.Whole));
            Assert.That(map.TerritoryCells.CellFactor, Is.EqualTo(TerritorySet.CellFactor));
            Assert.That(TerritoryLayer.IsGoverned(map, new float2(1000f, 1000f)), Is.True);
        }

        [Test]
        public void InventedMapsHaveNeighboursAround()
        {
            TerrainMap map = Invented();
            Assert.That(TerritoryLayer.At(map, float2.zero), Is.EqualTo(TerritorySet.Governed));
            Assert.That(TerritoryLayer.At(map, new float2(1000f, 0f)), Is.EqualTo(3), "east");
            Assert.That(TerritoryLayer.At(map, new float2(0f, -1000f)), Is.EqualTo(4), "south");
            Assert.That(TerritoryLayer.MayPlan(map, new float2(1000f, 0f), inScenarioEditor: false), Is.False);
            Assert.That(TerritoryLayer.MayPlan(map, new float2(1000f, 0f), inScenarioEditor: true), Is.True);
        }

        [Test]
        public void SavesRebuildTheDefaultTerritoryFromTheDescription()
        {
            TerrainMap map = Invented();
            TerrainMap rebuilt = MapStorage.FromDescription(MapStorage.Describe(map, "Invented"), null, out _);
            Assert.That(rebuilt.Territory.Kind, Is.EqualTo(TerritoryKind.Default));
            Assert.That(TerritoryLayer.At(rebuilt, new float2(1000f, 0f)), Is.EqualTo(3));

            var older = new TerrainMap(MapDefinition.Create(2048f, 2048f, 8f), new FlatHeightSource(5f));
            Assert.That(MapStorage.FromDescription(MapStorage.Describe(older, "Old"), null, out _).Territory.Kind, Is.EqualTo(TerritoryKind.Whole));
        }

        [Test]
        public void GeneratedMapFoldersGetTheDefault()
        {
            MapDefinition d = MapDefinition.Create(2048f, 2048f, 8f);
            MapStorage.WriteProcedural(m_Folder, "Invented", d, ProceduralSettings.Default(3));
            Assert.That(MapStorage.Load(m_Folder, out _).Territory.Kind, Is.EqualTo(TerritoryKind.Default));
        }

        [Test]
        public void ImportedBoundariesAreStoredWithTheMap()
        {
            MapDefinition d = MapDefinition.Create(2048f, 2048f, 8f);
            MapStorage.WriteProcedural(m_Folder, "Real", d, ProceduralSettings.Default(3));

            var set = new TerritorySet { Kind = TerritoryKind.Imported, Country = "PT", AdminLevel = 7, Attribution = AdminBoundaries.Attribution };
            var lisboa = new Municipality { Number = TerritorySet.Governed, Name = "Lisboa", OsmId = 5400890, AdminLevel = 7 };
            lisboa.AddRing(new[] { new BoundaryPoint(-500, -1100), new BoundaryPoint(500, -1100), new BoundaryPoint(500, 1100), new BoundaryPoint(-500, 1100) });
            var oeiras = new Municipality { Number = 2, Name = "Oeiras", OsmId = 5400891, AdminLevel = 7 };
            oeiras.AddRing(new[] { new BoundaryPoint(-1100, -1100), new BoundaryPoint(-500, -1100), new BoundaryPoint(-500, 1100), new BoundaryPoint(-1100, 1100) });
            set.Add(lisboa);
            set.Add(oeiras);
            MapStorage.WriteTerritory(m_Folder, d, set);

            TerrainMap map = MapStorage.Load(m_Folder, out _);
            Assert.That(map.Territory.Kind, Is.EqualTo(TerritoryKind.Imported));
            Assert.That(map.Territory.Country, Is.EqualTo("PT"));
            Assert.That(TerritoryLayer.NameOf(map, TerritorySet.Governed), Is.EqualTo("Lisboa"));
            Assert.That(TerritoryLayer.NameOf(map, 2), Is.EqualTo("Oeiras"));
            Assert.That(TerritoryLayer.At(map, float2.zero), Is.EqualTo(TerritorySet.Governed));
            Assert.That(TerritoryLayer.At(map, new float2(-800f, 0f)), Is.EqualTo(2));
            Assert.That(TerritoryLayer.At(map, new float2(800f, 0f)), Is.EqualTo(TerritorySet.Outside));
        }

        [Test]
        public void OnlyTheScenarioEditorRedrawsTheBoundaryAndItSaves()
        {
            TerrainMap map = Invented();
            Assert.That(TerritoryLayer.Paint(map, new float2(1000f, 0f), 40f, TerritorySet.Governed, inScenarioEditor: false), Is.EqualTo(-1));
            Assert.That(TerritoryLayer.Paint(map, new float2(1000f, 0f), 40f, TerritorySet.Governed, inScenarioEditor: true), Is.GreaterThan(0));
            Assert.That(TerritoryLayer.IsGoverned(map, new float2(1000f, 0f)), Is.True);

            using var stream = new MemoryStream();
            MapStorage.WriteLayerChanges(map.TerritoryCells, new BinaryWriter(stream));
            stream.Position = 0;
            TerrainMap other = Invented();
            MapStorage.ReadLayerChanges(other, new BinaryReader(stream));
            Assert.That(TerritoryLayer.IsGoverned(other, new float2(1000f, 0f)), Is.True);
        }

        [Test]
        public void DistrictsArePaintedOnlyInsideTheMunicipality()
        {
            TerrainMap map = Invented();
            map.Districts.Create("Centro", null, out byte centro);
            Assert.That(DistrictLayer.Paint(map, new float2(1000f, 0f), 30f, centro), Is.EqualTo(0));
            Assert.That(DistrictLayer.Paint(map, float2.zero, 30f, centro), Is.GreaterThan(0));
        }

        [Test]
        public void AGamesPlanChangesOnlyInsideTheMunicipality()
        {
            TerrainMap map = Invented();
            var stroke = new[] { new float2(720f, 0f) };
            LandUsePlanning.Change(map, stroke, 150f, LandUse.Residential, PlanAuthority.Politics, isScenarioEditor: false);
            Assert.That((LandUse)map.LandUsePlan.At(new float2(650f, 0f)), Is.EqualTo(LandUse.Residential));
            Assert.That((LandUse)map.LandUsePlan.At(new float2(820f, 0f)), Is.Not.EqualTo(LandUse.Residential), "the neighbour's land");

            LandUsePlanning.Change(map, stroke, 150f, LandUse.Residential, PlanAuthority.ScenarioEditor, isScenarioEditor: true);
            Assert.That((LandUse)map.LandUsePlan.At(new float2(820f, 0f)), Is.EqualTo(LandUse.Residential), "the scenario editor plans anywhere");
        }
    }
}
