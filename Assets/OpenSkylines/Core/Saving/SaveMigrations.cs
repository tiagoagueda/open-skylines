using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Saving
{
    /// <summary>
    /// Upgrades old saves step by step to what this build reads.
    ///
    /// <para><b>File steps</b> change the container or move data between
    /// sections (rename a section, split one in two). Register one for every
    /// bump of <see cref="SaveFile.CurrentFormatVersion"/>: the step from N
    /// turns a version N file into a version N+1 file.</para>
    ///
    /// <para><b>Section steps</b> upgrade one section's bytes from version N to
    /// N+1, so the section itself only reads its current layout. A section may
    /// also skip them and read old layouts itself (<see cref="SaveReader.Version"/>).</para>
    ///
    /// <para>Steps are kept forever: a save from any earlier version opens.
    /// Saves from a newer version than this build are refused.</para>
    /// </summary>
    public static class SaveMigrations
    {
        public delegate void FileStep(SaveFile file);

        static readonly Dictionary<int, FileStep> s_File = new Dictionary<int, FileStep>();
        static readonly Dictionary<(string Id, int From), Func<byte[], byte[]>> s_Section = new Dictionary<(string, int), Func<byte[], byte[]>>();

        static SaveMigrations()
        {
            // The steps of the game itself go here, oldest first, e.g.
            // RegisterFile(1, file => { ... file.FormatVersion = 2 is set for you ... });
        }

        /// <summary>Registers the step from file format <paramref name="from"/> to from + 1.</summary>
        public static IDisposable RegisterFile(int from, FileStep step)
        {
            s_File[from] = step ?? throw new ArgumentNullException(nameof(step));
            return SaveRegistry.MakeHandle(() => s_File.Remove(from));
        }

        /// <summary>Registers the step that turns section <paramref name="id"/>'s bytes from version <paramref name="from"/> into from + 1.</summary>
        public static IDisposable RegisterSection(string id, int from, Func<byte[], byte[]> step)
        {
            s_Section[(id, from)] = step ?? throw new ArgumentNullException(nameof(step));
            return SaveRegistry.MakeHandle(() => s_Section.Remove((id, from)));
        }

        /// <summary>Brings the container up to <paramref name="target"/> (normally the current format).</summary>
        public static void UpgradeFile(SaveFile file, int target = SaveFile.CurrentFormatVersion)
        {
            if (file.FormatVersion > target)
            {
                throw new InvalidDataException(
                    $"This save was made by a newer version of the game (save format {file.FormatVersion}, this game reads up to {target}).");
            }

            while (file.FormatVersion < target)
            {
                if (!s_File.TryGetValue(file.FormatVersion, out FileStep step))
                {
                    throw new InvalidDataException($"No way to upgrade a save from format {file.FormatVersion}.");
                }

                step(file);
                file.FormatVersion++;
            }
        }

        /// <summary>
        /// Upgrades a section's bytes towards <paramref name="target"/> as far as
        /// registered steps go. Returns the version reached; the section reads
        /// anything older itself.
        /// </summary>
        public static int UpgradeSection(SaveChunk chunk, int target)
        {
            if (chunk.Version > target)
            {
                throw new InvalidDataException(
                    $"The save's '{chunk.Id}' data is version {chunk.Version}, newer than this game reads ({target}).");
            }

            while (chunk.Version < target && s_Section.TryGetValue((chunk.Id, chunk.Version), out Func<byte[], byte[]> step))
            {
                chunk.Data = step(chunk.Data);
                chunk.Version++;
            }

            return chunk.Version;
        }
    }
}
