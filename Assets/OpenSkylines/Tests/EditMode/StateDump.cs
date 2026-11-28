using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using OpenSkylines.Core.Saving;
using Unity.Entities;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Every field of an object graph, as (path, value) lines, by reflection: the state
    /// that is saved and the state that is not. Unordered collections are written sorted,
    /// with their enumeration order as a separate ".order" line; arrays without their
    /// trailing empty slots (capacity is not state); entities as "entity" (their numbers
    /// change with a load by design); delegates, types, native containers and other
    /// systems are left out.
    /// </summary>
    public sealed class StateDump
    {
        const int MaxDepth = 12;
        readonly List<(string, string)> m_Lines = new List<(string, string)>();
        readonly HashSet<object> m_Seen = new HashSet<object>(new Identity());
        int m_Budget = 1_500_000;

        public List<(string, string)> Of(params (string name, object root)[] roots)
        {
            foreach ((string name, object root) in roots) Walk(name, root, 0);
            return m_Lines;
        }

        void Add(string path, string value)
        {
            if (--m_Budget >= 0) m_Lines.Add((path, value));
        }

        void Walk(string path, object value, int depth)
        {
            if (m_Budget < 0) return;
            if (value == null)
            {
                Add(path, "null");
                return;
            }

            Type t = value.GetType();
            if (t.IsPrimitive)
            {
                Add(path, Primitive(value));
                return;
            }

            if (value is string s)
            {
                Add(path, "\"" + s + "\"");
                return;
            }

            if (t.IsEnum || value is decimal || value is DateTime)
            {
                Add(path, Convert.ToString(value, CultureInfo.InvariantCulture));
                return;
            }

            if (value is Entity)
            {
                Add(path, "entity");
                return;
            }

            if (depth > 0 && Skipped(t))
            {
                return;
            }

            if (!t.IsValueType && !m_Seen.Add(value))
            {
                Add(path, "(seen " + t.Name + ")");
                return;
            }

            if (depth > MaxDepth)
            {
                Add(path, "(deep " + t.Name + ")");
                return;
            }

            if (value is IDictionary dictionary)
            {
                var entries = new List<(string key, object value)>();
                foreach (DictionaryEntry e in dictionary) entries.Add((KeyText(e.Key), e.Value));
                Add(path + ".order", OrderHash(entries.Select(e => e.key)));
                Add(path + ".count", entries.Count.ToString(CultureInfo.InvariantCulture));
                foreach ((string key, object v) in entries.OrderBy(e => e.key, StringComparer.Ordinal)) Walk(path + "[" + key + "]", v, depth + 1);
                return;
            }

            if (IsUnorderedSet(t))
            {
                var items = new List<string>();
                foreach (object o in (IEnumerable)value) items.Add(KeyText(o));
                Add(path + ".order", OrderHash(items));
                Add(path, "{" + string.Join(",", items.OrderBy(i => i, StringComparer.Ordinal)) + "}");
                return;
            }

            if (t.IsArray && t.GetArrayRank() > 1)
            {
                // A grid: every element by its indices, in row order (capacity is the shape, so it is state here).
                var grid = (Array)value;
                var lengths = new int[grid.Rank];
                for (int d = 0; d < grid.Rank; d++) lengths[d] = grid.GetLength(d);
                Add(path + ".shape", string.Join("x", lengths));
                var index = new int[grid.Rank];
                for (long n = 0; n < grid.LongLength; n++)
                {
                    long rest = n;
                    for (int d = grid.Rank - 1; d >= 0; d--)
                    {
                        index[d] = (int)(rest % Math.Max(1, lengths[d]));
                        rest /= Math.Max(1, lengths[d]);
                    }

                    Walk(path + "[" + string.Join(",", index) + "]", grid.GetValue(index), depth + 1);
                    if (m_Budget < 0) return;
                }

                return;
            }

            if (t.IsArray)
            {
                var array = (Array)value;
                int used = array.Length;
                while (used > 0 && IsEmpty(array.GetValue(used - 1))) used--;
                Add(path + ".used", used.ToString(CultureInfo.InvariantCulture));
                for (int i = 0; i < used; i++) Walk(path + "[" + i + "]", array.GetValue(i), depth + 1);
                return;
            }

            if (value is IEnumerable sequence && t.Namespace != null && t.Namespace.StartsWith("System.Collections", StringComparison.Ordinal))
            {
                int i = 0;
                foreach (object o in sequence) Walk(path + "[" + i++ + "]", o, depth + 1);
                Add(path + ".count", i.ToString(CultureInfo.InvariantCulture));
                return;
            }

            foreach (FieldInfo f in Fields(t))
            {
                object v;
                try
                {
                    v = f.GetValue(value);
                }
                catch (Exception e)
                {
                    Add(path + "." + f.Name, "(unreadable " + e.GetType().Name + ")");
                    continue;
                }

                Walk(path + "." + Clean(f.Name), v, depth + 1);
            }
        }

        static readonly Dictionary<Type, FieldInfo[]> s_Fields = new Dictionary<Type, FieldInfo[]>();

        /// <summary>
        /// The traffic system's copies of process-wide revision counters (street water, snow,
        /// wear, lifts): each world compares them with the static counter, which every load in
        /// the process moves on, so their numbers differ between worlds by design.
        /// </summary>
        static readonly HashSet<string> ProcessCounters = new HashSet<string> { "m_WaterRevision", "m_SnowRevision", "m_WearRevision", "m_LiftVersion" };

        static FieldInfo[] Fields(Type t)
        {
            if (s_Fields.TryGetValue(t, out FieldInfo[] cached)) return cached;
            var list = new List<FieldInfo>();
            for (Type at = t; at != null && at != typeof(object) && at != typeof(ValueType); at = at.BaseType)
            {
                if (at == typeof(ComponentSystemBase) || at == typeof(SystemBase)) break; // the system's own fields, not ECS plumbing
                foreach (FieldInfo f in at.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (!f.FieldType.IsPointer && f.FieldType != typeof(IntPtr) && f.FieldType != typeof(UIntPtr) && !ProcessCounters.Contains(f.Name)) list.Add(f);
                }
            }

            FieldInfo[] result = list.ToArray();
            s_Fields[t] = result;
            return result;
        }

        /// <summary>"&lt;Name&gt;k__BackingField" as "Name".</summary>
        static string Clean(string name) => name.StartsWith("<", StringComparison.Ordinal) && name.Contains(">") ? name.Substring(1, name.IndexOf('>') - 1) : name;

        static bool Skipped(Type t)
        {
            if (typeof(Delegate).IsAssignableFrom(t) || typeof(MemberInfo).IsAssignableFrom(t) || typeof(UnityEngine.Object).IsAssignableFrom(t))
            {
                return true;
            }

            if (typeof(ComponentSystemBase).IsAssignableFrom(t) || t == typeof(World) || t == typeof(EntityManager) || t == typeof(EntityQuery) || t == typeof(SystemHandle))
            {
                return true;
            }

            string ns = t.Namespace ?? "";
            return ns.StartsWith("Unity.Collections", StringComparison.Ordinal) || ns.StartsWith("Unity.Entities", StringComparison.Ordinal) ||
                   ns.StartsWith("System.Threading", StringComparison.Ordinal) || ns.StartsWith("System.Reflection", StringComparison.Ordinal) ||
                   t.Name.StartsWith("Native", StringComparison.Ordinal) || t.Name.StartsWith("Unsafe", StringComparison.Ordinal);
        }

        static bool IsUnorderedSet(Type t)
        {
            if (!t.IsGenericType) return false;
            Type g = t.GetGenericTypeDefinition();
            return g == typeof(HashSet<>);
        }

        static bool IsEmpty(object o)
        {
            if (o == null) return true;
            Type t = o.GetType();
            return t.IsValueType && o.Equals(Activator.CreateInstance(t));
        }

        string KeyText(object key)
        {
            if (key == null) return "null";
            Type t = key.GetType();
            if (t.IsPrimitive) return Primitive(key);
            if (key is string s) return s;
            if (key is Entity) return "entity";
            if (t.IsEnum || t.IsValueType) return Convert.ToString(key, CultureInfo.InvariantCulture);
            return "(" + t.Name + ")"; // an object key: its identity means nothing across worlds
        }

        static string OrderHash(IEnumerable<string> keys)
        {
            ulong h = Fnv.Offset;
            foreach (string k in keys) h = Fnv.Add(h, Encoding.UTF8.GetBytes(k + "\n"));
            return h.ToString("x16", CultureInfo.InvariantCulture);
        }

        static string Primitive(object v) => v switch
        {
            float f => f.ToString("R", CultureInfo.InvariantCulture) + "f",
            double d => d.ToString("R", CultureInfo.InvariantCulture),
            _ => Convert.ToString(v, CultureInfo.InvariantCulture),
        };

        sealed class Identity : IEqualityComparer<object>
        {
            public new bool Equals(object x, object y) => ReferenceEquals(x, y);
            public int GetHashCode(object o) => RuntimeHelpers.GetHashCode(o);
        }
    }
}
