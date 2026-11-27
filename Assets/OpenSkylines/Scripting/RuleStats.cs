using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenSkylines.Scripting
{
    /// <summary>What a statistic counts, which decides how scripts see it.</summary>
    public enum StatUnit
    {
        /// <summary>A whole count (people, jobs, buildings). Scripts see the same number.</summary>
        Count,

        /// <summary>Money in cents. Scripts see euros (or the game currency) as a decimal number.</summary>
        MoneyCents,

        /// <summary>A share in basis points (100 = 1 %). Scripts see a fraction (0.05 = 5 %).</summary>
        ShareBp,

        /// <summary>A length or area in the simulation's fixed units, given to scripts unchanged.</summary>
        Raw,
    }

    /// <summary>
    /// The numbers rulesets and scenarios read through <c>game.stat(name)</c>
    /// (unlock rules, objectives, hooks). Systems that own a number register
    /// a provider for it; until then the name is known but reads 0, and
    /// <c>game.has_stat(name)</c> says false. Providers must read simulation
    /// state only (never frame or wall time) so every machine sees the same
    /// value at the same tick. Main thread.
    /// </summary>
    public static class RuleStats
    {
        /// <summary>The statistics the game defines. Mods may register more with any snake_case name.</summary>
        public static readonly IReadOnlyDictionary<string, (StatUnit unit, string meaning)> Known =
            new Dictionary<string, (StatUnit, string)>(StringComparer.Ordinal)
            {
                ["population"] = (StatUnit.Count, "people living in the municipality"),
                ["households"] = (StatUnit.Count, "households living in the municipality"),
                ["electors"] = (StatUnit.Count, "residents old enough to vote in local elections"),
                ["jobs"] = (StatUnit.Count, "jobs in the municipality, filled or not"),
                ["workers"] = (StatUnit.Count, "residents with a job anywhere"),
                ["unemployed"] = (StatUnit.Count, "residents looking for work"),
                ["buildings"] = (StatUnit.Count, "finished buildings"),
                ["homes"] = (StatUnit.Count, "dwellings in finished buildings"),
                ["road_length_m"] = (StatUnit.Count, "length of road, in metres"),
                ["transit_lines"] = (StatUnit.Count, "public transport lines of every mode"),
                ["bus_lines"] = (StatUnit.Count, "bus, trolleybus and coach lines"),
                ["tram_lines"] = (StatUnit.Count, "tram and light rail lines"),
                ["metro_lines"] = (StatUnit.Count, "metro lines"),
                ["rail_lines"] = (StatUnit.Count, "commuter, main-line and high-speed train lines"),
                ["ferry_lines"] = (StatUnit.Count, "ferry lines"),
                ["districts"] = (StatUnit.Count, "districts drawn on the map"),
                ["player_is_mayor"] = (StatUnit.Count, "1 while the player's party holds the mayor's office, else 0"),
                ["mayor_terms"] = (StatUnit.Count, "terms in a row the player's party has held the mayor's office (0 out of office)"),
                ["promises_kept"] = (StatUnit.Count, "promises the player's party made and kept"),
                ["money"] = (StatUnit.MoneyCents, "the municipality's cash"),
                ["debt"] = (StatUnit.MoneyCents, "the municipality's outstanding loans"),
                ["monthly_income"] = (StatUnit.MoneyCents, "income over the last full month"),
                ["monthly_spending"] = (StatUnit.MoneyCents, "spending over the last full month"),
                ["approval"] = (StatUnit.ShareBp, "share of residents who approve of the mayor"),
                ["unemployment_rate"] = (StatUnit.ShareBp, "unemployed as a share of the labour force"),
                ["power_supplied"] = (StatUnit.ShareBp, "share of electricity demand met"),
                ["water_supplied"] = (StatUnit.ShareBp, "share of drinking water demand met"),
                ["sewage_collected"] = (StatUnit.ShareBp, "share of wastewater the sewers carry away"),
                ["sewage_treated"] = (StatUnit.ShareBp, "share of collected sewage that is treated, not spilled"),
            };

        static readonly Dictionary<string, (StatUnit unit, Func<long> read)> s_Providers =
            new Dictionary<string, (StatUnit, Func<long>)>(StringComparer.Ordinal);

        /// <summary>Names a script may read: the known ones and any registered by mods.</summary>
        public static IEnumerable<string> Names => Known.Keys.Union(s_Providers.Keys).OrderBy(n => n, StringComparer.Ordinal);

        /// <summary>
        /// Gives a statistic its source. Call from a system's OnCreate (and
        /// unregister in OnDestroy). A known statistic keeps its unit.
        /// </summary>
        public static void Register(string name, StatUnit unit, Func<long> read)
        {
            if (string.IsNullOrEmpty(name) || read == null)
            {
                throw new ArgumentException("a statistic needs a name and a reader");
            }

            if (Known.TryGetValue(name, out var known) && known.unit != unit)
            {
                throw new ArgumentException($"statistic '{name}' is measured as {known.unit}, not {unit}");
            }

            s_Providers[name] = (unit, read);
        }

        public static void Register(string name, Func<long> read) =>
            Register(name, Known.TryGetValue(name, out var k) ? k.unit : StatUnit.Count, read);

        public static void Unregister(string name) => s_Providers.Remove(name);

        public static bool Has(string name) => name != null && s_Providers.ContainsKey(name);

        public static bool IsKnown(string name) => name != null && (Known.ContainsKey(name) || s_Providers.ContainsKey(name));

        public static StatUnit UnitOf(string name) =>
            s_Providers.TryGetValue(name, out var p) ? p.unit : Known.TryGetValue(name, out var k) ? k.unit : StatUnit.Count;

        /// <summary>The value in simulation units (cents, basis points, ...); 0 when nothing provides it yet.</summary>
        public static long Read(string name)
        {
            if (!IsKnown(name))
            {
                throw new ArgumentException($"unknown statistic '{name}'");
            }

            return s_Providers.TryGetValue(name, out var p) ? p.read() : 0;
        }

        /// <summary>The value as scripts see it: euros for money, fractions for shares.</summary>
        public static double ReadForScript(string name)
        {
            long v = Read(name);
            switch (UnitOf(name))
            {
                case StatUnit.MoneyCents: return v / 100.0;
                case StatUnit.ShareBp: return v / 10_000.0;
                default: return v;
            }
        }

        /// <summary>Removes every provider. For tests and when a game ends.</summary>
        public static void Clear() => s_Providers.Clear();

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Clear();
    }
}
