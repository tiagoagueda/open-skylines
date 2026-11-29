using System;
using System.Collections.Generic;
using System.Linq;
using Lua;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Achievements;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Rules;

namespace OpenSkylines.Scripting
{
    /// <summary>
    /// Answers scripts' questions about the running game that live in the
    /// simulation (is a feature unlocked?). The system that runs scripts sets
    /// these before each entry, from its own world.
    /// </summary>
    public static class RulesQueries
    {
        public static Func<string, bool> IsUnlocked = _ => true;

        public static void Reset() => IsUnlocked = _ => true;

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Reset();
    }

    /// <summary>
    /// A condition from a scenario: statistics at least or at most some
    /// values, a condition in the achievements' language (<c>condition</c>),
    /// other features unlocked first, a date reached, and an optional Lua
    /// function. All parts must hold.
    /// </summary>
    internal sealed class ScenarioCondition
    {
        public readonly List<(string stat, double value)> AtLeast = new List<(string, double)>();
        public readonly List<(string stat, double value)> AtMost = new List<(string, double)>();
        public readonly List<string> After = new List<string>();
        public long FromCalendarMs = long.MinValue;
        public LuaValue When = LuaValue.Nil;

        /// <summary>The <c>condition</c> text, or null: <see cref="AchievementCondition"/>; a statistic nothing provides never satisfies it.</summary>
        public AchievementCondition Stats;

        public static ScenarioCondition Read(LuaTableReader r)
        {
            var c = new ScenarioCondition();
            ReadStats(r, "at_least", c.AtLeast);
            ReadStats(r, "at_most", c.AtMost);
            string text = r.String("condition", null);
            if (text != null)
            {
                try
                {
                    c.Stats = AchievementCondition.Parse(text);
                }
                catch (FormatException e)
                {
                    throw r.Error($"'condition': {e.Message}");
                }

                foreach (string stat in c.Stats.Stats)
                {
                    if (!RuleStats.IsKnown(stat))
                    {
                        throw r.Error($"'condition': unknown statistic '{stat}' (known: {string.Join(", ", RuleStats.Names)})");
                    }
                }
            }

            c.After.AddRange(r.Strings("after"));
            LuaTableReader date = r.Table("date");
            if (date != null)
            {
                c.FromCalendarMs = Scenario.ReadDate(date);
            }

            c.When = r.Function("when");
            return c;
        }

        static void ReadStats(LuaTableReader r, string key, List<(string, double)> into)
        {
            LuaTableReader t = r.Table(key);
            foreach ((string stat, LuaValue value) in r.Entries(key))
            {
                if (!RuleStats.IsKnown(stat))
                {
                    throw t.Error($"unknown statistic '{stat}' (known: {string.Join(", ", RuleStats.Names)})");
                }

                if (!value.TryRead(out double d) || double.IsNaN(d) || double.IsInfinity(d))
                {
                    throw t.Error($"'{stat}' must be a number");
                }

                into.Add((stat, d));
            }
        }

        /// <summary>The condition in the player's words (<see cref="UnlockHints"/>); a Lua function is only mentioned.</summary>
        public string Hint()
        {
            var parts = new List<string>();
            parts.AddRange(AtLeast.Select(s => UnlockHints.One(new Comparison(s.stat, ComparisonOp.AtLeast, s.value))));
            parts.AddRange(AtMost.Select(s => UnlockHints.One(new Comparison(s.stat, ComparisonOp.AtMost, s.value))));
            if (Stats != null) parts.Add(UnlockHints.Conditions(Stats.AnyOf));
            if (FromCalendarMs != long.MinValue)
            {
                parts.Add(Core.Localization.Translations.T("from {0}", ScenarioDay.FromMilliseconds(FromCalendarMs).ToString()));
            }

            if (After.Count > 0) parts.Add(Core.Localization.Translations.T("after other unlocks"));
            if (When.Type == LuaValueType.Function) parts.Add(Core.Localization.Translations.T("when the scenario's own condition holds"));
            return UnlockHints.All(parts);
        }

        public bool IsEmpty =>AtLeast.Count == 0 && AtMost.Count == 0 && Stats == null && After.Count == 0 && FromCalendarMs == long.MinValue && When.Type != LuaValueType.Function;

        /// <summary>The condition as the scenario editor holds it (a <c>when</c> function cannot be shown, only flagged).</summary>
        public ScenarioDraftCondition ToDraft() => new ScenarioDraftCondition
        {
            Stats = ScenarioDraftCondition.StatsText(AtLeast, AtMost, Stats?.Text),
            After = new List<string>(After),
            From = FromCalendarMs == long.MinValue ? (ScenarioDay?)null : ScenarioDay.FromMilliseconds(FromCalendarMs),
            HadLuaFunction = When.Type == LuaValueType.Function,
        };

        public bool Holds(LuaSandbox sandbox, in SimClock clock, string what)
        {
            if (clock.CalendarMs < FromCalendarMs)
            {
                return false;
            }

            foreach (string feature in After)
            {
                if (!RulesQueries.IsUnlocked(feature))
                {
                    return false;
                }
            }

            foreach ((string stat, double value) in AtLeast)
            {
                if (RuleStats.ReadForScript(stat) < value)
                {
                    return false;
                }
            }

            foreach ((string stat, double value) in AtMost)
            {
                if (RuleStats.ReadForScript(stat) > value)
                {
                    return false;
                }
            }

            if (Stats != null && !Stats.Holds(stat => RuleStats.Has(stat) ? RuleStats.ReadForScript(stat) : (double?)null))
            {
                return false;
            }

            if (When.Type != LuaValueType.Function)
            {
                return true;
            }

            sandbox.Enter(clock);
            LuaValue[] r = sandbox.Call(When, what);
            return r.Length > 0 && r[0].TryRead(out bool ok) && ok;
        }
    }

    /// <summary>A feature a scenario locks until its condition holds.</summary>
    public sealed class UnlockRule
    {
        public string Feature { get; internal set; }
        public string Message { get; internal set; }
        internal ScenarioCondition Condition;

        /// <summary>What unlocks it, as a locked button says it ("at 2,000 residents"), translated; null when it cannot be put in words.</summary>
        public string Hint() => Condition?.Hint();
    }

    /// <summary>A goal of a scenario. Non-optional objectives decide whether it is won or lost.</summary>
    public sealed class Objective
    {
        public string Id { get; internal set; }
        public string Text { get; internal set; }
        public bool Optional { get; internal set; }
        /// <summary>Calendar time the objective must be met by, or long.MaxValue for no deadline.</summary>
        public long DeadlineMs { get; internal set; } = long.MaxValue;
        internal ScenarioCondition Condition;
    }

    /// <summary>
    /// A scenario: a starting point, the ruleset it imposes, features it
    /// keeps locked until unlock rules are met, and objectives. Loaded from a
    /// Lua file listed under <c>scenarios</c> in a package manifest; the
    /// format is in docs/RULESETS.md ("Scenarios"). Sandbox games have no
    /// scenario and everything unlocked.
    /// </summary>
    public sealed class Scenario : IDisposable
    {
        public string FullId { get; private set; }
        public string Id { get; private set; }
        public string Name { get; private set; }
        public string Description { get; private set; }
        public string PackageId { get; private set; }
        /// <summary>Full id of the ruleset the scenario imposes.</summary>
        public string RulesetId { get; private set; }
        /// <summary>Calendar date the game starts on, or null to keep the new-game setting.</summary>
        public long? StartCalendarMs { get; private set; }
        /// <summary>Money the municipality starts with, in cents, or null for the economy's default.</summary>
        public long? StartMoneyCents { get; private set; }
        /// <summary>The city's name (<c>start.city_name</c>, #626), or empty to keep the new-game screen's or the map's.</summary>
        public string CityName { get; private set; } = string.Empty;
        /// <summary>The calendar pace it sets (<c>pace</c>, #653), or null to keep the new-game setting.</summary>
        public CalendarPace? Pace { get; private set; }
        /// <summary>The construction speed it sets (<c>construction_speed</c>, #653), or null to keep the new-game setting.</summary>
        public Core.Setup.ConstructionSpeed? ConstructionSpeed { get; private set; }
        public IReadOnlyList<UnlockRule> Unlocks { get; private set; }
        public IReadOnlyList<Objective> Objectives { get; private set; }
        /// <summary>
        /// What keeping playing after a win means (<c>continue_with</c>):
        /// the scenario's rules stay (the default) or everything unlocks.
        /// Keeping playing after a loss is always a sandbox.
        /// </summary>
        public ScenarioContinuation ContinueWith { get; private set; }

        /// <summary>
        /// Package holding the map the scenario starts on (<c>map</c>), its own
        /// unless the value names another (<c>"package.id:maps/x"</c>); null
        /// when the player picks the map.
        /// </summary>
        public string MapPackageId { get; private set; }

        /// <summary>The map's folder inside <see cref="MapPackageId"/> (it holds a <c>map.json</c>), or null.</summary>
        public string MapPath { get; private set; }

        /// <summary>
        /// The starting city (<c>city</c>): a save game in the scenario's own
        /// package, made on <see cref="MapPath"/>, that a new game starts from
        /// instead of an empty map. Null for none. It needs a <c>map</c>.
        /// </summary>
        public string CityPath { get; private set; }

        /// <summary>True when the file has calendar hooks (on_new_day, on_new_month, on_new_year).</summary>
        public bool HasHooks { get; private set; }

        /// <summary>
        /// Its <c>asset_dates</c>: assets it offers or withholds whatever their
        /// dates (<c>["package/asset"] = "always"</c>, <c>"never"</c> or
        /// <c>"1950..1990"</c>; docs/ASSETS.md "Overriding dates"), in force
        /// from the first day of the game.
        /// </summary>
        public IReadOnlyList<Core.Assets.AssetDateOverride> AssetDates { get; private set; } = Array.Empty<Core.Assets.AssetDateOverride>();

        /// <summary>Features locked when the scenario starts.</summary>
        public IReadOnlyList<string> LockedFeatures => Unlocks.Select(u => u.Feature).ToList();

        readonly LuaSandbox m_Sandbox;
        CalendarHooks m_Hooks;
        readonly HashSet<string> m_Issued = new HashSet<string>(StringComparer.Ordinal);

        Scenario(LuaSandbox sandbox)
        {
            m_Sandbox = sandbox;
        }

        public LuaSandbox Sandbox => m_Sandbox;

        public static List<Scenario> LoadAll(IEnumerable<ModPackage> loadOrder, in SimClock clock, List<string> errors = null)
        {
            var result = new List<Scenario>();
            List<ModPackage> packages = loadOrder.ToList();
            foreach (ModPackage package in packages)
            {
                foreach (string path in package.Manifest.Scenarios)
                {
                    try
                    {
                        Scenario s = FromSource(package.Id, package.ReadText(path), path, clock);
                        string missing = MissingContent(s, packages);
                        if (missing != null)
                        {
                            s.Dispose();
                            throw new ScriptException($"{package.Id}: {path}: {missing}");
                        }

                        result.Add(s);
                    }
                    catch (Exception e) when (e is ScriptException || e is ModException)
                    {
                        if (errors == null)
                        {
                            throw;
                        }

                        errors.Add(e.Message);
                    }
                }
            }

            return result;
        }

        /// <summary>What a scenario's <c>map</c> or <c>city</c> names that the packages do not have, or null.</summary>
        static string MissingContent(Scenario s, List<ModPackage> packages)
        {
            if (s.MapPath == null) return null;
            ModPackage mapPackage = packages.FirstOrDefault(p => p.Id == s.MapPackageId);
            if (mapPackage == null)
            {
                return $"'map' is in package '{s.MapPackageId}', which is not loaded (add it to the dependencies)";
            }

            if (!mapPackage.Exists(ScenarioPackage.MapFileOf(s.MapPath)))
            {
                return $"'map' names '{s.MapPath}', which has no map.json in {s.MapPackageId}";
            }

            ModPackage own = packages.FirstOrDefault(p => p.Id == s.PackageId);
            if (s.CityPath != null && (own == null || !own.Exists(s.CityPath)))
            {
                return $"'city' names '{s.CityPath}', which is not in the package";
            }

            return null;
        }

        public static Scenario FromSource(string packageId, string source, string chunkName, in SimClock clock)
        {
            // Scenarios are read to be listed too: game.command stays closed but in the running
            // scenario's calendar hooks (CalendarHooks.Run, #509); its conditions may not act.
            var sandbox = new LuaSandbox(packageId) { CommandsOpen = false };
            try
            {
                sandbox.Enter(clock);
                LuaValue[] returned = sandbox.RunWithoutCommands(source, chunkName);
                if (returned.Length == 0 || !returned[0].TryRead(out LuaTable table))
                {
                    throw new ScriptException($"{packageId}: {chunkName} must return a table");
                }

                var reader = new LuaTableReader(table, $"{packageId}: {chunkName}");
                var s = new Scenario(sandbox) { PackageId = packageId };
                s.Id = reader.String("id");
                s.FullId = packageId + "/" + s.Id;
                s.Name = reader.String("name", s.Id);
                s.Description = reader.String("description", string.Empty);
                s.RulesetId = reader.String("ruleset", Rules.DefaultRulesetId);
                string continueWith = reader.String("continue_with", ScenarioEnd.ScenarioWord);
                s.ContinueWith = ScenarioEnd.Parse(continueWith)
                    ?? throw reader.Error($"'continue_with' must be \"{ScenarioEnd.ScenarioWord}\" or \"{ScenarioEnd.SandboxWord}\", not '{continueWith}'");
                string map = reader.String("map", null);
                if (map != null)
                {
                    if (!ScenarioPackage.TryParseReference(packageId, map, out string mapPackage, out string mapPath, out string mapError))
                    {
                        throw reader.Error($"'map' {mapError}");
                    }

                    s.MapPackageId = mapPackage;
                    s.MapPath = mapPath;
                }

                string city = reader.String("city", null);
                if (city != null)
                {
                    if (map == null)
                    {
                        throw reader.Error("'city' needs a 'map': the starting city was built on it");
                    }

                    if (!ScenarioPackage.TryParseReference(packageId, city, out string cityPackage, out string cityPath, out string cityError) || cityPackage != packageId)
                    {
                        throw reader.Error($"'city' {cityError ?? "must be a save game in the scenario's own package"}");
                    }

                    s.CityPath = cityPath;
                }

                LuaTableReader start = reader.Table("start");
                if (start != null)
                {
                    if (start.Has("year"))
                    {
                        s.StartCalendarMs = ReadDate(start) + 6 * GameCalendar.MsPerHour;
                    }

                    if (start.Has("money"))
                    {
                        s.StartMoneyCents = start.Fixed("money", 100, 0, -(1L << 52), 1L << 52);
                    }

                    // The city's name (issue #626): left out, the new-game screen's or the map's.
                    s.CityName = Core.Naming.CityNameCatalog.Clean(start.String("city_name", string.Empty));
                }

                string pace = reader.String("pace", null);
                if (pace != null)
                {
                    s.Pace = ScenarioTimes.ParsePace(pace) ?? throw reader.Error($"'pace' must be {ScenarioTimes.PaceWords}, not '{pace}'");
                }

                string speed = reader.String("construction_speed", null);
                if (speed != null)
                {
                    s.ConstructionSpeed = ScenarioTimes.ParseSpeed(speed)
                        ?? throw reader.Error($"'construction_speed' must be {ScenarioTimes.SpeedWords}, not '{speed}'");
                }

                var unlocks = new List<UnlockRule>();
                foreach (LuaTableReader u in reader.List("unlocks"))
                {
                    var rule = new UnlockRule { Feature = u.String("feature"), Message = u.String("message", null), Condition = ScenarioCondition.Read(u) };
                    if (rule.Condition.IsEmpty)
                    {
                        throw u.Error("an unlock needs a condition: 'at_least', 'at_most', 'condition', 'after', 'date' or 'when'");
                    }

                    unlocks.Add(rule);
                }

                var objectives = new List<Objective>();
                foreach (LuaTableReader o in reader.List("objectives"))
                {
                    var obj = new Objective
                    {
                        Id = o.String("id"),
                        Optional = o.Bool("optional", false),
                        Condition = ScenarioCondition.Read(o),
                    };
                    obj.Text = o.String("text", obj.Id);
                    LuaTableReader by = o.Table("by");
                    if (by != null)
                    {
                        obj.DeadlineMs = ReadDate(by);
                    }

                    if (obj.Condition.IsEmpty)
                    {
                        throw o.Error("an objective needs a condition: 'at_least', 'at_most', 'condition', 'after', 'date' or 'when'");
                    }

                    objectives.Add(obj);
                }

                Dup(unlocks.Select(u => u.Feature), "unlock of feature", reader.Where);
                Dup(objectives.Select(o => o.Id), "objective", reader.Where);
                foreach (string after in unlocks.SelectMany(u => u.Condition.After).Concat(objectives.SelectMany(o => o.Condition.After)))
                {
                    if (unlocks.All(u => u.Feature != after))
                    {
                        throw reader.Error($"'after' names '{after}', which this scenario never locks");
                    }
                }

                var datePairs = new List<KeyValuePair<string, string>>();
                foreach ((string asset, LuaValue value) in reader.Entries(Core.Assets.AssetDateOverrides.ManifestTable))
                {
                    if (!value.TryRead(out string text))
                    {
                        throw reader.Error($"asset_dates: '{asset}' must be \"always\", \"never\" or dates such as \"1950..1990\"");
                    }

                    datePairs.Add(new KeyValuePair<string, string>(asset, text));
                }

                var dateErrors = new List<string>();
                s.AssetDates = Core.Assets.AssetDateOverrides.Read(Core.Assets.AssetDateSource.Scenario, s.FullId, datePairs, dateErrors);
                if (dateErrors.Count > 0)
                {
                    throw reader.Error(dateErrors[0]);
                }

                s.Unlocks = unlocks;
                s.Objectives = objectives;
                s.m_Hooks = new CalendarHooks(reader);
                s.HasHooks = reader.Has("on_new_day") || reader.Has("on_new_month") || reader.Has("on_new_year");
                return s;
            }
            catch
            {
                sandbox.Dispose();
                throw;
            }
        }

        internal static long ReadDate(LuaTableReader d)
        {
            int year = (int)d.Integer("year", 0, 1, 9999);
            int month = (int)d.Integer("month", 1, 1, 12);
            int day = (int)d.Integer("day", 1, 1, GameCalendar.DaysInMonth(year, month));
            return GameCalendar.ToMilliseconds(year, month, day);
        }

        static void Dup(IEnumerable<string> ids, string what, string where)
        {
            string dup = ids.GroupBy(i => i).FirstOrDefault(g => g.Count() > 1)?.Key;
            if (dup != null)
            {
                throw new ScriptException($"{where}: {what} '{dup}' is listed twice");
            }
        }

        /// <summary>
        /// The scenario as the in-game scenario editor edits it
        /// (<see cref="ScenarioDraft"/>), which <see cref="ScenarioLuaWriter"/>
        /// writes back as a file this class reads to the same draft. Lua
        /// functions (<c>when</c>, calendar hooks) cannot be shown; the draft
        /// flags where they were.
        /// </summary>
        public ScenarioDraft ToDraft() => new ScenarioDraft
        {
            Id = Id,
            Name = Name,
            Description = Description,
            RulesetId = RulesetId,
            ContinueWith = ContinueWith,
            StartDate = StartCalendarMs is long start ? ScenarioDay.FromMilliseconds(start) : (ScenarioDay?)null,
            StartMoneyCents = StartMoneyCents,
            Pace = Pace,
            ConstructionSpeed = ConstructionSpeed,
            HadHooks = HasHooks,
            Unlocks = Unlocks.Select(u => new ScenarioDraftUnlock { Feature = u.Feature, Message = u.Message ?? string.Empty, Condition = u.Condition.ToDraft() }).ToList(),
            Objectives = Objectives.Select(o => new ScenarioDraftObjective
            {
                Id = o.Id,
                Text = o.Text,
                Optional = o.Optional,
                By = o.DeadlineMs == long.MaxValue ? (ScenarioDay?)null : ScenarioDay.FromMilliseconds(o.DeadlineMs),
                Condition = o.Condition.ToDraft(),
            }).ToList(),
            CityName = CityName,
        };

        /// <summary>The command that starts this scenario's rule state: its features locked.</summary>
        public ISimCommand BeginCommand() => new BeginRulesCommand(UnlockMode.ScenarioUnlocks, LockedFeatures);

        /// <summary>
        /// Checks unlock rules and objectives against the game now, and returns
        /// the commands for what changed (each issued once). Runs the
        /// scenario's calendar hooks too. Called once per calendar day by
        /// <see cref="ScenarioSystem"/>; <paramref name="objectiveState"/>
        /// says whether an objective is already met (false), failed (true) or
        /// open (null).
        /// </summary>
        public List<ISimCommand> Evaluate(in SimClock clock, Func<string, bool?> objectiveState)
        {
            var commands = new List<ISimCommand>();
            foreach (UnlockRule u in Unlocks)
            {
                if (!m_Issued.Contains("unlock:" + u.Feature) && !RulesQueries.IsUnlocked(u.Feature) && u.Condition.Holds(m_Sandbox, clock, $"unlock {u.Feature}"))
                {
                    m_Issued.Add("unlock:" + u.Feature);
                    commands.Add(new UnlockFeatureCommand(u.Feature, u.Message));
                }
            }

            // Outcome after this evaluation, counting results already recorded.
            var met = new HashSet<string>(StringComparer.Ordinal);
            var failed = new HashSet<string>(StringComparer.Ordinal);
            foreach (Objective o in Objectives)
            {
                bool? state = objectiveState(o.Id);
                if (state == false) met.Add(o.Id);
                if (state == true) failed.Add(o.Id);
            }

            var results = new List<(Objective o, bool fail)>();
            foreach (Objective o in Objectives)
            {
                if (met.Contains(o.Id) || failed.Contains(o.Id) || m_Issued.Contains("objective:" + o.Id))
                {
                    continue;
                }

                if (clock.CalendarMs > o.DeadlineMs)
                {
                    failed.Add(o.Id);
                    results.Add((o, true));
                }
                else if (o.Condition.Holds(m_Sandbox, clock, $"objective {o.Id}"))
                {
                    met.Add(o.Id);
                    results.Add((o, false));
                }
            }

            ScenarioOutcome outcome = Objectives.Any(o => !o.Optional && failed.Contains(o.Id)) ? ScenarioOutcome.Lost
                : Objectives.Any(o => !o.Optional) && Objectives.Where(o => !o.Optional).All(o => met.Contains(o.Id)) ? ScenarioOutcome.Won
                : ScenarioOutcome.Running;
            foreach ((Objective o, bool fail) in results)
            {
                m_Issued.Add("objective:" + o.Id);
                string message = fail ? $"Objective missed: {o.Text}" : $"Objective met: {o.Text}";
                commands.Add(new ObjectiveResultCommand(o.Id, fail, outcome, message));
            }

            var sink = m_Sandbox.CommandSink;
            m_Sandbox.CommandSink = commands.Add;
            try
            {
                m_Hooks.Run(m_Sandbox, clock);
            }
            finally
            {
                m_Sandbox.CommandSink = sink;
            }

            return commands;
        }

        public void Dispose() => m_Sandbox.Dispose();

        public override string ToString() => FullId;
    }

    /// <summary>The scenario of the running game, or null in sandbox.</summary>
    public static class Scenarios
    {
        public static Scenario Current { get; private set; }

        public static void Activate(Scenario scenario)
        {
            if (Current != null && Current != scenario)
            {
                Current.Dispose();
            }

            Current = scenario;
        }

        public static void Clear()
        {
            Current?.Dispose();
            Current = null;
        }

        /// <summary>
        /// Puts a loaded game's scenario back in force (#443): loads the
        /// scenario <paramref name="fullId"/> afresh from the running game's
        /// packages (<see cref="GameContent.Loaded"/>) and activates it, so its
        /// unlock rules, objectives and calendar hooks run again. Nothing is
        /// queued: what it locked, unlocked and decided is the save's rule
        /// state. It is read with the same clock as a new start
        /// (<see cref="GameContent.StartScenario"/>), so every machine that
        /// loads the save runs the same script. An empty id changes nothing:
        /// a sandbox save is loaded with no scenario in force already (the
        /// load flows clear it), and a scenario's starting city (made in the
        /// editor, so it names none) must keep the scenario its new game just
        /// started. False, with a warning, when the scenario is not among the
        /// packages: the game goes on without its script.
        /// </summary>
        public static bool Resume(string fullId, List<string> warnings)
        {
            if (string.IsNullOrEmpty(fullId))
            {
                return true;
            }

            Clear();
            if (!LooksLikeId(fullId))
            {
                // A damaged or hostile save: no package can hold it, so no package is read for it.
                warnings?.Add("The save names a scenario that cannot exist; the game goes on without a scenario script.");
                return false;
            }

            if (Find != null)
            {
                Scenario found = Find(fullId);
                if (found != null)
                {
                    Activate(found);
                    return true;
                }
            }

            IReadOnlyList<ModPackage> packages = GameContent.Loaded?.LoadOrder;
            if (packages == null)
            {
                warnings?.Add($"The scenario '{fullId}' could not be started again: no packages are loaded. Its script does not run.");
                return false;
            }

            var errors = new List<string>();
            SimClock clock = SimClock.Create(Simulation.SimClockSystem.DefaultWorldSeed, GameCalendar.DefaultStartMs);
            List<Scenario> scenarios = Scenario.LoadAll(packages, clock, errors);
            Scenario chosen = scenarios.FirstOrDefault(s => s.FullId == fullId);
            scenarios.Where(s => s != chosen).ToList().ForEach(s => s.Dispose());
            if (chosen == null)
            {
                warnings?.Add($"The scenario '{fullId}' this game was playing is not loaded, so its script does not run." +
                              (errors.Count > 0 ? " " + string.Join(" ", errors) : ""));
                return false;
            }

            Activate(chosen);
            return true;
        }

        /// <summary>"package/id": at most 256 characters, letters, digits, '.', '-' and '_' around one '/'.</summary>
        static bool LooksLikeId(string fullId)
        {
            if (fullId.Length > 256) return false;
            int slash = fullId.IndexOf('/');
            if (slash <= 0 || slash == fullId.Length - 1 || fullId.IndexOf('/', slash + 1) >= 0) return false;
            foreach (char c in fullId)
            {
                if (!(c == '/' || c == '.' || c == '-' || c == '_' || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Where <see cref="Resume"/> looks first for a scenario by full id (a new
        /// instance, or null to look in the packages). For tests; null in a game.
        /// </summary>
        public static Func<string, Scenario> Find;

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Clear();
            Find = null;
        }
    }

    /// <summary>
    /// Which scenario the game runs (#443): its full id, or empty for a
    /// sandbox game or the scenario editor (reading empty changes nothing).
    /// Reading an id starts that scenario's
    /// script again (<see cref="Scenarios.Resume"/>), on every load: a single
    /// player's, a joiner's of the coordinator's snapshot, a replay's. After
    /// the game setup (20) and the rule state (550), which hold what the
    /// scenario already decided. A save from before this section runs the
    /// scenario its game setup names.
    ///
    /// <para>What the script keeps in its own Lua variables between calendar
    /// hooks is not saved: a scenario that needs to remember something should
    /// read it from the game (statistics, the date, what it unlocked), so a
    /// loaded game goes on as one played through (docs/RULESETS.md).</para>
    /// </summary>
    [Core.Saving.SaveSection]
    public sealed class ScenarioSaveSection : Core.Saving.SaveSection
    {
        public const string SectionId = "scripting.scenario";

        public override string Id => SectionId;
        public override int Version => 1;
        public override int Order => 560;

        public override void Write(Core.Saving.SaveWriter w) => w.Out.Write(Scenarios.Current?.FullId ?? string.Empty);

        public override void Read(Core.Saving.SaveReader r) =>
            Scenarios.Resume(Core.Saving.BoundedRead.String(r.In, 1024), r.Warnings);

        public override void ReadMissing(Core.Saving.SaveReader r)
        {
            Core.Setup.GameSetup setup = Core.Setup.GameSetup.Current;
            bool scenario = setup != null && setup.Mode == Core.Setup.GameMode.Scenario && !string.IsNullOrEmpty(setup.ScenarioId) &&
                            !Core.GameSession.IsScenarioEditor;
            Scenarios.Resume(scenario ? setup.ScenarioId : null, r.Warnings);
        }
    }
}
