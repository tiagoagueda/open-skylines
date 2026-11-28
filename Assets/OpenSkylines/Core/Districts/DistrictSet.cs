using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace OpenSkylines.Core.Districts
{
    /// <summary>One named district: its number on the district layer, its name and its colour on the map.</summary>
    public sealed class District
    {
        /// <summary>The value its cells carry on the district layer (1 to <see cref="DistrictSet.MaxDistricts"/>).</summary>
        public byte Id;

        /// <summary>The name the players gave it (not translated).</summary>
        public string Name;

        /// <summary>Colour on the map, 0xRRGGBB.</summary>
        public uint Colour;

        /// <summary>
        /// The district's delivery window (issue #182): the hours lorries may load and unload
        /// in it, a policy the players set; <see cref="Transport.DeliveryWindow.AnyTime"/> for none.
        /// </summary>
        public Transport.DeliveryWindow LorryWindow;
    }

    /// <summary>Why a change to the districts was refused, or <see cref="Ok"/>.</summary>
    public enum DistrictEdit : byte
    {
        Ok = 0,
        /// <summary>The name is empty once trimmed.</summary>
        EmptyName = 1,
        /// <summary>Another district has this name (ignoring case).</summary>
        NameTaken = 2,
        /// <summary>Every district number is in use.</summary>
        Full = 3,
        /// <summary>No district has this number.</summary>
        Unknown = 4,
    }

    /// <summary>
    /// The named districts of a map: areas inside the municipality that the
    /// players draw, for statistics and policies (a delivery window for lorries, issue #182). Where each one is
    /// lies on the map's district layer (one byte per cell, 0 for no
    /// district); this keeps what the numbers mean. Numbers are handed out
    /// lowest free first, so the same commands always give the same numbers.
    /// </summary>
    public sealed class DistrictSet
    {
        /// <summary>Name of the district layer in a map.</summary>
        public const string LayerName = "districts";

        /// <summary>District cells are this many terrain cells wide, like the land-use plan (16 m on the default 8 m grid).</summary>
        public const int CellFactor = 2;

        /// <summary>The layer's value for land in no district.</summary>
        public const byte None = 0;

        /// <summary>The most districts a map can have (255 is the layer's "not overridden" mark).</summary>
        public const int MaxDistricts = 254;

        public const int MaxNameLength = 40;

        /// <summary>Colours new districts get in turn: distinct, readable over the terrain.</summary>
        static readonly uint[] s_Palette =
        {
            0xE6194B, 0x3CB44B, 0x4363D8, 0xF58231, 0x911EB4, 0x42D4F4,
            0xF032E6, 0xBFEF45, 0xFABED4, 0x469990, 0xDCBEFF, 0x9A6324,
            0xFFE119, 0x800000, 0xAAFFC3, 0x000075,
        };

        readonly SortedDictionary<byte, District> m_ById = new SortedDictionary<byte, District>();

        /// <summary>Goes up whenever a name or colour changes, or a district comes or goes.</summary>
        public uint Revision { get; private set; }

        public int Count => m_ById.Count;

        /// <summary>Every district, by number.</summary>
        public IEnumerable<District> All => m_ById.Values;

        public District Find(byte id) => m_ById.TryGetValue(id, out District d) ? d : null;

        public bool Contains(byte id) => m_ById.ContainsKey(id);

        /// <summary>The colour a district with this number gets when none is chosen.</summary>
        public static uint DefaultColour(byte id) => s_Palette[(Math.Max(1, (int)id) - 1) % s_Palette.Length];

        /// <summary>The palette new districts' colours come from, for colour pickers.</summary>
        public static IReadOnlyList<uint> Palette => s_Palette;

        /// <summary>A name as stored: trimmed, inner runs of white space made one space, at most <see cref="MaxNameLength"/> characters. Empty when nothing is left.</summary>
        public static string CleanName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return string.Empty;
            }

            var b = new StringBuilder(name.Length);
            bool space = false;
            foreach (char c in name.Trim())
            {
                if (char.IsWhiteSpace(c) || char.IsControl(c))
                {
                    space = true;
                    continue;
                }

                if (space && b.Length > 0) b.Append(' ');
                space = false;
                b.Append(c);
            }

            string clean = b.ToString();
            return clean.Length > MaxNameLength ? clean.Substring(0, MaxNameLength).TrimEnd() : clean;
        }

        /// <summary>Whether <paramref name="name"/> could be given to district <paramref name="id"/> (0 for a new one).</summary>
        public DistrictEdit CheckName(string name, byte id = None)
        {
            string clean = CleanName(name);
            if (clean.Length == 0)
            {
                return DistrictEdit.EmptyName;
            }

            foreach (District d in m_ById.Values)
            {
                if (d.Id != id && string.Equals(d.Name, clean, StringComparison.OrdinalIgnoreCase))
                {
                    return DistrictEdit.NameTaken;
                }
            }

            return DistrictEdit.Ok;
        }

        /// <summary>The lowest free number, or <see cref="None"/> when all are taken.</summary>
        public byte NextId()
        {
            for (int id = 1; id <= MaxDistricts; id++)
            {
                if (!m_ById.ContainsKey((byte)id)) return (byte)id;
            }

            return None;
        }

        /// <summary>Adds a district with the lowest free number; its colour from the palette unless one is given.</summary>
        public DistrictEdit Create(string name, uint? colour, out byte id)
        {
            id = None;
            DistrictEdit check = CheckName(name);
            if (check != DistrictEdit.Ok)
            {
                return check;
            }

            byte next = NextId();
            if (next == None)
            {
                return DistrictEdit.Full;
            }

            id = next;
            m_ById[next] = new District { Id = next, Name = CleanName(name), Colour = (colour ?? DefaultColour(next)) & 0xFFFFFF };
            Revision++;
            return DistrictEdit.Ok;
        }

        public DistrictEdit Rename(byte id, string name)
        {
            District d = Find(id);
            if (d == null) return DistrictEdit.Unknown;
            DistrictEdit check = CheckName(name, id);
            if (check != DistrictEdit.Ok) return check;
            d.Name = CleanName(name);
            Revision++;
            return DistrictEdit.Ok;
        }

        public DistrictEdit SetColour(byte id, uint colour)
        {
            District d = Find(id);
            if (d == null) return DistrictEdit.Unknown;
            d.Colour = colour & 0xFFFFFF;
            Revision++;
            return DistrictEdit.Ok;
        }

        /// <summary>Forgets a district. Its cells on the layer are the caller's to clear.</summary>
        public DistrictEdit Remove(byte id)
        {
            if (!m_ById.Remove(id)) return DistrictEdit.Unknown;
            Revision++;
            return DistrictEdit.Ok;
        }

        public void Clear()
        {
            m_ById.Clear();
            Revision++;
        }

        /// <summary>
        /// Sets a district's delivery window (<see cref="District.LorryWindow"/>), or takes it away
        /// with <see cref="Transport.DeliveryWindow.AnyTime"/>.
        /// </summary>
        public DistrictEdit SetLorryWindow(byte id, Transport.DeliveryWindow window)
        {
            District d = Find(id);
            if (d == null) return DistrictEdit.Unknown;
            d.LorryWindow = window;
            Revision++;
            return DistrictEdit.Ok;
        }

        /// <summary>The delivery window of a district; none for land in no district or one that has none.</summary>
        public Transport.DeliveryWindow LorryWindowOf(byte id) => Find(id)?.LorryWindow ?? Transport.DeliveryWindow.AnyTime;

        /// <summary>
        /// Writes the districts in number order, so the same districts always save to the same bytes;
        /// then (since core.districts version 2, issue #182) the delivery windows of those that have one.
        /// </summary>
        public void Write(BinaryWriter w)
        {
            w.Write(m_ById.Count);
            foreach (District d in m_ById.Values)
            {
                w.Write(d.Id);
                w.Write(d.Name ?? string.Empty);
                w.Write(d.Colour);
            }

            int windows = 0;
            foreach (District d in m_ById.Values) if (d.LorryWindow.Limited) windows++;
            w.Write(windows);
            foreach (District d in m_ById.Values)
            {
                if (!d.LorryWindow.Limited) continue;
                w.Write(d.Id);
                d.LorryWindow.Write(w);
            }
        }

        /// <summary>
        /// Replaces the districts with those <see cref="Write"/> wrote. <paramref name="version"/> is
        /// the core.districts section's: version 1 had no delivery windows (none of them has one).
        /// </summary>
        public void Read(BinaryReader r, int version = 2)
        {
            int count = r.ReadInt32();
            if (count < 0 || count > MaxDistricts)
            {
                throw new InvalidDataException($"The save has {count} districts; a map has at most {MaxDistricts}.");
            }

            var read = new SortedDictionary<byte, District>();
            for (int k = 0; k < count; k++)
            {
                var d = new District { Id = r.ReadByte(), Name = r.ReadString(), Colour = r.ReadUInt32() & 0xFFFFFF };
                if (d.Id == None || d.Id > MaxDistricts || read.ContainsKey(d.Id))
                {
                    throw new InvalidDataException($"The save has a district numbered {d.Id} that is out of range or twice.");
                }

                read[d.Id] = d;
            }

            if (version >= 2)
            {
                int windows = r.ReadInt32();
                if (windows < 0 || windows > count)
                {
                    throw new InvalidDataException($"The save has {windows} delivery windows for {count} districts.");
                }

                for (int k = 0; k < windows; k++)
                {
                    byte id = r.ReadByte();
                    Transport.DeliveryWindow window = Transport.DeliveryWindow.Read(r);
                    if (!read.TryGetValue(id, out District d))
                    {
                        throw new InvalidDataException($"The save has a delivery window for district {id}, which it does not have.");
                    }

                    d.LorryWindow = window;
                }
            }

            m_ById.Clear();
            foreach (KeyValuePair<byte, District> e in read) m_ById[e.Key] = e.Value;
            Revision++;
        }
    }
}
