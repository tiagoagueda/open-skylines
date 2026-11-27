using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Setup;

namespace OpenSkylines.Core.Achievements
{
    /// <summary>
    /// One achievement, read from a package. A package lists its achievement
    /// files in its manifest (<c>achievements = ["achievements/city.toml"]</c>);
    /// each file holds one [table] per achievement, the table name being its
    /// id within the package:
    /// <code>
    /// [first-thousand]
    /// name = "A thousand neighbours"
    /// description = "Reach a population of 1 000."
    /// icon = "users"
    /// condition = "population &gt;= 1000"
    /// </code>
    /// See docs/ACHIEVEMENTS.md. Keys this version does not know are kept in
    /// <see cref="Raw"/> and otherwise ignored, so later versions can add some.
    /// </summary>
    public sealed class Achievement
    {
        public const string DefaultIcon = "trophy";

        static readonly Regex s_LocalId = new Regex("^[a-z0-9][a-z0-9_-]*$", RegexOptions.CultureInvariant);

        /// <summary>Package that defines it.</summary>
        public string PackageId { get; private set; }

        /// <summary>Id within the package (the table name).</summary>
        public string Id { get; private set; }

        /// <summary>"package/id": what the player profile records.</summary>
        public string FullId => PackageId + "/" + Id;

        /// <summary>English name; translated through the package's own language files.</summary>
        public string Name { get; private set; }

        public string Description { get; private set; } = string.Empty;

        /// <summary>A Lucide icon name, such as "trophy" or "users"; the UI falls back to a trophy.</summary>
        public string Icon { get; private set; } = DefaultIcon;

        public AchievementCondition Condition { get; private set; }

        /// <summary>
        /// Cheats this achievement still counts with. None for now: any cheat
        /// turns it off. Which achievements allow what is issue #99.
        /// </summary>
        public Cheats AllowedCheats { get; internal set; } = Cheats.None;

        /// <summary>
        /// Kinds of community packages this achievement still counts with
        /// (<see cref="ModResolution.ModdedKinds"/>). None for now: any loaded
        /// community package turns it off. Which achievements allow what is issue #99.
        /// </summary>
        public ModKind AllowedModKinds { get; internal set; } = ModKind.None;

        /// <summary>Every key of its table, including ones this version does not know.</summary>
        public IReadOnlyDictionary<string, object> Raw { get; private set; }

        Achievement()
        {
        }

        public override string ToString() => FullId;

        /// <summary>
        /// Reads the achievements of one file. Throws <see cref="ModException"/>
        /// naming the file and achievement when something is wrong.
        /// </summary>
        public static List<Achievement> ParseFile(string packageId, string path, string tomlText)
        {
            Dictionary<string, object> toml;
            try
            {
                toml = TomlLite.Parse(tomlText);
            }
            catch (TomlLite.ParseException e)
            {
                throw new ModException($"{packageId}: {path}: {e.Message}");
            }

            var result = new List<Achievement>();
            foreach (KeyValuePair<string, object> entry in toml)
            {
                if (!(entry.Value is Dictionary<string, object> table))
                {
                    throw new ModException($"{packageId}: {path}: \"{entry.Key}\" is outside a table; put each achievement in its own [table]");
                }

                result.Add(Parse(packageId, path, entry.Key, table));
            }

            return result;
        }

        static Achievement Parse(string packageId, string path, string id, Dictionary<string, object> table)
        {
            string where = $"{packageId}: {path}: [{id}]";
            if (!s_LocalId.IsMatch(id) || id.Length > 64)
            {
                throw new ModException($"{where}: the id must be lower-case letters, digits, '-' and '_', such as \"first-thousand\"");
            }

            var a = new Achievement { PackageId = packageId, Id = id, Raw = table };
            a.Name = ReadString(table, "name", where) ?? throw new ModException($"{where}: needs a \"name\"");
            a.Description = ReadString(table, "description", where) ?? string.Empty;
            a.Icon = ReadString(table, "icon", where) ?? DefaultIcon;
            string condition = ReadString(table, "condition", where) ?? throw new ModException($"{where}: needs a \"condition\", such as \"population >= 1000\"");
            try
            {
                a.Condition = AchievementCondition.Parse(condition);
            }
            catch (FormatException e)
            {
                throw new ModException($"{where}: condition: {e.Message}");
            }

            return a;
        }

        static string ReadString(Dictionary<string, object> table, string key, string where)
        {
            if (!table.TryGetValue(key, out object value))
            {
                return null;
            }

            return value as string ?? throw new ModException($"{where}: \"{key}\" must be a string");
        }

        /// <summary>
        /// True when this achievement can be earned in a game with these
        /// cheats and these kinds of community packages loaded.
        /// </summary>
        public bool CountsWith(Cheats cheats, ModKind moddedKinds) =>
            (cheats & ~AllowedCheats) == Cheats.None && (moddedKinds & ~AllowedModKinds) == ModKind.None;
    }

    /// <summary>
    /// The achievements of a set of packages, in load order. A broken file is
    /// reported and left out; the rest still load. Two achievements with the
    /// same full id keep the first.
    /// </summary>
    public sealed class AchievementCatalog
    {
        public static readonly AchievementCatalog Empty = new AchievementCatalog(new List<Achievement>());

        readonly List<Achievement> m_All;
        readonly Dictionary<string, Achievement> m_ById;

        AchievementCatalog(List<Achievement> all)
        {
            m_All = all;
            m_ById = all.ToDictionary(a => a.FullId, StringComparer.Ordinal);
        }

        public IReadOnlyList<Achievement> All => m_All;

        public int Count => m_All.Count;

        public Achievement Find(string fullId) => fullId != null && m_ById.TryGetValue(fullId, out Achievement a) ? a : null;

        /// <summary>The achievements of the game in play, or <see cref="Empty"/> before a game starts.</summary>
        public static AchievementCatalog Current { get; set; } = Empty;

        public static AchievementCatalog Build(IEnumerable<ModPackage> packages, List<string> errors)
        {
            var all = new List<Achievement>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (ModPackage package in packages)
            {
                foreach (string path in package.Manifest.Achievements)
                {
                    try
                    {
                        if (!package.Exists(path))
                        {
                            throw new ModException($"{package.Id}: {path} is listed under achievements but is not in the package");
                        }

                        foreach (Achievement a in Achievement.ParseFile(package.Id, path, package.ReadText(path)))
                        {
                            if (seen.Add(a.FullId))
                            {
                                all.Add(a);
                            }
                            else
                            {
                                errors?.Add($"{package.Id}: {path}: achievement '{a.Id}' is defined twice");
                            }
                        }
                    }
                    catch (ModException e)
                    {
                        errors?.Add(e.Message);
                    }
                }
            }

            return new AchievementCatalog(all);
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Current = Empty;
    }
}
