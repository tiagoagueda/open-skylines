using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Multiplayer;
using OpenSkylines.Core.Net;
using OpenSkylines.Core.Saving;
using OpenSkylines.Simulation.Multiplayer;
using Unity.Entities;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The multiplayer state hash on real ECS worlds (issue #372): two worlds
    /// built alike hash alike, section by section; changing one of them out
    /// of band changes exactly the hash of the section that saves what
    /// changed, so the desync report names that system. Unity only.
    /// </summary>
    public class MultiplayerHashTests
    {
        struct DesyncProbe : IComponentData
        {
            public int Value;
        }

        /// <summary>A system's section: every probe entity, in persistent-id order.</summary>
        sealed class ProbeSection : SaveSection
        {
            public override string Id => "test.desync-probe";
            public override int Version => 1;
            public override int Order => 500;
            public override ComponentType[] OwnedComponents => new[] { ComponentType.ReadOnly<DesyncProbe>() };

            public override void Write(SaveWriter w)
            {
                List<Entity> probes = w.Owned(ComponentType.ReadOnly<DesyncProbe>());
                w.Out.Write(probes.Count);
                foreach (Entity e in probes)
                {
                    w.WriteOwned(e);
                    w.Out.Write(w.EntityManager.GetComponentData<DesyncProbe>(e).Value);
                }
            }

            public override void Read(SaveReader r)
            {
                int n = r.In.ReadInt32();
                for (int i = 0; i < n; i++)
                {
                    Entity e = r.ReadEntity();
                    r.EntityManager.AddComponentData(e, new DesyncProbe { Value = r.In.ReadInt32() });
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

        World Build(string name)
        {
            var world = new World(name);
            m_Worlds.Add(world);
            EntityManager em = world.EntityManager;
            ClockSaveSection.Set(em, SimClock.Create(1234, GameCalendar.DefaultStartMs));
            for (int i = 0; i < 20; i++)
            {
                Entity e = em.CreateEntity(typeof(DesyncProbe));
                em.SetComponentData(e, new DesyncProbe { Value = i * 7 });
                PersistentIds.Assign(em, e);
            }

            return world;
        }

        static Entity ProbeWithId(EntityManager em, ulong id)
        {
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<DesyncProbe>(), ComponentType.ReadOnly<PersistentId>());
            using Unity.Collections.NativeArray<Entity> all = q.ToEntityArray(Unity.Collections.Allocator.Temp);
            return all.First(e => em.GetComponentData<PersistentId>(e).Value == id);
        }

        [Test]
        public void TheSectionHashesNameTheSystemThatDiffers()
        {
            EntityManager a = Build("A").EntityManager;
            EntityManager b = Build("B").EntityManager;

            SectionHashSet ha = MultiplayerHash.Full(a, 9, Sections);
            SectionHashSet hb = MultiplayerHash.Full(b, 9, Sections);
            Assert.That(ha.Sections.Select(s => s.Id), Has.Member("test.desync-probe"));
            Assert.That(ha.Sections.Select(s => s.Id), Has.Member("core.clock"));
            Assert.That(hb.Combined, Is.EqualTo(ha.Combined), "built alike, hashed alike");
            Assert.That(DesyncJudge.DifferingSections(ha.Sections, hb.Sections), Is.Empty);

            // Out of band: one probe's value changes on B only.
            ulong id = PersistentIds.First + 5;
            Entity e = ProbeWithId(b, id);
            DesyncProbe original = b.GetComponentData<DesyncProbe>(e);
            Assert.That(a.GetComponentData<DesyncProbe>(ProbeWithId(a, id)).Value, Is.EqualTo(original.Value), "the same probe on both");
            b.SetComponentData(e, new DesyncProbe { Value = -1 });

            hb = MultiplayerHash.Full(b, 9, Sections);
            Assert.That(hb.Combined, Is.Not.EqualTo(ha.Combined));
            Assert.That(DesyncJudge.DifferingSections(ha.Sections, hb.Sections), Is.EqualTo(new[] { "test.desync-probe" }), "the probe's system, and nothing else");

            // And the clock, when it is the clock that differs.
            ClockSaveSection.Set(a, SimClock.Create(4321, GameCalendar.DefaultStartMs));
            b.SetComponentData(e, original);
            ha = MultiplayerHash.Full(a, 9, Sections);
            hb = MultiplayerHash.Full(b, 9, Sections);
            Assert.That(DesyncJudge.DifferingSections(ha.Sections, hb.Sections), Is.EqualTo(new[] { "core.clock" }));
        }

        [Test]
        public void ARoundHashesOnlyItsWindowAndTheJudgeAndTrackerNameTheSection()
        {
            EntityManager a = Build("A").EntityManager;
            EntityManager b = Build("B").EntityManager;
            Entity e = ProbeWithId(b, PersistentIds.First + 3);
            b.SetComponentData(e, new DesyncProbe { Value = 999 });

            // One section a round besides the clock: the probe is the only other, so every round has it.
            SectionHashSet ha = MultiplayerHash.Sections(a, 19, 2, 1, Sections);
            SectionHashSet hb = MultiplayerHash.Sections(b, 19, 2, 1, Sections);
            Assert.That(ha.Sections.Select(s => s.Id), Is.EquivalentTo(new[] { WorldSaver.EntitiesChunk, "core.clock", "test.desync-probe" }));

            var tracker = new DesyncTracker(() => 0) { LocalPlayer = 0, Coordinator = 0, Members = () => new[] { 0, 1 } };
            DesyncFinding found = null;
            tracker.Found += f => found = f;
            tracker.OwnHash(ha);
            tracker.PeerHash(1, 19, hb.Combined);
            tracker.PeerSections(1, 19, hb.Sections);
            tracker.Update();
            Assert.That(found, Is.Not.Null);
            Assert.That(found.NewlyDiverged, Is.EqualTo(new[] { 1 }), "two players: the coordinator wins");
            Assert.That(found.DifferingByPlayer[1], Is.EqualTo(new[] { "test.desync-probe" }));
        }

        [Test]
        public void TheTimelineAndCameraAreNotPartOfTheHash()
        {
            Assert.That(DesyncHashPlan.LocalOnly, Has.Member(new NotificationSaveSection().Id));
            Assert.That(SaveRegistry.Sections.Select(s => s.Id), Has.Member("core.notifications"), "the id the plan leaves out is real");
            Assert.That(DesyncHashPlan.Window(SaveRegistry.Sections.Select(s => s.Id), 0, 0), Has.No.Member("core.notifications"));
            Assert.That(NetCodec.ProtocolVersion, Is.GreaterThanOrEqualTo(2), "SectionHashes is in the protocol");
        }
    }
}
