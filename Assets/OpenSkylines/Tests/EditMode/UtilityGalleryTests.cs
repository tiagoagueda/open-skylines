using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Underground;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Simulation.Underground;
using OpenSkylines.Simulation.Utilities;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>Utility galleries placed in a world: building them, lines routed through them, the underground index and saving.</summary>
    public class UtilityGalleryTests
    {
        World m_World;
        EntityManager Em => m_World.EntityManager;

        [SetUp]
        public void SetUp()
        {
            m_World = new World("Gallery Test World");
            MapSession.Open(new TerrainMap(MapDefinition.Create(2048f, 2048f, 8f), new FlatHeightSource(10f)), "Flat");
        }

        [TearDown]
        public void TearDown()
        {
            MapSession.Close();
            GroundModel.Current = null;
            m_World.Dispose();
        }

        Entity Gallery(string type, float3 a, float3 b)
        {
            var build = new BuildUtilityGalleryCommand(type, a, b, editor: true);
            build.Apply(Em, 0);
            Assert.That(build.Built, Is.Not.EqualTo(Entity.Null), build.Reason);
            return build.Built;
        }

        int Count<T>() where T : unmanaged, IComponentData
        {
            using EntityQuery q = Em.CreateEntityQuery(ComponentType.ReadOnly<T>());
            return q.CalculateEntityCount();
        }

        [Test]
        public void ALineDrawnAlongAGalleryIsLaidInsideForLess()
        {
            Entity gallery = Gallery("gallery.standard", new float3(-100f, 0f, 0f), new float3(100f, 0f, 0f));
            Assert.That(UtilityGalleryEditor.Check(Em, UtilityGalleries.Type("gallery.standard"), new float3(-100f, 0f, 300f), new float3(100f, 0f, 300f), true, out long price),
                Is.Null);
            // Priced by the ground the map's geology puts at its middle (MapSession.Open sets GroundModel.Current), not always soil.
            GalleryType standard = UtilityGalleries.Type("gallery.standard");
            DigClass ground = GroundModel.Current.DigClassAt(0f, 300f, UtilityGalleries.Cover + standard.OuterHeight * 0.5f);
            Assert.That(price, Is.EqualTo(UtilityGalleries.CostCents(standard, 200f, ground)), $"200 m in {ground}");

            LineType main = UtilityCatalog.Line("water.pipe_200");
            Entity line = UtilityEditor.BuildLine(Em, main, new float3(-90f, 0f, 1f), new float3(90f, 0f, -1f), true, out string reason, out long cost);
            Assert.That(line, Is.Not.EqualTo(Entity.Null), reason);
            Assert.That(Em.HasComponent<InGallery>(line), Is.True);
            Assert.That(Em.GetComponentData<InGallery>(line).Gallery, Is.EqualTo(gallery));
            long trench = (long)(main.CostCentsPerKm * (double)Em.GetComponentData<UtilityLine>(line).Length / 1000.0);
            Assert.That(cost, Is.EqualTo(UtilityGalleries.LineCostCents(trench)));

            // A line across the gallery, not along it, is buried as usual.
            Entity across = UtilityEditor.BuildLine(Em, UtilityCatalog.Line("power.lv_cable"), new float3(0f, 0f, -150f), new float3(0f, 0f, -40f), true, out reason, out _);
            Assert.That(across, Is.Not.EqualTo(Entity.Null), reason);
            Assert.That(Em.HasComponent<InGallery>(across), Is.False);

            // The index holds the gallery, not the main inside it.
            List<UndergroundVolume> volumes = UndergroundIndex.Collect(Em);
            Assert.That(volumes.Exists(v => v.Kind == UndergroundKind.Gallery && v.Owner.Index == gallery.Index), Is.True);
            Assert.That(volumes.Exists(v => v.Kind == UndergroundKind.UtilityLine && v.Owner.Index == line.Index), Is.False);
            UndergroundVolume piece = volumes.Find(v => v.Kind == UndergroundKind.Gallery);
            Assert.That(10f - piece.Top, Is.EqualTo(UtilityGalleries.Cover).Within(1e-3f), "its roof a metre under the street");

            // Not removed while a line runs in it.
            var remove = new RemoveUtilityGalleryCommand(new float3(0f, 0f, 0f));
            remove.Apply(Em, 0);
            Assert.That(remove.Removed, Is.False);
            Assert.That(remove.Reason, Is.Not.Null);
        }

        [Test]
        public void AFullGalleryTakesNoMoreLines()
        {
            Gallery("gallery.compact", new float3(-60f, 0f, 0f), new float3(60f, 0f, 0f));
            LineType cable = UtilityCatalog.Line("power.lv_cable");
            int room = UtilityGalleries.Type("gallery.compact").Space / UtilityGalleries.Space(cable.Kind, cable.Rating);
            for (int i = 0; i < room; i++)
            {
                Entity e = UtilityEditor.BuildLine(Em, cable, new float3(-50f, 0f, 0f), new float3(50f, 0f, 0f), true, out string reason, out _);
                Assert.That(e, Is.Not.EqualTo(Entity.Null), reason);
                Assert.That(Em.HasComponent<InGallery>(e), Is.True);
            }

            Assert.That(UtilityEditor.CheckLine(Em, cable, new float3(-50f, 0f, 0f), new float3(50f, 0f, 0f), true), Is.EqualTo("The utility gallery is full."));
        }

        [Test]
        public void GalleriesJoinEndToEndButNotAcrossEachOther()
        {
            Gallery("gallery.standard", new float3(-100f, 0f, 0f), new float3(0f, 0f, 0f));
            Gallery("gallery.standard", new float3(0f, 0f, 0f), new float3(100f, 0f, 0f));
            Assert.That(Count<UtilityGallery>(), Is.EqualTo(2));

            var across = new BuildUtilityGalleryCommand("gallery.standard", new float3(-50f, 0f, -50f), new float3(-50f, 0f, 50f), editor: true);
            across.Apply(Em, 0);
            Assert.That(across.Built, Is.EqualTo(Entity.Null));
            Assert.That(across.Reason, Is.EqualTo("Runs into a utility gallery."));
        }

        [Test]
        public void GalleriesAndTheLinesInThemAreSaved()
        {
            Gallery("gallery.twin", new float3(-100f, 0f, 0f), new float3(100f, 0f, 0f));
            Entity gas = UtilityEditor.BuildLine(Em, UtilityCatalog.Line("gas.pipe_110"), new float3(-80f, 0f, 0f), new float3(80f, 0f, 0f), true, out string reason, out _);
            Assert.That(gas, Is.Not.EqualTo(Entity.Null), reason);
            Assert.That(Em.HasComponent<InGallery>(gas), Is.True, "gas in the twin gallery's own cell");

            var sections = new Core.Saving.SaveSection[] { new UtilitySaveSection(), new GallerySaveSection() };
            List<Core.Saving.SaveChunk> chunks = Core.Saving.WorldSaver.Capture(Em, sections, new List<string>());
            using var other = new World("Gallery Load World");
            Core.Saving.WorldSaver.Restore(other.EntityManager, chunks, sections, new List<string>());

            using EntityQuery galleries = other.EntityManager.CreateEntityQuery(typeof(UtilityGallery));
            using NativeArray<UtilityGallery> loaded = galleries.ToComponentDataArray<UtilityGallery>(Allocator.Temp);
            Assert.That(loaded.Length, Is.EqualTo(1));
            Assert.That(loaded[0].Type.ToString(), Is.EqualTo("gallery.twin"));
            Assert.That(loaded[0].Length, Is.EqualTo(200f).Within(0.01f));

            using EntityQuery inside = other.EntityManager.CreateEntityQuery(typeof(InGallery), typeof(UtilityLine));
            using NativeArray<InGallery> links = inside.ToComponentDataArray<InGallery>(Allocator.Temp);
            Assert.That(links.Length, Is.EqualTo(1));
            Assert.That(other.EntityManager.HasComponent<UtilityGallery>(links[0].Gallery), Is.True, "the line points at the loaded gallery");
        }
    }
}
