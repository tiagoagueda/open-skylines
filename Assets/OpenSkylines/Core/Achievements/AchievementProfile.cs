using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using OpenSkylines.Core.Modding;

namespace OpenSkylines.Core.Achievements
{
    /// <summary>When an achievement was unlocked: the real date and the game's calendar date.</summary>
    public readonly struct AchievementUnlock
    {
        public readonly string FullId;

        /// <summary>Real time, UTC.</summary>
        public readonly DateTime UnlockedUtc;

        /// <summary>The game's calendar time when it unlocked (see <see cref="Calendar.GameCalendar"/>).</summary>
        public readonly long CalendarMs;

        public AchievementUnlock(string fullId, DateTime unlockedUtc, long calendarMs)
        {
            FullId = fullId;
            UnlockedUtc = unlockedUtc;
            CalendarMs = calendarMs;
        }
    }

    /// <summary>
    /// The achievements this player has unlocked, kept in the player's own
    /// data folder (<see cref="DefaultPath"/>), never in a save: they belong to
    /// the player across every game. Written in the same TOML the packages use:
    /// <code>
    /// ["core.achievements/first-thousand"]
    /// unlocked = "2026-11-27T10:15:00Z"
    /// calendar_ms = 1767247200000
    /// </code>
    /// Once unlocked, an achievement stays unlocked. Main thread.
    /// </summary>
    public sealed class AchievementProfile
    {
        public const string FileName = "achievements.toml";

        readonly Dictionary<string, AchievementUnlock> m_Unlocked = new Dictionary<string, AchievementUnlock>(StringComparer.Ordinal);

        /// <summary>Where the profile is read from and saved to; null keeps it in memory only (tests).</summary>
        public string Path { get; }

        public AchievementProfile(string path = null)
        {
            Path = path;
        }

        /// <summary>The player's profile file in the game's persistent data folder.</summary>
        public static string DefaultPath => System.IO.Path.Combine(UnityEngine.Application.persistentDataPath, FileName);

        static AchievementProfile s_Local;

        /// <summary>The local player's profile, read from <see cref="DefaultPath"/> the first time it is asked for.</summary>
        public static AchievementProfile Local
        {
            get
            {
                if (s_Local == null)
                {
                    var errors = new List<string>();
                    s_Local = Load(DefaultPath, errors);
                    foreach (string e in errors)
                    {
                        LoadWarnings.Add(e);
                    }
                }

                return s_Local;
            }
            set => s_Local = value;
        }

        /// <summary>Problems met reading <see cref="Local"/>, for the log.</summary>
        public static List<string> LoadWarnings { get; } = new List<string>();

        /// <summary>Raised after an achievement is unlocked, with its record.</summary>
        public event Action<AchievementUnlock> Unlocked;

        public int Count => m_Unlocked.Count;

        public IEnumerable<AchievementUnlock> All => m_Unlocked.Values.OrderBy(u => u.UnlockedUtc).ThenBy(u => u.FullId, StringComparer.Ordinal);

        public bool IsUnlocked(string fullId) => fullId != null && m_Unlocked.ContainsKey(fullId);

        public bool TryGet(string fullId, out AchievementUnlock unlock) => m_Unlocked.TryGetValue(fullId ?? string.Empty, out unlock);

        /// <summary>
        /// Records an unlock. Returns false, changing nothing, when it was
        /// already unlocked. Does not save; see <see cref="Save"/>.
        /// </summary>
        public bool Unlock(string fullId, DateTime unlockedUtc, long calendarMs)
        {
            if (string.IsNullOrEmpty(fullId) || m_Unlocked.ContainsKey(fullId))
            {
                return false;
            }

            var unlock = new AchievementUnlock(fullId, unlockedUtc.ToUniversalTime(), calendarMs);
            m_Unlocked[fullId] = unlock;
            Unlocked?.Invoke(unlock);
            return true;
        }

        public string ToToml()
        {
            var w = new TomlWriter();
            w.Comment("Achievements this player has unlocked. Written by the game; see docs/ACHIEVEMENTS.md.");
            foreach (AchievementUnlock u in All)
            {
                w.Table(u.FullId)
                    .Set("unlocked", u.UnlockedUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture))
                    .Set("calendar_ms", u.CalendarMs);
            }

            return w.ToString();
        }

        /// <summary>Reads a profile's text. Entries that cannot be read are reported and skipped.</summary>
        public static AchievementProfile Parse(string tomlText, string path = null, List<string> errors = null)
        {
            var profile = new AchievementProfile(path);
            Dictionary<string, object> toml;
            try
            {
                toml = TomlLite.Parse(tomlText);
            }
            catch (TomlLite.ParseException e)
            {
                errors?.Add($"{FileName}: {e.Message}");
                return profile;
            }

            foreach (KeyValuePair<string, object> entry in toml)
            {
                if (!(entry.Value is Dictionary<string, object> table))
                {
                    continue;
                }

                DateTime utc = DateTime.MinValue;
                if (table.TryGetValue("unlocked", out object when) && when is string text
                    && DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime parsed))
                {
                    utc = DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
                }
                else
                {
                    errors?.Add($"{FileName}: [{entry.Key}] has no readable \"unlocked\" date; kept as unlocked");
                }

                long calendarMs = table.TryGetValue("calendar_ms", out object ms) && ms is long l ? l : 0;
                profile.m_Unlocked[entry.Key] = new AchievementUnlock(entry.Key, utc, calendarMs);
            }

            return profile;
        }

        /// <summary>
        /// Reads the profile at <paramref name="path"/>; a missing file is an
        /// empty profile. A file that cannot be read is kept beside it as
        /// <c>.bad</c> so saving over it loses nothing.
        /// </summary>
        public static AchievementProfile Load(string path, List<string> errors = null)
        {
            if (path == null || !File.Exists(path))
            {
                return new AchievementProfile(path);
            }

            var problems = new List<string>();
            AchievementProfile profile;
            try
            {
                profile = Parse(File.ReadAllText(path), path, problems);
            }
            catch (IOException e)
            {
                problems.Add($"{FileName}: {e.Message}");
                profile = new AchievementProfile(path);
            }

            if (problems.Count > 0)
            {
                try
                {
                    File.Copy(path, path + ".bad", true);
                }
                catch (IOException)
                {
                }

                errors?.AddRange(problems);
            }

            return profile;
        }

        /// <summary>Writes the profile to <see cref="Path"/> (a temporary file first, then swapped in). Does nothing without a path.</summary>
        public void Save()
        {
            if (string.IsNullOrEmpty(Path))
            {
                return;
            }

            string folder = System.IO.Path.GetDirectoryName(Path);
            if (!string.IsNullOrEmpty(folder))
            {
                Directory.CreateDirectory(folder);
            }

            string temp = Path + ".tmp";
            File.WriteAllText(temp, ToToml());
            if (File.Exists(Path))
            {
                File.Replace(temp, Path, null);
            }
            else
            {
                File.Move(temp, Path);
            }
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Local = null;
            LoadWarnings.Clear();
        }
    }
}
