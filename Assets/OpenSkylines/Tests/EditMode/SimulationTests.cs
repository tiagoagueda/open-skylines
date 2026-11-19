using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Simulation;
using Unity.Entities;

namespace OpenSkylines.Tests
{
    public class SimulationTests
    {
        World m_World;

        [SetUp]
        public void SetUp()
        {
            m_World = new World("OpenSkylines Test World");
            CommandQueue.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            CommandQueue.Clear();
            m_World.Dispose();
        }

        SimClock Clock()
        {
            using var query = m_World.EntityManager.CreateEntityQuery(typeof(SimClock));
            return query.GetSingleton<SimClock>();
        }

        [Test]
        public void ClockStartsAtZeroAndAdvancesOncePerUpdate()
        {
            SystemHandle clockSystem = m_World.CreateSystem<SimClockSystem>();
            Assert.That(Clock().Tick, Is.EqualTo(0ul));

            for (int i = 0; i < 3; i++)
            {
                clockSystem.Update(m_World.Unmanaged);
            }

            Assert.That(Clock().Tick, Is.EqualTo(3ul));
        }

        [Test]
        public void ClockStartsOnTheDefaultDateAtTheDefaultPace()
        {
            m_World.CreateSystem<SimClockSystem>();
            SimClock clock = Clock();
            Assert.That(clock.Date, Is.EqualTo(new CalendarDate(2026, 1, 1, 6, 0)));
            Assert.That(clock.Pace, Is.EqualTo(CalendarPace.DayPerHour));
        }

        [Test]
        public void PaceCommandChangesTheCalendarButNotTheMovementClock()
        {
            SystemHandle clockSystem = m_World.CreateSystem<SimClockSystem>();
            ApplyCommandsSystem applySystem = m_World.CreateSystemManaged<ApplyCommandsSystem>();
            long start = Clock().CalendarMs;

            clockSystem.Update(m_World.Unmanaged);
            Assert.That(Clock().CalendarMs - start, Is.EqualTo(800));

            CommandQueue.Enqueue(new SetCalendarPaceCommand(CalendarPace.MonthPerHour));
            applySystem.Update();
            clockSystem.Update(m_World.Unmanaged);

            Assert.That(Clock().CalendarMs - start, Is.EqualTo(800 + 24000));
            Assert.That(Clock().Tick, Is.EqualTo(2ul));
            Assert.That(Clock().MovementSeconds, Is.EqualTo(2.0 / 30.0).Within(1e-12));
        }

        sealed class CreateMarkerCommand : ISimCommand
        {
            public ulong AppliedAt = ulong.MaxValue;

            public void Apply(EntityManager entityManager, ulong tick)
            {
                entityManager.CreateEntity(typeof(Marker));
                AppliedAt = tick;
            }
        }

        struct Marker : IComponentData
        {
        }

        [Test]
        public void CommandsApplyInOrderAtTheCurrentTickAndAreRecorded()
        {
            SystemHandle clockSystem = m_World.CreateSystem<SimClockSystem>();
            ApplyCommandsSystem applySystem = m_World.CreateSystemManaged<ApplyCommandsSystem>();

            clockSystem.Update(m_World.Unmanaged);
            clockSystem.Update(m_World.Unmanaged);

            var first = new CreateMarkerCommand();
            var second = new CreateMarkerCommand();
            CommandQueue.Enqueue(first);
            CommandQueue.Enqueue(second);
            applySystem.Update();

            using var markers = m_World.EntityManager.CreateEntityQuery(typeof(Marker));
            Assert.That(markers.CalculateEntityCount(), Is.EqualTo(2));
            Assert.That(first.AppliedAt, Is.EqualTo(2ul));
            Assert.That(CommandQueue.PendingCount, Is.EqualTo(0));
            Assert.That(CommandQueue.History.Count, Is.EqualTo(2));
            Assert.That(CommandQueue.History[0].Command, Is.SameAs(first));
            Assert.That(CommandQueue.History[1].Command, Is.SameAs(second));
        }
    }
}
