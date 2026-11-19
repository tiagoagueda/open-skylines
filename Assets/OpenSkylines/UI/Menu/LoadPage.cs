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
    /// (M1) and scenarios (M3) plug in here by replacing these delegates; until
    /// then both lists are empty and the page says so.
    /// </summary>
    public static class GameCatalog
    {
        public const string SaveExtension = ".ossave";

        public static string SavesFolder => System.IO.Path.Combine(Application.persistentDataPath, "Saves");

        /// <summary>Saved games, newest first.</summary>
        public static System.Func<List<GameEntry>> ListSaves = () => new List<GameEntry>();

        /// <summary>Scenarios from the installed packages.</summary>
        public static System.Func<List<GameEntry>> ListScenarios = () => new List<GameEntry>();

        /// <summary>Opens a saved game or scenario; returns false with a reason when it cannot.</summary>
        public static System.Func<GameEntry, List<string>, bool> Open = (entry, errors) =>
        {
            errors.Add(Translations.Mark("Loading games is not available yet."));
            return false;
        };
    }

    public static class LoadPage
    {
        public static VisualElement Build()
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
                        ? "No saved games yet. Saving and loading a city arrives with basic save and load; your saves will be listed here."
                        : "No scenarios installed yet. Scenarios come in packages, with a starting point and objectives; installed ones will be listed here.")));
                    return;
                }

                var list = new ScrollView(ScrollViewMode.Vertical);
                foreach (GameEntry entry in entries)
                {
                    GameEntry e = entry;
                    var item = Ui.Box("os-list-item");
                    item.Add(Ui.Box("os-col", "os-grow").With(Ui.Raw(e.Title, "os-list-item-title"), Ui.Raw(e.Detail, "os-note")));
                    item.Add(Ui.Button("Open", () =>
                    {
                        var errors = new List<string>();
                        if (!GameCatalog.Open(e, errors))
                        {
                            error.text = OpenSkylines.Core.Localization.Translations.T(string.Join(" ", errors));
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
