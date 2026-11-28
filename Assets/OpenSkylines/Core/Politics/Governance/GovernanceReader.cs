using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace OpenSkylines.Core.Politics
{
    /// <summary>A governance script is wrong; the message names the place ("offices[3]: 'appointed_by' ...").</summary>
    public sealed class GovernanceException : Exception
    {
        public GovernanceException(string message) : base(message)
        {
        }
    }

    /// <summary>
    /// A script's table after it left the interpreter: string keys to
    /// strings, numbers (double), booleans, lists (<see cref="IReadOnlyList{T}"/>
    /// of object) and nested tables. The scripting layer converts Lua tables
    /// to this, so the governance model needs no interpreter and is tested
    /// in plain .NET.
    /// </summary>
    public sealed class DataTable
    {
        readonly IReadOnlyDictionary<string, object> m_Values;

        public string Where { get; }

        public DataTable(IReadOnlyDictionary<string, object> values, string where)
        {
            m_Values = values ?? new Dictionary<string, object>();
            Where = where;
        }

        public IEnumerable<string> Keys => m_Values.Keys.OrderBy(k => k, StringComparer.Ordinal);

        public bool Has(string key) => m_Values.TryGetValue(key, out object v) && v != null;

        public object Raw(string key) => m_Values.TryGetValue(key, out object v) ? v : null;

        public GovernanceException Error(string message) => new GovernanceException($"{Where}: {message}");

        public string String(string key)
        {
            if (!(Raw(key) is string s) || s.Length == 0)
            {
                throw Error($"'{key}' must be a non-empty string");
            }

            return s;
        }

        public string String(string key, string fallback) => Has(key) ? String(key) : fallback;

        public bool Bool(string key, bool fallback)
        {
            object v = Raw(key);
            if (v == null)
            {
                return fallback;
            }

            return v is bool b ? b : throw Error($"'{key}' must be true or false");
        }

        public int Integer(string key, int fallback, int min, int max)
        {
            object v = Raw(key);
            if (v == null)
            {
                return fallback;
            }

            if (!(v is double d) || d != Math.Floor(d) || d < min || d > max)
            {
                throw Error(string.Format(CultureInfo.InvariantCulture, "'{0}' must be a whole number from {1} to {2}", key, min, max));
            }

            return (int)d;
        }

        /// <summary>A list of strings (a single string counts as a list of one), or empty when absent.</summary>
        public List<string> Strings(string key)
        {
            object v = Raw(key);
            switch (v)
            {
                case null:
                    return new List<string>();
                case string single when single.Length > 0:
                    return new List<string> { single };
                case IReadOnlyList<object> list:
                {
                    var result = new List<string>();
                    for (int i = 0; i < list.Count; i++)
                    {
                        if (!(list[i] is string s) || s.Length == 0)
                        {
                            throw Error($"{key}[{i + 1}] must be a non-empty string");
                        }

                        result.Add(s);
                    }

                    return result;
                }
                case IReadOnlyDictionary<string, object> empty when empty.Count == 0:
                    return new List<string>();
                default:
                    throw Error($"'{key}' must be a list of strings");
            }
        }

        /// <summary>A list of tables, in order, or empty when absent.</summary>
        public List<DataTable> List(string key)
        {
            object v = Raw(key);
            switch (v)
            {
                case null:
                    return new List<DataTable>();
                case IReadOnlyDictionary<string, object> empty when empty.Count == 0:
                    return new List<DataTable>();
                case IReadOnlyList<object> list:
                {
                    var result = new List<DataTable>();
                    for (int i = 0; i < list.Count; i++)
                    {
                        if (!(list[i] is IReadOnlyDictionary<string, object> t))
                        {
                            throw Error($"{key}[{i + 1}] must be a table");
                        }

                        result.Add(new DataTable(t, $"{Where}: {key}[{i + 1}]"));
                    }

                    return result;
                }
                default:
                    throw Error($"'{key}' must be a list of tables");
            }
        }

        /// <summary>A snake_case word naming an enum member.</summary>
        public T Enum<T>(string key, T fallback) where T : struct
        {
            if (!Has(key))
            {
                return fallback;
            }

            string word = String(key);
            if (word.Any(char.IsDigit) || !System.Enum.TryParse(word.Replace("_", string.Empty), true, out T value))
            {
                string names = string.Join(", ", System.Enum.GetNames(typeof(T)).Select(SnakeCase));
                throw Error($"'{key}' must be one of {names}, not \"{word}\"");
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
    }

    /// <summary>
    /// Reads and checks a governance script's table (format in
    /// docs/GOVERNANCE.md). Every reference (levels, bodies, offices,
    /// permissions) is checked here, so a wrong script fails when the game
    /// loads it, with a message for its author, never in play.
    /// </summary>
    public static class GovernanceReader
    {
        static readonly HashSet<string> s_TopKeys = new HashSet<string>(StringComparer.Ordinal)
        {
            "id", "name", "description", "country", "levels", "bodies", "offices", "permissions",
            "player_level", "head_office", "opposition_office", "state_office",
        };

        static readonly HashSet<string> s_OfficeKeys = new HashSet<string>(StringComparer.Ordinal)
        {
            "id", "name", "icon", "level", "body", "filled_by", "elected_by", "appointed_by", "holder_of", "chosen_from",
            "reports_to", "dismissed_by", "appointment_vote", "dismissal_vote", "head", "playable", "max_holders",
            "permissions", "delegable", "territorial",
        };

        /// <summary>Reads a definition. <paramref name="packageId"/> prefixes the id (<c>core.rules/generic</c>).</summary>
        public static GovernanceDefinition Read(DataTable root, string packageId = null)
        {
            RejectUnknown(root, s_TopKeys);
            string id = root.String("id");
            var d = new GovernanceDefinition
            {
                Id = string.IsNullOrEmpty(packageId) ? id : packageId + "/" + id,
                Name = root.String("name", id),
                Description = root.String("description", string.Empty),
                Country = root.String("country", string.Empty),
            };

            d.KnownPermissions = ReadPermissions(root);
            d.Levels = ReadLevels(root);
            d.Bodies = ReadBodies(root, d);
            d.Offices = ReadOffices(root, d);

            d.PlayerLevel = root.String("player_level", d.Levels.FirstOrDefault(l => l.Kind == LevelKind.Municipality)?.Id);
            if (d.PlayerLevel == null || d.Level(d.PlayerLevel) == null)
            {
                throw root.Error("'player_level' must name a level (or one level must be a municipality)");
            }

            d.HeadOffice = root.String("head_office", d.Offices.FirstOrDefault(o => o.Head && o.Level == d.PlayerLevel)?.Id);
            OfficeDefinition head = d.HeadOffice == null ? null : d.Office(d.HeadOffice);
            if (head == null)
            {
                throw root.Error("the player's level needs a head office: set 'head = true' on one office of that level, or 'head_office'");
            }

            if (head.Level != d.PlayerLevel || head.Filling != OfficeFilling.Election || head.Playable != Playability.Yes)
            {
                throw root.Error($"head office '{head.Id}' must be on the player's level, filled by election and playable");
            }

            d.OppositionOffice = root.String("opposition_office", null);
            if (d.OppositionOffice != null)
            {
                OfficeDefinition o = d.Office(d.OppositionOffice) ?? throw root.Error($"'opposition_office' names no office: '{d.OppositionOffice}'");
                if (o.Filling != OfficeFilling.Election || o.Playable != Playability.Yes)
                {
                    throw root.Error($"opposition office '{o.Id}' must be filled by election and playable");
                }
            }

            d.StateOffice = root.String("state_office",
                d.Offices.FirstOrDefault(o => o.Head && d.Level(o.Level).Kind == LevelKind.State)?.Id);
            if (d.StateOffice != null && d.Office(d.StateOffice) == null)
            {
                throw root.Error($"'state_office' names no office: '{d.StateOffice}'");
            }

            CheckChains(d, root);
            return d;
        }

        static IReadOnlyList<string> ReadPermissions(DataTable root)
        {
            var known = new SortedSet<string>(Permissions.Builtin, StringComparer.Ordinal);
            foreach (DataTable p in root.List("permissions"))
            {
                string id = p.String("id");
                if (!Permissions.IsWellFormed(id) || id.Contains("*"))
                {
                    throw p.Error($"permission '{id}' must be dotted snake_case words (\"harbour.build\")");
                }

                if (!known.Add(id))
                {
                    throw p.Error($"permission '{id}' already exists");
                }
            }

            return known.ToList();
        }

        static List<GovernmentTier> ReadLevels(DataTable root)
        {
            var levels = new List<GovernmentTier>();
            foreach (DataTable t in root.List("levels"))
            {
                levels.Add(new GovernmentTier
                {
                    Id = t.String("id"),
                    Name = t.String("name", t.String("id")),
                    Kind = t.Enum("kind", LevelKind.Municipality),
                    Parent = t.String("parent", null),
                });
            }

            if (levels.Count == 0)
            {
                throw root.Error("'levels' must list at least one level");
            }

            RejectDuplicates(levels.Select(l => l.Id), "level", root);
            foreach (GovernmentTier l in levels.Where(l => l.Parent != null))
            {
                if (levels.All(o => o.Id != l.Parent))
                {
                    throw root.Error($"level '{l.Id}': parent '{l.Parent}' is not a level");
                }
            }

            // Every chain of parents must end at the top.
            foreach (GovernmentTier l in levels)
            {
                var seen = new HashSet<string>();
                for (GovernmentTier at = l; at != null; at = levels.FirstOrDefault(o => o.Id == at.Parent))
                {
                    if (!seen.Add(at.Id))
                    {
                        throw root.Error($"level '{l.Id}': its parents go round in a circle");
                    }
                }
            }

            return levels;
        }

        static List<GovernmentBody> ReadBodies(DataTable root, GovernanceDefinition d)
        {
            var bodies = new List<GovernmentBody>();
            foreach (DataTable b in root.List("bodies"))
            {
                var body = new GovernmentBody
                {
                    Id = b.String("id"),
                    Name = b.String("name", b.String("id")),
                    Level = b.String("level"),
                    Elections = b.String("elections", null),
                };
                if (d.Level(body.Level) == null)
                {
                    throw b.Error($"'level' names no level: '{body.Level}'");
                }

                bodies.Add(body);
            }

            RejectDuplicates(bodies.Select(b => b.Id), "body", root);
            return bodies;
        }

        static List<OfficeDefinition> ReadOffices(DataTable root, GovernanceDefinition d)
        {
            var offices = new List<OfficeDefinition>();
            foreach (DataTable t in root.List("offices"))
            {
                RejectUnknown(t, s_OfficeKeys);
                var o = new OfficeDefinition
                {
                    Id = t.String("id"),
                    Name = t.String("name", t.String("id")),
                    Icon = t.String("icon", "user"),
                    Level = t.String("level"),
                    Body = t.String("body", null),
                    ElectedBy = t.String("elected_by", null),
                    AppointedBy = t.String("appointed_by", null),
                    HolderOf = t.String("holder_of", null),
                    ChosenFrom = t.String("chosen_from", null),
                    AppointmentVote = t.Bool("appointment_vote", false),
                    DismissalVote = t.Bool("dismissal_vote", false),
                    Head = t.Bool("head", false),
                    MaxHolders = t.Integer("max_holders", 1, 1, 1000),
                    Grants = t.Strings("permissions"),
                    Delegable = t.Strings("delegable"),
                };

                if (d.Level(o.Level) == null)
                {
                    throw t.Error($"'level' names no level: '{o.Level}'");
                }

                o.Territorial = t.Bool("territorial", d.Level(o.Level).Kind == LevelKind.SubMunicipal);

                o.Filling = t.Has("filled_by") ? t.Enum("filled_by", OfficeFilling.Election)
                    : o.AppointedBy != null ? OfficeFilling.Appointment
                    : o.HolderOf != null ? OfficeFilling.ExOfficio
                    : OfficeFilling.Election;

                object playable = t.Raw("playable");
                o.Playable = playable switch
                {
                    null => Playability.No,
                    bool b => b ? Playability.Yes : Playability.No,
                    "god_mode" => Playability.GodMode,
                    _ => throw t.Error("'playable' must be true, false or \"god_mode\""),
                };

                o.ReportsTo = t.String("reports_to", o.AppointedBy);
                o.DismissedBy = t.Has("dismissed_by") ? t.Strings("dismissed_by")
                    : o.Filling == OfficeFilling.Appointment ? new List<string> { o.AppointedBy } : new List<string>();

                foreach (string g in o.Grants.Concat(o.Delegable))
                {
                    if (!Permissions.IsWellFormed(g))
                    {
                        throw t.Error($"permission '{g}' is not well formed (\"roads.build\", \"finance.*\" or \"*\")");
                    }

                    if (!d.KnownPermissions.Any(p => Permissions.Covers(g, p)))
                    {
                        throw t.Error($"permission '{g}' matches nothing the game or this script knows");
                    }
                }

                offices.Add(o);
            }

            if (offices.Count == 0)
            {
                throw root.Error("'offices' must list at least one office");
            }

            RejectDuplicates(offices.Select(o => o.Id), "office", root);
            for (int i = 0; i < offices.Count; i++)
            {
                OfficeDefinition o = offices[i];
                string where = $"{root.Where}: offices[{i + 1}] ('{o.Id}')";
                void Office(string what, string id)
                {
                    if (id != null && offices.All(x => x.Id != id))
                    {
                        throw new GovernanceException($"{where}: '{what}' names no office: '{id}'");
                    }
                }

                void Body(string what, string id)
                {
                    if (id != null && d.Body(id) == null)
                    {
                        throw new GovernanceException($"{where}: '{what}' names no body: '{id}'");
                    }
                }

                Body("body", o.Body);
                Body("elected_by", o.ElectedBy);
                Body("chosen_from", o.ChosenFrom);
                Office("appointed_by", o.AppointedBy);
                Office("holder_of", o.HolderOf);
                Office("reports_to", o.ReportsTo);
                foreach (string by in o.DismissedBy)
                {
                    Office("dismissed_by", by);
                }

                switch (o.Filling)
                {
                    case OfficeFilling.Appointment when o.AppointedBy == null:
                        throw new GovernanceException($"{where}: an appointed office needs 'appointed_by'");
                    case OfficeFilling.ExOfficio when o.HolderOf == null:
                        throw new GovernanceException($"{where}: an ex officio office needs 'holder_of'");
                    case OfficeFilling.ExOfficio when o.Delegated:
                        throw new GovernanceException($"{where}: an ex officio office cannot take 'delegable' permissions");
                }

                if (o.Filling != OfficeFilling.Appointment && o.Delegated)
                {
                    throw new GovernanceException($"{where}: only an appointed office can take 'delegable' permissions");
                }

                if (o.Head && o.MaxHolders != 1)
                {
                    throw new GovernanceException($"{where}: a head office has one holder");
                }
            }

            return offices;
        }

        static void CheckChains(GovernanceDefinition d, DataTable root)
        {
            foreach (OfficeDefinition o in d.Offices)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                for (OfficeDefinition at = o; at != null; at = at.ReportsTo == null ? null : d.Office(at.ReportsTo))
                {
                    if (!seen.Add(at.Id))
                    {
                        throw root.Error($"office '{o.Id}': 'reports_to' goes round in a circle");
                    }
                }

                seen.Clear();
                for (OfficeDefinition at = o; at != null && at.Filling != OfficeFilling.Election; at = d.Office(at.AppointedBy ?? at.HolderOf))
                {
                    if (!seen.Add(at.Id))
                    {
                        throw root.Error($"office '{o.Id}': appointments go round in a circle, so nobody can ever fill it");
                    }
                }
            }
        }

        static void RejectDuplicates(IEnumerable<string> ids, string what, DataTable at)
        {
            string dup = ids.GroupBy(i => i).FirstOrDefault(g => g.Count() > 1)?.Key;
            if (dup != null)
            {
                throw at.Error($"{what} '{dup}' is defined twice");
            }
        }

        static void RejectUnknown(DataTable t, HashSet<string> known)
        {
            foreach (string k in t.Keys)
            {
                if (!known.Contains(k))
                {
                    throw t.Error($"unknown key '{k}' (expected one of {string.Join(", ", known.OrderBy(x => x, StringComparer.Ordinal))})");
                }
            }
        }
    }
}
