using System;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Zoning;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>The map's protected-areas layer: painting it, what it refuses, and saving it with the map and the game (Unity).</summary>
    public class ProtectedAreaLayerTests
    {
        static TerrainMap FlatMap() => new TerrainMap(MapDefinition.Create(2048f, 2048f, 8f), new FlatHeightSource(10f));

        static ZoneRules Zone(int index, string id, string group, LandUse plan) => new ZoneRules
        {
            Index = index, Id = id, Name = id, Group = group, PlanClasses = new[] { plan }, MaxHeight = 10f,
        };

        [TearDown]
        public void TearDown() => ZoneCatalog.Clear();

        [Test]
        public void MapsStartWithNothingProtected()
        {
            using TerrainMap map = FlatMap();
            Assert.That(map.ProtectedCells.CellFactor, Is.EqualTo(ProtectedAreaRules.CellFactor));
            Assert.That(map.ProtectedCells.IsSparse, Is.True);
            Assert.That(ProtectedAreas.At(map, float2.zero), Is.EqualTo(ProtectedKind.None));
        }

        [Test]
        public void OnlyTheScenarioEditorPaintsAndKindsCombine()
        {
            using TerrainMap map = FlatMap();
            Assert.That(ProtectedAreas.Paint(map, float2.zero, 50f, ProtectedKind.Heritage, true, inScenarioEditor: false), Is.EqualTo(-1));
            Assert.That(ProtectedAreas.Paint(map, float2.zero, 50f, ProtectedKind.Heritage, true, inScenarioEditor: true), Is.GreaterThan(0));
            Assert.That(ProtectedAreas.Paint(map, new float2(40f, 0f), 50f, ProtectedKind.FloodPlain, true, inScenarioEditor: true), Is.GreaterThan(0));
            Assert.That(ProtectedAreas.At(map, new float2(20f, 0f)), Is.EqualTo(ProtectedKind.Heritage | ProtectedKind.FloodPlain));
            Assert.That(ProtectedAreas.At(map, new float2(-40f, 0f)), Is.EqualTo(ProtectedKind.Heritage));

            Assert.That(ProtectedAreas.Paint(map, float2.zero, 200f, ProtectedKind.Heritage, false, inScenarioEditor: true), Is.GreaterThan(0));
            Assert.That(ProtectedAreas.At(map, new float2(20f, 0f)), Is.EqualTo(ProtectedKind.FloodPlain), "taking one kind off leaves the others");
            Assert.That(ProtectedAreas.At(map, new float2(-40f, 0f)), Is.EqualTo(ProtectedKind.None));
        }

        [Test]
        public void ZoningIsRefusedWithAReasonAndClearedWhenProtected()
        {
            ZoneCatalog.Set(new[] { Zone(0, "houses", "residential", LandUse.Residential), Zone(1, "works", "industrial", LandUse.IndustrialLight) }, null);
            using TerrainMap map = FlatMap();
            map.LandUsePlan.Paint(new float2(-300f, 0f), 150f, (byte)LandUse.Residential);
            map.LandUsePlan.Paint(new float2(300f, 0f), 150f, (byte)LandUse.IndustrialLight);
            ProtectedAreas.Paint(map, new float2(-300f, 0f), 60f, ProtectedKind.Nature, true, inScenarioEditor: true);
            ProtectedAreas.Paint(map, new float2(300f, 0f), 60f, ProtectedKind.FloodPlain, true, inScenarioEditor: true);

            ZoneRules houses = ZoneCatalog.Find("houses"), works = ZoneCatalog.Find("works");
            ZoningMap.Paint(map, new float2(-300f, 0f), 150f, houses);
            ZoningMap.Paint(map, new float2(300f, 0f), 150f, works);
            Assert.That(ZoningMap.ZoneAt(map, new float2(-300f, 0f)), Is.Null, "nature reserve");
            Assert.That(ZoningMap.ZoneAt(map, new float2(-200f, 0f))?.Id, Is.EqualTo("houses"), "outside the reserve");
            Assert.That(ZoningMap.Refusal(map, houses, new float2(-300f, 0f)), Is.EqualTo(ProtectedAreaRules.ZoneRefusal(ProtectedKind.Nature, "residential")));
            Assert.That(ZoningMap.ZoneAt(map, new float2(300f, 0f))?.Id, Is.EqualTo("works"), "a flood plain takes industry");
            Assert.That(ZoningMap.Refusal(map, houses, new float2(300f, 0f)), Is.Not.Null);

            // Protecting zoned land clears the zoning it now refuses.
            ProtectedAreas.Paint(map, new float2(-200f, 0f), 30f, ProtectedKind.Heritage, true, inScenarioEditor: true);
            Assert.That(ZoningMap.ZoneAt(map, new float2(-200f, 0f)), Is.Null);
        }

        [Test]
        public void BuildingsAreRefusedOutsideTheScenarioEditor()
        {
            using TerrainMap map = FlatMap();
            ProtectedAreas.Paint(map, float2.zero, 60f, ProtectedKind.FloodPlain, true, inScenarioEditor: true);
            Assert.That(ProtectedAreas.BuildingRefusal(map, float2.zero, ProtectedBuilding.PublicService, inScenarioEditor: false), Is.Not.Null);
            Assert.That(ProtectedAreas.BuildingRefusal(map, float2.zero, ProtectedBuilding.PublicService, inScenarioEditor: true), Is.Null);
            Assert.That(ProtectedAreas.BuildingRefusal(map, float2.zero, ProtectedBuilding.Utility, inScenarioEditor: false), Is.Null);
            Assert.That(ProtectedAreas.BuildingRefusal(map, new float2(500f, 0f), ProtectedBuilding.PublicService, inScenarioEditor: false), Is.Null);
        }

        [Test]
        public void ChangesSaveWithTheGameAndTheMap()
        {
            using TerrainMap map = FlatMap();
            ProtectedAreas.Paint(map, new float2(100f, 100f), 40f, ProtectedKind.Nature | ProtectedKind.Heritage, true, inScenarioEditor: true);

            using (var stream = new MemoryStream())
            {
                MapStorage.WriteLayerChanges(map.ProtectedCells, new BinaryWriter(stream));
                stream.Position = 0;
                using TerrainMap other = FlatMap();
                MapStorage.ReadLayerChanges(other, new BinaryReader(stream));
                Assert.That(ProtectedAreas.At(other, new float2(100f, 100f)), Is.EqualTo(ProtectedKind.Nature | ProtectedKind.Heritage));
            }

            string folder = Path.Combine(Path.GetTempPath(), "os_protected_" + Guid.NewGuid().ToString("N"));
            try
            {
                MapStorage.WriteEdited(folder, map, "Protected", null);
                TerrainMap loaded = MapStorage.Load(folder, out _);
                Assert.That(ProtectedAreas.At(loaded, new float2(100f, 100f)), Is.EqualTo(ProtectedKind.Nature | ProtectedKind.Heritage));
                Assert.That(ProtectedAreas.At(loaded, new float2(-500f, 0f)), Is.EqualTo(ProtectedKind.None));
                Assert.That(loaded.ProtectedCells.OverrideTileCount, Is.EqualTo(0), "baked into the map's originals");
                loaded.Dispose();
            }
            finally
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        }
    }
}
