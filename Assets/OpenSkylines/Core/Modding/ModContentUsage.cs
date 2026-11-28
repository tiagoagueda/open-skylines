using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenSkylines.Core.Saving;

namespace OpenSkylines.Core.Modding
{
    /// <summary>
    /// How much of a city comes from each package (#410): buildings and
    /// placed assets (props, landmarks) by the package their asset belongs
    /// to. Saved with the city (the <c>content.usage</c> section, written by
    /// <c>ContentUsageSaveSection</c>), so the content pre-flight can say
    /// what a missing package means for this city ("142 buildings from
    /// city.props will be missing") before anything loads. Information only:
    /// nothing in the simulation reads it back.
    /// </summary>
    public sealed class ModContentUsage
    {
        public const string ChunkId = "content.usage";
        public const int Version = 1;

        /// <summary>Most packages kept; a save naming more is read up to this many.</summary>
        public const int MaxPackages = 4096;

        readonly SortedDictionary<string, (int Buildings, int Placed)> m_Counts = new SortedDictionary<string, (int, int)>(StringComparer.Ordinal);

        public IReadOnlyCollection<string> Packages => m_Counts.Keys;

        /// <summary>The package part of an asset's full id (<c>package/asset</c>); null when it has none.</summary>
        public static string PackageOf(string fullId)
        {
            if (string.IsNullOrEmpty(fullId)) return null;
            int slash = fullId.IndexOf('/');
            return slash > 0 ? fullId.Substring(0, slash) : null;
        }

        public void AddBuilding(string packageId) => Add(packageId, 1, 0);

        public void AddPlaced(string packageId) => Add(packageId, 0, 1);

        void Add(string packageId, int buildings, int placed)
        {
            if (string.IsNullOrEmpty(packageId)) return;
            if (!m_Counts.TryGetValue(packageId, out (int Buildings, int Placed) c))
            {
                if (m_Counts.Count >= MaxPackages) return;
                c = (0, 0);
            }

            m_Counts[packageId] = (c.Buildings + buildings, c.Placed + placed);
        }

        /// <summary>Buildings and placed assets from a package; zeros when the city has none from it.</summary>
        public (int Buildings, int Placed) Of(string packageId) =>
            packageId != null && m_Counts.TryGetValue(packageId, out (int Buildings, int Placed) c) ? c : (0, 0);

        public void Write(BinaryWriter w)
        {
            w.Write(m_Counts.Count);
            foreach (KeyValuePair<string, (int Buildings, int Placed)> kv in m_Counts)
            {
                w.Write(kv.Key);
                w.Write(kv.Value.Buildings);
                w.Write(kv.Value.Placed);
            }
        }

        /// <summary>Reads what <see cref="Write"/> wrote. Throws <see cref="IOException"/> on a bad count or id.</summary>
        public static ModContentUsage Read(BinaryReader r)
        {
            var usage = new ModContentUsage();
            int count = r.ReadInt32();
            if (count < 0 || count > MaxPackages) throw new IOException($"content usage: {count} packages");
            for (int i = 0; i < count; i++)
            {
                string id = r.ReadString();
                int buildings = r.ReadInt32();
                int placed = r.ReadInt32();
                if (!ModManifest.IsValidId(id) || buildings < 0 || placed < 0) throw new IOException("content usage: a bad entry");
                usage.m_Counts[id] = (buildings, placed);
            }

            return usage;
        }

        /// <summary>The usage recorded in a save; null for a save made before it was recorded, or when it cannot be read.</summary>
        public static ModContentUsage FromSave(SaveFile file)
        {
            SaveChunk chunk = file?.Find(ChunkId);
            if (chunk == null || chunk.Version > Version) return null;
            try
            {
                using (var r = new BinaryReader(new MemoryStream(chunk.Data)))
                {
                    return Read(r);
                }
            }
            catch (Exception e) when (e is IOException || e is EndOfStreamException || e is FormatException)
            {
                return null;
            }
        }
    }
}
