using System;
using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Modding
{
    /// <summary>Where a listed package came from, as the Content page's origin filter sees it (#408).</summary>
    public enum ModOrigin
    {
        /// <summary>The game's own packages (<c>core.*</c>).</summary>
        Core,
        /// <summary>Put in the content folder by hand.</summary>
        Folder,
        /// <summary>Installed from a package repository (#362).</summary>
        Repository,
        /// <summary>Installed from a git repository (#405).</summary>
        Git,
    }

    /// <summary>The origin filter's choices: everything, the game's own, or community content of any origin.</summary>
    public enum ModOriginFilter
    {
        All,
        Core,
        Custom,
    }

    /// <summary>
    /// The Content page's search and origin filter (#408): a package shows
    /// when every word of the search is found in its name, id, author or
    /// description (ignoring case), and when its origin passes the filter.
    /// Unity-free.
    /// </summary>
    public static class ModListFilter
    {
        /// <summary>Longest search kept; longer text is cut (a pasted wall of text must not slow the list down).</summary>
        public const int MaxQueryLength = 200;

        /// <summary>The search split into lower-case words; empty when there is nothing to search for.</summary>
        public static string[] Words(string query)
        {
            string q = (query ?? string.Empty).Trim();
            if (q.Length > MaxQueryLength) q = q.Substring(0, MaxQueryLength);
            return q.ToLowerInvariant().Split(new[] { ' ', '\t', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
        }

        /// <summary>True when every word is in the manifest's name, id, author or description.</summary>
        public static bool Matches(ModManifest manifest, string[] words)
        {
            if (words == null || words.Length == 0) return true;
            if (manifest == null) return false;
            string haystack = string.Join("\n", manifest.Name ?? string.Empty, manifest.Id ?? string.Empty,
                manifest.Author ?? string.Empty, manifest.Description ?? string.Empty).ToLowerInvariant();
            return words.All(w => haystack.IndexOf(w, StringComparison.Ordinal) >= 0);
        }

        public static bool Matches(ModManifest manifest, string query) => Matches(manifest, Words(query));

        /// <summary>True when a package of <paramref name="origin"/> passes <paramref name="filter"/>.</summary>
        public static bool Passes(ModOrigin origin, ModOriginFilter filter)
        {
            switch (filter)
            {
                case ModOriginFilter.Core: return origin == ModOrigin.Core;
                case ModOriginFilter.Custom: return origin != ModOrigin.Core;
                default: return true;
            }
        }

        /// <summary>
        /// A package's origin: core for the game's own; else git or
        /// repository when that installer knows its location (the lookups may
        /// be null), else the content folder.
        /// </summary>
        public static ModOrigin OriginOf(ModPackage package, Func<string, bool> fromGit = null, Func<string, bool> fromRepository = null)
        {
            if (package.Manifest.IsCore) return ModOrigin.Core;
            string location = package.Location ?? string.Empty;
            if (fromGit != null && fromGit(location)) return ModOrigin.Git;
            if (fromRepository != null && fromRepository(location)) return ModOrigin.Repository;
            return ModOrigin.Folder;
        }

        /// <summary>The items that pass both the search and the origin filter, in their order.</summary>
        public static List<T> Apply<T>(IEnumerable<T> items, Func<T, ModManifest> manifestOf, Func<T, ModOrigin> originOf, string query, ModOriginFilter filter)
        {
            string[] words = Words(query);
            return items.Where(i => Passes(originOf(i), filter) && Matches(manifestOf(i), words)).ToList();
        }

        /// <summary>Its English name, for <see cref="Translations.T(string)"/>.</summary>
        public static string EnglishName(ModOriginFilter filter)
        {
            switch (filter)
            {
                case ModOriginFilter.Core: return Translations.Mark("Core");
                case ModOriginFilter.Custom: return Translations.Mark("Custom");
                default: return Translations.Mark("All origins");
            }
        }
    }
}
