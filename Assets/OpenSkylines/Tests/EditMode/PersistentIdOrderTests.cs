using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Saving;
using Unity.Entities;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Entities created without a persistent id get one at the next save or
    /// hash round in the same order on every machine (#506): a host that
    /// reused freed entity indices and a joiner that just loaded its snapshot
    /// number the same new entities alike, so they save the same bytes.
    /// Unity only.
    /// </summary>
    public class PersistentIdOrderTests
    {
        struct IdProbe : IComponentData
        {
            public int Value;
            public Entity Other; // an index: left out of the order
        }

        struct Padded : IComponentData
        {
            public byte Small;     // 3 bytes of padding follow
            public int Big;
            public Entity Link;    // an index: left out
            public Unity.Mathematics.float2 At;
        }

        /// <summary>The order reads defined fields only: never the padding (whatever memory held), never Entity fields.</summary>
        [Test]
        public void TheOrderReadsFieldsNotPadding()
        {
            List<(int Offset, int Size)> spans = WorldSaver.FieldSpans(typeof(Padded));
            Assert.That(spans, Is.EqualTo(new List<(int, int)> { (0, 1), (4, 4), (16, 4), (20, 4) }));
        }

        sealed class ProbeSection : SaveSection
        {
            public override string Id => "test.id-probe";
            public override int Version => 1;
            public override int Order => 500;
            public override ComponentType[] OwnedComponents => new[] { ComponentType.ReadOnly<IdProbe>() };

            public override void Write(SaveWriter w)
            {
                List<Entity> probes = w.Owned(ComponentType.ReadOnly<IdProbe>());
                w.Out.Write(probes.Count);
                foreach (Entity e in probes)
                {
                    w.WriteOwned(e);
                    w.Out.Write(w.EntityManager.GetComponentData<IdProbe>(e).Value);
                }
            }

            public override void Read(SaveReader r)
            {
                int n = r.ReadCount(12);
                for (int i = 0; i < n; i++)
                {
                    Entity e = r.ReadEntity();
                    r.EntityManager.AddComponentData(e, new IdProbe { Value = r.In.ReadInt32() });
                }
            }
        }

        static readonly SaveSection[] Sections = { new ClockSaveSection(), new ProbeSection() };

        readonly List<World> m_Worlds = new List<World>();

        [TearDown]
        public void TearDown()
        {
            foreach (World w in m_Worlds)
            {
                if (w.IsCreated) w.Dispose();
            }

            m_Worlds.Clear();
        }

        EntityManager NewWorld(string name)
        {
            var world = new World(name);
            m_Worlds.Add(world);
            ClockSaveSection.Set(world.EntityManager, SimClock.Create(1234, GameCalendar.DefaultStartMs));
            return world.EntityManager;
        }

        static Entity Probe(EntityManager em, int value, bool withId)
        {
            Entity e = em.CreateEntity(typeof(IdProbe));
            em.SetComponentData(e, new IdProbe { Value = value, Other = e });
            if (withId) PersistentIds.Assign(em, e);
            return e;
        }

        static byte[] Section(EntityManager em, string id) =>
            WorldSaver.Capture(em, Sections, new List<string>()).First(c => c.Id == id).Data;

        [Test]
        public void NewEntitiesAfterALoadGetTheIdsTheyGetOnTheHost()
        {
            // The host: ten probes, three destroyed, so their indices are free to be reused (last freed first).
            EntityManager host = NewWorld("Host");
            var made = new List<Entity>();
            for (int i = 0; i < 10; i++) made.Add(Probe(host, i * 10, withId: true));
            foreach (int i in new[] { 2, 5, 8 }) host.DestroyEntity(made[i]);

            // The joiner loads the host's snapshot: the seven left, on fresh indices.
            List<SaveChunk> snapshot = WorldSaver.Capture(host, Sections, new List<string>());
            EntityManager joiner = NewWorld("Joiner");
            WorldSaver.Restore(joiner, snapshot, Sections, new List<string>());

            // Both run the same tick: three probes made without ids, in the same order.
            foreach (EntityManager em in new[] { host, joiner })
            {
                Probe(em, 3, withId: false);
                Probe(em, 1, withId: false);
                Probe(em, 2, withId: false);
            }

            CollectionAssert.AreEqual(Section(host, WorldSaver.EntitiesChunk), Section(joiner, WorldSaver.EntitiesChunk));
            CollectionAssert.AreEqual(Section(host, "test.id-probe"), Section(joiner, "test.id-probe"),
                "the same probes have the same ids on both machines");
        }
    }
}
