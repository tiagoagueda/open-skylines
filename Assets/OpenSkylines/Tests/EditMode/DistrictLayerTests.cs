using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core.Districts;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>The map's district layer: painting, deleting, where each district is, saving (Unity).</summary>
    public class DistrictLayerTests
    {
        static TerrainMap NewMap() => new TerrainMap(MapDefinition.Create(2048f, 2048f, 8f), new FlatHeightSource(5f));

        [Test]
        public void EveryMapHasAnEmptyDistrictLayerAtThePlansCellSize()
        {
            TerrainMap map = NewMap();
            CategoryLayer layer = map.DistrictCells;
            Assert.That(layer, Is.Not.Null);
            Assert.That(layer.Name, Is.EqualTo(DistrictSet.LayerName));
            Assert.That(layer.CellFactor, Is.EqualTo(LandUsePlan.CellFactor));
            Assert.That(DistrictLayer.At(map, float2.zero), Is.EqualTo(DistrictSet.None));
            Assert.That(map.Districts.Count, Is.EqualTo(0));
        }

        [Test]
        public void PaintsOnlyDistrictsThatExist()
        {
            TerrainMap map = NewMap();
            Assert.That(DistrictLayer.Paint(map, float2.zero, 50f, 1), Is.EqualTo(-1));
            map.Districts.Create("Baixa", null, out byte baixa);
            map.Districts.Create("Alfama", null, out byte alfama);

            Assert.That(DistrictLayer.Paint(map, float2.zero, 50f, baixa), Is.GreaterThan(0));
            Assert.That(DistrictLayer.Paint(map, new float2(200f, 0f), 50f, alfama), Is.GreaterThan(0));
            Assert.That(DistrictLayer.At(map, float2.zero), Is.EqualTo(baixa));
            Assert.That(DistrictLayer.At(map, new float2(200f, 0f)), Is.EqualTo(alfama));

            // Painting over another district moves the land; erasing takes it out of all.
            DistrictLayer.Paint(map, new float2(200f, 0f), 20f, baixa);
            Assert.That(DistrictLayer.At(map, new float2(200f, 0f)), Is.EqualTo(baixa));
            DistrictLayer.Paint(map, float2.zero, 20f, DistrictSet.None);
            Assert.That(DistrictLayer.At(map, float2.zero), Is.EqualTo(DistrictSet.None));
        }

        [Test]
        public void ShapesFindEachDistrictAndClearingEmptiesOne()
        {
            TerrainMap map = NewMap();
            map.Districts.Create("Baixa", null, out byte baixa);
            map.Districts.Create("Alfama", null, out byte alfama);
            DistrictLayer.Paint(map, new float2(-300f, 0f), 60f, baixa);
            DistrictLayer.Paint(map, new float2(300f, 100f), 40f, alfama);

            Dictionary<byte, DistrictLayer.Shape> shapes = DistrictLayer.Shapes(map.DistrictCells);
            Assert.That(shapes.Keys, Is.EquivalentTo(new[] { baixa, alfama }));
            Assert.That(shapes[baixa].Cells, Is.GreaterThan(shapes[alfama].Cells));
            Assert.That(math.distance(shapes[baixa].LabelAt, new float2(-300f, 0f)), Is.LessThan(20f));
            Assert.That(DistrictLayer.At(map, shapes[alfama].LabelAt), Is.EqualTo(alfama), "the name sits inside its district");
            Assert.That(shapes[alfama].Min.x, Is.LessThan(300f));
            Assert.That(shapes[alfama].Max.x, Is.GreaterThan(300f));

            int cells = shapes[baixa].Cells;
            Assert.That(DistrictLayer.Clear(map.DistrictCells, baixa), Is.EqualTo(cells));
            Assert.That(DistrictLayer.At(map, new float2(-300f, 0f)), Is.EqualTo(DistrictSet.None));
            Assert.That(DistrictLayer.Shapes(map.DistrictCells).Keys, Is.EquivalentTo(new[] { alfama }));
        }

        [Test]
        public void ColoursFollowTheDistrictsAndRecolouringRedraws()
        {
            TerrainMap map = NewMap();
            map.Districts.Create("Baixa", 0x102030, out byte baixa);
            UnityEngine.Color32 c = DistrictLayer.Colour(map.Districts, baixa);
            Assert.That((c.r, c.g, c.b, c.a), Is.EqualTo(((byte)0x10, (byte)0x20, (byte)0x30, (byte)255)));
            Assert.That(DistrictLayer.Colour(map.Districts, DistrictSet.None).a, Is.EqualTo(0));
            Assert.That(DistrictLayer.Colour(map.Districts, 77).a, Is.EqualTo(0));

            uint revision = map.DistrictCells.Revision;
            map.DistrictCells.Touch();
            Assert.That(map.DistrictCells.Revision, Is.Not.EqualTo(revision));
        }

        [Test]
        public void TheCellsAreSavedWithTheMapsLayerChanges()
        {
            TerrainMap map = NewMap();
            map.Districts.Create("Baixa", null, out byte baixa);
            DistrictLayer.Paint(map, float2.zero, 50f, baixa);

            var stream = new MemoryStream();
            MapStorage.WriteLayerChanges(map.DistrictCells, new BinaryWriter(stream));
            stream.Position = 0;
            TerrainMap other = NewMap();
            MapStorage.ReadLayerChanges(other, new BinaryReader(stream));
            Assert.That(DistrictLayer.At(other, float2.zero), Is.EqualTo(baixa));
        }

        [Test]
        public void DistrictCommandsNeedThePlanningPermission()
        {
            Assert.That(CommandPermissions.For(new CreateDistrictCommand("Baixa")), Is.EqualTo(Permissions.PlanningDistricts));
            Assert.That(CommandPermissions.For(new RenameDistrictCommand(1, "Baixa")), Is.EqualTo(Permissions.PlanningDistricts));
            Assert.That(CommandPermissions.For(new SetDistrictColourCommand(1, 0)), Is.EqualTo(Permissions.PlanningDistricts));
            Assert.That(CommandPermissions.For(new DeleteDistrictCommand(1)), Is.EqualTo(Permissions.PlanningDistricts));
            Assert.That(CommandPermissions.For(new PaintDistrictCommand(float2.zero, 10f, 1)), Is.EqualTo(Permissions.PlanningDistricts));
            Assert.That(ToolPermissions.For("planning.districts"), Is.EqualTo(Permissions.PlanningDistricts));
            Assert.That(Permissions.Covers("planning.*", Permissions.PlanningDistricts), Is.True);
        }
    }
}
