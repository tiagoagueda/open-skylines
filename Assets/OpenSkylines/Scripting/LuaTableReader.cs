using System;
using System.Collections.Generic;
using System.Linq;
using Lua;

namespace OpenSkylines.Scripting
{
    /// <summary>
    /// Reads a Lua table that a ruleset or scenario returned, with checks and
    /// messages written for script authors ("taxes[2]: 'max_rate' must be from
    /// 0 to 1"). Numbers become fixed point here, once.
    /// </summary>
    internal sealed class LuaTableReader
    {
        readonly LuaTable m_Table;

        public string Where { get; }

        public LuaTableReader(LuaTable table, string where)
        {
            m_Table = table;
            Where = where;
        }

        public LuaTable Source => m_Table;

        public LuaValue Raw(string key) => m_Table[key];

        public bool Has(string key) => Raw(key).Type != LuaValueType.Nil;

        public ScriptException Error(string message) => new ScriptException($"{Where}: {message}");

        public string String(string key)
        {
            if (!Raw(key).TryRead(out string s) || s.Length == 0)
            {
                throw Error($"'{key}' must be a non-empty string");
            }

            return s;
        }

        public string String(string key, string fallback) => Has(key) ? String(key) : fallback;

        public bool Bool(string key, bool fallback)
        {
            LuaValue v = Raw(key);
            if (v.Type == LuaValueType.Nil)
            {
                return fallback;
            }

            return v.TryRead(out bool b) ? b : throw Error($"'{key}' must be true or false");
        }

        double Number(string key, double fallback)
        {
            LuaValue v = Raw(key);
            if (v.Type == LuaValueType.Nil)
            {
                return fallback;
            }

            if (!v.TryRead(out double d) || double.IsNaN(d) || double.IsInfinity(d))
            {
                throw Error($"'{key}' must be a number");
            }

            return d;
        }

        public long Integer(string key, long fallback, long min, long max)
        {
            double d = Number(key, fallback);
            if (d != Math.Floor(d) || d < min || d > max)
            {
                throw Error($"'{key}' must be a whole number from {min} to {max}");
            }

            return (long)d;
        }

        /// <summary>A decimal number stored as whole 1/scale units; bounds and fallback are in those units.</summary>
        public long Fixed(string key, long scale, long fallback, long min, long max)
        {
            long value = Has(key) ? ScriptValues.ToFixed(Number(key, 0), scale) : fallback;
            if (value < min || value > max)
            {
                throw Error(FormattableString.Invariant($"'{key}' must be from {min / (double)scale} to {max / (double)scale}"));
            }

            return value;
        }

        /// <summary>A snake_case word naming an enum member ("dhondt", "fewer_votes", "state").</summary>
        public T Enum<T>(string key) where T : struct => ParseEnum<T>(String(key), key);

        public T Enum<T>(string key, T fallback) where T : struct => Has(key) ? Enum<T>(key) : fallback;

        public T ParseEnum<T>(string word, string key) where T : struct
        {
            string name = word.Replace("_", string.Empty);
            if (word.Any(char.IsDigit) || !System.Enum.TryParse(name, true, out T value))
            {
                throw Error($"'{key}' must be one of {string.Join(", ", System.Enum.GetNames(typeof(T)).Select(SnakeCase))}, not \"{word}\"");
            }

            return value;
        }

        public static string SnakeCase(string pascal)
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < pascal.Length; i++)
            {
                if (i > 0 && char.IsUpper(pascal[i]) && !char.IsUpper(pascal[i - 1]))
                {
                    sb.Append('_');
                }

                sb.Append(char.ToLowerInvariant(pascal[i]));
            }

            return sb.ToString();
        }

        public LuaValue Function(string key)
        {
            LuaValue v = Raw(key);
            if (v.Type != LuaValueType.Nil && v.Type != LuaValueType.Function)
            {
                throw Error($"'{key}' must be a function");
            }

            return v;
        }

        /// <summary>A nested table, or null when absent.</summary>
        public LuaTableReader Table(string key)
        {
            LuaValue v = Raw(key);
            if (v.Type == LuaValueType.Nil)
            {
                return null;
            }

            return v.TryRead(out LuaTable t) ? new LuaTableReader(t, $"{Where}: {key}") : throw Error($"'{key}' must be a table");
        }

        /// <summary>True when the table has an array part (a list).</summary>
        public bool IsList => m_Table.ArrayLength > 0;

        /// <summary>The array part of a list-of-tables field, in order.</summary>
        public IEnumerable<LuaTableReader> List(string key)
        {
            LuaValue v = Raw(key);
            if (v.Type == LuaValueType.Nil)
            {
                return Enumerable.Empty<LuaTableReader>();
            }

            if (!v.TryRead(out LuaTable list))
            {
                throw Error($"'{key}' must be a list of tables");
            }

            return new LuaTableReader(list, $"{Where}: {key}").Items();
        }

        /// <summary>This table's array part, each item a table.</summary>
        public IEnumerable<LuaTableReader> Items()
        {
            var items = new List<LuaTableReader>();
            for (int i = 1; i <= m_Table.ArrayLength; i++)
            {
                if (!m_Table[(double)i].TryRead(out LuaTable item))
                {
                    throw new ScriptException($"{Where}[{i}] must be a table");
                }

                items.Add(new LuaTableReader(item, $"{Where}[{i}]"));
            }

            return items;
        }

        /// <summary>A list of strings, or empty when absent.</summary>
        public List<string> Strings(string key)
        {
            var result = new List<string>();
            LuaValue v = Raw(key);
            if (v.Type == LuaValueType.Nil)
            {
                return result;
            }

            if (!v.TryRead(out LuaTable list))
            {
                throw Error($"'{key}' must be a list of strings");
            }

            for (int i = 1; i <= list.ArrayLength; i++)
            {
                if (!list[(double)i].TryRead(out string s) || s.Length == 0)
                {
                    throw Error($"{key}[{i}] must be a non-empty string");
                }

                result.Add(s);
            }

            return result;
        }

        /// <summary>The string keys of a table-of-anything field, sorted, so the order never depends on hashing.</summary>
        public IEnumerable<(string key, LuaValue value)> Entries(string key)
        {
            LuaTableReader t = Table(key);
            return t == null ? Enumerable.Empty<(string, LuaValue)>() : t.Entries();
        }

        public IEnumerable<(string key, LuaValue value)> Entries()
        {
            var keys = new List<string>();
            foreach (KeyValuePair<LuaValue, LuaValue> pair in m_Table)
            {
                if (!pair.Key.TryRead(out string k))
                {
                    throw Error("keys must be names");
                }

                keys.Add(k);
            }

            keys.Sort(StringComparer.Ordinal);
            return keys.Select(k => (k, m_Table[k])).ToList();
        }

        public LuaTableReader Child(LuaValue value, string key) =>
            value.TryRead(out LuaTable t) ? new LuaTableReader(t, $"{Where}: {key}") : throw Error($"'{key}' must be a table");
    }
}
