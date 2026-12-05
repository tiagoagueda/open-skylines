using System;
using System.Collections.Generic;
using System.Linq;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Modding;

namespace OpenSquare.Scripting
{
    /// <summary>
    /// Translations that come with packages (#821): a package may carry
    /// <c>languages/&lt;code&gt;.po</c> files, which translate its own text
    /// (names, descriptions, scenario objectives, tutorial steps). They count
    /// wherever the package's text shows: from the moment it is installed
    /// (Content page, new-game screen, pre-flight) and in a game it is part
    /// of. They come after the game's own files and before the player's
    /// community files. The rules (own text first, no overriding another's
    /// translation unless flagged, bounds) are <see cref="Translations.Build"/>'s;
    /// the reading and checks are <see cref="PackageTranslations"/>'s.
    /// </summary>
    public static class PackageLanguages
    {
        public const string Folder = PackageTranslations.Folder;

        static List<TranslationSource> s_Game = new List<TranslationSource>();
        static List<TranslationSource> s_Installed = new List<TranslationSource>();
        static HashSet<string> s_GameIds = new HashSet<string>(StringComparer.Ordinal);
        static Dictionary<string, TranslationSource> s_Read = new Dictionary<string, TranslationSource>(StringComparer.Ordinal);
        static string s_InstalledKey = string.Empty;
        static readonly object s_Lock = new object();
        static int s_MainThread = System.Threading.Thread.CurrentThread.ManagedThreadId;
        static bool s_Pending;

        /// <summary>
        /// Every package's language files, in order: the game's packages in
        /// load order (they may override, <see cref="TranslationSource.MayOverride"/>),
        /// then the other installed packages (they only fill gaps).
        /// </summary>
        public static IReadOnlyList<TranslationSource> Sources
        {
            get
            {
                lock (s_Lock)
                {
                    var all = new List<TranslationSource>(s_Game);
                    all.AddRange(s_Installed.Where(s => !s_GameIds.Contains(s.Package)));
                    return all;
                }
            }
        }

        /// <summary>Raised when the set changes, so the language can be loaded again. Main thread only.</summary>
        public static event Action Changed;

        /// <summary>A package's language files as a source; null when it has none.</summary>
        public static TranslationSource For(ModPackage package, bool mayOverride = true)
        {
            var warnings = new List<string>();
            TranslationSource source = PackageTranslations.Source(package, mayOverride, warnings);
            foreach (string w in warnings) UnityEngine.Debug.LogWarning("OpenSquare: " + w);
            return source;
        }

        /// <summary>Uses the language files of <paramref name="loadOrder"/> (the packages of the game being started).</summary>
        public static void Use(IEnumerable<ModPackage> loadOrder)
        {
            List<ModPackage> packages = loadOrder.ToList();
            List<TranslationSource> sources = packages.Select(p => For(p, mayOverride: true)).Where(s => s != null).ToList();
            lock (s_Lock)
            {
                s_Game = sources;
                s_GameIds = new HashSet<string>(packages.Select(p => p.Id), StringComparer.Ordinal);
            }

            Changed?.Invoke();
        }

        /// <summary>
        /// Takes in the installed packages (every listing of them calls this,
        /// <see cref="GameContent.FindInstalled"/>), so their text is
        /// translated before they are part of a game. The newest version of
        /// each counts. Files are read once per package version and place.
        /// Raises <see cref="Changed"/> on the main thread only, when the set
        /// of files changed (a listing made on a worker thread waits for the next).
        /// </summary>
        public static void SeeInstalled(IEnumerable<ModPackage> installed)
        {
            List<ModPackage> newest = installed
                .GroupBy(p => p.Id)
                .Select(g => g.OrderByDescending(p => p.Version).First())
                .OrderBy(p => p.Manifest.IsCore ? 0 : 1)
                .ThenBy(p => p.Id, StringComparer.Ordinal)
                .ToList();
            string key = string.Join("\n", newest.Select(KeyOf));
            lock (s_Lock)
            {
                if (key != s_InstalledKey)
                {
                    var read = new Dictionary<string, TranslationSource>(StringComparer.Ordinal);
                    var sources = new List<TranslationSource>();
                    foreach (ModPackage p in newest)
                    {
                        string k = KeyOf(p);
                        if (!s_Read.TryGetValue(k, out TranslationSource source))
                        {
                            source = For(p, mayOverride: false);
                        }

                        read[k] = source;
                        if (source != null) sources.Add(source);
                    }

                    bool same = sources.Count == s_Installed.Count && sources.Zip(s_Installed, ReferenceEquals).All(x => x);
                    s_Read = read;
                    s_Installed = sources;
                    s_InstalledKey = key;
                    if (!same) s_Pending = true;
                }

                if (!s_Pending || System.Threading.Thread.CurrentThread.ManagedThreadId != s_MainThread) return;
                s_Pending = false;
            }

            Changed?.Invoke();
        }

        static string KeyOf(ModPackage p) => p.Id + " " + p.Version + " " + p.Location;

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            lock (s_Lock)
            {
                s_Game = new List<TranslationSource>();
                s_Installed = new List<TranslationSource>();
                s_GameIds = new HashSet<string>(StringComparer.Ordinal);
                s_Read = new Dictionary<string, TranslationSource>(StringComparer.Ordinal);
                s_InstalledKey = string.Empty;
                s_Pending = false;
            }

            s_MainThread = System.Threading.Thread.CurrentThread.ManagedThreadId;
            Changed = null;
        }
    }
}
