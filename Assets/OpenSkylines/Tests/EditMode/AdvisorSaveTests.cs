using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Advisors;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Saving;
using OpenSkylines.Simulation.Advisors;
using Unity.Entities;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The advisors' memory in a save (#447): the player who saved it gets it
    /// back and is not told again; another player (a joiner of the
    /// coordinator's snapshot) starts from what they heard, nothing. Unity only.
    /// </summary>
    public class AdvisorSaveTests
    {
        static readonly long Start = GameCalendar.ToMilliseconds(2026, 1, 1, 6);

        sealed class SaysTwo : AdvisorCheck
        {
            public override string Id => "test.says-two";
            public override NotificationArea Area => NotificationArea.Transport;

            public override bool Evaluate(AdvisorReadings readings, out Advice advice)
            {
                advice = new Advice(2, Importance.Warning, "Title", "Body", "Fix");
                return true;
            }
        }

        static readonly SaveSection[] Sections = { new ClockSaveSection(), new AdvisorSaveSection() };
        readonly List<World> m_Worlds = new List<World>();
        int m_Player;

        [SetUp]
        public void SetUp() => m_Player = GovernanceSession.LocalPlayer;

        [TearDown]
        public void TearDown()
        {
            foreach (World w in m_Worlds)
            {
                if (w.IsCreated) w.Dispose();
            }

            m_Worlds.Clear();
            GovernanceSession.LocalPlayer = m_Player;
        }

        AdvisorSystem NewAdvisors()
        {
            var world = new World("Advisor save " + m_Worlds.Count);
            m_Worlds.Add(world);
            ClockSaveSection.Set(world.EntityManager, SimClock.Create(1, Start));
            AdvisorSystem system = world.CreateSystemManaged<AdvisorSystem>();
            system.Board.Checks.Clear();
            system.Board.Checks.Add(new SaysTwo());
            return system;
        }

        List<SaveChunk> SavedBy(int player)
        {
            GovernanceSession.LocalPlayer = player;
            AdvisorSystem a = NewAdvisors();
            Assert.That(a.Board.Run(new AdvisorReadings { CalendarMs = Start }), Has.Count.EqualTo(1));
            return WorldSaver.Capture(a.World.EntityManager, Sections, new List<string>());
        }

        [Test]
        public void ThePlayerWhoSavedKeepsTheMemory()
        {
            List<SaveChunk> saved = SavedBy(0);
            AdvisorSystem b = NewAdvisors();
            WorldSaver.Restore(b.World.EntityManager, saved, Sections, new List<string>());
            Assert.That(b.MemoryOwner, Is.EqualTo(0));
            b.CheckMemoryOwner();
            Assert.That(b.Board.Remembered("test.says-two"), Is.EqualTo(2));
            Assert.That(b.Board.Run(new AdvisorReadings { CalendarMs = Start, PlayTick = AdvisorBoard.LookTicks }), Is.Empty, "not told again");
        }

        [Test]
        public void AJoinerStartsFromWhatItHeard()
        {
            List<SaveChunk> saved = SavedBy(0);
            AdvisorSystem joiner = NewAdvisors();
            WorldSaver.Restore(joiner.World.EntityManager, saved, Sections, new List<string>());
            GovernanceSession.LocalPlayer = 1; // set by the join after the snapshot is read
            joiner.CheckMemoryOwner();
            Assert.That(joiner.Board.Remembered("test.says-two"), Is.EqualTo(0));
            Assert.That(joiner.Board.Run(new AdvisorReadings { CalendarMs = Start, PlayTick = AdvisorBoard.LookTicks }), Has.Count.EqualTo(1),
                "the joiner hears the standing advice once");
        }
    }
}
