using System;
using System.IO;
using System.Linq;
using System.Text;

namespace OpenSquare.Core.Multiplayer
{
    /// <summary>Bounded strings for lobby bytes, which come from the network: a 16-bit byte length, then strict UTF-8.</summary>
    public static class LobbyWire
    {
        static readonly UTF8Encoding s_Strict = new UTF8Encoding(false, true);

        public static void WriteString(BinaryWriter o, string s)
        {
            byte[] bytes = s_Strict.GetBytes(s ?? string.Empty);
            if (bytes.Length > ushort.MaxValue) throw new ArgumentException("string too long for the lobby wire");
            o.Write((ushort)bytes.Length);
            o.Write(bytes);
        }

        /// <summary>Reads a string of at most <paramref name="maxChars"/> characters (at most four bytes each).</summary>
        public static string ReadString(BinaryReader i, int maxChars)
        {
            int length = i.ReadUInt16();
            if (length > maxChars * 4) throw new InvalidDataException("lobby string too long");
            byte[] bytes = i.ReadBytes(length);
            if (bytes.Length != length) throw new InvalidDataException("lobby string cut short");
            string s;
            try
            {
                s = s_Strict.GetString(bytes);
            }
            catch (DecoderFallbackException e)
            {
                throw new InvalidDataException("lobby string is not UTF-8", e);
            }

            if (s.Length > maxChars) throw new InvalidDataException("lobby string too long");
            return s;
        }
    }

    public sealed partial class LobbyState
    {
        /// <summary>Layout of <see cref="Write"/>: 2 adds <see cref="NeighbourFallback"/> (1 was never released); 3 adds <see cref="CityName"/> (issue #626).</summary>
        public const int WireVersion = 3;

        const uint Magic = 0x424C534F; // "OSLB"

        /// <summary>The whole lobby, for a joiner, or for every peer after a mesh coordinator hands over.</summary>
        public void Write(BinaryWriter o)
        {
            o.Write(Magic);
            o.Write((byte)WireVersion);
            o.Write((byte)Kind);
            o.Write(ServerPlayer);
            o.Write(Revision);
            o.Write((byte)NeighbourFallback);
            LobbyWire.WriteString(o, CityName);

            o.Write((byte)m_Players.Count);
            foreach (LobbyPlayer p in m_Players.Values)
            {
                o.Write((byte)p.Number);
                LobbyWire.WriteString(o, p.Name);
                o.Write((byte)((p.Connected ? 1 : 0) | (p.Ready ? 2 : 0) | (p.Creator ? 4 : 0)));
            }

            o.Write((byte)m_Municipalities.Count);
            foreach (LobbyMunicipality m in m_Municipalities.Values)
            {
                o.Write(m.Number);
                LobbyWire.WriteString(o, m.Name);
                o.Write((byte)m.Fallback);
            }

            o.Write((byte)m_Seats.Count);
            foreach (LobbySeat s in m_Seats)
            {
                o.Write((byte)s.Player);
                o.Write(s.Municipality);
                LobbyWire.WriteString(o, s.Office);
                o.Write(s.Territory);
            }
        }

        public byte[] ToBytes()
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                Write(w);
                w.Flush();
                return ms.ToArray();
            }
        }

        /// <summary>
        /// Reads a lobby written by <see cref="Write"/>. Every count and length
        /// is bounded and the result is checked whole (numbers in range and
        /// unique, seats of known players in known municipalities, one seat per
        /// player and one head per municipality); anything else throws
        /// <see cref="InvalidDataException"/>.
        /// </summary>
        public static LobbyState Read(BinaryReader i)
        {
            try
            {
                if (i.ReadUInt32() != Magic) throw new InvalidDataException("not a lobby");
                int version = i.ReadByte();
                if (version != WireVersion) throw new InvalidDataException($"lobby version {version} is not known");
                var s = new LobbyState();
                byte kind = i.ReadByte();
                if (kind > (byte)LobbySessionKind.Server) throw new InvalidDataException("unknown session kind");
                s.Kind = (LobbySessionKind)kind;
                s.ServerPlayer = i.ReadInt32();
                if (s.Kind == LobbySessionKind.Mesh ? s.ServerPlayer != NoCoordinator : s.ServerPlayer != DedicatedServer && (s.ServerPlayer < 0 || s.ServerPlayer >= MaxPlayers))
                    throw new InvalidDataException("bad server");
                s.Revision = i.ReadUInt32();
                byte neighbours = i.ReadByte();
                if (neighbours > (byte)MunicipalityRunner.AiMayor) throw new InvalidDataException("bad neighbour fallback");
                s.NeighbourFallback = (MunicipalityRunner)neighbours;
                s.CityName = CleanCityName(LobbyWire.ReadString(i, MaxCityNameChars)) ?? throw new InvalidDataException("bad city name");

                int players = i.ReadByte();
                if (players > MaxPlayers) throw new InvalidDataException("too many players");
                for (int k = 0; k < players; k++)
                {
                    int number = i.ReadByte();
                    string name = CleanName(LobbyWire.ReadString(i, MaxNameChars));
                    int flags = i.ReadByte();
                    if (number >= MaxPlayers || s.m_Players.ContainsKey(number) || name == null || (flags & ~7) != 0) throw new InvalidDataException("bad player");
                    s.m_Players[number] = new LobbyPlayer { Number = number, Name = name, Connected = (flags & 1) != 0, Ready = (flags & 2) != 0, Creator = (flags & 4) != 0 };
                }

                int municipalities = i.ReadByte();
                if (municipalities > MaxMunicipalities) throw new InvalidDataException("too many municipalities");
                for (int k = 0; k < municipalities; k++)
                {
                    byte number = i.ReadByte();
                    string name = LobbyWire.ReadString(i, MaxMunicipalityNameChars);
                    byte fallback = i.ReadByte();
                    if (number < GovernedMunicipality || number > LastNeighbour || s.m_Municipalities.ContainsKey(number) || fallback > (byte)MunicipalityRunner.AiMayor ||
                        (number == GovernedMunicipality && fallback != (byte)MunicipalityRunner.AiMayor))
                        throw new InvalidDataException("bad municipality");
                    s.m_Municipalities[number] = new LobbyMunicipality { Number = number, Name = name, Fallback = (MunicipalityRunner)fallback };
                }

                if (!s.m_Municipalities.ContainsKey(GovernedMunicipality)) throw new InvalidDataException("no governed municipality");

                int seats = i.ReadByte();
                if (seats > MaxPlayers) throw new InvalidDataException("too many seats");
                for (int k = 0; k < seats; k++)
                {
                    int player = i.ReadByte();
                    byte municipality = i.ReadByte();
                    string office = LobbyWire.ReadString(i, MaxOfficeChars);
                    byte territory = i.ReadByte();
                    if (!s.m_Players.ContainsKey(player) || !s.m_Municipalities.ContainsKey(municipality) || !IsOfficeId(office) ||
                        s.m_Seats.Any(x => x.Player == player) ||
                        (office.Length == 0 && (territory != 0 || s.m_Seats.Any(x => x.Municipality == municipality && x.IsHead))))
                        throw new InvalidDataException("bad seat");
                    s.m_Seats.Add(new LobbySeat { Player = player, Municipality = municipality, Office = office, Territory = territory });
                }

                s.SortSeats();
                if (s.Kind == LobbySessionKind.Server && s.ServerPlayer >= 0 && !s.m_Players.ContainsKey(s.ServerPlayer)) throw new InvalidDataException("the server player is missing");
                return s;
            }
            catch (EndOfStreamException e)
            {
                throw new InvalidDataException("lobby cut short", e);
            }
        }

        /// <summary>Reads <paramref name="bytes"/>, or returns null (with why in <paramref name="error"/>) when they are malformed.</summary>
        public static LobbyState TryRead(byte[] bytes, out string error)
        {
            error = null;
            if (bytes == null)
            {
                error = "no bytes";
                return null;
            }

            try
            {
                using (var r = new BinaryReader(new MemoryStream(bytes, false)))
                {
                    return Read(r);
                }
            }
            catch (InvalidDataException e)
            {
                error = e.Message;
                return null;
            }
        }
    }
}
