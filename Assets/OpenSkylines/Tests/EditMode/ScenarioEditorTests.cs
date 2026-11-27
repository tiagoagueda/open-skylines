using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Rules;
using OpenSkylines.Scripting;
using UnityEngine;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The scenario editor's drafts read back through the game's scenario
    /// loader (issue #74): what the editor writes loads, and loads to the
    /// same draft. The Unity-free part is <see cref="ScenarioDraftTests"/>.
    /// </summary>
    public class ScenarioEditorTests
    {
        static SimClock Clock() => SimClock.Create(42, GameCalendar.ToMilliseconds(2026, 1, 1, 6));

        static SimClock DayStart(int year, int month, int day)
        {
            SimClock c = SimClock.Create(42, GameCalendar.ToMilliseconds(year, month, day) - 500);
            c.Advance();
            return c;
        }

        [TearDown]
        public void TearDown()
        {
            RuleStats.Clear();
            RulesQueries.Reset();
            ScenarioDraft.Current = null;
        }

        static ScenarioDraft Draft() => new ScenarioDraft
        {
            Id = "harbour",
            Name = "Harbour town",
            Description = "Two lines\nof description.",
            RulesetId = "core.rules/default",
            ContinueWith = ScenarioContinuation.Sandbox,
            StartDate = new ScenarioDay(2030, 4, 15),
            StartMoneyCents = 50_000_050,
            Unlocks =
            {
                new ScenarioDraftUnlock { Feature = "service.fire", Message = "Fire!", Condition = { Stats = "population >= 1000" } },
                new ScenarioDraftUnlock { Feature = "transport.bus", Condition = { Stats = "jobs >= 10 and population >= 3000", After = { "service.fire" } } },
                new ScenarioDraftUnlock { Feature = "service.parks", Condition = { Stats = "population > 10 or jobs > 5", From = new ScenarioDay(2031) } },
            },
            Objectives =
            {
                new ScenarioDraftObjective { Id = "grow", Text = "Grow", Condition = { Stats = "population >= 5000 and debt <= 0" }, By = new ScenarioDay(2040, 6, 30) },
                new ScenarioDraftObjective { Id = "buses", Text = "Buses", Optional = true, Condition = { After = { "transport.bus" } } },
            },
        };

        static Scenario Load(ScenarioDraft d) => Scenario.FromSource("editor", ScenarioLuaWriter.Write(d), d.Id + ".lua", Clock());

        [Test]
        public void WhatTheEditorWritesLoadsToTheSameDraft()
        {
            ScenarioDraft draft = Draft();
            Assert.That(draft.Problems(RuleStats.IsKnown), Is.Empty);
            string lua = ScenarioLuaWriter.Write(draft);
            using Scenario s = Load(draft);
            Assert.That(s.FullId, Is.EqualTo("editor/harbour"));
            Assert.That(s.ContinueWith, Is.EqualTo(ScenarioContinuation.Sandbox));
            Assert.That(s.StartMoneyCents, Is.EqualTo(50_000_050));
            Assert.That(s.StartCalendarMs, Is.EqualTo(GameCalendar.ToMilliseconds(2030, 4, 15, 6)));
            Assert.That(s.LockedFeatures, Is.EqualTo(new[] { "service.fire", "transport.bus", "service.parks" }));
            Assert.That(s.Objectives[0].DeadlineMs, Is.EqualTo(GameCalendar.ToMilliseconds(2040, 6, 30)));
            Assert.That(s.Objectives[1].Optional, Is.True);

            ScenarioDraft back = s.ToDraft();
            Assert.That(ScenarioLuaWriter.Write(back), Is.EqualTo(lua));
            Assert.That(back.Unlocks[2].Condition.Stats, Is.EqualTo("population > 10 or jobs > 5"));
        }

        [Test]
        public void AConditionTextUnlocksWhenAnyAlternativeHolds()
        {
            using Scenario s = Load(Draft());
            var unlocked = new HashSet<string>();
            RulesQueries.IsUnlocked = unlocked.Contains;
            List<string> Evaluate(SimClock clock) =>
                s.Evaluate(clock, _ => null).OfType<UnlockFeatureCommand>().Select(c => c.FeatureId).ToList();

            Assert.That(Evaluate(DayStart(2031, 2, 1)), Is.Empty, "no statistic is provided: the condition text never holds");
            RuleStats.Register("jobs", () => 6);
            Assert.That(Evaluate(DayStart(2030, 6, 1)), Is.Empty, "not before 2031");
            Assert.That(Evaluate(DayStart(2031, 2, 2)), Is.EqualTo(new[] { "service.parks" }));
        }

        [Test]
        public void ABadConditionTextStopsTheFileLoading()
        {
            var e = Assert.Throws<ScriptException>(() => Scenario.FromSource("a.mod",
                "return { id = 's', unlocks = { { feature = 'service.fire', condition = 'populaton > 3' } } }", "s.lua", Clock()));
            StringAssert.Contains("populaton", e.Message);
            e = Assert.Throws<ScriptException>(() => Scenario.FromSource("a.mod",
                "return { id = 's', unlocks = { { feature = 'service.fire', condition = 'population >' } } }", "s.lua", Clock()));
            StringAssert.Contains("'condition'", e.Message);
        }

        [Test]
        public void TheShippedScenarioOpensInTheEditorAndWritesBack()
        {
            string folder = Path.Combine(Application.streamingAssetsPath, "Packages", "core.scenarios");
            using ModPackage package = ModPackage.Open(folder);
            ScenarioDraft draft;
            using (Scenario s = Scenario.FromSource(package.Id, package.ReadText("scenarios/river-town.lua"), "river-town.lua", Clock()))
            {
                draft = s.ToDraft();
            }

            Assert.That(draft.Id, Is.EqualTo("river-town"));
            Assert.That(draft.StartDate, Is.EqualTo(new ScenarioDay(2026)));
            Assert.That(draft.StartMoneyCents, Is.EqualTo(200_000_000));
            Assert.That(draft.HadHooks, Is.True, "river town has an on_new_year hook");
            Assert.That(draft.Unlocks.Single(u => u.Feature == "transport.bus").Condition.Stats, Is.EqualTo("population >= 3000 and road_length_m >= 20000"));
            Assert.That(draft.Objectives.Single(o => o.Id == "solvent").Condition.Stats, Is.EqualTo("population >= 5000 and debt <= 0"));

            // Deathcare unlocks by a Lua function only: the editor flags it and asks for a condition it can show.
            ScenarioDraftUnlock deathcare = draft.Unlocks.Single(u => u.Feature == "service.deathcare");
            Assert.That(deathcare.Condition.HadLuaFunction, Is.True);
            Assert.That(draft.Problems(RuleStats.IsKnown).Any(p => p.Contains("service.deathcare")), Is.True);
            deathcare.Condition.Stats = "population >= 2000 or households >= 800";
            Assert.That(draft.Problems(RuleStats.IsKnown), Is.Empty);

            using Scenario again = Load(draft);
            Assert.That(again.LockedFeatures, Is.EquivalentTo(draft.Unlocks.Select(u => u.Feature)));
            Assert.That(ScenarioLuaWriter.Write(again.ToDraft()), Does.Contain("condition = \"population >= 2000 or households >= 800\""));
        }
    }
}
