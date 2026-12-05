using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using OpenSquare.Core.Modding;

namespace OpenSquare.Core.Saving
{
    /// <summary>One save file as the load page knows it: its header, read without the world.</summary>
    public sealed class SaveListing
    {
        public string Path;
        public SaveHeader Header;
        public int FormatVersion;

        /// <summary>The city it belongs to (<see cref="CitySaves.CityIdOf"/>).</summary>
        public string CityId;

        /// <summary>True for an earlier version kept in the history folder.</summary>
        public bool Earlier;

        public bool NeedsNewerGame => FormatVersion > SaveFile.CurrentFormatVersion;
    }

    /// <summary>One city's saves, newest first.</summary>
    public sealed class CitySaveGroup
    {
        public string CityId;

        /// <summary>The city's name in the newest save (the map's in saves from before cities had their own).</summary>
        public string Name = string.Empty;

        /// <summary>Residents in the newest save that records them; -1 when none does (saves from before).</summary>
        public long Population = -1;

        /// <summary>The newest save's picture that has one (a JPEG, checked by <see cref="SaveThumbnail.IsUsable"/>), or null.</summary>
        public byte[] Thumbnail;

        public readonly List<SaveListing> Saves = new List<SaveListing>();

        /// <summary>Earlier versions: what later saves replaced.</summary>
        public readonly List<SaveListing> Earlier = new List<SaveListing>();

        public long NewestUtcTicks => Math.Max(
            Saves.Count > 0 ? Saves[0].Header.SavedUtcTicks : 0,
            Earlier.Count > 0 ? Earlier[0].Header.SavedUtcTicks : 0);
    }

    /// <summary>
    /// The picture in a save's header. A save is untrusted, so a picture is
    /// kept only when it is a small JPEG that also declares a small size: a
    /// few bytes can declare a picture that decodes to gigabytes.
    /// </summary>
    public static class SaveThumbnail
    {
        /// <summary>The size the game renders.</summary>
        public const int Width = 320, Height = 180;

        public const int MaxBytes = 96 * 1024;

        public static bool IsUsable(byte[] jpeg) =>
            jpeg != null && jpeg.Length >= 4 && jpeg.Length <= MaxBytes && jpeg[0] == 0xFF && jpeg[1] == 0xD8 &&
            ModThumbnail.TryReadSize(jpeg, out int w, out int h) &&
            w <= ModThumbnail.MaxWidth && h <= ModThumbnail.MaxHeight;
    }

    /// <summary>
    /// Which city a save belongs to, the files of a city's autosave and
    /// quicksave slots, the earlier versions kept when a save is replaced, and
    /// the saves grouped by city (docs/SAVES.md "Saves of a city").
    /// </summary>
    public static class CitySaves
    {
        public const string HistoryFolderName = "History";

        /// <summary>Earlier versions kept per city, of autosaves and of the other saves each.</summary>
        public const int HistoryPerKind = 5;

        /// <summary>The most bytes a city's earlier versions may take (the newest one is always kept).</summary>
        public const long HistoryBytesPerCity = 256L << 20;

        public const string QuicksaveSlot = "Quicksave";
        public const string AutosaveSlotPrefix = "Autosave ";

        const int CityIdLength = 32;
        const int ShortIdLength = 8;
        const int MaxMapNameInFileName = 40;
        const string HistoryDateFormat = "yyyyMMdd-HHmmss-fffffff";
        const string AutoSuffix = "-auto";
        const string ManualSuffix = "-manual";

        /// <summary>An id for a new city.</summary>
        public static string NewCityId() => Guid.NewGuid().ToString("N");

        /// <summary>32 lower-case hex digits: the only form accepted from a file, since the id names folders.</summary>
        public static bool IsCityId(string id)
        {
            if (id == null || id.Length != CityIdLength)
            {
                return false;
            }

            foreach (char c in id)
            {
                if (!(c >= '0' && c <= '9' || c >= 'a' && c <= 'f'))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// The city of a save. A save from before cities had ids takes one
        /// from its map's name and seed, the same for every old save of that
        /// city (two old cities on one map with one seed cannot be told apart).
        /// </summary>
        public static string CityIdOf(SaveHeader header)
        {
            if (IsCityId(header.CityId))
            {
                return header.CityId;
            }

            byte[] bytes = Encoding.UTF8.GetBytes((header.MapName ?? string.Empty) + "\n" + header.WorldSeed.ToString(CultureInfo.InvariantCulture));
            ulong first = Fnv.Hash(bytes);
            ulong second = Fnv.Add(first, bytes);
            return first.ToString("x16", CultureInfo.InvariantCulture) + second.ToString("x16", CultureInfo.InvariantCulture);
        }

        /// <summary>A title as a file name: characters a file name cannot hold are replaced.</summary>
        public static string SafeFileName(string title)
        {
            title = (title ?? string.Empty).Trim();
            var name = new StringBuilder(title.Length);
            char[] invalid = System.IO.Path.GetInvalidFileNameChars();
            foreach (char ch in title)
            {
                name.Append(Array.IndexOf(invalid, ch) >= 0 ? '_' : ch);
            }

            return name.Length == 0 ? "Save" : name.ToString();
        }

        /// <summary>
        /// The slot a title names ("Quicksave", "Autosave 2"), as the game
        /// writes it; null for any other title. Slots belong to a city.
        /// </summary>
        public static string SlotName(string title)
        {
            title = (title ?? string.Empty).Trim();
            if (string.Equals(title, QuicksaveSlot, StringComparison.OrdinalIgnoreCase))
            {
                return QuicksaveSlot;
            }

            if (title.StartsWith(AutosaveSlotPrefix, StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(title.Substring(AutosaveSlotPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n > 0)
            {
                return AutosaveSlotPrefix + n.ToString(CultureInfo.InvariantCulture);
            }

            return null;
        }

        /// <summary>
        /// The quicksave to open in a city: its own, else the quicksave from
        /// before slots belonged to cities when that one is this city's. Null
        /// when it has none.
        /// </summary>
        public static string QuickloadPath(string savesFolder, string mapName, string cityId)
        {
            string own = SlotPath(savesFolder, mapName, cityId, QuicksaveSlot);
            if (File.Exists(own))
            {
                return own;
            }

            string shared = System.IO.Path.Combine(savesFolder, QuicksaveSlot + SaveFile.Extension);
            if (!File.Exists(shared))
            {
                return null;
            }

            try
            {
                return CityIdOf(SaveFile.ReadHeader(shared, out _)) == cityId ? shared : null;
            }
            catch (Exception e) when (e is IOException || e is InvalidDataException || e is UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>
        /// The file of one of a city's slots ("Quicksave", "Autosave 2"):
        /// "map 1a2b3c4d - Quicksave.ossave". A file the city already has for
        /// the slot is found by the id, whatever the map is called now.
        /// </summary>
        public static string SlotPath(string savesFolder, string mapName, string cityId, string slot)
        {
            string ending = " " + cityId.Substring(0, ShortIdLength) + " - " + SafeFileName(slot) + SaveFile.Extension;
            string map = SafeFileName(mapName);
            if (map.Length > MaxMapNameInFileName)
            {
                int length = char.IsHighSurrogate(map[MaxMapNameInFileName - 1]) ? MaxMapNameInFileName - 1 : MaxMapNameInFileName;
                map = map.Substring(0, length).TrimEnd();
            }

            string wanted = System.IO.Path.Combine(savesFolder, map + ending);
            if (File.Exists(wanted) || !Directory.Exists(savesFolder))
            {
                return wanted;
            }

            string existing = Directory.GetFiles(savesFolder, "*" + SaveFile.Extension)
                .Where(p => p.EndsWith(ending, StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => p, StringComparer.Ordinal)
                .FirstOrDefault();
            return existing ?? wanted;
        }

        /// <summary>The slot to write next: the first without a file, else the one written longest ago.</summary>
        public static int OldestSlot(IReadOnlyList<string> slotPaths)
        {
            int oldest = 0;
            DateTime oldestTime = DateTime.MaxValue;
            for (int i = 0; i < slotPaths.Count; i++)
            {
                DateTime time = File.Exists(slotPaths[i]) ? File.GetLastWriteTimeUtc(slotPaths[i]) : DateTime.MinValue;
                if (time < oldestTime)
                {
                    oldestTime = time;
                    oldest = i;
                }
            }

            return oldest;
        }

        public static string HistoryFolder(string savesFolder, string cityId) =>
            System.IO.Path.Combine(savesFolder, HistoryFolderName, cityId);

        /// <summary>
        /// Call before replacing the save at <paramref name="path"/>: copies it
        /// into its own city's history, under the date it was saved. Returns
        /// that folder, to <see cref="Prune"/> once the new save is written;
        /// null when there is nothing to keep (no file, or one with no
        /// readable header).
        /// </summary>
        public static string KeepEarlier(string savesFolder, string path)
        {
            if (!File.Exists(path))
            {
                return null;
            }

            SaveHeader header;
            try
            {
                header = SaveFile.ReadHeader(path, out _);
            }
            catch (Exception e) when (e is IOException || e is InvalidDataException)
            {
                return null;
            }

            string folder = HistoryFolder(savesFolder, CityIdOf(header));
            Directory.CreateDirectory(folder);
            string name = header.SavedUtc.ToString(HistoryDateFormat, CultureInfo.InvariantCulture) +
                          (header.IsAutosave ? AutoSuffix : ManualSuffix) + SaveFile.Extension;
            string target = System.IO.Path.Combine(folder, name);
            string temp = target + ".tmp";
            using (FileStream from = File.OpenRead(path))
            using (FileStream to = File.Create(temp))
            {
                from.CopyTo(to);
                to.Flush(true);
            }

            SaveFile.ReplaceAtomically(temp, target);
            return folder;
        }

        /// <summary>
        /// Deletes the oldest earlier versions in a city's history folder:
        /// more than <paramref name="perKind"/> autosaves or other saves, then
        /// whatever goes past <paramref name="maxBytes"/> (never the newest).
        /// Only files named as <see cref="KeepEarlier"/> names them are touched,
        /// and never <paramref name="spare"/> (a version about to be opened).
        /// </summary>
        public static void Prune(string folder, int perKind = HistoryPerKind, long maxBytes = HistoryBytesPerCity, string spare = null)
        {
            if (folder == null || !Directory.Exists(folder))
            {
                return;
            }

            // The names start with the date, so their order is the order they were saved in.
            List<string> kept = Directory.GetFiles(folder, "*" + SaveFile.Extension)
                .Where(IsHistoryName)
                .OrderByDescending(p => System.IO.Path.GetFileName(p), StringComparer.Ordinal)
                .ToList();
            int autos = 0, manuals = 0;
            long bytes = 0;
            bool first = true;
            foreach (string path in kept)
            {
                bool auto = path.EndsWith(AutoSuffix + SaveFile.Extension, StringComparison.Ordinal);
                int count = auto ? ++autos : ++manuals;
                long size = new FileInfo(path).Length;
                if (!first && (count > perKind || bytes + size > maxBytes) &&
                    (spare == null || System.IO.Path.GetFullPath(path) != System.IO.Path.GetFullPath(spare)))
                {
                    File.Delete(path);
                    continue;
                }

                bytes += size;
                first = false;
            }
        }

        static bool IsHistoryName(string path)
        {
            string name = System.IO.Path.GetFileName(path);
            if (name.Length <= HistoryDateFormat.Length ||
                !DateTime.TryParseExact(name.Substring(0, HistoryDateFormat.Length), HistoryDateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            {
                return false;
            }

            string rest = name.Substring(HistoryDateFormat.Length);
            return rest == AutoSuffix + SaveFile.Extension || rest == ManualSuffix + SaveFile.Extension;
        }

        /// <summary>
        /// The saves in the saves folder, newest first, and with
        /// <paramref name="withEarlier"/> every city's earlier versions after
        /// them in the same order. Only headers are read; a file whose header
        /// cannot be read is left out and reported to <paramref name="skipped"/>.
        /// </summary>
        public static List<SaveListing> Scan(string savesFolder, bool withEarlier, Action<string, Exception> skipped = null)
        {
            var listings = new List<SaveListing>();
            if (!Directory.Exists(savesFolder))
            {
                return listings;
            }

            ScanFolder(savesFolder, false, listings, skipped);
            string history = System.IO.Path.Combine(savesFolder, HistoryFolderName);
            if (withEarlier && Directory.Exists(history))
            {
                foreach (string city in Directory.GetDirectories(history))
                {
                    ScanFolder(city, true, listings, skipped);
                }
            }

            return listings.OrderBy(l => l.Earlier).ThenByDescending(l => l.Header.SavedUtcTicks).ToList();
        }

        static void ScanFolder(string folder, bool earlier, List<SaveListing> into, Action<string, Exception> skipped)
        {
            foreach (string path in Directory.GetFiles(folder, "*" + SaveFile.Extension))
            {
                try
                {
                    SaveHeader header = SaveFile.ReadHeader(path, out int format);
                    into.Add(new SaveListing { Path = path, Header = header, FormatVersion = format, CityId = CityIdOf(header), Earlier = earlier });
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    skipped?.Invoke(path, e);
                }
            }
        }

        /// <summary>
        /// Deletes all of a city's saves (#828): its saves in the saves folder
        /// and its earlier versions, then its history folder if that is left
        /// empty. Only save files are touched; a file that cannot be read or
        /// deleted is reported to <paramref name="failed"/> and the rest go on.
        /// Returns how many were deleted.
        /// </summary>
        public static int DeleteCity(string savesFolder, string cityId, Action<string, Exception> failed = null)
        {
            if (!IsCityId(cityId) || !Directory.Exists(savesFolder))
            {
                return 0;
            }

            int deleted = 0;
            void Delete(string path)
            {
                try
                {
                    File.Delete(path);
                    deleted++;
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    failed?.Invoke(path, e);
                }
            }

            var current = new List<SaveListing>();
            ScanFolder(savesFolder, false, current, failed);
            foreach (SaveListing l in current)
            {
                if (l.CityId == cityId) Delete(l.Path);
            }

            string history = HistoryFolder(savesFolder, cityId);
            if (Directory.Exists(history))
            {
                foreach (string path in Directory.GetFiles(history, "*" + SaveFile.Extension))
                {
                    Delete(path);
                }

                try
                {
                    if (!Directory.EnumerateFileSystemEntries(history).Any()) Directory.Delete(history);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    failed?.Invoke(history, e);
                }
            }

            return deleted;
        }

        /// <summary>The save to go on with: the newest current one this build can read, or null.</summary>
        public static SaveListing Newest(IEnumerable<SaveListing> listings) => listings
            .Where(l => !l.Earlier && !l.NeedsNewerGame)
            .OrderByDescending(l => l.Header.SavedUtcTicks)
            .FirstOrDefault();

        /// <summary>
        /// The file of the groups' names (issue #797): one line a city, the id,
        /// a tab, the name. A group's name in the load page is this one when it
        /// has been renamed, else the city's name in its newest save.
        /// </summary>
        public const string NamesFileName = "city-names.txt";

        /// <summary>The longest name a group can be given, in letters.</summary>
        public const int MaxGroupNameChars = 100;

        /// <summary>A group's name as typed: trimmed, without control characters, at most <see cref="MaxGroupNameChars"/>; null when that leaves none.</summary>
        public static string CleanGroupName(string name)
        {
            name = (name ?? string.Empty).Trim();
            if (name.Length == 0 || name.Any(char.IsControl)) return null;
            return name.Length <= MaxGroupNameChars ? name : name.Substring(0, MaxGroupNameChars).TrimEnd();
        }

        /// <summary>The renamed groups by city id (an unreadable file counts as none).</summary>
        public static Dictionary<string, string> ReadNames(string savesFolder)
        {
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            string path = System.IO.Path.Combine(savesFolder, NamesFileName);
            if (!File.Exists(path)) return names;
            try
            {
                foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
                {
                    int tab = line.IndexOf('\t');
                    if (tab < 0 || !IsCityId(line.Substring(0, tab))) continue;
                    string name = CleanGroupName(line.Substring(tab + 1));
                    if (name != null) names[line.Substring(0, tab)] = name;
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return new Dictionary<string, string>(StringComparer.Ordinal);
            }

            return names;
        }

        /// <summary>
        /// Gives a city's group a name (issue #797), or takes its name back
        /// with null or an empty name (the city's own again). Returns the name
        /// kept, or null when it was taken back. The saves themselves do not change.
        /// </summary>
        public static string RenameGroup(string savesFolder, string cityId, string name)
        {
            if (!IsCityId(cityId)) throw new ArgumentException("not a city id", nameof(cityId));
            string kept = CleanGroupName(name);
            Directory.CreateDirectory(savesFolder);
            Dictionary<string, string> names = ReadNames(savesFolder);
            if (kept == null) names.Remove(cityId);
            else names[cityId] = kept;

            string path = System.IO.Path.Combine(savesFolder, NamesFileName);
            string temp = path + ".tmp";
            File.WriteAllLines(temp, names.Select(p => p.Key + "\t" + p.Value), Encoding.UTF8);
            SaveFile.ReplaceAtomically(temp, path);
            return kept;
        }

        /// <summary>
        /// Deletes every save of a city in the folder: its saves and its earlier
        /// versions, then its history folder when that is empty, and its name.
        /// <paramref name="delete"/> removes one file and says whether it did;
        /// returns how many could not be removed (the rest are gone).
        /// </summary>
        public static int DeleteCity(string savesFolder, string cityId, Func<string, bool> delete)
        {
            int failed = 0;
            foreach (SaveListing listing in Scan(savesFolder, withEarlier: true).Where(l => l.CityId == cityId).ToList())
            {
                if (!delete(listing.Path)) failed++;
            }

            string history = HistoryFolder(savesFolder, cityId);
            if (Directory.Exists(history) && Directory.GetFileSystemEntries(history).Length == 0)
            {
                Directory.Delete(history);
            }

            if (failed == 0) RenameGroup(savesFolder, cityId, null);
            return failed;
        }

        /// <summary>The saves by city, the city saved last first, each city's saves newest first.</summary>
        public static List<CitySaveGroup> Group(IEnumerable<SaveListing> listings, IReadOnlyDictionary<string, string> names = null)
        {
            var byCity = new Dictionary<string, CitySaveGroup>();
            foreach (SaveListing l in listings.OrderByDescending(x => x.Header.SavedUtcTicks))
            {
                if (!byCity.TryGetValue(l.CityId, out CitySaveGroup group))
                {
                    group = new CitySaveGroup { CityId = l.CityId, Name = names != null && names.TryGetValue(l.CityId, out string renamed) ? renamed : l.Header.CityOrMapName };
                    byCity.Add(l.CityId, group);
                }

                (l.Earlier ? group.Earlier : group.Saves).Add(l);
            }

            foreach (CitySaveGroup group in byCity.Values)
            {
                foreach (SaveListing l in group.Saves.Concat(group.Earlier).OrderByDescending(x => x.Header.SavedUtcTicks))
                {
                    if (group.Population < 0) group.Population = l.Header.Population;
                    if (group.Thumbnail == null) group.Thumbnail = l.Header.Thumbnail;
                }
            }

            return byCity.Values.OrderByDescending(g => g.NewestUtcTicks).ToList();
        }
    }
}
