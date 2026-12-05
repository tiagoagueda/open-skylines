using System;
using System.Collections.Generic;
using System.Linq;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Modding;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSquare.UI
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

        /// <summary>The newest version's signature against the player's trusted keys (#361).</summary>
        public ModSignatureReport Signature { get; }

        /// <summary>The title row: name, versions and badges.</summary>
        public VisualElement Badges { get; }

        /// <summary>The column under the title: id, author, description, reasons.</summary>
        public VisualElement Details { get; }

        /// <summary>The right-hand side, for switches and buttons.</summary>
        public VisualElement Actions { get; }

        /// <param name="versions">Every installed version of one package.</param>
        /// <param name="categories">Its categories, the main one first (<see cref="ModCategories.Of"/>); the main one picks the placeholder.</param>
        /// <param name="compatibility">Its badge (<see cref="ModCompatibility.Best"/>); null shows none.</param>
        /// <param name="shownName">The name to show instead of the manifest's (a repository's translation), or null.</param>
        /// <param name="shownDescription">The description to show instead of the manifest's, or null.</param>
        public PackageListItem(IReadOnlyCollection<ModPackage> versions, IReadOnlyList<ModCategory> categories, ModCompatibilityReport compatibility,
            string shownName = null, string shownDescription = null)
        {
            AddToClassList("os-list-item");
            AddToClassList("os-package-item");
            RegisterCallback<GeometryChangedEvent>(e => EnableInClassList("os-package-item--narrow", e.newRect.width < 900));
            Newest = versions.OrderByDescending(p => p.Version).First();
            Compatibility = compatibility;
            ModManifest m = Newest.Manifest;

            Add(Thumbnail(Newest, categories != null && categories.Count > 0 ? categories[0] : ModCategory.Other));

            Details = Ui.Box("os-col", "os-grow");
            Badges = Ui.Box("os-row", "os-wrap-items");
            // The package's own translation, or the repository's (#821); English otherwise.
            Badges.Add(Ui.Raw(shownName ?? (string.IsNullOrEmpty(m.Name) ? m.Id : Translations.TP(m.Id, m.Name)), "os-list-item-title"));
            Badges.Add(Ui.Raw(string.Join(", ", versions.OrderBy(p => p.Version).Select(p => p.Version.ToString())), "os-badge"));
            if (compatibility != null) Badges.Add(CompatibilityBadge(compatibility, versions.Count > 1));
            Label evidence = compatibility == null ? null : EvidenceBadge(compatibility);
            if (evidence != null) Badges.Add(evidence);
            if (m.IsCore) Badges.Add(Ui.Text("game", "os-badge", "os-badge--core"));
            if ((m.Kind & ModKind.Lua) != 0) Badges.Add(Ui.Raw("Lua", "os-badge")); // i18n-ignore: a name
            Signature = ModSigning.Verify(Newest);
            if ((m.Kind & ModKind.CSharp) != 0) Badges.Add(CSharpBadge(Signature));
            if (!m.IsCore || Signature.Status != ModSignatureStatus.Unsigned) Badges.Add(SignatureBadge(Signature));
            Details.Add(Badges);
            Details.Add(Ui.Raw(m.Id + (string.IsNullOrEmpty(m.Author) ? string.Empty : " · " + m.Author), "os-tiny", "os-faint"));
            string description = shownDescription ?? (string.IsNullOrEmpty(m.Description) ? m.Description : Translations.TP(m.Id, m.Description));
            if (!string.IsNullOrEmpty(description)) Details.Add(Ui.Raw(description, "os-note"));
            if (compatibility != null && compatibility.State != ModCompatibilityState.Compatible)
            {
                foreach (string reason in compatibility.Reasons)
                {
                    Details.Add(Ui.Raw(reason, "os-tiny", "os-package-reason"));
                }
            }

            if (compatibility?.Evidence == ModCompatibilityEvidence.FailedCheck)
            {
                foreach (string failure in compatibility.Verification.Failures.Take(5))
                {
                    Details.Add(Ui.Raw(failure, "os-tiny", "os-package-reason"));
                }
            }

            Add(Details);
            Actions = Ui.Box("os-row", "os-wrap-items", "os-package-actions");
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

        /// <summary>
        /// Where the compatibility claim comes from (#409): Verified (checked
        /// on this game version, with the date and what was checked on
        /// hover), Failed check, or Declared (only the manifest says so).
        /// Null for a package that is not compatible anyway and was never checked.
        /// </summary>
        public static Label EvidenceBadge(ModCompatibilityReport report)
        {
            ModCompatibilityEvidence evidence = report.Evidence;
            ModVerificationResult check = report.Verification;
            switch (evidence)
            {
                case ModCompatibilityEvidence.Verified:
                {
                    Label badge = Ui.Text(ModVerification.EnglishName(evidence), "os-badge", "os-badge--compatible");
                    badge.tooltip = Translations.T("Checked on game version {0} on {1}.", check.Game, check.CheckedUtc.ToString("yyyy-MM-dd")) + "\n" + string.Join("\n", check.Log);
                    return badge;
                }
                case ModCompatibilityEvidence.FailedCheck:
                {
                    Label badge = Ui.Text(ModVerification.EnglishName(evidence), "os-badge", "os-badge--incompatible");
                    badge.tooltip = Translations.T("Checked on game version {0} on {1}; it failed:", check.Game, check.CheckedUtc.ToString("yyyy-MM-dd")) + "\n" + string.Join("\n", check.Failures);
                    return badge;
                }
                default:
                {
                    if (report.State != ModCompatibilityState.Compatible) return null;
                    Label badge = Ui.Text(ModVerification.EnglishName(evidence), "os-badge", "os-badge--untested");
                    badge.tooltip = Translations.T("Its manifest says it works with this game version, but it has not been checked here. \"Check\" loads its content to make sure.");
                    return badge;
                }
            }
        }

        /// <summary>
        /// The signature badge (#361): signed by a trusted key (with the name
        /// it was trusted as), signed by an unknown key, unsigned, or broken.
        /// The key's fingerprint and the signer's own name are its tooltip.
        /// </summary>
        public static Label SignatureBadge(ModSignatureReport report)
        {
            Label badge;
            switch (report.Status)
            {
                case ModSignatureStatus.Trusted:
                    badge = Ui.Raw(Translations.T("Signed: {0}", report.TrustedAs), "os-badge", "os-badge--compatible");
                    badge.tooltip = Translations.T("Signed by a key you trust, and unchanged since. Signer: {0}. Key {1}.", report.Signer, report.Key);
                    break;
                case ModSignatureStatus.UnknownKey:
                    badge = Ui.Text("Signed, unknown key", "os-badge", "os-badge--untested");
                    badge.tooltip = Translations.T("Unchanged since it was signed, but by a key you have not trusted. The signer calls itself {0}; anyone can use that name. Key {1}.", report.Signer, report.Key);
                    break;
                case ModSignatureStatus.Invalid:
                    badge = Ui.Text("Signature broken", "os-badge", "os-badge--incompatible");
                    badge.tooltip = Translations.T("Its files do not match its signature, so it may have been tampered with. It will not load.");
                    break;
                default:
                    badge = Ui.Text("Unsigned", "os-badge", "os-badge--untested");
                    badge.tooltip = Translations.T("Nobody vouches for this package: it has no signature. Its files may have been changed by anyone who passed it on.");
                    break;
            }

            return badge;
        }

        /// <summary>The C# badge, louder unless the package is signed by a trusted key.</summary>
        public static Label CSharpBadge(ModSignatureReport signature)
        {
            bool trusted = signature != null && signature.Status == ModSignatureStatus.Trusted;
            Label badge = trusted
                ? Ui.Text("C#, not sandboxed", "os-badge", "os-badge--warn")
                : Ui.Text("C#, not sandboxed, not from a trusted signer", "os-badge", "os-badge--warn");
            badge.tooltip = trusted
                ? Translations.T("C# code runs with full access to your computer. It is signed by a key you trust.")
                : Translations.T("C# code runs with full access to your computer. The game runs C# only from packages signed by a key you trust.");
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
