using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Setup;
using OpenSkylines.Presentation.Audio;
using OpenSkylines.Scripting;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Preferences of the person at this machine: language, units, UI size,
    /// which advisors speak, and the new-game choices to start from next time.
    /// Nothing here changes the simulation, so it is not part of a save and can
    /// differ between multiplayer players. Stored as JSON in the persistent
    /// data folder.
    /// </summary>
    [Serializable]
    public sealed class UserSettings
    {
        public const string FileName = "settings.json";

        /// <summary>Language code (BCP 47: "en-GB", "pt-PT"). The game is written in en-GB.</summary>
        public string Language = Translations.English;
        public UnitSystem Units = UnitSystem.Metric;
        public float UiScale = 1f;
        public bool Fullscreen = true;

        /// <summary>Accessibility: shows the keyboard key beside each button that has one. Off by default (the tooltips always name it).</summary>
        public bool ShowKeyHints;

        // Graphics.
        /// <summary>Quality level by name (Unity quality settings); empty for the project's default.</summary>
        public string Quality = string.Empty;
        public bool VSync = true;
        /// <summary>Frames per second cap; 0 for none (or the screen's rate with vertical sync).</summary>
        public int FrameRateCap = 0;
        /// <summary>Resolution in full screen; 0 for the screen's own.</summary>
        public int ResolutionWidth;
        public int ResolutionHeight;
        /// <summary>3D rendering resolution relative to the screen (the interface stays sharp).</summary>
        public float RenderScale = 1f;
        /// <summary>How far shadows reach, metres. A city seen from 4 km needs long shadows.</summary>
        public float ShadowDistance = 1500f;
        /// <summary>Antialiasing samples: 1 (off), 2, 4 or 8.</summary>
        public int Msaa = 4;

        // Sound.
        public float MasterVolume = 0.8f;
        public float EffectsVolume = 1f;
        public float AmbienceVolume = 1f;
        public float InterfaceVolume = 0.8f;
        public bool MuteInBackground = true;

        // Music.
        public bool MusicEnabled = true;
        public float MusicVolume = 0.6f;
        public bool MusicShuffle = true;

        /// <summary>What the music controls play: the game's playlist, another app's music through the system, or whichever plays.</summary>
        public MusicSource MusicSource = MusicSource.Game;

        /// <summary>Tracks left out of the playlist (<see cref="MusicTrack.Key"/>).</summary>
        public string[] ExcludedMusic = Array.Empty<string>();

        /// <summary>Whether the new-game screen shows the cheats. Off until switched on from the console.</summary>
        public bool ShowCheats;

        /// <summary>Minutes of play (unpaused) between autosaves; 0 switches autosave off.</summary>
        public int AutosaveMinutes = 10;

        /// <summary>How many autosaves are kept; the oldest is overwritten.</summary>
        public int AutosaveSlots = 3;

        /// <summary>Multiplayer: when this machine goes out of sync, also save its state next to the desync report (docs/MULTIPLAYER.md, "Desync detection").</summary>
        public bool MultiplayerSaveOnDesync;

        /// <summary>Lowest importance the notification timeline shows by default.</summary>
        public Importance TimelineMinimum = Importance.Info;

        /// <summary>Advisors that are switched off, by area. The advisor system skips them (<see cref="InstallAdvisorMutes"/>).</summary>
        public NotificationArea[] MutedAdvisors = Array.Empty<NotificationArea>();

        /// <summary>
        /// Address of the map tiles shown when picking a real place, with {z},
        /// {x} and {y}. The default is OpenStreetMap's own tile server, which
        /// allows light use with attribution; point it at another server for
        /// heavy use.
        /// </summary>
        public string TileServer = "https://tile.openstreetmap.org/{z}/{x}/{y}.png";

        /// <summary>Place search (Nominatim API).</summary>
        public string SearchServer = "https://nominatim.openstreetmap.org/search";

        /// <summary>The choices of the last new game, offered again.</summary>
        public GameSetup LastSetup = new GameSetup();

        /// <summary>Last real place picked: latitude, longitude, width and length in metres.</summary>
        public double LastLatitude = 38.7223;
        public double LastLongitude = -9.1393;
        public float LastWidth = 12_000f;
        public float LastLength = 8_000f;
        public float LastCellSize = 8f;

        static UserSettings s_Current;

        /// <summary>Raised after <see cref="ShowCheats"/> changes.</summary>
        public static event Action CheatsVisibilityChanged;

        public void SetShowCheats(bool shown)
        {
            if (ShowCheats == shown)
            {
                return;
            }

            ShowCheats = shown;
            Save();
            CheatsVisibilityChanged?.Invoke();
        }

        public static UserSettings Current => s_Current ??= Load();

        public static string Path => System.IO.Path.Combine(Application.persistentDataPath, FileName);

        public bool IsAdvisorMuted(NotificationArea area) => Array.IndexOf(MutedAdvisors, area) >= 0;

        public void SetAdvisorMuted(NotificationArea area, bool muted)
        {
            bool now = IsAdvisorMuted(area);
            if (muted == now)
            {
                return;
            }

            var list = new System.Collections.Generic.List<NotificationArea>(MutedAdvisors);
            if (muted) list.Add(area);
            else list.Remove(area);
            MutedAdvisors = list.ToArray();
        }

        /// <summary>The advisors (Simulation) ask the current settings which areas are muted.</summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void InstallAdvisorMutes() =>
            OpenSkylines.Simulation.Advisors.AdvisorSystem.IsMuted = area => Current.IsAdvisorMuted(area);

        /// <summary>Settings from before en-GB was the base ("en", "pt") are read as today's codes.</summary>
        public static string NormaliseLanguage(string code)
        {
            string n = LanguageCode.Normalise(code);
            return n.Length == 0 || n == "en" ? Translations.English : n;
        }

        public static UserSettings Load()
        {
            var settings = new UserSettings();
            try
            {
                if (File.Exists(Path))
                {
                    JsonUtility.FromJsonOverwrite(File.ReadAllText(Path), settings);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"OpenSkylines: could not read {Path}, using defaults ({e.Message})");
            }

            settings.Language = NormaliseLanguage(settings.Language);
            settings.LastSetup ??= new GameSetup();
            settings.MutedAdvisors ??= Array.Empty<NotificationArea>();
            settings.ExcludedMusic ??= Array.Empty<string>();
            if (!Enum.IsDefined(typeof(MusicSource), settings.MusicSource)) settings.MusicSource = MusicSource.Game;
            return settings;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Application.persistentDataPath);
                File.WriteAllText(Path, JsonUtility.ToJson(this, true));
            }
            catch (Exception e)
            {
                Debug.LogWarning($"OpenSkylines: could not save settings to {Path} ({e.Message})");
            }
        }

        /// <summary>The game's own translation files.</summary>
        public static string ShippedLanguagesFolder => System.IO.Path.Combine(Application.streamingAssetsPath, "Languages");

        /// <summary>The player's community translation files; they win over every other source.</summary>
        public static string CommunityLanguagesFolder => System.IO.Path.Combine(Application.persistentDataPath, "Languages");

        /// <summary>Folders searched for translation files: shipped first, then the player's own (which win).</summary>
        public static string[] LanguageFolders => new[] { ShippedLanguagesFolder, CommunityLanguagesFolder };

        /// <summary>
        /// Where translations come from, weakest first: the game's own files,
        /// the loaded packages' <c>languages/</c> files, the player's community files.
        /// </summary>
        public static List<TranslationSource> LanguageSources
        {
            get
            {
                var sources = new List<TranslationSource> { TranslationSource.Folder(ShippedLanguagesFolder) };
                sources.AddRange(PackageLanguages.Sources);
                sources.Add(TranslationSource.Folder(CommunityLanguagesFolder));
                return sources;
            }
        }

        /// <summary>Loads the chosen language again from every source (after packages change, or a file was added).</summary>
        public void ReloadLanguage()
        {
            var warnings = new List<string>();
            Translations.Load(Language, LanguageSources, warnings);
            foreach (string w in warnings)
            {
                Debug.LogWarning("OpenSkylines: " + w);
            }
        }

        /// <summary>
        /// Puts the language, units and UI size in force; with
        /// <paramref name="window"/>, the full-screen choice too (left alone at
        /// start-up, so the player's own -screen-fullscreen switch wins).
        /// </summary>
        public void Apply(bool window = false)
        {
            if (Translations.Language != Language)
            {
                ReloadLanguage();
            }

            DisplayUnits.System = Units;
            Ui.ApplyScale(UiScale);
            Ui.ApplyKeyHints(ShowKeyHints);
            if (window && !Application.isEditor)
            {
                FullScreenMode mode = Fullscreen ? FullScreenMode.FullScreenWindow : FullScreenMode.Windowed;
                if (Fullscreen && ResolutionWidth > 0 && ResolutionHeight > 0)
                {
                    Screen.SetResolution(ResolutionWidth, ResolutionHeight, mode);
                }
                else if (Fullscreen)
                {
                    Resolution native = Screen.currentResolution;
                    Screen.SetResolution(native.width, native.height, mode);
                }
                else
                {
                    Screen.fullScreenMode = mode;
                }
            }

            GraphicsOptions.Apply(this);

            GameAudio.Master = MasterVolume;
            GameAudio.SetVolume(AudioChannel.Effects, EffectsVolume);
            GameAudio.SetVolume(AudioChannel.Ambience, AmbienceVolume);
            GameAudio.SetVolume(AudioChannel.Interface, InterfaceVolume);
            GameAudio.SetVolume(AudioChannel.Music, MusicVolume);
            GameAudio.MuteInBackground = MuteInBackground;
            MusicPlayer.Enabled = MusicEnabled;
            MusicPlayer.Shuffle = MusicShuffle;
            SystemMedia.Source = MusicSource;
            MusicPlayer.Excluded.Clear();
            MusicPlayer.Excluded.UnionWith(ExcludedMusic ?? Array.Empty<string>());
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Current = null;
            CheatsVisibilityChanged = null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void ApplyAtStart()
        {
            Current.Apply();
            _ = MusicPlayer.Instance;
        }
    }
}
