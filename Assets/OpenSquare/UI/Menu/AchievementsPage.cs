using System.Collections.Generic;
using System.Linq;
using OpenSquare.Core.Achievements;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Modding;
using OpenSquare.Core.Setup;
using OpenSquare.Scripting;
using UnityEngine.UIElements;

namespace OpenSquare.UI
{
    /// <summary>
    /// The achievements of the installed packages (the game's own and the
    /// community ones), unlocked first, with the date each was unlocked from
    /// the player's profile. See docs/ACHIEVEMENTS.md.
    /// </summary>
    public static class AchievementsPage
    {
        public static VisualElement Build()
        {
            var page = Ui.Box("os-col", "os-grow");
            page.Add(Ui.Text("Achievements", "os-h2"));
            page.Add(Ui.Text("Unlocked as you play, checked on the first day of each month, and kept for you across games. Cheats and community packages chosen for a game turn off the achievements that do not allow them.", "os-note"));

            var errors = new List<string>();
            List<ModPackage> installed = GameContent.FindInstalled(errors);
            AchievementCatalog catalog;
            try
            {
                // The newest version of each installed package.
                IEnumerable<ModPackage> newest = installed.GroupBy(p => p.Id).Select(g => g.OrderByDescending(p => p.Version).First())
                    .OrderBy(p => p.Manifest.IsCore ? 0 : 1).ThenBy(p => p.Id, System.StringComparer.Ordinal);
                catalog = AchievementCatalog.Build(newest, errors);
            }
            finally
            {
                installed.ForEach(p => p.Dispose());
            }

            AchievementProfile profile = AchievementProfile.Local;
            int unlockedCount = catalog.All.Count(a => profile.IsUnlocked(a.FullId));
            page.Add(Ui.Raw(Translations.T("{0} of {1} unlocked", unlockedCount, catalog.Count), "os-note"));

            var list = new ScrollView(ScrollViewMode.Vertical);
            list.AddToClassList("os-mt-m");
            if (catalog.Count == 0)
            {
                list.Add(Ui.Box("os-empty").With(Ui.Text("No achievements found.")));
            }

            foreach (Achievement a in catalog.All.OrderBy(a => profile.IsUnlocked(a.FullId) ? 0 : 1))
            {
                list.Add(Item(a, profile));
            }

            foreach (string error in errors.Concat(AchievementProfile.LoadWarnings))
            {
                list.Add(Ui.Raw(error, "os-error"));
            }

            page.Add(list);
            return page;
        }

        static VisualElement Item(Achievement a, AchievementProfile profile)
        {
            bool unlocked = profile.TryGet(a.FullId, out AchievementUnlock unlock);
            // A card as a package's on the Content page (#833): a picture tile, here with the icon, then the text.
            var item = Ui.Box("os-list-item", "os-achievement");
            var tile = Ui.Box("os-package-thumb", "os-achievement-tile");
            tile.Add(new Icon(LucideIcons.Shapes.ContainsKey(a.Icon) ? a.Icon : Achievement.DefaultIcon));
            if (unlocked)
            {
                tile.AddToClassList("os-achievement-tile--unlocked");
            }

            item.Add(tile);
            var text = Ui.Box("os-col", "os-grow");
            var title = Ui.Box("os-row", "os-achievement-title").With(Ui.Raw(Translations.TP(a.PackageId, a.Name), "os-list-item-title"));
            title.Add(unlocked ? Ui.Text("unlocked", "os-badge", "os-badge--core") : Ui.Text("locked", "os-badge"));
            text.Add(title);
            if (!string.IsNullOrEmpty(a.Description))
            {
                text.Add(Ui.Raw(Translations.TP(a.PackageId, a.Description), "os-note"));
            }

            if (unlocked)
            {
                text.Add(Ui.Raw(Translations.T("Unlocked on {0}, in game on {1}.",
                    unlock.UnlockedUtc.ToLocalTime().ToString("d", Translations.Culture), GameDates.Day(unlock.CalendarMs)), "os-tiny", "os-faint"));
            }

            text.Add(Ui.Raw(Allows(a), "os-tiny", "os-faint"));
            if (a.Unlocks.Count > 0)
            {
                // What it unlocks in the games started after it (docs/ACHIEVEMENTS.md "Unlocks").
                text.Add(Ui.Raw(Translations.T("Unlocks: {0}", string.Join(", ", a.Unlocks.Select(GameAchievements.UnlockName))), "os-tiny"));
            }

            text.Add(Ui.Raw(a.FullId + " · " + a.Condition, "os-tiny", "os-faint"));
            item.Add(text);
            item.SetSelected(unlocked);
            return item;
        }

        /// <summary>The cheats and package kinds an achievement still counts with (docs/ACHIEVEMENTS.md "Which games count").</summary>
        static string Allows(Achievement a)
        {
            var allowed = new List<string>();
            foreach (Cheats c in System.Enum.GetValues(typeof(Cheats)))
            {
                if (c != Cheats.None && (a.AllowedCheats & c) == c)
                {
                    allowed.Add(GameFlow.CheatName(c));
                }
            }

            if ((a.AllowedModKinds & ModKind.Assets) != 0) allowed.Add(Translations.T("asset packages"));
            if ((a.AllowedModKinds & ModKind.Lua) != 0) allowed.Add(Translations.T("Lua packages"));
            if ((a.AllowedModKinds & ModKind.CSharp) != 0) allowed.Add(Translations.T("C# packages"));
            return allowed.Count == 0
                ? Translations.T("Counts only without cheats or community packages.")
                : Translations.T("Also counts with: {0}", string.Join(", ", allowed));
        }
    }
}
