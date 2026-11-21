using System;
using System.Collections.Generic;
using Lua;
using OpenSkylines.Core.Politics;

namespace OpenSkylines.Scripting
{
    /// <summary>
    /// Turns a Lua table that holds only data into plain .NET values for
    /// <see cref="DataTable"/>: strings, numbers (double), booleans, lists and
    /// nested tables. Functions are refused, so what it returns never calls
    /// back into a script. Uses nothing but the interpreter, so plain .NET
    /// tests can load the shipped scripts with it.
    /// </summary>
    public static class LuaData
    {
        const int MaxDepth = 32;

        /// <summary>The table as a <see cref="DataTable"/>; <paramref name="where"/> names it in messages.</summary>
        public static DataTable ToTable(LuaTable table, string where)
        {
            object value = Convert(table, where, 0);
            return value is IReadOnlyDictionary<string, object> map
                ? new DataTable(map, where)
                : throw new GovernanceException($"{where}: must be a table with named entries, not a list");
        }

        static object Convert(LuaValue v, string where, int depth)
        {
            switch (v.Type)
            {
                case LuaValueType.Nil:
                    return null;
                case LuaValueType.Boolean when v.TryRead(out bool b):
                    return b;
                case LuaValueType.Number when v.TryRead(out double d):
                    return d;
                case LuaValueType.String when v.TryRead(out string s):
                    return s;
                case LuaValueType.Table when v.TryRead(out LuaTable t):
                    if (depth >= MaxDepth)
                    {
                        throw new GovernanceException($"{where}: tables nest too deep");
                    }

                    return ConvertTable(t, where, depth + 1);
                default:
                    throw new GovernanceException($"{where}: only text, numbers, true/false and tables are allowed here, not {v.Type.ToString().ToLowerInvariant()}");
            }
        }

        static object ConvertTable(LuaTable t, string where, int depth)
        {
            int length = t.ArrayLength;
            var map = new Dictionary<string, object>(StringComparer.Ordinal);
            int listed = 0;
            foreach (KeyValuePair<LuaValue, LuaValue> pair in t)
            {
                if (pair.Key.TryRead(out string key))
                {
                    map[key] = Convert(pair.Value, $"{where}: {key}", depth);
                }
                else if (pair.Key.TryRead(out double index) && index >= 1 && index <= length && index == Math.Floor(index))
                {
                    listed++;
                }
                else
                {
                    throw new GovernanceException($"{where}: keys must be names or list positions");
                }
            }

            if (length == 0 && listed == 0)
            {
                return map;
            }

            if (map.Count > 0)
            {
                throw new GovernanceException($"{where}: a table is either a list or has named entries, not both");
            }

            var list = new List<object>(length);
            for (int i = 1; i <= length; i++)
            {
                list.Add(Convert(t[(double)i], $"{where}[{i}]", depth));
            }

            return list;
        }
    }
}
