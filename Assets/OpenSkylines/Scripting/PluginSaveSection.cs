using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Saving;

namespace OpenSkylines.Scripting
{
    /// <summary>
    /// What the game remembers about its Lua plugins (issue #512): for each
    /// whose hooks and event handlers ran over their budget, how many times
    /// in a row (<see cref="Plugin.BudgetFailures"/>) and whether they are
    /// off (<see cref="Plugin.HandlersOff"/>), so a loaded game and a
    /// multiplayer joiner call the same handlers as the game played on.
    /// Plugins keep no state of their own otherwise. Read after the
    /// packages, so the plugins are loaded; an entry for a plugin the game
    /// no longer has is dropped. A save without the section turns nothing off.
    /// </summary>
    [SaveSection]
    public sealed class PluginSaveSection : SaveSection
    {
        /// <summary>Entries a save may hold; more is a broken file.</summary>
        public const int MaxEntries = 4096;

        public override string Id => "plugins";

        public override int Version => 1;

        public override void Write(SaveWriter w) => WriteTo(w.Out, Plugins.Loaded);

        public override void Read(SaveReader r) => Apply(ReadFrom(r.In), Plugins.Loaded);

        public override void ReadMissing(SaveReader r) => Apply(new List<(string, int, bool)>(), Plugins.Loaded);

        /// <summary>Writes the plugins with a failure or off, by full id (ordinal order).</summary>
        public static void WriteTo(BinaryWriter o, IReadOnlyList<Plugin> plugins)
        {
            var entries = new List<Plugin>();
            foreach (Plugin p in plugins)
            {
                if (p.BudgetFailures > 0 || p.HandlersOff) entries.Add(p);
            }

            entries.Sort((a, b) => string.CompareOrdinal(a.FullId, b.FullId));
            o.Write(entries.Count);
            foreach (Plugin p in entries)
            {
                o.Write(p.FullId);
                o.Write(p.BudgetFailures);
                o.Write(p.HandlersOff);
            }
        }

        /// <summary>Reads what <see cref="WriteTo"/> wrote; throws <see cref="InvalidDataException"/> on a count out of range.</summary>
        public static List<(string id, int failures, bool off)> ReadFrom(BinaryReader i)
        {
            int count = i.ReadInt32();
            if (count < 0 || count > MaxEntries)
            {
                throw new InvalidDataException($"plugins: {count} entries (at most {MaxEntries})");
            }

            var entries = new List<(string, int, bool)>(count);
            for (int k = 0; k < count; k++)
            {
                string id = i.ReadString();
                int failures = i.ReadInt32();
                bool off = i.ReadBoolean();
                entries.Add((id, Math.Max(0, Math.Min(failures, Plugin.MaxBudgetFailures)), off));
            }

            return entries;
        }

        /// <summary>Sets each loaded plugin's count and switch from the entries; plugins not named start clean.</summary>
        public static void Apply(List<(string id, int failures, bool off)> entries, IReadOnlyList<Plugin> plugins)
        {
            var byId = new Dictionary<string, (int failures, bool off)>(StringComparer.Ordinal);
            foreach ((string id, int failures, bool off) in entries)
            {
                byId[id] = (failures, off);
            }

            foreach (Plugin p in plugins)
            {
                if (byId.TryGetValue(p.FullId, out (int failures, bool off) e))
                {
                    p.BudgetFailures = e.failures;
                    p.HandlersOff = e.off;
                }
                else
                {
                    p.BudgetFailures = 0;
                    p.HandlersOff = false;
                }
            }
        }
    }
}
