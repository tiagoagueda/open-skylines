using System;
using System.Collections.Generic;
using System.Linq;
using Lua;
using OpenSkylines.Core;
using OpenSkylines.Core.Modding;

namespace OpenSkylines.Scripting
{
    /// <summary>Broad families of land-use plan zones, inspired by the French PLU.</summary>
    public enum LandUseGroup
    {
        Residential,
        Commercial,
        Industrial,
        Mixed,
        Agricultural,
        Natural,
        Protected,
    }

    /// <summary>One zone type of the land-use plan, as a ruleset defines it.</summary>
    public sealed class LandUseClass
    {
        public string Id { get; internal set; }
        public string Name { get; internal set; }
        public LandUseGroup Group { get; internal set; }
        /// <summary>Tallest building allowed, in centimetres; 0 means nothing may be built.</summary>
        public long MaxHeightCm { get; internal set; }
        /// <summary>Most floor area per unit of plot area, in thousandths (800 = 0.8).</summary>
        public long MaxFloorAreaRatioMilli { get; internal set; }
        /// <summary>Most polluting industry class allowed, 0 (none) to 3 (heavy).</summary>
        public int MaxPollutionClass { get; internal set; }
    }

    /// <summary>One tax the municipality may levy, with the range the national rules allow.</summary>
    public sealed class TaxRule
    {
        public string Id { get; internal set; }
        public string Name { get; internal set; }
        /// <summary>Rates in basis points (100 = 1 %).</summary>
        public int DefaultRateBp { get; internal set; }
        public int MinRateBp { get; internal set; }
        public int MaxRateBp { get; internal set; }
    }

    /// <summary>
    /// Country and local rules as data, loaded from a Lua ruleset in a package
    /// (see the <c>rulesets</c> key of the manifest). The game ships
    /// <c>core.rules/default</c>; a scenario can impose another, or the player
    /// picks one for a sandbox game.
    ///
    /// A ruleset script returns a table:
    /// <code>
    /// return {
    ///   id = "default", name = "Default rules",
    ///   election_term_years = 4,
    ///   taxes = { { id = "residential", name = "...", default_rate = 0.09, min_rate = 0, max_rate = 0.29 }, ... },
    ///   land_use_classes = { { id = "residential_low", name = "...", group = "residential",
    ///                          max_height_m = 12, max_floor_area_ratio = 0.8, max_pollution_class = 0 }, ... },
    ///   tax_due = function(tax_id, base, rate) return base * rate end,   -- optional
    ///   on_new_day = function(date) end, on_new_month = function(date) end, -- optional
    /// }
    /// </code>
    /// Numbers are converted to fixed point (centimetres, basis points,
    /// thousandths, cents) once, when the ruleset loads or a hook returns.
    /// </summary>
    public sealed class Ruleset : IDisposable
    {
        /// <summary>Package id + "/" + ruleset id, unique across packages.</summary>
        public string FullId { get; private set; }
        public string Id { get; private set; }
        public string Name { get; private set; }
        public string PackageId { get; private set; }
        public int ElectionTermYears { get; private set; }
        public IReadOnlyList<TaxRule> Taxes { get; private set; }
        public IReadOnlyList<LandUseClass> LandUseClasses { get; private set; }

        public bool HasTaxHook => m_TaxDue.Type == LuaValueType.Function;

        readonly LuaSandbox m_Sandbox;
        LuaValue m_TaxDue = LuaValue.Nil;
        LuaValue m_OnNewDay = LuaValue.Nil;
        LuaValue m_OnNewMonth = LuaValue.Nil;

        Ruleset(LuaSandbox sandbox)
        {
            m_Sandbox = sandbox;
        }

        public TaxRule Tax(string id) => Taxes.FirstOrDefault(t => t.Id == id);
        public LandUseClass LandUse(string id) => LandUseClasses.FirstOrDefault(c => c.Id == id);

        /// <summary>Loads every ruleset the packages declare, in load order.</summary>
        public static List<Ruleset> LoadAll(IEnumerable<ModPackage> loadOrder, in SimClock clock, List<string> errors = null)
        {
            var result = new List<Ruleset>();
            foreach (ModPackage package in loadOrder)
            {
                foreach (string path in package.Manifest.Rulesets)
                {
                    try
                    {
                        result.Add(Load(package, path, clock));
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

        public static Ruleset Load(ModPackage package, string path, in SimClock clock) =>
            FromSource(package.Id, package.ReadText(path), path, clock);

        public static Ruleset FromSource(string packageId, string source, string chunkName, in SimClock clock)
        {
            var sandbox = new LuaSandbox(packageId);
            try
            {
                sandbox.Enter(clock);
                LuaValue[] returned = sandbox.Run(source, chunkName);
                if (returned.Length == 0 || !returned[0].TryRead(out LuaTable table))
                {
                    throw new ScriptException($"{packageId}: {chunkName} must return a table");
                }

                var r = new Ruleset(sandbox) { PackageId = packageId };
                var reader = new TableReader(table, $"{packageId}: {chunkName}");
                r.Id = reader.String("id");
                r.FullId = packageId + "/" + r.Id;
                r.Name = reader.String("name", r.Id);
                r.ElectionTermYears = (int)reader.Integer("election_term_years", 4, 1, 20);

                var taxes = new List<TaxRule>();
                foreach (TableReader t in reader.List("taxes"))
                {
                    var tax = new TaxRule
                    {
                        Id = t.String("id"),
                        Name = t.String("name", null),
                        MinRateBp = (int)t.Fixed("min_rate", 10_000, 0, 0, 10_000),
                        MaxRateBp = (int)t.Fixed("max_rate", 10_000, 10_000, 0, 10_000),
                    };
                    tax.Name ??= tax.Id;
                    tax.DefaultRateBp = (int)t.Fixed("default_rate", 10_000, tax.MinRateBp, tax.MinRateBp, tax.MaxRateBp);
                    taxes.Add(tax);
                }

                var classes = new List<LandUseClass>();
                foreach (TableReader c in reader.List("land_use_classes"))
                {
                    var luc = new LandUseClass
                    {
                        Id = c.String("id"),
                        Name = c.String("name", null),
                        Group = c.Enum<LandUseGroup>("group"),
                        MaxHeightCm = c.Fixed("max_height_m", 100, 0, 0, 100_000),
                        MaxFloorAreaRatioMilli = c.Fixed("max_floor_area_ratio", 1000, 0, 0, 100_000),
                        MaxPollutionClass = (int)c.Integer("max_pollution_class", 0, 0, 3),
                    };
                    luc.Name ??= luc.Id;
                    classes.Add(luc);
                }

                RejectDuplicates(taxes.Select(t => t.Id), "tax", r.FullId);
                RejectDuplicates(classes.Select(c => c.Id), "land-use class", r.FullId);
                r.Taxes = taxes;
                r.LandUseClasses = classes;
                r.m_TaxDue = reader.Function("tax_due");
                r.m_OnNewDay = reader.Function("on_new_day");
                r.m_OnNewMonth = reader.Function("on_new_month");
                return r;
            }
            catch
            {
                sandbox.Dispose();
                throw;
            }
        }

        static void RejectDuplicates(IEnumerable<string> ids, string what, string ruleset)
        {
            string dup = ids.GroupBy(i => i).FirstOrDefault(g => g.Count() > 1)?.Key;
            if (dup != null)
            {
                throw new ScriptException($"{ruleset}: {what} '{dup}' is defined twice");
            }
        }

        /// <summary>
        /// Tax owed, in cents, on a base amount in cents at a rate in basis
        /// points. Runs the ruleset's tax_due hook when it has one (for
        /// brackets, allowances and so on), otherwise base * rate. The result is
        /// rounded to whole cents and never negative.
        /// </summary>
        public long TaxDue(string taxId, long baseCents, int rateBp, in SimClock clock)
        {
            if (Tax(taxId) == null)
            {
                throw new ArgumentException($"{FullId} has no tax '{taxId}'");
            }

            if (!HasTaxHook)
            {
                return Math.Max(0, baseCents * rateBp / 10_000);
            }

            m_Sandbox.Enter(clock);
            LuaValue[] r = m_Sandbox.Call(m_TaxDue, "tax_due", taxId, (double)baseCents, rateBp / 10_000.0);
            if (r.Length == 0 || !r[0].TryRead(out double owed) || double.IsNaN(owed) || double.IsInfinity(owed))
            {
                throw new ScriptException($"{FullId}: tax_due must return a number");
            }

            return Math.Max(0, ScriptValues.ToFixed(owed, 1));
        }

        /// <summary>Runs the calendar hooks that apply this tick. Called by <see cref="RulesetHookSystem"/>.</summary>
        public void RunCalendarHooks(in SimClock clock)
        {
            if (!clock.StartedNewDay || (m_OnNewDay.Type != LuaValueType.Function && m_OnNewMonth.Type != LuaValueType.Function))
            {
                return;
            }

            m_Sandbox.Enter(clock);
            Core.Calendar.CalendarDate d = clock.Date;
            var date = new LuaTable();
            date["year"] = (double)d.Year;
            date["month"] = (double)d.Month;
            date["day"] = (double)d.Day;
            if (m_OnNewDay.Type == LuaValueType.Function)
            {
                m_Sandbox.Call(m_OnNewDay, "on_new_day", date);
            }

            if (clock.StartedNewMonth && m_OnNewMonth.Type == LuaValueType.Function)
            {
                m_Sandbox.Call(m_OnNewMonth, "on_new_month", date);
            }
        }

        /// <summary>For tests and tools: where this ruleset's game.command and print go.</summary>
        public LuaSandbox Sandbox => m_Sandbox;

        public void Dispose() => m_Sandbox.Dispose();

        public override string ToString() => FullId;

        /// <summary>Reads a Lua table with checks and messages for ruleset authors.</summary>
        sealed class TableReader
        {
            readonly LuaTable m_Table;
            readonly string m_Where;

            public TableReader(LuaTable table, string where)
            {
                m_Table = table;
                m_Where = where;
            }

            LuaValue Raw(string key) => m_Table[key];

            public string String(string key)
            {
                if (!Raw(key).TryRead(out string s) || s.Length == 0)
                {
                    throw new ScriptException($"{m_Where}: '{key}' must be a non-empty string");
                }

                return s;
            }

            public string String(string key, string fallback)
            {
                LuaValue v = Raw(key);
                return v.Type == LuaValueType.Nil ? fallback : String(key);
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
                    throw new ScriptException($"{m_Where}: '{key}' must be a number");
                }

                return d;
            }

            public long Integer(string key, long fallback, long min, long max)
            {
                double d = Number(key, fallback);
                if (d != Math.Floor(d) || d < min || d > max)
                {
                    throw new ScriptException($"{m_Where}: '{key}' must be a whole number from {min} to {max}");
                }

                return (long)d;
            }

            /// <summary>A decimal number stored as whole 1/scale units; bounds and fallback are in those units.</summary>
            public long Fixed(string key, long scale, long fallback, long min, long max)
            {
                LuaValue v = Raw(key);
                long value = v.Type == LuaValueType.Nil ? fallback : ScriptValues.ToFixed(Number(key, 0), scale);
                if (value < min || value > max)
                {
                    throw new ScriptException($"{m_Where}: '{key}' must be from {min / (double)scale} to {max / (double)scale}");
                }

                return value;
            }

            public T Enum<T>(string key) where T : struct
            {
                string s = String(key);
                if (!System.Enum.TryParse(s, true, out T value) || s.Any(char.IsDigit))
                {
                    throw new ScriptException($"{m_Where}: '{key}' must be one of {string.Join(", ", System.Enum.GetNames(typeof(T)).Select(n => n.ToLowerInvariant()))}");
                }

                return value;
            }

            public LuaValue Function(string key)
            {
                LuaValue v = Raw(key);
                if (v.Type != LuaValueType.Nil && v.Type != LuaValueType.Function)
                {
                    throw new ScriptException($"{m_Where}: '{key}' must be a function");
                }

                return v;
            }

            /// <summary>The array part of a list-of-tables field, in order.</summary>
            public IEnumerable<TableReader> List(string key)
            {
                LuaValue v = Raw(key);
                if (v.Type == LuaValueType.Nil)
                {
                    yield break;
                }

                if (!v.TryRead(out LuaTable list))
                {
                    throw new ScriptException($"{m_Where}: '{key}' must be a list of tables");
                }

                for (int i = 1; i <= list.ArrayLength; i++)
                {
                    if (!list[(double)i].TryRead(out LuaTable item))
                    {
                        throw new ScriptException($"{m_Where}: {key}[{i}] must be a table");
                    }

                    yield return new TableReader(item, $"{m_Where}: {key}[{i}]");
                }
            }
        }
    }
}
