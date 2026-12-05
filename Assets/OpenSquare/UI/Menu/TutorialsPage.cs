using System;
using System.Collections.Generic;
using System.Linq;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Modding;
using OpenSquare.Core.Tutorials;
using OpenSquare.Scripting;
using UnityEngine.UIElements;

namespace OpenSquare.UI
{
    /// <summary>
    /// The tutorials of the installed packages, with where the player stands
    /// in each (<see cref="TutorialProfile"/>). Start opens the new-game page
    /// with that tutorial chosen. See docs/TUTORIALS.md.
    /// </summary>
    public static class TutorialsPage
    {
        /// <summary>The tutorials of the newest version of each installed package, the game's own first.</summary>
        public static TutorialCatalog Installed(List<string> errors)
        {
            List<ModPackage> installed = GameContent.FindInstalled(errors);
            try
            {
                IEnumerable<ModPackage> newest = installed.GroupBy(p => p.Id).Select(g => g.OrderByDescending(p => p.Version).First())
                    .OrderBy(p => p.Manifest.IsCore ? 0 : 1).ThenBy(p => p.Id, StringComparer.Ordinal);
                return TutorialCatalog.Build(newest, errors);
            }
            finally
            {
                installed.ForEach(p => p.Dispose());
            }
        }

        /// <param name="start">Called with the tutorial whose Start was pressed.</param>
        public static VisualElement Build(Action<Tutorial> start)
        {
            var page = Ui.Box("os-col", "os-grow");
            page.Add(Ui.Text("Tutorials", "os-h2"));
            page.Add(Ui.Text("Step-by-step guides played in a new city. Start one, pick a map, and follow the panel at the bottom left; the controls it talks about light up.", "os-note"));

            var errors = new List<string>();
            TutorialCatalog catalog = Installed(errors);
            TutorialProfile profile = TutorialProfile.Local;

            var list = new ScrollView(ScrollViewMode.Vertical);
            list.AddToClassList("os-mt-m");
            if (catalog.Count == 0)
            {
                list.Add(Ui.Box("os-empty").With(Ui.Text("No tutorials found.")));
            }

            foreach (Tutorial t in catalog.All)
            {
                list.Add(Item(t, profile.Get(t.FullId), start));
            }

            foreach (string error in errors.Concat(TutorialProfile.LoadWarnings))
            {
                list.Add(Ui.Raw(error, "os-error"));
            }

            page.Add(list);
            return page;
        }

        /// <summary>Where the player stands, in words.</summary>
        public static string Status(TutorialProgress progress, int steps)
        {
            switch (progress.State)
            {
                case TutorialState.Finished:
                    return Translations.T("Finished");
                case TutorialState.Started:
                    return Translations.T("Reached step {0} of {1}", Math.Min(progress.Step + 1, steps), steps);
                case TutorialState.Abandoned:
                    return Translations.T("Ended at step {0} of {1}", Math.Min(progress.Step + 1, steps), steps);
                default:
                    return Translations.N(steps, "Not started: {0} step", "Not started: {0} steps");
            }
        }

        static VisualElement Item(Tutorial t, TutorialProgress progress, Action<Tutorial> start)
        {
            var item = Ui.Box("os-list-item");
            item.Add(new Icon(LucideIcons.Shapes.ContainsKey(t.Icon) ? t.Icon : Tutorial.DefaultIcon));
            var text = Ui.Box("os-col", "os-grow");
            var title = Ui.Box("os-row").With(Ui.Raw(Translations.TP(t.PackageId, t.Name), "os-list-item-title"));
            if (progress.State == TutorialState.Finished)
            {
                title.Add(Ui.Text("finished", "os-badge", "os-badge--core"));
            }

            text.Add(title);
            if (!string.IsNullOrEmpty(t.Description))
            {
                text.Add(Ui.Raw(Translations.TP(t.PackageId, t.Description), "os-note"));
            }

            text.Add(Ui.Raw(Status(progress, t.Steps.Count), "os-tiny", "os-faint"));
            item.Add(text);
            item.Add(progress.State == TutorialState.NotStarted
                ? Ui.Button("Start", () => start(t), "os-primary")
                : Ui.Button("Start again", () => start(t), "os-primary"));
            item.SetSelected(progress.State == TutorialState.Finished);
            return item;
        }
    }
}
