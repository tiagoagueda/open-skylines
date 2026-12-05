using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Notifications;
using OpenSquare.Core.Setup;
using OpenSquare.Presentation.Audio;
using OpenSquare.Presentation.Cameras;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSquare.UI
{
    /// <summary>
    /// The player's own preferences, one tab each: general (language, units,
    /// interface, advisors, notifications, map servers), graphics, camera,
    /// sound and music. Used by the start menu and the in-game pause menu. A choice is
    /// applied and saved at once; a slider applies only its own setting while
    /// it moves and saves once it rests, a text field once it is left or
    /// Enter is pressed (issue #561).
    /// </summary>
    public static class SettingsPage
    {
        public enum Tab
        {
            General,
            Graphics,
            Sound,
            Music,
            Camera,
        }

        /// <summary>The areas the news ticker can leave out one by one (issue #829).</summary>
        public static readonly NotificationArea[] TickerAreas =
        {
            NotificationArea.General,
            NotificationArea.Finance,
            NotificationArea.Planning,
            NotificationArea.Transport,
            NotificationArea.Utilities,
            NotificationArea.Services,
            NotificationArea.Politics,
            NotificationArea.Environment,
            NotificationArea.Citizens,
        };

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

        static Tab s_LastTab = Tab.General;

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
        /// <param name="tab">Tab to open; by default the one used last.</param>
        public static VisualElement Build(Action languageChanged, Tab? tab = null)
        {
            var page = Ui.Box("os-col", "os-grow");
            page.Add(Ui.Text("Settings", "os-h2"));
            page.Add(Ui.TabView(new List<(Tab, string)>
                {
                    (Tab.General, "General"),
                    (Tab.Graphics, "Graphics"),
                    (Tab.Camera, "Camera"),
                    (Tab.Sound, "Sound"),
                    (Tab.Music, "Music"),
                },
                tab ?? s_LastTab,
                (t, body) =>
                {
                    var scroll = new ScrollView(ScrollViewMode.Vertical);
                    switch (t)
                    {
                        case Tab.Graphics: BuildGraphics(scroll); break;
                        case Tab.Camera: BuildCamera(scroll); break;
                        case Tab.Sound: BuildSound(scroll); break;
                        case Tab.Music: BuildMusic(scroll); break;
                        default: BuildGeneral(scroll, languageChanged); break;
                    }

                    body.Add(scroll);
                },
                t => s_LastTab = t));
            return page;
        }

        static void Changed()
        {
            s_SaveLater?.Pause();
            s_SaveLater = null;
            UserSettings.Current.Apply();
            UserSettings.Current.Save();
        }

        /// <summary>How long a slider rests before its setting is written.</summary>
        const long SaveDelayMs = 400;

        static IVisualElementScheduledItem s_SaveLater;
        static VisualElement s_SaveOwner;

        /// <summary>
        /// Writes the settings once <paramref name="owner"/> (a slider) has
        /// rested for <see cref="SaveDelayMs"/>, or when it leaves the screen,
        /// rather than on every tick of a drag.
        /// </summary>
        static void SaveSoon(VisualElement owner)
        {
            if (s_SaveLater != null && s_SaveOwner == owner)
            {
                s_SaveLater.ExecuteLater(SaveDelayMs);
                return;
            }

            SaveNow();
            s_SaveOwner = owner;
            s_SaveLater = owner.schedule.Execute(SaveNow);
            s_SaveLater.ExecuteLater(SaveDelayMs);
        }

        /// <summary>Writes a change a slider still holds back, if any.</summary>
        static void SaveNow()
        {
            if (s_SaveLater == null)
            {
                return;
            }

            s_SaveLater.Pause();
            s_SaveLater = null;
            s_SaveOwner = null;
            UserSettings.Current.Save();
        }

        /// <summary>A slider whose change is saved once it rests, and on leaving the page.</summary>
        static Slider SavedSlider(float low, float high, float value)
        {
            var slider = new Slider(low, high) { value = value };
            slider.RegisterCallback<DetachFromPanelEvent>(_ =>
            {
                if (s_SaveOwner == slider) SaveNow();
            });
            return slider;
        }

        /// <summary>A 0 to 100% slider bound to a setting; <paramref name="apply"/> puts the new value to work (only it, not every setting).</summary>
        static VisualElement Volume([Localised] string english, Func<float> get, Action<float> set, Action apply)
        {
            Slider slider = SavedSlider(0f, 1f, get());
            var value = Ui.Raw($"{get() * 100f:0}%", "os-dim");
            value.AddToClassList("os-slider-value");
            slider.AddToClassList("os-grow");
            slider.RegisterValueChangedCallback(e =>
            {
                float before = get();
                set((float)Math.Round(e.newValue, 2));
                if (get() == before) return;
                value.text = $"{get() * 100f:0}%";
                apply();
                SaveSoon(slider);
            });
            return Ui.Field(english, Ui.Box("os-row").With(slider, value));
        }

        static Toggle Check(Func<bool> get, Action<bool> set, Action after = null)
        {
            var toggle = Ui.Checkbox(value: get());
            toggle.RegisterValueChangedCallback(e =>
            {
                set(e.newValue);
                if (after != null) after();
                else Changed();
            });
            return toggle;
        }

        // ---------- General ----------

        static void BuildGeneral(VisualElement scroll, Action languageChanged)
        {
            UserSettings settings = UserSettings.Current;

            scroll.Add(Ui.Text("LANGUAGE", "os-h3"));
            List<TranslationSource> sources = UserSettings.LanguageSources;
            // The made-up test language (console: language qps-ploc) is listed only while it is on.
            List<LanguageChoice> languages = KnownLanguages.Choices(
                Translations.Available(sources, includePseudo: settings.Language == Translations.Pseudo),
                code => Translations.NativeName(code, sources)); // a language's own name is never translated
            Button language = Ui.Dropdown(
                languages.Select(l => (l.Name, l.Available)).ToList(),
                () => languages.FindIndex(l => l.Code == settings.Language),
                i =>
                {
                    settings.Language = languages[i].Code;
                    Changed();
                    languageChanged?.Invoke();
                });
            language.name = "language";
            scroll.Add(Ui.Field("Language", language));
            scroll.Add(Ui.Text("The game is written in British English. Translations are community files in the gettext PO format: put one in the Languages folder of the game's data folder, or install a package that brings one.", "os-note"));

            scroll.Add(Ui.Text("UNITS", "os-h3"));
            ToggleButtonGroup units = Ui.ToggleGroup(new List<(UnitSystem, string)>
                {
                    (UnitSystem.Metric, "Metric (m, km)"),
                    (UnitSystem.Imperial, "Imperial (ft, mi)"),
                },
                () => settings.Units, v => { settings.Units = v; Changed(); });
            units.name = "units";
            scroll.Add(units);
            scroll.Add(Ui.Text("Display only: the city is always simulated in metres.", "os-note"));

            scroll.Add(Ui.Text("INTERFACE", "os-h3"));
            Slider scale = SavedSlider(0.7f, 1.6f, settings.UiScale);
            var scaleValue = Ui.Raw($"{settings.UiScale * 100f:0}%", "os-dim");
            scaleValue.AddToClassList("os-slider-value");
            scale.AddToClassList("os-grow");
            scale.RegisterValueChangedCallback(e =>
            {
                float size = (float)Math.Round(e.newValue * 20f) / 20f;
                if (size == settings.UiScale) return; // between two steps: nothing to do
                settings.UiScale = size;
                scaleValue.text = $"{settings.UiScale * 100f:0}%";
                Ui.ApplyScale(settings.UiScale);
                SaveSoon(scale);
            });
            scroll.Add(Ui.Field("Interface size", Ui.Box("os-row").With(scale, scaleValue)));
            scroll.Add(Ui.Field("Keys on buttons", Check(() => settings.ShowKeyHints, v => settings.ShowKeyHints = v)));
            scroll.Add(Ui.Text("Shows the keyboard key beside each button that has one. The key is always in the button's tooltip.", "os-note"));
            scroll.Add(Ui.Field("Reduced motion", Check(() => settings.ReducedMotion, v => settings.ReducedMotion = v)));
            scroll.Add(Ui.Text("Lightning glows faintly and rarely instead of flashing, and the camera cuts to a bookmark or a place instead of flying there.", "os-note"));
            scroll.Add(Ui.Field("Look at achievements", Check(() => settings.AchievementCameraGlance, v => settings.AchievementCameraGlance = v)));
            scroll.Add(Ui.Text("When an achievement is earned somewhere in the city, the camera glances at the place and comes back. Move the camera or press Stay to keep it where you are.", "os-note"));
            scroll.Add(Ui.Field("Next-goal card", Check(() => settings.SandboxGoalCard, v => settings.SandboxGoalCard = v)));
            scroll.Add(Ui.Text("In a sandbox, suggests up to three things to try next. Nothing depends on them.", "os-note"));
            scroll.Add(Ui.Field("Year in review", Check(() => settings.YearInReview, v => settings.YearInReview = v)));
            scroll.Add(Ui.Text("When a year ends, one screen shows how it went, with grades. The statistics window opens the last one again.", "os-note"));
            scroll.Add(Ui.Field("News ticker", Check(() => settings.NewsTicker, v => settings.NewsTicker = v)));
            scroll.Add(Ui.Text("One line of news at a time above the toolbar. Click it to look at the place it is about.", "os-note"));
            var tickerAreas = Ui.Box("os-segmented");
            foreach (NotificationArea area in Enum.GetValues(typeof(NotificationArea)))
            {
                NotificationArea a = area;
                Button b = null;
                b = Ui.Button(string.Empty, () =>
                {
                    settings.SetTickerMuted(a, !settings.IsTickerMuted(a));
                    b.EnableInClassList("os-on", !settings.IsTickerMuted(a));
                    Changed();
                });
                b.text = AreaName(area);
                b.EnableInClassList("os-on", !settings.IsTickerMuted(area));
                tickerAreas.Add(b);
            }

            scroll.Add(tickerAreas);
            scroll.Add(Ui.Text("The areas the ticker reads out; a muted area stays on the timeline.", "os-note"));
            scroll.Add(Ui.Field("Summary on loading", Check(() => settings.SinceLastPlayed, v => settings.SinceLastPlayed = v)));
            scroll.Add(Ui.Text("Opening a saved city shows what happened while you last played it.", "os-note"));

            scroll.Add(Ui.Text("AUTOSAVE", "os-h3"));
            scroll.Add(Ui.Segmented(new List<(int, string)>
                {
                    (0, "Off"),
                    (5, "5 min"),
                    (10, "10 min"),
                    (20, "20 min"),
                    (30, "30 min"),
                },
                () => settings.AutosaveMinutes, v => { settings.AutosaveMinutes = v; Changed(); }));
            scroll.Add(Ui.Text("Minutes of play between autosaves. The last three are kept in the saves folder.", "os-note"));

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

            scroll.Add(Ui.Text("PAUSE THE GAME FOR", "os-h3"));
            scroll.Add(Ui.Field("Disaster warnings", Check(() => settings.PauseOnDisasterWarnings, v => settings.PauseOnDisasterWarnings = v)));
            scroll.Add(Ui.Field("Elections", Check(() => settings.PauseOnElections, v => settings.PauseOnElections = v)));
            scroll.Add(Ui.Field("Bankruptcy warnings", Check(() => settings.PauseOnBankruptcyWarnings, v => settings.PauseOnBankruptcyWarnings = v)));
            scroll.Add(Ui.Text("Elections pause when the campaign opens and at the result; a disaster that strikes without a warning pauses as it strikes. In a multiplayer game only the player who may set the shared pace pauses it, for everyone.", "os-note"));

            scroll.Add(Ui.Text("RUN TO THE NEXT NOTIFICATION", "os-h3"));
            scroll.Add(Ui.Segmented(new List<(Importance, string)>
                {
                    (Importance.Info, "Everything"),
                    (Importance.Notable, "Notable and up"),
                    (Importance.Warning, "Warnings and up"),
                    (Importance.Critical, "Critical only"),
                },
                () => settings.RunUntilMinimum, v => { settings.RunUntilMinimum = v; Changed(); }));
            scroll.Add(Ui.Text("What stops a run started with the button beside the speed button or with the / key. A right-click on that button changes it too.", "os-note"));

            scroll.Add(Ui.Text("MAP DATA SERVERS", "os-h3"));
            // Delayed: the value changes (and is saved) on Enter or on leaving the field, not on every key.
            var tiles = new TextField { value = settings.TileServer, isDelayed = true };
            tiles.RegisterValueChangedCallback(e => { settings.TileServer = e.newValue; settings.Save(); });
            scroll.Add(Ui.Field("Map tiles", tiles));
            var search = new TextField { value = settings.SearchServer, isDelayed = true };
            search.RegisterValueChangedCallback(e => { settings.SearchServer = e.newValue; settings.Save(); });
            scroll.Add(Ui.Field("Place search", search));
            scroll.Add(Ui.Text("Used only by the place picker of a new game. OpenStreetMap's servers allow light use; point these at your own servers for heavy use.", "os-note"));
        }

        // ---------- Graphics ----------

        static void BuildGraphics(VisualElement scroll)
        {
            UserSettings s = UserSettings.Current;

            scroll.Add(Ui.Text("SCREEN", "os-h3"));
            scroll.Add(Ui.Field("Full screen", Check(() => s.Fullscreen, v => s.Fullscreen = v, () => { s.Apply(window: true); s.Save(); })));

            var resolutions = Screen.resolutions
                .Select(r => (r.width, r.height)).Distinct()
                .OrderByDescending(r => r.width * r.height).ToList();
            var labels = new List<string> { Translations.T("The screen's own") };
            labels.AddRange(resolutions.Select(r => $"{r.width} × {r.height}"));
            int current = resolutions.FindIndex(r => r.width == s.ResolutionWidth && r.height == s.ResolutionHeight) + 1;
            var resolution = new DropdownField(labels, Math.Max(0, current));
            resolution.RegisterValueChangedCallback(_ =>
            {
                int i = resolution.index - 1;
                s.ResolutionWidth = i >= 0 ? resolutions[i].width : 0;
                s.ResolutionHeight = i >= 0 ? resolutions[i].height : 0;
                s.Apply(window: true);
                s.Save();
            });
            scroll.Add(Ui.Field("Resolution", resolution));

            scroll.Add(Ui.Field("Vertical sync", Check(() => s.VSync, v => s.VSync = v)));
            scroll.Add(Ui.Field("Frame rate limit", Ui.Segmented(
                GraphicsOptions.FrameCaps.Select(c => (c, c == 0 ? Translations.Mark("None") : c.ToString())).ToList(),
                () => s.FrameRateCap, v => { s.FrameRateCap = v; Changed(); })));

            scroll.Add(Ui.Text("QUALITY", "os-h3"));
            var qualities = QualitySettings.names.ToList();
            string active = string.IsNullOrEmpty(s.Quality) ? QualitySettings.names[QualitySettings.GetQualityLevel()] : s.Quality;
            var quality = new DropdownField(qualities, Math.Max(0, qualities.IndexOf(active)));
            quality.RegisterValueChangedCallback(e => { s.Quality = e.newValue; Changed(); });
            scroll.Add(Ui.Field("Quality preset", quality));

            Slider scale = SavedSlider(0.5f, 1.5f, s.RenderScale);
            var scaleValue = Ui.Raw($"{s.RenderScale * 100f:0}%", "os-dim");
            scaleValue.AddToClassList("os-slider-value");
            scale.AddToClassList("os-grow");
            scale.RegisterValueChangedCallback(e =>
            {
                float renderScale = (float)Math.Round(e.newValue * 20f) / 20f;
                if (renderScale == s.RenderScale) return; // between two steps: nothing to do
                s.RenderScale = renderScale;
                scaleValue.text = $"{s.RenderScale * 100f:0}%";
                GraphicsOptions.Apply(s);
                SaveSoon(scale);
            });
            scroll.Add(Ui.Field("Render scale", Ui.Box("os-row").With(scale, scaleValue)));

            scroll.Add(Ui.Field("Shadow distance", Ui.Segmented(
                GraphicsOptions.ShadowDistances.Select(d => (d, DisplayUnits.Length(d))).ToList(),
                () => s.ShadowDistance, v => { s.ShadowDistance = v; Changed(); })));
            scroll.Add(Ui.Field("Antialiasing", Ui.Segmented(
                GraphicsOptions.MsaaSamples.Select(m => (m, m == 1 ? Translations.Mark("Off") : $"{m}×")).ToList(),
                () => s.Msaa, v => { s.Msaa = v; Changed(); })));

            scroll.Add(Ui.Text(GraphicsOptions.CanChangePipeline
                ? "Render scale draws the city at a lower or higher resolution than the screen; the interface stays sharp."
                : "Render scale, shadow distance and antialiasing are saved here and apply in the built game; the editor keeps the project's settings.", "os-note"));

            scroll.Add(Ui.Text("NIGHT", "os-h3"));
            Slider lift = SavedSlider(0f, Presentation.Sky.NightWork.MaxLift, s.NightLift);
            string LiftText(float v) => v <= 0f ? Translations.T("Off") : $"{v / Presentation.Sky.NightWork.MaxLift * 100f:0}%";
            var liftValue = Ui.Raw(LiftText(s.NightLift), "os-dim");
            liftValue.AddToClassList("os-slider-value");
            lift.AddToClassList("os-grow");
            lift.RegisterValueChangedCallback(e =>
            {
                float v = (float)Math.Round(e.newValue * 20f) / 20f;
                if (v == s.NightLift) return; // between two steps: nothing to do
                s.NightLift = v;
                liftValue.text = LiftText(v);
                GraphicsOptions.Apply(s);
                SaveSoon(lift);
            });
            scroll.Add(Ui.Field("Light while building at night", Ui.Box("os-row").With(lift, liftValue)));
            scroll.Add(Ui.Field("Spotlight under the cursor at night", Check(() => s.NightSpotlight, v => s.NightSpotlight = v)));
            scroll.Add(Ui.Text("With a tool in hand at night the city is lit a little more, so the ground reads for building; the spotlight adds a soft pool of light where you point.", "os-note"));
        }

        // ---------- Camera ----------

        static void BuildCamera(VisualElement scroll)
        {
            UserSettings s = UserSettings.Current;
            scroll.Add(Ui.Text("SPEED", "os-h3"));
            scroll.Add(CameraSpeed("Pan speed", () => s.CameraPanSpeed, v => s.CameraPanSpeed = v));
            scroll.Add(CameraSpeed("Turn sensitivity", () => s.CameraTurnSpeed, v => s.CameraTurnSpeed = v));
            scroll.Add(CameraSpeed("Zoom speed", () => s.CameraZoomSpeed, v => s.CameraZoomSpeed = v));
            scroll.Add(Ui.Text("Pan speed is for the keys and the screen edges; a middle-drag always keeps the ground under the pointer.", "os-note"));

            scroll.Add(Ui.Text("MOUSE", "os-h3"));
            scroll.Add(Ui.Field("Edge scrolling", Check(() => s.EdgeScrolling, v => s.EdgeScrolling = v)));
            scroll.Add(Ui.Field("Invert turning", Check(() => s.InvertTurn, v => s.InvertTurn = v)));
            scroll.Add(Ui.Field("Invert tilt", Check(() => s.InvertTilt, v => s.InvertTilt = v)));
            scroll.Add(Ui.Field("Invert zoom", Check(() => s.InvertZoom, v => s.InvertZoom = v)));
        }

        /// <summary>A camera speed slider, as a percentage of the normal speed, in steps of 5.</summary>
        static VisualElement CameraSpeed([Localised] string english, Func<float> get, Action<float> set)
        {
            Slider slider = SavedSlider(CameraPreferences.MinSpeed, CameraPreferences.MaxSpeed, get());
            var value = Ui.Raw($"{get() * 100f:0}%", "os-dim");
            value.AddToClassList("os-slider-value");
            slider.AddToClassList("os-grow");
            slider.RegisterValueChangedCallback(e =>
            {
                float speed = (float)Math.Round(e.newValue * 20f) / 20f;
                if (speed == get()) return; // between two steps: nothing to do
                set(speed);
                value.text = $"{speed * 100f:0}%";
                UserSettings.Current.ApplyCamera();
                SaveSoon(slider);
            });
            return Ui.Field(english, Ui.Box("os-row").With(slider, value));
        }

        // ---------- Sound ----------

        static void BuildSound(VisualElement scroll)
        {
            UserSettings s = UserSettings.Current;
            scroll.Add(Ui.Text("VOLUME", "os-h3"));
            scroll.Add(Volume("Master", () => s.MasterVolume, v => s.MasterVolume = v, () => GameAudio.Master = s.MasterVolume));
            scroll.Add(Volume("City sounds", () => s.EffectsVolume, v => s.EffectsVolume = v, () => GameAudio.SetVolume(AudioChannel.Effects, s.EffectsVolume)));
            scroll.Add(Volume("Ambience", () => s.AmbienceVolume, v => s.AmbienceVolume = v, () => GameAudio.SetVolume(AudioChannel.Ambience, s.AmbienceVolume)));
            scroll.Add(Volume("Interface", () => s.InterfaceVolume, v => s.InterfaceVolume = v, () => GameAudio.SetVolume(AudioChannel.Interface, s.InterfaceVolume)));
            scroll.Add(Ui.Text("BACKGROUND", "os-h3"));
            scroll.Add(Ui.Field("Mute in the background", Check(() => s.MuteInBackground, v => s.MuteInBackground = v)));
            scroll.Add(Ui.Text("City sounds are traffic, industry and building work; ambience is wind, water, birds and crowds. Both follow what the camera sees, and the city is muffled while the game is paused. Music has its own tab.", "os-note"));

            if (AudioSystem.Errors.Count > 0)
            {
                scroll.Add(Ui.Text("PROBLEMS WITH SOUND PACKAGES", "os-h3"));
                foreach (string error in AudioSystem.Errors.Take(12))
                {
                    scroll.Add(Ui.Raw(error, "os-note"));
                }
            }
        }

        // ---------- Music ----------

        static void BuildMusic(VisualElement scroll)
        {
            UserSettings s = UserSettings.Current;
            MusicPlayer player = MusicPlayer.Instance;
            scroll.Add(Ui.Text("MUSIC", "os-h3"));
            scroll.Add(Ui.Field("Play music", Check(() => s.MusicEnabled, v => s.MusicEnabled = v)));
            scroll.Add(Volume("Music volume", () => s.MusicVolume, v => s.MusicVolume = v, () => GameAudio.SetVolume(AudioChannel.Music, s.MusicVolume)));
            scroll.Add(Ui.Field("Order", Ui.Segmented(new List<(bool, string)> { (true, "Shuffle"), (false, "In order") },
                () => s.MusicShuffle, v => { s.MusicShuffle = v; Changed(); })));
            BuildMusicSource(scroll);

            scroll.Add(Ui.Text("PLAYLIST", "os-h3"));
            var nowPlaying = Ui.Raw(string.Empty, "os-grow");
            var progress = Ui.Raw(string.Empty, "os-dim");
            var playIcon = new Icon(IconKind.Pause);
            var play = new Button(player.TogglePause);
            play.AddToClassList("os-icon-button");
            play.Add(playIcon);
            var controls = Ui.Box("os-row").With(
                Ui.IconButton(IconKind.Previous, "Previous track", player.Previous),
                play,
                Ui.IconButton(IconKind.Next, "Next track", player.Next),
                nowPlaying,
                progress);
            var list = Ui.Box("os-col");

            static string Clock(float seconds) => $"{(int)seconds / 60}:{(int)seconds % 60:00}";

            void Tick()
            {
                progress.text = player.Length > 0f ? $"{Clock(player.Position)} / {Clock(player.Length)}" : string.Empty;
            }

            void Fill()
            {
                if (list.panel == null && list.parent == null)
                {
                    return;
                }

                string playing = player.NowPlaying;
                nowPlaying.text = playing == null ? Translations.T("Nothing playing.") : Translations.T("Now playing: {0}", playing);
                playIcon.Kind = player.Paused ? IconKind.Play : IconKind.Pause;
                play.tooltip = player.Paused ? Translations.T("Play music") : Translations.T("Pause music");
                Tick();
                list.Clear();
                if (player.Tracks.Count == 0)
                {
                    list.Add(Ui.Text("No music yet. Put .ogg, .mp3 or .wav files in the Music folder of the game's data folder, or install a music package.", "os-note"));
                }

                foreach (MusicTrack track in player.Tracks)
                {
                    var item = Ui.Box("os-list-item");
                    var include = Ui.Checkbox(value: MusicPlayer.IsIncluded(track));
                    Ui.LocaliseTooltip(include, "In the playlist");
                    include.RegisterValueChangedCallback(e =>
                    {
                        player.SetIncluded(track, e.newValue);
                        s.ExcludedMusic = MusicPlayer.Excluded.OrderBy(k => k, StringComparer.Ordinal).ToArray();
                        s.Save();
                    });
                    item.Add(include);
                    var title = Ui.Raw(track.Title, "os-grow");
                    title.tooltip = track.File != null ? track.File.Package.Id : Translations.T("Your Music folder");
                    item.Add(title);
                    item.SetSelected(player.Current == track && playing != null);
                    item.RegisterCallback<ClickEvent>(e =>
                    {
                        if (!(e.target is VisualElement v && v.GetFirstAncestorOfType<Toggle>() != null) && !(e.target is Toggle))
                        {
                            player.Play(track);
                        }
                    });
                    Ui.LocaliseTooltip(item, "Click to play");
                    list.Add(item);
                }
            }

            MusicPlayer.Changed += Fill;
            list.RegisterCallback<DetachFromPanelEvent>(_ => MusicPlayer.Changed -= Fill);
            list.schedule.Execute(Tick).Every(500);
            scroll.Add(controls);
            scroll.Add(list);
            scroll.Add(Ui.Box("os-row").With(
                Ui.Button("Look for new tracks", player.Rescan),
                Ui.Button("Open the music folder", () =>
                {
                    Directory.CreateDirectory(MusicPlayer.UserFolder);
                    Application.OpenURL("file:///" + MusicPlayer.UserFolder.Replace('\\', '/'));
                })));
            Fill();
        }

        /// <summary>
        /// What the music controls play: the game's music, another app's
        /// (through the system), or whichever plays. Pictograms, names in the
        /// tooltips, and a line saying what the system integration found.
        /// </summary>
        static void BuildMusicSource(VisualElement scroll)
        {
            UserSettings s = UserSettings.Current;
            var row = Ui.Box("os-segmented");
            var buttons = new List<(Button button, MusicSource source)>();
            var status = Ui.Raw(string.Empty, "os-note");

            void Refresh()
            {
                foreach ((Button button, MusicSource source) in buttons)
                {
                    button.SetSelected(s.MusicSource == source);
                }

                if (s.MusicSource == MusicSource.Game)
                {
                    status.text = Translations.T("The controls play the game's music. With System media they pause and skip the music another app is playing (Spotify, a browser...), and Automatic does so while that music plays.");
                }
                else
                {
                    ExternalMediaInfo info = SystemMedia.Info;
                    string now = SystemMedia.Controlling ? MusicControls.SystemMediaTooltip(info) : Translations.T("The game's music for now.");
                    status.text = SystemMedia.Status + " " + now;
                }
            }

            foreach ((MusicSource source, IconKind icon) in new[]
                     {
                         (MusicSource.Game, IconKind.Music),
                         (MusicSource.System, IconKind.SystemMedia),
                         (MusicSource.Automatic, IconKind.Automatic),
                     })
            {
                MusicSource value = source;
                Button button = Ui.IconButton(icon, null, () =>
                {
                    s.MusicSource = value;
                    Changed();
                    Refresh();
                });
                button.tooltip = MusicControls.SourceName(value);
                buttons.Add((button, value));
                row.Add(button);
            }

            SystemMedia.Changed += Refresh;
            row.RegisterCallback<DetachFromPanelEvent>(_ => SystemMedia.Changed -= Refresh);
            row.schedule.Execute(Refresh).Every(500);
            scroll.Add(Ui.Field("Music source", row));
            scroll.Add(status);
            Refresh();
        }
    }
}
