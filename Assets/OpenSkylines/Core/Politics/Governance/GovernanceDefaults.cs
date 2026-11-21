using System.Collections.Generic;

namespace OpenSkylines.Core.Politics
{
    /// <summary>
    /// The hierarchy used when no governance script is loaded at all (a
    /// test, or a ruleset loaded without the core.rules package): a mayor who
    /// may do everything, and councillors. Games normally use the script
    /// <c>core.rules/generic</c>.
    /// </summary>
    public static class GovernanceDefaults
    {
        /// <summary>The id rulesets get when they do not name a hierarchy.</summary>
        public const string GenericId = "core.rules/generic";

        public const string FallbackId = "builtin/minimal";

        public static GovernanceDefinition Minimal() => GovernanceReader.Read(new DataTable(Map(
            ("id", "minimal"),
            ("name", "Mayor and council"),
            ("levels", List(Map(("id", "municipality"), ("kind", "municipality")))),
            ("bodies", List(Map(("id", "assembly"), ("level", "municipality"), ("elections", "assembly")))),
            ("offices", List(
                Map(("id", "mayor"), ("name", "Mayor"), ("icon", "crown"), ("level", "municipality"), ("body", "assembly"),
                    ("elected_by", "assembly"), ("head", true), ("playable", true), ("permissions", List("*"))),
                Map(("id", "councillor"), ("name", "Councillor"), ("icon", "vote"), ("level", "municipality"), ("body", "assembly"),
                    ("elected_by", "assembly"), ("playable", true), ("max_holders", 101.0),
                    ("permissions", List("politics.vote", "politics.propose", "politics.petition", "politics.motion", "politics.campaign"))))),
            ("opposition_office", "councillor")), "builtin"), "builtin");

        static IReadOnlyDictionary<string, object> Map(params (string key, object value)[] entries)
        {
            var d = new Dictionary<string, object>();
            foreach ((string key, object value) in entries)
            {
                d[key] = value;
            }

            return d;
        }

        static IReadOnlyList<object> List(params object[] items) => items;
    }
}
