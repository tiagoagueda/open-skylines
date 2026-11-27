using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using OpenSkylines.Core.Achievements;
using OpenSkylines.Core.Modding;

namespace OpenSkylines.Core.Tutorials
{
    /// <summary>
    /// One step of a tutorial: what to tell the player, which control to
    /// light up, and when the step is done. A step with neither
    /// <see cref="Tool"/> nor <see cref="Condition"/> waits for the player to
    /// press Next.
    /// </summary>
    public sealed class TutorialStep
    {
        /// <summary>Id within the tutorial (the table name).</summary>
        public string Id { get; internal set; }

        /// <summary>Short heading, English; may be empty.</summary>
        public string Title { get; internal set; } = string.Empty;

        /// <summary>What to do, English; translated when shown.</summary>
        public string Text { get; internal set; }

        /// <summary>
        /// HUD elements to light up: toolbar tool ids (<c>road.straight</c>;
        /// the folded menu holding it lights up too), panel ids
        /// (<c>politics</c>) or <c>overlays</c>. Empty for none.
        /// </summary>
        public IReadOnlyList<string> Highlight { get; internal set; } = Array.Empty<string>();

        /// <summary>A toolbar tool id: the step is done once that tool has been turned on. Null when not needed.</summary>
        public string Tool { get; internal set; }

        /// <summary>
        /// Comparisons of statistics, in the achievements' language
        /// (<see cref="AchievementCondition"/>): rule statistics and the ones
        /// tutorials add (<see cref="TutorialStats"/>). Null when not needed.
        /// </summary>
        public AchievementCondition Condition { get; internal set; }

        /// <summary>True when the player moves on by pressing Next.</summary>
        public bool Manual => Tool == null && Condition == null;

        public override string ToString() => Id;
    }

    /// <summary>
    /// A tutorial, read from a package. A package lists its tutorial files in
    /// its manifest (<c>tutorials = ["tutorials/first-town.toml"]</c>); each
    /// file is one tutorial, its id the file name without <c>.toml</c>. The
    /// keys at the top describe it, and each [table] after them is a step, in
    /// the order written:
    /// <code>
    /// name = "Your first town"
    /// description = "Roads, zones, power and water."
    /// order = 1
    ///
    /// [road]
    /// text = "Open the road tools and draw a road."
    /// highlight = "road.straight"
    /// condition = "roads_built &gt;= 1"
    /// </code>
    /// See docs/TUTORIALS.md. Keys this version does not know are ignored.
    /// </summary>
    public sealed class Tutorial
    {
        public const string DefaultIcon = "graduation-cap";

        static readonly Regex s_LocalId = new Regex("^[a-z0-9][a-z0-9_-]*$", RegexOptions.CultureInvariant);

        public string PackageId { get; private set; }

        /// <summary>Id within the package: the file name without .toml.</summary>
        public string Id { get; private set; }

        /// <summary>"package/id": what the player's progress records.</summary>
        public string FullId => PackageId + "/" + Id;

        /// <summary>English name; translated through the package's own language files.</summary>
        public string Name { get; private set; }

        public string Description { get; private set; } = string.Empty;

        /// <summary>A Lucide icon name; a graduation cap otherwise.</summary>
        public string Icon { get; private set; } = DefaultIcon;

        /// <summary>Where it sits in the list (lower first); 100 when not given.</summary>
        public long Order { get; private set; } = 100;

        public IReadOnlyList<TutorialStep> Steps { get; private set; }

        Tutorial()
        {
        }

        public override string ToString() => FullId;

        /// <summary>The tutorial's id for a file path: its name without folders or .toml.</summary>
        public static string IdOf(string path)
        {
            string name = (path ?? string.Empty).Replace('\\', '/');
            int slash = name.LastIndexOf('/');
            if (slash >= 0) name = name.Substring(slash + 1);
            return name.EndsWith(".toml", StringComparison.OrdinalIgnoreCase) ? name.Substring(0, name.Length - 5) : name;
        }

        /// <summary>Reads one tutorial file. Throws <see cref="ModException"/> naming the file and step when something is wrong.</summary>
        public static Tutorial ParseFile(string packageId, string path, string tomlText)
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

            string where = $"{packageId}: {path}";
            string id = IdOf(path);
            if (!s_LocalId.IsMatch(id) || id.Length > 64)
            {
                throw new ModException($"{where}: the file name must be lower-case letters, digits, '-' and '_', such as \"first-town.toml\"");
            }

            var t = new Tutorial { PackageId = packageId, Id = id };
            t.Name = ReadString(toml, "name", where) ?? throw new ModException($"{where}: needs a \"name\"");
            t.Description = ReadString(toml, "description", where) ?? string.Empty;
            t.Icon = ReadString(toml, "icon", where) ?? DefaultIcon;
            if (toml.TryGetValue("order", out object order))
            {
                t.Order = order is long l ? l : throw new ModException($"{where}: \"order\" must be a whole number");
            }

            var steps = new List<TutorialStep>();
            foreach (KeyValuePair<string, object> entry in toml)
            {
                if (entry.Value is Dictionary<string, object> table)
                {
                    steps.Add(ParseStep($"{where}: [{entry.Key}]", entry.Key, table));
                }
            }

            if (steps.Count == 0)
            {
                throw new ModException($"{where}: has no steps; write each step as a [table] after the tutorial's name");
            }

            t.Steps = steps;
            return t;
        }

        static TutorialStep ParseStep(string where, string id, Dictionary<string, object> table)
        {
            if (!s_LocalId.IsMatch(id) || id.Length > 64)
            {
                throw new ModException($"{where}: the step id must be lower-case letters, digits, '-' and '_', such as \"build-a-road\"");
            }

            var step = new TutorialStep { Id = id };
            step.Title = ReadString(table, "title", where) ?? string.Empty;
            step.Text = ReadString(table, "text", where) ?? throw new ModException($"{where}: needs a \"text\"");
            step.Tool = ReadString(table, "tool", where);
            if (table.TryGetValue("highlight", out object highlight))
            {
                if (highlight is string one)
                {
                    step.Highlight = new[] { one };
                }
                else if (highlight is List<object> many && many.All(x => x is string))
                {
                    step.Highlight = many.Cast<string>().ToList();
                }
                else
                {
                    throw new ModException($"{where}: \"highlight\" must be a string or a list of strings");
                }
            }

            string condition = ReadString(table, "condition", where);
            if (condition != null)
            {
                try
                {
                    step.Condition = AchievementCondition.Parse(condition);
                }
                catch (FormatException e)
                {
                    throw new ModException($"{where}: condition: {e.Message}");
                }
            }

            return step;
        }

        static string ReadString(Dictionary<string, object> table, string key, string where)
        {
            if (!table.TryGetValue(key, out object value))
            {
                return null;
            }

            return value as string ?? throw new ModException($"{where}: \"{key}\" must be a string");
        }
    }

    /// <summary>
    /// The tutorials of a set of packages, ordered by <see cref="Tutorial.Order"/>
    /// then load order. A broken file is reported and left out; the rest
    /// still load. Two tutorials with the same full id keep the first.
    /// </summary>
    public sealed class TutorialCatalog
    {
        public static readonly TutorialCatalog Empty = new TutorialCatalog(new List<Tutorial>());

        readonly List<Tutorial> m_All;

        TutorialCatalog(List<Tutorial> all)
        {
            m_All = all;
        }

        public IReadOnlyList<Tutorial> All => m_All;

        public int Count => m_All.Count;

        public Tutorial Find(string fullId) => m_All.FirstOrDefault(t => t.FullId == fullId);

        public static TutorialCatalog Build(IEnumerable<ModPackage> packages, List<string> errors)
        {
            var all = new List<Tutorial>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (ModPackage package in packages)
            {
                foreach (string path in package.Manifest.Tutorials)
                {
                    try
                    {
                        if (!package.Exists(path))
                        {
                            throw new ModException($"{package.Id}: {path} is listed under tutorials but is not in the package");
                        }

                        Tutorial t = Tutorial.ParseFile(package.Id, path, package.ReadText(path));
                        if (seen.Add(t.FullId))
                        {
                            all.Add(t);
                        }
                        else
                        {
                            errors?.Add($"{package.Id}: {path}: tutorial '{t.Id}' is defined twice");
                        }
                    }
                    catch (ModException e)
                    {
                        errors?.Add(e.Message);
                    }
                }
            }

            // Stable: equal orders keep load order.
            return new TutorialCatalog(all.Select((t, i) => (t, i)).OrderBy(x => x.t.Order).ThenBy(x => x.i).Select(x => x.t).ToList());
        }
    }
}
