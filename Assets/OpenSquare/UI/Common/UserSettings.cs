using System;
using System.Collections.Generic;
using System.IO;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Notifications;
using OpenSquare.Core.Setup;
using OpenSquare.Presentation;
using OpenSquare.Presentation.Audio;
using OpenSquare.Presentation.Cameras;
using OpenSquare.Scripting;
using UnityEngine;

namespace OpenSquare.UI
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

        /// <summary>The camera glances at what earned an achievement and comes back (docs/ACHIEVEMENTS.md "Celebration").</summary>
        public bool AchievementCameraGlance = true;

        /// <summary>The next-goal card of a sandbox (docs/UI.md "Next-goal card").</summary>
        public bool SandboxGoalCard = true;

        /// <summary>The year in review opens when a year ends (docs/UI.md "Year in review").</summary>
        public bool YearInReview = true;

        /// <summary>The news ticker above the toolbar (docs/UI.md "News ticker").</summary>
        public bool NewsTicker = true;

        /// <summary>Areas the news ticker does not read out; the timeline still shows them (docs/UI.md "News ticker").</summary>
        public NotificationArea[] TickerMutedAreas = Array.Empty<NotificationArea>();

        /// <summary>Opening a saved city shows what happened while it was last played (docs/UI.md "Since you last played").</summary>
        public bool SinceLastPlayed = true;

        /// <summary>Accessibility: lightning glows faintly and rarely, and the camera cuts instead of flying (<see cref="MotionComfort"/>). Off by default.</summary>
        public bool ReducedMotion;

        // Camera (<see cref="CameraPreferences"/>): speeds are multiples of the normal one.
        public float CameraPanSpeed = 1f;
        public float CameraTurnSpeed = 1f;
        public float CameraZoomSpeed = 1f;
        public bool EdgeScrolling = true;
        public bool InvertTurn;
        public bool InvertTilt;
        public bool InvertZoom;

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
        /// <summary>With a tool in hand at night, a soft pool of light follows the pointer (<see cref="Presentation.Sky.NightWork"/>, issue #596). Off by default.</summary>
        public bool NightSpotlight;
        /// <summary>How much the night is lit while building (<see cref="Presentation.Sky.NightWork.LiftStrength"/>, issue #596): 0 (off) to 0.6, 0.3 by default.</summary>
        public float NightLift = Presentation.Sky.NightWork.DefaultLift;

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

        /// <summary>The tools and options pinned to the favourites bar, by id (<see cref="HudFavourites"/>).</summary>
        public string[] Favourites = Array.Empty<string>();

        /// <summary>Minutes of play (unpaused) between autosaves; 0 switches autosave off.</summary>
        public int AutosaveMinutes = 10;

        /// <summary>How many autosaves are kept; the oldest is overwritten.</summary>
        public int AutosaveSlots = 3;

        /// <summary>Multiplayer: when this machine goes out of sync, also save its state next to the desync report (docs/MULTIPLAYER.md, "Desync detection").</summary>
        public bool MultiplayerSaveOnDesync;

        // Markers over the city (UI/Markers/CityMarkers.cs).
        /// <summary>Icons over buildings with problems.</summary>
        public bool ShowProblemIcons = true;
        /// <summary>The kinds of problem whose icons are left out (<see cref="BuildingProblem"/> bits).</summary>
        public int HiddenProblems;
        /// <summary>Progress bars over building sites and road works.</summary>
        public bool ShowSiteProgress = true;
        /// <summary>A short card on the building or road under the cursor.</summary>
        public bool ShowHoverCard = true;
        /// <summary>Street names along the streets at close zoom (UI/Hud/StreetLabels.cs, issue #627).</summary>
        public bool ShowStreetNames = true;

        /// <summary>The road menu's switch: streets picked there come bare, without their starter water main and power cable (issue #638).</summary>
        public bool BareStreets;

        /// <summary>Lowest importance the notification timeline shows by default.</summary>
        public Importance TimelineMinimum = Importance.Info;

        // The auto-pause rules (issue #709): which new alerts pause the game.
        public bool PauseOnDisasterWarnings = true;
        public bool PauseOnElections = true;
        public bool PauseOnBankruptcyWarnings = true;

        /// <summary>The least important notification "run to the next notification" stops at (issue #710).</summary>
        public Importance RunUntilMinimum = Importance.Warning;

        public PauseChoices PauseChoices => new PauseChoices(PauseOnDisasterWarnings, PauseOnElections, PauseOnBankruptcyWarnings);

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
        public GameSetup LastSetup = GameSetup.ForNewGame();

        /// <summary>Last real place picked: latitude, longitude, width and length in metres.</summary>
        public double LastLatitude = 38.7223;
        public double LastLongitude = -9.1393;
        public float LastWidth = 12_000f;
        public float LastLength = 8_000f;
        public float LastCellSize = 8f;

        static UserSettings s_Current;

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

        public bool IsTickerMuted(NotificationArea area) => Array.IndexOf(TickerMutedAreas, area) >= 0;

        public void SetTickerMuted(NotificationArea area, bool muted)
        {
            if (muted == IsTickerMuted(area)) return;
            var list = new System.Collections.Generic.List<NotificationArea>(TickerMutedAreas);
            if (muted) list.Add(area);
            else list.Remove(area);
            TickerMutedAreas = list.ToArray();
        }

        /// <summary>The advisors (Simulation) ask the current settings which areas are muted.</summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void InstallAdvisorMutes() =>
            OpenSquare.Simulation.Advisors.AdvisorSystem.IsMuted = area => Current.IsAdvisorMuted(area);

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
                    string json = File.ReadAllText(Path);
                    JsonUtility.FromJsonOverwrite(json, settings);
                    // Settings from before the construction speed (#633) offer the new game's default.
                    if (settings.LastSetup != null && !json.Contains("\"" + nameof(GameSetup.ConstructionSpeed) + "\""))
                    {
                        settings.LastSetup.ConstructionSpeed = GameSetup.NewGameConstructionSpeed;
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"OpenSquare: could not read {Path}, using defaults ({e.Message})");
            }

            settings.Language = NormaliseLanguage(settings.Language);
            settings.LastSetup ??= GameSetup.ForNewGame();
            if (!ConstructionSpeeds.IsValid(settings.LastSetup.ConstructionSpeed)) settings.LastSetup.ConstructionSpeed = GameSetup.NewGameConstructionSpeed;
            // The difficulty (#645): settings from before it, or edited out of range, are brought within it.
            GameSetup last = settings.LastSetup;
            last.StartMoneyPercent = Difficulty.Clamp(last.StartMoneyPercent, Difficulty.MinStartMoney, Difficulty.MaxStartMoney);
            last.DemandPercent = Difficulty.Clamp(last.DemandPercent, Difficulty.MinDemand, Difficulty.MaxDemand);
            last.UpkeepPercent = Difficulty.Clamp(last.UpkeepPercent, Difficulty.MinUpkeep, Difficulty.MaxUpkeep);
            settings.MutedAdvisors ??= Array.Empty<NotificationArea>();
            settings.TickerMutedAreas ??= Array.Empty<NotificationArea>();
            settings.ExcludedMusic ??= Array.Empty<string>();
            settings.Favourites = HudFavourites.Clean(settings.Favourites);
            settings.CameraPanSpeed = CameraPreferences.ClampSpeed(settings.CameraPanSpeed);
            settings.CameraTurnSpeed = CameraPreferences.ClampSpeed(settings.CameraTurnSpeed);
            settings.CameraZoomSpeed = CameraPreferences.ClampSpeed(settings.CameraZoomSpeed);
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
                Debug.LogWarning($"OpenSquare: could not save settings to {Path} ({e.Message})");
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
        /// the packages' <c>languages/</c> files (the game's, then the other
        /// installed ones, <see cref="PackageLanguages.Sources"/>), the player's community files.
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
                Debug.LogWarning("OpenSquare: " + w);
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
            ApplyCamera();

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

        /// <summary>Puts the camera and reduced-motion choices in force.</summary>
        public void ApplyCamera()
        {
            CameraPreferences.PanSpeed = CameraPanSpeed;
            CameraPreferences.TurnSpeed = CameraTurnSpeed;
            CameraPreferences.ZoomSpeed = CameraZoomSpeed;
            CameraPreferences.EdgeScroll = EdgeScrolling;
            CameraPreferences.InvertTurn = InvertTurn;
            CameraPreferences.InvertTilt = InvertTilt;
            CameraPreferences.InvertZoom = InvertZoom;
            MotionComfort.Reduced = ReducedMotion;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Current = null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void ApplyAtStart()
        {
            // Installed packages bring their own translations (#821): load the language again when they change.
            PackageLanguages.Changed += () => s_Current?.ReloadLanguage();
            Current.Apply();
            _ = MusicPlayer.Instance;
        }
    }
}
