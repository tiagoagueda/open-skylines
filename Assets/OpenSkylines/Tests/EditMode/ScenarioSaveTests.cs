using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Rules;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Setup;
using OpenSkylines.Scripting;
using Unity.Entities;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// A scenario game saved and loaded keeps running its script (#443): the
    /// save names the scenario (<see cref="ScenarioSaveSection"/>), and the
    /// load starts it again, so its unlock rules and hooks go on alike; a save
    /// that names none leaves the running scenario (a starting city); an older
    /// save runs the scenario its game setup names.
    /// </summary>
    public class ScenarioSaveTests
    {
        const string Package = "test.scenario-save";
        const string FullId = Package + "/keeps";

        // A rule a function decides, and a daily hook that queues a command: both need the script.
        const string Source = @"
return {
  id = 'keeps',
  name = 'Keeps its script',
  unlocks = {
    { feature = 'service.police', when = function() return true end },
  },
  on_new_day = function() end,
}";

        readonly List<World> m_Worlds = new List<World>();

        static SimClock Clock() => SimClock.Create(42, GameCalendar.ToMilliseconds(2026, 3, 1, 6));

        static Scenario Make() => Scenario.FromSource(Package, Source, "keeps.lua", Clock());

        static readonly SaveSection[] Sections = { new ClockSaveSection(), new RulesSaveSection(), new ScenarioSaveSection() };

        EntityManager NewWorld()
        {
            var world = new World("Scenario save " + m_Worlds.Count);
            m_Worlds.Add(world);
            ClockSaveSection.Set(world.EntityManager, Clock());
            return world.EntityManager;
        }

        [SetUp]
        public void SetUp()
        {
            Scenarios.Clear();
            Scenarios.Find = id => id == FullId ? Make() : null;
            RulesQueries.IsUnlocked = _ => false; // the police are still locked
            GameSetup.Current = new GameSetup();
            GameSession.IsScenarioEditor = false;
        }

        [TearDown]
        public void TearDown()
        {
            foreach (World w in m_Worlds)
            {
                if (w.IsCreated) w.Dispose();
            }

            m_Worlds.Clear();
            Scenarios.Clear();
            Scenarios.Find = null;
            RulesQueries.Reset();
            GameSetup.Current = new GameSetup();
            CommandQueue.Clear();
        }

        static List<string> Unlocks(Scenario s) =>
            s.Evaluate(Clock(), _ => null).OfType<UnlockFeatureCommand>().Select(c => c.FeatureId).ToList();

        [Test]
        public void AScenarioKeepsItsScriptAfterASaveAndALoad()
        {
            EntityManager a = NewWorld();
            Scenarios.Activate(Make());
            var warnings = new List<string>();
            List<SaveChunk> chunks = WorldSaver.Capture(a, Sections, warnings);
            Assert.That(chunks.Any(c => c.Id == ScenarioSaveSection.SectionId), Is.True);

            // As a load from the menu: no scenario in force.
            Scenarios.Clear();
            WorldSaver.Restore(NewWorld(), chunks, Sections, warnings);

            Assert.That(Scenarios.Current, Is.Not.Null, string.Join(" ", warnings));
            Assert.That(Scenarios.Current.FullId, Is.EqualTo(FullId));
            Assert.That(Unlocks(Scenarios.Current), Is.EqualTo(Unlocks(Make())), "the loaded scenario decides as one played through");
            Assert.That(Unlocks(Make()), Has.Member("service.police"), "the test's rule must fire");
        }

        [Test]
        public void ASaveOfNoScenarioLeavesTheRunningOne()
        {
            EntityManager a = NewWorld();
            List<SaveChunk> sandbox = WorldSaver.Capture(a, Sections, new List<string>());

            // A scenario's starting city is such a save, restored just after the scenario started.
            Scenario started = Make();
            Scenarios.Activate(started);
            WorldSaver.Restore(NewWorld(), sandbox, Sections, new List<string>());
            Assert.That(Scenarios.Current, Is.SameAs(started));
        }

        [Test]
        public void ASaveFromBeforeRunsTheScenarioItsSetupNames()
        {
            EntityManager a = NewWorld();
            List<SaveChunk> old = WorldSaver.Capture(a, Sections, new List<string>()).Where(c => c.Id != ScenarioSaveSection.SectionId).ToList();
            GameSetup.Current = new GameSetup { Mode = GameMode.Scenario, ScenarioId = FullId };
            WorldSaver.Restore(NewWorld(), old, Sections, new List<string>());
            Assert.That(Scenarios.Current?.FullId, Is.EqualTo(FullId));
        }

        [Test]
        public void AScenarioThatIsNotInstalledIsReportedAndTheGameGoesOn()
        {
            EntityManager a = NewWorld();
            Scenarios.Activate(Make());
            List<SaveChunk> chunks = WorldSaver.Capture(a, Sections, new List<string>());
            Scenarios.Clear();
            Scenarios.Find = _ => null;
            var warnings = new List<string>();
            WorldSaver.Restore(NewWorld(), chunks, Sections, warnings);
            Assert.That(Scenarios.Current, Is.Null);
            Assert.That(warnings.Any(w => w.Contains(FullId)), Is.True, string.Join(" | ", warnings));
        }
    }
}
