using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Terrain;
using UnityEngine;
using UnityEngine.TestTools;

namespace OpenSkylines.Tests
{
    /// <summary>Climate files and time zones kept with a map folder (issue #341). Unity only: MapStorage uses JsonUtility.</summary>
    public class MapClimateStorageTests
    {
        string m_Folder;

        [SetUp]
        public void SetUp() => m_Folder = Path.Combine(Path.GetTempPath(), "OpenSkylinesClimateTest_" + System.Guid.NewGuid().ToString("N"));

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(m_Folder))
            {
                Directory.Delete(m_Folder, true);
            }
        }

        [Test]
        public void ARealMapKeepsItsZoneAndItsNearestStationsClimate()
        {
            MapDefinition d = MapDefinition.Create(1024f, 1024f, 8f);
            d.CentreLatitude = 41.80;
            d.CentreLongitude = -6.73;
            MapStorage.WriteTiles(m_Folder, "Bragança", d, new FlatHeightSource(700f));

            Assert.That(File.Exists(Path.Combine(m_Folder, ClimateFile.FileName)), Is.True);
            Assert.That(File.ReadAllText(Path.Combine(m_Folder, MapStorage.MapFileName)), Does.Contain("\"TimeZone\": \"Europe/Lisbon\""));

            TerrainMap map = MapStorage.Load(m_Folder, out _);
            Assert.That(map.TimeZoneId, Is.EqualTo("Europe/Lisbon"));
            Assert.That(map.Climate, Is.Not.Null);
            Assert.That(map.Climate.Name, Is.EqualTo("Bragança"));
            Assert.That(map.Climate.MeanTemperature, Is.EqualTo(ClimateCatalog.Named("Bragança").MeanTemperature));
        }

        [Test]
        public void AHandEditedClimateFileIsUsedAndABrokenOneFallsBack()
        {
            MapDefinition d = MapDefinition.Create(1024f, 1024f, 8f);
            d.CentreLatitude = 38.72;
            d.CentreLongitude = -9.14;
            MapStorage.WriteTiles(m_Folder, "Lisboa", d, new FlatHeightSource(50f));

            Climate wetter = ClimateCatalog.Lisbon;
            wetter.Name = "Wetter Lisbon";
            wetter.Precipitation[0] = 300f;
            MapStorage.WriteClimate(m_Folder, wetter, "edited");
            Assert.That(MapStorage.Load(m_Folder, out _).Climate.Precipitation[0], Is.EqualTo(300f));

            File.WriteAllText(Path.Combine(m_Folder, ClimateFile.FileName), "{ \"Name\": \"half\" }");
            LogAssert.Expect(LogType.Warning, new Regex("climate comes from the stations"));
            Assert.That(MapStorage.Load(m_Folder, out _).Climate, Is.Null);
        }

        [Test]
        public void AGeneratedMapKeepsItsChosenClimateInTheFolderAndInSaves()
        {
            MapDefinition d = MapDefinition.Create(2048f, 2048f, 8f);
            MapStorage.WriteProcedural(m_Folder, "Invented", d, ProceduralSettings.Default(5), "Funchal");
            TerrainMap map = MapStorage.Load(m_Folder, out _);
            Assert.That(map.ClimateName, Is.EqualTo("Funchal"));
            Assert.That(map.Climate.Name, Is.EqualTo("Funchal"));
            Assert.That(map.TimeZoneId, Is.EqualTo(TimeZones.DefaultId));

            // A generated map with no folder is rebuilt from its description in a save.
            var invented = new TerrainMap(d, new ProceduralHeightSource(ProceduralSettings.Default(5))) { ClimateName = "Porto", TimeZoneId = "Europe/Lisbon" };
            TerrainMap rebuilt = MapStorage.FromDescription(MapStorage.Describe(invented, "Invented"), null, out _);
            Assert.That(rebuilt.ClimateName, Is.EqualTo("Porto"));
            Assert.That(rebuilt.TimeZoneId, Is.EqualTo("Europe/Lisbon"));
        }

        [Test]
        public void OlderMapsWithoutZoneOrClimateStillOpen()
        {
            Directory.CreateDirectory(m_Folder);
            MapDefinition d = MapDefinition.Create(1024f, 1024f, 8f);
            // map.json as written before #341: no TimeZone, no Climate.
            string json = JsonUtility.ToJson(new OldMapFile { Version = 1, Name = "Old", Definition = d, Source = "flat", FlatHeight = 3f });
            File.WriteAllText(Path.Combine(m_Folder, MapStorage.MapFileName), json);
            TerrainMap map = MapStorage.Load(m_Folder, out string name);
            Assert.That(name, Is.EqualTo("Old"));
            Assert.That(map.TimeZoneId, Is.Null);
            Assert.That(map.ClimateName, Is.Null);
            Assert.That(map.Climate, Is.Null);
            Assert.That(ClimateCatalog.ForMap(map.Climate, map.ClimateName, double.NaN, double.NaN).Name, Is.EqualTo("Lisboa"));
        }

        [System.Serializable]
        class OldMapFile
        {
            public int Version;
            public string Name;
            public MapDefinition Definition;
            public string Source;
            public float FlatHeight;
        }
    }
}
