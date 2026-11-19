using System;
using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Modding;

namespace OpenSkylines.Scripting
{
    /// <summary>
    /// Translations that come with packages: a package may carry
    /// <c>languages/&lt;code&gt;.po</c> files, which translate its own text
    /// (names, descriptions, scenario objectives) and may add to or correct
    /// the game's. They count from the moment the package is part of a game,
    /// in load order, after the game's own files and before the player's
    /// community files.
    /// </summary>
    public static class PackageLanguages
    {
        public const string Folder = "languages/";

        static List<TranslationSource> s_Sources = new List<TranslationSource>();

        /// <summary>The loaded packages' language files, in load order.</summary>
        public static IReadOnlyList<TranslationSource> Sources => s_Sources;

        /// <summary>Raised when the set changes, so the language can be loaded again.</summary>
        public static event Action Changed;

        /// <summary>A package's language files as a source; null when it has none.</summary>
        public static TranslationSource For(ModPackage package)
        {
            List<string> files = package.ListFiles()
                .Where(f => f.StartsWith(Folder, StringComparison.Ordinal) && f.EndsWith(".po", StringComparison.Ordinal) && f.IndexOf('/', Folder.Length) < 0)
                .ToList();
            if (files.Count == 0)
            {
                return null;
            }

            // Read now: the package may be closed once the game has started.
            var texts = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string file in files)
            {
                texts[LanguageCode.Normalise(file.Substring(Folder.Length, file.Length - Folder.Length - 3))] = package.ReadText(file);
            }

            return TranslationSource.From(package.Id, () => texts.Keys, language => texts.TryGetValue(language, out string text) ? text : null);
        }

        /// <summary>Uses the language files of <paramref name="loadOrder"/> (the packages of the game being started).</summary>
        public static void Use(IEnumerable<ModPackage> loadOrder)
        {
            s_Sources = loadOrder.Select(For).Where(s => s != null).ToList();
            Changed?.Invoke();
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Sources = new List<TranslationSource>();
            Changed = null;
        }
    }
}
