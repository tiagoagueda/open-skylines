using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.UIElements;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.UI
{
    /// <summary>A saved game or a scenario the load page can list.</summary>
    public sealed class GameEntry
    {
        public string Title;
        public string Detail;
        public string Path;
        public System.DateTime Modified;
    }

    /// <summary>
    /// Where the load page finds saved games and scenarios. Save and load
    /// (<see cref="SaveGames"/>) and scenarios (M3) plug in here by replacing
    /// these delegates.
    /// </summary>
    public static class GameCatalog
    {
        public const string SaveExtension = ".ossave";

        public static string SavesFolder => System.IO.Path.Combine(Application.persistentDataPath, "Saves");

        /// <summary>Saved games, newest first.</summary>
        public static System.Func<List<GameEntry>> ListSaves = () => new List<GameEntry>();

        /// <summary>Scenarios from the installed packages (Path is the scenario's "package/id").</summary>
        public static System.Func<List<GameEntry>> ListScenarios = () =>
            ScenarioCatalog.List().ConvertAll(s => new GameEntry { Title = s.Name, Detail = s.Description + " · " + s.FullId, Path = s.FullId });

        /// <summary>Opens a scenario: the menu sets this to show the new-game screen with it selected.</summary>
        public static System.Func<GameEntry, List<string>, bool> OpenScenario = (entry, errors) =>
        {
            errors.Add("Scenarios open from the main menu.");
            return false;
        };

        /// <summary>Opens a saved game or scenario; returns false with a reason when it cannot.</summary>
        public static System.Func<GameEntry, List<string>, bool> Open = (entry, errors) =>
        {
            errors.Add(Translations.Mark("Loading games is not available yet."));
            return false;
        };

        /// <summary>Deletes a saved game's file; null when saves cannot be deleted.</summary>
        public static System.Func<string, bool> Delete;
    }

    public static class LoadPage
    {
        /// <summary>The load page. <paramref name="onOpened"/> runs after a save opened (the pause menu closes itself with it).</summary>
        public static VisualElement Build(System.Action onOpened = null)
        {
            var page = Ui.Box("os-col", "os-grow");
            page.Add(Ui.Text("Load", "os-h2"));
            var tabs = Ui.Box("os-tabs");
            var body = Ui.Box("os-col", "os-grow");
            var error = Ui.Raw(string.Empty, "os-error");
            Button saves = null, scenarios = null;

            void Show(bool showSaves)
            {
                saves.SetSelected(showSaves);
                scenarios.SetSelected(!showSaves);
                body.Clear();
                error.text = string.Empty;
                List<GameEntry> entries = showSaves ? GameCatalog.ListSaves() : GameCatalog.ListScenarios();
                if (entries.Count == 0)
                {
                    body.Add(Ui.Box("os-empty").With(Ui.Text(showSaves
                        ? "No saved games yet. Save a city from its menu (Esc), or wait for an autosave; your saves will be listed here."
                        : "No scenarios installed yet. Scenarios come in packages, with a starting point and objectives; installed ones will be listed here.")));
                    return;
                }

                var list = new ScrollView(ScrollViewMode.Vertical);
                foreach (GameEntry entry in entries)
                {
                    GameEntry e = entry;
                    var item = Ui.Box("os-list-item");
                    string when = e.Modified == default ? string.Empty : " · " + e.Modified.ToString("g", System.Globalization.CultureInfo.CurrentCulture);
                    item.Add(Ui.Box("os-col", "os-grow").With(Ui.Raw(e.Title, "os-list-item-title"), Ui.Raw(e.Detail + when, "os-note")));
                    if (showSaves && GameCatalog.Delete != null)
                    {
                        Button delete = null;
                        delete = Ui.Button("Delete", () =>
                        {
                            // Two presses: the first asks, the second deletes.
                            if (!delete.ClassListContains("os-danger"))
                            {
                                delete.AddToClassList("os-danger");
                                Ui.Localise(delete, "Delete?");
                                return;
                            }

                            if (GameCatalog.Delete(e.Path))
                            {
                                Show(true);
                            }
                        }, "os-quiet");
                        item.Add(delete);
                    }

                    item.Add(Ui.Button(showSaves ? "Open" : "Play", () =>
                    {
                        var errors = new List<string>();
                        if (!(showSaves ? GameCatalog.Open(e, errors) : GameCatalog.OpenScenario(e, errors)))
                        {
                            error.text = OpenSkylines.Core.Localization.Translations.T(string.Join(" ", errors));
                        }
                        else
                        {
                            onOpened?.Invoke();
                        }
                    }, "os-primary"));
                    list.Add(item);
                }

                body.Add(list);
            }

            saves = Ui.Button("Saved games", () => Show(true));
            scenarios = Ui.Button("Scenarios", () => Show(false));
            tabs.Add(saves);
            tabs.Add(scenarios);
            tabs.Add(Ui.Box("os-grow"));
            tabs.Add(Ui.Button("Open the saves folder", () =>
            {
                Directory.CreateDirectory(GameCatalog.SavesFolder);
                Application.OpenURL("file:///" + GameCatalog.SavesFolder.Replace('\\', '/'));
            }));
            page.Add(tabs);
            page.Add(body);
            page.Add(error);
            Show(true);
            return page;
        }
    }
}
