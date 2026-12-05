using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.UIElements;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Saving;
using OpenSquare.Core.Setup;
using Object = UnityEngine.Object;

namespace OpenSquare.UI
{
    /// <summary>A saved game or a scenario the load page can list.</summary>
    public sealed class GameEntry
    {
        public string Title;
        public string Detail;
        public string Path;
        public System.DateTime Modified;

        /// <summary>A saved game's date in the city, in words.</summary>
        public string GameDay;
    }

    /// <summary>One city's saved games, as the load page groups them.</summary>
    public sealed class CityEntry
    {
        /// <summary>The city's id (<c>CitySaves.CityIdOf</c>): what renaming and deleting it go by.</summary>
        public string CityId = string.Empty;

        public string Name;

        /// <summary>The city's id (<c>CitySaves.CityIdOf</c>), for deleting all its saves.</summary>
        public string CityId;

        /// <summary>Residents in its newest save that records them; -1 when none does.</summary>
        public long Population = -1;

        /// <summary>A small JPEG of the city, size-checked (<c>SaveThumbnail.IsUsable</c>), or null.</summary>
        public byte[] Thumbnail;

        /// <summary>Its saves, newest first.</summary>
        public List<GameEntry> Saves = new List<GameEntry>();

        /// <summary>Earlier versions of its saves (what later saves replaced), newest first.</summary>
        public List<GameEntry> Earlier = new List<GameEntry>();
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

        /// <summary>Saved games by city, the city saved last first.</summary>
        public static System.Func<List<CityEntry>> ListCities = () => new List<CityEntry>();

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

        /// <summary>Deletes all of a city's saves and earlier versions, by its id; null when they cannot be deleted.</summary>
        public static System.Func<string, bool> DeleteCity;
    }

    public static class LoadPage
    {
        static string When(System.DateTime time) => time.ToString("g", System.Globalization.CultureInfo.CurrentCulture);

        // Names read from files are shown as they are, tags and all.
        static Label Plain(string text, string classes)
        {
            Label label = Ui.Raw(text, classes);
            label.enableRichText = false;
            return label;
        }

        /// <summary>The load page. <paramref name="onOpened"/> runs after a save opened (the pause menu closes itself with it).</summary>
        public static VisualElement Build(System.Action onOpened = null)
        {
            var page = Ui.Box("os-col", "os-grow");
            page.Add(Ui.Text("Load", "os-h2"));
            var tabs = Ui.Box("os-tabs");
            var body = Ui.Box("os-col", "os-grow");
            var error = Ui.Raw(string.Empty, "os-error");
            Button saves = null, scenarios = null;
            var pictures = new List<Texture2D>();
            var openedEarlier = new HashSet<string>(); // earlier versions stay open over a delete

            void DropPictures()
            {
                foreach (Texture2D picture in pictures)
                {
                    if (Application.isPlaying) Object.Destroy(picture);
                    else Object.DestroyImmediate(picture);
                }

                pictures.Clear();
            }

            // Two presses: the first asks, the second does it.
            Button Confirmed([Localised] string text, [Localised] string ask, System.Func<bool> act)
            {
                Button button = null;
                button = Ui.Button(text, () =>
                {
                    if (!button.ClassListContains("os-danger"))
                    {
                        button.AddToClassList("os-danger");
                        Ui.Localise(button, ask);
                        return;
                    }

                    if (act())
                    {
                        Show(true);
                    }
                }, "os-quiet");
                return button;
            }

            VisualElement Item(GameEntry e, bool showSaves)
            {
                var item = Ui.Box("os-list-item");
                string when = e.Modified == default ? string.Empty : " · " + When(e.Modified);
                item.Add(Ui.Box("os-col", "os-grow").With(Plain(e.Title, "os-list-item-title"), Plain(e.Detail + when, "os-note")));
                if (showSaves && GameCatalog.Delete != null)
                {
                    item.Add(Confirmed("Delete", "Delete?", () => GameCatalog.Delete(e.Path)));
                }

                item.Add(Ui.Button(showSaves ? "Open" : "Play", () =>
                {
                    var errors = new List<string>();
                    if (!(showSaves ? GameCatalog.Open(e, errors) : GameCatalog.OpenScenario(e, errors)))
                    {
                        error.text = OpenSquare.Core.Localization.Translations.T(string.Join(" ", errors));
                    }
                    else
                    {
                        onOpened?.Invoke();
                    }
                }, "os-primary"));
                return item;
            }

            // A city: its picture, name, residents and date, its saves, and its earlier versions behind a button.
            VisualElement City(CityEntry city)
            {
                var box = Ui.Box("os-city");
                var picture = Ui.Box("os-city-picture");
                if (city.Thumbnail != null && SaveThumbnail.IsUsable(city.Thumbnail))
                {
                    var texture = new Texture2D(2, 2, TextureFormat.RGB24, false) { wrapMode = TextureWrapMode.Clamp };
                    if (texture.LoadImage(city.Thumbnail, true))
                    {
                        picture.style.backgroundImage = new StyleBackground(texture);
                        pictures.Add(texture);
                    }
                    else if (Application.isPlaying) Object.Destroy(texture);
                    else Object.DestroyImmediate(texture);
                }

                var facts = new List<string>();
                if (city.Population >= 0)
                {
                    int residents = (int)System.Math.Min(city.Population, int.MaxValue);
                    facts.Add(Translations.N(residents, "{0} resident", "{0} residents", DisplayUnits.Count(residents)));
                }

                GameEntry newest = city.Saves.Count > 0 ? city.Saves[0] : city.Earlier[0];
                facts.Add(newest.GameDay);
                facts.Add(Translations.T("saved {0}", When(newest.Modified)));
                VisualElement head = Ui.Box("os-city-head").With(picture,
                    Ui.Box("os-col", "os-grow").With(Plain(city.Name, "os-city-title"), Plain(string.Join(" · ", facts), "os-note")));
                if (GameCatalog.DeleteCity != null && !string.IsNullOrEmpty(city.CityId))
                {
                    head.Add(Confirmed("Delete the city", "Delete all its saves?", () => GameCatalog.DeleteCity(city.CityId)));
                }

                box.Add(head);

                // The city's group: renamed in the list only (its saves keep the city's name), or all of its saves deleted at once (issue #799).
                if (GameCatalog.RenameCity != null || GameCatalog.DeleteCity != null)
                {
                    var row = Ui.Box("os-row");
                    if (GameCatalog.RenameCity != null)
                    {
                        var nameField = new TextField { value = city.Name, maxLength = CitySaves.MaxGroupNameChars };
                        Ui.LocaliseTooltip(nameField, "The name this city is listed under. Its saves keep the city's own name.");
                        row.Add(nameField);
                        row.Add(Ui.Button("Rename", () =>
                        {
                            if (GameCatalog.RenameCity(city.CityId, nameField.value)) Show(true);
                        }, "os-quiet"));
                    }

                    if (GameCatalog.DeleteCity != null)
                    {
                        Button deleteAll = null;
                        deleteAll = Ui.Button("Delete all", () =>
                        {
                            // Two presses: the first asks, the second deletes every save of the city.
                            if (!deleteAll.ClassListContains("os-danger"))
                            {
                                deleteAll.AddToClassList("os-danger");
                                Ui.Localise(deleteAll, "Delete all?");
                                return;
                            }

                            if (GameCatalog.DeleteCity(city.CityId)) Show(true);
                        }, "os-quiet");
                        Ui.LocaliseTooltip(deleteAll, "Deletes every saved game of this city and its earlier versions. Nothing is copied.");
                        row.Add(deleteAll);
                    }

                    box.Add(row);
                }

                foreach (GameEntry e in city.Saves)
                {
                    box.Add(Item(e, true));
                }

                if (city.Earlier.Count > 0)
                {
                    var earlier = Ui.Box("os-col");
                    foreach (GameEntry e in city.Earlier)
                    {
                        earlier.Add(Item(e, true));
                    }

                    string key = System.IO.Path.GetDirectoryName(city.Earlier[0].Path); // the city's history folder
                    earlier.SetShown(openedEarlier.Contains(key));
                    var toggle = new Button(() =>
                    {
                        bool show = !openedEarlier.Contains(key);
                        if (show) openedEarlier.Add(key);
                        else openedEarlier.Remove(key);
                        earlier.SetShown(show);
                    }) { text = Translations.T("Earlier versions ({0})", city.Earlier.Count) };
                    toggle.AddToClassList("os-quiet");
                    box.Add(toggle);
                    box.Add(earlier);
                }

                return box;
            }

            void Show(bool showSaves)
            {
                saves.SetSelected(showSaves);
                scenarios.SetSelected(!showSaves);
                body.Clear();
                DropPictures();
                error.text = string.Empty;
                List<CityEntry> cities = showSaves ? GameCatalog.ListCities() : null;
                List<GameEntry> entries = showSaves ? null : GameCatalog.ListScenarios();
                if ((showSaves ? cities.Count : entries.Count) == 0)
                {
                    body.Add(Ui.Box("os-empty").With(Ui.Text(showSaves
                        ? "No saved games yet. Save a city from its menu (Esc), or wait for an autosave; your saves will be listed here."
                        : "No scenarios installed yet. Scenarios come in packages, with a starting point and objectives; installed ones will be listed here.")));
                    return;
                }

                var list = new ScrollView(ScrollViewMode.Vertical);
                if (showSaves)
                {
                    foreach (CityEntry city in cities)
                    {
                        list.Add(City(city));
                    }
                }
                else
                {
                    foreach (GameEntry entry in entries)
                    {
                        list.Add(Item(entry, false));
                    }
                }

                body.Add(list);
            }

            page.RegisterCallback<DetachFromPanelEvent>(_ => DropPictures());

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
