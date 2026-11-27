using System;
using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Modding;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// One package in a listing (the Content page; later the repository
    /// browser, #362): its thumbnail or a placeholder for its main category,
    /// name, versions, kind badges, a compatibility badge against this game
    /// version with the reasons on hover and, when it is not compatible,
    /// underneath (#404). Pages add their own controls to
    /// <see cref="Actions"/>, extra badges to <see cref="Badges"/> and extra
    /// lines to <see cref="Details"/> (troubleshooting, #406; git source, #405).
    /// </summary>
    public sealed class PackageListItem : VisualElement
    {
        /// <summary>Decoded thumbnails by package location and version, kept while the game runs.</summary>
        static readonly Dictionary<string, Texture2D> s_Thumbnails = new Dictionary<string, Texture2D>(StringComparer.Ordinal);

        /// <summary>The newest installed version, whose name, description and picture are shown.</summary>
        public ModPackage Newest { get; }

        public ModCompatibilityReport Compatibility { get; }

        /// <summary>The title row: name, versions and badges.</summary>
        public VisualElement Badges { get; }

        /// <summary>The column under the title: id, author, description, reasons.</summary>
        public VisualElement Details { get; }

        /// <summary>The right-hand side, for switches and buttons.</summary>
        public VisualElement Actions { get; }

        /// <param name="versions">Every installed version of one package.</param>
        /// <param name="categories">Its categories, the main one first (<see cref="ModCategories.Of"/>); the main one picks the placeholder.</param>
        /// <param name="compatibility">Its badge (<see cref="ModCompatibility.Best"/>); null shows none.</param>
        public PackageListItem(IReadOnlyCollection<ModPackage> versions, IReadOnlyList<ModCategory> categories, ModCompatibilityReport compatibility)
        {
            AddToClassList("os-list-item");
            Newest = versions.OrderByDescending(p => p.Version).First();
            Compatibility = compatibility;
            ModManifest m = Newest.Manifest;

            Add(Thumbnail(Newest, categories != null && categories.Count > 0 ? categories[0] : ModCategory.Other));

            Details = Ui.Box("os-col", "os-grow");
            Badges = Ui.Box("os-row");
            Badges.Add(Ui.Raw(string.IsNullOrEmpty(m.Name) ? m.Id : m.Name, "os-list-item-title"));
            Badges.Add(Ui.Raw(string.Join(", ", versions.OrderBy(p => p.Version).Select(p => p.Version.ToString())), "os-badge"));
            if (compatibility != null) Badges.Add(CompatibilityBadge(compatibility, versions.Count > 1));
            if (m.IsCore) Badges.Add(Ui.Text("game", "os-badge", "os-badge--core"));
            if ((m.Kind & ModKind.Lua) != 0) Badges.Add(Ui.Raw("Lua", "os-badge")); // i18n-ignore: a name
            if ((m.Kind & ModKind.CSharp) != 0) Badges.Add(Ui.Text("C#, not sandboxed", "os-badge", "os-badge--warn"));
            Details.Add(Badges);
            Details.Add(Ui.Raw(m.Id + (string.IsNullOrEmpty(m.Author) ? string.Empty : " · " + m.Author), "os-tiny", "os-faint"));
            if (!string.IsNullOrEmpty(m.Description)) Details.Add(Ui.Raw(m.Description, "os-note"));
            if (compatibility != null && compatibility.State != ModCompatibilityState.Compatible)
            {
                foreach (string reason in compatibility.Reasons)
                {
                    Details.Add(Ui.Raw(reason, "os-tiny", "os-package-reason"));
                }
            }

            Add(Details);
            Actions = Ui.Box("os-row");
            Add(Actions);
        }

        /// <summary>The compatibility badge alone, with the reasons as its tooltip; for listings that lay items out differently.</summary>
        public static Label CompatibilityBadge(ModCompatibilityReport report, bool nameVersion = false)
        {
            Label badge = Ui.Text(ModCompatibility.EnglishName(report.State), "os-badge", BadgeClass(report.State));
            var lines = new List<string>();
            if (nameVersion) lines.Add(Translations.T("Version {0}:", report.Package.Version));
            lines.AddRange(report.Reasons.Count > 0 ? report.Reasons
                : new List<string> { Translations.T("Made for this game version ({0}), with everything it needs installed.", GameVersion.Current) });
            badge.tooltip = string.Join("\n", lines);
            return badge;
        }

        static string BadgeClass(ModCompatibilityState state)
        {
            switch (state)
            {
                case ModCompatibilityState.Compatible: return "os-badge--compatible";
                case ModCompatibilityState.Untested: return "os-badge--untested";
                case ModCompatibilityState.MissingDependencies: return "os-badge--missing";
                default: return "os-badge--incompatible";
            }
        }

        /// <summary>The package's picture, or its category's icon on a plain tile.</summary>
        public static VisualElement Thumbnail(ModPackage package, ModCategory category)
        {
            var tile = Ui.Box("os-package-thumb");
            Texture2D picture = LoadThumbnail(package);
            if (picture != null)
            {
                tile.style.backgroundImage = new StyleBackground(picture);
            }
            else
            {
                tile.Add(CategoryIcon(category));
            }

            return tile;
        }

        /// <summary>The placeholder icon of each category.</summary>
        public static Icon CategoryIcon(ModCategory category)
        {
            switch (category)
            {
                case ModCategory.Maps: return new Icon("map");
                case ModCategory.Buildings: return new Icon(IconKind.Building);
                case ModCategory.Vehicles: return new Icon("car");
                case ModCategory.Transport: return new Icon(IconKind.Transport);
                case ModCategory.Props: return new Icon("lamp");
                case ModCategory.Sounds: return new Icon(IconKind.Music);
                case ModCategory.Rules: return new Icon(IconKind.Gavel);
                case ModCategory.Scenarios: return new Icon("flag");
                case ModCategory.Plugins: return new Icon(IconKind.Console);
                default: return new Icon(IconKind.Package);
            }
        }

        /// <summary>Drops the decoded thumbnails, so a refreshed listing reads them again.</summary>
        public static void ForgetThumbnails()
        {
            foreach (Texture2D t in s_Thumbnails.Values)
            {
                if (t != null) UnityEngine.Object.Destroy(t);
            }

            s_Thumbnails.Clear();
        }

        static Texture2D LoadThumbnail(ModPackage package)
        {
            if (package == null || string.IsNullOrEmpty(package.Manifest.Thumbnail))
            {
                return null;
            }

            string key = $"{package.Location}|{package.Version}|{package.Manifest.Thumbnail}";
            if (s_Thumbnails.TryGetValue(key, out Texture2D cached))
            {
                return cached;
            }

            Texture2D texture = null;
            byte[] bytes = ModThumbnail.Read(package);
            if (bytes != null)
            {
                texture = new Texture2D(2, 2, TextureFormat.RGBA32, false) { name = key, wrapMode = TextureWrapMode.Clamp };
                if (!texture.LoadImage(bytes, true))
                {
                    UnityEngine.Object.Destroy(texture);
                    texture = null;
                }
            }

            s_Thumbnails[key] = texture;
            return texture;
        }
    }
}
