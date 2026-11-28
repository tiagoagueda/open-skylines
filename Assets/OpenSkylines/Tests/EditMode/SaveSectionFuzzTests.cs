using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using Unity.Entities;
using UnityEngine.TestTools;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Every save section's reader on hostile bytes (#444), as a joiner reads
    /// the save another player sent: huge counts at every position, all bits
    /// set, random bytes. Each load must either go ahead or be refused as a
    /// damaged save (<see cref="InvalidDataException"/>), quickly, and never
    /// run out of memory or throw anything else. Like the network messages'
    /// fuzz tests. Unity only (the sections read into ECS worlds).
    /// </summary>
    public class SaveSectionFuzzTests
    {
        /// <summary>
        /// Left out: the map's section opens the map its bytes describe, which
        /// the snapshot checks bound first (SaveSnapshotTests, MakeMapFolderLocal).
        /// </summary>
        static readonly HashSet<string> Skipped = new HashSet<string> { MapChunk.Id };

        World m_World;
        bool m_IgnoreFailing;

        [SetUp]
        public void SetUp()
        {
            m_IgnoreFailing = LogAssert.ignoreFailingMessages;
            LogAssert.ignoreFailingMessages = true; // readers may log what they skip
            GameSetup.Current = new GameSetup();
            MapSession.Open(new TerrainMap(MapDefinition.Create(1024f, 1024f, 8f), new ProceduralHeightSource(ProceduralSettings.Default(3))), "Fuzz hills");
        }

        [TearDown]
        public void TearDown()
        {
            if (m_World != null && m_World.IsCreated) m_World.Dispose();
            m_World = null;
            LogAssert.ignoreFailingMessages = m_IgnoreFailing;
            CommandQueue.Clear();
            NotificationFeed.Clear();
            GameSession.IsScenarioEditor = false;
            GameSession.TerraformSpent = 0;
            Core.Economy.EconomySession.Reset();
            Core.People.CityMarkets.Reset();
            Core.Territory.NeighbourSession.Clear();
            Core.Politics.NationalAssets.Reset();
            Core.Politics.PoliticsSession.Reset();
            Core.Politics.GovernanceSession.EndGame();
            Scripting.Scenarios.Clear();
            GameSetup.Current = new GameSetup();
            MapSession.Close();
        }

        /// <summary>The hostile payloads: int.MaxValue and -1 at every position of 64 zero bytes, all ones, and random bytes.</summary>
        static IEnumerable<byte[]> Payloads()
        {
            yield return Array.Empty<byte>();
            for (int at = 0; at <= 60; at++)
            {
                foreach (int value in new[] { int.MaxValue, -1, 1 << 28 })
                {
                    var bytes = new byte[64];
                    BitConverter.GetBytes(value).CopyTo(bytes, at);
                    yield return bytes;
                }
            }

            yield return Enumerable.Repeat((byte)0xFF, 256).ToArray();
            var random = new Random(444);
            for (int k = 0; k < 24; k++)
            {
                var bytes = new byte[random.Next(1, 512)];
                random.NextBytes(bytes);
                yield return bytes;
            }
        }

        static SaveChunk EmptyEntityTable() => new SaveChunk(WorldSaver.EntitiesChunk, 1, Combine(BitConverter.GetBytes(PersistentIds.First), BitConverter.GetBytes(0)));

        static byte[] Combine(byte[] a, byte[] b) => a.Concat(b).ToArray();

        [Test]
        public void EverySectionRefusesHostileBytesCleanly()
        {
            List<SaveSection> sections = SaveRegistry.Sections.Where(s => !Skipped.Contains(s.Id)).ToList();
            Assert.That(sections.Count, Is.GreaterThan(50), "the game's sections are found");
            List<byte[]> payloads = Payloads().ToList();
            var problems = new List<string>();
            int refused = 0, read = 0;
            foreach (SaveSection section in sections)
            {
                var watch = Stopwatch.StartNew();
                foreach (byte[] payload in payloads)
                {
                    if (m_World == null || !m_World.IsCreated) m_World = NewWorld();
                    var chunks = new List<SaveChunk> { EmptyEntityTable(), new SaveChunk(section.Id, section.Version, payload) };
                    try
                    {
                        WorldSaver.Restore(m_World.EntityManager, chunks, new[] { section }, new List<string>());
                        read++;
                    }
                    catch (InvalidDataException)
                    {
                        refused++;
                    }
                    catch (Exception e)
                    {
                        problems.Add($"{section.Id}: {e.GetType().Name} on {Describe(payload)}: {e.Message.Split('\n')[0]}");
                        // A world a reader left half-changed is not reused.
                        m_World.Dispose();
                        m_World = null;
                        break;
                    }
                }

                if (watch.Elapsed.TotalSeconds > 10)
                {
                    problems.Add($"{section.Id}: {watch.Elapsed.TotalSeconds:0.0} s for the hostile payloads (a loop by a count it did not check?)");
                }
            }

            Assert.That(problems, Is.Empty, $"{refused} refused, {read} read as harmless. Sections that do not bound their reads:\n" + string.Join("\n", problems));
            Assert.That(refused, Is.GreaterThan(0), "the payloads reach the readers");
        }

        static World NewWorld()
        {
            var world = new World("Save section fuzz");
            ClockSaveSection.Set(world.EntityManager, SimClock.Create(1234, GameCalendar.DefaultStartMs));
            return world;
        }

        static string Describe(byte[] payload)
        {
            if (payload.Length == 0) return "no bytes";
            string head = string.Join(" ", payload.Take(12).Select(b => b.ToString("x2")));
            return $"{payload.Length} bytes ({head}...)";
        }
    }
}
