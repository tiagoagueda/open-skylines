using System;
using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Setup;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The player's own preferences (language, units, UI size, advisors,
    /// notifications). Used by the start menu and the in-game pause menu.
    /// Every change is saved at once.
    /// </summary>
    public static class SettingsPage
    {
        /// <summary>The advisor areas the player experience design names.</summary>
        public static readonly NotificationArea[] AdvisorAreas =
        {
            NotificationArea.Finance,
            NotificationArea.Planning,
            NotificationArea.Transport,
            NotificationArea.Utilities,
            NotificationArea.Services,
            NotificationArea.Politics,
        };

        public static string AreaName(NotificationArea area) => area switch
        {
            NotificationArea.General => Translations.T("General"),
            NotificationArea.Finance => Translations.T("Finance"),
            NotificationArea.Planning => Translations.T("Planning"),
            NotificationArea.Transport => Translations.T("Transport"),
            NotificationArea.Utilities => Translations.T("Utilities"),
            NotificationArea.Services => Translations.T("Services"),
            NotificationArea.Politics => Translations.T("Politics"),
            NotificationArea.Environment => Translations.T("Environment"),
            NotificationArea.Citizens => Translations.T("Citizens"),
            _ => area.ToString(),
        };

        public static string ImportanceName(Importance importance) => importance switch
        {
            Importance.Info => Translations.T("Everything"),
            Importance.Notable => Translations.T("Notable and up"),
            Importance.Warning => Translations.T("Warnings and up"),
            _ => Translations.T("Critical only"),
        };

        /// <param name="languageChanged">Called after the language changes, so the caller can rebuild its screens.</param>
        public static VisualElement Build(Action languageChanged)
        {
            UserSettings settings = UserSettings.Current;
            var scroll = new ScrollView(ScrollViewMode.Vertical);

            void Changed()
            {
                settings.Apply();
                settings.Save();
            }

            scroll.Add(Ui.Text("Settings", "os-h2"));

            // Language.
            scroll.Add(Ui.Text("LANGUAGE", "os-h3"));
            string[] folders = UserSettings.LanguageFolders;
            var languages = new List<(string, string)>();
            foreach (string code in Translations.Available(folders))
            {
                languages.Add((code, Translations.NativeName(code, folders)));
            }

            var languageRow = Ui.Box("os-segmented");
            foreach ((string code, string name) in languages)
            {
                string c = code;
                Button b = Ui.Button(string.Empty, () =>
                {
                    settings.Language = c;
                    Changed();
                    languageChanged?.Invoke();
                });
                b.text = name; // a language's own name is never translated
                b.SetSelected(settings.Language == code);
                languageRow.Add(b);
            }

            scroll.Add(languageRow);
            scroll.Add(Ui.Text("Translations are community files in the gettext PO format. Put a new one in the Languages folder of the game's data folder.", "os-note"));

            // Units.
            scroll.Add(Ui.Text("UNITS", "os-h3"));
            scroll.Add(Ui.Segmented(new List<(UnitSystem, string)>
                {
                    (UnitSystem.Metric, "Metric (m, km)"),
                    (UnitSystem.Imperial, "Imperial (ft, mi)"),
                },
                () => settings.Units, v => { settings.Units = v; Changed(); }));
            scroll.Add(Ui.Text("Display only: the city is always simulated in metres.", "os-note"));

            // Display.
            scroll.Add(Ui.Text("DISPLAY", "os-h3"));
            var scale = new Slider(0.7f, 1.6f) { value = settings.UiScale, showInputField = false };
            var scaleValue = Ui.Raw($"{settings.UiScale * 100f:0}%", "os-dim");
            scaleValue.style.width = 50;
            scale.RegisterValueChangedCallback(e =>
            {
                settings.UiScale = (float)Math.Round(e.newValue * 20f) / 20f;
                scaleValue.text = $"{settings.UiScale * 100f:0}%";
                Changed();
            });
            scroll.Add(Ui.Field("Interface size", Ui.Box("os-row").With(scale, scaleValue)));
            scale.style.flexGrow = 1;

            var fullscreen = new Toggle { value = settings.Fullscreen };
            fullscreen.RegisterValueChangedCallback(e =>
            {
                settings.Fullscreen = e.newValue;
                settings.Apply(window: true);
                settings.Save();
            });
            scroll.Add(Ui.Field("Full screen", fullscreen));

            // Advisors.
            scroll.Add(Ui.Text("ADVISORS", "os-h3"));
            scroll.Add(Ui.Text("Advisors warn about problems in their area and suggest fixes. Switch off the ones you do not want to hear from.", "os-note"));
            var advisors = Ui.Box("os-segmented");
            foreach (NotificationArea area in AdvisorAreas)
            {
                NotificationArea a = area;
                Button b = null;
                b = Ui.Button(string.Empty, () =>
                {
                    settings.SetAdvisorMuted(a, !settings.IsAdvisorMuted(a));
                    b.EnableInClassList("os-on", !settings.IsAdvisorMuted(a));
                    Changed();
                });
                b.text = AreaName(area);
                b.EnableInClassList("os-on", !settings.IsAdvisorMuted(area));
                advisors.Add(b);
            }

            scroll.Add(advisors);

            // Notifications.
            scroll.Add(Ui.Text("NOTIFICATIONS", "os-h3"));
            scroll.Add(Ui.Segmented(new List<(Importance, string)>
                {
                    (Importance.Info, "Everything"),
                    (Importance.Notable, "Notable and up"),
                    (Importance.Warning, "Warnings and up"),
                    (Importance.Critical, "Critical only"),
                },
                () => settings.TimelineMinimum, v => { settings.TimelineMinimum = v; Changed(); }));
            scroll.Add(Ui.Text("What the timeline shows by default. You can change the filter in the timeline at any time.", "os-note"));

            // Map data.
            scroll.Add(Ui.Text("MAP DATA SERVERS", "os-h3"));
            var tiles = new TextField { value = settings.TileServer };
            tiles.RegisterValueChangedCallback(e => { settings.TileServer = e.newValue; settings.Save(); });
            scroll.Add(Ui.Field("Map tiles", tiles));
            var search = new TextField { value = settings.SearchServer };
            search.RegisterValueChangedCallback(e => { settings.SearchServer = e.newValue; settings.Save(); });
            scroll.Add(Ui.Field("Place search", search));
            scroll.Add(Ui.Text("Used only by the place picker of a new game. OpenStreetMap's servers allow light use; point these at your own servers for heavy use.", "os-note"));

            return scroll;
        }
    }
}
