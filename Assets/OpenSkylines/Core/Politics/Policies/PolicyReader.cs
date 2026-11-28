using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Politics.Policies
{
    /// <summary>
    /// Reads and checks a package's policy definitions (issue #318; format in docs/POLITICS.md,
    /// "Policies"): a <c>policies</c> file returns a list of tables, one per policy. Everything
    /// is checked here, so a wrong file fails when the game loads it, with a message for its
    /// author, never in play.
    /// </summary>
    public static class PolicyReader
    {
        static readonly HashSet<string> s_Keys = new HashSet<string>(StringComparer.Ordinal)
        {
            "id", "name", "description", "category", "scopes", "decision", "mechanism", "value",
            "stance", "residents", "town", "asset_dates",
        };

        static readonly HashSet<string> s_ValueKeys = new HashSet<string>(StringComparer.Ordinal)
        {
            "default", "min", "max", "step", "neutral", "unit", "choices",
        };

        static readonly HashSet<string> s_Axes = new HashSet<string>(StringComparer.Ordinal) { "economy", "environment", "growth", "social" };

        /// <summary>Reads every policy of a file's list.</summary>
        public static List<PolicyDefinition> ReadAll(IEnumerable<DataTable> policies, string packageId)
        {
            var all = new List<PolicyDefinition>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (DataTable t in policies)
            {
                PolicyDefinition d = Read(t, packageId);
                if (!seen.Add(d.Id))
                {
                    throw t.Error($"policy '{d.Id}' is defined twice");
                }

                all.Add(d);
            }

            return all;
        }

        /// <summary>Reads one policy's table.</summary>
        public static PolicyDefinition Read(DataTable t, string packageId)
        {
            foreach (string key in t.Keys)
            {
                if (!s_Keys.Contains(key))
                {
                    throw t.Error($"unknown key '{key}' (a policy has {string.Join(", ", s_Keys)})");
                }
            }

            string id = t.String("id");
            if (!IsId(id))
            {
                throw t.Error($"'id' must be lower-case letters, digits, '_', '-', '.' and at most one '/', not \"{id}\"");
            }

            var d = new PolicyDefinition
            {
                Id = id,
                Name = t.String("name"),
                Description = t.String("description", string.Empty),
                Category = t.String("category", "general"),
                Decision = t.String("decision", Decisions.Policy),
                Mechanism = t.Enum("mechanism", PolicyMechanism.None),
                Package = packageId,
            };

            MechanismLimits limits = PolicyDefaults.LimitsOf(d.Mechanism);
            d.Scopes = ReadScopes(t, limits.Scopes);
            if ((d.Scopes & ~limits.Scopes) != 0)
            {
                throw t.Error($"mechanism '{DataTable.SnakeCase(d.Mechanism.ToString())}' works only {ScopeWords(limits.Scopes)}");
            }

            d.Value = ReadValue(t, d.Mechanism, limits);
            d.Stance = ReadStance(t);
            ReadImpacts(t, "residents", d.ResidentImpactBp);
            ReadImpacts(t, "town", d.TownImpactBp);
            d.AssetDates = t.Strings("asset_dates");
            if (d.AssetDates.Count > 0 && (d.Scopes & PolicyScopes.District) != 0)
            {
                throw t.Error("'asset_dates' needs scopes = { \"city\" }: assets have no district");
            }

            return d;
        }

        static bool IsId(string id)
        {
            int slashes = 0;
            foreach (char c in id)
            {
                if (c == '/') slashes++;
                else if (!(c >= 'a' && c <= 'z' || c >= '0' && c <= '9' || c == '_' || c == '-' || c == '.')) return false;
            }

            return slashes <= 1 && id[0] != '/' && id[id.Length - 1] != '/';
        }

        static PolicyScopes ReadScopes(DataTable t, PolicyScopes fallback)
        {
            if (!t.Has("scopes"))
            {
                return fallback;
            }

            PolicyScopes scopes = PolicyScopes.None;
            foreach (string s in t.Strings("scopes"))
            {
                switch (s)
                {
                    case "city": scopes |= PolicyScopes.City; break;
                    case "district": scopes |= PolicyScopes.District; break;
                    default: throw t.Error($"'scopes' may hold \"city\" and \"district\", not \"{s}\"");
                }
            }

            if (scopes == PolicyScopes.None)
            {
                throw t.Error("'scopes' must name \"city\", \"district\" or both");
            }

            return scopes;
        }

        static string ScopeWords(PolicyScopes s) =>
            s == PolicyScopes.District ? "in districts" : s == PolicyScopes.City ? "city-wide" : "city-wide and in districts";

        static PolicyValue ReadValue(DataTable t, PolicyMechanism mechanism, MechanismLimits limits)
        {
            if (!(t.Raw("value") is IReadOnlyDictionary<string, object> raw))
            {
                if (t.Has("value"))
                {
                    throw t.Error("'value' must be a table: { default = 30, min = 20, max = 40, unit = \"km/h\" }");
                }

                if (limits.NeedsValue)
                {
                    throw t.Error($"mechanism '{DataTable.SnakeCase(mechanism.ToString())}' needs a 'value' table");
                }

                return new PolicyValue { Choices = Array.Empty<string>(), Unit = string.Empty };
            }

            var v = new DataTable(raw, $"{t.Where}: value");
            foreach (string key in v.Keys)
            {
                if (!s_ValueKeys.Contains(key))
                {
                    throw v.Error($"unknown key '{key}' (a value has {string.Join(", ", s_ValueKeys)})");
                }
            }

            List<string> choices = v.Strings("choices");
            int min = v.Integer("min", choices.Count > 0 ? limits.Min : int.MinValue, limits.Min, limits.Max);
            if (!v.Has("min") && choices.Count == 0)
            {
                throw v.Error("'min' is needed");
            }

            int max = choices.Count > 0 ? min + choices.Count - 1 : v.Integer("max", min, min, limits.Max);
            if (choices.Count > 0 && v.Has("max"))
            {
                throw v.Error("a value with 'choices' takes its 'max' from them");
            }

            if (max > limits.Max)
            {
                throw v.Error($"there are more choices than mechanism '{DataTable.SnakeCase(mechanism.ToString())}' has");
            }

            int def = v.Integer("default", min, min, max);
            return new PolicyValue
            {
                Has = true,
                Min = min,
                Max = max,
                Default = def,
                Step = v.Integer("step", 1, 1, Math.Max(1, max - min)),
                Neutral = v.Integer("neutral", def, int.MinValue, int.MaxValue),
                Unit = v.String("unit", string.Empty),
                Choices = choices,
            };
        }

        static Ideology ReadStance(DataTable t)
        {
            if (!(t.Raw("stance") is IReadOnlyDictionary<string, object> raw))
            {
                if (t.Has("stance")) throw t.Error("'stance' must be a table: { economy = 0, environment = 30, growth = -10, social = 10 }");
                return default;
            }

            var s = new DataTable(raw, $"{t.Where}: stance");
            foreach (string key in s.Keys)
            {
                if (!s_Axes.Contains(key)) throw s.Error($"unknown axis '{key}' (economy, environment, growth, social)");
            }

            return new Ideology(s.Integer("economy", 0, -100, 100), s.Integer("environment", 0, -100, 100),
                s.Integer("growth", 0, -100, 100), s.Integer("social", 0, -100, 100));
        }

        /// <summary>Effects per topic, in satisfaction points from -50 to 50 (a point is 100 basis points).</summary>
        static void ReadImpacts(DataTable t, string key, int[] into)
        {
            if (!(t.Raw(key) is IReadOnlyDictionary<string, object> raw))
            {
                if (t.Has(key)) throw t.Error($"'{key}' must be a table of topics: {{ noise = 8, safety = 10 }}");
                return;
            }

            var table = new DataTable(raw, $"{t.Where}: {key}");
            foreach (string topic in table.Keys)
            {
                int index = Array.FindIndex(Topics.All, x => DataTable.SnakeCase(x.ToString()) == topic);
                if (index < 0)
                {
                    var names = new List<string>();
                    foreach (Topic x in Topics.All) names.Add(DataTable.SnakeCase(x.ToString()));
                    throw table.Error($"unknown topic '{topic}' ({string.Join(", ", names)})");
                }

                into[index] = table.Integer(topic, 0, -50, 50) * 100;
            }
        }
    }
}
