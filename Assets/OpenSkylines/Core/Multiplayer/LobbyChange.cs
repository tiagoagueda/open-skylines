using System.IO;
using System.Linq;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Multiplayer
{
    /// <summary>What a <see cref="LobbyChange"/> does.</summary>
    public enum LobbyChangeKind : byte
    {
        /// <summary>The coordinator admits a player under a free number (or a disconnected player back under theirs).</summary>
        Join = 1,

        /// <summary>A player leaves (disconnects); their seat waits for them. Issued by the player, or by the coordinator they leave behind.</summary>
        Leave = 2,

        /// <summary>The coordinator removes a player and their seat.</summary>
        Remove = 3,

        /// <summary>A player's name (their own, or the coordinator's doing).</summary>
        Rename = 4,

        /// <summary>A player's own ready flag.</summary>
        Ready = 5,

        /// <summary>The coordinator seats a player in a municipality: its head, or an office (co-op). Moves them from any other seat.</summary>
        Seat = 6,

        /// <summary>The coordinator, or the player themselves, gives up the player's seat.</summary>
        Unseat = 7,

        /// <summary>The coordinator sets who runs a municipality nobody is seated in: static or an AI mayor.</summary>
        SetFallback = 8,

        /// <summary>
        /// The coordinator lists one of the map's neighbours (2 to 254) with its
        /// name, so players can be seated in it and its runner set on its own
        /// (issue #442); listing a listed one renames it. It starts with
        /// <see cref="LobbyState.NeighbourFallback"/> as its runner.
        /// </summary>
        ListMunicipality = 9,
    }

    /// <summary>
    /// One change to a <see cref="LobbyState"/>: what the lobby screen asks
    /// for and the coordinator broadcasts. A player sends their request to
    /// the coordinator, which checks it (<see cref="LobbyState.Check"/>),
    /// stamps it with its <see cref="LobbyState.Revision"/>, applies it and
    /// sends it to every peer; each peer applies the coordinator's changes
    /// in revision order, so all copies stay equal. The network layer sets
    /// <see cref="Issuer"/> from the connection a request came from (never
    /// trusting the bytes), and accepts stamped changes from the coordinator
    /// only.
    /// </summary>
    public sealed class LobbyChange
    {
        public const int WireVersion = 1;

        public LobbyChangeKind Kind;

        /// <summary>Who asked: a player's number or <see cref="LobbyState.DedicatedServer"/>.</summary>
        public int Issuer;

        /// <summary>The revision of the lobby this change applies to (set by the coordinator).</summary>
        public uint Revision;

        /// <summary>The player it is about.</summary>
        public int Player;

        /// <summary><see cref="LobbyChangeKind.Join"/>, <see cref="LobbyChangeKind.Rename"/>: the name. <see cref="LobbyChangeKind.ListMunicipality"/>: the municipality's.</summary>
        public string Name = string.Empty;

        /// <summary><see cref="LobbyChangeKind.Ready"/>: ready or not.</summary>
        public bool Flag;

        /// <summary><see cref="LobbyChangeKind.Seat"/>, <see cref="LobbyChangeKind.SetFallback"/>: the municipality (<see cref="LobbyChangeKind.SetFallback"/> with 0: every neighbour the lobby does not list).</summary>
        public byte Municipality;

        /// <summary><see cref="LobbyChangeKind.Seat"/>: the office, empty for the head.</summary>
        public string Office = string.Empty;

        /// <summary><see cref="LobbyChangeKind.Seat"/>: the district of a territorial office.</summary>
        public byte Territory;

        /// <summary><see cref="LobbyChangeKind.SetFallback"/>: <see cref="MunicipalityRunner.Static"/> or <see cref="MunicipalityRunner.AiMayor"/>.</summary>
        public MunicipalityRunner Runner;

        public static LobbyChange Join(int by, int player, string name) => new LobbyChange { Kind = LobbyChangeKind.Join, Issuer = by, Player = player, Name = name ?? string.Empty };
        public static LobbyChange Leave(int by, int player) => new LobbyChange { Kind = LobbyChangeKind.Leave, Issuer = by, Player = player };
        public static LobbyChange Remove(int by, int player) => new LobbyChange { Kind = LobbyChangeKind.Remove, Issuer = by, Player = player };
        public static LobbyChange Rename(int by, int player, string name) => new LobbyChange { Kind = LobbyChangeKind.Rename, Issuer = by, Player = player, Name = name ?? string.Empty };
        public static LobbyChange SetReady(int player, bool ready) => new LobbyChange { Kind = LobbyChangeKind.Ready, Issuer = player, Player = player, Flag = ready };

        public static LobbyChange Seat(int by, int player, byte municipality, string office = "", byte territory = 0) =>
            new LobbyChange { Kind = LobbyChangeKind.Seat, Issuer = by, Player = player, Municipality = municipality, Office = office ?? string.Empty, Territory = territory };

        public static LobbyChange Unseat(int by, int player) => new LobbyChange { Kind = LobbyChangeKind.Unseat, Issuer = by, Player = player };

        public static LobbyChange SetFallback(int by, byte municipality, MunicipalityRunner runner) =>
            new LobbyChange { Kind = LobbyChangeKind.SetFallback, Issuer = by, Municipality = municipality, Runner = runner };

        public static LobbyChange ListMunicipality(int by, byte municipality, string name) =>
            new LobbyChange { Kind = LobbyChangeKind.ListMunicipality, Issuer = by, Municipality = municipality, Name = name ?? string.Empty };

        // ---- wire ----------------------------------------------------------------

        public void Write(BinaryWriter o)
        {
            o.Write((byte)WireVersion);
            o.Write((byte)Kind);
            o.Write(Issuer);
            o.Write(Revision);
            o.Write(Player);
            LobbyWire.WriteString(o, Name);
            o.Write(Flag);
            o.Write(Municipality);
            LobbyWire.WriteString(o, Office);
            o.Write(Territory);
            o.Write((byte)Runner);
        }

        /// <summary>Reads a change written by <see cref="Write"/>; throws <see cref="InvalidDataException"/> on malformed bytes (they come from the network).</summary>
        public static LobbyChange Read(BinaryReader i)
        {
            try
            {
                int version = i.ReadByte();
                if (version < 1 || version > WireVersion) throw new InvalidDataException($"lobby change version {version} is not known");
                var c = new LobbyChange { Kind = (LobbyChangeKind)i.ReadByte() };
                if (c.Kind < LobbyChangeKind.Join || c.Kind > LobbyChangeKind.ListMunicipality) throw new InvalidDataException("unknown lobby change");
                c.Issuer = i.ReadInt32();
                c.Revision = i.ReadUInt32();
                c.Player = i.ReadInt32();
                c.Name = LobbyWire.ReadString(i, LobbyState.MaxNameChars * 4);
                c.Flag = i.ReadBoolean();
                c.Municipality = i.ReadByte();
                c.Office = LobbyWire.ReadString(i, LobbyState.MaxOfficeChars);
                c.Territory = i.ReadByte();
                c.Runner = (MunicipalityRunner)i.ReadByte();
                if (c.Runner > MunicipalityRunner.Humans) throw new InvalidDataException("unknown municipality runner");
                return c;
            }
            catch (EndOfStreamException e)
            {
                throw new InvalidDataException("lobby change cut short", e);
            }
        }

        public override string ToString() => $"{Kind} by {Issuer} r{Revision} p{Player} m{Municipality} '{Office}'";
    }

    public sealed partial class LobbyState
    {
        /// <summary>
        /// Why <paramref name="c"/> may not be applied now, in English
        /// (translate before showing), or null. Ignores its
        /// <see cref="LobbyChange.Revision"/>; <see cref="Apply"/> checks that.
        /// </summary>
        public string Check(LobbyChange c)
        {
            if (c == null) return Translations.Mark("That is not a lobby change.");
            int coordinator = Coordinator;
            bool byCoordinator = c.Issuer == coordinator && coordinator != NoCoordinator;
            bool issuerIsPlayer = Player(c.Issuer)?.Connected ?? false;
            if (!byCoordinator && !issuerIsPlayer && c.Kind != LobbyChangeKind.Leave)
            {
                return Translations.Mark("Only players in the lobby can change it.");
            }

            LobbyPlayer target = Player(c.Player);
            switch (c.Kind)
            {
                case LobbyChangeKind.Join:
                    if (!byCoordinator) return Translations.Mark("Only the coordinator admits players.");
                    if (c.Player < 0 || c.Player >= MaxPlayers) return Translations.Mark("The lobby is full.");
                    if (Kind == LobbySessionKind.Server && ServerPlayer >= 0 && c.Player == ServerPlayer && target == null) return Translations.Mark("That number is the server's.");
                    if (target != null && target.Connected) return Translations.Mark("That player is already in the lobby.");
                    if (CleanName(c.Name) == null) return Translations.Mark("A player needs a name, without control characters, of at most 32 letters.");
                    return null;

                case LobbyChangeKind.Leave:
                    if (target == null || !target.Connected) return Translations.Mark("That player is not in the lobby.");
                    // The player themselves, or whoever coordinates once they are gone (a mesh coordinator who dropped is announced by the next one).
                    if (c.Issuer != c.Player && c.Issuer != CoordinatorWithout(c.Player)) return Translations.Mark("Only the player or the coordinator can say a player left.");
                    if (c.Issuer != c.Player && !(Player(c.Issuer)?.Connected ?? false) && !(Kind == LobbySessionKind.Server && c.Issuer == ServerPlayer))
                        return Translations.Mark("Only players in the lobby can change it.");
                    return null;

                case LobbyChangeKind.Remove:
                    if (!byCoordinator) return Translations.Mark("Only the coordinator can remove players.");
                    if (target == null) return Translations.Mark("That player is not in the lobby.");
                    if (c.Player == c.Issuer) return Translations.Mark("The coordinator cannot remove themselves; leave instead.");
                    return null;

                case LobbyChangeKind.Rename:
                    if (target == null) return Translations.Mark("That player is not in the lobby.");
                    if (c.Issuer != c.Player && !byCoordinator) return Translations.Mark("Only the player or the coordinator can rename a player.");
                    if (CleanName(c.Name) == null) return Translations.Mark("A player needs a name, without control characters, of at most 32 letters.");
                    return null;

                case LobbyChangeKind.Ready:
                    if (target == null || !target.Connected) return Translations.Mark("That player is not in the lobby.");
                    if (c.Issuer != c.Player) return Translations.Mark("Players say for themselves when they are ready.");
                    return null;

                case LobbyChangeKind.Seat:
                {
                    if (!byCoordinator) return Translations.Mark("Only the coordinator assigns municipalities and roles.");
                    if (target == null) return Translations.Mark("That player is not in the lobby.");
                    if (Municipality(c.Municipality) == null) return Translations.Mark("There is no such municipality in this game.");
                    if (!IsOfficeId(c.Office ?? string.Empty)) return Translations.Mark("There is no such office in this game's government.");
                    string office = c.Office ?? string.Empty;
                    if (office.Length == 0 && c.Territory != 0) return Translations.Mark("The head of a municipality serves all of it.");
                    if (office.Length == 0 && m_Seats.Any(s => s.Municipality == c.Municipality && s.IsHead && s.Player != c.Player))
                        return Translations.Mark("Someone already runs that municipality; unseat them first.");
                    if (office.Length > 0 && m_Seats.Count(s => s.Player != c.Player && s.Municipality == c.Municipality && s.Office == office && s.Territory == c.Territory) >= MaxPlayers)
                        return Translations.Mark("That office has no free place.");
                    return null;
                }

                case LobbyChangeKind.Unseat:
                    if (target == null) return Translations.Mark("That player is not in the lobby.");
                    if (c.Issuer != c.Player && !byCoordinator) return Translations.Mark("Only the coordinator assigns municipalities and roles.");
                    if (SeatOf(c.Player) == null) return Translations.Mark("That player has no municipality or role.");
                    return null;

                case LobbyChangeKind.SetFallback:
                    if (!byCoordinator) return Translations.Mark("Only the coordinator assigns municipalities and roles.");
                    if (c.Municipality != 0 && Municipality(c.Municipality) == null) return Translations.Mark("There is no such municipality in this game.");
                    if (c.Runner == MunicipalityRunner.Humans) return Translations.Mark("Seat a player to have people run a municipality.");
                    if (c.Runner == MunicipalityRunner.Static && c.Municipality == GovernedMunicipality)
                        return Translations.Mark("The main municipality is always simulated in full.");
                    return null;

                case LobbyChangeKind.ListMunicipality:
                    if (!byCoordinator) return Translations.Mark("Only the coordinator assigns municipalities and roles.");
                    if (c.Municipality <= GovernedMunicipality || c.Municipality > LastNeighbour) return Translations.Mark("There is no such municipality in this game.");
                    if (m_Municipalities.Count >= MaxMunicipalities && Municipality(c.Municipality) == null) return Translations.Mark("There is no such municipality in this game.");
                    if ((c.Name ?? string.Empty).Length > MaxMunicipalityNameChars || (c.Name ?? string.Empty).Any(char.IsControl))
                        return Translations.Mark("A municipality's name has at most 100 letters, without control characters.");
                    return null;

                default:
                    return Translations.Mark("That is not a lobby change.");
            }
        }

        /// <summary>
        /// Applies <paramref name="c"/> if it is allowed (<see cref="Check"/>)
        /// and names this <see cref="Revision"/>; returns why not, or null when
        /// applied (the revision then goes up by one). Changing who runs what
        /// clears every ready flag, so nobody starts on terms they did not see.
        /// </summary>
        public string Apply(LobbyChange c)
        {
            string why = Check(c);
            if (why != null) return why;
            if (c.Revision != Revision) return Translations.Mark("That change was made on an older lobby; it was not applied.");

            LobbyPlayer target = Player(c.Player);
            switch (c.Kind)
            {
                case LobbyChangeKind.Join:
                    if (target == null)
                    {
                        target = new LobbyPlayer { Number = c.Player };
                        m_Players[c.Player] = target;
                    }

                    target.Name = CleanName(c.Name);
                    target.Connected = true;
                    target.Ready = false;
                    break;

                case LobbyChangeKind.Leave:
                    target.Connected = false;
                    target.Ready = false;
                    break;

                case LobbyChangeKind.Remove:
                    if (m_Seats.RemoveAll(s => s.Player == c.Player) > 0) ResetReady();
                    m_Players.Remove(c.Player);
                    break;

                case LobbyChangeKind.Rename:
                    target.Name = CleanName(c.Name);
                    break;

                case LobbyChangeKind.Ready:
                    target.Ready = c.Flag;
                    break;

                case LobbyChangeKind.Seat:
                    m_Seats.RemoveAll(s => s.Player == c.Player);
                    m_Seats.Add(new LobbySeat { Player = c.Player, Municipality = c.Municipality, Office = c.Office ?? string.Empty, Territory = c.Territory });
                    SortSeats();
                    ResetReady();
                    break;

                case LobbyChangeKind.Unseat:
                    m_Seats.RemoveAll(s => s.Player == c.Player);
                    ResetReady();
                    break;

                case LobbyChangeKind.SetFallback:
                    if (c.Municipality == 0)
                    {
                        if (NeighbourFallback != c.Runner)
                        {
                            NeighbourFallback = c.Runner;
                            ResetReady();
                        }

                        break;
                    }

                    LobbyMunicipality m = Municipality(c.Municipality);
                    if (m.Fallback != c.Runner)
                    {
                        m.Fallback = c.Runner;
                        ResetReady();
                    }

                    break;

                case LobbyChangeKind.ListMunicipality:
                    LobbyMunicipality listed = Municipality(c.Municipality);
                    if (listed == null)
                    {
                        // Listed as the neighbours not listed run, so nothing changes until someone is seated in it.
                        m_Municipalities[c.Municipality] = new LobbyMunicipality { Number = c.Municipality, Name = (c.Name ?? string.Empty).Trim(), Fallback = NeighbourFallback };
                        ResetReady();
                    }
                    else
                    {
                        listed.Name = (c.Name ?? string.Empty).Trim();
                    }

                    break;
            }

            Revision++;
            return null;
        }

        /// <summary>For the coordinator: stamps <paramref name="c"/> with this revision and applies it; returns why not, or null (then broadcast it).</summary>
        public string Sequence(LobbyChange c)
        {
            if (c == null) return Translations.Mark("That is not a lobby change.");
            c.Revision = Revision;
            return Apply(c);
        }
    }
}
