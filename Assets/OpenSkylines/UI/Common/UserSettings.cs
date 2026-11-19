using System;
using System.IO;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Setup;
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

        public string Language = Translations.English;
        public UnitSystem Units = UnitSystem.Metric;
        public float UiScale = 1f;
        public bool Fullscreen = true;

        /// <summary>Lowest importance the notification timeline shows by default.</summary>
        public Importance TimelineMinimum = Importance.Info;

        /// <summary>Advisors that are switched off, by area. Read by the advisor system once it exists.</summary>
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

            settings.LastSetup ??= new GameSetup();
            settings.MutedAdvisors ??= Array.Empty<NotificationArea>();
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

        /// <summary>Folders searched for translation files: shipped first, then the player's own (which win).</summary>
        public static string[] LanguageFolders => new[]
        {
            System.IO.Path.Combine(Application.streamingAssetsPath, "Languages"),
            System.IO.Path.Combine(Application.persistentDataPath, "Languages"),
        };

        /// <summary>
        /// Puts the language, units and UI size in force; with
        /// <paramref name="window"/>, the full-screen choice too (left alone at
        /// start-up, so the player's own -screen-fullscreen switch wins).
        /// </summary>
        public void Apply(bool window = false)
        {
            if (Translations.Language != Language)
            {
                Translations.Load(Language, LanguageFolders);
            }

            DisplayUnits.System = Units;
            Ui.ApplyScale(UiScale);
            if (window && !Application.isEditor && Screen.fullScreen != Fullscreen)
            {
                Screen.fullScreenMode = Fullscreen ? FullScreenMode.FullScreenWindow : FullScreenMode.Windowed;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => s_Current = null;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void ApplyAtStart() => Current.Apply();
    }
}
