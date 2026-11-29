using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Lua;
using NUnit.Framework;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Rules;
using OpenSkylines.Scripting;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The scenario editor's data model (issue #74): checking a draft,
    /// writing it as the scenario's Lua and keeping it in saves. Unity-free;
    /// reading the written file back through <c>Scenario.FromSource</c> is
    /// in <c>ScenarioEditorTests</c>.
    /// </summary>
    public class ScenarioDraftTests
    {
        static readonly HashSet<string> Stats = new HashSet<string> { "population", "jobs", "debt", "money", "road_length_m", "approval" };

        static ScenarioDraft RiverTown() => new ScenarioDraft
        {
            Id = "river-town",
            Name = "River town",
            Description = "Grow a \"village\"\ninto a town.",
            RulesetId = "core.rules-portugal/portugal",
            StartDate = new ScenarioDay(2026),
            StartMoneyCents = 200_000_000,
            Unlocks =
            {
                new ScenarioDraftUnlock { Feature = "service.fire", Condition = { Stats = "population >= 1000" }, Message = "A fire station can now be built." },
                new ScenarioDraftUnlock { Feature = "transport.bus", Condition = { Stats = "population >= 3000 and road_length_m >= 20000" } },
                new ScenarioDraftUnlock { Feature = "service.education_secondary", Condition = { Stats = "population >= 4000", After = { "service.fire" } } },
                new ScenarioDraftUnlock { Feature = "zone.industria_pesada", Condition = { Stats = "jobs >= 1500", From = new ScenarioDay(2028) } },
                new ScenarioDraftUnlock { Feature = "service.deathcare", Condition = { Stats = "population >= 2000 or jobs > 800" } },
            },
            Objectives =
            {
                new ScenarioDraftObjective { Id = "town", Text = "Reach 10 000 residents by 2036", Condition = { Stats = "population >= 10000" }, By = new ScenarioDay(2036, 1, 1) },
                new ScenarioDraftObjective { Id = "solvent", Text = "No debt at 5 000 residents", Optional = true, Condition = { Stats = "population >= 5000 and debt <= 0" } },
            },
        };

        static object Field(DataTable t, string table, string key) => ((IReadOnlyDictionary<string, object>)t.Raw(table))[key];

        static LuaTable Run(string source)
        {
            LuaState state = LuaState.Create();
            LuaValue[] returned = state.DoStringAsync(source, "draft.lua").AsTask().GetAwaiter().GetResult();
            return returned[0].Read<LuaTable>();
        }

        [Test]
        public void ARiverTownDraftHasNoProblems()
        {
            Assert.That(RiverTown().Problems(Stats.Contains), Is.Empty);
        }

        [Test]
        public void WritesTheLuaPeopleWouldWriteByHand()
        {
            string lua = ScenarioLuaWriter.Write(RiverTown());
            StringAssert.Contains("id = \"river-town\",", lua);
            StringAssert.Contains("description = \"Grow a \\\"village\\\"\\ninto a town.\",", lua);
            StringAssert.Contains("ruleset = \"core.rules-portugal/portugal\",", lua);
            StringAssert.Contains("start = { year = 2026, money = 2000000 },", lua);
            StringAssert.Contains("{ feature = \"service.fire\", at_least = { population = 1000 }, message = \"A fire station can now be built.\" },", lua);
            StringAssert.Contains("at_least = { population = 3000, road_length_m = 20000 }", lua);
            StringAssert.Contains("after = { \"service.fire\" }", lua);
            StringAssert.Contains("date = { year = 2028 }", lua);
            StringAssert.Contains("condition = \"population >= 2000 or jobs > 800\"", lua);
            StringAssert.Contains("by = { year = 2036 }", lua);
            StringAssert.Contains("at_least = { population = 5000 }, at_most = { debt = 0 }, optional = true", lua);
            Assert.That(lua, Does.Not.Contain("continue_with"));
            Assert.That(ScenarioLuaWriter.Write(RiverTown()), Is.EqualTo(lua), "the same draft always writes the same bytes");
        }

        [Test]
        public void TheWrittenFileIsLuaWithTheDraftsValues()
        {
            ScenarioDraft draft = RiverTown();
            draft.ContinueWith = ScenarioContinuation.Sandbox;
            draft.Name = "Vila à beira-rio \\ tab\tend";
            draft.StartMoneyCents = -12_345;
            DataTable t = LuaData.ToTable(Run(ScenarioLuaWriter.Write(draft)), "draft");
            Assert.That(t.String("id"), Is.EqualTo("river-town"));
            Assert.That(t.String("name"), Is.EqualTo(draft.Name));
            Assert.That(t.String("description"), Is.EqualTo(draft.Description));
            Assert.That(t.String("continue_with"), Is.EqualTo("sandbox"));
            Assert.That(Field(t, "start", "money"), Is.EqualTo(-123.45));

            List<DataTable> unlocks = t.List("unlocks");
            Assert.That(unlocks.Select(u => u.String("feature")), Is.EqualTo(draft.Unlocks.Select(u => u.Feature)));
            Assert.That(Field(unlocks[1], "at_least", "road_length_m"), Is.EqualTo(20000.0));
            Assert.That(unlocks[2].Strings("after"), Is.EqualTo(new[] { "service.fire" }));
            Assert.That(unlocks[4].String("condition"), Is.EqualTo("population >= 2000 or jobs > 800"));

            List<DataTable> objectives = t.List("objectives");
            Assert.That(objectives[1].Bool("optional", false), Is.True);
            Assert.That(Field(objectives[1], "at_most", "debt"), Is.EqualTo(0.0));
        }

        [Test]
        public void ConditionsThatAreNotPlainBoundsStayInTheConditionLanguage()
        {
            var draft = new ScenarioDraft
            {
                Id = "x", Name = "X", RulesetId = "core.rules/default",
                Objectives =
                {
                    new ScenarioDraftObjective { Id = "a", Condition = { Stats = "population > 10" } },
                    new ScenarioDraftObjective { Id = "b", Condition = { Stats = "population >= 10 and population >= 20" } },
                    new ScenarioDraftObjective { Id = "c", Condition = { Stats = "approval >= 0.55 and money <= 1_000" } },
                },
            };
            string lua = ScenarioLuaWriter.Write(draft);
            StringAssert.Contains("condition = \"population > 10\"", lua);
            StringAssert.Contains("condition = \"population >= 10 and population >= 20\"", lua);
            StringAssert.Contains("at_least = { approval = 0.55 }, at_most = { money = 1000 }", lua);
        }

        [Test]
        public void BoundsAndAConditionJoinIntoOneText()
        {
            Assert.That(ScenarioDraftCondition.StatsText(new[] { ("population", 5000.0) }, new[] { ("debt", 0.0) }, null),
                Is.EqualTo("population >= 5000 and debt <= 0"));
            Assert.That(ScenarioDraftCondition.StatsText(new[] { ("population", 10.0) }, Array.Empty<(string, double)>(), "jobs > 1 or money > 2"),
                Is.EqualTo("population >= 10 and jobs > 1 or population >= 10 and money > 2"));
            Assert.That(ScenarioDraftCondition.StatsText(Array.Empty<(string, double)>(), Array.Empty<(string, double)>(), "jobs > 1"),
                Is.EqualTo("jobs > 1"));
        }

        [Test]
        public void ProblemsSayWhatStopsTheScenarioFromLoading()
        {
            var draft = new ScenarioDraft
            {
                Id = "Bad Id", Name = "", RulesetId = "portugal",
                StartDate = new ScenarioDay(2026, 2, 30),
                Unlocks =
                {
                    new ScenarioDraftUnlock { Feature = "fire", Condition = { Stats = "population >= 1" } },
                    new ScenarioDraftUnlock { Feature = "service.a", Condition = { After = { "service.b" } } },
                    new ScenarioDraftUnlock { Feature = "service.b", Condition = { After = { "service.a" } } },
                    new ScenarioDraftUnlock { Feature = "service.c" },
                    new ScenarioDraftUnlock { Feature = "service.c", Condition = { Stats = "populaton >= 1" } },
                },
                Objectives =
                {
                    new ScenarioDraftObjective { Id = "o", Condition = { Stats = "population >=" } },
                    new ScenarioDraftObjective { Id = "o", Condition = { After = { "service.never" } } },
                },
            };
            List<string> problems = draft.Problems(Stats.Contains);
            string all = string.Join("\n", problems);
            StringAssert.Contains("scenario id", all);
            StringAssert.Contains("needs a name", all);
            StringAssert.Contains("ruleset", all);
            StringAssert.Contains("2026-02-30", all);
            StringAssert.Contains("Unlock fire: a feature id", all);
            StringAssert.Contains("in a circle and never unlock: service.a, service.b, service.a", all);
            StringAssert.Contains("Unlock service.c needs a condition", all);
            StringAssert.Contains("Unlock service.c is listed twice", all);
            StringAssert.Contains("no statistic called 'populaton'", all);
            StringAssert.Contains("Objective o: 'population >=' is not a comparison", all);
            StringAssert.Contains("Objective o is listed twice", all);
            StringAssert.Contains("waits for service.never, which the scenario never locks", all);
        }

        [Test]
        public void ADraftIsSavedAndReadBackWhole()
        {
            ScenarioDraft draft = RiverTown();
            draft.HadHooks = true;
            draft.Unlocks[0].Condition.HadLuaFunction = true;
            draft.StartMoneyCents = null;
            using var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, true))
            {
                draft.Write(w);
            }

            stream.Position = 0;
            using var r = new BinaryReader(stream);
            ScenarioDraft read = ScenarioDraft.Read(r, ScenarioDraft.SaveVersion);
            Assert.That(stream.Position, Is.EqualTo(stream.Length));
            Assert.That(ScenarioLuaWriter.Write(read), Is.EqualTo(ScenarioLuaWriter.Write(draft)));
            Assert.That(read.HadHooks, Is.True);
            Assert.That(read.StartMoneyCents, Is.Null);
            Assert.That(read.Unlocks[0].Condition.HadLuaFunction, Is.True);
            Assert.That(read.Objectives[0].By, Is.EqualTo(new ScenarioDay(2036)));
            Assert.Throws<InvalidDataException>(() => ScenarioDraft.Read(r, ScenarioDraft.SaveVersion + 1));
        }

        [Test]
        public void ADraftKeepsItsPaceAndConstructionSpeed()
        {
            ScenarioDraft draft = RiverTown();
            draft.Pace = Core.Calendar.CalendarPace.MonthPerHour;
            draft.ConstructionSpeed = Core.Setup.ConstructionSpeed.Brisk;
            string lua = ScenarioLuaWriter.Write(draft);
            StringAssert.Contains("pace = \"month\"", lua);
            StringAssert.Contains("construction_speed = \"brisk\"", lua);
            Assert.DoesNotThrow(() => Run(lua));
            Assert.That(ScenarioLuaWriter.Write(draft.Clone()), Is.EqualTo(lua));

            using var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, true)) draft.Write(w);
            stream.Position = 0;
            using (var r = new BinaryReader(stream, System.Text.Encoding.UTF8, true))
            {
                Assert.That(ScenarioLuaWriter.Write(ScenarioDraft.Read(r, ScenarioDraft.SaveVersion)), Is.EqualTo(lua));
            }

            // A layout from before them (version 1: without the two bytes and the city's empty name) leaves the player's choice.
            stream.Position = 0;
            using (var r = new BinaryReader(stream, System.Text.Encoding.UTF8, true))
            {
                ScenarioDraft old = ScenarioDraft.Read(r, 1);
                Assert.That(old.Pace, Is.Null);
                Assert.That(old.ConstructionSpeed, Is.Null);
                Assert.That(stream.Position, Is.EqualTo(stream.Length - 3));
            }

            Assert.That(ScenarioTimes.ParsePace("year"), Is.Null);
            Assert.That(ScenarioTimes.ParseSpeed("instant"), Is.Null);
        }

        [Test]
        public void ADraftKeepsTheCitysName()
        {
            // Issue #626: writing a scenario from the editor's draft must not drop start.city_name.
            ScenarioDraft draft = RiverTown();
            draft.CityName = "Vila \"Nova\" do Carvalhal";
            string lua = ScenarioLuaWriter.Write(draft);
            StringAssert.Contains("city_name = ", lua);
            Assert.DoesNotThrow(() => Run(lua));
            Assert.That(ScenarioLuaWriter.Write(draft.Clone()), Is.EqualTo(lua));

            using var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, true)) draft.Write(w);
            long length = stream.Length;
            stream.Position = 0;
            using (var r = new BinaryReader(stream, System.Text.Encoding.UTF8, true))
            {
                ScenarioDraft read = ScenarioDraft.Read(r, ScenarioDraft.SaveVersion);
                Assert.That(read.CityName, Is.EqualTo(draft.CityName));
                Assert.That(ScenarioLuaWriter.Write(read), Is.EqualTo(lua));
            }

            // Layout 2 ends before the name.
            stream.Position = 0;
            using (var r = new BinaryReader(stream, System.Text.Encoding.UTF8, true))
            {
                Assert.That(ScenarioDraft.Read(r, 2).CityName, Is.Empty);
                Assert.That(stream.Position, Is.LessThan(length));
            }

            // No name, or one that cleans to nothing, writes none; a name alone still makes a start table.
            draft.CityName = " \u0007 ";
            StringAssert.DoesNotContain("city_name", ScenarioLuaWriter.Write(draft));
            draft.CityName = "Aldeia Nova";
            draft.StartDate = null;
            draft.StartMoneyCents = null;
            StringAssert.Contains("start = { city_name = \"Aldeia Nova\" }", ScenarioLuaWriter.Write(draft));
        }

        [Test]
        public void LuaFunctionsTheEditorCannotShowAreFlaggedInTheFile()
        {
            ScenarioDraft draft = RiverTown();
            draft.HadHooks = true;
            draft.Objectives[0].Condition.HadLuaFunction = true;
            string lua = ScenarioLuaWriter.Write(draft);
            StringAssert.Contains("calendar hooks", lua);
            StringAssert.Contains("Lua 'when' function", lua);
            Assert.DoesNotThrow(() => Run(lua));
        }

        [Test]
        public void MoneyAndNumbersAreWrittenInScriptUnits()
        {
            Assert.That(ScenarioLuaWriter.Money(200_000_000), Is.EqualTo("2000000"));
            Assert.That(ScenarioLuaWriter.Money(150_050), Is.EqualTo("1500.5"));
            Assert.That(ScenarioLuaWriter.Money(-5), Is.EqualTo("-0.05"));
            Assert.That(ScenarioLuaWriter.Money(long.MinValue), Does.StartWith("-92233720368547758."));
            Assert.That(ScenarioLuaWriter.Number(0.55), Is.EqualTo("0.55"));
            Assert.That(ScenarioLuaWriter.Number(-3), Is.EqualTo("-3"));
        }

        [Test]
        public void DaysAreReadAsYearMonthDay()
        {
            Assert.That(ScenarioDay.Parse("2026-03-09"), Is.EqualTo(new ScenarioDay(2026, 3, 9)));
            Assert.That(ScenarioDay.Parse("2030"), Is.EqualTo(new ScenarioDay(2030)));
            Assert.That(ScenarioDay.Parse("2024-02-29"), Is.Not.Null);
            Assert.That(ScenarioDay.Parse("2025-02-29"), Is.Null);
            Assert.That(ScenarioDay.Parse("soon"), Is.Null);
            Assert.That(ScenarioDay.Parse(""), Is.Null);
            Assert.That(new ScenarioDay(2026, 5, 17).ToString(), Is.EqualTo("2026-05-17"));
            Assert.That(ScenarioDay.FromMilliseconds(new ScenarioDay(2031, 12, 31).ToMilliseconds() + 3_600_000), Is.EqualTo(new ScenarioDay(2031, 12, 31)));
        }
    }
}
