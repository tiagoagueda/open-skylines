using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenSquare.Commands;
using OpenSquare.Core;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Modding;
using OpenSquare.Core.People;
using OpenSquare.Core.Saving;
using OpenSquare.Core.Terrain;
using OpenSquare.Presentation.Cameras;
using OpenSquare.Scripting;
using OpenSquare.Simulation.People;
using Unity.Entities;
using UnityEngine;

namespace OpenSquare.UI
{
    /// <summary>
    /// Saved games on disk: writing the running city to a <c>.ossave</c> file,
    /// listing them for the load page, and opening one (through
    /// <see cref="GameFlow.LoadGame"/>). The format itself is in
    /// <c>Core/Saving</c> and docs/SAVES.md.
    /// </summary>
    public static class SaveGames
    {
        public const string QuicksaveTitle = CitySaves.QuicksaveSlot;
        public const string AutosavePrefix = CitySaves.AutosaveSlotPrefix;

        /// <summary>The longest title or map name shown; a save from elsewhere may hold a huge one.</summary>
        const int MaxShownText = 120;

        public static string Folder => GameCatalog.SavesFolder;

        static string s_CityId;

        /// <summary>
        /// The running city's id, written in every save of it: its autosave and
        /// quicksave slots, earlier versions and place on the load page go by it.
        /// </summary>
        public static string CityId => s_CityId ?? (s_CityId = CitySaves.NewCityId());

        /// <summary>The city now running: a loaded save's (<see cref="CitySaves.CityIdOf"/>), or null for a new city.</summary>
        public static void UseCity(string cityId) => s_CityId = cityId;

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
                    CityName = Core.Setup.GameSetup.Current.CityName,
                    Tick = clock.Tick,
                    CalendarMs = clock.CalendarMs,
                    WorldSeed = clock.WorldSeed,
                    ModSet = GameContent.Loaded?.ToRecord().Serialise() ?? string.Empty,
                    RulesetId = Rules.Current?.FullId ?? string.Empty,
                    RulesetImposed = Rules.ImposedByScenario,
                    IsAutosave = autosave,
                    CityId = CityId,
                    Population = Residents(em),
                },
            };
            file.Chunks = WorldSaver.Capture(em, SaveRegistry.Sections, warnings);
            return file;
        }

        static long Residents(EntityManager em)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<PeopleSingleton>());
            return query.TryGetSingletonEntity<PeopleSingleton>(out Entity e) && em.HasComponent<PopulationStats>(e)
                ? em.GetComponentData<PopulationStats>(e).Residents
                : -1;
        }

        /// <summary>
        /// Saves the running city under <paramref name="title"/>, with its
        /// picture; a save this replaces is kept among its city's earlier
        /// versions. Returns the file's path, or null with errors.
        /// </summary>
        public static string Save(string title, List<string> errors, bool autosave = false)
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated || !MapSession.HasMap)
            {
                errors.Add(Translations.T("There is no city to save."));
                return null;
            }

            title = string.IsNullOrWhiteSpace(title) ? DefaultTitle() : title.Trim();
            title = CitySaves.SlotName(title) ?? title;
            try
            {
                var warnings = new List<string>();
                SaveFile file = Capture(world.EntityManager, title, autosave, warnings);
                file.Header.Thumbnail = Screenshots.CityThumbnail(SaveThumbnail.Width, SaveThumbnail.Height, SaveThumbnail.MaxBytes);
                string path = PathFor(title);
                string history = KeepEarlier(path);
                file.WriteFile(path);
                MarkSaved();
                PruneEarlier(history);
                foreach (string w in warnings)
                {
                    Debug.LogWarning("OpenSquare: " + w);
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

        // Keeping the earlier version must never stop the save itself.
        static string KeepEarlier(string path)
        {
            try
            {
                return CitySaves.KeepEarlier(Folder, path);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Debug.LogWarning($"OpenSquare: could not keep the earlier version of {path} ({e.Message})");
                return null;
            }
        }

        /// <summary>
        /// The save the player asked to open: saving the running city first
        /// must not prune it away when it is an earlier version.
        /// </summary>
        public static string AboutToOpen;

        static void PruneEarlier(string folder)
        {
            try
            {
                CitySaves.Prune(folder, spare: AboutToOpen);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Debug.LogWarning($"OpenSquare: could not delete old versions in {folder} ({e.Message})");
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

        /// <summary>
        /// The file a save with this title goes to (characters a file name
        /// cannot hold are replaced). With a city running, a slot's title
        /// ("Quicksave", "Autosave 2") means that city's slot.
        /// </summary>
        public static string PathFor(string title)
        {
            string slot = MapSession.HasMap ? CitySaves.SlotName(title) : null;
            return slot != null
                ? CitySaves.SlotPath(Folder, MapSession.Name, CityId, slot)
                : Path.Combine(Folder, CitySaves.SafeFileName(title) + SaveFile.Extension);
        }

        /// <summary>"Map name, 3 March 2027".</summary>
        public static string DefaultTitle()
        {
            string map = Core.Setup.GameSetup.Current.CityNameOr(MapSession.Name) ?? Translations.T("City");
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

        /// <summary>Saves in the oldest of the running city's autosave slots.</summary>
        public static string Autosave(List<string> errors, int slots)
        {
            var paths = new string[Math.Max(1, slots)];
            for (int i = 0; i < paths.Length; i++)
            {
                paths[i] = PathFor(AutosavePrefix + (i + 1));
            }

            return Save(AutosavePrefix + (CitySaves.OldestSlot(paths) + 1), errors, autosave: true);
        }

        /// <summary>The running city's quicksave (or the one from before slots were per city, if it is this city's); null when none.</summary>
        public static string QuickloadPath() => CitySaves.QuickloadPath(Folder, MapSession.Name, CityId);

        /// <summary>Saved games in the saves folder, newest first (earlier versions are not listed).</summary>
        public static List<GameEntry> List() => Entries(Scan(withEarlier: false));

        /// <summary>
        /// The save to continue with: the newest saved game of any city (an
        /// autosave or quicksave counts, an earlier version does not) that this
        /// build can read, or null when there is none. Reads headers only, and
        /// works from the main menu. Open it with <see cref="GameCatalog.Open"/>.
        /// </summary>
        public static GameEntry Newest()
        {
            SaveListing newest = CitySaves.Newest(Scan(withEarlier: false));
            return newest == null ? null : Entry(newest);
        }

        /// <summary>The saves by city for the load page, the city saved last first.</summary>
        public static List<CityEntry> Cities()
        {
            var cities = new List<CityEntry>();
            foreach (CitySaveGroup group in CitySaves.Group(Scan(withEarlier: true), CitySaves.ReadNames(Folder)))
            {
                var city = new CityEntry
                {
                    Name = Shown(group.Name),
                    CityId = group.CityId,
                    Population = group.Population,
                    Thumbnail = group.Thumbnail,
                    Saves = Entries(group.Saves),
                    Earlier = Entries(group.Earlier),
                };
                if (city.Saves.Count > 0 || city.Earlier.Count > 0)
                {
                    cities.Add(city);
                }
            }

            return cities;
        }

        static List<SaveListing> Scan(bool withEarlier)
        {
            try
            {
                return CitySaves.Scan(Folder, withEarlier, (path, e) => Debug.LogWarning($"OpenSquare: skipping save {path} ({e.Message})"));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Debug.LogWarning($"OpenSquare: could not list the saves ({e.Message})");
                return new List<SaveListing>();
            }
        }

        static List<GameEntry> Entries(List<SaveListing> listings) => listings.Select(Entry).Where(e => e != null).ToList();

        // Null for a header whose values cannot be shown (a date no calendar has).
        static GameEntry Entry(SaveListing listing)
        {
            try
            {
                SaveHeader header = listing.Header;
                string day = GameDates.Day(header.CalendarMs);
                string detail = $"{Shown(header.CityOrMapName)} · {day}";
                if (listing.NeedsNewerGame)
                {
                    detail += " · " + Translations.T("needs a newer version of the game");
                }

                return new GameEntry
                {
                    Title = Shown(header.Title),
                    Detail = detail,
                    GameDay = day,
                    Path = listing.Path,
                    Modified = header.SavedUtc.ToLocalTime(),
                };
            }
            catch (Exception e)
            {
                Debug.LogWarning($"OpenSquare: skipping save {listing.Path} ({e.Message})");
                return null;
            }
        }

        static string Shown(string text) => text.Length <= MaxShownText ? text : text.Substring(0, MaxShownText);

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
                Debug.LogWarning($"OpenSquare: could not delete {path} ({e.Message})");
                return false;
            }
        }

        /// <summary>Gives a city's group a name in the load page (issue #797); empty takes it back. False when the names file cannot be written.</summary>
        public static bool RenameCity(string cityId, string name)
        {
            try
            {
                CitySaves.RenameGroup(Folder, cityId, name);
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException)
            {
                Debug.LogWarning($"OpenSquare: could not rename the city's saves ({e.Message})");
                return false;
            }
        }

        /// <summary>Deletes all of a city's saves and earlier versions (#828); false when none could be deleted.</summary>
        public static bool DeleteCity(string cityId)
        {
            try
            {
                return CitySaves.DeleteCity(Folder, cityId, (path, e) => Debug.LogWarning($"OpenSquare: could not delete {path} ({e.Message})")) > 0;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Debug.LogWarning($"OpenSquare: could not delete the city's saves ({e.Message})");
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

        // Enter Play Mode runs without a domain reload.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_CityId = null;
            AboutToOpen = null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            GameCatalog.ListSaves = List;
            GameCatalog.ListCities = Cities;
            GameCatalog.Open = (entry, errors) => GameFlow.AskThenLoadGame(entry.Path, entry.Title, errors);
            GameCatalog.Delete = Delete;
            GameCatalog.DeleteCity = DeleteCity;
            GameCatalog.RenameCity = RenameCity;
        }
    }
}
