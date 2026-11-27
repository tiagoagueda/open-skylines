using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Scripting;
using Unity.Entities;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Saved games on disk: writing the running city to a <c>.ossave</c> file,
    /// listing them for the load page, and opening one (through
    /// <see cref="GameFlow.LoadGame"/>). The format itself is in
    /// <c>Core/Saving</c> and docs/SAVES.md.
    /// </summary>
    public static class SaveGames
    {
        public const string QuicksaveTitle = "Quicksave";
        public const string AutosavePrefix = "Autosave ";

        public static string Folder => GameCatalog.SavesFolder;

        /// <summary>
        /// Builds a save of the running city: the header (packages, ruleset,
        /// date) and every section's chunk. Call between ticks, on the main thread.
        /// </summary>
        public static SaveFile Capture(EntityManager em, string title, bool autosave, List<string> warnings)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            SimClock clock = query.TryGetSingleton(out SimClock c) ? c : default;
            var file = new SaveFile
            {
                Header = new SaveHeader
                {
                    GameVersion = GameVersion.Current.ToString(),
                    SavedUtcTicks = DateTime.UtcNow.Ticks,
                    Title = title,
                    MapName = MapSession.Name ?? string.Empty,
                    Tick = clock.Tick,
                    CalendarMs = clock.CalendarMs,
                    WorldSeed = clock.WorldSeed,
                    ModSet = GameContent.Loaded?.ToRecord().Serialise() ?? string.Empty,
                    RulesetId = Rules.Current?.FullId ?? string.Empty,
                    RulesetImposed = Rules.ImposedByScenario,
                    IsAutosave = autosave,
                },
            };
            file.Chunks = WorldSaver.Capture(em, SaveRegistry.Sections, warnings);
            return file;
        }

        /// <summary>Saves the running city under <paramref name="title"/>. Returns the file's path, or null with errors.</summary>
        public static string Save(string title, List<string> errors, bool autosave = false)
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated || !MapSession.HasMap)
            {
                errors.Add(Translations.T("There is no city to save."));
                return null;
            }

            title = string.IsNullOrWhiteSpace(title) ? DefaultTitle() : title.Trim();
            try
            {
                var warnings = new List<string>();
                SaveFile file = Capture(world.EntityManager, title, autosave, warnings);
                string path = PathFor(title);
                file.WriteFile(path);
                MarkSaved();
                foreach (string w in warnings)
                {
                    Debug.LogWarning("OpenSkylines: " + w);
                }

                return path;
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                errors.Add(Translations.T("Could not save: {0}", e.Message));
                return null;
            }
        }

        static ulong? s_SavedTick;
        static int s_SavedCommands;
        static bool s_UnsavedOnReopen;

        /// <summary>
        /// Makes the next <see cref="MarkSaved"/> (the one a city's opening
        /// makes) leave the city unsaved: for a city reopened from memory that
        /// had changes not yet saved to a file.
        /// </summary>
        public static void StayUnsavedOnReopen() => s_UnsavedOnReopen = true;

        /// <summary>
        /// Remembers the running city as it is now as saved: after every save
        /// (autosaves too) and when a city opens, so leaving it only asks to
        /// save when something happened since.
        /// </summary>
        public static void MarkSaved()
        {
            if (s_UnsavedOnReopen)
            {
                // A city put back from memory (the before and after comparison) is as unsaved as it was before.
                s_UnsavedOnReopen = false;
                s_SavedTick = null;
                return;
            }

            s_SavedTick = CurrentTick();
            s_SavedCommands = CommandQueue.History.Count;
        }

        /// <summary>
        /// True when the running city has played on (its tick moved) or taken a
        /// command since it was last saved or opened. Cheap: no hashing.
        /// </summary>
        public static bool HasUnsavedChanges
        {
            get
            {
                if (!MapSession.HasMap)
                {
                    return false;
                }

                return s_SavedTick == null || CurrentTick() != s_SavedTick ||
                       CommandQueue.History.Count != s_SavedCommands || CommandQueue.PendingCount > 0;
            }
        }

        static ulong CurrentTick()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return 0;
            }

            using EntityQuery query = world.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            return query.TryGetSingleton(out SimClock clock) ? clock.Tick : 0;
        }

        /// <summary>The file a save with this title goes to (characters a file name cannot hold are replaced).</summary>
        public static string PathFor(string title)
        {
            var name = new StringBuilder(title.Length);
            char[] invalid = Path.GetInvalidFileNameChars();
            foreach (char ch in title.Trim())
            {
                name.Append(Array.IndexOf(invalid, ch) >= 0 ? '_' : ch);
            }

            string file = name.Length == 0 ? "Save" : name.ToString();
            return Path.Combine(Folder, file + SaveFile.Extension);
        }

        /// <summary>"Map name, 3 March 2027".</summary>
        public static string DefaultTitle()
        {
            string map = MapSession.Name ?? Translations.T("City");
            World world = World.DefaultGameObjectInjectionWorld;
            if (world != null && world.IsCreated)
            {
                using EntityQuery query = world.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
                if (query.TryGetSingleton(out SimClock clock))
                {
                    CalendarDate d = clock.Date;
                    return $"{map} {d.Year:0000}-{d.Month:00}-{d.Day:00}";
                }
            }

            return map;
        }

        /// <summary>Saves in the oldest of the autosave slots.</summary>
        public static string Autosave(List<string> errors, int slots)
        {
            slots = Math.Max(1, slots);
            int oldest = 1;
            DateTime oldestTime = DateTime.MaxValue;
            for (int i = 1; i <= slots; i++)
            {
                string path = PathFor(AutosavePrefix + i);
                DateTime time = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
                if (time < oldestTime)
                {
                    oldestTime = time;
                    oldest = i;
                }
            }

            return Save(AutosavePrefix + oldest, errors, autosave: true);
        }

        /// <summary>Saved games in the saves folder, newest first.</summary>
        public static List<GameEntry> List()
        {
            var entries = new List<GameEntry>();
            if (!Directory.Exists(Folder))
            {
                return entries;
            }

            foreach (string path in Directory.GetFiles(Folder, "*" + SaveFile.Extension))
            {
                try
                {
                    SaveHeader header = SaveFile.ReadHeader(path, out int format);
                    string detail = $"{header.MapName} · {GameDates.Day(header.CalendarMs)}";
                    if (format > SaveFile.CurrentFormatVersion)
                    {
                        detail += " · " + Translations.T("needs a newer version of the game");
                    }

                    entries.Add(new GameEntry
                    {
                        Title = header.Title,
                        Detail = detail,
                        Path = path,
                        Modified = header.SavedUtc.ToLocalTime(),
                    });
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"OpenSkylines: skipping save {path} ({e.Message})");
                }
            }

            return entries.OrderByDescending(e => e.Modified).ToList();
        }

        /// <summary>Finds a save by title or file name (as typed in the console).</summary>
        public static string Find(string name)
        {
            if (File.Exists(name)) return name;
            string path = PathFor(name);
            if (File.Exists(path)) return path;
            return List().FirstOrDefault(e => string.Equals(e.Title, name, StringComparison.OrdinalIgnoreCase))?.Path;
        }

        public static bool Delete(string path)
        {
            try
            {
                File.Delete(path);
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"OpenSkylines: could not delete {path} ({e.Message})");
                return false;
            }
        }

        /// <summary>Reads a save and brings it up to this version's format. Null with a reason when it cannot.</summary>
        public static SaveFile Open(string path, List<string> errors)
        {
            try
            {
                SaveFile file = SaveFile.ReadFile(path);
                SaveMigrations.UpgradeFile(file);
                return file;
            }
            catch (Exception e) when (e is IOException || e is InvalidDataException || e is UnauthorizedAccessException)
            {
                errors.Add(e.Message);
                return null;
            }
        }

        /// <summary>The packages a save needs, as requests for exactly those versions (null: every installed package).</summary>
        public static List<ModRequest> ModRequests(SaveHeader header)
        {
            if (string.IsNullOrWhiteSpace(header.ModSet))
            {
                return null;
            }

            return ModSetRecord.Deserialise(header.ModSet).ToRequests().ToList();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            GameCatalog.ListSaves = List;
            GameCatalog.Open = (entry, errors) => GameFlow.AskThenLoadGame(entry.Path, entry.Title, errors);
            GameCatalog.Delete = Delete;
        }
    }
}
