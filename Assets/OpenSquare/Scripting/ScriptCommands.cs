using System;
using System.Collections.Generic;
using System.Linq;
using Lua;
using OpenSquare.Commands;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Notifications;
using OpenSquare.Core.Sky;

namespace OpenSquare.Scripting
{
    /// <summary>
    /// Arguments a script passed to <c>game.command</c>, read with conversion to
    /// the simulation's own types at the boundary: whole numbers must be whole,
    /// fixed-point values are rounded once, here, the same way on every
    /// machine, so a script's double arithmetic never leaks into the simulation.
    /// </summary>
    public readonly struct ScriptArgs
    {
        readonly LuaTable m_Table;
        readonly string m_Command;

        /// <summary>Who is asking: the rules (no vote, never refused) or a plugin (through politics like a player).</summary>
        public ScriptCaller Caller { get; }

        public ScriptArgs(LuaTable table, string command) : this(table, command, ScriptCaller.Rules)
        {
        }

        public ScriptArgs(LuaTable table, string command, ScriptCaller caller)
        {
            m_Table = table ?? new LuaTable();
            m_Command = command;
            Caller = caller;
        }

        /// <summary>True for the rules themselves: their changes need no vote.</summary>
        public bool FromRules => Caller == ScriptCaller.Rules;

        LuaValue Get(string key)
        {
            LuaValue v = m_Table[key];
            if (v.Type == LuaValueType.Nil)
            {
                throw new ArgumentException($"{m_Command}: missing argument '{key}'");
            }

            return v;
        }

        public bool Has(string key) => m_Table[key].Type != LuaValueType.Nil;

        public string String(string key) =>
            Get(key).TryRead(out string s) ? s : throw new ArgumentException($"{m_Command}: '{key}' must be a string");

        public bool Bool(string key) =>
            Get(key).TryRead(out bool b) ? b : throw new ArgumentException($"{m_Command}: '{key}' must be true or false");

        public double Number(string key) =>
            Get(key).TryRead(out double d) && !double.IsNaN(d) && !double.IsInfinity(d)
                ? d
                : throw new ArgumentException($"{m_Command}: '{key}' must be a number");

        public long Integer(string key)
        {
            double d = Number(key);
            if (d != Math.Floor(d) || Math.Abs(d) > 9_007_199_254_740_992d)
            {
                throw new ArgumentException($"{m_Command}: '{key}' must be a whole number");
            }

            return (long)d;
        }

        /// <summary>A whole number from <paramref name="min"/> to <paramref name="max"/>.</summary>
        public int Integer(string key, int min, int max)
        {
            long v = Integer(key);
            if (v < min || v > max)
            {
                throw new ArgumentException($"{m_Command}: '{key}' must be from {min} to {max}");
            }

            return (int)v;
        }

        /// <summary>A number stored in the simulation as a whole count of 1/scale units (cents, basis points).</summary>
        public long Fixed(string key, long scale) => ScriptValues.ToFixed(Number(key), scale);

        /// <summary>The largest map coordinate a script may name, metres.</summary>
        public const double MaxCoordinate = 1_000_000;

        /// <summary>
        /// A place: a table <c>{ x = ..., z = ... }</c> (metres east and north),
        /// with <c>y</c> optional: the ground's height there when left out.
        /// Coordinates are rounded to centimetres, here, the same way on every
        /// machine.
        /// </summary>
        public Unity.Mathematics.float3 Point(string key)
        {
            if (!Get(key).TryRead(out LuaTable t))
            {
                throw new ArgumentException($"{m_Command}: '{key}' must be a place, {{ x = ..., z = ... }}");
            }

            var inner = new ScriptArgs(t, $"{m_Command}: {key}", Caller);
            double x = inner.Coordinate("x"), z = inner.Coordinate("z");
            double y = inner.Has("y")
                ? inner.Coordinate("y")
                : Core.Terrain.MapSession.HasMap ? Core.Terrain.MapSession.Current.HeightAt(new Unity.Mathematics.float2((float)x, (float)z)) : 0;
            return new Unity.Mathematics.float3((float)Centimetres(x), (float)Centimetres(y), (float)Centimetres(z));
        }

        double Coordinate(string key)
        {
            double v = Number(key);
            if (Math.Abs(v) > MaxCoordinate)
            {
                throw new ArgumentException($"{m_Command}: '{key}' must be within {MaxCoordinate} m of the map's origin");
            }

            return v;
        }

        static double Centimetres(double metres) => ScriptValues.ToFixed(metres, 100) / 100.0;
    }

    /// <summary>Conversions between script numbers and simulation numbers.</summary>
    public static class ScriptValues
    {
        /// <summary>Rounds value * scale to the nearest whole number, halves to even. Throws when out of range.</summary>
        public static long ToFixed(double value, long scale)
        {
            double scaled = Math.Round(value * scale, MidpointRounding.ToEven);
            if (double.IsNaN(scaled) || Math.Abs(scaled) > 9e18)
            {
                throw new ArgumentException($"value {value} is out of range");
            }

            return (long)scaled;
        }
    }

    /// <summary>
    /// The commands scripts may issue, by name. Each entry turns script
    /// arguments into the same <see cref="ISimCommand"/> a player's tool would
    /// build, so scripts can do nothing a player cannot.
    /// </summary>
    public static class ScriptCommands
    {
        static readonly Dictionary<string, Func<ScriptArgs, ISimCommand>> s_Factories =
            new Dictionary<string, Func<ScriptArgs, ISimCommand>>(StringComparer.Ordinal);

        static readonly Dictionary<string, ScriptCommandUse> s_Uses =
            new Dictionary<string, ScriptCommandUse>(StringComparer.Ordinal);

        static ScriptCommands()
        {
            Register("set_calendar_pace", args =>
            {
                string pace = args.String("pace");
                switch (pace)
                {
                    case "day": return new SetCalendarPaceCommand(CalendarPace.DayPerHour);
                    case "week": return new SetCalendarPaceCommand(CalendarPace.WeekPerHour);
                    case "month": return new SetCalendarPaceCommand(CalendarPace.MonthPerHour);
                    case "quarter": return new SetCalendarPaceCommand(CalendarPace.QuarterPerHour);
                    default: throw new ArgumentException($"set_calendar_pace: pace must be \"day\", \"week\", \"month\" or \"quarter\", not \"{pace}\"");
                }
            });
            RegisterRulesCommands();
        }

        static void RegisterRulesCommands()
        {
            Register("set_tax_rate", args =>
            {
                string id = args.String("tax");
                Ruleset rules = Rules.Current ?? throw new ArgumentException("set_tax_rate: no ruleset is in force");
                TaxRule tax = rules.Tax(id) ?? throw new ArgumentException($"set_tax_rate: {rules.FullId} has no tax '{id}'");
                if (!tax.MunicipalitySetsRate)
                {
                    throw new ArgumentException($"set_tax_rate: '{id}' is set by the {tax.SetBy.ToString().ToLowerInvariant()}, not the municipality");
                }

                long rate = args.Fixed("rate", 10_000);
                if (rate < tax.MinRateBp || rate > tax.MaxRateBp)
                {
                    throw new ArgumentException(FormattableString.Invariant($"set_tax_rate: '{id}' must be from {tax.MinRateBp / 10_000.0} to {tax.MaxRateBp / 10_000.0}"));
                }

                // The rules themselves set it: no vote. A plugin's goes through politics, like the player's.
                return new SetTaxRateCommand(id, (int)rate, tax.MinRateBp, tax.MaxRateBp, approved: args.FromRules);
            });
            Register("unlock", args =>
                new UnlockFeatureCommand(args.String("feature"), args.Has("message") ? args.String("message") : null), ScriptCommandUse.RulesOnly);
            Register("post_notification", args =>
            {
                Importance importance = args.Has("importance") ? ParseWord<Importance>(args.String("importance"), "post_notification", "importance") : Importance.Info;
                NotificationArea area = args.Has("area") ? ParseWord<NotificationArea>(args.String("area"), "post_notification", "area") : NotificationArea.General;
                return new PostNotificationCommand(importance, area, args.String("title"), args.Has("body") ? args.String("body") : null, args.Has("source") ? args.String("source") : "script");
            });
            RegisterPluginApiCommands();
        }

        /// <summary>
        /// Plugin API level 1 (docs/PLUGINS.md): money, policies and the
        /// weather. Each builds the command the matching panel builds; from a
        /// plugin it goes through politics like the player's (not approved),
        /// from the rules it applies without a vote.
        /// </summary>
        static void RegisterPluginApiCommands()
        {
            Register("set_fee", args =>
            {
                string id = args.String("fee");
                long cents = args.Fixed("amount", 100);
                MunicipalBudget budget = EconomySession.Current?.Budget;
                if (budget != null)
                {
                    bool known = false;
                    foreach (FeeRule f in budget.Rules.Fees)
                    {
                        if (f.Id != id) continue;
                        known = true;
                        if (cents < f.MinCents || cents > f.MaxCents)
                        {
                            throw new ArgumentException(FormattableString.Invariant($"set_fee: '{id}' must be from {f.MinCents / 100.0} to {f.MaxCents / 100.0}"));
                        }
                    }

                    if (!known)
                    {
                        throw new ArgumentException($"set_fee: the fiscal rules have no fee '{id}'");
                    }
                }

                return new SetFeeCommand(id, cents, approved: args.FromRules);
            });
            Register("take_loan", args =>
            {
                long cents = args.Fixed("amount", 100);
                if (cents <= 0)
                {
                    throw new ArgumentException("take_loan: 'amount' must be more than 0");
                }

                return new TakeLoanCommand(cents, args.Integer("years", 1, 100), approved: args.FromRules);
            });
            Register("repay_loan", args =>
            {
                long cents = args.Has("amount") ? args.Fixed("amount", 100) : 0;
                if (cents < 0)
                {
                    throw new ArgumentException("repay_loan: 'amount' may not be negative");
                }

                return new RepayLoanCommand(args.Integer("loan", 1, int.MaxValue), cents);
            });
            Register("apply_for_grant", args => new ApplyForGrantCommand(args.String("grant")));
            Register("enact_policy", args => new EnactPolicyCommand(args.String("policy"),
                args.Has("district") ? (byte)args.Integer("district", 0, 255) : (byte)0,
                args.Has("value") ? args.Integer("value", int.MinValue, int.MaxValue) : (int?)null,
                approved: args.FromRules));
            Register("repeal_policy", args => new RepealPolicyCommand(args.String("policy"),
                args.Has("district") ? (byte)args.Integer("district", 0, 255) : (byte)0,
                approved: args.FromRules));
            Register("set_weather", args => new SetWeatherCommand(
                ParseWord<WeatherOverride>(args.String("weather"), "set_weather", "weather"),
                args.Has("hours") ? args.Integer("hours", 1, 24 * 31) : 24));

            // Level 2 (#587): building, with the player's own commands, permissions and politics.
            Register("build_road", args =>
            {
                Unity.Mathematics.float3 from = args.Point("from"), to = args.Point("to");
                if (Unity.Mathematics.math.distance(from.xz, to.xz) > MaxRoadLength)
                {
                    throw new ArgumentException($"build_road: at most {MaxRoadLength} m in one command");
                }

                if (Unity.Mathematics.math.distance(from.xz, to.xz) < 1f)
                {
                    throw new ArgumentException("build_road: 'from' and 'to' must be at least 1 m apart");
                }

                return args.Has("via")
                    ? BuildRoadCommand.Curved(from, args.Point("via"), to)
                    : BuildRoadCommand.Straight(from, to);
            });
            Register("zone", args =>
            {
                Unity.Mathematics.float3 at = args.Point("at");
                double radius = args.Number("radius");
                if (radius < 1 || radius > PaintZoneCommand.MaxRadius)
                {
                    throw new ArgumentException($"zone: 'radius' must be from 1 to {PaintZoneCommand.MaxRadius} m");
                }

                // zone = "none" removes zoning.
                string zone = args.String("zone");
                return new PaintZoneCommand(at.xz, (float)radius, zone == "none" ? null : zone);
            });
            Register("place_service_building", args =>
            {
                Unity.Mathematics.float3 at = args.Point("at");
                double yaw = args.Has("yaw") ? args.Number("yaw") : 0;
                if (yaw < -360 || yaw > 360)
                {
                    throw new ArgumentException("place_service_building: 'yaw' must be in degrees, from -360 to 360");
                }

                return new PlaceServiceBuildingCommand(args.String("service"), at.xz, (float)yaw,
                    OpenSquare.Core.GameSession.IsScenarioEditor, approved: args.FromRules);
            });
            Register("demolish_building", args =>
                new DemolishBuildingCommand(args.Point("at").xz, OpenSquare.Core.GameSession.IsScenarioEditor, approved: false));
            foreach (string name in s_Factories.Keys) s_BuiltIn.Add(name);
        }

        static readonly HashSet<string> s_BuiltIn = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>True for the game's own commands, which nothing may replace or remove.</summary>
        public static bool IsBuiltIn(string name) => name != null && s_BuiltIn.Contains(name);

        /// <summary>Removes a command a C# plugin added (#587; done when it unloads). False for an unknown name or one of the game's own.</summary>
        public static bool Unregister(string name)
        {
            if (name == null || IsBuiltIn(name) || !s_Factories.Remove(name)) return false;
            s_Uses.Remove(name);
            return true;
        }

        /// <summary>The longest road one <c>build_road</c> builds, metres.</summary>
        public const float MaxRoadLength = 2000f;

        static T ParseWord<T>(string word, string command, string key) where T : struct
        {
            if (word.Length == 0 || char.IsDigit(word[0]) || !Enum.TryParse(word.Replace("_", string.Empty), true, out T value))
            {
                throw new ArgumentException($"{command}: '{key}' must be one of {string.Join(", ", Enum.GetNames(typeof(T)))} (in lower case), not \"{word}\"");
            }

            return value;
        }

        public static IEnumerable<string> Names => s_Factories.Keys;

        /// <summary>The commands <paramref name="caller"/> may issue, sorted.</summary>
        public static IEnumerable<string> NamesFor(ScriptCaller caller) =>
            s_Factories.Keys.Where(n => caller == ScriptCaller.Rules || UseOf(n) == ScriptCommandUse.Everyone).OrderBy(n => n, StringComparer.Ordinal);

        /// <summary>Who may issue <paramref name="name"/>.</summary>
        public static ScriptCommandUse UseOf(string name) =>
            name != null && s_Uses.TryGetValue(name, out ScriptCommandUse use) ? use : ScriptCommandUse.Everyone;

        /// <summary>
        /// Adds a command scripts can call. Names are snake_case verbs
        /// ("set_tax_rate"); a mod's start with its prefix. The factory may
        /// read <see cref="ScriptArgs.Caller"/>: a change the rules make
        /// needs no vote, a plugin's goes through politics like a player's.
        /// </summary>
        public static void Register(string name, Func<ScriptArgs, ISimCommand> factory, ScriptCommandUse use = ScriptCommandUse.Everyone)
        {
            if (string.IsNullOrEmpty(name) || factory == null)
            {
                throw new ArgumentException("a script command needs a name and a factory");
            }

            if (IsBuiltIn(name))
            {
                throw new ArgumentException($"'{name}' is one of the game's own commands; register a mod's under its own prefix");
            }

            s_Factories[name] = factory;
            s_Uses[name] = use;
        }

        public static bool TryCreate(string name, ScriptArgs args, out ISimCommand command, out string error)
        {
            command = null;
            error = null;
            if (name == null || !s_Factories.TryGetValue(name, out Func<ScriptArgs, ISimCommand> factory))
            {
                error = $"unknown command '{name}'";
                return false;
            }

            if (args.Caller != ScriptCaller.Rules && UseOf(name) == ScriptCommandUse.RulesOnly)
            {
                error = $"{name} is for rulesets and scenarios only";
                return false;
            }

            try
            {
                command = factory(args);
                if (command == null)
                {
                    error = $"{name}: no command";
                    return false;
                }

                return true;
            }
            catch (ArgumentException e)
            {
                error = e.Message;
                return false;
            }
        }
    }
}
