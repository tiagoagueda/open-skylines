using System.IO;
using System.Text;

namespace OpenSkylines.Core.Saving
{
    /// <summary>
    /// Reads and rewrites the <c>core.map</c> chunk of a save without the
    /// game's world (its layout is <c>MapSaveSection</c>'s): the map
    /// reference, layer 1 (the terraforming delta, tiles of 256x256 floats
    /// written by <c>MapStorage.WriteLayer1</c>) and the category layers'
    /// changes. The scenario editor uses it to point a starting city at the
    /// map exported with it, whose layer 0 already holds the terraforming.
    /// </summary>
    public static class MapChunk
    {
        public const string Id = "core.map";
        const uint Layer1Magic = 0x314C534F; // "OSL1", as MapStorage writes it
        const int Layer1Version = 1;
        const int TileSamples = 256 * 256;

        /// <summary>Hash of a map.json text, ignoring line endings: how a save recognises its map.</summary>
        public static ulong Fingerprint(string description) =>
            description == null ? 0 : Fnv.Hash(Encoding.UTF8.GetBytes(description.Replace("\r", string.Empty)));

        /// <summary>The terraformed tiles a <c>core.map</c> chunk holds; -1 when it has no map.</summary>
        public static int Layer1TileCount(byte[] data)
        {
            using var r = new BinaryReader(new MemoryStream(data), Encoding.UTF8);
            if (!r.ReadBoolean()) return -1;
            SkipReference(r);
            if (r.ReadUInt32() != Layer1Magic) throw new InvalidDataException("Not a terraforming layer.");
            r.ReadInt32();
            return r.ReadInt32();
        }

        /// <summary>The map name and <c>map.json</c> text a <c>core.map</c> chunk refers to; false when it has no map.</summary>
        public static bool TryReadReference(byte[] data, out string name, out string folder, out string description)
        {
            using var r = new BinaryReader(new MemoryStream(data), Encoding.UTF8);
            name = folder = description = null;
            if (!r.ReadBoolean()) return false;
            name = r.ReadString();
            folder = r.ReadBoolean() ? r.ReadString() : null;
            description = r.ReadString();
            return true;
        }

        /// <summary>
        /// The same chunk pointing at another map (<paramref name="description"/>
        /// is its map.json text, <paramref name="folder"/> where it is, or null
        /// to find it later) with layer 1 emptied, because the new map's layer 0
        /// already holds it. What follows layer 1 stays as it was: the category
        /// layers' changes (values, not differences, so they read the same on
        /// the new map) and the detail layer (residuals over layers 0 + 1,
        /// whose sum is unchanged). Throws when the chunk has no map.
        /// </summary>
        public static byte[] Rebase(byte[] data, string name, string folder, string description)
        {
            using var r = new BinaryReader(new MemoryStream(data), Encoding.UTF8);
            if (!r.ReadBoolean())
            {
                throw new InvalidDataException("The save has no map to point elsewhere.");
            }

            using var output = new MemoryStream();
            using (var w = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true))
            {
                w.Write(true);
                w.Write(name ?? string.Empty);
                w.Write(folder != null);
                if (folder != null) w.Write(folder);
                w.Write(description);
                w.Write(Fingerprint(description));
                w.Write(Layer1Magic);
                w.Write(Layer1Version);
                w.Write(0);

                SkipReference(r);
                if (r.ReadUInt32() != Layer1Magic) throw new InvalidDataException("Not a terraforming layer.");
                r.ReadInt32();
                int tiles = r.ReadInt32();
                r.BaseStream.Seek((long)tiles * (8 + TileSamples * 4), SeekOrigin.Current);
                if (r.BaseStream.Position > r.BaseStream.Length) throw new InvalidDataException("The terraforming layer ends too early.");
                w.Write(r.ReadBytes((int)(r.BaseStream.Length - r.BaseStream.Position)));
            }

            return output.ToArray();
        }

        static void SkipReference(BinaryReader r)
        {
            r.ReadString();
            if (r.ReadBoolean()) r.ReadString();
            r.ReadString();
            r.ReadUInt64();
        }
    }
}
