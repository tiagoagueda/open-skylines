using System;
using System.Collections.Generic;
using Lua;
using OpenSkylines.Commands;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Notifications;

namespace OpenSkylines.Scripting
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

        public ScriptArgs(LuaTable table, string command)
        {
            m_Table = table;
            m_Command = command;
        }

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

        /// <summary>A number stored in the simulation as a whole count of 1/scale units (cents, basis points).</summary>
        public long Fixed(string key, long scale) => ScriptValues.ToFixed(Number(key), scale);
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
                    default: throw new ArgumentException($"set_calendar_pace: pace must be \"day\", \"week\" or \"month\", not \"{pace}\"");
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

                // The rules themselves set it: no vote.
                return new SetTaxRateCommand(id, (int)rate, tax.MinRateBp, tax.MaxRateBp, approved: true);
            });
            Register("unlock", args =>
                new UnlockFeatureCommand(args.String("feature"), args.Has("message") ? args.String("message") : null));
            Register("post_notification", args =>
            {
                Importance importance = args.Has("importance") ? ParseWord<Importance>(args.String("importance"), "post_notification", "importance") : Importance.Info;
                NotificationArea area = args.Has("area") ? ParseWord<NotificationArea>(args.String("area"), "post_notification", "area") : NotificationArea.General;
                return new PostNotificationCommand(importance, area, args.String("title"), args.Has("body") ? args.String("body") : null, args.Has("source") ? args.String("source") : "script");
            });
        }

        static T ParseWord<T>(string word, string command, string key) where T : struct
        {
            if (word.Length == 0 || char.IsDigit(word[0]) || !Enum.TryParse(word.Replace("_", string.Empty), true, out T value))
            {
                throw new ArgumentException($"{command}: '{key}' must be one of {string.Join(", ", Enum.GetNames(typeof(T)))} (in lower case), not \"{word}\"");
            }

            return value;
        }

        public static IEnumerable<string> Names => s_Factories.Keys;

        /// <summary>Adds a command scripts can call. Names are snake_case verbs ("set_tax_rate").</summary>
        public static void Register(string name, Func<ScriptArgs, ISimCommand> factory)
        {
            if (string.IsNullOrEmpty(name) || factory == null)
            {
                throw new ArgumentException("a script command needs a name and a factory");
            }

            s_Factories[name] = factory;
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
