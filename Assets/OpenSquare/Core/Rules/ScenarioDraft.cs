using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using OpenSquare.Core.Achievements;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Setup;

namespace OpenSquare.Core.Rules
{
    /// <summary>A calendar day in a scenario (a start, a deadline, an "on or after").</summary>
    public struct ScenarioDay : IEquatable<ScenarioDay>
    {
        public int Year;
        public int Month;
        public int Day;

        public ScenarioDay(int year, int month = 1, int day = 1)
        {
            Year = year;
            Month = month;
            Day = day;
        }

        public bool IsValid => Year >= 1 && Year <= 9999 && Month >= 1 && Month <= 12 && Day >= 1 && Day <= GameCalendar.DaysInMonth(Year, Month);

        /// <summary>Midnight at the start of the day, in calendar milliseconds.</summary>
        public long ToMilliseconds() => GameCalendar.ToMilliseconds(Year, Month, Day);

        public static ScenarioDay FromMilliseconds(long calendarMs)
        {
            CalendarDate d = GameCalendar.ToDate(calendarMs);
            return new ScenarioDay(d.Year, d.Month, d.Day);
        }

        public bool Equals(ScenarioDay other) => Year == other.Year && Month == other.Month && Day == other.Day;
        public override bool Equals(object obj) => obj is ScenarioDay d && Equals(d);
        public override int GetHashCode() => (Year * 13 + Month) * 32 + Day;
        public override string ToString() => $"{Year:D4}-{Month:D2}-{Day:D2}";

        /// <summary>Reads "2026-01-01", "2026-1" or "2026"; null when it is not a date.</summary>
        public static ScenarioDay? Parse(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            string[] parts = text.Trim().Split('-');
            if (parts.Length > 3)
            {
                return null;
            }

            var numbers = new int[] { 0, 1, 1 };
            for (int i = 0; i < parts.Length; i++)
            {
                if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i]))
                {
                    return null;
                }
            }

            var day = new ScenarioDay(numbers[0], numbers[1], numbers[2]);
            return day.IsValid ? day : (ScenarioDay?)null;
        }
    }

    /// <summary>
    /// The words a scenario file uses for its <c>pace</c> and
    /// <c>construction_speed</c> (#653); null for a word it does not know.
    /// </summary>
    public static class ScenarioTimes
    {
        public const string PaceWords = "\"day\", \"week\", \"month\" or \"quarter\"";
        public const string SpeedWords = "\"realistic\", \"brisk\" or \"fast\"";

        public static CalendarPace? ParsePace(string word) => word switch
        {
            "day" => CalendarPace.DayPerHour,
            "week" => CalendarPace.WeekPerHour,
            "month" => CalendarPace.MonthPerHour,
            "quarter" => CalendarPace.QuarterPerHour,
            _ => null,
        };

        public static string Word(CalendarPace pace) => pace switch
        {
            CalendarPace.WeekPerHour => "week",
            CalendarPace.MonthPerHour => "month",
            CalendarPace.QuarterPerHour => "quarter",
            _ => "day",
        };

        public static ConstructionSpeed? ParseSpeed(string word) => word switch
        {
            "realistic" => ConstructionSpeed.Realistic,
            "brisk" => ConstructionSpeed.Brisk,
            "fast" => ConstructionSpeed.Fast,
            _ => null,
        };

        public static string Word(ConstructionSpeed speed) => speed switch
        {
            ConstructionSpeed.Brisk => "brisk",
            ConstructionSpeed.Fast => "fast",
            _ => "realistic",
        };
    }

    /// <summary>
    /// A condition as the scenario editor holds it. Every part must hold:
    /// <see cref="Stats"/>, a condition in the achievements' language
    /// (<see cref="AchievementCondition"/>: <c>"population &gt;= 500 and jobs &gt;= 100"</c>,
    /// <c>or</c> for alternatives); <see cref="After"/>, features that must be
    /// unlocked first; and <see cref="From"/>, a day it cannot hold before.
    /// </summary>
    public sealed class ScenarioDraftCondition
    {
        public string Stats = string.Empty;
        public List<string> After = new List<string>();
        public ScenarioDay? From;

        /// <summary>
        /// True when the scenario this came from also had a Lua <c>when</c>
        /// function, which the editor cannot show: writing the draft out
        /// leaves a comment where it was, to be put back by hand.
        /// </summary>
        public bool HadLuaFunction;

        public bool IsEmpty => string.IsNullOrWhiteSpace(Stats) && After.Count == 0 && From == null;

        public ScenarioDraftCondition Clone() => new ScenarioDraftCondition
        {
            Stats = Stats, After = new List<string>(After), From = From, HadLuaFunction = HadLuaFunction,
        };

        /// <summary>
        /// Joins <c>at_least</c>/<c>at_most</c> lists and a <c>condition</c>
        /// text (as a scenario file has them) into one text in the condition
        /// language: <c>A and (g1 or g2)</c> becomes <c>A and g1 or A and g2</c>.
        /// </summary>
        public static string StatsText(IEnumerable<(string stat, double value)> atLeast, IEnumerable<(string stat, double value)> atMost, string condition)
        {
            var all = new List<string>();
            all.AddRange(atLeast.Select(c => new Comparison(c.stat, ComparisonOp.AtLeast, c.value).ToString()));
            all.AddRange(atMost.Select(c => new Comparison(c.stat, ComparisonOp.AtMost, c.value).ToString()));
            string prefix = string.Join(" and ", all);
            if (string.IsNullOrWhiteSpace(condition))
            {
                return prefix;
            }

            AchievementCondition parsed = AchievementCondition.Parse(condition);
            if (prefix.Length == 0)
            {
                return parsed.ToString();
            }

            return string.Join(" or ", parsed.AnyOf.Select(g => prefix + " and " + string.Join(" and ", g)));
        }
    }

    /// <summary>A feature the scenario locks, with the condition that unlocks it.</summary>
    public sealed class ScenarioDraftUnlock
    {
        public string Feature = string.Empty;

        /// <summary>Notification shown when it unlocks; empty for the game's own.</summary>
        public string Message = string.Empty;

        public ScenarioDraftCondition Condition = new ScenarioDraftCondition();

        public ScenarioDraftUnlock Clone() => new ScenarioDraftUnlock { Feature = Feature, Message = Message, Condition = Condition.Clone() };
    }

    /// <summary>A goal of the scenario; see <c>docs/RULESETS.md</c> ("A scenario").</summary>
    public sealed class ScenarioDraftObjective
    {
        public string Id = string.Empty;
        public string Text = string.Empty;
        public bool Optional;

        /// <summary>The day it must be met by, or null for no deadline.</summary>
        public ScenarioDay? By;

        public ScenarioDraftCondition Condition = new ScenarioDraftCondition();

        public ScenarioDraftObjective Clone() => new ScenarioDraftObjective
        {
            Id = Id, Text = Text, Optional = Optional, By = By, Condition = Condition.Clone(),
        };
    }

    /// <summary>
    /// A scenario as the in-game scenario editor edits it: its name, start
    /// (date, money, ruleset), objectives and unlocks. Plain data, so the
    /// editor's panels, saved games and package export (issue #73) share one
    /// model; <see cref="ScenarioLuaWriter"/> writes it out as the scenario's
    /// Lua file, which <c>Scenario.FromSource</c> reads back to the same draft.
    /// The editor's session keeps the one being edited in <see cref="Current"/>,
    /// saved with the city (<c>rules.scenario-draft</c>).
    /// </summary>
    public sealed class ScenarioDraft
    {
        /// <summary>Layout of <see cref="Write"/>; bump with any change and keep reading the old ones.</summary>
        public const int SaveVersion = 3;

        /// <summary>The city's name the scenario sets (<c>start.city_name</c>, #626), or empty to keep the new-game screen's or the map's.</summary>
        public string CityName = string.Empty;

        /// <summary>The calendar pace the scenario sets (#653), or null to keep the player's.</summary>
        public CalendarPace? Pace;

        /// <summary>The construction speed the scenario sets (#653), or null to keep the player's.</summary>
        public ConstructionSpeed? ConstructionSpeed;

        public string Id = string.Empty;
        public string Name = string.Empty;
        public string Description = string.Empty;

        /// <summary>Full id of the ruleset the scenario imposes ("core.rules-portugal/portugal").</summary>
        public string RulesetId = string.Empty;

        public ScenarioContinuation ContinueWith = ScenarioContinuation.ScenarioRules;

        /// <summary>The day the game starts, or null to keep the new-game setting.</summary>
        public ScenarioDay? StartDate;

        /// <summary>Money the municipality starts with, in cents, or null for the economy's default.</summary>
        public long? StartMoneyCents;

        public List<ScenarioDraftUnlock> Unlocks = new List<ScenarioDraftUnlock>();
        public List<ScenarioDraftObjective> Objectives = new List<ScenarioDraftObjective>();

        /// <summary>
        /// True when the scenario this came from had calendar hooks
        /// (<c>on_new_day</c>...), which the editor cannot show: writing the
        /// draft out leaves a comment saying so.
        /// </summary>
        public bool HadHooks;

        /// <summary>The draft the scenario editor is working on, or null (not in the editor, or nothing started yet).</summary>
        public static ScenarioDraft Current;

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Current = null;

        /// <summary>Largest start money, in cents, a scenario file accepts.</summary>
        public const long MaxMoneyCents = 1L << 52;

        /// <summary>Money in cents a scenario file may hold (what <c>start.money</c> accepts).</summary>
        public static bool IsMoneyInRange(long cents) => cents >= -MaxMoneyCents && cents <= MaxMoneyCents;

        static readonly Regex s_Id = new Regex(@"^[a-z0-9][a-z0-9_-]*$", RegexOptions.CultureInvariant);
        static readonly Regex s_Feature = new Regex(@"^[a-z][a-z0-9_]*\.[a-z0-9][a-z0-9_.-]*$", RegexOptions.CultureInvariant);
        static readonly Regex s_Ruleset = new Regex(@"^[a-z0-9][a-z0-9_.-]*/[a-z0-9][a-z0-9_-]*$", RegexOptions.CultureInvariant);

        /// <summary>Whether <paramref name="id"/> can be a scenario or objective id (lower case, digits, '-' and '_').</summary>
        public static bool IsValidId(string id) => id != null && s_Id.IsMatch(id);

        /// <summary>Whether <paramref name="feature"/> looks like a feature id ("service.fire", "zone.industria_pesada").</summary>
        public static bool IsValidFeature(string feature) => feature != null && s_Feature.IsMatch(feature);

        public ScenarioDraft Clone() => new ScenarioDraft
        {
            Id = Id, Name = Name, Description = Description, RulesetId = RulesetId, ContinueWith = ContinueWith,
            StartDate = StartDate, StartMoneyCents = StartMoneyCents, HadHooks = HadHooks,
            Pace = Pace, ConstructionSpeed = ConstructionSpeed, CityName = CityName,
            Unlocks = Unlocks.Select(u => u.Clone()).ToList(),
            Objectives = Objectives.Select(o => o.Clone()).ToList(),
        };

        /// <summary>
        /// What stops the draft from being a scenario the game can load, in
        /// the player's language; empty when it is fine. The same checks as
        /// loading a scenario file, plus unlocks that wait for each other.
        /// <paramref name="isKnownStat"/> says which statistic names exist
        /// (the game's and those mods register).
        /// </summary>
        public List<string> Problems(Func<string, bool> isKnownStat)
        {
            var problems = new List<string>();
            if (!IsValidId(Id))
            {
                problems.Add(Translations.T("The scenario id must be lower-case letters, digits, '-' or '_' (such as \"river-town\")."));
            }

            if (string.IsNullOrWhiteSpace(Name))
            {
                problems.Add(Translations.T("The scenario needs a name."));
            }

            if (string.IsNullOrEmpty(RulesetId) || !s_Ruleset.IsMatch(RulesetId))
            {
                problems.Add(Translations.T("The ruleset must be a full id such as \"core.rules-portugal/portugal\"."));
            }

            if (StartDate is ScenarioDay start && !start.IsValid)
            {
                problems.Add(Translations.T("The start date {0} is not a day of the calendar.", start));
            }

            if (StartMoneyCents is long money && !IsMoneyInRange(money))
            {
                problems.Add(Translations.T("The start money is out of range."));
            }

            var locked = new HashSet<string>(Unlocks.Select(u => u.Feature), StringComparer.Ordinal);
            var seenFeatures = new HashSet<string>(StringComparer.Ordinal);
            foreach (ScenarioDraftUnlock u in Unlocks)
            {
                string name = string.IsNullOrEmpty(u.Feature) ? "?" : u.Feature;
                if (!IsValidFeature(u.Feature))
                {
                    problems.Add(Translations.T("Unlock {0}: a feature id is a kind and a name, such as \"service.fire\" or \"transport.bus\".", name));
                }
                else if (!seenFeatures.Add(u.Feature))
                {
                    problems.Add(Translations.T("Unlock {0} is listed twice.", name));
                }

                CheckCondition(u.Condition, Translations.T("Unlock {0}", name), locked, isKnownStat, problems);
                if (u.Condition.After.Contains(u.Feature))
                {
                    problems.Add(Translations.T("Unlock {0} waits for itself.", name));
                }
            }

            string cycle = FindCycle();
            if (cycle != null)
            {
                problems.Add(Translations.T("Unlocks wait for each other in a circle and never unlock: {0}.", cycle));
            }

            var seenObjectives = new HashSet<string>(StringComparer.Ordinal);
            foreach (ScenarioDraftObjective o in Objectives)
            {
                string name = string.IsNullOrEmpty(o.Id) ? "?" : o.Id;
                if (!IsValidId(o.Id))
                {
                    problems.Add(Translations.T("Objective {0}: the id must be lower-case letters, digits, '-' or '_'.", name));
                }
                else if (!seenObjectives.Add(o.Id))
                {
                    problems.Add(Translations.T("Objective {0} is listed twice.", name));
                }

                if (o.By is ScenarioDay by && !by.IsValid)
                {
                    problems.Add(Translations.T("Objective {0}: the deadline {1} is not a day of the calendar.", name, by));
                }

                CheckCondition(o.Condition, Translations.T("Objective {0}", name), locked, isKnownStat, problems);
            }

            return problems;
        }

        static void CheckCondition(ScenarioDraftCondition c, string what, HashSet<string> locked, Func<string, bool> isKnownStat, List<string> problems)
        {
            if (c.IsEmpty)
            {
                problems.Add(Translations.T("{0} needs a condition: statistics, features unlocked first or a date.", what));
                return;
            }

            if (!string.IsNullOrWhiteSpace(c.Stats))
            {
                try
                {
                    AchievementCondition parsed = AchievementCondition.Parse(c.Stats);
                    foreach (string stat in parsed.Stats)
                    {
                        if (isKnownStat != null && !isKnownStat(stat))
                        {
                            problems.Add(Translations.T("{0}: there is no statistic called '{1}'.", what, stat));
                        }
                    }
                }
                catch (FormatException e)
                {
                    problems.Add(what + ": " + e.Message);
                }
            }

            foreach (string after in c.After)
            {
                if (!locked.Contains(after))
                {
                    problems.Add(Translations.T("{0} waits for {1}, which the scenario never locks.", what, after));
                }
            }

            if (c.From is ScenarioDay from && !from.IsValid)
            {
                problems.Add(Translations.T("{0}: {1} is not a day of the calendar.", what, from));
            }
        }

        /// <summary>A circle of unlocks waiting for each other ("a, b, a"), or null.</summary>
        string FindCycle()
        {
            var waits = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (ScenarioDraftUnlock u in Unlocks)
            {
                if (!string.IsNullOrEmpty(u.Feature) && !waits.ContainsKey(u.Feature))
                {
                    waits[u.Feature] = u.Condition.After;
                }
            }

            var state = new Dictionary<string, int>(StringComparer.Ordinal); // 1 visiting, 2 done
            var path = new List<string>();

            string Visit(string f)
            {
                state[f] = 1;
                path.Add(f);
                foreach (string next in waits[f])
                {
                    if (next == f || !waits.ContainsKey(next))
                    {
                        continue; // reported on their own
                    }

                    state.TryGetValue(next, out int s);
                    if (s == 1)
                    {
                        return string.Join(", ", path.Skip(path.IndexOf(next)).Concat(new[] { next }));
                    }

                    if (s == 0)
                    {
                        string found = Visit(next);
                        if (found != null) return found;
                    }
                }

                path.RemoveAt(path.Count - 1);
                state[f] = 2;
                return null;
            }

            foreach (string f in waits.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                if (!state.ContainsKey(f))
                {
                    string found = Visit(f);
                    if (found != null) return found;
                }
            }

            return null;
        }

        // ---------- Saving ----------

        public void Write(BinaryWriter o)
        {
            o.Write(Id ?? string.Empty);
            o.Write(Name ?? string.Empty);
            o.Write(Description ?? string.Empty);
            o.Write(RulesetId ?? string.Empty);
            o.Write((byte)ContinueWith);
            WriteDay(o, StartDate);
            o.Write(StartMoneyCents.HasValue);
            if (StartMoneyCents.HasValue) o.Write(StartMoneyCents.Value);
            o.Write(HadHooks);

            o.Write(Unlocks.Count);
            foreach (ScenarioDraftUnlock u in Unlocks)
            {
                o.Write(u.Feature ?? string.Empty);
                o.Write(u.Message ?? string.Empty);
                WriteCondition(o, u.Condition);
            }

            o.Write(Objectives.Count);
            foreach (ScenarioDraftObjective ob in Objectives)
            {
                o.Write(ob.Id ?? string.Empty);
                o.Write(ob.Text ?? string.Empty);
                o.Write(ob.Optional);
                WriteDay(o, ob.By);
                WriteCondition(o, ob.Condition);
            }

            // Version 2: the pace and construction speed (#653); 0 and 255 for "the player's".
            o.Write(Pace.HasValue ? (byte)Pace.Value : (byte)0);
            o.Write(ConstructionSpeed.HasValue ? (byte)ConstructionSpeed.Value : byte.MaxValue);

            // Version 3: the city's name (#626); empty for none.
            o.Write(CityName ?? string.Empty);
        }

        /// <summary>Reads what <see cref="Write"/> wrote with layout <paramref name="version"/>.</summary>
        public static ScenarioDraft Read(BinaryReader i, int version)
        {
            if (version < 1 || version > SaveVersion)
            {
                throw new InvalidDataException($"scenario draft layout {version} is not known (this game reads up to {SaveVersion})");
            }

            var d = new ScenarioDraft
            {
                Id = i.ReadString(),
                Name = i.ReadString(),
                Description = i.ReadString(),
                RulesetId = i.ReadString(),
                ContinueWith = (ScenarioContinuation)i.ReadByte(),
                StartDate = ReadDay(i),
            };
            d.StartMoneyCents = i.ReadBoolean() ? i.ReadInt64() : (long?)null;
            d.HadHooks = i.ReadBoolean();

            int n = i.ReadInt32();
            for (int k = 0; k < n; k++)
            {
                d.Unlocks.Add(new ScenarioDraftUnlock { Feature = i.ReadString(), Message = i.ReadString(), Condition = ReadCondition(i) });
            }

            n = i.ReadInt32();
            for (int k = 0; k < n; k++)
            {
                var ob = new ScenarioDraftObjective { Id = i.ReadString(), Text = i.ReadString(), Optional = i.ReadBoolean(), By = ReadDay(i) };
                ob.Condition = ReadCondition(i);
                d.Objectives.Add(ob);
            }

            if (version >= 2)
            {
                var pace = (CalendarPace)i.ReadByte();
                d.Pace = GameCalendar.IsValid(pace) ? pace : (CalendarPace?)null;
                var speed = (ConstructionSpeed)i.ReadByte();
                d.ConstructionSpeed = ConstructionSpeeds.IsValid(speed) ? speed : (ConstructionSpeed?)null;
            }

            if (version >= 3)
            {
                d.CityName = Naming.CityNameCatalog.Clean(i.ReadString());
            }

            return d;
        }

        static void WriteDay(BinaryWriter o, ScenarioDay? day)
        {
            o.Write(day.HasValue);
            if (day is ScenarioDay d)
            {
                o.Write(d.Year);
                o.Write((byte)d.Month);
                o.Write((byte)d.Day);
            }
        }

        static ScenarioDay? ReadDay(BinaryReader i) =>
            i.ReadBoolean() ? new ScenarioDay(i.ReadInt32(), i.ReadByte(), i.ReadByte()) : (ScenarioDay?)null;

        static void WriteCondition(BinaryWriter o, ScenarioDraftCondition c)
        {
            o.Write(c.Stats ?? string.Empty);
            o.Write(c.After.Count);
            foreach (string a in c.After) o.Write(a ?? string.Empty);
            WriteDay(o, c.From);
            o.Write(c.HadLuaFunction);
        }

        static ScenarioDraftCondition ReadCondition(BinaryReader i)
        {
            var c = new ScenarioDraftCondition { Stats = i.ReadString() };
            int n = i.ReadInt32();
            for (int k = 0; k < n; k++) c.After.Add(i.ReadString());
            c.From = ReadDay(i);
            c.HadLuaFunction = i.ReadBoolean();
            return c;
        }
    }

    /// <summary>
    /// Writes a <see cref="ScenarioDraft"/> as the Lua file a package lists
    /// under <c>scenarios</c> (docs/RULESETS.md, "A scenario"). Statistics
    /// conditions that are only "at least" and "at most" joined by
    /// <c>and</c> become <c>at_least</c>/<c>at_most</c> tables, as people
    /// write them by hand; any other becomes a <c>condition</c> text. The
    /// output is stable: the same draft always gives the same bytes.
    /// </summary>
    public static class ScenarioLuaWriter
    {
        public static string Write(ScenarioDraft d)
        {
            var sb = new StringBuilder();
            sb.Append("-- ").Append(OneLine(string.IsNullOrEmpty(d.Name) ? d.Id : d.Name)).Append('\n');
            sb.Append("-- Written by the scenario editor; the format is in docs/RULESETS.md (\"A scenario\").\n\n");
            sb.Append("return {\n");
            Field(sb, 1, "id", Quote(d.Id));
            Field(sb, 1, "name", Quote(d.Name));
            if (!string.IsNullOrEmpty(d.Description)) Field(sb, 1, "description", Quote(d.Description));
            Field(sb, 1, "ruleset", Quote(d.RulesetId));
            if (d.ContinueWith == ScenarioContinuation.Sandbox) Field(sb, 1, "continue_with", Quote(ScenarioEnd.SandboxWord));

            var start = new List<string>();
            if (d.StartDate is ScenarioDay day) start.Add(DateParts(day));
            if (d.StartMoneyCents is long cents) start.Add("money = " + Money(cents));
            string cityName = Naming.CityNameCatalog.Clean(d.CityName);
            if (cityName.Length > 0) start.Add("city_name = " + Quote(cityName));
            if (start.Count > 0) Field(sb, 1, "start", "{ " + string.Join(", ", start) + " }");
            if (d.Pace is CalendarPace pace) Field(sb, 1, "pace", Quote(ScenarioTimes.Word(pace)));
            if (d.ConstructionSpeed is ConstructionSpeed speed) Field(sb, 1, "construction_speed", Quote(ScenarioTimes.Word(speed)));

            if (d.Unlocks.Count > 0)
            {
                sb.Append("\n  unlocks = {\n");
                foreach (ScenarioDraftUnlock u in d.Unlocks)
                {
                    var parts = new List<string> { "feature = " + Quote(u.Feature) };
                    parts.AddRange(ConditionParts(u.Condition));
                    if (!string.IsNullOrEmpty(u.Message)) parts.Add("message = " + Quote(u.Message));
                    Entry(sb, parts, u.Condition.HadLuaFunction);
                }

                sb.Append("  },\n");
            }

            if (d.Objectives.Count > 0)
            {
                sb.Append("\n  objectives = {\n");
                foreach (ScenarioDraftObjective o in d.Objectives)
                {
                    var parts = new List<string> { "id = " + Quote(o.Id) };
                    if (!string.IsNullOrEmpty(o.Text) && o.Text != o.Id) parts.Add("text = " + Quote(o.Text));
                    parts.AddRange(ConditionParts(o.Condition));
                    if (o.By is ScenarioDay by) parts.Add("by = { " + DateParts(by) + " }");
                    if (o.Optional) parts.Add("optional = true");
                    Entry(sb, parts, o.Condition.HadLuaFunction);
                }

                sb.Append("  },\n");
            }

            if (d.HadHooks)
            {
                sb.Append("\n  -- The scenario had calendar hooks (on_new_day, on_new_month, on_new_year)\n");
                sb.Append("  -- the editor cannot show; add them back here by hand.\n");
            }

            sb.Append("}\n");
            return sb.ToString();
        }

        static void Field(StringBuilder sb, int indent, string key, string value) =>
            sb.Append(' ', indent * 2).Append(key).Append(" = ").Append(value).Append(",\n");

        static void Entry(StringBuilder sb, List<string> parts, bool hadFunction)
        {
            if (hadFunction)
            {
                sb.Append("    -- This condition also had a Lua 'when' function the editor cannot show; add it back by hand.\n");
            }

            sb.Append("    { ").Append(string.Join(", ", parts)).Append(" },\n");
        }

        static IEnumerable<string> ConditionParts(ScenarioDraftCondition c)
        {
            if (!string.IsNullOrWhiteSpace(c.Stats))
            {
                AchievementCondition parsed = AchievementCondition.Parse(c.Stats);
                IReadOnlyList<Comparison> only = parsed.AnyOf.Count == 1 ? parsed.AnyOf[0] : null;
                bool simple = only != null
                    && only.All(x => x.Op == ComparisonOp.AtLeast || x.Op == ComparisonOp.AtMost)
                    && only.GroupBy(x => (x.Stat, x.Op)).All(g => g.Count() == 1);
                if (simple)
                {
                    string atLeast = StatTable(only.Where(x => x.Op == ComparisonOp.AtLeast));
                    string atMost = StatTable(only.Where(x => x.Op == ComparisonOp.AtMost));
                    if (atLeast != null) yield return "at_least = " + atLeast;
                    if (atMost != null) yield return "at_most = " + atMost;
                }
                else
                {
                    yield return "condition = " + Quote(parsed.ToString());
                }
            }

            if (c.After.Count > 0)
            {
                yield return "after = { " + string.Join(", ", c.After.Select(Quote)) + " }";
            }

            if (c.From is ScenarioDay from)
            {
                yield return "date = { " + DateParts(from) + " }";
            }
        }

        static string StatTable(IEnumerable<Comparison> comparisons)
        {
            List<Comparison> list = comparisons.ToList();
            return list.Count == 0 ? null : "{ " + string.Join(", ", list.Select(x => Key(x.Stat) + " = " + Number(x.Value))) + " }";
        }

        static readonly HashSet<string> s_LuaKeywords = new HashSet<string>(StringComparer.Ordinal)
        {
            "and", "break", "do", "else", "elseif", "end", "false", "for", "function", "goto", "if", "in",
            "local", "nil", "not", "or", "repeat", "return", "then", "true", "until", "while",
        };

        /// <summary>A table key: the bare name, or ["name"] for a Lua keyword.</summary>
        static string Key(string name) => s_LuaKeywords.Contains(name) ? "[" + Quote(name) + "]" : name;

        static string DateParts(ScenarioDay d) =>
            d.Month == 1 && d.Day == 1 ? $"year = {d.Year}" : $"year = {d.Year}, month = {d.Month}, day = {d.Day}";

        /// <summary>A number as Lua reads it back exactly, with no exponent for ordinary values.</summary>
        public static string Number(double v)
        {
            if (v == Math.Floor(v) && Math.Abs(v) < 1e15)
            {
                return ((long)v).ToString(CultureInfo.InvariantCulture);
            }

            return v.ToString("R", CultureInfo.InvariantCulture);
        }

        /// <summary>Cents as euros, the unit scenario files use: 2000000, 1234.5, -0.05.</summary>
        public static string Money(long cents)
        {
            string sign = cents < 0 ? "-" : string.Empty;
            ulong abs = cents < 0 ? (ulong)(-(cents + 1)) + 1 : (ulong)cents;
            ulong whole = abs / 100, frac = abs % 100;
            if (frac == 0) return sign + whole.ToString(CultureInfo.InvariantCulture);
            string f = frac.ToString("D2", CultureInfo.InvariantCulture).TrimEnd('0');
            return sign + whole.ToString(CultureInfo.InvariantCulture) + "." + f;
        }

        /// <summary>A Lua string literal; UTF-8 text stays as it is, control characters are escaped.</summary>
        public static string Quote(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (char c in s ?? string.Empty)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < ' ' || c == '\u007f') sb.Append('\\').Append(((int)c).ToString("D3", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }

            return sb.Append('"').ToString();
        }

        static string OneLine(string s) => (s ?? string.Empty).Replace('\n', ' ').Replace('\r', ' ');
    }
}
